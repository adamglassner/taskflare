// Tests for TaskHawk for ServiceNow. Run: node --test extension/test
// With TASKHAWK_TEST=1 (and TaskHawk running with TASKHAWK_AUTO_ALLOW_LINKS=1) it also syncs into a real TaskHawk.
import { test } from "node:test";
import assert from "node:assert/strict";
import { readTable, readSlaDue, pushToTaskHawk, parseCsv, findTaskHawk, linkId, stateName, ticketLabel, SignInError, QUERY, strikeId, addBusinessDays, toUtcIso, localToUtcIso, isAwaiting } from "../sync.js";

const SN = "https://example.service-now.com";

const records = (list) => ({ status: 200, type: "application/json", text: JSON.stringify({ records: list }) });
const inc = (n, extra = {}) => ({ sys_id: `sys${n}`, number: `INC00${n}`, short_description: `Printer ${n} jammed`, active: "true", state: "2", priority: "3", due_date: "", ...extra });

test("JSONv2: reads raw records", async () => {
  const seen = [];
  const get = async (url) => { seen.push(url); return records([inc(1), inc(2, { active: "false", priority: "1", due_date: "2026-12-30 17:00:00" })]); };
  const { method, tickets } = await readTable(SN, "incident", get);
  assert.equal(method, "JSONv2");
  assert.equal(tickets.length, 2);
  assert.deepEqual(tickets[0], { table: "incident", sysId: "sys1", number: "INC001", title: "Printer 1 jammed", active: true, priority: 3, due: null, state: "In Progress", updated: null });
  assert.equal(tickets[1].active, false);
  assert.equal(tickets[1].priority, 1);
  assert.equal(tickets[1].due, "2026-12-30");
  assert.match(seen[0], /^https:\/\/example\.service-now\.com\/incident\.do\?JSONv2&/);
  assert.ok(seen[0].includes(encodeURIComponent(QUERY)), "assigned-to-me query");
});

test("CSV export when JSONv2 is turned off", async () => {
  const get = async (url) => url.includes("JSONv2")
    ? { status: 403, type: "text/html", text: "<html><body>Forbidden</body></html>" }
    : { status: 200, type: "text/csv", text: '"sys_id","number","short_description","active","state","priority","due_date","sys_updated_on"\r\n"a1","RITM0010","New laptop, ""14 inch""","true","Work in Progress","2 - High","2027-01-04 08:00:00","x"\r\n' };
  const { method, tickets } = await readTable(SN, "sc_req_item", get);
  assert.equal(method, "CSV export");
  assert.deepEqual(tickets[0], { table: "sc_req_item", sysId: "a1", number: "RITM0010", title: 'New laptop, "14 inch"', active: true, priority: 2, due: "2027-01-04", state: "Work in Progress", updated: null });
});

test("Signed out: says so", async () => {
  const get = async () => ({ status: 200, type: "text/html", text: '<html><form id="loginPage" action="login.do"><input name="user_name"></form></html>' });
  await assert.rejects(readTable(SN, "incident", get), SignInError);
});

test("Both turned off: a clear error", async () => {
  const get = async () => ({ status: 403, type: "text/html", text: "<html>no</html>" });
  await assert.rejects(readTable(SN, "sc_task", get), /Catalog tasks/);
});

test("CSV parser: quotes, commas, new lines", () => {
  assert.deepEqual(parseCsv('a,b\n"x, y","line1\nline2"\n'), [["a", "b"], ["x, y", "line1\nline2"]]);
});

/** A pretend TaskHawk: just enough of its linked-apps API. */
function fakeTaskHawk() {
  const tasks = new Map();
  const calls = [];
  const th = async (method, path, body) => {
    calls.push({ method, path, body });
    if (method === "POST" && path === "lists") return { status: 200, body: { id: "list1", name: body.name } };
    if (method === "GET" && path === "tasks") return { status: 200, body: [...tasks].map(([k, v]) => ({ link_id: k, ...v })) };
    if (method === "DELETE") { const d = tasks.get(decodeURIComponent(path.replace(/^tasks\//, ""))); if (d) d.deleted = true; return { status: 200, body: {} }; }
    const id = decodeURIComponent(path.replace(/^tasks\//, ""));
    const t = tasks.get(id);
    if (method === "PUT") {
      if (!t || t.deleted) {
        if (!body.create) return { status: 410, body: {} };
        tasks.set(id, { ...body, completed: !!body.completed });
        return { status: 201, body: tasks.get(id) };
      }
      Object.assign(t, body);
      return { status: 200, body: t };
    }
    return { status: 404, body: {} };
  };
  return { th, tasks, calls };
}

test("Only ServiceNow's changes are sent", async () => {
  const { th, tasks, calls } = fakeTaskHawk();
  const memory = {};
  const t1 = { table: "incident", sysId: "s1", number: "INC1", title: "VPN down", active: true, priority: 1, due: null };
  const t2 = { table: "sc_task", sysId: "s2", number: "SCTASK2", title: "Ship laptop", active: true, priority: 4, due: "2027-01-05" };
  const old = { table: "incident", sysId: "s3", number: "INC3", title: "Already closed", active: false, priority: 3, due: null };

  let r = await pushToTaskHawk(SN, [t1, t2, old], th, memory);
  assert.deepEqual(r, { added: 2, closed: 0, updated: 0, reopened: 0, strikes: 0 });
  assert.equal(tasks.size, 2, "closed tickets aren't brought in");
  const a = tasks.get(linkId(t1));
  assert.equal(a.title, "INC1: VPN down");
  assert.equal(a.important, true);
  assert.equal(a.list_id, "list1");
  assert.equal(a.label, "INC1");
  assert.equal(a.url, `${SN}/nav_to.do?uri=${encodeURIComponent("incident.do?sys_id=s1")}`);
  assert.equal(tasks.get(linkId(t2)).due_date, "2027-01-05");

  // Nothing changed: nothing sent (so ticking a task off in TaskHawk sticks)
  calls.length = 0;
  await pushToTaskHawk(SN, [t1, t2], th, memory);
  assert.equal(calls.length, 0);

  // Closed in ServiceNow → ticked off
  r = await pushToTaskHawk(SN, [{ ...t1, active: false }, { ...t2, title: "Ship laptop to Lansing" }], th, memory);
  assert.equal(r.closed, 1);
  assert.equal(r.updated, 1);
  assert.equal(a.completed, true);
  assert.equal(tasks.get(linkId(t2)).title, "SCTASK2: Ship laptop to Lansing");

  // Deleted in TaskHawk → left alone
  tasks.get(linkId(t2)).deleted = true;
  await pushToTaskHawk(SN, [{ ...t2, title: "Changed again" }], th, memory);
  assert.equal(memory[linkId(t2)].gone, true);
  calls.length = 0;
  await pushToTaskHawk(SN, [{ ...t2, title: "And again" }], th, memory);
  assert.equal(calls.length, 0);
});

// ---------- With a real TaskHawk (CI starts it) ----------

test("Real TaskHawk: link, add, tick off, deleted", { skip: process.env.TASKHAWK_TEST !== "1" }, async () => {
  const found = await findTaskHawk(fetch);
  assert.ok(found, "TaskHawk not found on localhost");
  const ORIGIN = "chrome-extension://abcdefghijklmnopabcdefghijklmnop";
  const call = (token) => async (method, path, body) => {
    const res = await fetch(`http://127.0.0.1:${found.port}/link/${path}`, {
      method,
      headers: { "Content-Type": "application/json", Origin: ORIGIN, ...(token ? { Authorization: `Bearer ${token}` } : {}) },
      body: body === undefined ? undefined : JSON.stringify(body),
    });
    let json = null;
    try { json = await res.json(); } catch { }
    return { status: res.status, body: json };
  };
  // A web page can't use it
  const web = await fetch(`http://127.0.0.1:${found.port}/link/pair`, { method: "POST", headers: { Origin: "https://evil.example" }, body: '{"app":"ServiceNow"}' });
  assert.equal(web.status, 403);

  const pair = await call("")("POST", "pair", { app: "ServiceNow" });
  assert.equal(pair.status, 200, JSON.stringify(pair.body));
  const th = call(pair.body.token);
  // The extension checks it's still linked with its token (1.4.1: it used to ask without one)
  assert.equal((await findTaskHawk(fetch, undefined, pair.body.token)).hello.paired, true, "paired with the token");
  assert.equal((await findTaskHawk(fetch)).hello.paired, false, "not paired without it");
  const memory = {};
  const t1 = { table: "incident", sysId: "e2e1", number: "INC0099001", title: "Wi-Fi drops in Grand Rapids office", active: true, priority: 2, due: "2027-01-08" };
  const t2 = { table: "sc_req_item", sysId: "e2e2", number: "RITM0099002", title: "New hire laptop", active: true, priority: 4, due: null };
  let r = await pushToTaskHawk(SN, [t1, t2], th, memory);
  assert.equal(r.added, 2);
  let all = (await th("GET", "tasks")).body;
  const a = all.find((x) => x.link_id === linkId(t1));
  assert.equal(a.title, "INC0099001: Wi-Fi drops in Grand Rapids office");
  assert.equal(a.list, "ServiceNow");
  assert.equal(a.due_date, "2027-01-08");
  assert.equal(a.important, true);
  assert.equal(a.completed, false);

  r = await pushToTaskHawk(SN, [{ ...t1, active: false }, t2], th, memory);
  assert.equal(r.closed, 1);
  all = (await th("GET", "tasks")).body;
  assert.equal(all.find((x) => x.link_id === linkId(t1)).completed, true);

  assert.equal((await th("DELETE", `tasks/${encodeURIComponent(linkId(t2))}`)).status, 200);
  await pushToTaskHawk(SN, [{ ...t2, title: "New hire laptop (Dell)" }], th, memory);
  assert.equal(memory[linkId(t2)].gone, true);

  // 1.7: a quiet ticket is stale (Follow up), and a held ticket gets a strike task
  const t3 = { table: "incident", sysId: "e2e3", number: "INC0099003", title: "Monitor flickers", active: true, priority: 3, due: null, state: "In Progress", updated: "2026-11-02T15:00:00Z" };
  await pushToTaskHawk(SN, [t3], th, memory);
  all = (await th("GET", "tasks")).body;
  const c = all.find((x) => x.link_id === linkId(t3));
  assert.equal(c.stale, true, "quiet for weeks: stale");
  assert.ok(c.quiet_days >= 10, "quiet days " + c.quiet_days);
  r = await pushToTaskHawk(SN, [{ ...t3, state: "On Hold" }], th, memory);
  assert.equal(r.strikes, 1);
  all = (await th("GET", "tasks")).body;
  const strike = all.find((x) => x.link_id.startsWith("sn-strike:incident:e2e3:1"));
  assert.ok(strike && strike.title.startsWith("Strike 1 of 3") && strike.list === "ServiceNow", JSON.stringify(strike));
  assert.equal(strike.stale, false, "strike tasks aren't follow-ups themselves");
});

test("States: names from numbers, labels with the state", () => {
  assert.equal(stateName("incident", "6"), "Resolved");
  assert.equal(stateName("sc_task", "-5"), "Pending");
  assert.equal(stateName("sc_req_item", "Work in Progress"), "Work in Progress");
  assert.equal(stateName("incident", "99"), "");
  assert.equal(ticketLabel({ number: "INC1", state: "On Hold" }), "INC1 · On Hold");
  assert.equal(ticketLabel({ number: "INC1", state: "" }), "INC1");
});

test("SLA due dates: earliest per ticket, quiet when not allowed", async () => {
  const get = async () => records([
    { task: "sys1", planned_end_time: "2027-01-03 10:00:00" },
    { task: { value: "sys1" }, planned_end_time: "2027-01-02 09:00:00" },
    { task: "sys2", planned_end_time: "" },
  ]);
  const sla = await readSlaDue(SN, get);
  assert.deepEqual(Object.keys(sla), ["sys1"]);
  assert.equal(sla.sys1.at, "2027-01-02T09:00:00Z");
  assert.equal(sla.sys1.due, new Date("2027-01-02T09:00:00Z").toLocaleDateString("en-CA"));
  assert.deepEqual(await readSlaDue(SN, async () => ({ status: 403, type: "text/html", text: "<html>" })), {});
});

test("Starts with the way that worked last time", async () => {
  const seen = [];
  const get = async (url) => {
    seen.push(url);
    return url.includes("JSONv2")
      ? { status: 403, type: "text/html", text: "<html>no</html>" }
      : { status: 200, type: "text/csv", text: '"sys_id","number","short_description","active"\n"z","INC9","x","true"\n' };
  };
  const r = await readTable(SN, "incident", get, "CSV export");
  assert.equal(r.method, "CSV export");
  assert.equal(seen.length, 1, "no JSONv2 round trip");
  assert.match(seen[0], /incident_list\.do\?CSV/);
});

test("Times: raw UTC, CSV local time, business days", () => {
  assert.equal(toUtcIso("2026-12-30 17:05:00"), "2026-12-30T17:05:00Z");
  assert.equal(toUtcIso("12/30/2026 5:05 PM"), null);
  assert.equal(localToUtcIso("2026-12-30 12:05:00"), new Date(2026, 11, 30, 12, 5, 0).toISOString().replace(/\.\d{3}Z$/, "Z"));
  assert.equal(addBusinessDays(new Date(2026, 11, 31), 2), "2027-01-04", "Thursday + 2 business days skips the weekend");
  assert.equal(addBusinessDays(new Date(2026, 11, 30), 0), "2026-12-30");
  assert.ok(isAwaiting({ active: true, state: "On Hold" }) && isAwaiting({ active: true, state: "Awaiting User Info" }) && isAwaiting({ active: true, state: "Pending" }));
  assert.ok(!isAwaiting({ active: true, state: "In Progress" }) && !isAwaiting({ active: false, state: "On Hold" }));
});

test("Ticket update time and SLA warning go to TaskHawk, only when they change", async () => {
  const { th, tasks, calls } = fakeTaskHawk();
  const memory = {};
  const now = new Date("2026-12-30T14:00:00Z");
  const t = { table: "incident", sysId: "u1", number: "INC5", title: "Teams keeps crashing", active: true, priority: 3, due: null, state: "In Progress", updated: "2026-12-22T15:00:00Z", slaAt: "2026-12-30T20:00:00Z" };
  await pushToTaskHawk(SN, [t], th, memory, "ServiceNow", { now, slaWarnHours: 2 });
  const a = tasks.get(linkId(t));
  assert.equal(a.source_updated, "2026-12-22T15:00:00Z");
  const want = new Date("2026-12-30T18:00:00Z");
  const p = (n) => String(n).padStart(2, "0");
  assert.equal(a.reminder, `${want.getFullYear()}-${p(want.getMonth() + 1)}-${p(want.getDate())}T${p(want.getHours())}:${p(want.getMinutes())}`, "2 hours before the SLA");
  calls.length = 0;
  await pushToTaskHawk(SN, [t], th, memory, "ServiceNow", { now, slaWarnHours: 2 });
  assert.equal(calls.length, 0, "nothing new: nothing sent");
  await pushToTaskHawk(SN, [{ ...t, updated: "2026-12-30T13:00:00Z" }], th, memory, "ServiceNow", { now, slaWarnHours: 2 });
  assert.equal(a.source_updated, "2026-12-30T13:00:00Z", "update time follows the ticket");
  // An SLA already past (or warnings off): no reminder
  const { th: th2, tasks: tasks2 } = fakeTaskHawk();
  await pushToTaskHawk(SN, [{ ...t, slaAt: "2026-12-30T15:00:00Z" }], th2, {}, "ServiceNow", { now, slaWarnHours: 2 });
  assert.equal(tasks2.get(linkId(t)).reminder, undefined);
  const { th: th3, tasks: tasks3 } = fakeTaskHawk();
  await pushToTaskHawk(SN, [t], th3, {}, "ServiceNow", { now, slaWarnHours: 0 });
  assert.equal(tasks3.get(linkId(t)).reminder, undefined);
});

test("Three strikes: one at a time while the ticket waits, gone when it stops", async () => {
  const { th, tasks } = fakeTaskHawk();
  const memory = {};
  const now = new Date(2026, 11, 31, 10, 0); // a Thursday
  const t = { table: "incident", sysId: "k1", number: "INC7", title: "Need the asset tag", active: true, priority: 3, due: null, state: "In Progress" };
  await pushToTaskHawk(SN, [t], th, memory, "ServiceNow", { now });
  assert.ok(!tasks.has(strikeId(t, 1)), "no strike while In Progress");
  const held = { ...t, state: "On Hold" };
  let r = await pushToTaskHawk(SN, [held], th, memory, "ServiceNow", { now });
  assert.equal(r.strikes, 1);
  const s1 = tasks.get(strikeId(t, 1));
  assert.match(s1.title, /^Strike 1 of 3: INC7/);
  assert.equal(s1.due_date, "2026-12-31");
  assert.equal(s1.label, "INC7");
  assert.equal(s1.list_id, "list1");
  r = await pushToTaskHawk(SN, [held], th, memory, "ServiceNow", { now });
  assert.equal(r.strikes, 0, "strike 2 waits for strike 1 to be ticked off");
  s1.completed = true;
  r = await pushToTaskHawk(SN, [held], th, memory, "ServiceNow", { now });
  assert.equal(r.strikes, 1);
  assert.equal(tasks.get(strikeId(t, 2)).due_date, "2027-01-04", "2 business days later");
  tasks.get(strikeId(t, 2)).completed = true;
  await pushToTaskHawk(SN, [held], th, memory, "ServiceNow", { now });
  assert.match(tasks.get(strikeId(t, 3)).title, /^Strike 3 of 3: .*resolve/);
  tasks.get(strikeId(t, 3)).completed = true;
  r = await pushToTaskHawk(SN, [held], th, memory, "ServiceNow", { now });
  assert.equal(r.strikes, 0, "no strike 4");
  // A new hold after the caller answers starts over; leaving the hold removes the open strike
  await pushToTaskHawk(SN, [{ ...t, state: "In Progress" }], th, memory, "ServiceNow", { now });
  assert.equal(memory[linkId(t)].strike, undefined);
  tasks.delete(strikeId(t, 1));
  await pushToTaskHawk(SN, [held], th, memory, "ServiceNow", { now });
  assert.ok(tasks.get(strikeId(t, 1)) && !tasks.get(strikeId(t, 1)).completed, "strike 1 again");
  await pushToTaskHawk(SN, [{ ...t, active: false, state: "Resolved" }], th, memory, "ServiceNow", { now });
  assert.equal(tasks.get(strikeId(t, 1)).deleted, true, "open strike removed when the ticket is resolved");
  // Turned off: none
  const { th: th4, tasks: tasks4 } = fakeTaskHawk();
  const m4 = {};
  await pushToTaskHawk(SN, [t], th4, m4, "ServiceNow", { now, strikes: false });
  await pushToTaskHawk(SN, [held], th4, m4, "ServiceNow", { now, strikes: false });
  assert.equal([...tasks4.keys()].filter((k) => k.startsWith("sn-strike")).length, 0);
});

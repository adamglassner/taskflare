// TaskHawk for ServiceNow: runs in the browser, finds your ServiceNow and TaskHawk, and syncs every few minutes.
import { TABLES, readTable, readSlaDue, pushToTaskHawk, findTaskHawk, SignInError } from "./sync.js";

const DEFAULTS = {
  instance: "",            // https://yourcompany.service-now.com
  tables: ["incident", "sc_req_item", "sc_task"],
  listName: "ServiceNow",
  token: "",               // from TaskHawk, after you allow the extension
  port: 0,
  memory: {},              // what was last sent per ticket
  status: "new",           // new, ok, sign-in, no-taskhawk, not-linked, asking, refused, error
  message: "",
  method: "",
  lastSync: 0,
  lastCounts: null,
  slaWarnHours: 2,         // 1.7: remind me this many hours before a ticket's SLA runs out (0 = off)
  strikes: true,           // 1.7: three-strike follow-up tasks when a ticket is waiting on the caller
};

const get = async () => ({ ...DEFAULTS, ...(await chrome.storage.local.get(null)) });
const set = (o) => chrome.storage.local.set(o);

chrome.runtime.onInstalled.addListener(() => {
  chrome.alarms.create("sync", { periodInMinutes: 1, delayInMinutes: 0.5 });
});
chrome.runtime.onStartup.addListener(() => {
  chrome.alarms.create("sync", { periodInMinutes: 1, delayInMinutes: 0.5 });
});
chrome.alarms.onAlarm.addListener((a) => { if (a.name === "sync") syncNow(); });

// 1.6: every minute (was 5), right after you open or change a ticket, and a second look a bit later
// (ServiceNow can take a few seconds to show a change in its exports).
let lastSeenSync = 0;
let soonTimer = null, laterTimer = null;
function syncSoon() {
  clearTimeout(soonTimer);
  clearTimeout(laterTimer);
  soonTimer = setTimeout(() => syncNow(), 3000);
  laterTimer = setTimeout(() => syncNow(), 20000);
}
chrome.runtime.onMessage.addListener((msg, sender, reply) => {
  (async () => {
    if (msg.type === "seen-instance") {
      // A ServiceNow page was opened: remember the address the first time, and sync (at most once a minute).
      const s = await get();
      if (!s.instance) await set({ instance: msg.origin });
      if (Date.now() - lastSeenSync > 15_000 && (s.instance || msg.origin) === msg.origin) { lastSeenSync = Date.now(); syncNow(); }
      reply({ ok: true });
    } else if (msg.type === "ticket-changed") {
      // You saved, resolved or closed something in ServiceNow
      const s = await get();
      if (s.instance === msg.origin) syncSoon();
      reply({ ok: true });
    } else if (msg.type === "sync") {
      reply(await syncNow());
    } else if (msg.type === "link") {
      reply(await linkWithTaskHawk());
    } else if (msg.type === "save") {
      await set(msg.settings);
      reply(await get());
    } else if (msg.type === "state") {
      reply(await get());
    } else if (msg.type === "forget") {
      await chrome.storage.local.clear();
      reply(await get());
    }
  })();
  return true;
});

// ---------- TaskHawk ----------

async function taskHawk(s) {
  // 1.4.1: send the token, or TaskHawk can't say it knows this extension ("doesn't know this extension any more")
  const ports = [...new Set([s.port, 47812, 47813, 47814, 47815, 47816, 47817, 47818, 47819].filter(Boolean))];
  const found = await findTaskHawk(fetch, ports, s.token);
  if (found && found.port !== s.port) await set({ port: found.port });
  return found;
}

function thClient(port, token) {
  return async (method, path, body) => {
    const res = await fetch(`http://127.0.0.1:${port}/link/${path}`, {
      method,
      signal: AbortSignal.timeout(15000), // 1.7.1: never wait forever on TaskHawk
      headers: { "Content-Type": "application/json", ...(token ? { Authorization: `Bearer ${token}` } : {}) },
      body: body === undefined ? undefined : JSON.stringify(body),
    });
    let json = null;
    try { json = await res.json(); } catch { /* empty */ }
    return { status: res.status, body: json };
  };
}

async function linkWithTaskHawk() {
  const s = await get();
  const found = await taskHawk(s);
  if (!found) { await set({ status: "no-taskhawk", message: "Open TaskHawk (1.4 or newer) on this PC, then try again." }); return get(); }
  if (found.hello.linking === false) { await set({ status: "error", message: "Turn on Settings › Linked apps in TaskHawk." }); return get(); }
  await set({ status: "asking", message: "Choose Allow in TaskHawk." });
  try {
    const r = await thClient(found.port, "")("POST", "pair", { app: "ServiceNow" });
    if (r.status === 200 && r.body?.token) {
      await set({ token: r.body.token, status: "ok", message: "" });
      return syncNow();
    }
    await set({ status: r.status === 403 ? "refused" : "error", message: r.body?.error ?? `TaskHawk answered ${r.status}.` });
  } catch (e) {
    await set({ status: "no-taskhawk", message: "Couldn't reach TaskHawk." });
  }
  return get();
}

// ---------- ServiceNow ----------

/** Fetches a ServiceNow page with your session: inside an open ServiceNow tab if there is one, or from here. */
async function snGetter(instance) {
  const tabs = await chrome.tabs.query({ url: `${instance}/*` }).catch(() => []);
  const tab = tabs.find((t) => !t.discarded && t.status === "complete");
  // 1.7.1: every read gives up after 45 seconds, so one slow page can't hold up the sync for good
  const LIMIT = 45000;
  const late = (what) => new Promise((_, no) => setTimeout(() => no(new Error(what)), LIMIT + 2000));
  let useTab = !!tab;
  return async (url) => {
    if (useTab) {
      try {
        const [res] = await Promise.race([
          chrome.scripting.executeScript({
            target: { tabId: tab.id },
            func: async (u, ms) => {
              const r = await fetch(u, { credentials: "include", signal: AbortSignal.timeout(ms), headers: { Accept: "application/json, text/csv, */*" } });
              return { status: r.status, type: r.headers.get("content-type") ?? "", text: await r.text() };
            },
            args: [url, LIMIT],
          }),
          late("tab"),
        ]);
        if (res?.result) return res.result;
      } catch { useTab = false; /* the tab went away or is stuck: fetch from here */ }
    }
    const r = await fetch(url, { credentials: "include", signal: AbortSignal.timeout(LIMIT), headers: { Accept: "application/json, text/csv, */*" } });
    return { status: r.status, type: r.headers.get("content-type") ?? "", text: await r.text() };
  };
}

let running = null;
let runningSince = 0;

/** What the sync is doing right now, shown in the popup. */
const step = (text) => set({ step: text, stepAt: Date.now() }).catch(() => {});

async function syncNow() {
  // 1.7.1: a sync that's been going for over 3 minutes is stuck; start a fresh one instead of waiting on it
  if (running && Date.now() - runningSince < 180000) return running;
  runningSince = Date.now();
  let mine;
  mine = running = Promise.race([(async () => {
    const s = await get();
    try {
      if (!s.instance) { await set({ status: "new", message: "Open your ServiceNow in this browser, or type its address below." }); return get(); }
      if (!(await chrome.permissions.contains({ origins: [`${s.instance}/*`] }))) {
        await set({ status: "error", message: `The extension isn't allowed to read ${new URL(s.instance).host} yet. Click Save below to allow it.` });
        return get();
      }
      await step("Looking for TaskHawk…");
      const found = await taskHawk(s);
      if (!found) { await set({ status: "no-taskhawk", message: "TaskHawk isn't answering on this PC. If it's open, check TaskHawk › Settings › Linked apps." }); return get(); }
      if (!s.token || !found.hello.paired) { await set({ status: "not-linked", message: s.token ? "TaskHawk doesn't know this extension any more. Link again." : "" }); return get(); }

      const get_ = await snGetter(s.instance);
      const tickets = [];
      const methods = new Set();
      // All the tables at once, each starting with the way that worked last time
      const tables = s.tables.filter((t) => TABLES[t]);
      const ways = { ...(s.ways ?? {}) };
      await step("Reading your tickets from ServiceNow…");
      const results = await Promise.all(tables.map((table) => readTable(s.instance, table, get_, ways[table])));
      results.forEach(({ method, tickets: list }, i) => {
        methods.add(method);
        ways[tables[i]] = method;
        tickets.push(...list);
      });
      await set({ ways });
      // A due date from the SLA when the ticket has none
      const warn = s.slaWarnHours ?? 2;
      if ((s.slaDue !== false && tickets.some((t) => t.active && !t.due)) || (warn > 0 && tickets.some((t) => t.active))) {
        await step("Reading SLAs…");
        const sla = await readSlaDue(s.instance, get_).catch(() => ({}));
        for (const t of tickets) {
          if (!sla[t.sysId]) continue;
          if (!t.due && s.slaDue !== false) t.due = sla[t.sysId].due;
          t.slaAt = sla[t.sysId].at;
        }
      }
      const memory = s.memory ?? {};
      await step(`Sending ${tickets.length} ticket${tickets.length === 1 ? "" : "s"} to TaskHawk…`);
      const counts = await pushToTaskHawk(s.instance, tickets, thClient(found.port, s.token), memory, s.listName || "ServiceNow", { slaWarnHours: warn, strikes: s.strikes !== false });
      const open = tickets.filter((t) => t.active).length;
      await set({ memory, status: "ok", message: "", method: [...methods].join(", "), lastSync: Date.now(), lastCounts: { ...counts, open } });
    } catch (e) {
      const where = (await get()).step || "";
      if (e instanceof SignInError) await set({ status: "sign-in", message: e.message });
      else if (e?.name === "TimeoutError" || e?.name === "AbortError") await set({ status: "error", message: `Timed out ${where ? "while " + where.replace(/…$/, "").toLowerCase() : ""}. It tries again in a minute.` });
      else await set({ status: "error", message: (where ? where.replace(/…$/, "") + ": " : "") + (e?.message ?? String(e)) });
    }
    await set({ step: "" });
    return get();
  })(), new Promise((ok) => setTimeout(async () => {
    const where = (await get()).step || "";
    await set({ status: "error", message: `Sync took too long${where ? " (" + where.replace(/…$/, "").toLowerCase() + ")" : ""}. It tries again in a minute.`, step: "" });
    ok(get());
  }, 170000))]);
  try { return await mine; } finally { if (running === mine) running = null; }
}

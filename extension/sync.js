// TaskHawk for ServiceNow: the sync itself, with no browser APIs, so the same code runs in the extension and in the tests.
//
// ServiceNow → TaskHawk only. Tickets assigned to you (incidents, requested items and catalog tasks) become TaskHawk
// tasks in a "ServiceNow" list. When a ticket is closed its task is ticked off. Nothing is ever sent to ServiceNow.
//
// No ServiceNow API account is needed: tickets are read through your own signed-in browser session, the same way
// ServiceNow's own pages export a list (JSONv2, or the CSV export when JSONv2 is turned off).

export const TABLES = {
  incident: { label: "Incidents", kind: "incident" },
  sc_req_item: { label: "Requested items", kind: "ritm" },
  sc_task: { label: "Catalog tasks", kind: "sctask" },
};

const FIELDS = ["sys_id", "number", "short_description", "active", "state", "priority", "due_date", "sys_updated_on"];

// "Me" (the dynamic filter ServiceNow's own "Assigned to is (dynamic) Me" uses), open tickets plus ones closed in the
// last 14 days (so their tasks get ticked off).
const ME = "assigned_toDYNAMIC90d1921e5f510100a9ad2572f2b477fe";
export const QUERY = `${ME}^active=true^NQ${ME}^active=false^sys_updated_onRELATIVEGE@dayofweek@ago@14^ORDERBYDESCsys_updated_on`;

export class SignInError extends Error {}

/** Reads one table's tickets. get(url) → { status, type, text } fetched with the browser's ServiceNow session. */
export async function readTable(instance, table, get, prefer = "") {
  const q = encodeURIComponent(QUERY);
  const statuses = {};
  const tryJson = async () => {
    const json = await get(`${instance}/${table}.do?JSONv2&sysparm_action=getRecords&sysparm_record_count=250&sysparm_query=${q}`);
    statuses.json = json.status;
    if (looksLikeSignIn(json)) throw new SignInError("Sign in to ServiceNow in this browser.");
    if (json.status === 200 && json.text.trim().startsWith("{")) {
      try {
        const data = JSON.parse(json.text);
        if (Array.isArray(data.records)) return { method: "JSONv2", tickets: data.records.map((r) => fromRecord(table, r)) };
      } catch { /* not JSON */ }
    }
    return null;
  };
  const tryCsv = async () => {
    const csv = await get(`${instance}/${table}_list.do?CSV&sysparm_default_export_fields=all&sysparm_fields=${FIELDS.join(",")}&sysparm_query=${q}`);
    statuses.csv = csv.status;
    if (looksLikeSignIn(csv)) throw new SignInError("Sign in to ServiceNow in this browser.");
    if (csv.status === 200 && !csv.text.trimStart().startsWith("<")) {
      const rows = parseCsv(csv.text);
      if (rows.length > 0) {
        const head = rows[0].map((h) => h.trim().toLowerCase());
        const col = (r, name) => r[head.indexOf(name)] ?? "";
        if (head.includes("number")) {
          return {
            method: "CSV export",
            tickets: rows.slice(1).filter((r) => r.length > 1).map((r) => fromRecord(table, Object.fromEntries(FIELDS.map((f) => [f, col(r, f)])))),
          };
        }
      }
    }
    return null;
  };
  // 1.6: start with the way that worked last time (saves a round trip when JSONv2 is off)
  const order = prefer === "CSV export" ? [tryCsv, tryJson] : [tryJson, tryCsv];
  for (const attempt of order) {
    const r = await attempt();
    if (r) return r;
  }
  const json = { status: statuses.json }, csv = { status: statuses.csv };
  throw new Error(`ServiceNow didn't let this browser read ${TABLES[table]?.label ?? table} (JSONv2 answered ${json.status}, the CSV export ${csv.status}). Your ServiceNow may have both turned off.`);
}

function looksLikeSignIn(res) {
  return res.status === 401 || /<form[^>]+login|login\.do|name="user_name"|sso|saml/i.test(res.text.slice(0, 4000)) && res.text.trimStart().startsWith("<");
}

// ServiceNow's usual state names (JSONv2 gives the number, the CSV export gives the name).
const STATES = {
  incident: { 1: "New", 2: "In Progress", 3: "On Hold", 6: "Resolved", 7: "Closed", 8: "Canceled" },
  sc_req_item: { "-5": "Pending", 1: "Open", 2: "Work in Progress", 3: "Closed Complete", 4: "Closed Incomplete", 7: "Closed Skipped" },
  sc_task: { "-5": "Pending", 1: "Open", 2: "Work in Progress", 3: "Closed Complete", 4: "Closed Incomplete", 7: "Closed Skipped" },
};

/** "2" → "In Progress" (incident); names stay as they are; "" → "". */
export function stateName(table, raw) {
  const s = String(raw ?? "").trim();
  if (!s) return "";
  if (/^-?\d+$/.test(s)) return STATES[table]?.[s] ?? "";
  return s;
}

function fromRecord(table, r) {
  const v = (x) => (x && typeof x === "object" ? x.value ?? x.display_value ?? "" : x ?? "");
  const priority = parseInt(String(v(r.priority)).trim(), 10);
  return {
    table,
    sysId: String(v(r.sys_id)),
    number: String(v(r.number)),
    title: String(v(r.short_description)).trim(),
    active: /^(true|1|yes)$/i.test(String(v(r.active)).trim()),
    priority: Number.isFinite(priority) ? priority : null,
    due: toDate(String(v(r.due_date))),
    state: stateName(table, v(r.state)),
  };
}

/**
 * When each of your tickets' SLAs runs out (the earliest active one), by ticket sys_id: { sys1: "2026-12-30" }.
 * Used as the task's due date when the ticket has none. Quietly returns {} if your ServiceNow doesn't allow it.
 */
export async function readSlaDue(instance, get) {
  const q = encodeURIComponent(`active=true^task.${ME}^ORDERBYplanned_end_time`);
  try {
    const res = await get(`${instance}/task_sla.do?JSONv2&sysparm_action=getRecords&sysparm_record_count=500&sysparm_query=${q}`);
    if (res.status !== 200 || !res.text.trim().startsWith("{")) return {};
    const data = JSON.parse(res.text);
    const out = {};
    for (const r of data.records ?? []) {
      const task = typeof r.task === "object" ? r.task?.value : r.task;
      const end = toDate(String((typeof r.planned_end_time === "object" ? r.planned_end_time?.value : r.planned_end_time) ?? ""));
      if (task && end && (!out[task] || end < out[task])) out[task] = end;
    }
    return out;
  } catch { return {}; }
}

/** The task's tag in TaskHawk: the ticket number and its state, "INC0012345 · In Progress". */
export const ticketLabel = (t) => (t.state ? `${t.number} · ${t.state}` : t.number);

/** "2026-12-30 17:00:00" → "2026-12-30"; other formats (display values) → null unless they start with a date. */
function toDate(s) {
  const m = /^(\d{4})-(\d{2})-(\d{2})/.exec(s.trim());
  return m ? `${m[1]}-${m[2]}-${m[3]}` : null;
}

export function parseCsv(text) {
  const rows = [];
  let row = [], cell = "", quoted = false;
  for (let i = 0; i < text.length; i++) {
    const c = text[i];
    if (quoted) {
      if (c === '"' && text[i + 1] === '"') { cell += '"'; i++; }
      else if (c === '"') quoted = false;
      else cell += c;
    } else if (c === '"') quoted = true;
    else if (c === ",") { row.push(cell); cell = ""; }
    else if (c === "\n" || c === "\r") {
      if (c === "\r" && text[i + 1] === "\n") i++;
      row.push(cell); rows.push(row); row = []; cell = "";
    } else cell += c;
  }
  if (cell.length || row.length) { row.push(cell); rows.push(row); }
  return rows.filter((r) => !(r.length === 1 && r[0] === ""));
}

export const linkId = (t) => `sn:${t.table}:${t.sysId}`;
export const ticketUrl = (instance, t) => `${instance}/nav_to.do?uri=${encodeURIComponent(`${t.table}.do?sys_id=${t.sysId}`)}`;
export const taskTitle = (t) => (t.title ? `${t.number}: ${t.title}` : t.number);

/**
 * Sends tickets to TaskHawk. th(method, path, body) → { status, body } (TaskHawk's linked-apps API).
 * memory: what was last sent per ticket ({ [linkId]: { active, title, due, important, gone } }), changed in place.
 * Only changes in ServiceNow are sent, so ticking a task off in TaskHawk sticks until the ticket itself changes.
 */
export async function pushToTaskHawk(instance, tickets, th, memory, listName = "ServiceNow") {
  const result = { added: 0, closed: 0, updated: 0, reopened: 0 };
  let listId = null;
  for (const t of tickets) {
    if (!t.sysId || !t.number) continue;
    const id = linkId(t);
    const was = memory[id];
    const important = t.priority != null && t.priority <= 2;
    if (was?.gone) continue; // the task was deleted in TaskHawk: leave it deleted
    if (!was) {
      if (!t.active) continue; // don't bring in tickets that were already closed
      if (listId == null) {
        const l = await th("POST", "lists", { name: listName });
        listId = l.status === 200 ? l.body.id : "";
      }
      const r = await th("PUT", `tasks/${encodeURIComponent(id)}`, {
        title: taskTitle(t), completed: false, list_id: listId, label: ticketLabel(t), url: ticketUrl(instance, t),
        due_date: t.due, important, create: true,
      });
      if (r.status === 200 || r.status === 201) {
        memory[id] = { active: true, title: t.title, due: t.due, important, state: t.state };
        if (r.status === 201) result.added++;
      }
      continue;
    }
    const body = {};
    if (was.active !== t.active) {
      body.completed = !t.active;
      if (t.active) result.reopened++; else result.closed++;
    }
    if (was.title !== t.title) body.title = taskTitle(t);
    if ((was.due ?? null) !== (t.due ?? null)) body.due_date = t.due;
    if (was.important !== important) body.important = important;
    if ((was.state ?? "") !== (t.state ?? "") && t.state) body.label = ticketLabel(t);
    if (Object.keys(body).length === 0) continue;
    const r = await th("PUT", `tasks/${encodeURIComponent(id)}`, body);
    if (r.status === 410) { memory[id] = { ...was, gone: true }; continue; }
    if (r.status === 200) {
      memory[id] = { active: t.active, title: t.title, due: t.due, important, state: t.state };
      if (!("completed" in body)) result.updated++;
    }
  }
  return result;
}

/**
 * Finds TaskHawk on this PC (its linked-apps server listens on localhost, port 47812 or one of the next few).
 * With the token, hello.paired says whether TaskHawk still knows this extension.
 */
export async function findTaskHawk(fetchFn, ports = [47812, 47813, 47814, 47815, 47816, 47817, 47818, 47819], token = "") {
  for (const port of ports) {
    try {
      const res = await fetchFn(`http://127.0.0.1:${port}/link/hello`, {
        signal: AbortSignal.timeout(1500),
        headers: token ? { Authorization: `Bearer ${token}` } : {},
      });
      if (res.ok) {
        const hello = await res.json();
        if (hello.app === "TaskHawk") return { port, hello };
      }
    } catch { /* next */ }
  }
  return null;
}

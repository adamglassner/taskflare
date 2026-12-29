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
};

const get = async () => ({ ...DEFAULTS, ...(await chrome.storage.local.get(null)) });
const set = (o) => chrome.storage.local.set(o);

chrome.runtime.onInstalled.addListener(() => {
  chrome.alarms.create("sync", { periodInMinutes: 5, delayInMinutes: 1 });
});
chrome.runtime.onStartup.addListener(() => {
  chrome.alarms.create("sync", { periodInMinutes: 5, delayInMinutes: 1 });
});
chrome.alarms.onAlarm.addListener((a) => { if (a.name === "sync") syncNow(); });

let lastSeenSync = 0;
chrome.runtime.onMessage.addListener((msg, sender, reply) => {
  (async () => {
    if (msg.type === "seen-instance") {
      // A ServiceNow page was opened: remember the address the first time, and sync (at most once a minute).
      const s = await get();
      if (!s.instance) await set({ instance: msg.origin });
      if (Date.now() - lastSeenSync > 60_000 && (s.instance || msg.origin) === msg.origin) { lastSeenSync = Date.now(); syncNow(); }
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
  return async (url) => {
    if (tab) {
      try {
        const [res] = await chrome.scripting.executeScript({
          target: { tabId: tab.id },
          func: async (u) => {
            const r = await fetch(u, { credentials: "include", headers: { Accept: "application/json, text/csv, */*" } });
            return { status: r.status, type: r.headers.get("content-type") ?? "", text: await r.text() };
          },
          args: [url],
        });
        if (res?.result) return res.result;
      } catch { /* the tab went away: fetch from here */ }
    }
    const r = await fetch(url, { credentials: "include", headers: { Accept: "application/json, text/csv, */*" } });
    return { status: r.status, type: r.headers.get("content-type") ?? "", text: await r.text() };
  };
}

let running = null;

async function syncNow() {
  if (running) return running;
  running = (async () => {
    const s = await get();
    try {
      if (!s.instance) { await set({ status: "new", message: "Open your ServiceNow in this browser, or type its address below." }); return get(); }
      if (!(await chrome.permissions.contains({ origins: [`${s.instance}/*`] }))) {
        await set({ status: "error", message: `The extension isn't allowed to read ${new URL(s.instance).host} yet. Click Save below to allow it.` });
        return get();
      }
      const found = await taskHawk(s);
      if (!found) { await set({ status: "no-taskhawk", message: "TaskHawk isn't running on this PC. Your tickets go across when it is." }); return get(); }
      if (!s.token || !found.hello.paired) { await set({ status: "not-linked", message: s.token ? "TaskHawk doesn't know this extension any more. Link again." : "" }); return get(); }

      const get_ = await snGetter(s.instance);
      const tickets = [];
      const methods = new Set();
      for (const table of s.tables.filter((t) => TABLES[t])) {
        const { method, tickets: list } = await readTable(s.instance, table, get_);
        methods.add(method);
        tickets.push(...list);
      }
      // A due date from the SLA when the ticket has none
      if (s.slaDue !== false && tickets.some((t) => t.active && !t.due)) {
        const sla = await readSlaDue(s.instance, get_);
        for (const t of tickets) if (!t.due && sla[t.sysId]) t.due = sla[t.sysId];
      }
      const memory = s.memory ?? {};
      const counts = await pushToTaskHawk(s.instance, tickets, thClient(found.port, s.token), memory, s.listName || "ServiceNow");
      const open = tickets.filter((t) => t.active).length;
      await set({ memory, status: "ok", message: "", method: [...methods].join(", "), lastSync: Date.now(), lastCounts: { ...counts, open } });
    } catch (e) {
      if (e instanceof SignInError) await set({ status: "sign-in", message: e.message });
      else await set({ status: "error", message: e?.message ?? String(e) });
    }
    return get();
  })();
  try { return await running; } finally { running = null; }
}

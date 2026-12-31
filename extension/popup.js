const $ = (id) => document.getElementById(id);
const send = (msg) => chrome.runtime.sendMessage(msg);
let state = null;

const LOOK = {
  new: ["Set up", "", "Open your ServiceNow in this browser, or type its address below."],
  ok: ["Up to date", "ok", ""],
  "sign-in": ["Sign in to ServiceNow", "warn", ""],
  "no-taskhawk": ["TaskHawk isn't running", "warn", ""],
  "not-linked": ["Not linked with TaskHawk yet", "warn", "TaskHawk asks you to allow it the first time."],
  asking: ["Waiting for TaskHawk…", "busy", ""],
  refused: ["TaskHawk didn't allow it", "bad", "Try again and choose Allow in TaskHawk."],
  error: ["Something went wrong", "bad", ""],
};

function time(ms) {
  return new Date(ms).toLocaleTimeString([], { hour: "numeric", minute: "2-digit" });
}

function render(s) {
  state = s;
  const [title, tone, hint] = LOOK[s.status] ?? LOOK.error;
  $("statusTitle").textContent = title;
  $("dot").className = "dot " + tone;
  let text = s.message || hint;
  if (s.status === "ok" && s.lastSync) text = `Checked at ${time(s.lastSync)}` + (s.method ? ` · read with ${s.method}` : "");
  $("statusText").textContent = text;
  const c = s.lastCounts;
  $("stats").hidden = !(s.status === "ok" && c);
  if (c) $("stats").innerHTML = `<div class="stat"><b>${c.open}</b><span>open tickets</span></div><div class="stat"><b>${c.added}</b><span>new tasks</span></div><div class="stat"><b>${c.closed}</b><span>ticked off</span></div>`;
  const btn = $("mainBtn");
  btn.disabled = s.status === "asking";
  btn.textContent = s.status === "not-linked" || s.status === "refused" ? "Link with TaskHawk" : s.status === "sign-in" ? "Open ServiceNow" : "Sync now";
  if (document.activeElement !== $("instance")) $("instance").value = s.instance || "";
  if (document.activeElement !== $("listName")) $("listName").value = s.listName || "ServiceNow";
  for (const box of document.querySelectorAll(".check input[value]")) box.checked = s.tables.includes(box.value);
  $("slaWarn").value = String(s.slaWarnHours ?? 2);
  $("strikes").checked = s.strikes !== false;
}

$("mainBtn").addEventListener("click", async () => {
  if (state.status === "sign-in" && state.instance) { chrome.tabs.create({ url: state.instance }); return; }
  $("mainBtn").disabled = true;
  $("mainBtn").textContent = state.status === "not-linked" || state.status === "refused" ? "Waiting for TaskHawk…" : "Syncing…";
  render(await send({ type: state.status === "not-linked" || state.status === "refused" ? "link" : "sync" }));
});

// 1.7.1: show what the sync is doing while it runs
chrome.storage.onChanged.addListener((ch) => {
  const v = ch.step && ch.step.newValue;
  const btn = $("mainBtn");
  if (v && btn.disabled) btn.textContent = v;
});

$("saveBtn").addEventListener("click", async () => {
  let instance = $("instance").value.trim().replace(/\/+$/, "");
  if (instance && !/^https:\/\//i.test(instance)) instance = "https://" + instance.replace(/^http:\/\//i, "");
  if (instance) {
    try { instance = new URL(instance).origin; } catch { $("saved").textContent = "That address doesn't look right."; return; }
    // Asked here, from the click: Chrome only asks for a new site from a button press.
    const ok = await chrome.permissions.request({ origins: [`${instance}/*`] });
    if (!ok) { $("saved").textContent = "The extension needs permission to read that site."; return; }
  }
  const tables = [...document.querySelectorAll(".check input[value]")].filter((b) => b.checked).map((b) => b.value);
  render(await send({ type: "save", settings: { instance, tables, listName: $("listName").value.trim() || "ServiceNow", slaWarnHours: Number($("slaWarn").value), strikes: $("strikes").checked } }));
  $("saved").textContent = "Saved";
  setTimeout(() => ($("saved").textContent = ""), 2000);
  render(await send({ type: "sync" }));
});

$("forgetBtn").addEventListener("click", async () => {
  if (!confirm("Unlink from TaskHawk and forget your ServiceNow address and settings? Tasks already in TaskHawk stay there.")) return;
  render(await send({ type: "forget" }));
});

(async () => {
  render(await send({ type: "state" }));
  if (state.status !== "asking") render(await send({ type: "sync" }));
})();

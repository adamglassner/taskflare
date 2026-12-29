// Tells the extension which ServiceNow this is when you open it, and when you save, resolve or close a ticket,
// so it syncs right away instead of waiting for the next minute. It doesn't read the ticket or the page's text:
// it only notices clicks on buttons like Save, Update, Resolve and Close, and page changes in Workspace.
const send = (type) => chrome.runtime.sendMessage({ type, origin: location.origin }).catch(() => {});
send("seen-instance");

const WORDS = /^(save|update|submit|resolve|close|close task|close complete|close incomplete|cancel|complete|reopen|assign to me|accept|reject|propose solution)$/i;

function changed() {
  send("ticket-changed");
}

// Classic forms (incident.do, sc_task.do…): the form's buttons and submits
document.addEventListener("click", (e) => {
  const el = e.target instanceof Element ? e.target.closest("button, input[type=submit], input[type=button], a[role=button], [role=menuitem]") : null;
  if (!el) return;
  const label = (el.getAttribute("aria-label") || el.textContent || el.value || "").trim().replace(/\s+/g, " ");
  if (label && label.length < 40 && WORDS.test(label)) changed();
}, true);

// Workspace (single page): its buttons live in shadow roots, so look at the click's path too
document.addEventListener("click", (e) => {
  for (const el of e.composedPath()) {
    if (!(el instanceof Element)) continue;
    if (!/^(BUTTON|NOW-BUTTON|NOW-BUTTON-BARE|SN-RECORD-BUTTON)$/i.test(el.tagName) && el.getAttribute?.("role") !== "button") continue;
    const label = (el.getAttribute("aria-label") || el.getAttribute("label") || el.textContent || "").trim().replace(/\s+/g, " ");
    if (label && label.length < 40 && WORDS.test(label)) { changed(); break; }
  }
}, true);

// Ctrl+S / Ctrl+Enter save in many ServiceNow forms
document.addEventListener("keydown", (e) => {
  if ((e.ctrlKey || e.metaKey) && (e.key === "s" || e.key === "Enter")) changed();
}, true);

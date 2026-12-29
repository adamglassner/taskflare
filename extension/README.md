# TaskHawk for ServiceNow

A Chrome and Edge extension that turns the ServiceNow tickets assigned to you into TaskHawk tasks.

- **Incidents, requested items (RITM) and catalog tasks (SCTASK)** assigned to you become tasks in a **ServiceNow** list in TaskHawk, named like `INC0012345: Printer jammed`. Priority 1 and 2 tickets are marked important, and a due date comes across when the ticket has one.
- When a ticket is **closed**, its task is ticked off. If it's reopened, the task is unticked.
- Each task has **Open ticket**, which opens it in ServiceNow, and a tag with the ticket's number and state (`INC0012345 · In Progress`) that follows the ticket.
- Tickets without a due date take one from their SLA (when the SLA's breach time is readable), so tasks show when they're due.
- **One way only.** Nothing is ever sent to ServiceNow. Ticking off, renaming or deleting a task in TaskHawk doesn't change the ticket (and a task you delete isn't brought back).
- **No ServiceNow API account.** It reads your tickets through your own signed-in browser, the same way ServiceNow's own list export does (JSONv2, or the CSV export if JSONv2 is turned off). If you're signed out, it says so and waits.

It checks every 5 minutes, whenever you open ServiceNow, and when you click **Sync now**.

## Install

1. Install TaskHawk 1.4 or newer on the same PC, and open it.
2. Get the extension: in the Bytehawk Studio Launcher open **Browser Extensions** and install **TaskHawk for ServiceNow**, or download `TaskHawk-ServiceNow-<version>.zip` from the [latest TaskHawk release](https://github.com/adamglassner/taskflare/releases/latest) and unzip it.
3. In Chrome open `chrome://extensions` (in Edge, `edge://extensions`), turn on **Developer mode**, click **Load unpacked** and pick the folder.
4. Open your ServiceNow. The extension remembers its address (`https://yourcompany.service-now.com`). If your company uses its own address, type it in the extension and click **Save**.
5. Click the extension, then **Link with TaskHawk**, and choose **Allow** in TaskHawk.

Work PCs: your company may not allow extensions loaded this way, or personal apps on work devices. Check with IT if you're not sure.

## How it finds things

- ServiceNow: your session cookies, through an open ServiceNow tab when there is one. It only asks for tickets where **Assigned to is (dynamic) Me**: open ones, plus ones closed in the last 14 days.
- TaskHawk: its linked-apps server on this PC (`http://127.0.0.1:47812`), with a token TaskHawk gives the extension after you allow it. It can only see and change the tasks it added. Remove it any time in TaskHawk › Settings › Linked apps.

## Tests

`node --test extension/test/sync.test.mjs` (CI also runs them against a real TaskHawk).

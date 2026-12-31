# Changelog

## 1.7.1

- **TaskHawk for ServiceNow:** fixed Sync getting stuck on "Syncing…". One slow or stuck read could hold up every sync after it, including the one each minute. Now every read from ServiceNow gives up after 45 seconds and every call to TaskHawk after 15, a stuck sync is dropped after 3 minutes, and the popup shows what it's doing ("Reading your tickets from ServiceNow…", "Reading SLAs…", "Sending 12 tickets to TaskHawk…"). If something times out, it says which step.

## 1.7.0

- **Follow up**, a new section in the sidebar (it shows up once you have ServiceNow tickets). Tickets that haven't changed in ServiceNow for 3 business days land there, quietest first, with an orange "No update in 5 days" tag on the task everywhere else too. Change how long in Settings › Tickets and templates.
- **A timer on every task.** Start it in the task's details; starting one stops the one before. The time shows on the task, and goes into the weekly report and timesheet.
- **Weekly report:** ⋯ › Copy this week's report puts tickets closed (by type), what's still open with its state, and time worked on the clipboard, ready to paste into Teams or an email.
- **Timesheet:** ⋯ › Export this week's timesheet saves a CSV (hours per task per day) that opens in Excel or GridHawk.
- **Checklist templates:** ⋯ › Save as a template on any list, then ⋯ › New list from a template makes a new list with due dates counted from the start day you pick (a new hire's first day, say). Export a template to share it, and import one in Settings.
- **TaskHawk for ServiceNow 1.7:** sends when each ticket last changed (for Follow up), reminds you 2 hours before a ticket's SLA runs out (or 1 or 4, or off), and makes three-strike follow-up tasks when a ticket goes On Hold, Awaiting or Pending: "Strike 1 of 3" due today, the next one 2 business days after you tick off the last, removed when the caller answers. Both can be turned off in the extension.
- Linked apps that can see your tasks (SnipHawk) can now save notes on a task, start and stop its timer, get the weekly report, and make a list from a template.

## 1.6.0

- **Completed**, a new section in the sidebar under Tasks. Everything you check off moves there (ServiceNow tickets too, when they're closed or you tick them off), grouped into Today, Yesterday, Earlier this week, Earlier this month and Older, newest first, with the list each task came from. Uncheck one to put it back in its list. The sidebar shows how many you finished today, and the ⋯ menu has **Delete all completed tasks**.
- **TaskHawk for ServiceNow syncs faster:** it checks every minute (it was every 5), right after you click Save, Update, Resolve or Close on a ticket (in the classic forms and in Workspace), with a second look 20 seconds later, and whenever you open ServiceNow (at most every 15 seconds). It reads all three kinds of tickets at once, and starts with the export that worked last time. After updating, reload the extension in chrome://extensions.
- Lists no longer show their completed tasks underneath; a "3 completed · see them in Completed" row takes you there instead (you can hide it from the ⋯ menu). Search still shows completed matches.

## 1.5.0

- **Works with SnipHawk.** SnipHawk (the text expander) can link with TaskHawk too, and asks for a little more: to see your tasks (names, dates, lists) and tick them off. Then a ticket can become a task in one click, snippet reminders and logged calls land in TaskHawk, a snippet can list what's done on a ticket or today, and resolving a ticket in SnipHawk ticks off its tasks. TaskHawk says exactly what an app is asking for before you allow it, and Settings › Linked apps shows which apps can see your tasks.
- **TaskHawk for ServiceNow 1.5:** each task's tag shows the ticket's state ("INC0012345 · In Progress") and follows it as it changes, and tickets without a due date take one from their SLA.
- Linked apps can set a time on the due date and a reminder.

## 1.4.1

- **TaskHawk for ServiceNow:** fixed "TaskHawk doesn't know this extension any more" right after choosing Allow. The extension checked whether it was linked without showing TaskHawk its token, so TaskHawk always said no.

## 1.4.0

- **TaskHawk for ServiceNow**, a new Chrome and Edge extension (in the release as `TaskHawk-ServiceNow-1.4.0.zip`, and on the launcher's Browser Extensions page). Incidents, requested items and catalog tasks assigned to you in ServiceNow become tasks in a **ServiceNow** list, ticked off when the ticket is closed, with **Open ticket** to jump to it. It reads your tickets through your signed-in browser, so no ServiceNow API account is needed, and it never changes anything in ServiceNow. See [extension/README.md](extension/README.md).
- Linked apps can now set a task's due date, importance and notes, and link to a web page (https).
- Browser extensions can link with TaskHawk (after you allow them, like any app). Web pages still can't.

## 1.3.0

- **Linked apps.** Other Bytehawk apps on your PC can link their items to TaskHawk tasks. First up is **NoteHawk** 0.4: link a checklist item in a note and it becomes a task here. Ticking it off in either app ticks it off in the other, renaming it renames both, and NoteHawk shows the task's due date next to the line. Each app asks first ("Allow NoteHawk to link tasks?") and only ever sees the tasks it linked. Manage them in Settings › Linked apps.
- A linked task shows a little note tag in the list, and its details have **Open note** and **Unlink**.

## 1.2.0 (2026-11-29)

- **Taskflare is now TaskHawk.** New name, new program name (`TaskHawk.exe`) and release files. Updating keeps your tasks, lists and settings: they move from `%APPDATA%\Taskflare` to `%APPDATA%\TaskHawk` the first time TaskHawk starts, and the installer removes the old Taskflare program and shortcuts.
- **Sync with your own TaskHawk Server.** The new *Sync & devices* page signs in to (or creates an account on) a TaskHawk Server you run yourself, keeps your tasks and lists the same on all your PCs, and shows your devices. Everything is end-to-end encrypted with your password before it leaves the PC. A recovery key gets you back in if you forget the password. Without a server TaskHawk works as before, with everything saved on this PC.
- **TaskHawk Server** (new, released separately as `server-v1.0.0`): Windows installer, Docker image, or Linux service, with a web panel for accounts, invites, devices and backups. Also on the *Bytehawk Servers* page of the Bytehawk Studio Launcher.
- A fresh, polished look in the Bytehawk style: a dark sidebar with a status card, Dark mode and Settings at the bottom, big page titles, rounded white cards, a status bar, and new floating dialogs that dim the window behind them.

## 1.1.1 (2026-11-11)

- Fixed the date picker and the lightbulb suggestions showing boxes instead of text.

## 1.1.0 (2026-11-11)

- Works with more AI assistants: Claude, ChatGPT, Gemini, Grok and Meta's Muse can connect as a custom connector, and Siri can add tasks through an Apple Shortcut. Settings › AI assistants has step-by-step setup for each one, with its own link.
- Tasks added by an assistant now say which one added them (Claude, ChatGPT, Siri…), and the sidebar list is now "Added by AI".
- A sound when you check off a task, with four to choose from (Chime, Ding, Pop, Bubble). Turn it on or off in Settings › General.
- Alexa isn't supported yet: Amazon doesn't let people connect their own apps to Alexa+.

## 1.0.0 (2026-11-11)

First release of TaskHawk, a free and open-source to-do list for Windows 10 and 11 by Bytehawk Studio.

- My Day, Important, Planned (grouped into Earlier, Today, Tomorrow, This week and Later) and Tasks, like Microsoft To Do, plus your own lists with a colour and an icon. Unlimited tasks and lists.
- Todoist-style quick add: type "Call mom tomorrow 5pm #Personal p1" and TaskHawk sets the date, time, list and priority. Also understands "every monday", "next week", "in 3 days", "nov 20", @labels and * for important.
- Details pane for each task: steps, My Day, reminders, due date and time, repeat, priority, list, labels and notes.
- Reminders pop up in the corner of the screen with Complete and Snooze, even when the window is closed (TaskHawk keeps running in the notification area).
- Repeating tasks (daily, weekdays, weekly, monthly, yearly), priorities, stars, sorting, search, drag to reorder and drag onto a list to move.
- Lightbulb suggestions for My Day: overdue, due soon and recently added tasks.
- Muse AI connector: lets Meta's Muse add, read and tick off your tasks. Built-in MCP server and JSON API with a secret key, plus a one-click public link through a free Cloudflare quick tunnel.
- Light and Dark mode (or follow Windows) with six accent colours.
- Saved on your PC with a daily backup; export and import. Every task has the ids and timestamps a future mobile sync needs.
- Installer (with a "just for me" option) and a portable zip. Available in the Bytehawk Studio Launcher.

using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using TaskHawk.Models;

namespace TaskHawk.Services;

/// <summary>
/// Linked apps: a small private web server on this PC (localhost only) that lets other Bytehawk apps, such as NoteHawk,
/// link their own items to TaskHawk tasks and keep them matched both ways.
///
/// An app asks to link with POST /link/pair; TaskHawk asks the person ("Allow NoteHawk to link tasks?") and, if they
/// say yes, hands back a token. Every other call needs that token (Authorization: Bearer …). An app only ever sees and
/// changes the tasks it linked itself, plus the names of your lists.
///
/// The address is written to %APPDATA%\TaskHawk\linking.json (port, TaskHawk.exe path, version) so apps can find
/// TaskHawk, and start it in the background when it isn't running.
///
///   GET    /link/hello                     → { app, version, paired }            (no token needed)
///   POST   /link/pair     { app }          → { token }  after the person allows it (403 if they don't)
///   GET    /link/lists                     → [ { id, name, color } ]
///   POST   /link/lists    { name }         → the list with that name (made if it doesn't exist)
///   GET    /link/tasks                     → every task linked to this app, including deleted ones
///   PUT    /link/tasks/{linkId} { title, completed, list_id?, label?, url?, due_date?, important?, notes?, create? }  → the task (410 if it was deleted)
///   DELETE /link/tasks/{linkId}[?keep=true] → deletes the task (or with keep=true just unlinks it)
///   POST   /link/show/{linkId}             → shows the task in TaskHawk
///
/// 1.5: an app can ask for more when it links ({ app, see_all: true }), and the person is told so. Then it may also use
///   GET    /link/all?label=&due=today&done=today → your tasks, any app's (title, dates, list, label), read only
///   POST   /link/complete?label=INC0012345 → ticks off the open tasks for that label (or whose title starts with it)
/// and PUT /link/tasks/{linkId} takes due_time ("14:30") and reminder ("2026-12-30T09:00") too.
/// </summary>
public static class LinkServer
{
    private static WebApplication _app;

    public static bool IsRunning { get; private set; }
    public static int Port { get; private set; }
    public static string Error { get; private set; }
    public static event Action StatusChanged;

    /// <summary>Asks the person whether an app may link (set by the main window). Returns true to allow.</summary>
    public static Func<string, Task<bool>> AskToAllow { get; set; }

    /// <summary>True while asking about an app that wants to see all tasks (so the question can say so).</summary>
    public static bool AskingForAll { get; private set; }

    /// <summary>Shows a linked task (set by the main window).</summary>
    public static Action<TaskItem> Show { get; set; }

    /// <summary>For CI: approve link requests without asking (TASKHAWK_AUTO_ALLOW_LINKS=1).</summary>
    private static bool AutoAllow => Environment.GetEnvironmentVariable("TASKHAWK_AUTO_ALLOW_LINKS") == "1";

    public static string InfoFile => Path.Combine(SettingsService.Folder, "linking.json");

    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };
    private static readonly SemaphoreSlim PairGate = new(1, 1);

    public static async Task StartAsync(int port)
    {
        await StopAsync();
        Error = null;
        // The usual port, or the next free one; apps read the one in use from linking.json.
        for (int p = port; p < port + 8 && !IsRunning; p++)
        {
            try
            {
                var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory, EnvironmentName = "Production" });
                builder.Logging.ClearProviders();
                builder.WebHost.ConfigureKestrel(o =>
                {
                    o.ListenLocalhost(p);
                    o.Limits.MaxRequestBodySize = 256 * 1024;
                    o.AddServerHeader = false;
                });
                var app = builder.Build();
                app.Run(Handle);
                await app.StartAsync();
                _app = app;
                Port = p;
                IsRunning = true;
            }
            catch (Exception ex)
            {
                Error = ex.Message;
            }
        }
        if (IsRunning)
        {
            Error = null;
            WriteInfo();
        }
        else Error = "Couldn't start: ports " + port + "–" + (port + 7) + " are all in use.";
        StatusChanged?.Invoke();
    }

    public static async Task StopAsync()
    {
        var app = _app;
        _app = null;
        IsRunning = false;
        if (app != null)
        {
            try { using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2)); await app.StopAsync(cts.Token); } catch { }
            try { await app.DisposeAsync(); } catch { }
            WriteInfo();
        }
        StatusChanged?.Invoke();
    }

    /// <summary>Tells other apps where TaskHawk is. Kept when TaskHawk closes (port 0) so they can still start it.</summary>
    private static void WriteInfo()
    {
        if (App.IsSelfTest && Environment.GetEnvironmentVariable("TASKHAWK_LINK_INFO") != "1") return;
        try
        {
            Directory.CreateDirectory(SettingsService.Folder);
            var info = new JsonObject
            {
                ["app"] = "TaskHawk",
                ["version"] = AppInfo.Version,
                ["port"] = IsRunning ? Port : 0,
                ["exe"] = Environment.ProcessPath,
                ["pid"] = IsRunning ? Environment.ProcessId : 0,
            };
            File.WriteAllText(InfoFile, info.ToJsonString(Pretty));
        }
        catch { }
    }

    // ---------- requests ----------

    private static async Task Handle(HttpContext ctx)
    {
        var seg = (ctx.Request.Path.Value ?? "/").Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        var method = ctx.Request.Method.ToUpperInvariant();
        if (seg.Length < 2 || !seg[0].Equals("link", StringComparison.OrdinalIgnoreCase))
        {
            await Json(ctx, 404, new JsonObject { ["error"] = "Not found." });
            return;
        }
        // Web pages can't use this (no CORS). Browser extensions can (their origin is chrome-extension:// or
        // moz-extension://, which no web page can claim); they still need the person to allow them, like any app.
        var origin = ctx.Request.Headers.Origin.ToString();
        if (origin.Length > 0 && !origin.StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase)
                              && !origin.StartsWith("moz-extension://", StringComparison.OrdinalIgnoreCase)
                              && !origin.StartsWith("extension://", StringComparison.OrdinalIgnoreCase))
        {
            await Json(ctx, 403, new JsonObject { ["error"] = "Not for web pages." });
            return;
        }
        var what = seg[1].ToLowerInvariant();
        var app = FindApp(ctx.Request);

        if (what == "hello" && method == "GET")
        {
            await Json(ctx, 200, new JsonObject { ["app"] = "TaskHawk", ["version"] = AppInfo.Version, ["paired"] = app != null, ["see_all"] = app?.SeeAll == true, ["linking"] = SettingsService.Current.AppLinking });
            return;
        }
        if (!SettingsService.Current.AppLinking)
        {
            await Json(ctx, 403, new JsonObject { ["error"] = "Linking with other apps is turned off in TaskHawk › Settings." });
            return;
        }
        if (what == "pair" && method == "POST")
        {
            await Pair(ctx);
            return;
        }
        if (app == null)
        {
            await Json(ctx, 401, new JsonObject { ["error"] = "Not linked. Link again from the app's settings." });
            return;
        }

        JsonObject body = null;
        if (method is "POST" or "PUT" or "PATCH")
        {
            try
            {
                using var reader = new StreamReader(ctx.Request.Body, Encoding.UTF8);
                var text = await reader.ReadToEndAsync();
                body = string.IsNullOrWhiteSpace(text) ? new JsonObject() : JsonNode.Parse(text) as JsonObject ?? new JsonObject();
            }
            catch
            {
                await Json(ctx, 400, new JsonObject { ["error"] = "The body must be JSON." });
                return;
            }
        }

        var d = System.Windows.Application.Current?.Dispatcher;
        if (d == null) { await Json(ctx, 503, new JsonObject { ["error"] = "TaskHawk is closing." }); return; }
        var id = seg.Length > 2 ? Uri.UnescapeDataString(seg[2]) : null;
        bool keep = ctx.Request.Query["keep"].ToString() is "1" or "true";
        if (what is "all" or "complete" or "task" or "report" or "templates" && !app.SeeAll)
        {
            await Json(ctx, 403, new JsonObject { ["error"] = $"{app.Name} can only see its own tasks. Link it again and allow it to see your tasks." });
            return;
        }
        var q = ctx.Request.Query;
        string label = q["label"].ToString().Trim(), due = q["due"].ToString(), done = q["done"].ToString();

        var (status, result) = await d.InvokeAsync(() =>
        {
            app.LastUsed = DateTime.Now;
            return (what, method, id) switch
            {
                ("lists", "GET", null) => (200, (JsonNode)ListsJson()),
                ("lists", "POST", null) => MakeList(body),
                ("tasks", "GET", null) => (200, TasksJson(app.Name)),
                ("tasks", "PUT" or "PATCH", not null) => Upsert(app.Name, id, body),
                ("tasks", "DELETE", not null) => Remove(app.Name, id, keep),
                ("show", "POST", not null) => ShowTask(app.Name, id),
                ("all", "GET", null) => (200, AllJson(label, due, done)),
                ("complete", "POST", null) => CompleteLabel(label),
                // 1.7, for apps that may see your tasks: change any task, the week's report, checklist templates
                ("task", "PATCH" or "PUT", not null) => EditTask(id, body),
                ("report", "GET", null) => Report(q["days"].ToString()),
                ("templates", "GET", null) => (200, TemplatesJson()),
                ("templates", "POST", "apply") => ApplyTemplate(app.Name, body),
                _ => (404, new JsonObject { ["error"] = "Unknown endpoint." }),
            };
        });
        await Json(ctx, status, result);
    }

    private static LinkedApp FindApp(HttpRequest r)
    {
        var auth = r.Headers.Authorization.ToString();
        if (!auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return null;
        var hash = Hash(auth[7..].Trim());
        return SettingsService.Current.LinkedApps.FirstOrDefault(a => CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(a.TokenHash), Encoding.ASCII.GetBytes(hash)));
    }

    private static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static async Task Pair(HttpContext ctx)
    {
        string name;
        bool seeAll = false;
        try
        {
            var node = await JsonNode.ParseAsync(ctx.Request.Body);
            name = node?["app"]?.GetValue<string>()?.Trim();
            seeAll = node?["see_all"] is JsonValue sa && sa.TryGetValue(out bool b) && b;
        }
        catch { name = null; }
        if (string.IsNullOrEmpty(name) || name.Length > 40 || !name.All(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '.'))
        {
            await Json(ctx, 400, new JsonObject { ["error"] = "Say which app is asking: { \"app\": \"NoteHawk\" }." });
            return;
        }
        // One question at a time, and not more than one every few seconds.
        if (!await PairGate.WaitAsync(TimeSpan.FromSeconds(1)))
        {
            await Json(ctx, 429, new JsonObject { ["error"] = "TaskHawk is already asking. Answer it in TaskHawk first." });
            return;
        }
        try
        {
            bool allowed;
            if (AutoAllow) allowed = true;
            else
            {
                var d = System.Windows.Application.Current?.Dispatcher;
                var ask = AskToAllow;
                if (d == null || ask == null) { await Json(ctx, 503, new JsonObject { ["error"] = "TaskHawk isn't ready yet. Try again in a moment." }); return; }
                AskingForAll = seeAll;
                try { allowed = await await d.InvokeAsync(() => ask(name)); }
                finally { AskingForAll = false; }
            }
            if (!allowed)
            {
                await Task.Delay(1500);
                await Json(ctx, 403, new JsonObject { ["error"] = $"TaskHawk didn't allow {name} to link." });
                return;
            }
            var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
            await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
            {
                var list = SettingsService.Current.LinkedApps;
                list.RemoveAll(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                list.Add(new LinkedApp { Name = name, TokenHash = Hash(token), SeeAll = seeAll });
                SettingsService.Commit();
                StatusChanged?.Invoke();
            });
            await Json(ctx, 200, new JsonObject { ["token"] = token, ["app"] = "TaskHawk", ["version"] = AppInfo.Version, ["see_all"] = seeAll });
        }
        finally
        {
            PairGate.Release();
        }
    }

    // ---------- what the calls do (on the UI thread) ----------

    private static JsonArray ListsJson()
    {
        var a = new JsonArray();
        foreach (var l in TaskStore.Lists) a.Add(new JsonObject { ["id"] = l.Id, ["name"] = l.Name, ["color"] = l.Color });
        return a;
    }

    private static (int, JsonNode) MakeList(JsonObject body)
    {
        var name = Str(body, "name");
        if (string.IsNullOrWhiteSpace(name)) return (400, new JsonObject { ["error"] = "A list needs a name." });
        if (name.Length > 80) name = name[..80];
        var l = TaskStore.Lists.FirstOrDefault(x => x.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)) ?? TaskStore.AddList(name);
        return (200, new JsonObject { ["id"] = l.Id, ["name"] = l.Name, ["color"] = l.Color });
    }

    public static JsonObject TaskJson(TaskItem t) => new()
    {
        ["link_id"] = t.LinkId,
        ["id"] = t.Id,
        ["title"] = t.Title,
        ["completed"] = t.Completed,
        ["list_id"] = TaskStore.FindList(t.ListId)?.Id,
        ["list"] = TaskStore.FindList(t.ListId)?.Name ?? "Tasks",
        ["due_date"] = t.Due?.ToString("yyyy-MM-dd"),
        ["due_time"] = t.DueTime.HasValue ? DateTime.Today.Add(t.DueTime.Value).ToString("HH:mm") : null,
        ["reminder"] = t.Reminder?.ToString("yyyy-MM-ddTHH:mm"),
        ["important"] = t.Important,
        ["updated"] = t.UpdatedAt.ToUniversalTime().ToString("O"),
        ["deleted"] = t.Deleted,
        ["completed_at"] = t.CompletedAt?.ToString("yyyy-MM-ddTHH:mm"),
        ["label"] = t.LinkLabel,
        ["url"] = t.LinkUrl,
        ["app"] = t.LinkApp,
        // 1.7
        ["notes"] = t.Notes,
        ["time_spent"] = (long)t.TimeSpent.TotalSeconds,
        ["timing"] = t.IsTiming,
        ["source_updated"] = t.SourceUpdated?.ToString("O"),
        ["quiet_days"] = FollowUp.QuietDays(t),
        ["stale"] = FollowUp.IsStale(t),
    };

    /// <summary>A task matches a label (a ticket number) by its link label, or a title that starts with or contains it.</summary>
    private static bool Matches(TaskItem t, string label) =>
        string.IsNullOrEmpty(label)
        || string.Equals(t.LinkLabel, label, StringComparison.OrdinalIgnoreCase)
        || (t.LinkLabel ?? "").StartsWith(label + " ", StringComparison.OrdinalIgnoreCase)
        || (t.Title ?? "").Contains(label, StringComparison.OrdinalIgnoreCase);

    private static JsonArray AllJson(string label, string due, string done)
    {
        var today = DateTime.Today;
        var a = new JsonArray();
        foreach (var t in TaskStore.Data.Tasks.Where(t => !t.Deleted && Matches(t, label)))
        {
            if (due == "today" && (t.Completed || t.Due == null || t.Due.Value.Date > today)) continue;
            if (done == "today" && (!t.Completed || t.CompletedAt == null || t.CompletedAt.Value.Date != today)) continue;
            a.Add(TaskJson(t));
            if (a.Count >= 300) break;
        }
        return a;
    }

    private static (int, JsonNode) CompleteLabel(string label)
    {
        if (string.IsNullOrWhiteSpace(label) || label.Length < 3) return (400, new JsonObject { ["error"] = "Say which label: ?label=INC0012345" });
        int n = 0;
        foreach (var t in TaskStore.Data.Tasks.Where(t => !t.Deleted && !t.Completed && Matches(t, label)).ToList())
        {
            TaskStore.SetCompleted(t, true);
            n++;
        }
        if (n > 0) TaskStore.Refresh();
        return (200, new JsonObject { ["completed"] = n });
    }

    /// <summary>PATCH /link/task/{id} { notes?, completed?, timer: "start"|"stop"? }: an app that may see your tasks changes one.</summary>
    private static (int, JsonNode) EditTask(string id, JsonObject body)
    {
        var t = TaskStore.Find(id);
        if (t == null || t.Deleted) return (404, new JsonObject { ["error"] = "That task isn't in TaskHawk any more." });
        if (Str(body, "notes") is { } notes) t.Notes = notes.Length > 4000 ? notes[..4000] : notes;
        if (body["completed"] is JsonValue c && c.TryGetValue(out bool done) && done != t.Completed) TaskStore.SetCompleted(t, done);
        switch (Str(body, "timer"))
        {
            case "start": Timers.Start(t); break;
            case "stop": Timers.Stop(t); break;
        }
        TaskStore.Update(t);
        TaskStore.Refresh();
        return (200, TaskJson(t));
    }

    private static (int, JsonNode) Report(string days)
    {
        int d = int.TryParse(days, out var n) && n is > 0 and <= 90 ? n : 7;
        return (200, new JsonObject { ["text"] = WeekReport.Build(d), ["days"] = d });
    }

    private static JsonArray TemplatesJson()
    {
        var a = new JsonArray();
        foreach (var t in Templates.All) a.Add(new JsonObject { ["name"] = t.Name, ["tasks"] = t.Tasks.Count });
        return a;
    }

    /// <summary>POST /link/templates/apply { name, list?, start ("YYYY-MM-DD")?, label?, url? }.</summary>
    private static (int, JsonNode) ApplyTemplate(string app, JsonObject body)
    {
        var t = Templates.Find(Str(body, "name"));
        if (t == null) return (404, new JsonObject { ["error"] = "There's no TaskHawk template by that name." });
        var start = DateTime.TryParseExact(Str(body, "start") ?? "", "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out var s) ? s : DateTime.Today;
        var url = Str(body, "url");
        if (url != null && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) url = null;
        var (list, made) = Templates.Apply(t, Str(body, "list"), start, Str(body, "label"), url);
        TaskStore.Refresh();
        return (200, new JsonObject { ["list"] = list.Name, ["list_id"] = list.Id, ["added"] = made.Count });
    }

    private static JsonArray TasksJson(string app)
    {
        var a = new JsonArray();
        // Newest copy per item (a finished repeating task lets go of the link, so there's normally one).
        foreach (var g in TaskStore.Data.Tasks.Where(t => string.Equals(t.LinkApp, app, StringComparison.OrdinalIgnoreCase) && t.LinkId != null).GroupBy(t => t.LinkId))
            a.Add(TaskJson(g.OrderBy(t => t.Deleted).ThenByDescending(t => t.UpdatedAt).First()));
        return a;
    }

    private static (int, JsonNode) Upsert(string app, string linkId, JsonObject body)
    {
        if (linkId.Length > 100) return (400, new JsonObject { ["error"] = "That id is too long." });
        var t = TaskStore.FindLinked(app, linkId, includeDeleted: true);
        bool create = body["create"]?.GetValue<bool>() == true;
        if (t == null || t.Deleted)
        {
            if (!create) return (410, new JsonObject { ["error"] = "That task was deleted in TaskHawk.", ["deleted"] = true });
            t = new TaskItem { LinkApp = app, LinkId = linkId };
            Apply(t, body);
            if (string.IsNullOrWhiteSpace(t.Title)) t.Title = "(empty task)";
            TaskStore.Add(t);
            if (t.Completed) { t.CompletedAt = DateTime.Now; TaskStore.Update(t); }
            return (201, TaskJson(t));
        }
        bool wasDone = t.Completed;
        Apply(t, body);
        if (body.ContainsKey("completed") && t.Completed != wasDone)
        {
            bool now = t.Completed;
            t.Completed = wasDone;
            TaskStore.SetCompleted(t, now); // handles repeating tasks
            // A repeating task: the next one carries the link now.
            if (!t.IsLinked && TaskStore.FindLinked(app, linkId) is { } next) t = next;
        }
        TaskStore.Update(t);
        return (200, TaskJson(t));
    }

    private static void Apply(TaskItem t, JsonObject body)
    {
        if (Str(body, "title") is { } title) t.Title = title.Trim().Length > 500 ? title.Trim()[..500] : title.Trim();
        if (body["completed"] is JsonValue c && c.TryGetValue(out bool done)) t.Completed = done;
        if (body.ContainsKey("list_id"))
        {
            var lid = Str(body, "list_id");
            t.ListId = string.IsNullOrEmpty(lid) || TaskStore.FindList(lid) == null ? null : lid;
        }
        if (Str(body, "label") is { } label) t.LinkLabel = label.Length > 200 ? label[..200] : label;
        // An app's own link (notehawk://…) or a web page (https:// only: a ServiceNow ticket, say)
        if (Str(body, "url") is { } url && (url.Length == 0 || Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is not ("http" or "file" or "javascript" or "data")))
            t.LinkUrl = url.Length == 0 ? null : url;
        // 1.4: optional extras, set only when sent
        if (body.ContainsKey("due_date"))
            t.Due = DateTime.TryParseExact(Str(body, "due_date"), "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out var due) ? due.Date : null;
        if (body["important"] is JsonValue imp && imp.TryGetValue(out bool important)) t.Important = important;
        // 1.5: a time on the due date, and a reminder
        if (body.ContainsKey("due_time"))
            t.DueTime = TimeSpan.TryParseExact(Str(body, "due_time") ?? "", @"hh\:mm", null, out var dt) ? dt : null;
        if (body.ContainsKey("reminder"))
        {
            t.Reminder = DateTime.TryParseExact(Str(body, "reminder") ?? "", "yyyy-MM-ddTHH:mm", null, System.Globalization.DateTimeStyles.None, out var rem) ? rem : null;
            t.ReminderFired = false;
        }
        if (Str(body, "notes") is { } notes) t.Notes = notes.Length > 4000 ? notes[..4000] : notes;
        // 1.7: when the item last changed where it lives (ServiceNow's "Updated"), for Follow up
        if (body.ContainsKey("source_updated"))
            t.SourceUpdated = DateTime.TryParse(Str(body, "source_updated"), null, System.Globalization.DateTimeStyles.RoundtripKind, out var su) ? su.ToUniversalTime() : null;
    }

    private static (int, JsonNode) Remove(string app, string linkId, bool keep)
    {
        var t = TaskStore.FindLinked(app, linkId);
        if (t == null) return (200, new JsonObject { ["ok"] = true });
        if (keep)
        {
            t.ClearLink();
            TaskStore.Update(t);
        }
        else TaskStore.Delete(t);
        TaskStore.Refresh();
        return (200, new JsonObject { ["ok"] = true });
    }

    private static (int, JsonNode) ShowTask(string app, string linkId)
    {
        var t = TaskStore.FindLinked(app, linkId);
        if (t == null) return (404, new JsonObject { ["error"] = "That task isn't in TaskHawk any more." });
        Show?.Invoke(t);
        return (200, new JsonObject { ["ok"] = true });
    }

    private static string Str(JsonObject o, string key) =>
        o != null && o[key] is JsonValue v && v.TryGetValue(out string s) ? s : null;

    private static async Task Json(HttpContext ctx, int status, JsonNode body)
    {
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/json; charset=utf-8";
        ctx.Response.Headers["Cache-Control"] = "no-store";
        await ctx.Response.WriteAsync(body?.ToJsonString(Pretty) ?? "{}");
    }
}

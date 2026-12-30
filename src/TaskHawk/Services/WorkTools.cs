using System.IO;
using System.Text;
using System.Text.Json;
using TaskHawk.Models;

namespace TaskHawk.Services;

/// <summary>Time spent on tasks: one timer runs at a time.</summary>
public static class Timers
{
    public static TaskItem Running => TaskStore.Tasks.FirstOrDefault(t => t.IsTiming);

    public static void Start(TaskItem t)
    {
        if (t == null || t.IsTiming) return;
        if (Running is { } other) Stop(other);
        t.Sessions.Add(new TimeSession { Start = DateTime.Now });
        t.RaiseTime();
        TaskStore.Update(t);
    }

    public static void Stop(TaskItem t)
    {
        if (t == null || !t.IsTiming) return;
        t.Sessions[^1].End = DateTime.Now;
        // A session of a few seconds was a mis-click
        if (t.Sessions[^1].End.Value - t.Sessions[^1].Start < TimeSpan.FromSeconds(10)) t.Sessions.RemoveAt(t.Sessions.Count - 1);
        t.RaiseTime();
        TaskStore.Update(t);
    }

    public static void Toggle(TaskItem t) { if (t.IsTiming) Stop(t); else Start(t); }

    /// <summary>Monday of this week.</summary>
    public static DateTime WeekStart(DateTime day)
    {
        int back = ((int)day.DayOfWeek + 6) % 7;
        return day.Date.AddDays(-back);
    }

    /// <summary>A CSV timesheet for the week starting monday: one row per task, a column per day, in hours.</summary>
    public static string TimesheetCsv(DateTime monday)
    {
        var days = Enumerable.Range(0, 7).Select(i => monday.AddDays(i)).ToList();
        var sb = new StringBuilder();
        sb.AppendLine("Task,Ticket,List," + string.Join(",", days.Select(d => d.ToString("ddd M/d"))) + ",Total (hours)");
        double[] totals = new double[7];
        foreach (var t in TaskStore.Data.Tasks.Where(t => !t.Deleted && t.Sessions.Count > 0))
        {
            var per = days.Select(d => Hours(t, d)).ToArray();
            if (per.All(h => h <= 0)) continue;
            for (int i = 0; i < 7; i++) totals[i] += per[i];
            sb.AppendLine(string.Join(",", Csv(t.Title), Csv(Ticket(t)), Csv(TaskStore.FindList(t.ListId)?.Name ?? "Tasks"),
                string.Join(",", per.Select(h => h.ToString("0.00"))), per.Sum().ToString("0.00")));
        }
        sb.AppendLine("Total,,," + string.Join(",", totals.Select(h => h.ToString("0.00"))) + "," + totals.Sum().ToString("0.00"));
        return sb.ToString();
    }

    private static double Hours(TaskItem t, DateTime day)
    {
        double h = 0;
        foreach (var s in t.Sessions)
        {
            var start = s.Start;
            var end = s.End ?? DateTime.Now;
            var a = start > day ? start : day;
            var b = end < day.AddDays(1) ? end : day.AddDays(1);
            if (b > a) h += (b - a).TotalHours;
        }
        return h;
    }

    private static string Csv(string s) => "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";

    /// <summary>The ticket number a task is for (from a linked ServiceNow task's tag, or its name).</summary>
    public static string Ticket(TaskItem t)
    {
        var src = (t.LinkLabel ?? "") + " " + t.Title;
        var m = System.Text.RegularExpressions.Regex.Match(src, @"\b(INC|RITM|SCTASK|REQ|CHG|CTASK|PRB|TASK)\d{5,}\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return m.Success ? m.Value.ToUpperInvariant() : "";
    }
}

/// <summary>Tickets that need a follow-up: open ServiceNow tasks whose ticket hasn't changed in a while.</summary>
public static class FollowUp
{
    public static bool IsServiceNow(TaskItem t) => string.Equals(t.LinkApp, "ServiceNow", StringComparison.OrdinalIgnoreCase);

    /// <summary>A ServiceNow ticket itself (not one of its three-strike follow-up tasks).</summary>
    public static bool IsTicket(TaskItem t) => IsServiceNow(t) && !(t.LinkId ?? "").StartsWith("sn-strike:", StringComparison.Ordinal);

    /// <summary>Business days since the ticket last changed, or null if TaskHawk doesn't know.</summary>
    public static int? QuietDays(TaskItem t) =>
        t.SourceUpdated is DateTime u ? Durations.BusinessDaysBetween(u.ToLocalTime(), DateTime.Now) : null;

    public static bool IsStale(TaskItem t) =>
        !t.Completed && !t.Deleted && IsTicket(t) && QuietDays(t) is int d && d >= Math.Max(1, SettingsService.Current.StaleDays);
}

/// <summary>A summary of the week: tickets closed (by type), what's still open and its state, and time spent.</summary>
public static class WeekReport
{
    public static string Build(int days = 7, DateTime? now = null)
    {
        var end = now ?? DateTime.Now;
        var from = end.Date.AddDays(-(days - 1));
        var tasks = TaskStore.Data.Tasks.Where(t => !t.Deleted).ToList();
        var closed = tasks.Where(t => t.Completed && (t.CompletedAt ?? t.UpdatedAt.ToLocalTime()) >= from).ToList();
        var closedTickets = closed.Where(FollowUp.IsTicket).ToList();
        var otherDone = closed.Where(t => !FollowUp.IsServiceNow(t)).ToList();
        var open = tasks.Where(t => !t.Completed && FollowUp.IsTicket(t)).ToList();
        double timeHours = tasks.Sum(t => t.Sessions.Sum(s =>
        {
            var a = s.Start < from ? from : s.Start;
            var b = s.End ?? end;
            return b > a ? (b - a).TotalHours : 0;
        }));

        var sb = new StringBuilder();
        sb.AppendLine(days == 7 ? $"Week of {from:MMM d} – {end:MMM d}" : $"{from:MMM d} – {end:MMM d}");
        sb.AppendLine();
        var byType = closedTickets.GroupBy(t => Kind(Timers.Ticket(t))).OrderBy(g => g.Key).ToList();
        sb.AppendLine($"Closed: {closedTickets.Count} ticket{(closedTickets.Count == 1 ? "" : "s")}" +
                      (byType.Count > 0 ? " (" + string.Join(", ", byType.Select(g => $"{g.Count()} {g.Key}")) + ")" : ""));
        foreach (var t in closedTickets.OrderBy(t => t.CompletedAt)) sb.AppendLine("  ✓ " + Clean(t));
        if (otherDone.Count > 0)
        {
            sb.AppendLine($"Other tasks done: {otherDone.Count}");
            foreach (var t in otherDone.OrderBy(t => t.CompletedAt).Take(25)) sb.AppendLine("  ✓ " + t.Title);
        }
        sb.AppendLine();
        sb.AppendLine($"Still open: {open.Count}");
        foreach (var t in open.OrderBy(t => t.Due ?? DateTime.MaxValue))
        {
            var state = State(t);
            sb.AppendLine("  ☐ " + Clean(t) + (state != null ? $" · {state}" : "") + (t.Due is DateTime d ? $" · due {d:MMM d}" : ""));
        }
        if (timeHours > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Time worked: " + Durations.Long(TimeSpan.FromHours(timeHours)));
        }
        return sb.ToString().TrimEnd();
    }

    private static string Kind(string ticket) =>
        ticket.StartsWith("INC") ? "incidents" : ticket.StartsWith("RITM") ? "requested items" : ticket.StartsWith("SCTASK") ? "catalog tasks" : ticket.Length > 0 ? "other" : "other";

    /// <summary>"INC0012345: Printer jammed".</summary>
    private static string Clean(TaskItem t)
    {
        var n = Timers.Ticket(t);
        return n.Length == 0 || t.Title.Contains(n, StringComparison.OrdinalIgnoreCase) ? t.Title : $"{n}: {t.Title}";
    }

    /// <summary>The state from the task's tag ("INC0012345 · In Progress" → "In Progress").</summary>
    private static string State(TaskItem t)
    {
        var l = t.LinkLabel ?? "";
        int i = l.IndexOf(" · ", StringComparison.Ordinal);
        return i > 0 ? l[(i + 3)..] : null;
    }
}

/// <summary>Checklist templates: a list's tasks with their due dates counted from a start day. Kept in templates.json.</summary>
public static class Templates
{
    public sealed class Template
    {
        public string Name { get; set; } = "";
        public string Color { get; set; } = "#3B82F6";
        public string Icon { get; set; } = "list";
        public List<Item> Tasks { get; set; } = new();
        public DateTime Saved { get; set; } = DateTime.Now;
    }

    public sealed class Item
    {
        public string Title { get; set; } = "";
        public string Notes { get; set; } = "";
        public bool Important { get; set; }
        /// <summary>Days after the start day (negative = before it); null = no due date.</summary>
        public int? Offset { get; set; }
        public List<string> Steps { get; set; } = new();
    }

    private static readonly JsonSerializerOptions Opt = new() { WriteIndented = true };
    private static string FilePath => Path.Combine(SettingsService.Folder, "templates.json");
    private static List<Template> _all;

    public static List<Template> All
    {
        get
        {
            if (_all != null) return _all;
            try { _all = File.Exists(FilePath) ? JsonSerializer.Deserialize<List<Template>>(File.ReadAllText(FilePath)) ?? new() : new(); }
            catch { _all = new(); }
            return _all;
        }
    }

    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(SettingsService.Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(All, Opt));
        }
        catch { }
    }

    /// <summary>A template from a list: its open tasks (or all, if none are open), due dates counted from the earliest.</summary>
    public static Template FromList(TaskList list, string name)
    {
        var tasks = TaskStore.Tasks.Where(t => t.ListId == list.Id).OrderBy(t => t.Order).ToList();
        var pick = tasks.Any(t => !t.Completed) ? tasks.Where(t => !t.Completed).ToList() : tasks;
        var start = pick.Where(t => t.Due != null).Select(t => t.Due.Value).DefaultIfEmpty(DateTime.Today).Min();
        return new Template
        {
            Name = name,
            Color = list.Color,
            Icon = list.Icon,
            Tasks = pick.Select(t => new Item
            {
                Title = t.Title,
                Notes = t.Notes,
                Important = t.Important,
                Offset = t.Due is DateTime d ? (int)(d.Date - start.Date).TotalDays : null,
                Steps = t.Steps.Select(x => x.Title).ToList(),
            }).ToList(),
        };
    }

    public static void Put(Template t)
    {
        All.RemoveAll(x => x.Name.Equals(t.Name, StringComparison.OrdinalIgnoreCase));
        All.Add(t);
        All.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        Save();
    }

    public static void Remove(Template t)
    {
        All.Remove(t);
        Save();
    }

    public static Template Find(string name) => All.FirstOrDefault(x => x.Name.Equals((name ?? "").Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>Makes a list from a template (or adds to an existing list), due dates counted from start.</summary>
    public static (TaskList List, List<TaskItem> Tasks) Apply(Template t, string listName, DateTime start, string label = null, string url = null, string app = null)
    {
        var name = string.IsNullOrWhiteSpace(listName) ? t.Name : listName.Trim();
        var list = TaskStore.Lists.FirstOrDefault(l => l.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        list ??= TaskStore.AddList(name, t.Color, t.Icon);
        var made = new List<TaskItem>();
        foreach (var it in t.Tasks)
        {
            var task = new TaskItem
            {
                Title = string.IsNullOrEmpty(label) ? it.Title : $"{it.Title} · {label}",
                Notes = it.Notes ?? "",
                Important = it.Important,
                ListId = list.Id,
                Due = it.Offset is int o ? start.Date.AddDays(o) : null,
                LinkUrl = url,
            };
            foreach (var s in it.Steps) task.Steps.Add(new TaskStep { Title = s });
            TaskStore.Add(task);
            made.Add(task);
        }
        return (list, made);
    }

    public static string Export(Template t) => JsonSerializer.Serialize(new { taskhawk_template = 1, template = t }, Opt);

    public static Template Import(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var el = doc.RootElement.TryGetProperty("template", out var inner) ? inner : doc.RootElement;
        var t = JsonSerializer.Deserialize<Template>(el.GetRawText(), new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        if (t == null || string.IsNullOrWhiteSpace(t.Name)) throw new InvalidDataException("That isn't a TaskHawk template.");
        t.Tasks ??= new();
        return t;
    }
}

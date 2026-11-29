using System.Net.Http;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Threading;
using TaskHawk.Models;
using TaskHawk.Sync;

namespace TaskHawk.Services;

/// <summary>What this PC remembers about sync (%APPDATA%\TaskHawk\sync.json; the session and data key are protected with Windows DPAPI).</summary>
public sealed class SyncSettings
{
    public string ServerUrl { get; set; } = "";
    public string ServerName { get; set; } = "";
    public string Username { get; set; } = "";
    public string ProtectedToken { get; set; } = "";
    public string ProtectedKey { get; set; } = "";
    /// <summary>Server sequence number we've pulled up to.</summary>
    public long LastSeq { get; set; }
    /// <summary>"collection/id" → UpdatedAt ticks of the version the server has. A record whose time differs needs sending;
    /// a key whose record is gone was removed here.</summary>
    public Dictionary<string, long> Synced { get; set; } = new();
    public DateTime? LastSync { get; set; }
}

/// <summary>
/// Keeps this PC's tasks and lists in step with a TaskHawk Server (the same protocol as WillowWallet Server): sends
/// local changes, applies changes from other devices (newest edit wins), and encrypts everything before it leaves the PC.
/// Without a server TaskHawk works exactly as before, with everything saved on this PC.
/// </summary>
public static class SyncEngine
{
    public enum State { Off, Idle, Syncing, Offline, Paused, SignedOut, Error }

    public const string TasksCollection = "tasks";
    public const string ListsCollection = "lists";

    public static State Status { get; private set; } = State.Off;
    /// <summary>Why the last sync didn't finish.</summary>
    public static string Problem { get; private set; }
    public static SyncSettings Settings => _s;
    public static bool IsConnected => _s != null && _api?.Token != null && _key != null;
    public static DateTime? LastSync => _s?.LastSync;
    public static event Action StatusChanged;

    private static SyncSettings _s;
    private static byte[] _key;
    private static SyncApiClient _api;
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static DispatcherTimer _timer, _debounce;
    private static bool _applying;
    private static string FilePath => Path.Combine(SettingsService.Folder, "sync.json");
    private static readonly byte[] Entropy = "TaskHawk sync"u8.ToArray();

    public static DeviceInfo Device => new(Environment.MachineName, "Windows", AppInfo.Version);

    // ----- Start-up -----

    public static void Start(bool timers = true)
    {
        Load();
        TaskStore.Changed -= OnLocalChange;
        TaskStore.Changed += OnLocalChange;
        if (!timers) return;
        if (_timer == null)
        {
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
            _timer.Tick += (_, _) => _ = SyncNowAsync();
            _timer.Start();
            _debounce = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            _debounce.Tick += (_, _) => { _debounce.Stop(); _ = SyncNowAsync(); };
        }
        if (IsConnected) _ = SyncNowAsync();
    }

    public static void Stop()
    {
        _timer?.Stop();
        _debounce?.Stop();
    }

    private static void OnLocalChange()
    {
        if (!_applying) SyncSoon();
    }

    /// <summary>A change was made here: sync in a few seconds (several quick changes go together).</summary>
    public static void SyncSoon()
    {
        if (!IsConnected || _debounce == null) return;
        _debounce.Stop();
        _debounce.Start();
    }

    private static void Load()
    {
        _s = null; _key = null;
        _api?.Dispose(); _api = null;
        try
        {
            if (!File.Exists(FilePath)) { SetStatus(State.Off, null); return; }
            _s = JsonSerializer.Deserialize<SyncSettings>(File.ReadAllText(FilePath));
        }
        catch (Exception) { _s = null; }
        if (_s == null || string.IsNullOrEmpty(_s.ServerUrl)) { _s = null; SetStatus(State.Off, null); return; }
        _s.Synced ??= new();
        _api = new SyncApiClient(_s.ServerUrl);
        try
        {
            _api.Token = System.Text.Encoding.UTF8.GetString(Unprotect(_s.ProtectedToken));
            _key = Unprotect(_s.ProtectedKey);
            SetStatus(State.Idle, null);
        }
        catch (Exception)
        {
            // Copied from another PC or Windows account: sign in again here
            _api.Token = null;
            _key = null;
            SetStatus(State.SignedOut, "Sign in again to keep syncing on this PC.");
        }
    }

    private static void Save()
    {
        if (_s == null) return;
        try
        {
            Directory.CreateDirectory(SettingsService.Folder);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_s));
            File.Move(tmp, FilePath, true);
        }
        catch (IOException) { }
    }

    private static byte[] Protect(byte[] data) => ProtectedData.Protect(data, Entropy, DataProtectionScope.CurrentUser);
    private static byte[] Unprotect(string b64) => ProtectedData.Unprotect(Convert.FromBase64String(b64), Entropy, DataProtectionScope.CurrentUser);

    private static void SetStatus(State state, string problem)
    {
        Status = state;
        Problem = problem;
        StatusChanged?.Invoke();
    }

    // ----- Connecting -----

    public static async Task<ServerInfo> CheckServerAsync(string url)
    {
        using var api = new SyncApiClient(NormalizeUrl(url));
        return await api.InfoAsync();
    }

    /// <summary>"192.168.1.20" → "http://192.168.1.20:8585".</summary>
    public static string NormalizeUrl(string url)
    {
        url = (url ?? "").Trim().TrimEnd('/');
        if (url.Length == 0) throw new SyncApiException(null, "bad_url", "Type the server's address, like http://192.168.1.20:8585.");
        if (!url.Contains("://")) url = "http://" + url;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https"))
            throw new SyncApiException(null, "bad_url", "That doesn't look like a server address. Try something like http://192.168.1.20:8585.");
        if (u.IsDefaultPort && u.Scheme == "http" && !url.Contains(":" + u.Port))
            url = $"{u.Scheme}://{u.Host}:8585{u.AbsolutePath.TrimEnd('/')}";
        return url;
    }

    /// <summary>True when there are tasks or lists on this PC.</summary>
    public static bool HasLocalData => TaskStore.Data.Tasks.Count > 0 || TaskStore.Data.Lists.Count > 0;

    public static int LocalRecordCount => TaskStore.Data.Tasks.Count(t => !t.Deleted) + TaskStore.Data.Lists.Count(l => !l.Deleted);

    /// <summary>Signs in (or creates the account). Returns the recovery key for a new account, otherwise null.</summary>
    public static async Task<string> ConnectAsync(string url, string username, string password, bool create, string invite, int iterations = SyncCrypto.DefaultIterations)
    {
        var api = new SyncApiClient(NormalizeUrl(url));
        try
        {
            var info = await api.InfoAsync();
            SignedIn signedIn;
            string recovery = null;
            if (create) (signedIn, recovery) = await SyncAccount.RegisterAsync(api, username, password, invite, Device, iterations);
            else signedIn = await SyncAccount.LoginAsync(api, username, password, Device);
            Adopt(api, info, signedIn);
            return recovery;
        }
        catch
        {
            api.Dispose();
            throw;
        }
    }

    /// <summary>Forgot password: the recovery key opens the account and sets a new password.</summary>
    public static async Task RecoverAsync(string url, string username, string recoveryKey, string newPassword, int iterations = SyncCrypto.DefaultIterations)
    {
        var api = new SyncApiClient(NormalizeUrl(url));
        try
        {
            var info = await api.InfoAsync();
            var signedIn = await SyncAccount.RecoverAsync(api, username, recoveryKey, newPassword, Device, iterations);
            Adopt(api, info, signedIn);
        }
        catch
        {
            api.Dispose();
            throw;
        }
    }

    private static void Adopt(SyncApiClient api, ServerInfo info, SignedIn signedIn)
    {
        _api?.Dispose();
        _api = api;
        _key = signedIn.DataKey;
        bool same = _s != null && _s.ServerUrl == api.BaseAddress.ToString() && _s.Username == signedIn.Session.Username;
        _s = same ? _s : new SyncSettings();
        _s.ServerUrl = api.BaseAddress.ToString();
        _s.ServerName = info.Name;
        _s.Username = signedIn.Session.Username;
        _s.ProtectedToken = Convert.ToBase64String(Protect(System.Text.Encoding.UTF8.GetBytes(signedIn.Session.Token)));
        _s.ProtectedKey = Convert.ToBase64String(Protect(signedIn.DataKey));
        Save();
        SetStatus(State.Idle, null);
    }

    /// <summary>
    /// First sync after connecting. Combine: this PC's tasks and the server's are merged (newest edit wins).
    /// Server only: this PC's tasks are replaced with the server's copy.
    /// </summary>
    public static async Task<bool> FirstSyncAsync(bool useServerOnly)
    {
        if (_s == null) return false;
        if (useServerOnly)
        {
            TaskStore.SaveNow();
            TaskStore.ClearForSync();
            _s.Synced.Clear();
        }
        _s.LastSeq = 0;
        Save();
        return await SyncNowAsync(manual: true);
    }

    public static async Task ChangePasswordAsync(string current, string next)
    {
        if (!IsConnected) throw new SyncApiException(null, "unauthorized", "Sign in first.");
        await SyncAccount.ChangePasswordAsync(_api, _s.Username, current, next, _key);
    }

    public static Task<AccountResponse> AccountAsync() =>
        IsConnected ? _api.AccountAsync() : throw new SyncApiException(null, "unauthorized", "Sign in first.");

    public static async Task SignOutDeviceAsync(string id)
    {
        if (!IsConnected) return;
        await _api.SignOutDeviceAsync(id);
    }

    /// <summary>Stops syncing on this PC. The tasks stay here.</summary>
    public static async Task SignOutAsync()
    {
        if (_api?.Token != null) { try { await _api.LogoutAsync(); } catch (SyncApiException) { } }
        _api?.Dispose();
        _api = null;
        _key = null;
        _s = null;
        try { File.Delete(FilePath); } catch (IOException) { }
        SetStatus(State.Off, null);
    }

    /// <summary>After importing a backup: compare everything here with the server again.</summary>
    public static void OnDataReplaced()
    {
        if (_s == null) return;
        _s.LastSeq = 0;
        _s.Synced.Clear();
        Save();
        SyncSoon();
    }

    /// <summary>Changes on this PC the server doesn't have yet.</summary>
    public static int PendingCount => _s == null ? 0 : FindLocalChanges().Count;

    // ----- Syncing -----

    /// <summary>Sends local changes, then fetches everyone else's. Returns true when it finished.</summary>
    public static async Task<bool> SyncNowAsync(bool manual = false)
    {
        if (!IsConnected) return false;
        if (!await Gate.WaitAsync(manual ? 30_000 : 0)) return false;
        try
        {
            SetStatus(State.Syncing, null);
            await PushAsync();
            await PullAsync();
            _s.LastSync = DateTime.Now;
            Save();
            SetStatus(State.Idle, null);
            return true;
        }
        catch (SyncApiException e)
        {
            Save();
            if (e.IsAuthProblem)
            {
                if (_api != null) _api.Token = null;
                _key = null;
                SetStatus(State.SignedOut, "You were signed out of sync (your password changed or the server's admin signed this PC out). Sign in again to keep syncing.");
            }
            else if (e.Error == "paused") SetStatus(State.Paused, e.Message);
            else if (e.Error == "offline") SetStatus(State.Offline, e.Message);
            else SetStatus(State.Error, e.Message);
            return false;
        }
        catch (Exception e) when (e is CryptographicException or JsonException or IOException or HttpRequestException or TaskCanceledException)
        {
            Save();
            SetStatus(State.Error, "Sync stopped: " + e.Message);
            return false;
        }
        finally
        {
            Gate.Release();
        }
    }

    private sealed record LocalChange(string Collection, string Id, bool Deleted, long Ticks, long Modified);

    private static IEnumerable<(string Collection, string Id, DateTime Updated)> Records()
    {
        foreach (var t in TaskStore.Data.Tasks) yield return (TasksCollection, t.Id, t.UpdatedAt);
        foreach (var l in TaskStore.Data.Lists) yield return (ListsCollection, l.Id, l.UpdatedAt);
    }

    private static List<LocalChange> FindLocalChanges()
    {
        var s = _s;
        var list = new List<LocalChange>();
        var present = new HashSet<string>();
        foreach (var (coll, id, updated) in Records())
        {
            if (!Protocol.IsValidId(id)) continue;
            string key = coll + "/" + id;
            present.Add(key);
            if (s.Synced.TryGetValue(key, out long ticks) && ticks == updated.Ticks) continue;
            list.Add(new LocalChange(coll, id, false, updated.Ticks, Ms(updated)));
        }
        // Records that were removed here (deleted tasks are dropped after 60 days)
        foreach (var (key, ticks) in s.Synced.Where(kv => !present.Contains(kv.Key)).ToList())
        {
            int slash = key.IndexOf('/');
            long modified = Math.Max(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), Ms(new DateTime(ticks, DateTimeKind.Utc)) + 1);
            list.Add(new LocalChange(key[..slash], key[(slash + 1)..], true, 0, modified));
        }
        return list;
    }

    private static long Ms(DateTime t) => new DateTimeOffset(t.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(t, DateTimeKind.Utc) : t.ToUniversalTime()).ToUnixTimeMilliseconds();

    private static string JsonOf(string collection, string id)
    {
        if (collection == TasksCollection)
        {
            var t = TaskStore.Data.Tasks.FirstOrDefault(x => x.Id == id);
            return t == null ? null : JsonSerializer.Serialize(t, SettingsService.Options);
        }
        var l = TaskStore.Data.Lists.FirstOrDefault(x => x.Id == id);
        return l == null ? null : JsonSerializer.Serialize(l, SettingsService.Options);
    }

    private static async Task PushAsync()
    {
        var changes = FindLocalChanges();
        foreach (var batch in changes.Chunk(Protocol.MaxPushBatch))
        {
            var request = new List<PushChange>();
            foreach (var c in batch)
            {
                if (c.Deleted)
                {
                    request.Add(new PushChange(c.Collection, c.Id, c.Modified, true, null));
                    continue;
                }
                string json = JsonOf(c.Collection, c.Id);
                if (json == null) continue;
                request.Add(new PushChange(c.Collection, c.Id, c.Modified, false, SyncAccount.SealRecord(_key, c.Collection, c.Id, json)));
            }
            if (request.Count == 0) continue;
            var response = await _api.PushAsync(new PushRequest(request));
            // The server has a newer version of these: fetch them again on the pull that follows
            foreach (var r in response.Results.Where(r => r.Status == "stale"))
                if (r.Seq > 0 && r.Seq <= _s.LastSeq) _s.LastSeq = r.Seq - 1;
            foreach (var r in response.Results.Where(r => r.Status == "ok"))
            {
                string key = r.Collection + "/" + r.Id;
                var sent = batch.First(c => c.Collection == r.Collection && c.Id == r.Id);
                if (sent.Deleted) _s.Synced.Remove(key);
                else _s.Synced[key] = sent.Ticks;
            }
            Save();
        }
    }

    private static async Task PullAsync()
    {
        while (true)
        {
            var page = await _api.ChangesAsync(_s.LastSeq);
            ApplyChanges(page.Changes);
            _s.LastSeq = page.Changes.Count > 0 ? page.Changes[^1].Seq : Math.Max(_s.LastSeq, page.Latest);
            Save();
            if (!page.More) break;
        }
    }

    private static void ApplyChanges(List<Change> changes)
    {
        if (changes.Count == 0) return;
        var s = _s;
        bool any = false;
        _applying = true;
        try
        {
            foreach (var c in changes.GroupBy(c => (c.Collection, c.Id)).Select(g => g.Last()))
            {
                if (c.Collection is not (TasksCollection or ListsCollection)) continue; // something a newer version syncs
                string key = c.Collection + "/" + c.Id;
                DateTime? localUpdated = c.Collection == TasksCollection
                    ? TaskStore.Data.Tasks.FirstOrDefault(x => x.Id == c.Id)?.UpdatedAt
                    : TaskStore.Data.Lists.FirstOrDefault(x => x.Id == c.Id)?.UpdatedAt;
                bool changedHere = localUpdated != null && (!s.Synced.TryGetValue(key, out long t) || t != localUpdated.Value.Ticks);
                if (changedHere && Ms(localUpdated.Value) > c.Modified) continue; // ours is newer: it gets sent next
                if (c.Deleted)
                {
                    if (localUpdated != null) { TaskStore.RemoveForSync(c.Collection == TasksCollection, c.Id); any = true; }
                    s.Synced.Remove(key);
                }
                else if (c.Payload != null)
                {
                    if (localUpdated != null && !changedHere && Ms(localUpdated.Value) == c.Modified) continue; // our own change coming back
                    string json = SyncAccount.OpenRecord(_key, c.Collection, c.Id, c.Payload);
                    DateTime updated = c.Collection == TasksCollection
                        ? TaskStore.ApplyRemoteTask(JsonSerializer.Deserialize<TaskItem>(json, SettingsService.Options))
                        : TaskStore.ApplyRemoteList(JsonSerializer.Deserialize<TaskList>(json, SettingsService.Options));
                    s.Synced[key] = updated.Ticks;
                    any = true;
                }
            }
            if (any) TaskStore.AfterSync();
        }
        finally
        {
            _applying = false;
        }
    }

    /// <summary>"Synced 2 min ago" and similar, for the sidebar and the Sync page.</summary>
    public static string StatusText => Status switch
    {
        State.Off => "Saved on this PC",
        State.Syncing => "Syncing…",
        State.Offline => "Can't reach the server",
        State.Paused => "Sync is stopped on the server",
        State.SignedOut => "Signed out of sync",
        State.Error => "Sync problem",
        _ => LastSync is DateTime t ? "Synced " + Ago(t) : "Connected",
    };

    public static string Ago(DateTime t)
    {
        var d = DateTime.Now - t;
        if (d.TotalSeconds < 60) return "just now";
        if (d.TotalMinutes < 60) return $"{(int)d.TotalMinutes} min ago";
        if (d.TotalHours < 24) return $"{(int)d.TotalHours} h ago";
        return t.ToString("MMM d");
    }
}

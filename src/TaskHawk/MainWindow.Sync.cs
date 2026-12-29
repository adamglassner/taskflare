using System.Net.Http;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using TaskHawk.Services;
using TaskHawk.Sync;
using TaskHawk.Views;

namespace TaskHawk;

/// <summary>
/// Sync &amp; devices: connect to a TaskHawk Server (sign in, create an account, or recover with the recovery key),
/// then see the status, sync now, the account's devices, change the password or stop syncing on this PC.
/// Laid out like WillowWallet's Sync &amp; Devices page.
/// </summary>
public partial class MainWindow
{
    public const string ServerReleasesUrl = "https://github.com/adamglassner/taskflare/releases?q=server-v";
    public const string ServerGuideUrl = "https://github.com/adamglassner/taskflare/blob/main/server/README.md";

    private bool _syncBusy;
    private string _syncMode = "signin"; // signin, create, recover
    private SyncEngine.State? _builtState;
    private string _syncUrl = "", _syncUser = "", _syncInvite = "";
    private bool _useServerOnly;
    private string _syncError;
    private ServerInfo _checkedInfo;
    private AccountResponse _account;

    public void ShowSync()
    {
        CommitDetailText();
        HideDetail();
        _view = "sync";
        NavMyDay.IsChecked = NavImportant.IsChecked = NavPlanned.IsChecked = NavMuse.IsChecked = NavTasks.IsChecked = NavCompleted.IsChecked = false;
        foreach (var l in TaskStore.Lists) l.IsActive = false;
        NavSync.IsChecked = true;
        _syncError = null;
        if (SyncEngine.Settings != null)
        {
            _syncUrl = SyncEngine.Settings.ServerUrl;
            _syncUser = SyncEngine.Settings.Username;
        }
        BuildSync();
        SettingsPage.Visibility = Visibility.Visible;
        SettingsScroll.ScrollToTop();
        if (SyncEngine.IsConnected) _ = LoadAccountAsync();
    }

    private void BuildSync()
    {
        _builtState = SyncEngine.Status;
        var host = SettingsHost;
        host.Children.Clear();
        host.Children.Add(PageHeader("", "Sync & devices", "Keep TaskHawk the same on all your PCs, with a server you run yourself."));

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star), MinWidth = 360 });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star), MaxWidth = 400 });
        host.Children.Add(grid);

        var left = new StackPanel();
        grid.Children.Add(left);
        if (SyncEngine.IsConnected) BuildConnected(left);
        else BuildConnectForm(left);

        var right = HowSyncWorks();
        Grid.SetColumn(right, 2);
        grid.Children.Add(right);
    }

    // ---------- not connected ----------

    private void BuildConnectForm(StackPanel left)
    {
        var card = SyncCard();
        left.Children.Add(card);
        var c = (StackPanel)card.Child;
        bool signedOut = SyncEngine.Status == SyncEngine.State.SignedOut && SyncEngine.Settings != null;

        if (signedOut)
        {
            var warn = Banner("", "Warning", SyncEngine.Problem ?? "Sign in again to keep syncing on this PC.");
            warn.Margin = new Thickness(0, 0, 0, 16);
            c.Children.Add(warn);
        }
        c.Children.Add(new TextBlock
        {
            Text = _syncMode == "recover" ? "Forgot your password?" : signedOut ? "Sign in again" : "Connect to a TaskHawk Server",
            Style = Ui.S("CardTitle"),
            Margin = new Thickness(0, 0, 0, 16),
        });

        // Server address + Check
        c.Children.Add(Label("Server address"));
        var addrRow = new Grid();
        addrRow.ColumnDefinitions.Add(new ColumnDefinition());
        addrRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var url = new TextBox { Style = Ui.S("FieldBox"), Text = _syncUrl, Tag = "http://192.168.1.20:8585", MinHeight = 44 };
        url.TextChanged += (_, _) => { _syncUrl = url.Text; _checkedInfo = null; };
        addrRow.Children.Add(url);
        var check = Btn("Check", "", null);
        check.Margin = new Thickness(10, 0, 0, 0);
        check.MinHeight = 44;
        Grid.SetColumn(check, 1);
        addrRow.Children.Add(check);
        c.Children.Add(addrRow);
        var checkText = Ui.Text(_checkedInfo != null
                ? $"Found {_checkedInfo.Name} (TaskHawk Server {_checkedInfo.Version}). " + (_checkedInfo.OpenSignup ? "Anyone can create an account." : "New accounts need an invite code from the person who runs it.")
                : "The address of your TaskHawk Server, like http://192.168.1.20:8585. The person who runs it can tell you.",
            _checkedInfo != null ? "Success" : "TextSecondary", 12.5);
        checkText.Margin = new Thickness(0, 6, 0, 14);
        c.Children.Add(checkText);
        check.Click += async (_, _) =>
        {
            try
            {
                check.IsEnabled = false;
                _checkedInfo = await SyncEngine.CheckServerAsync(url.Text);
                _syncUrl = url.Text;
                _syncError = null;
            }
            catch (Exception ex)
            {
                _checkedInfo = null;
                _syncError = Friendly(ex);
            }
            BuildSync();
        };

        if (!signedOut && _syncMode != "recover")
        {
            var modes = new WrapPanel { Margin = new Thickness(0, 0, 0, 14) };
            foreach (var (id, text) in new[] { ("signin", "Sign in"), ("create", "Create an account") })
            {
                var tb = new ToggleButton { Content = text, IsChecked = _syncMode == id, Style = Ui.S("FlatToggle"), Padding = new Thickness(16, 7, 16, 7), Margin = new Thickness(0, 0, 8, 0), FontSize = 14 };
                var m = id;
                tb.Click += (_, _) => { _syncMode = m; _syncError = null; BuildSync(); };
                modes.Children.Add(tb);
            }
            c.Children.Add(modes);
        }

        c.Children.Add(Label("Username"));
        var user = new TextBox { Text = _syncUser, MinHeight = 44, IsEnabled = !signedOut };
        user.TextChanged += (_, _) => _syncUser = user.Text;
        c.Children.Add(user);

        PasswordBox pass = null, pass2 = null;
        TextBox invite = null, recovery = null;
        if (_syncMode == "recover")
        {
            c.Children.Add(Label("Recovery key", top: 14));
            recovery = new TextBox { MinHeight = 44, FontFamily = new FontFamily("Cascadia Mono, Consolas"), CharacterCasing = CharacterCasing.Upper };
            c.Children.Add(recovery);
            c.Children.Add(Hint("The key you saved when you made the account. It looks like ABCD-EFGH-…"));
            c.Children.Add(Label("New password", top: 14));
            pass = new PasswordBox { MinHeight = 44 };
            c.Children.Add(pass);
        }
        else
        {
            c.Children.Add(Label("Password", top: 14));
            pass = new PasswordBox { MinHeight = 44 };
            c.Children.Add(pass);
            if (_syncMode == "create" && !signedOut)
            {
                c.Children.Add(Label("Password again", top: 14));
                pass2 = new PasswordBox { MinHeight = 44 };
                c.Children.Add(pass2);
                c.Children.Add(Hint("At least 8 characters. Your tasks are locked with it before they leave this PC, so the server can't read them."));
                c.Children.Add(Label("Invite code", top: 14));
                invite = new TextBox { Text = _syncInvite, MinHeight = 44, Style = Ui.S("FieldBox"), Tag = _checkedInfo?.OpenSignup == true ? "Not needed on this server" : "From the person who runs the server" };
                invite.TextChanged += (_, _) => _syncInvite = invite.Text;
                c.Children.Add(invite);
            }
        }

        // What to do with the tasks already here
        if (!signedOut && SyncEngine.HasLocalData)
        {
            c.Children.Add(Label("Your tasks on this PC", top: 18));
            int n = SyncEngine.LocalRecordCount;
            var combine = Choice("Combine them with the account (recommended)",
                $"All {n} tasks and lists here are encrypted and added to your account, and stay on this PC. Where both have the same task, the newest edit wins.",
                !_useServerOnly);
            var serverOnly = Choice("Use the account's tasks instead",
                "Replaces the tasks on this PC with the ones in your account. A copy of this PC's tasks is saved in TaskHawk's data folder first.",
                _useServerOnly);
            combine.Checked += (_, _) => _useServerOnly = false;
            serverOnly.Checked += (_, _) => _useServerOnly = true;
            c.Children.Add(combine);
            c.Children.Add(serverOnly);
        }

        if (_syncError != null)
        {
            var err = Banner("", "Danger", _syncError);
            err.Margin = new Thickness(0, 14, 0, 0);
            c.Children.Add(err);
        }

        var go = new Button
        {
            Content = _syncMode == "recover" ? "Set new password and sign in" : _syncMode == "create" && !signedOut ? "Create account" : "Sign in",
            Style = Ui.S("PrimaryButton"),
            MinHeight = 44,
            Padding = new Thickness(22, 8, 22, 8),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 18, 0, 0),
            IsDefault = true,
        };
        c.Children.Add(go);
        var links = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        if (_syncMode == "recover")
            links.Children.Add(Link("Back to sign in", () => { _syncMode = "signin"; _syncError = null; BuildSync(); }));
        else
            links.Children.Add(Link("Forgot your password?", () => { _syncMode = "recover"; _syncError = null; BuildSync(); }));
        if (signedOut)
            links.Children.Add(Link("Stop syncing on this PC", async () => { await SyncEngine.SignOutAsync(); _syncMode = "signin"; BuildSync(); }));
        c.Children.Add(links);

        go.Click += async (_, _) =>
        {
            if (_syncBusy) return;
            if (pass2 != null && pass.Password != pass2.Password) { _syncError = "The two passwords don't match."; BuildSync(); return; }
            _syncBusy = true;
            go.IsEnabled = false;
            go.Content = _syncMode == "create" ? "Creating your account…" : "Signing in…";
            _syncError = null;
            try
            {
                string recoveryKey = null;
                if (_syncMode == "recover")
                    await SyncEngine.RecoverAsync(_syncUrl, _syncUser, recovery.Text, pass.Password);
                else
                    recoveryKey = await SyncEngine.ConnectAsync(_syncUrl, _syncUser, pass.Password, _syncMode == "create" && !signedOut, invite?.Text);
                if (recoveryKey != null) ShowRecoveryKey(recoveryKey);
                go.Content = "Syncing…";
                await SyncEngine.FirstSyncAsync(!signedOut && _useServerOnly && SyncEngine.HasLocalData);
                _syncMode = "signin";
                ShowInToast(SyncEngine.Status == SyncEngine.State.Idle ? "Connected. Your tasks are syncing." : SyncEngine.StatusText);
            }
            catch (Exception ex)
            {
                _syncError = Friendly(ex);
            }
            finally
            {
                _syncBusy = false;
            }
            BuildSync();
            if (SyncEngine.IsConnected) _ = LoadAccountAsync();
        };
    }

    /// <summary>Shows the new account's recovery key once, and asks to keep it safe.</summary>
    private void ShowRecoveryKey(string key)
    {
        var w = Ui.MakeDialog(this, "Save your recovery key", "", "You'll need it if you forget your password.", 460);
        w.Body.Children.Add(Ui.Text("Your tasks are encrypted with your password, so nobody can reset it for you, not even the server's owner. " +
                                    "If you forget the password, this key is the only way back in. Write it down or save it somewhere safe.", "TextSecondary", 13.5));
        var box = new TextBox
        {
            Text = key,
            IsReadOnly = true,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 17,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 16, 0, 8),
            MinHeight = 52,
        };
        w.Body.Children.Add(box);
        var copy = Btn("Copy", "", () => { try { Clipboard.SetText(key); } catch { } });
        copy.HorizontalAlignment = HorizontalAlignment.Left;
        w.Body.Children.Add(copy);
        var saved = new CheckBox { Content = "I've saved my recovery key", Margin = new Thickness(0, 14, 0, 0) };
        w.Body.Children.Add(saved);
        var done = new Button { Content = "Done", Style = Ui.S("PrimaryButton"), IsEnabled = false };
        saved.Click += (_, _) => done.IsEnabled = saved.IsChecked == true;
        done.Click += (_, _) => w.Close();
        w.Body.Children.Add(Ui.Buttons(done));
        if (App.IsSelfTest) { LastRecoveryKey = key; return; }
        w.ShowDialog();
    }

    /// <summary>For the self-test.</summary>
    internal string LastRecoveryKey;

    // ---------- connected ----------

    private void BuildConnected(StackPanel left)
    {
        var s = SyncEngine.Settings;
        var card = SyncCard();
        left.Children.Add(card);
        var c = (StackPanel)card.Child;

        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
        var syncNow = new Button { Style = Ui.S("PrimaryButton"), Padding = new Thickness(16, 7, 18, 7) };
        var sn = new StackPanel { Orientation = Orientation.Horizontal };
        sn.Children.Add(new TextBlock { Text = "", Style = Ui.S("Icon"), FontSize = 13, Margin = new Thickness(0, 0, 8, 0) });
        sn.Children.Add(new TextBlock { Text = SyncEngine.Status == SyncEngine.State.Syncing ? "Syncing…" : "Sync now" });
        syncNow.Content = sn;
        syncNow.IsEnabled = SyncEngine.Status != SyncEngine.State.Syncing;
        syncNow.Click += async (_, _) =>
        {
            await SyncEngine.SyncNowAsync(manual: true);
            ShowInToast(SyncEngine.Status == SyncEngine.State.Idle ? "Up to date" : SyncEngine.StatusText);
            _ = LoadAccountAsync();
        };
        DockPanel.SetDock(syncNow, Dock.Right);
        head.Children.Add(syncNow);
        head.Children.Add(new TextBlock { Text = "Syncing with " + s.ServerName, Style = Ui.S("CardTitle"), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        c.Children.Add(head);

        bool ok = SyncEngine.Status is SyncEngine.State.Idle or SyncEngine.State.Syncing;
        var state = Banner(ok ? "" : "", ok ? "Success" : "Warning",
            SyncEngine.StatusText + (SyncEngine.Problem != null ? ". " + SyncEngine.Problem : ok ? ". Changes on this PC are sent within a few seconds, and other devices' changes arrive every minute." : ""));
        c.Children.Add(state);

        var facts = new Grid { Margin = new Thickness(0, 16, 0, 0) };
        facts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        facts.ColumnDefinitions.Add(new ColumnDefinition());
        void Fact(string k, string v)
        {
            int r = facts.RowDefinitions.Count;
            facts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var a = Ui.Text(k, "TextSecondary", 13.5);
            a.Margin = new Thickness(0, 4, 0, 4);
            var b = Ui.Text(v, "Text", 13.5);
            b.Margin = new Thickness(0, 4, 0, 4);
            Grid.SetRow(a, r);
            Grid.SetRow(b, r);
            Grid.SetColumn(b, 1);
            facts.Children.Add(a);
            facts.Children.Add(b);
        }
        Fact("Server", s.ServerUrl.TrimEnd('/'));
        Fact("Account", s.Username);
        Fact("Last synced", SyncEngine.LastSync is DateTime t ? t.ToString("MMM d, h:mm tt") : "Not yet");
        int pending = SyncEngine.PendingCount;
        Fact("Waiting to send", pending == 0 ? "Nothing" : $"{pending} change{(pending == 1 ? "" : "s")}");
        if (_account != null) Fact("On the server", $"{_account.Records:N0} encrypted records");
        c.Children.Add(facts);

        var actions = new WrapPanel { Margin = new Thickness(0, 18, 0, 0) };
        actions.Children.Add(Btn("Change password", "", ChangePassword));
        var stop = Btn("Stop syncing on this PC", "", async () =>
        {
            if (!Confirm.Ask(this, "Stop syncing on this PC?", "Your tasks stay on this PC, and stay in your account on the server. You can sign in again any time.", "Stop syncing", danger: false)) return;
            await SyncEngine.SignOutAsync();
            _account = null;
            BuildSync();
        });
        actions.Children.Add(stop);
        c.Children.Add(actions);

        // Devices
        var dev = SyncCard();
        dev.Margin = new Thickness(0, 20, 0, 0);
        left.Children.Add(dev);
        var d = (StackPanel)dev.Child;
        d.Children.Add(new TextBlock { Text = "Devices", Style = Ui.S("CardTitle"), Margin = new Thickness(0, 0, 0, 4) });
        d.Children.Add(Ui.Text("Everywhere this account is signed in. Signing a device out stops it syncing until it signs in again.", "TextSecondary", 13));
        if (_account == null)
        {
            var loading = Ui.Text("Loading…", "TextSecondary", 13.5);
            loading.Margin = new Thickness(0, 14, 0, 0);
            d.Children.Add(loading);
        }
        else
        {
            foreach (var x in _account.Devices.OrderByDescending(x => x.IsThisDevice).ThenByDescending(x => x.LastSeen))
            {
                var row = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
                var badge = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(12), Margin = new Thickness(0, 0, 14, 0) };
                badge.SetResourceReference(Border.BackgroundProperty, "SurfaceAlt");
                var ic = new TextBlock { Text = x.Platform.Contains("Android", StringComparison.OrdinalIgnoreCase) || x.Platform.Contains("iOS", StringComparison.OrdinalIgnoreCase) ? "" : "", Style = Ui.S("Icon"), FontSize = 16 };
                ic.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
                badge.Child = ic;
                row.Children.Add(badge);
                if (!x.IsThisDevice)
                {
                    var id = x.Id;
                    var signOut = Btn("Sign out", "", async () =>
                    {
                        try { await SyncEngine.SignOutDeviceAsync(id); await LoadAccountAsync(); }
                        catch (Exception ex) { ShowInToast(Friendly(ex)); }
                    });
                    signOut.VerticalAlignment = VerticalAlignment.Center;
                    DockPanel.SetDock(signOut, Dock.Right);
                    row.Children.Add(signOut);
                }
                var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                var name = new StackPanel { Orientation = Orientation.Horizontal };
                name.Children.Add(Ui.Text(x.Name, "Text", 14, FontWeights.SemiBold));
                if (x.IsThisDevice)
                {
                    var pill = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 1, 8, 2), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                    pill.SetResourceReference(Border.BackgroundProperty, "AccentSoft");
                    pill.Child = Ui.Text("This PC", "Accent", 11.5, FontWeights.SemiBold);
                    name.Children.Add(pill);
                }
                info.Children.Add(name);
                info.Children.Add(Ui.Text($"{x.Platform} · TaskHawk {x.AppVersion} · last seen {SyncEngine.Ago(x.LastSeen.ToLocalTime())}", "TextSecondary", 12.5));
                row.Children.Add(info);
                d.Children.Add(row);
            }
        }
    }

    private async Task LoadAccountAsync()
    {
        try
        {
            _account = await SyncEngine.AccountAsync();
        }
        catch (Exception)
        {
            _account = null;
        }
        if (_view == "sync" && !_syncBusy) BuildSync();
    }

    private void ChangePassword()
    {
        var w = Ui.MakeDialog(this, "Change password", "", "Your other devices are signed out and sign in with the new one.", 440);
        PasswordBox Field(string label)
        {
            w.Body.Children.Add(Label(label, top: w.Body.Children.Count == 0 ? 0 : 12));
            var p = new PasswordBox { MinHeight = 42 };
            w.Body.Children.Add(p);
            return p;
        }
        var current = Field("Current password");
        var next = Field("New password");
        var again = Field("New password again");
        var error = Ui.Text("", "Danger", 13);
        error.Margin = new Thickness(0, 10, 0, 0);
        w.Body.Children.Add(error);
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var save = new Button { Content = "Change password", IsDefault = true, Style = Ui.S("PrimaryButton") };
        save.Click += async (_, _) =>
        {
            if (next.Password != again.Password) { error.Text = "The new passwords don't match."; return; }
            save.IsEnabled = false;
            try
            {
                await SyncEngine.ChangePasswordAsync(current.Password, next.Password);
                w.Close();
                ShowInToast("Password changed");
            }
            catch (Exception ex)
            {
                error.Text = Friendly(ex);
                save.IsEnabled = true;
            }
        };
        w.Body.Children.Add(Ui.Buttons(cancel, save));
        w.ShowDialog();
    }

    // ---------- right column ----------

    private FrameworkElement HowSyncWorks()
    {
        var card = SyncCard();
        var c = (StackPanel)card.Child;
        c.Children.Add(new TextBlock { Text = "How sync works", Style = Ui.S("CardTitle"), Margin = new Thickness(0, 0, 0, 6) });
        void Item(string glyph, string title, string text)
        {
            var g = new Grid { Margin = new Thickness(0, 12, 0, 0) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(54) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            var b = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(12), VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left };
            b.SetResourceReference(Border.BackgroundProperty, "AccentSoft");
            var ic = new TextBlock { Text = glyph, Style = Ui.S("Icon"), FontSize = 15 };
            ic.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
            b.Child = ic;
            g.Children.Add(b);
            var sp = new StackPanel();
            sp.Children.Add(Ui.Text(title, "Text", 14, FontWeights.SemiBold));
            var t = Ui.Text(text, "TextSecondary", 13);
            t.LineHeight = 19;
            t.Margin = new Thickness(0, 2, 0, 0);
            sp.Children.Add(t);
            Grid.SetColumn(sp, 1);
            g.Children.Add(sp);
            c.Children.Add(g);
        }
        Item("", "Your tasks stay on this PC", "Sync adds a copy on your server. TaskHawk keeps working offline and catches up when it can reach the server.");
        Item("", "Encrypted before it leaves", "Your tasks, lists and notes are locked with your password. The server stores them but can't read them.");
        Item("", "All your PCs", "Sign in with the same account on each PC to see the same tasks everywhere. The TaskHawk phone app will use it too.");
        Item("", "Your own server", "Run TaskHawk Server on a PC, a Raspberry Pi, a NAS or with Docker. Get it from Bytehawk Servers in the Bytehawk Studio Launcher or from GitHub.");
        var buttons = new WrapPanel { Margin = new Thickness(0, 18, 0, 0) };
        buttons.Children.Add(Btn("Get TaskHawk Server", "", () => OpenUrl(ServerReleasesUrl)));
        buttons.Children.Add(Btn("Setup guide", "", () => OpenUrl(ServerGuideUrl)));
        c.Children.Add(buttons);
        return card;
    }

    // ---------- helpers ----------

    private static Border SyncCard() => new() { Style = Ui.S("Card"), Padding = new Thickness(26, 22, 26, 24), Child = new StackPanel() };

    private static TextBlock Label(string text, double top = 0) => new()
    {
        Text = text,
        FontWeight = FontWeights.SemiBold,
        FontSize = 13.5,
        Margin = new Thickness(0, top, 0, 6),
    };

    private static Border Banner(string glyph, string brush, string text)
    {
        var b = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 11, 14, 11) };
        b.SetResourceReference(Border.BackgroundProperty, brush switch { "Danger" => "DangerSoft", "Warning" => "WarningSoft", "Success" => "SuccessSoft", _ => "AccentSoft" });
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        var ic = new TextBlock { Text = glyph, Style = Ui.S("Icon"), FontSize = 14, VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 2, 0, 0) };
        ic.SetResourceReference(TextBlock.ForegroundProperty, brush);
        g.Children.Add(ic);
        var t = Ui.Text(text, "Text", 13.5);
        t.LineHeight = 19;
        Grid.SetColumn(t, 1);
        g.Children.Add(t);
        b.Child = g;
        return b;
    }

    private static RadioButton Choice(string title, string text, bool isChecked)
    {
        var sp = new StackPanel();
        sp.Children.Add(Ui.Text(title, "Text", 14, FontWeights.SemiBold));
        var t = Ui.Text(text, "TextSecondary", 13);
        t.LineHeight = 19;
        t.Margin = new Thickness(0, 3, 0, 0);
        sp.Children.Add(t);
        return new RadioButton { Style = Ui.S("ChoiceCard"), Content = sp, IsChecked = isChecked, GroupName = "syncdata" };
    }

    private static Button Link(string text, Action act)
    {
        var b = new Button { Content = text, Style = Ui.S("LinkButton"), Margin = new Thickness(0, 0, 12, 0) };
        b.Click += (_, _) => act();
        return b;
    }

    /// <summary>A sentence a person can read, for errors from the server or the network.</summary>
    private static string Friendly(Exception ex) => ex switch
    {
        SyncApiException s => s.Message,
        HttpRequestException => "Couldn't reach the server. Check the address, and that TaskHawk Server is running and this PC is on the same network.",
        TaskCanceledException => "The server took too long to answer. Check the address and try again.",
        _ => ex.Message,
    };
}

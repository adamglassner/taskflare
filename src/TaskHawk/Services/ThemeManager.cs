using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace TaskHawk.Services;

/// <summary>
/// Builds the colour palette in code and swaps it into Application.Resources (controls use DynamicResource,
/// so switching is instant). The sidebar stays deep navy in both modes, like the design; the task pane
/// is white in Light mode and dark slate in Dark mode.
/// </summary>
public static class ThemeManager
{
    public static bool IsDark { get; private set; }

    /// <summary>Colour themes, each built from a hue like WillowWallet's: tinted neutrals for the page and the sidebar, plus an accent.</summary>
    private static readonly (string Name, double Hue, double Sat)[] Hues =
    {
        ("Blue", 221, 74), ("Ember", 22, 80), ("Teal", 182, 70), ("Violet", 262, 58),
        ("Rose", 346, 62), ("Forest", 150, 52), ("Graphite", 215, 12),
    };

    public static readonly (string Name, Color Light, Color Dark)[] Accents =
        Hues.Select(h => (h.Name, AccentOf(h.Hue, h.Sat, false), AccentOf(h.Hue, h.Sat, true))).ToArray();

    private static Color AccentOf(double h, double s, bool dark) => dark
        ? Hsl(h, Math.Min(78, s + 5), s < 20 ? 70 : 64)
        : Hsl(h, s, s < 20 ? 34 : h is > 15 and < 60 ? 42 : 46);

    public static event Action ThemeChanged;

    private static ResourceDictionary _current;

    public static bool SystemUsesDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int i) return i == 0;
        }
        catch { }
        return false;
    }

    public static void Apply(AppSettings s)
    {
        IsDark = s.Theme switch
        {
            ThemeMode.Dark => true,
            ThemeMode.Light => false,
            _ => SystemUsesDark(),
        };

        var d = new ResourceDictionary();
        void B(string key, Color c) { var b = new SolidColorBrush(c); b.Freeze(); d[key] = b; d[key + "Color"] = c; }

        var theme = Hues.FirstOrDefault(x => x.Name == s.Accent);
        if (theme.Name == null) theme = Hues[0];
        double h = theme.Hue, sat = theme.Sat;
        double tint = Math.Min(sat, 30) / 30.0; // Graphite gets less tint
        var acc = AccentOf(h, sat, IsDark);
        var white = Colors.White;

        if (!IsDark)
        {
            var bg = Hsl(h, 14 * tint, 95.5);
            B("WindowBg", bg);
            B("PaneBg", bg);
            B("CardBg", white);
            B("DetailBg", white);
            B("SurfaceAlt", Hsl(h, 22 * tint + 6, 94));
            B("Text", Hsl(h, 25 * tint + 5, 11));
            B("TextSecondary", Hsl(h, 8 * tint + 4, 38));
            B("TextDim", Hsl(h, 6 * tint + 4, 57));
            B("Divider", Hsl(h, 12 * tint + 4, 89));
            B("RowBg", Color.FromArgb(0, 255, 255, 255));
            B("RowHover", Hsl(h, 22 * tint + 6, 96.5));
            B("RowSelected", Hsl(h, Math.Min(55, sat), 94.5));
            B("InputBg", white);
            B("InputBorder", Hsl(h, 12 * tint + 4, 84));
            B("ControlHoverBg", C("#0F000000"));
            B("ControlPressedBg", C("#1A000000"));
            B("ButtonBg", white);
            B("ButtonHoverBg", Hsl(h, 22 * tint + 6, 94));
            B("CheckBorder", Hsl(h, 8 * tint + 4, 62));
            B("MenuBg", white);
            B("MenuHover", Hsl(h, 22 * tint + 6, 94));
            B("MenuBorder", Hsl(h, 12 * tint + 4, 87));
            B("ToolTipBg", white);
            B("ScrollThumb", Hsl(h, 8 * tint + 4, 78));
            B("ScrollThumbHover", Hsl(h, 8 * tint + 4, 64));

            B("Sidebar", Hsl(h, 28 * tint + 8, 11));
            B("SidebarHover", Hsl(h, 22 * tint + 6, 16));
            B("SidebarSelected", Hsl(h, 22 * tint + 6, 20));
            B("SidebarCard", Hsl(h, 22 * tint + 6, 15.5));
            B("SidebarSearchBg", Hsl(h, 22 * tint + 6, 15.5));
            B("SidebarDivider", Hsl(h, 18 * tint + 6, 19));
            B("SidebarTextDim", Hsl(h, 12 * tint + 4, 74));
            B("SidebarAccent", Hsl(h, Math.Min(85, sat + 15), sat < 20 ? 76 : 70));
            B("Accent", acc);
            B("AccentHover", Blend(acc, Colors.Black, 0.12));
            B("AccentText", white);
            B("AccentSoft", Hsl(h, Math.Min(60, sat), 93));
            B("AccentSoftHover", Hsl(h, Math.Min(60, sat), 88));
        }
        else
        {
            var bg = Hsl(h, 16 * tint + 4, 7);
            var surface = Hsl(h, 14 * tint + 4, 11);
            B("WindowBg", bg);
            B("PaneBg", bg);
            B("CardBg", surface);
            B("DetailBg", surface);
            B("SurfaceAlt", Hsl(h, 14 * tint + 4, 15));
            B("Text", Hsl(h, 14 * tint + 4, 92));
            B("TextSecondary", Hsl(h, 8 * tint + 4, 65));
            B("TextDim", Hsl(h, 6 * tint + 4, 47));
            B("Divider", Hsl(h, 12 * tint + 4, 18));
            B("RowBg", Color.FromArgb(0, 0, 0, 0));
            B("RowHover", Hsl(h, 14 * tint + 4, 14));
            B("RowSelected", Hsl(h, 28 * tint + 8, 17));
            B("InputBg", surface);
            B("InputBorder", Hsl(h, 12 * tint + 4, 24));
            B("ControlHoverBg", C("#1FFFFFFF"));
            B("ControlPressedBg", C("#2BFFFFFF"));
            B("ButtonBg", Hsl(h, 14 * tint + 4, 13));
            B("ButtonHoverBg", Hsl(h, 14 * tint + 4, 18));
            B("CheckBorder", Hsl(h, 8 * tint + 4, 52));
            B("MenuBg", Hsl(h, 14 * tint + 4, 13));
            B("MenuHover", Hsl(h, 14 * tint + 4, 19));
            B("MenuBorder", Hsl(h, 12 * tint + 4, 22));
            B("ToolTipBg", Hsl(h, 14 * tint + 4, 13));
            B("ScrollThumb", Hsl(h, 10 * tint + 4, 26));
            B("ScrollThumbHover", Hsl(h, 10 * tint + 4, 36));

            B("Sidebar", Hsl(h, 22 * tint + 6, 5));
            B("SidebarHover", Hsl(h, 16 * tint + 4, 10));
            B("SidebarSelected", Hsl(h, 16 * tint + 4, 14));
            B("SidebarCard", Hsl(h, 16 * tint + 4, 9));
            B("SidebarSearchBg", Hsl(h, 16 * tint + 4, 9.5));
            B("SidebarDivider", Hsl(h, 14 * tint + 4, 13));
            B("SidebarTextDim", Hsl(h, 8 * tint + 4, 68));
            B("SidebarAccent", Hsl(h, Math.Min(85, sat + 15), sat < 20 ? 78 : 72));
            B("Accent", acc);
            B("AccentHover", Blend(acc, Colors.White, 0.12));
            B("AccentText", Hsl(h, 20 * tint + 6, 7));
            B("AccentSoft", Hsl(h, 28 * tint + 8, 17));
            B("AccentSoftHover", Hsl(h, 28 * tint + 8, 22));
        }
        B("SidebarText", C("#F6F8FC"));
        // The sidebar is a solid colour now; "SidebarBg" is kept for anything still using the old name.
        d["SidebarBg"] = d["Sidebar"];

        // Status colours (the same in every theme)
        if (IsDark)
        {
            B("Star", C("#FBBF24"));
            B("Danger", C("#F87171"));
            B("DangerSoft", C("#3A1F2A"));
            B("DangerText", C("#FCA5A5"));
            B("Warning", C("#FBBF24"));
            B("WarningSoft", C("#3A2E17"));
            B("WarningText", C("#FCD34D"));
            B("Info", C("#60A5FA"));
            B("InfoSoft", C("#1B2B4A"));
            B("Success", C("#4ADE80"));
            B("SuccessSoft", C("#16301F"));
            B("Overdue", C("#F87171"));
            B("MuseBadge", C("#C4B5FD"));
            B("MuseSoft", C("#2A2350"));
            B("Flame", C("#FDBA74"));
            B("HighPillBg", C("#4A1F27"));
            B("HighPillText", C("#FCA5A5"));
            B("MediumPillBg", C("#46351A"));
            B("MediumPillText", C("#FCD34D"));
            B("LowPillBg", C("#1C2F50"));
            B("LowPillText", C("#93C5FD"));
            B("ToastBg", Hsl(h, 14 * tint + 4, 92));
            B("ToastText", Hsl(h, 16 * tint + 4, 7));
        }
        else
        {
            B("Star", C("#F5A524"));
            B("Danger", C("#DC2626"));
            B("DangerSoft", C("#FDECEC"));
            B("DangerText", C("#FFFFFF"));
            B("Warning", C("#B86A12"));
            B("WarningSoft", C("#FEF3E2"));
            B("WarningText", C("#FFFFFF"));
            B("Info", C("#2563EB"));
            B("InfoSoft", C("#E8F0FE"));
            B("Success", C("#15803D"));
            B("SuccessSoft", C("#E3F4E8"));
            B("Overdue", C("#DC2626"));
            B("MuseBadge", C("#6D28D9"));
            B("MuseSoft", C("#EFEAFE"));
            B("Flame", C("#F97316"));
            B("HighPillBg", C("#FDE8E8"));
            B("HighPillText", C("#C81E1E"));
            B("MediumPillBg", C("#FEF0DC"));
            B("MediumPillText", C("#B45309"));
            B("LowPillBg", C("#E3EDFD"));
            B("LowPillText", C("#1D4ED8"));
            B("ToastBg", Hsl(h, 28 * tint + 8, 11));
            B("ToastText", white);
        }

        B("Selection", Color.FromArgb(0x66, acc.R, acc.G, acc.B));
        B("FocusRing", acc);

        // Names the shared control styles use
        d["ControlBorder"] = d["InputBorder"];
        d["TextDisabled"] = d["TextDim"];
        d["DialogBg"] = d["CardBg"];
        B("ControlBg", Colors.Transparent);

        var app = Application.Current;
        if (_current != null) app.Resources.MergedDictionaries.Remove(_current);
        app.Resources.MergedDictionaries.Insert(0, d);
        _current = d;

        foreach (Window w in app.Windows) ApplyTitleBar(w);
        ThemeChanged?.Invoke();
    }

    /// <summary>HSL (h 0–360, s and l 0–100) to an opaque colour.</summary>
    public static Color Hsl(double h, double s, double l)
    {
        s /= 100;
        l /= 100;
        double c = (1 - Math.Abs(2 * l - 1)) * s;
        double hp = (h % 360) / 60.0;
        double x = c * (1 - Math.Abs(hp % 2 - 1));
        (double r, double g, double b) = hp switch
        {
            < 1 => (c, x, 0.0),
            < 2 => (x, c, 0.0),
            < 3 => (0.0, c, x),
            < 4 => (0.0, x, c),
            < 5 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        double m = l - c / 2;
        byte Bt(double v) => (byte)Math.Clamp(Math.Round((v + m) * 255), 0, 255);
        return Color.FromRgb(Bt(r), Bt(g), Bt(b));
    }

    // ---------- native dark title bar ----------
    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    public static void ApplyTitleBar(Window w)
    {
        var hwnd = new WindowInteropHelper(w).Handle;
        if (hwnd == IntPtr.Zero) return;
        int on = IsDark ? 1 : 0;
        if (DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int)) != 0)
            DwmSetWindowAttribute(hwnd, 19, ref on, sizeof(int));
    }

    public static void Attach(Window w) => w.SourceInitialized += (_, _) => ApplyTitleBar(w);

    public static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    public static Color Blend(Color a, Color b, double t) => Color.FromArgb(a.A,
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
}

using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TaskHawk.Models;
using TaskHawk.Services;

namespace TaskHawk.Views;

internal static class Ui
{
    public static Style S(string key) => (Style)Application.Current.FindResource(key);

    public static TextBlock Text(string text, string brush = "Text", double size = 14, FontWeight? weight = null)
    {
        var t = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap };
        if (weight != null) t.FontWeight = weight.Value;
        t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return t;
    }

    public static CardDialog MakeDialog(Window owner, string title, string glyph = "\uE70F", string subtitle = null, double width = 440) =>
        new(owner, title, glyph, subtitle, width);

    /// <summary>A right-aligned row of dialog buttons.</summary>
    public static StackPanel Buttons(params Button[] buttons)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0) };
        for (int i = 0; i < buttons.Length; i++)
        {
            if (i < buttons.Length - 1) buttons[i].Margin = new Thickness(0, 0, 8, 0);
            row.Children.Add(buttons[i]);
        }
        return row;
    }
}

/// <summary>
/// A themed dialog in the Bytehawk style (as in WillowWallet and Guardrail): a floating rounded card with no Windows
/// frame, an icon badge, title, subtitle and close button. The main window dims behind it.
/// </summary>
public sealed class CardDialog : Window
{
    private const double ShadowRoom = 28;

    /// <summary>Put the dialog's fields here.</summary>
    public StackPanel Body { get; } = new() { Margin = new Thickness(26, 6, 26, 24) };

    public CardDialog(Window owner, string title, string glyph, string subtitle, double width)
    {
        Title = title;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        SizeToContent = SizeToContent.Height;
        Width = width + ShadowRoom * 2;
        UseLayoutRounding = true;
        FontFamily = (FontFamily)Application.Current.FindResource("UiFont");
        FontSize = 14;
        SetResourceReference(ForegroundProperty, "Text");
        if (owner != null && owner.IsVisible)
        {
            Owner = owner;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var card = new Border { CornerRadius = new CornerRadius(18), BorderThickness = new Thickness(1), Margin = new Thickness(ShadowRoom) };
        card.SetResourceReference(Border.BackgroundProperty, "CardBg");
        card.SetResourceReference(Border.BorderBrushProperty, "Divider");
        card.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 30, ShadowDepth = 6, Opacity = 0.28 };

        var stack = new StackPanel();
        var head = new Grid { Margin = new Thickness(26, 24, 18, 8), Background = Brushes.Transparent };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var badge = new Border { Width = 42, Height = 42, CornerRadius = new CornerRadius(12), Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Top };
        badge.SetResourceReference(Border.BackgroundProperty, "AccentSoft");
        var g = new TextBlock { Text = glyph, Style = Ui.S("Icon"), FontSize = 18 };
        g.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        badge.Child = g;
        head.Children.Add(badge);
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(titles, 1);
        var t = new TextBlock { Text = title, FontFamily = (FontFamily)Application.Current.FindResource("DisplayFont"), FontSize = 19, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap };
        titles.Children.Add(t);
        if (!string.IsNullOrEmpty(subtitle))
        {
            var st = Ui.Text(subtitle, "TextSecondary", 13);
            st.Margin = new Thickness(0, 2, 0, 0);
            titles.Children.Add(st);
        }
        head.Children.Add(titles);
        var close = new Button { Content = "\uE711", Style = Ui.S("IconButton"), Width = 32, Height = 32, FontSize = 11, VerticalAlignment = VerticalAlignment.Top, ToolTip = "Close (Esc)" };
        close.SetResourceReference(Control.ForegroundProperty, "TextSecondary");
        close.Click += (_, _) => Close();
        Grid.SetColumn(close, 2);
        head.Children.Add(close);
        head.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) try { DragMove(); } catch { } };
        stack.Children.Add(head);
        stack.Children.Add(Body);
        card.Child = stack;
        Content = card;

        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { Close(); e.Handled = true; } };
        Loaded += (_, _) =>
        {
            (Owner as MainWindow)?.SetDim(true);
            BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)));
        };
        Closed += (_, _) => (Owner as MainWindow)?.SetDim(false);
    }
}

/// <summary>New list / edit list: name, colour and icon.</summary>
public static class ListDialog
{
    public static bool Show(Window owner, TaskList existing, out string name, out string color, out string icon)
    {
        var w = Ui.MakeDialog(owner, existing == null ? "New list" : "Edit list", "\uE8FD",
            existing == null ? "A place for related tasks, like Work or Groceries." : "Change its name, colour or icon.", 420);
        string pickedColor = existing?.Color ?? ListColors.All[TaskStore.Lists.Count % ListColors.All.Length];
        string pickedIcon = existing?.Icon ?? "list";

        var root = w.Body;
        root.Children.Add(Ui.Text("Name", "TextSecondary", 12.5));
        root.Children.Add(new Border { Height = 6 });
        var box = new TextBox { Style = Ui.S("FieldBox"), Tag = "List name", Text = existing?.Name ?? "", MinHeight = 36 };
        root.Children.Add(box);

        root.Children.Add(new Border { Height = 14 });
        root.Children.Add(Ui.Text("Colour", "TextSecondary", 12.5));
        var colors = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        root.Children.Add(colors);
        var swatches = new List<Button>();
        var iconButtons = new List<ToggleButton>();
        foreach (var c in ListColors.All)
        {
            var b = new Button
            {
                Width = 28,
                Height = 28,
                Margin = new Thickness(0, 0, 10, 6),
                Style = Ui.S("SwatchButton"),
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(c)),
                Tag = c,
                ToolTip = c,
            };
            b.Click += (_, _) => { pickedColor = c; Mark(); };
            swatches.Add(b);
            colors.Children.Add(b);
        }

        root.Children.Add(new Border { Height = 8 });
        root.Children.Add(Ui.Text("Icon", "TextSecondary", 12.5));
        var icons = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        root.Children.Add(icons);
        foreach (var (key, glyph) in ListIcons.All)
        {
            var b = new ToggleButton { Content = glyph, Style = Ui.S("IconToggle"), FontFamily = (FontFamily)Application.Current.FindResource("IconFont"), Margin = new Thickness(0, 0, 6, 6), Tag = key };
            b.Click += (_, _) => { pickedIcon = key; Mark(); };
            iconButtons.Add(b);
            icons.Children.Add(b);
        }

        void Mark()
        {
            foreach (var s in swatches)
            {
                bool on = (string)s.Tag == pickedColor;
                s.Content = on ? new TextBlock { Text = "", FontFamily = (FontFamily)Application.Current.FindResource("IconFont"), Foreground = Brushes.White, FontSize = 12 } : null;
            }
            foreach (var b in iconButtons) b.IsChecked = (string)b.Tag == pickedIcon;
        }
        Mark();

        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var ok = new Button { Content = existing == null ? "Create list" : "Save", IsDefault = true, Style = Ui.S("AccentButton") };
        ok.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(box.Text)) { box.Focus(); return; }
            w.DialogResult = true;
        };
        root.Children.Add(Ui.Buttons(cancel, ok));
        w.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        bool result = w.ShowDialog() == true;
        name = box.Text.Trim();
        color = pickedColor;
        icon = pickedIcon;
        return result;
    }
}

/// <summary>A themed yes/no message box.</summary>
public static class Confirm
{
    public static bool Ask(Window owner, string title, string message, string yes = "Delete", bool danger = true)
    {
        var w = Ui.MakeDialog(owner, title, danger ? "\uE74D" : "\uE897", null, 420);
        var msg = Ui.Text(message, "TextSecondary", 13.5);
        msg.LineHeight = 20;
        w.Body.Children.Add(msg);
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var ok = new Button { Content = yes, IsDefault = true, Style = Ui.S("AccentButton") };
        if (danger)
        {
            ok.SetResourceReference(Control.BackgroundProperty, "Danger");
            ok.SetResourceReference(Control.BorderBrushProperty, "Danger");
            ok.Foreground = Brushes.White;
        }
        ok.Click += (_, _) => w.DialogResult = true;
        w.Body.Children.Add(Ui.Buttons(cancel, ok));
        return w.ShowDialog() == true;
    }

    public static void Info(Window owner, string title, string message, string glyph = "\uE946")
    {
        var w = Ui.MakeDialog(owner, title, glyph, null, 440);
        var msg = Ui.Text(message, "TextSecondary", 13.5);
        msg.LineHeight = 20;
        w.Body.Children.Add(msg);
        var ok = new Button { Content = "OK", IsDefault = true, IsCancel = true, Style = Ui.S("AccentButton") };
        ok.Click += (_, _) => w.Close();
        w.Body.Children.Add(Ui.Buttons(ok));
        w.ShowDialog();
    }
}

/// <summary>
/// A small card in the bottom-right corner of the screen, for reminders and "Muse added a task".
/// Several stack upwards. Reminders stay until you act on them; info cards fade after a few seconds.
/// </summary>
public sealed class Toast : Window
{
    private static readonly List<Toast> Open = new();

    public static bool Muted { get; set; }

    public static Toast Pop(string heading, string title, string detail, string glyph, string glyphBrush, IEnumerable<(string Text, Action Act, bool Accent)> actions, int autoCloseSeconds = 0, bool sound = false)
    {
        if (Muted) return null;
        var t = new Toast(heading, title, detail, glyph, glyphBrush, actions, autoCloseSeconds);
        Open.Add(t);
        t.Show();
        Arrange();
        if (sound && SettingsService.Current.PlaySound)
            try { SystemSounds.Asterisk.Play(); } catch { }
        return t;
    }

    public static void CloseAll()
    {
        foreach (var t in Open.ToList()) t.Close();
    }

    private Toast(string heading, string title, string detail, string glyph, string glyphBrush, IEnumerable<(string Text, Action Act, bool Accent)> actions, int autoCloseSeconds)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.Height;
        Width = 380;
        FontFamily = (FontFamily)Application.Current.FindResource("UiFont");

        var card = new Border { CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Padding = new Thickness(16, 14, 16, 14), Margin = new Thickness(10) };
        card.SetResourceReference(Border.BackgroundProperty, "MenuBg");
        card.SetResourceReference(Border.BorderBrushProperty, "MenuBorder");
        card.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 4, Opacity = 0.3 };

        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = new TextBlock { Text = glyph, FontFamily = (FontFamily)Application.Current.FindResource("IconFont"), FontSize = 20, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) };
        icon.SetResourceReference(TextBlock.ForegroundProperty, glyphBrush);
        g.Children.Add(icon);

        var body = new StackPanel();
        Grid.SetColumn(body, 1);
        var h = Ui.Text(heading, "TextSecondary", 12);
        body.Children.Add(h);
        var tt = Ui.Text(title, "Text", 15, FontWeights.SemiBold);
        tt.Margin = new Thickness(0, 2, 0, 0);
        body.Children.Add(tt);
        if (!string.IsNullOrEmpty(detail))
        {
            var d = Ui.Text(detail, "TextSecondary", 12.5);
            d.Margin = new Thickness(0, 2, 0, 0);
            body.Children.Add(d);
        }
        var row = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        foreach (var (text, act, accent) in actions ?? Array.Empty<(string, Action, bool)>())
        {
            var b = new Button { Content = text, Margin = new Thickness(0, 0, 8, 0), MinWidth = 70, Padding = new Thickness(12, 4, 12, 4), MinHeight = 30, FontSize = 13 };
            if (accent) b.Style = Ui.S("AccentButton");
            b.Click += (_, _) => { act?.Invoke(); Close(); };
            row.Children.Add(b);
        }
        if (row.Children.Count > 0) body.Children.Add(row);
        g.Children.Add(body);

        var close = new Button { Content = "", Style = Ui.S("IconButton"), Width = 26, Height = 26, FontSize = 10, VerticalAlignment = VerticalAlignment.Top };
        close.SetResourceReference(Control.ForegroundProperty, "TextSecondary");
        close.Click += (_, _) => Close();
        Grid.SetColumn(close, 2);
        g.Children.Add(close);

        card.Child = g;
        Content = card;
        TextElement.SetForeground(card, (Brush)Application.Current.FindResource("Text"));

        if (autoCloseSeconds > 0)
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(autoCloseSeconds) };
            timer.Tick += (_, _) => { timer.Stop(); if (!IsMouseOver) Close(); else timer.Start(); };
            timer.Start();
        }
        Closed += (_, _) => { Open.Remove(this); Arrange(); };
        SizeChanged += (_, _) => Arrange();
    }

    private static void Arrange()
    {
        var area = SystemParameters.WorkArea;
        double bottom = area.Bottom;
        foreach (var t in Open.ToList())
        {
            var hgt = double.IsNaN(t.ActualHeight) || t.ActualHeight <= 0 ? 140 : t.ActualHeight;
            t.Left = area.Right - t.Width;
            t.Top = bottom - hgt;
            bottom -= hgt - 6;
        }
    }
}

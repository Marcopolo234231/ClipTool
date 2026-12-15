using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using WinForms = System.Windows.Forms;

namespace ClipTool.Services;

/// <summary>Gibt einem Fenster das ClipTool-Design: eigene dunkle Titelleiste, runde Ecken, eigene Schrift.</summary>
public static class WindowStyling
{
    public static void Apply(Window w)
    {
        WindowChrome.SetWindowChrome(w, new WindowChrome
        {
            CaptionHeight = 38,
            ResizeBorderThickness = w.ResizeMode == ResizeMode.NoResize ? new Thickness(0) : new Thickness(6),
            GlassFrameThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),
            UseAeroCaptionButtons = false,
        });
        w.Template = (ControlTemplate)Application.Current.FindResource("DarkWindowTemplate");
        w.FontFamily = (FontFamily)Application.Current.FindResource("UiFont");

        w.CommandBindings.Add(new CommandBinding(SystemCommands.CloseWindowCommand, (_, _) => SystemCommands.CloseWindow(w)));
        w.CommandBindings.Add(new CommandBinding(SystemCommands.MinimizeWindowCommand, (_, _) => SystemCommands.MinimizeWindow(w)));
        w.CommandBindings.Add(new CommandBinding(SystemCommands.MaximizeWindowCommand, (_, _) => SystemCommands.MaximizeWindow(w)));
        w.CommandBindings.Add(new CommandBinding(SystemCommands.RestoreWindowCommand, (_, _) => SystemCommands.RestoreWindow(w)));

        w.SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(w).Handle;
            int on = 1, round = 2;
            // Dunkler Rahmen (Windows 10/11) und runde Ecken (Windows 11). Bei älteren Versionen passiert einfach nichts.
            DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int));
            DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));
        };
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
}

/// <summary>Ersatz für die graue Windows-MessageBox im ClipTool-Design. Gleiche Aufrufe wie MessageBox.Show.</summary>
public static class Dialog
{
    public static MessageBoxResult Show(string text) => Show(text, AppBranding.Name);
    public static MessageBoxResult Show(string text, string title) => Show(text, title, MessageBoxButton.OK);
    public static MessageBoxResult Show(string text, string title, MessageBoxButton buttons)
        => Show(text, title, buttons, MessageBoxImage.None);
    public static MessageBoxResult Show(string text, string title, MessageBoxButton buttons, MessageBoxImage icon)
        => Show(text, title, buttons, icon, buttons == MessageBoxButton.OK ? MessageBoxResult.OK : MessageBoxResult.Yes);

    public static MessageBoxResult Show(string text, string title, MessageBoxButton buttons, MessageBoxImage icon,
        MessageBoxResult defaultResult)
    {
        var app = Application.Current;
        var result = buttons switch
        {
            MessageBoxButton.YesNo => MessageBoxResult.No,
            MessageBoxButton.YesNoCancel or MessageBoxButton.OKCancel => MessageBoxResult.Cancel,
            _ => MessageBoxResult.OK,
        };

        var win = new Window
        {
            Title = title,
            Width = 470,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Background = (Brush)app.FindResource("PanelBrush"),
            Foreground = (Brush)app.FindResource("TextBrush"),
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        WindowStyling.Apply(win);
        var owner = app.Windows.OfType<Window>().FirstOrDefault(x => x.IsActive && x != win && x.IsVisible)
                    ?? app.Windows.OfType<Window>().FirstOrDefault(x => x.IsVisible && x is MainWindow);
        if (owner != null && owner.IsVisible) win.Owner = owner;
        else { win.WindowStartupLocation = WindowStartupLocation.CenterScreen; win.Topmost = true; }

        var (glyph, color) = icon switch
        {
            MessageBoxImage.Error => ("", "DangerBrush"),
            MessageBoxImage.Warning => ("", "WarnBrush"),
            MessageBoxImage.Question => ("", "AccentBrush"),
            MessageBoxImage.Information => ("", "AccentBrush"),
            _ => ("", ""),
        };

        var root = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        if (glyph != "")
        {
            var ic = new TextBlock
            {
                Text = glyph, FontFamily = (FontFamily)app.FindResource("IconFont"), FontSize = 22,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0),
            };
            ic.SetResourceReference(TextBlock.ForegroundProperty, color);
            DockPanel.SetDock(ic, Dock.Left);
            head.Children.Add(ic);
        }
        head.Children.Add(new TextBlock { Text = title.Replace("ClipTool – ", ""), FontSize = 17, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
        root.Children.Add(head);
        root.Children.Add(new TextBlock
        {
            Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 13.5, LineHeight = 20,
            Foreground = (Brush)app.FindResource("SubTextBrush"),
        });

        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0) };
        void Add(string label, MessageBoxResult r, bool primary)
        {
            var b = new Button { Content = label, Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(18, 8, 18, 8), MinWidth = 90 };
            if (primary) b.Style = (Style)app.FindResource("AccentButton");
            if (r == defaultResult) b.IsDefault = true;
            if (r is MessageBoxResult.Cancel or MessageBoxResult.No && buttons != MessageBoxButton.YesNoCancel) b.IsCancel = true;
            if (r == MessageBoxResult.Cancel) b.IsCancel = true;
            b.Click += (_, _) => { result = r; win.Close(); };
            btns.Children.Add(b);
        }
        switch (buttons)
        {
            case MessageBoxButton.YesNo:
                Add("Nein", MessageBoxResult.No, false);
                Add("Ja", MessageBoxResult.Yes, true);
                break;
            case MessageBoxButton.YesNoCancel:
                Add("Abbrechen", MessageBoxResult.Cancel, false);
                Add("Nein", MessageBoxResult.No, false);
                Add("Ja", MessageBoxResult.Yes, true);
                break;
            case MessageBoxButton.OKCancel:
                Add("Abbrechen", MessageBoxResult.Cancel, false);
                Add("OK", MessageBoxResult.OK, true);
                break;
            default:
                Add("OK", MessageBoxResult.OK, true);
                break;
        }
        root.Children.Add(btns);
        win.Content = root;
        win.ShowDialog();
        return result;
    }
}

/// <summary>Dunkles Tray-Menü statt dem hellen Windows-Menü.</summary>
public sealed class DarkMenuRenderer : WinForms.ToolStripProfessionalRenderer
{
    public DarkMenuRenderer() : base(new DarkColors()) => RoundedEdges = false;

    protected override void OnRenderItemText(WinForms.ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = System.Drawing.Color.FromArgb(232, 234, 240);
        base.OnRenderItemText(e);
    }

    private sealed class DarkColors : WinForms.ProfessionalColorTable
    {
        private static readonly System.Drawing.Color Bg = System.Drawing.Color.FromArgb(27, 31, 39);
        private static readonly System.Drawing.Color Hover = System.Drawing.Color.FromArgb(38, 43, 54);
        private static readonly System.Drawing.Color Line = System.Drawing.Color.FromArgb(44, 49, 61);
        public override System.Drawing.Color ToolStripDropDownBackground => Bg;
        public override System.Drawing.Color ImageMarginGradientBegin => Bg;
        public override System.Drawing.Color ImageMarginGradientMiddle => Bg;
        public override System.Drawing.Color ImageMarginGradientEnd => Bg;
        public override System.Drawing.Color MenuBorder => Line;
        public override System.Drawing.Color MenuItemBorder => Hover;
        public override System.Drawing.Color MenuItemSelected => Hover;
        public override System.Drawing.Color MenuItemSelectedGradientBegin => Hover;
        public override System.Drawing.Color MenuItemSelectedGradientEnd => Hover;
        public override System.Drawing.Color SeparatorDark => Line;
        public override System.Drawing.Color SeparatorLight => Line;
    }
}

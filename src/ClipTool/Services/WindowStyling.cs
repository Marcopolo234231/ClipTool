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
            HwndSource.FromHwnd(hwnd)?.AddHook((IntPtr h, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
            {
                if (msg == WM_GETMINMAXINFO) FitMaximizedToWorkArea(w, h, lParam);
                else if (msg == WM_SETTEXT || msg == WM_SETICON)
                {
                    // Windows malt beim Ändern von Titel oder Symbol die alte graue Titelleiste mit den
                    // klassischen Knöpfen über unser Fenster (oben rechts sichtbar, bis das Fenster neu gezeichnet wird).
                    // Darum das Fenster dafür kurz als unsichtbar markieren, dann malt Windows nichts.
                    handled = true;
                    return DefWindowProcWithoutPainting(h, msg, wParam, lParam);
                }
                else if (msg == WM_NCUAHDRAWCAPTION || msg == WM_NCUAHDRAWFRAME)
                {
                    // Gleiches Problem über die (nicht dokumentierten) Design-Nachrichten: nichts malen
                    handled = true;
                }
                return IntPtr.Zero;
            });
        };
    }

    /// <summary>Innenabstand im maximierten Zustand. Normal 7 (das Fenster ragt über den Rand),
    /// 0 wenn das Fenster genau auf die Arbeitsfläche gesetzt wurde (automatisch ausgeblendete Taskleiste).</summary>
    public static readonly DependencyProperty MaximizedPaddingProperty = DependencyProperty.RegisterAttached(
        "MaximizedPadding", typeof(Thickness), typeof(WindowStyling), new PropertyMetadata(new Thickness(7)));
    public static Thickness GetMaximizedPadding(DependencyObject o) => (Thickness)o.GetValue(MaximizedPaddingProperty);
    public static void SetMaximizedPadding(DependencyObject o, Thickness v) => o.SetValue(MaximizedPaddingProperty, v);

    /// <summary>
    /// Ist die Taskleiste auf "automatisch ausblenden" gestellt, deckt ein maximiertes Fenster sonst den ganzen
    /// Bildschirm ab und Windows blendet die Taskleiste nicht mehr ein (gilt als Vollbild). Darum lassen wir am
    /// Rand mit der Taskleiste 2 Pixel frei, damit die Maus dort die Taskleiste wieder hervorholt.
    /// Ohne ausgeblendete Taskleiste bleibt alles wie bisher.
    /// </summary>
    private static void FitMaximizedToWorkArea(Window w, IntPtr hwnd, IntPtr lParam)
    {
        var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        if (monitor == IntPtr.Zero) return;
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(monitor, ref info)) return;

        var mon = info.rcMonitor;
        bool left = HasAutoHideBar(ABE_LEFT, mon), top = HasAutoHideBar(ABE_TOP, mon),
             right = HasAutoHideBar(ABE_RIGHT, mon), bottom = HasAutoHideBar(ABE_BOTTOM, mon);
        if (!(left || top || right || bottom))
        {
            if (GetMaximizedPadding(w) != new Thickness(7)) w.Dispatcher.InvokeAsync(() => SetMaximizedPadding(w, new Thickness(7)));
            return;
        }

        const int gap = 2;
        var work = info.rcWork;
        int l = work.Left + (left ? gap : 0), t = work.Top + (top ? gap : 0);
        int r = work.Right - (right ? gap : 0), b = work.Bottom - (bottom ? gap : 0);

        var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
        mmi.ptMaxPosition = new POINT { X = l - mon.Left, Y = t - mon.Top };
        mmi.ptMaxSize = new POINT { X = r - l, Y = b - t };
        if (mmi.ptMaxTrackSize.X < r - l) mmi.ptMaxTrackSize.X = r - l;
        if (mmi.ptMaxTrackSize.Y < b - t) mmi.ptMaxTrackSize.Y = b - t;
        Marshal.StructureToPtr(mmi, lParam, false);

        if (GetMaximizedPadding(w) != new Thickness(0)) w.Dispatcher.InvokeAsync(() => SetMaximizedPadding(w, new Thickness(0)));
    }

    private static bool HasAutoHideBar(uint edge, RECT monitor)
    {
        // Windows 8+: fragt pro Bildschirm und Rand nach einer automatisch ausgeblendeten Leiste.
        var abd = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>(), uEdge = edge, rc = monitor };
        if (SHAppBarMessage(ABM_GETAUTOHIDEBAREX, ref abd) != IntPtr.Zero) return true;

        // Rückfall: Haupt-Taskleiste auf automatisch ausblenden und auf diesem Rand dieses Bildschirms?
        var state = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>() };
        if (((long)SHAppBarMessage(ABM_GETSTATE, ref state) & ABS_AUTOHIDE) == 0) return false;
        var pos = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>() };
        if (SHAppBarMessage(ABM_GETTASKBARPOS, ref pos) == IntPtr.Zero || pos.uEdge != edge) return false;
        var c = new POINT { X = (pos.rc.Left + pos.rc.Right) / 2, Y = (pos.rc.Top + pos.rc.Bottom) / 2 };
        return c.X >= monitor.Left && c.X < monitor.Right && c.Y >= monitor.Top && c.Y < monitor.Bottom;
    }

    private static IntPtr DefWindowProcWithoutPainting(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam)
    {
        var style = GetWindowLongPtr(hwnd, GWL_STYLE).ToInt64();
        bool visible = (style & WS_VISIBLE) != 0;
        if (visible) SetWindowLongPtr(hwnd, GWL_STYLE, new IntPtr(style & ~WS_VISIBLE));
        var result = DefWindowProc(hwnd, msg, wParam, lParam);
        if (visible) SetWindowLongPtr(hwnd, GWL_STYLE, new IntPtr(style));
        return result;
    }

    private const int WM_GETMINMAXINFO = 0x0024;
    private const int WM_SETTEXT = 0x000C, WM_SETICON = 0x0080;
    private const int WM_NCUAHDRAWCAPTION = 0x00AE, WM_NCUAHDRAWFRAME = 0x00AF;
    private const int GWL_STYLE = -16;
    private const long WS_VISIBLE = 0x10000000;
    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const uint ABM_GETSTATE = 4, ABM_GETTASKBARPOS = 5, ABM_GETAUTOHIDEBAREX = 0x0B;
    private const long ABS_AUTOHIDE = 1;
    private const uint ABE_LEFT = 0, ABE_TOP = 1, ABE_RIGHT = 2, ABE_BOTTOM = 3;

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO { public POINT ptReserved, ptMaxSize, ptMaxPosition, ptMinTrackSize, ptMaxTrackSize; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
    [StructLayout(LayoutKind.Sequential)]
    private struct APPBARDATA { public int cbSize; public IntPtr hWnd; public uint uCallbackMessage, uEdge; public RECT rc; public IntPtr lParam; }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
    [DllImport("user32.dll", EntryPoint = "DefWindowProcW", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
    [DllImport("shell32.dll")] private static extern IntPtr SHAppBarMessage(uint msg, ref APPBARDATA data);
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

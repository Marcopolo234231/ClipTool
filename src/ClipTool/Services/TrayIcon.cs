using WinForms = System.Windows.Forms;

namespace ClipTool.Services;

/// <summary>Das Symbol unten rechts in der Taskleiste (Infobereich).</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly WinForms.NotifyIcon _icon;
    private readonly WinForms.ToolStripMenuItem _replayItem;
    private readonly WinForms.ToolStripMenuItem _recordItem;

    public TrayIcon(App app)
    {
        _icon = new WinForms.NotifyIcon
        {
            Icon = LoadIcon(),
            Text = "ClipTool",
            Visible = true,
        };

        var menu = new WinForms.ContextMenuStrip
        {
            Renderer = new DarkMenuRenderer(),
            ShowImageMargin = false,
            Font = new System.Drawing.Font("Segoe UI", 9.5f),
            Padding = new WinForms.Padding(4),
        };
        menu.Items.Add("Öffnen", null, (_, _) => app.ShowMainWindow());
        menu.Items.Add("Clip speichern", null, async (_, _) => await App.Ctl.SaveClipAsync());
        menu.Items.Add("Screenshot", null, async (_, _) => await App.Ctl.TakeScreenshotAsync());
        _replayItem = new WinForms.ToolStripMenuItem("Replay-Puffer starten", null, async (_, _) => await App.Ctl.ToggleReplayAsync());
        menu.Items.Add(_replayItem);
        _recordItem = new WinForms.ToolStripMenuItem("Aufnahme starten", null, async (_, _) => await App.Ctl.ToggleRecordAsync());
        menu.Items.Add(_recordItem);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Beenden", null, (_, _) => app.ExitApp());
        menu.Opening += (_, _) =>
        {
            _replayItem.Text = App.Ctl.ReplayActive ? "Replay-Puffer stoppen" : "Replay-Puffer starten";
            _recordItem.Text = App.Ctl.RecordActive ? "Aufnahme stoppen" : "Aufnahme starten";
        };
        _icon.ContextMenuStrip = menu;

        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left) app.ShowMainWindow();
        };
    }

    public void ShowInfo(string title, string text)
    {
        try { _icon.ShowBalloonTip(3000, title, text, WinForms.ToolTipIcon.Info); } catch { }
    }

    public void SetStatus(string text)
    {
        var t = "ClipTool – " + text;
        _icon.Text = t.Length > 63 ? t[..63] : t; // Windows erlaubt max. 63 Zeichen
    }

    private static System.Drawing.Icon LoadIcon()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
        try { if (File.Exists(path)) return new System.Drawing.Icon(path); } catch { }
        return System.Drawing.SystemIcons.Application;
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}

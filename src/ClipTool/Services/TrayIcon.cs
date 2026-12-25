using System.Runtime.InteropServices;
using WinForms = System.Windows.Forms;

namespace ClipTool.Services;

/// <summary>Das Symbol unten rechts in der Taskleiste (Infobereich).</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly WinForms.NotifyIcon _icon;
    private readonly WinForms.ToolStripMenuItem _replayItem;
    private readonly WinForms.ToolStripMenuItem _recordItem;
    private readonly WinForms.ToolStripMenuItem _pauseItem;
    private string _status = "";
    private System.Drawing.Icon? _customIcon;

    public TrayIcon(App app)
    {
        _icon = new WinForms.NotifyIcon
        {
            Icon = LoadIcon(),
            Text = AppBranding.Name,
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
        _pauseItem = new WinForms.ToolStripMenuItem("Aufnahme pausieren", null, async (_, _) => await App.Ctl.ToggleRecordPauseAsync());
        menu.Items.Add(_pauseItem);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Neu starten", null, (_, _) => app.RestartApp());
        menu.Items.Add("Beenden", null, (_, _) => app.QuitApp());
        menu.Opening += (_, _) =>
        {
            _replayItem.Text = App.Ctl.ReplayActive ? "Replay-Puffer stoppen" : "Replay-Puffer starten";
            _recordItem.Text = App.Ctl.RecordActive ? "Aufnahme stoppen" : "Aufnahme starten";
            _pauseItem.Text = App.Ctl.RecordPaused ? "Aufnahme fortsetzen" : "Aufnahme pausieren";
            _pauseItem.Visible = App.Ctl.RecordActive;
        };
        _icon.ContextMenuStrip = menu;

        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left) app.ShowMainWindow();
        };

        ApplyBranding();
    }

    public void ShowInfo(string title, string text)
    {
        try { _icon.ShowBalloonTip(3000, title, text, WinForms.ToolTipIcon.Info); } catch { }
    }

    public void SetStatus(string text)
    {
        _status = text;
        UpdateText();
    }

    private void UpdateText()
    {
        var t = string.IsNullOrEmpty(_status) ? AppBranding.Name : AppBranding.Name + " – " + _status;
        _icon.Text = t.Length > 63 ? t[..63] : t; // Windows erlaubt max. 63 Zeichen
    }

    /// <summary>Eigenen App-Namen und eigenes Bild übernehmen (oder zurück zum normalen Symbol).</summary>
    public void ApplyBranding()
    {
        var old = _customIcon;
        _customIcon = AppBranding.CustomIconPath is { } path ? IconFromImage(path) : null;
        _icon.Icon = _customIcon ?? LoadIcon();
        old?.Dispose();
        UpdateText();
    }

    /// <summary>Macht aus einem PNG ein kleines Windows-Symbol für den Infobereich.</summary>
    private static System.Drawing.Icon? IconFromImage(string path)
    {
        try
        {
            using var src = new System.Drawing.Bitmap(path);
            using var small = new System.Drawing.Bitmap(32, 32);
            using (var g = System.Drawing.Graphics.FromImage(small))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.DrawImage(src, 0, 0, 32, 32);
            }
            var handle = small.GetHicon();
            try
            {
                using var tmp = System.Drawing.Icon.FromHandle(handle);
                return (System.Drawing.Icon)tmp.Clone(); // eigene Kopie, damit das Handle frei gegeben werden kann
            }
            finally { DestroyIcon(handle); }
        }
        catch (Exception ex)
        {
            ClipTool.Core.Log.Write("Eigenes App-Bild für Tray ging nicht: " + ex.Message);
            return null;
        }
    }

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);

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
        _customIcon?.Dispose();
    }
}

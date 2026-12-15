using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using ClipTool.Core;
using ClipTool.Services;

namespace ClipTool;

/// <summary>Welches Symbol links im Popup steht.</summary>
public enum OverlayIcon
{
    /// <summary>Häkchen in der Akzentfarbe (Clip/Screenshot gespeichert).</summary>
    Saved,
    /// <summary>Roter Aufnahme-Punkt (Aufnahme gestartet).</summary>
    Record,
}

/// <summary>
/// Das Popup oben links ("Clip gespeichert"), wie bei Medal.
/// Es ist für Bildschirmaufnahmen unsichtbar, landet also nicht im nächsten Clip.
/// </summary>
public partial class OverlayWindow : Window
{
    private readonly DispatcherTimer _hideTimer = new();

    public OverlayWindow()
    {
        InitializeComponent();
        _hideTimer.Tick += (_, _) => { _hideTimer.Stop(); FadeOut(); };
        SourceInitialized += (_, _) => MakeInvisibleForCapture();
    }

    private void MakeInvisibleForCapture()
    {
        var hwnd = new WindowInteropHelper(this).Handle;

        // Klicks gehen durch, taucht nicht in Alt+Tab auf, klaut dem Spiel nicht den Fokus
        var ex = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64();
        ex |= Native.WS_EX_TRANSPARENT | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE;
        Native.SetWindowLongPtr(hwnd, Native.GWL_EXSTYLE, new IntPtr(ex));

        // Von OBS & Co. nicht aufnehmen lassen
        if (!Native.SetWindowDisplayAffinity(hwnd, Native.WDA_EXCLUDEFROMCAPTURE))
            Log.Write("Popup: SetWindowDisplayAffinity hat nicht geklappt (Windows zu alt?). Fehler " +
                      System.Runtime.InteropServices.Marshal.GetLastWin32Error());
    }

    public void ShowMessage(string title, string subtitle, double seconds, OverlayIcon icon = OverlayIcon.Saved)
    {
        TitleText.Text = title;
        SubText.Text = subtitle;
        CheckBadge.Visibility = Visibility.Collapsed;
        IconGlyph.Visibility = Visibility.Visible;
        if (icon == OverlayIcon.Record)
        {
            IconGlyph.Text = "\uE7C8"; // Aufnahme-Punkt
            IconCircle.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "DangerBrush");
        }
        else if (AppBranding.CustomIcon is { } custom)
        {
            // Eigenes App-Bild im Kreis, Häkchen klein daneben
            IconCircle.Background = new System.Windows.Media.ImageBrush(custom) { Stretch = System.Windows.Media.Stretch.UniformToFill };
            IconGlyph.Visibility = Visibility.Collapsed;
            CheckBadge.Visibility = Visibility.Visible;
        }
        else
        {
            IconGlyph.Text = "\uE73E"; // Häkchen
            IconCircle.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "AccentBrush");
        }

        // Oben links auf dem Hauptbildschirm
        Left = SystemParameters.WorkArea.Left + 24;
        Top = SystemParameters.WorkArea.Top + 24;

        if (!IsVisible) Show();
        Topmost = false; Topmost = true; // nach vorne holen

        var fade = new DoubleAnimation(1, TimeSpan.FromMilliseconds(180));
        var slide = new DoubleAnimation(-20, 0, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        Root.BeginAnimation(OpacityProperty, fade);
        Slide.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, slide);

        _hideTimer.Stop();
        _hideTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(seconds, 1, 30));
        _hideTimer.Start();
    }

    private void FadeOut()
    {
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(300));
        fade.Completed += (_, _) =>
        {
            if (!_hideTimer.IsEnabled) Hide();
        };
        Root.BeginAnimation(OpacityProperty, fade);
    }
}

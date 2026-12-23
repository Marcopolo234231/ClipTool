using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using ClipTool.Services;
using ClipTool.Views;

namespace ClipTool;

public partial class MainWindow : Window
{
    private readonly Dictionary<string, UserControl> _views = new();
    private bool _hintShown;
    private readonly DispatcherTimer _recordTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    public MainWindow()
    {
        InitializeComponent();
        WindowStyling.Apply(this);
        App.Ctl.PropertyChanged += (_, _) => Dispatcher.BeginInvoke(UpdateStatus);
        App.Ctl.SettingsChanged += () => Dispatcher.BeginInvoke(() => { UpdateProfile(); UpdateStatus(); });
        _recordTimer.Tick += (_, _) => UpdateRecordTime();
        VersionLabel.Text = "Version " + GitHubUpdater.CurrentVersion;
        UpdateStatus();
        UpdateProfile();
        ShowView("library");
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton rb && rb.Tag is string key && Host != null)
            ShowView(key);
    }

    public void ShowView(string key)
    {
        if (!_views.TryGetValue(key, out var view))
        {
            view = key switch
            {
                "recap" => new RecapView(),
                "profile" => new ProfileView(),
                "customize" => new CustomizeView(),
                "settings" => new SettingsView(),
                _ => new LibraryView(),
            };
            _views[key] = view;
        }
        Host.Content = view;
    }

    private void UpdateStatus()
    {
        var c = App.Ctl;
        ObsDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, c.ObsConnected ? "SuccessBrush" : "DangerBrush");
        ObsText.Text = c.ObsStatus;
        ReplayDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, c.ReplayActive ? "SuccessBrush" : "SubTextBrush");
        ReplayText.Text = c.ReplayActive ? "Replay-Puffer läuft" : "Replay-Puffer aus";
        GameText.Text = c.CurrentGame != null ? "Erkannt: " + c.CurrentGame : "Kein Spiel erkannt";
        ReplayButton.Content = c.ReplayActive ? "Replay-Puffer stoppen" : "Replay-Puffer starten";
        ReplayButton.IsEnabled = c.ObsConnected;
        SaveClipButton.IsEnabled = c.ObsConnected && c.ReplayActive;

        RecordRow.Visibility = c.RecordActive ? Visibility.Visible : Visibility.Collapsed;
        RecordButtonText.Text = c.RecordActive ? "Aufnahme stoppen" : "Aufnahme starten";
        RecordButtonIcon.Text = c.RecordActive ? "\uE71A" : "\uE7C8"; // Stopp-Quadrat / Aufnahme-Punkt
        RecordButton.IsEnabled = c.ObsConnected;
        ScreenshotButton.IsEnabled = c.ObsConnected;
        RecordPauseButton.Visibility = c.RecordActive ? Visibility.Visible : Visibility.Collapsed;
        RecordPauseIcon.Text = c.RecordPaused ? "\uE768" : "\uE769"; // Weiter / Pause

        var s = c.Settings;
        SaveClipButton.ToolTip = WithHotkey(c.ReplayActive ? "Clip speichern" : "Clip speichern (dafür muss der Replay-Puffer laufen)", s.ClipHotkey);
        ScreenshotButton.ToolTip = WithHotkey("Screenshot machen", s.ScreenshotHotkey);
        ReplayButton.ToolTip = WithHotkey("Replay-Puffer starten oder stoppen", s.ReplayHotkey);
        RecordButton.ToolTip = WithHotkey(c.RecordActive ? "Aufnahme stoppen" : "Aufnahme starten", s.RecordHotkey);
        RecordPauseButton.ToolTip = WithHotkey(c.RecordPaused ? "Aufnahme fortsetzen" : "Aufnahme pausieren", s.RecordPauseHotkey);
        if (c.RecordActive && !_recordTimer.IsEnabled) _recordTimer.Start();
        else if (!c.RecordActive) _recordTimer.Stop();
        UpdateRecordTime();
    }

    private static string WithHotkey(string text, string hotkey)
        => string.IsNullOrWhiteSpace(hotkey) ? text : $"{text} · {hotkey}";

    /// <summary>"Aufnahme läuft · 12:34", jede Sekunde neu, solange aufgenommen wird.</summary>
    private void UpdateRecordTime()
    {
        var text = App.Ctl.RecordPaused ? "Pausiert" : "Aufnahme läuft";
        RecordText.Text = App.Ctl.RecordElapsed is { } t ? $"{text} · {AppController.FormatDuration(t)}" : text;
    }

    private void UpdateProfile()
    {
        var p = App.Ctl.Settings.Profile;

        // Logo oben links: eigenes App-Bild oder das normale Symbol
        if (AppBranding.CustomIcon is { } logo)
        {
            LogoCustom.Background = new ImageBrush(logo) { Stretch = Stretch.UniformToFill };
            LogoCustom.Visibility = Visibility.Visible;
            LogoDefault.Visibility = Visibility.Collapsed;
        }
        else
        {
            LogoCustom.Visibility = Visibility.Collapsed;
            LogoDefault.Visibility = Visibility.Visible;
        }

        ProfileName.Text = string.IsNullOrWhiteSpace(p.Name) ? "Profil" : p.Name;
        var img = UiHelpers.LoadImage(p.AvatarPath, 96);
        if (img != null)
        {
            AvatarCircle.Fill = new ImageBrush(img) { Stretch = Stretch.UniformToFill };
            AvatarInitial.Visibility = Visibility.Collapsed;
        }
        else
        {
            AvatarCircle.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "AccentBrush");
            AvatarInitial.Text = string.IsNullOrWhiteSpace(p.Name) ? "?" : p.Name.Trim()[..1].ToUpper();
            AvatarInitial.Visibility = Visibility.Visible;
        }
    }

    private void Profile_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        foreach (var rb in FindNav()) if (rb.Tag as string == "profile") rb.IsChecked = true;
    }

    private IEnumerable<RadioButton> FindNav()
    {
        if (NavLibrary.Parent is Panel p) return p.Children.OfType<RadioButton>();
        return Enumerable.Empty<RadioButton>();
    }

    private async void SaveClip_Click(object sender, RoutedEventArgs e) => await App.Ctl.SaveClipAsync();
    private async void Screenshot_Click(object sender, RoutedEventArgs e) => await App.Ctl.TakeScreenshotAsync();
    private async void ToggleRecordPause_Click(object sender, RoutedEventArgs e) => await App.Ctl.ToggleRecordPauseAsync();
    private async void ToggleReplay_Click(object sender, RoutedEventArgs e) => await App.Ctl.ToggleReplayAsync();
    private async void ToggleRecord_Click(object sender, RoutedEventArgs e) => await App.Ctl.ToggleRecordAsync();

    protected override void OnClosing(CancelEventArgs e)
    {
        // X schliesst nicht, sondern versteckt nur → läuft im Tray weiter
        if (!App.IsExiting)
        {
            e.Cancel = true;
            Hide();
            if (!_hintShown)
            {
                _hintShown = true;
                ((App)Application.Current).ShowTrayInfo(AppBranding.Name + " läuft weiter",
                    "Zum Beenden: Rechtsklick auf das Symbol unten rechts → Beenden.");
            }
        }
        base.OnClosing(e);
    }
}

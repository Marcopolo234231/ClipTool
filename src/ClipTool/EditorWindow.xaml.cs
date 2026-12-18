using System.Collections.ObjectModel;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ClipTool.Core;
using ClipTool.Services;
using Microsoft.Win32;

namespace ClipTool;

/// <summary>Eine Tonspur im Editor: Name, Lautstärke (Regler + %-Feld) und Stumm.</summary>
public class TrackVm : ObservableObject
{
    public const double SliderMax = 400;
    private static readonly string[] Colors = { "#9AA3B2", "#4EA8FF", "#7C5CFF", "#3DDC97", "#FFB547", "#FF5C7A", "#2DD4BF", "#F472B6" };

    public int Index { get; }
    public string Name { get; }
    public string Sub => $"Spur {Index + 1}";
    public Brush ColorBrush { get; }

    public event Action<TrackVm>? Changed;

    public TrackVm(int index, string name)
    {
        Index = index;
        Name = name;
        var brush = new SolidColorBrush(UiHelpers.ParseColor(Colors[index % Colors.Length], System.Windows.Media.Colors.Gray));
        brush.Freeze();
        ColorBrush = brush;
    }

    private double _volume = 100;
    /// <summary>Lautstärke in Prozent (100 = original). Keine Obergrenze.</summary>
    public double Volume
    {
        get => _volume;
        set
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) return;
            if (Set(ref _volume, Math.Max(0, value)))
            {
                Raise(nameof(SliderValue));
                Raise(nameof(VolumeText));
                Raise(nameof(DbText));
                Changed?.Invoke(this);
            }
        }
    }

    /// <summary>Der Regler geht bis 400 %. Was darüber ist, geht nur übers Feld.</summary>
    public double SliderValue
    {
        get => Math.Min(_volume, SliderMax);
        set
        {
            // Wenn das Feld z.B. 800 % hat, soll der Regler am Anschlag das nicht auf 400 zurücksetzen
            if (_volume > SliderMax && value >= SliderMax) return;
            Volume = Math.Round(value);
        }
    }

    public string VolumeText
    {
        get => _volume.ToString("0.#", CultureInfo.CurrentCulture);
        set
        {
            var s = (value ?? "").Replace("%", "").Trim().Replace(',', '.');
            if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v >= 0)
                Volume = v;
            else
                Raise(nameof(VolumeText)); // ungültig → alten Wert wieder anzeigen
        }
    }

    public string DbText => _volume <= 0 ? "−∞ dB" : (20 * Math.Log10(_volume / 100)).ToString("+0.0;−0.0;0.0", CultureInfo.InvariantCulture) + " dB";

    private bool _muted;
    public bool Muted
    {
        get => _muted;
        set { if (Set(ref _muted, value)) Changed?.Invoke(this); }
    }
}

public partial class EditorWindow : Window
{
    private readonly ClipInfo _clip;
    private readonly ObservableCollection<TrackVm> _tracks = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private AudioPreview? _audio;
    private ClipProbe? _probe;
    private double _duration;
    private bool _playing;
    private bool _exporting;
    private string? _lastExport;
    private DateTime _lastResync = DateTime.MinValue;

    // Vorspulen: Während dem Abspielen wird kurz angehalten, gesprungen und danach weitergespielt.
    // So muss der Video-Decoder nicht im Lauf neu anfangen (das gab Zeitlupe + Ton, der sich wiederholt).
    private readonly DispatcherTimer _resumeTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private bool _seekPaused;
    private double _seekTarget;
    private DateTime _seekHoldUntil = DateTime.MinValue;
    private bool _ready;

    // Effekte
    private double _cropX = 0.5;
    // Tempo und Rausschneiden: fertige Bereiche und der Teil, der gerade gewählt wird (Zeiten im Original)
    private List<EditRange> _ranges = new();
    private double? _rangeA, _rangeB;
    private bool _draggingCrop;
    private double _dragOffset;

    // Tonwellen
    private readonly List<ClipTool.Controls.WaveformView> _waves = new();

    // Logo: Einstellungen werden beim Öffnen geladen; solange das läuft, nichts speichern
    private bool _loadingLogo;

    public EditorWindow(ClipInfo clip)
    {
        InitializeComponent();
        WindowStyling.Apply(this);
        _clip = clip;
        TrackList.ItemsSource = _tracks;
        TitleText.Text = clip.DisplayTitle;
        InfoText.Text = $"{UiHelpers.FormatDate(clip.Date)} · {clip.FileName}";
        Title = $"{clip.DisplayTitle} – Clip bearbeiten";

        Bar.SeekRequested += t => Seek(t);
        Bar.StartChanged += _ => { UpdateTrimTexts(); if (Bar.Position < Bar.Start) Seek(Bar.Start); };
        Bar.EndChanged += _ => { UpdateTrimTexts(); if (Bar.Position > Bar.End) Seek(Bar.End); };
        _timer.Tick += (_, _) => OnTimer();
        _resumeTimer.Tick += (_, _) => ResumeAfterSeek();

        LoadLogoSettings();
        Loaded += async (_, _) => await LoadAsync();
        PreviewKeyDown += OnKey;
    }

    private async Task LoadAsync()
    {
        var ff = App.Ctl.FFmpeg;
        if (!ff.IsAvailable)
        {
            LoadingText.Text = "FFmpeg wurde nicht gefunden. Ohne FFmpeg kann der Editor die Tonspuren nicht laden.\n" +
                               "Installier es (siehe Anleitung) oder trag den Ordner in den Einstellungen ein.";
            return;
        }

        try
        {
            _probe = await ff.ProbeAsync(_clip.Path);
            _duration = _probe.Duration;
            InfoText.Text = $"{UiHelpers.FormatDate(_clip.Date)} · {_probe.Width}×{_probe.Height} · " +
                            $"{Math.Round(_probe.Fps)} FPS · {_probe.AudioTrackCount} Tonspuren · {_clip.FileName}";

            // Spuren anlegen: Name aus der Datei (falls vorhanden), sonst aus den Einstellungen
            var s = App.Ctl.Settings;
            for (int i = 0; i < _probe.AudioTrackCount; i++)
            {
                // Name: aus der Datei → wie die Spur beim Aufnehmen hiess → aus den Einstellungen
                var name = !string.IsNullOrWhiteSpace(_probe.AudioTitles[i]) ? _probe.AudioTitles[i]
                         : i < _clip.TrackNames.Count && !string.IsNullOrWhiteSpace(_clip.TrackNames[i]) ? _clip.TrackNames[i]
                         : s.GetTrackName(i);
                var vm = new TrackVm(i, name);
                if (i == 0 && s.FirstTrackIsMix && _probe.AudioTrackCount > 1) vm.Muted = true;
                vm.Changed += t => _audio?.SetVolume(t.Index, t.Volume, t.Muted);
                _tracks.Add(vm);
            }
            MixHint.Visibility = s.FirstTrackIsMix && _probe.AudioTrackCount > 1 ? Visibility.Visible : Visibility.Collapsed;

            Bar.Duration = _duration;
            Bar.End = _duration;
            Bar.Start = 0;
            UpdateTrimTexts();

            // Video laden (stumm, der Ton kommt von uns)
            Video.Source = new Uri(_clip.Path);
            Video.Play();
            Video.Pause();

            // Tonspuren auspacken (wird zwischengespeichert)
            LoadingText.Text = "Tonspuren werden vorbereitet …";
            var cacheDir = Path.Combine(AppPaths.AudioCacheDir, CacheKey());
            var wavs = Enumerable.Range(1, _probe.AudioTrackCount).Select(i => Path.Combine(cacheDir, $"spur{i}.wav")).ToList();
            if (!wavs.All(File.Exists))
                wavs = await ff.ExtractAudioTracksAsync(_clip.Path, _probe.AudioTrackCount, cacheDir);
            if (Directory.Exists(cacheDir)) Directory.SetLastWriteTime(cacheDir, DateTime.Now);

            if (wavs.Count > 0)
            {
                _audio = new AudioPreview(wavs);
                foreach (var t in _tracks) _audio.SetVolume(t.Index, t.Volume, t.Muted);
                _ = BuildWaveformsAsync(wavs);
            }

            LoadingText.Visibility = Visibility.Collapsed;
            PlayButton.IsEnabled = true;
            SetExportButtons(true);
            _ready = true;
            UpdateEffects();
            _timer.Start();
        }
        catch (Exception ex)
        {
            Log.Write("Editor laden: " + ex);
            LoadingText.Visibility = Visibility.Visible;
            LoadingText.Text = "Clip konnte nicht geladen werden:\n" + ex.Message;
        }
    }

    private string CacheKey()
    {
        var raw = $"{_clip.Path.ToLowerInvariant()}|{_clip.Size}";
        return Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(raw)))[..16];
    }

    private void Video_MediaOpened(object sender, RoutedEventArgs e)
    {
        if (Video.NaturalDuration.HasTimeSpan && _duration <= 0)
            _duration = Video.NaturalDuration.TimeSpan.TotalSeconds;
    }

    private void Video_MediaFailed(object sender, ExceptionRoutedEventArgs e)
    {
        LoadingText.Visibility = Visibility.Visible;
        LoadingText.Text = "Das Video kann hier nicht angezeigt werden (" + e.ErrorException.Message + ").\n" +
                           "Tipp: in OBS als MP4 oder Hybrid-MP4 aufnehmen. Ton und Export funktionieren trotzdem.";
    }

    // ================= Abspielen =================

    private void PlayPause_Click(object sender, RoutedEventArgs e) => TogglePlay();
    private void Video_Click(object sender, MouseButtonEventArgs e) => TogglePlay();

    private void TogglePlay()
    {
        if (!PlayButton.IsEnabled) return;
        if (_playing) Pause();
        else Play();
    }

    private void Play()
    {
        // Bar.Position statt Video.Position: Direkt nach einem Sprung meldet das Video oft noch die alte Zeit
        var pos = Bar.Position;
        if (pos < Bar.Start || pos >= Bar.End - 0.05) pos = Bar.Start;
        pos = SkipCuts(pos);
        if (pos >= Bar.End - 0.05) return; // alles rausgeschnitten
        Seek(pos);
        StartPlayback();
        _playing = true;
        PlayIcon.Text = "";
    }

    private void Pause()
    {
        _resumeTimer.Stop();
        _seekPaused = false;
        Video.Pause();
        _audio?.Pause();
        _playing = false;
        PlayIcon.Text = "";
    }

    private void StartPlayback()
    {
        _resumeTimer.Stop();
        _seekPaused = false;
        Video.Play();
        _audio?.Play();
        // Dem Video kurz Zeit geben, bis es nach dem Sprung wieder flüssig läuft
        _seekHoldUntil = DateTime.Now.AddMilliseconds(600);
        _lastResync = DateTime.Now;
    }

    private void Seek(double t)
    {
        t = Math.Clamp(t, 0, Math.Max(0, _duration));

        // Während dem Abspielen: anhalten, springen, und erst weiterspielen, wenn nicht mehr gespult wird
        // (beim Ziehen auf der Zeitleiste kommen sonst Dutzende Sprünge pro Sekunde im laufenden Video)
        if (_playing)
        {
            if (!_seekPaused)
            {
                Video.Pause();
                _audio?.Pause();
                _seekPaused = true;
            }
            _resumeTimer.Stop();
            _resumeTimer.Start();
        }

        Video.Position = TimeSpan.FromSeconds(t);
        if (_audio != null) _audio.Position = t;
        _seekTarget = t;
        _seekHoldUntil = DateTime.Now.AddMilliseconds(600);
        Bar.Position = t;
        UpdateTimeText(t);
        UpdateWaveLine(t);
    }

    private void ResumeAfterSeek()
    {
        _resumeTimer.Stop();
        if (!_playing || !_seekPaused) return;
        // Beim Ziehen mit der Maus erst weiterspielen, wenn losgelassen wurde
        if (Mouse.LeftButton == MouseButtonState.Pressed && Bar.IsMouseCaptured)
        {
            _resumeTimer.Start();
            return;
        }
        StartPlayback();
    }

    private void OnTimer()
    {
        // Kurz nach einem Sprung ist Video.Position noch nicht verlässlich, dann das Sprungziel anzeigen
        if (_seekPaused || DateTime.Now < _seekHoldUntil)
        {
            if (_seekPaused) return;
            var vp = Video.Position.TotalSeconds;
            if (Math.Abs(vp - _seekTarget) > 1.0) return;
        }

        var pos = Video.Position.TotalSeconds;
        if (_playing)
        {
            // Rausgeschnittene Teile in der Vorschau überspringen
            var skip = SkipCuts(pos);
            if (skip > pos && skip < Bar.End - 0.05)
            {
                Seek(skip);
                return;
            }

            // Am Ende vom Ausschnitt anhalten und an den Anfang springen
            if (pos >= Bar.End || skip >= Bar.End - 0.05)
            {
                Pause();
                Seek(Bar.Start);
                return;
            }

            // Ton und Bild synchron halten. Der Ton ist die verlässliche Uhr: Hinkt das Bild hinterher,
            // wird das Bild nachgezogen. Früher wurde der Ton zurückgesetzt, dann wiederholte er sich
            // in einer Schleife, solange das Video nach dem Vorspulen langsam lief.
            if (_audio != null && DateTime.Now >= _seekHoldUntil && (DateTime.Now - _lastResync).TotalMilliseconds > 1500)
            {
                var heard = _audio.Position - _audio.LatencySeconds;
                if (Math.Abs(heard - pos) > 0.3)
                {
                    var target = Math.Clamp(heard, 0, Math.Max(0, _duration));
                    Video.Position = TimeSpan.FromSeconds(target);
                    _seekTarget = target;
                    _seekHoldUntil = DateTime.Now.AddMilliseconds(600);
                    _lastResync = DateTime.Now;
                    pos = target;
                }
            }
        }
        Bar.Position = pos;
        UpdateTimeText(pos);
        UpdateWaveLine(pos);
    }

    private void UpdateTimeText(double pos)
    {
        TimeText.Text = $"{UiHelpers.FormatTime(pos, true)} / {UiHelpers.FormatTime(_duration)}";
        if (_probe is { Fps: > 0 } p)
            FrameText.Text = $"{FrameIndex(pos) + 1} / {Math.Max(1, (int)Math.Round(_duration * p.Fps))}";
    }

    // ================= Bild für Bild =================

    private double Fps => _probe is { Fps: > 0 } p ? p.Fps : 30;

    /// <summary>Welches Bild gerade gezeigt wird (ab 0). Kleine Toleranz, weil Zeiten nie ganz genau sind.</summary>
    private int FrameIndex(double pos) => Math.Max(0, (int)Math.Floor(pos * Fps + 0.01));

    /// <summary>Ein (oder mehrere) Bilder vor oder zurück. Hält das Abspielen an.</summary>
    private void StepFrames(int count)
    {
        if (!_ready) return;
        if (_playing) Pause();
        var max = Math.Max(0, (int)Math.Floor(_duration * Fps) - 1);
        var target = Math.Clamp(FrameIndex(Bar.Position) + count, 0, max);
        // Mitte vom Bild anpeilen, dann zeigt der Player sicher genau dieses Bild
        Seek(Math.Min(_duration, (target + 0.5) / Fps));
    }

    private void FrameBack_Click(object sender, RoutedEventArgs e) => StepFrames(-1);
    private void FrameForward_Click(object sender, RoutedEventArgs e) => StepFrames(1);

    private void UpdateTrimTexts()
    {
        if (_ready) UpdateEffects();
        UpdateWaveTrim();
        StartText.Text = UiHelpers.FormatTime(Bar.Start, true);
        EndText.Text = UiHelpers.FormatTime(Bar.End, true);
        LengthText.Text = (Bar.End - Bar.Start).ToString("0.0", CultureInfo.InvariantCulture) + " s";
    }

    private void SetStart_Click(object sender, RoutedEventArgs e) { Bar.Start = Bar.Position; UpdateTrimTexts(); }
    private void SetEnd_Click(object sender, RoutedEventArgs e) { Bar.End = Bar.Position; UpdateTrimTexts(); }
    private void ResetTrim_Click(object sender, RoutedEventArgs e) { Bar.Start = 0; Bar.End = _duration; UpdateTrimTexts(); }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox) return; // beim Tippen im %-Feld nichts abfangen
        switch (e.Key)
        {
            case Key.Space: TogglePlay(); e.Handled = true; break;
            case Key.I: SetStart_Click(this, new RoutedEventArgs()); e.Handled = true; break;
            case Key.O: SetEnd_Click(this, new RoutedEventArgs()); e.Handled = true; break;
            case Key.A: RangeStartHere_Click(this, new RoutedEventArgs()); e.Handled = true; break;
            case Key.B: RangeEndHere_Click(this, new RoutedEventArgs()); e.Handled = true; break;
            case Key.Delete: ApplyRange(EditRange.Cut); e.Handled = true; break;
            case Key.OemComma: StepFrames(-1); e.Handled = true; break;
            case Key.OemPeriod: StepFrames(1); e.Handled = true; break;
            case Key.Left when Keyboard.Modifiers == ModifierKeys.Control: StepFrames(-1); e.Handled = true; break;
            case Key.Right when Keyboard.Modifiers == ModifierKeys.Control: StepFrames(1); e.Handled = true; break;
            case Key.Left: Seek(Bar.Position - (Keyboard.Modifiers == ModifierKeys.Shift ? 5 : 1)); e.Handled = true; break;
            case Key.Right: Seek(Bar.Position + (Keyboard.Modifiers == ModifierKeys.Shift ? 5 : 1)); e.Handled = true; break;
        }
    }

    // ================= Tonspuren =================

    private void Slider_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: TrackVm t }) t.Volume = 100;
    }

    private void Percent_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && sender is TextBox tb)
        {
            tb.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
            tb.SelectAll();
            e.Handled = true;
        }
    }

    // ================= Tonwellen =================

    private async Task BuildWaveformsAsync(List<string> wavs)
    {
        try
        {
            var peaks = await Task.Run(() => wavs.Select(w => ClipTool.Controls.WaveformView.ComputePeaks(w)).ToList());
            WaveNames.Children.Clear();
            WavePanel.Children.Clear();
            _waves.Clear();
            foreach (var t in _tracks)
            {
                if (t.Index >= peaks.Count) continue;
                var wave = new ClipTool.Controls.WaveformView
                {
                    Color = (t.ColorBrush as SolidColorBrush)?.Color ?? Colors.CornflowerBlue,
                    VolumePercent = t.Volume,
                    Muted = t.Muted,
                    Margin = new Thickness(0, 0, 0, 4),
                    ToolTip = t.Name,
                };
                wave.SetPeaks(peaks[t.Index], _duration);
                wave.SetTrim(Bar.Start, Bar.End);
                wave.SeekRequested += pos => Seek(pos);
                t.Changed += vm => { wave.VolumePercent = vm.Volume; wave.Muted = vm.Muted; wave.Refresh(); };
                _waves.Add(wave);
                WavePanel.Children.Add(wave);

                WaveNames.Children.Add(new TextBlock
                {
                    Text = t.Name, Height = 24, Margin = new Thickness(0, 0, 0, 4), FontSize = 11.5,
                    TextAlignment = TextAlignment.Right, TextTrimming = TextTrimming.CharacterEllipsis,
                    Padding = new Thickness(0, 4, 0, 0), Foreground = t.ColorBrush,
                });
            }
            WaveLine.Visibility = _waves.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            Log.Write("Tonwellen: " + ex.Message);
        }
    }

    private void UpdateWaveTrim()
    {
        foreach (var w in _waves) w.SetTrim(Bar.Start, Bar.End);
    }

    private void UpdateWaveLine(double pos)
    {
        if (_waves.Count == 0) return;
        Canvas.SetLeft(WaveLine, _waves[0].ToX(pos) - 1);
        WaveLine.Height = WavePanel.ActualHeight;
    }

    // ================= Effekte =================

    private void Effects_Changed(object sender, RoutedEventArgs e)
    {
        if (_ready) UpdateEffects();
    }

    private void Text_Changed(object sender, TextChangedEventArgs e)
    {
        if (_ready) UpdateEffects();
    }

    private TextPosition TextPos => PosTop.IsChecked == true ? TextPosition.Top : PosCenter.IsChecked == true ? TextPosition.Center : TextPosition.Bottom;
    private TextSize TextSizeSel => SizeSmall.IsChecked == true ? TextSize.Small : SizeLarge.IsChecked == true ? TextSize.Large : TextSize.Medium;

    private void UpdateEffects()
    {
        if (!_ready) return;
        UpdateRanges();
        UpdateOverlay();
    }

    // ================= Tempo und Rausschneiden =================

    /// <summary>Wenn t in einem rausgeschnittenen Teil liegt: ans Ende davon (auch über mehrere hintereinander).</summary>
    private double SkipCuts(double t)
    {
        for (int i = 0; i < 20 && EditRanges.CutAt(_ranges, t) is { } cut; i++) t = cut.End;
        return t;
    }

    private void RangeStartHere_Click(object sender, RoutedEventArgs e)
    {
        _rangeA = Bar.Position;
        if (_rangeB is not { } b || b <= _rangeA + 0.1) _rangeB = Math.Min(Bar.Position + 2, _duration);
        UpdateRanges();
    }

    private void RangeEndHere_Click(object sender, RoutedEventArgs e)
    {
        _rangeB = Bar.Position;
        if (_rangeA is not { } a || a >= _rangeB - 0.1) _rangeA = Math.Max(0, Bar.Position - 2);
        UpdateRanges();
    }

    private void ApplySpeed_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag } &&
            double.TryParse(tag, NumberStyles.Float, CultureInfo.InvariantCulture, out var f))
            ApplyRange(f);
    }

    /// <summary>Gibt dem gewählten Teil ein Tempo (0 = rausschneiden, 1 = wieder normal).</summary>
    private void ApplyRange(double factor)
    {
        if (!_ready) return;
        // Noch kein Teil gewählt: 2 Sekunden ab der aktuellen Position
        var a = _rangeA ?? Bar.Position;
        var b = _rangeB ?? Math.Min(a + 2, _duration);
        if (b - a < EditRanges.MinLength)
        {
            Dialog.Show("Wähl zuerst mit „Von hier“ und „Bis hier“ einen Teil aus.", "Tempo");
            return;
        }
        _ranges = EditRanges.Add(_ranges, new EditRange(a, b, factor));
        _rangeA = _rangeB = null;
        UpdateRanges();
    }

    private void RemoveRange(EditRange r)
    {
        _ranges = _ranges.Where(x => x != r).ToList();
        UpdateRanges();
    }

    private void UpdateRanges()
    {
        Bar.Ranges = _ranges;
        Bar.Pending = _rangeA is { } pa && _rangeB is { } pb ? (Math.Min(pa, pb), Math.Max(pa, pb)) : null;
        RangeText.Text = Bar.Pending is { } p
            ? $"{UiHelpers.FormatTime(p.A, true)} – {UiHelpers.FormatTime(p.B, true)}"
            : "–";

        RangeList.Children.Clear();
        foreach (var r in _ranges)
        {
            var color = ClipTool.Controls.TrimBar.ColorFor(r);
            var brush = new SolidColorBrush(color);
            var label = new TextBlock
            {
                Text = $"{UiHelpers.FormatTime(r.Start, true)} – {UiHelpers.FormatTime(r.End, true)} · {EditRanges.Describe(r.Factor)}",
                VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Cursor = Cursors.Hand,
                ToolTip = "Klicken, um hinzuspringen",
            };
            var range = r;
            label.MouseLeftButtonUp += (_, _) => Seek(range.Start);
            var remove = new Button
            {
                Content = "✕", Padding = new Thickness(6, 0, 6, 0), FontSize = 11, Margin = new Thickness(6, 0, 0, 0),
                ToolTip = "Entfernen",
            };
            remove.Click += (_, _) => RemoveRange(range);
            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            panel.Children.Add(new Border { Width = 4, Height = 16, CornerRadius = new CornerRadius(2), Background = brush, Margin = new Thickness(0, 0, 8, 0) });
            panel.Children.Add(label);
            panel.Children.Add(remove);
            RangeList.Children.Add(new Border
            {
                Child = panel, Padding = new Thickness(8, 3, 4, 3), Margin = new Thickness(0, 0, 6, 4), CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Color.FromArgb(40, color.R, color.G, color.B)),
                BorderBrush = brush, BorderThickness = new Thickness(1),
            });
        }

        if (_ranges.Count == 0)
        {
            RangeInfo.Text = "Wähl einen Teil und klick auf ein Tempo oder „Rausschneiden“. Mehrere Teile gehen auch.";
            return;
        }
        var req = new ExportRequest
        {
            InputPath = "", OutputPath = "", Start = Bar.Start, End = Bar.End,
            Tracks = Array.Empty<ExportTrack>(), Ranges = _ranges,
        };
        var segs = FFmpegService.GetSegments(req);
        RangeInfo.Text = segs.Count == 0
            ? "Du hast den ganzen Ausschnitt rausgeschnitten."
            : $"Export wird {FFmpegService.OutputDuration(req):0.0} s lang. Rausgeschnittenes wird in der Vorschau übersprungen, das Tempo siehst du erst im Export.";
    }

    /// <summary>Wo das Video im Fenster tatsächlich zu sehen ist (wegen Stretch=Uniform mit schwarzen Rändern).</summary>
    private Rect VideoRect()
    {
        double cw = OverlayCanvas.ActualWidth, ch = OverlayCanvas.ActualHeight;
        if (_probe == null || _probe.Width <= 0 || _probe.Height <= 0 || cw <= 0 || ch <= 0) return new Rect(0, 0, cw, ch);
        double ar = (double)_probe.Width / _probe.Height;
        if (cw / ch > ar)
        {
            double w = ch * ar;
            return new Rect((cw - w) / 2, 0, w, ch);
        }
        double h = cw / ar;
        return new Rect(0, (ch - h) / 2, cw, h);
    }

    private Rect CropRect(Rect v)
    {
        double fw = v.Height * 9 / 16;
        if (fw > v.Width) fw = v.Width;
        return new Rect(v.X + (v.Width - fw) * _cropX, v.Y, fw, v.Height);
    }

    private void UpdateOverlay()
    {
        if (_probe == null) return;
        var v = VideoRect();
        bool vertical = VerticalCheck.IsChecked == true;

        if (vertical)
        {
            var f = CropRect(v);
            Place(CropFrame, f);
            Place(DimLeft, new Rect(v.X, v.Y, Math.Max(0, f.X - v.X), v.Height));
            Place(DimRight, new Rect(f.Right, v.Y, Math.Max(0, v.Right - f.Right), v.Height));
        }
        CropFrame.Visibility = DimLeft.Visibility = DimRight.Visibility = vertical ? Visibility.Visible : Visibility.Collapsed;

        UpdateLogoPreview(vertical ? CropRect(v) : v, vertical);

        // Text-Vorschau: gleiche Grösse wie im Export, nur verkleinert
        var text = OverlayTextBox.Text.Trim();
        if (text == "")
        {
            PreviewText.Visibility = Visibility.Collapsed;
            return;
        }
        var area = vertical ? CropRect(v) : v;
        int outW = vertical ? 1080 : _probe.Width, outH = vertical ? 1920 : _probe.Height;
        var fsOut = FFmpegService.ComputeFontSize(text, vertical, TextSizeSel, outW, outH);
        var scale = area.Height / outH;
        PreviewText.Text = text;
        PreviewText.FontSize = Math.Max(4, fsOut * scale);
        PreviewText.Visibility = Visibility.Visible;
        PreviewText.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var tw = PreviewText.DesiredSize.Width;
        var th = PreviewText.DesiredSize.Height;
        double top = TextPos switch
        {
            TextPosition.Top => area.Y + area.Height * 0.07,
            TextPosition.Center => area.Y + (area.Height - th) / 2,
            _ => area.Y + area.Height - th - area.Height * 0.09,
        };
        Canvas.SetLeft(PreviewText, area.X + (area.Width - tw) / 2);
        Canvas.SetTop(PreviewText, top);
    }

    private static void Place(FrameworkElement el, Rect r)
    {
        Canvas.SetLeft(el, r.X);
        Canvas.SetTop(el, r.Y);
        el.Width = Math.Max(0, r.Width);
        el.Height = Math.Max(0, r.Height);
    }

    private void Overlay_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateOverlay();

    private void Crop_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _draggingCrop = true;
        _dragOffset = e.GetPosition(OverlayCanvas).X - Canvas.GetLeft(CropFrame);
        CropFrame.CaptureMouse();
        e.Handled = true;
    }

    private void Crop_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_draggingCrop) return;
        var v = VideoRect();
        var f = CropRect(v);
        var free = v.Width - f.Width;
        if (free <= 0) return;
        var x = e.GetPosition(OverlayCanvas).X - _dragOffset;
        _cropX = Math.Clamp((x - v.X) / free, 0, 1);
        UpdateOverlay();
    }

    private void Crop_MouseUp(object sender, MouseButtonEventArgs e)
    {
        _draggingCrop = false;
        CropFrame.ReleaseMouseCapture();
        e.Handled = true;
    }

    // ================= Logo / Wasserzeichen =================

    private WatermarkCorner LogoCorner => LogoTL.IsChecked == true ? WatermarkCorner.TopLeft
        : LogoTR.IsChecked == true ? WatermarkCorner.TopRight
        : LogoBL.IsChecked == true ? WatermarkCorner.BottomLeft
        : WatermarkCorner.BottomRight;

    private double LogoSizePercent => LogoSmall.IsChecked == true ? 10 : LogoLarge.IsChecked == true ? 22 : 15;

    /// <summary>Logo-Pfad, wenn es eingeschaltet ist und die Datei existiert, sonst null.</summary>
    private string? ActiveLogoPath
        => LogoCheck.IsChecked == true && App.Ctl.Settings.WatermarkPath is { } p && File.Exists(p) ? p : null;

    private void LoadLogoSettings()
    {
        _loadingLogo = true;
        var s = App.Ctl.Settings;
        LogoCheck.IsChecked = s.WatermarkEnabled && s.WatermarkPath is { } p && File.Exists(p);
        (s.WatermarkCorner switch
        {
            WatermarkCorner.TopLeft => LogoTL,
            WatermarkCorner.TopRight => LogoTR,
            WatermarkCorner.BottomLeft => LogoBL,
            _ => LogoBR,
        }).IsChecked = true;
        (s.WatermarkSizePercent <= 12 ? LogoSmall : s.WatermarkSizePercent >= 19 ? LogoLarge : LogoMedium).IsChecked = true;
        _loadingLogo = false;
        UpdateLogoUi();
    }

    private void UpdateLogoUi()
    {
        var path = App.Ctl.Settings.WatermarkPath;
        bool has = path != null && File.Exists(path);
        LogoInfo.Text = has ? "Bild gewählt" : "Noch kein Bild";
        RemoveLogoButton.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        LogoOptions.IsEnabled = LogoCheck.IsChecked == true;
        PreviewLogo.Source = has ? UiHelpers.LoadImage(path, 512) : null;
    }

    private void Logo_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingLogo || !IsInitialized) return;
        // Ohne Bild einschalten → gleich eins wählen lassen
        if (sender == LogoCheck && LogoCheck.IsChecked == true && ActiveLogoPath == null)
        {
            ChooseLogo_Click(this, new RoutedEventArgs());
            return;
        }
        SaveLogoSettings();
        UpdateLogoUi();
        if (_ready) UpdateOverlay();
    }

    private void SaveLogoSettings()
    {
        var s = App.Ctl.Settings;
        s.WatermarkEnabled = LogoCheck.IsChecked == true;
        s.WatermarkCorner = LogoCorner;
        s.WatermarkSizePercent = LogoSizePercent;
        s.Save();
    }

    private async void ChooseLogo_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Title = "Logo wählen (am besten PNG mit durchsichtigem Hintergrund)", Filter = AvatarImporter.FileFilter };
        if (dlg.ShowDialog(this) != true)
        {
            // Abgebrochen und es gibt noch kein Bild → Häkchen wieder weg
            if (ActiveLogoPath == null) { _loadingLogo = true; LogoCheck.IsChecked = false; _loadingLogo = false; }
            SaveLogoSettings();
            UpdateLogoUi();
            return;
        }
        try
        {
            var s = App.Ctl.Settings;
            var newFile = await AvatarImporter.ImportAsync(dlg.FileName, App.Ctl.FFmpeg, "logo", keepShape: true);
            if (s.WatermarkPath is { } old && File.Exists(old)) try { File.Delete(old); } catch { }
            s.WatermarkFile = newFile;
            _loadingLogo = true;
            LogoCheck.IsChecked = true;
            _loadingLogo = false;
            SaveLogoSettings();
        }
        catch (Exception ex)
        {
            Dialog.Show(ex.Message, "Logo", MessageBoxButton.OK, MessageBoxImage.Warning);
            if (ActiveLogoPath == null) { _loadingLogo = true; LogoCheck.IsChecked = false; _loadingLogo = false; }
        }
        UpdateLogoUi();
        if (_ready) UpdateOverlay();
    }

    private void RemoveLogo_Click(object sender, RoutedEventArgs e)
    {
        var s = App.Ctl.Settings;
        if (s.WatermarkPath is { } p) try { File.Delete(p); } catch { }
        s.WatermarkFile = "";
        _loadingLogo = true;
        LogoCheck.IsChecked = false;
        _loadingLogo = false;
        SaveLogoSettings();
        UpdateLogoUi();
        if (_ready) UpdateOverlay();
    }

    /// <summary>Logo in der Vorschau an die gleiche Stelle und in der gleichen Grösse wie im Export.</summary>
    private void UpdateLogoPreview(Rect area, bool vertical)
    {
        if (_probe == null || ActiveLogoPath == null || PreviewLogo.Source is not BitmapSource img || img.PixelWidth <= 0)
        {
            PreviewLogo.Visibility = Visibility.Collapsed;
            return;
        }
        int outW = vertical ? 1080 : _probe.Width, outH = vertical ? 1920 : _probe.Height;
        var scale = area.Width / outW;
        var w = FFmpegService.WatermarkWidth(LogoSizePercent, outW) * scale;
        var h = w * img.PixelHeight / img.PixelWidth;
        var m = FFmpegService.WatermarkMargin(outW, outH) * scale;
        var corner = LogoCorner;
        double x = corner is WatermarkCorner.TopLeft or WatermarkCorner.BottomLeft ? area.X + m : area.Right - w - m;
        double y = corner is WatermarkCorner.TopLeft or WatermarkCorner.TopRight ? area.Y + m : area.Bottom - h - m;
        PreviewLogo.Width = w;
        PreviewLogo.Height = h;
        PreviewLogo.Opacity = App.Ctl.Settings.WatermarkOpacityPercent / 100;
        Canvas.SetLeft(PreviewLogo, x);
        Canvas.SetTop(PreviewLogo, y);
        PreviewLogo.Visibility = Visibility.Visible;
    }

    // ================= Export =================

    private void SetExportButtons(bool enabled)
        => ExportMixButton.IsEnabled = ExportSeparateButton.IsEnabled = ExportAudioButton.IsEnabled =
           ExportDiscordButton.IsEnabled = ExportGifButton.IsEnabled = enabled;

    private async void ExportMix_Click(object sender, RoutedEventArgs e) => await ExportAsync(ExportMode.Mixed, false);
    private async void ExportSeparate_Click(object sender, RoutedEventArgs e) => await ExportAsync(ExportMode.Separate, false);
    private async void ExportAudio_Click(object sender, RoutedEventArgs e) => await ExportAsync(ExportMode.AudioOnly, false);
    private async void ExportDiscord_Click(object sender, RoutedEventArgs e) => await ExportAsync(ExportMode.Mixed, true);
    private async void ExportGif_Click(object sender, RoutedEventArgs e) => await ExportAsync(ExportMode.Gif, false);

    private async Task ExportAsync(ExportMode mode, bool forDiscord)
    {
        if (_exporting) return;
        bool gif = mode == ExportMode.Gif;
        var active = _tracks.Where(t => !t.Muted && t.Volume > 0).ToList();
        if (gif)
        {
            // GIFs werden schnell riesig, darum bei langen Ausschnitten nachfragen
            var len = FFmpegService.OutputDuration(new ExportRequest
            {
                InputPath = "", OutputPath = "", Start = Bar.Start, End = Bar.End,
                Tracks = Array.Empty<ExportTrack>(), Ranges = _ranges.ToList(),
            });
            if (len > 20 && Dialog.Show($"Das GIF wird {len:0} Sekunden lang und damit ziemlich gross. " +
                                        "Am besten kürzt du es mit Start/Ende auf ein paar Sekunden. Trotzdem machen?",
                    "GIF", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;
        }
        else if (active.Count == 0)
        {
            if (mode == ExportMode.AudioOnly)
            {
                Dialog.Show("Alle Spuren sind stumm, da gibt es keinen Ton zum Exportieren.", "Export");
                return;
            }
            if (Dialog.Show("Alle Spuren sind stumm. Ohne Ton exportieren?", "Export", MessageBoxButton.YesNo,
                    MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;
        }

        if (_playing) Pause();
        _exporting = true;
        SetExportButtons(false);
        OpenExportButton.Visibility = Visibility.Collapsed;
        ExportProgress.Visibility = Visibility.Visible;
        ExportProgress.Value = 0;
        var busyText = forDiscord ? "Mache Discord-Version … " : gif ? "Mache GIF … " : "Exportiere … ";
        ExportStatus.Text = busyText;

        var name = Path.GetFileNameWithoutExtension(_clip.Path);
        var kind = forDiscord ? "discord" : mode switch
        {
            ExportMode.Separate => "spuren", ExportMode.AudioOnly => "ton", ExportMode.Gif => "gif", _ => "mix",
        };
        var ext = mode switch { ExportMode.AudioOnly => ".mp3", ExportMode.Gif => ".gif", _ => ".mp4" };
        var file = $"{name}_{kind}_{DateTime.Now:HHmmss}{ext}";
        var output = Path.Combine(App.Ctl.ExportFolder, file);

        var req = new ExportRequest
        {
            InputPath = _clip.Path,
            OutputPath = output,
            Start = Bar.Start,
            End = Bar.End,
            Mode = mode,
            Tracks = _tracks.Select(t => new ExportTrack(t.Index, t.Name, t.Volume, t.Muted)).ToList(),
            Vertical = VerticalCheck.IsChecked == true && mode != ExportMode.AudioOnly,
            CropX = _cropX,
            Ranges = _ranges.ToList(),
            Text = OverlayTextBox.Text.Trim(),
            TextPos = TextPos,
            TextSize = TextSizeSel,
            TargetSizeMB = forDiscord ? App.Ctl.Settings.DiscordLimitMB : null,
            WatermarkPath = mode == ExportMode.AudioOnly ? null : ActiveLogoPath,
            WatermarkCorner = LogoCorner,
            WatermarkSizePercent = LogoSizePercent,
            WatermarkOpacity = Math.Clamp(App.Ctl.Settings.WatermarkOpacityPercent, 5, 100) / 100,
            GifFps = App.Ctl.Settings.GifFps,
            GifMaxHeight = App.Ctl.Settings.GifHeight,
        };

        try
        {
            var progress = new Progress<double>(p =>
            {
                ExportProgress.Value = p;
                ExportStatus.Text = busyText + p.ToString("P0");
            });
            await App.Ctl.FFmpeg.ExportAsync(req, progress);
            _lastExport = output;
            OpenExportButton.Visibility = Visibility.Visible;

            if (forDiscord)
            {
                ClipboardHelper.CopyFile(output);
                var mb = new FileInfo(output).Length / 1_000_000.0;
                ExportStatus.Text = $"Kopiert ({mb:0.0} MB)! In Discord einfach Strg+V drücken.";
            }
            else if (gif)
            {
                var mb = new FileInfo(output).Length / 1_000_000.0;
                ExportStatus.Text = $"Fertig: {file} ({mb:0.0} MB)";
            }
            else ExportStatus.Text = "Fertig: " + file;
        }
        catch (Exception ex)
        {
            Log.Write("Export: " + ex);
            ExportStatus.Text = "Export fehlgeschlagen";
            Dialog.Show(ex.Message, "Export fehlgeschlagen", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _exporting = false;
            SetExportButtons(true);
            ExportProgress.Visibility = Visibility.Collapsed;
        }
    }

    private void OpenExport_Click(object sender, RoutedEventArgs e)
    {
        if (_lastExport != null) UiHelpers.ShowInExplorer(_lastExport);
    }

    private void ShowInFolder_Click(object sender, RoutedEventArgs e) => UiHelpers.ShowInExplorer(_clip.Path);

    protected override void OnClosed(EventArgs e)
    {
        _timer.Stop();
        _resumeTimer.Stop();
        _audio?.Dispose();
        _audio = null;
        Video.Stop();
        Video.Close();
        base.OnClosed(e);
    }
}

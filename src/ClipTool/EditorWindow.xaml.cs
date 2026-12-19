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
    public string ClipPath => _clip.Path;
    private readonly ObservableCollection<TrackVm> _tracks = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private AudioPreview? _audio;
    private ClipProbe? _probe;
    private double _duration;
    private bool _playing;
    private bool _exporting;
    private string? _lastExport;
    private string? _videoSource;
    private DateTime _sourceSetAt;
    private readonly TaskCompletionSource _mediaOpened = new();
    private DateTime _lastResync = DateTime.MinValue;
    // Wartezeit bis zum nächsten Nachziehen vom Bild. Wird länger, wenn das Bild immer wieder hinterherhinkt.
    private double _resyncWaitMs = ResyncWaitStartMs;
    private const double ResyncWaitStartMs = 1500;
    private const double ResyncWaitMaxMs = 12000;

    // Vorspulen: Während dem Abspielen wird kurz angehalten, gesprungen und danach weitergespielt.
    // So muss der Video-Decoder nicht im Lauf neu anfangen (das gab Zeitlupe + Ton, der sich wiederholt).
    private readonly DispatcherTimer _resumeTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private bool _seekPaused;
    private double _seekTarget;
    private DateTime _seekHoldUntil = DateTime.MinValue;
    private bool _ready;

    // Effekte
    // Format und Bild: Drehen, Spiegeln, Format, Ausschnitt (in Anteilen vom gedrehten Bild)
    private int _rotation;
    private bool _flipH, _flipV;
    private FrameFormat _format = FrameFormat.Original;
    private FillMode _fill = FillMode.Crop;
    private CropBox _crop = CropBox.Full;
    private bool _loadingFrame;
    // Ziehen am Rahmen (verschieben) oder an einer Ecke (grösser/kleiner)
    private enum CropDrag { None, Move, Corner }
    private CropDrag _cropDrag;
    private Point _dragStart;
    private CropBox _dragCrop = CropBox.Full;
    private bool _dragMoved;
    private double _anchorX, _anchorY;
    private VisualBrush? _blurBgBrush, _blurFgBrush;
    // Tempo und Rausschneiden: fertige Bereiche und der Teil, der gerade gewählt wird (Zeiten im Original)
    private List<EditRange> _ranges = new();
    private double? _rangeA, _rangeB;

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
        LoadFrameSettings();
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
            ResetCrop(); // jetzt ist die echte Bildgrösse bekannt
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
            // Clips mit wechselnder Bildrate (z. B. Xbox Game Bar) bleiben im Windows-Player auf dem ersten Bild
            // stehen. Dafür eine Vorschau-Kopie mit fester Bildrate machen (wird zwischengespeichert).
            var cacheDir = Path.Combine(AppPaths.AudioCacheDir, CacheKey());
            var videoSource = _clip.Path;
            if (_probe.NeedsPreviewCopy)
            {
                var preview = Path.Combine(cacheDir, "vorschau.mp4");
                try
                {
                    if (!File.Exists(preview))
                    {
                        LoadingText.Text = "Vorschau wird vorbereitet … (nur einmal bei diesem Clip)";
                        Log.Write($"Editor: Vorschau-Kopie für {_clip.FileName} (Bildrate {_probe.Fps:0.##}/{_probe.NominalFps:0.##}, Start {_probe.VideoStartTime:0.###} s)");
                        await ff.CreatePreviewCopyAsync(_clip.Path, _probe.PreviewFps, preview);
                    }
                    videoSource = preview;
                }
                catch (Exception ex)
                {
                    Log.Write("Editor: Vorschau-Kopie fehlgeschlagen, nehme Original: " + ex.Message);
                }
            }

            _videoSource = videoSource;
            // Erst abspielen lassen und erst nach MediaOpened anhalten (siehe Video_MediaOpened).
            // Play() und sofort Pause(), bevor das Video offen war, liess den Player manchmal 15 bis 30 s hängen.
            _sourceSetAt = DateTime.Now;
            Video.Source = new Uri(videoSource);
            Video.Play();

            // Tonspuren auspacken (wird zwischengespeichert)
            LoadingText.Text = "Tonspuren werden vorbereitet …";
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

            // Warten, bis das Video wirklich offen ist (höchstens 8 s), erst dann darf man abspielen
            if (!_mediaOpened.Task.IsCompleted)
            {
                LoadingText.Text = "Video wird geöffnet …";
                await Task.WhenAny(_mediaOpened.Task, Task.Delay(8000));
                if (!_mediaOpened.Task.IsCompleted) Log.Write("Editor: Video nach 8 s noch nicht offen");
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
        if (!_playing)
        {
            Video.Pause();
            Video.Position = TimeSpan.FromSeconds(Bar.Position);
        }
        Log.Write($"Editor: Video offen nach {(DateTime.Now - _sourceSetAt).TotalMilliseconds:0} ms");
        _mediaOpened.TrySetResult();
    }

    private void Video_BufferingStarted(object sender, RoutedEventArgs e) => Log.Write($"Editor: Video puffert (Position {Video.Position.TotalSeconds:0.00} s)");
    private void Video_BufferingEnded(object sender, RoutedEventArgs e) => Log.Write($"Editor: Video puffert nicht mehr (Position {Video.Position.TotalSeconds:0.00} s)");

    private void Video_MediaFailed(object sender, ExceptionRoutedEventArgs e)
    {
        Log.Write("Editor: Video konnte nicht geöffnet werden: " + e.ErrorException.Message);
        _mediaOpened.TrySetResult();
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
        _resyncWaitMs = ResyncWaitStartMs;
        // Erst springen und dem Decoder kurz Zeit lassen, dann starten (über den gleichen Weg wie beim Vorspulen).
        // Direkt nach dem Setzen der Position zu starten liess das Bild manchmal stehen.
        _playing = true;
        _seekPaused = true;
        Seek(pos);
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
            // werden beide kurz angehalten, an dieselbe Stelle gesetzt und wieder gestartet (wie beim Vorspulen).
            // Früher wurde die Position im laufenden Video gesetzt. Dann fing der Decoder alle 1,5 s neu an,
            // das Bild blieb stehen und nur die Zeit sprang weiter.
            if (_audio != null && DateTime.Now >= _seekHoldUntil &&
                (DateTime.Now - _lastResync).TotalMilliseconds > _resyncWaitMs)
            {
                var heard = _audio.Position - _audio.LatencySeconds;
                if (Math.Abs(heard - pos) > 0.4)
                {
                    var target = Math.Clamp(heard, 0, Math.Max(0, _duration));
                    Log.Write($"Editor: Bild nachgezogen (Bild {pos:0.00} s, Ton {heard:0.00} s, nächste Prüfung frühestens in {_resyncWaitMs / 1000:0.#} s)");
                    // Kommt das oft vor, seltener nachziehen, damit sich das Bild fangen kann
                    _resyncWaitMs = Math.Min(ResyncWaitMaxMs, _resyncWaitMs * 2);
                    Seek(target);
                    return;
                }
                if (_resyncWaitMs > ResyncWaitStartMs && (DateTime.Now - _lastResync).TotalMilliseconds > 2 * _resyncWaitMs)
                    _resyncWaitMs = ResyncWaitStartMs; // läuft wieder sauber
            }
        }
        Bar.Position = pos;
        UpdateTimeText(pos);
        UpdateWaveLine(pos);
    }

    private void UpdateTimeText(double pos)
    {
        TimeText.Text = $"{UiHelpers.FormatTime(pos, true)} / {UiHelpers.FormatTime(_duration)}";
        if (_probe is { Fps: > 0 })
            FrameText.Text = $"{FrameIndex(pos) + 1} / {Math.Max(1, (int)Math.Round(_duration * Fps))}";
    }

    // ================= Bild für Bild =================

    // Bei Clips mit wechselnder Bildrate zeigt die Vorschau-Kopie eine feste Bildrate, dann in deren Schritten gehen
    private double Fps => _probe is { NeedsPreviewCopy: true } v ? v.PreviewFps
                        : _probe is { Fps: > 0 } p ? p.Fps : 30;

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

    /// <summary>Wo das Video im Fenster tatsächlich zu sehen ist (wegen Stretch=Uniform mit schwarzen Rändern, nach dem Drehen).</summary>
    private Rect VideoRect()
    {
        double cw = OverlayCanvas.ActualWidth, ch = OverlayCanvas.ActualHeight;
        if (_probe == null || _probe.Width <= 0 || _probe.Height <= 0 || cw <= 0 || ch <= 0) return new Rect(0, 0, cw, ch);
        var (rw, rh) = RotSize;
        return FitRect(new Rect(0, 0, cw, ch), (double)rw / rh);
    }

    /// <summary>Grösstes Rechteck mit dem Seitenverhältnis, mittig in outer.</summary>
    private static Rect FitRect(Rect outer, double ratio)
    {
        if (outer.Width <= 0 || outer.Height <= 0 || ratio <= 0) return outer;
        if (outer.Width / outer.Height > ratio)
        {
            double w = outer.Height * ratio;
            return new Rect(outer.X + (outer.Width - w) / 2, outer.Y, w, outer.Height);
        }
        double h = outer.Width / ratio;
        return new Rect(outer.X, outer.Y + (outer.Height - h) / 2, outer.Width, h);
    }

    private (int W, int H) RotSize => FrameMath.RotatedSize(_probe?.Width ?? 0, _probe?.Height ?? 0, _rotation);
    private double? LockedRatio { get { var (rw, rh) = RotSize; return FrameMath.LockedRatio(_format, rw, rh); } }

    private VideoFrame CurrentFrame => new()
    {
        Rotation = _rotation, FlipH = _flipH, FlipV = _flipV, Format = _format, Fill = _fill, Crop = _crop,
    };

    /// <summary>Ausschnitt in Fenster-Koordinaten.</summary>
    private Rect CropRect(Rect v)
        => new(v.X + _crop.X * v.Width, v.Y + _crop.Y * v.Height, _crop.W * v.Width, _crop.H * v.Height);

    private void UpdateOverlay()
    {
        if (_probe == null) return;
        var v = VideoRect();
        var frame = CurrentFrame;
        bool blur = frame.UsesBlur;
        var (outW, outH) = FrameMath.OutputSize(frame, _probe.Width, _probe.Height, null);
        Rect area;

        var cropVis = blur ? Visibility.Collapsed : Visibility.Visible;
        foreach (var el in new FrameworkElement[] { CropFrame, DimTop, DimBottom, DimLeft, DimRight, HandleTL, HandleTR, HandleBL, HandleBR })
            el.Visibility = cropVis;
        var blurVis = blur ? Visibility.Visible : Visibility.Collapsed;
        foreach (var el in new FrameworkElement[] { BlurCover, BlurBg, BlurDim, BlurFg, BlurFrameLine })
            el.Visibility = blurVis;

        if (blur)
        {
            // So wie das fertige Video: ganzes Bild in der Mitte, dahinter eine verwischte Kopie
            var canvas = new Rect(0, 0, OverlayCanvas.ActualWidth, OverlayCanvas.ActualHeight);
            area = FitRect(canvas, (double)outW / outH);
            _blurBgBrush ??= new VisualBrush(VideoHost) { ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.UniformToFill };
            _blurFgBrush ??= new VisualBrush(VideoHost) { ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill };
            _blurBgBrush.Viewbox = _blurFgBrush.Viewbox = v;
            BlurBg.Fill = _blurBgBrush;
            BlurFg.Fill = _blurFgBrush;
            Place(BlurCover, canvas);
            Place(BlurBg, area);
            BlurBg.Clip = new RectangleGeometry(new Rect(0, 0, area.Width, area.Height));
            Place(BlurDim, area);
            Place(BlurFg, FitRect(area, v.Width / Math.Max(1, v.Height)));
            Place(BlurFrameLine, area);
        }
        else
        {
            var f = CropRect(v);
            area = f;
            Place(CropFrame, f);
            Place(DimTop, new Rect(v.X, v.Y, v.Width, Math.Max(0, f.Y - v.Y)));
            Place(DimBottom, new Rect(v.X, f.Bottom, v.Width, Math.Max(0, v.Bottom - f.Bottom)));
            Place(DimLeft, new Rect(v.X, f.Y, Math.Max(0, f.X - v.X), f.Height));
            Place(DimRight, new Rect(f.Right, f.Y, Math.Max(0, v.Right - f.Right), f.Height));
            void Handle(FrameworkElement h, double x, double y)
            {
                Canvas.SetLeft(h, x - h.Width / 2);
                Canvas.SetTop(h, y - h.Height / 2);
            }
            Handle(HandleTL, f.Left, f.Top);
            Handle(HandleTR, f.Right, f.Top);
            Handle(HandleBL, f.Left, f.Bottom);
            Handle(HandleBR, f.Right, f.Bottom);
        }

        FrameHint.Text = (blur
            ? "Das ganze Bild kommt in die Mitte, der Rest wird unscharf aufgefüllt."
            : _format == FrameFormat.Original && _crop.IsFull
                ? "Ecken vom Rahmen ziehen oder Mausrad = reinzoomen."
                : "Rahmen ziehen = verschieben · Ecken = grösser/kleiner · Mausrad = zoomen.")
            + $" Export: {outW}×{outH}";

        UpdateLogoPreview(area, outW, outH);

        // Text-Vorschau: gleiche Grösse wie im Export, nur verkleinert
        var text = OverlayTextBox.Text.Trim();
        if (text == "")
        {
            PreviewText.Visibility = Visibility.Collapsed;
            return;
        }
        var fsOut = FFmpegService.ComputeFontSize(text, outH > outW, TextSizeSel, outW, outH);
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

    // ---------- Rahmen verschieben ----------

    private void Crop_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _cropDrag = CropDrag.Move;
        _dragStart = e.GetPosition(OverlayCanvas);
        _dragCrop = _crop;
        _dragMoved = false;
        CropFrame.CaptureMouse();
        e.Handled = true;
    }

    private void Crop_MouseMove(object sender, MouseEventArgs e)
    {
        if (_cropDrag != CropDrag.Move) return;
        var v = VideoRect();
        if (v.Width <= 0 || v.Height <= 0) return;
        var p = e.GetPosition(OverlayCanvas);
        if (Math.Abs(p.X - _dragStart.X) + Math.Abs(p.Y - _dragStart.Y) > 3) _dragMoved = true;
        if (!_dragMoved) return;
        _crop = FrameMath.Move(_dragCrop, (p.X - _dragStart.X) / v.Width, (p.Y - _dragStart.Y) / v.Height);
        UpdateOverlay();
    }

    private void Crop_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_cropDrag != CropDrag.Move) return;
        _cropDrag = CropDrag.None;
        CropFrame.ReleaseMouseCapture();
        e.Handled = true;
        // Nur geklickt, nicht gezogen → wie ein Klick aufs Video: Abspielen/Pause
        if (!_dragMoved) TogglePlay();
    }

    private void Crop_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        var (rw, rh) = RotSize;
        _crop = FrameMath.Zoom(_crop, e.Delta > 0 ? 0.9 : 1 / 0.9, LockedRatio, rw, rh);
        UpdateOverlay();
        e.Handled = true;
    }

    // ---------- Ecken ziehen ----------

    private void Handle_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement h) return;
        // Die gegenüberliegende Ecke bleibt stehen
        (_anchorX, _anchorY) = (h.Tag as string) switch
        {
            "TL" => (_crop.Right, _crop.Bottom),
            "TR" => (_crop.X, _crop.Bottom),
            "BL" => (_crop.Right, _crop.Y),
            _ => (_crop.X, _crop.Y),
        };
        _cropDrag = CropDrag.Corner;
        h.CaptureMouse();
        e.Handled = true;
    }

    private void Handle_MouseMove(object sender, MouseEventArgs e)
    {
        if (_cropDrag != CropDrag.Corner) return;
        var v = VideoRect();
        if (v.Width <= 0 || v.Height <= 0) return;
        var p = e.GetPosition(OverlayCanvas);
        var (rw, rh) = RotSize;
        double px = Math.Clamp((p.X - v.X) / v.Width, 0, 1), py = Math.Clamp((p.Y - v.Y) / v.Height, 0, 1);
        _crop = FrameMath.ResizeFromCorner(_anchorX, _anchorY, px, py, LockedRatio, rw, rh);
        UpdateOverlay();
    }

    private void Handle_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_cropDrag != CropDrag.Corner) return;
        _cropDrag = CropDrag.None;
        (sender as UIElement)?.ReleaseMouseCapture();
        e.Handled = true;
    }

    // ---------- Format, Drehen, Spiegeln ----------

    private void LoadFrameSettings()
    {
        _loadingFrame = true;
        var s = App.Ctl.Settings;
        (s.EditorFormat switch
        {
            FrameFormat.Vertical916 => Fmt916,
            FrameFormat.Square => Fmt11,
            FrameFormat.Portrait45 => Fmt45,
            FrameFormat.Wide169 => Fmt169,
            FrameFormat.Free => FmtFree,
            _ => FmtOriginal,
        }).IsChecked = true;
        (s.EditorFill == FillMode.Blur ? FillBlur : FillCrop).IsChecked = true;
        _loadingFrame = false;
        ReadFormatUi();
    }

    /// <summary>Format aus den Chips übernehmen und den Ausschnitt dazu passend neu setzen.</summary>
    private void ReadFormatUi()
    {
        _format = Fmt916.IsChecked == true ? FrameFormat.Vertical916
            : Fmt11.IsChecked == true ? FrameFormat.Square
            : Fmt45.IsChecked == true ? FrameFormat.Portrait45
            : Fmt169.IsChecked == true ? FrameFormat.Wide169
            : FmtFree.IsChecked == true ? FrameFormat.Free
            : FrameFormat.Original;
        _fill = FillBlur.IsChecked == true ? FillMode.Blur : FillMode.Crop;
        FillPanel.Visibility = FrameMath.PresetRatio(_format) != null ? Visibility.Visible : Visibility.Collapsed;
        ResetCrop();
    }

    /// <summary>Grösster Ausschnitt fürs aktuelle Format (bei „Frei“ bleibt der bisherige).</summary>
    private void ResetCrop()
    {
        if (_format == FrameFormat.Free) return;
        var (rw, rh) = RotSize;
        _crop = FrameMath.DefaultCrop(LockedRatio, rw, rh);
    }

    private void Format_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingFrame || !IsInitialized) return;
        ReadFormatUi();
        var s = App.Ctl.Settings;
        s.EditorFormat = _format;
        s.EditorFill = _fill;
        s.Save();
        if (_ready) UpdateOverlay();
    }

    private void RotateLeft_Click(object sender, RoutedEventArgs e) => Rotate(-90);
    private void RotateRight_Click(object sender, RoutedEventArgs e) => Rotate(90);

    private void Rotate(int delta)
    {
        _rotation = FrameMath.NormalizeRotation(_rotation + delta);
        // Nach dem Drehen passt der alte Ausschnitt nicht mehr
        if (_format == FrameFormat.Free) _crop = CropBox.Full;
        else ResetCrop();
        ApplyPreviewTransform();
    }

    private void Flip_Click(object sender, RoutedEventArgs e)
    {
        bool h = FlipHToggle.IsChecked == true, v = FlipVToggle.IsChecked == true;
        // Ausschnitt mitspiegeln, damit der gleiche Bildteil drin bleibt
        if (h != _flipH) _crop = _crop with { X = 1 - _crop.Right };
        if (v != _flipV) _crop = _crop with { Y = 1 - _crop.Bottom };
        _flipH = h;
        _flipV = v;
        ApplyPreviewTransform();
    }

    private void ResetFrame_Click(object sender, RoutedEventArgs e)
    {
        _rotation = 0;
        _flipH = _flipV = false;
        FlipHToggle.IsChecked = FlipVToggle.IsChecked = false;
        FmtOriginal.IsChecked = true; // löst Format_Changed aus
        _crop = CropBox.Full;
        ApplyPreviewTransform();
    }

    /// <summary>Video in der Vorschau drehen/spiegeln, genau wie im Export (erst drehen, dann spiegeln).</summary>
    private void ApplyPreviewTransform()
    {
        var g = new TransformGroup();
        if (_rotation != 0) g.Children.Add(new RotateTransform(_rotation));
        if (_flipH || _flipV) g.Children.Add(new ScaleTransform(_flipH ? -1 : 1, _flipV ? -1 : 1));
        Video.LayoutTransform = g.Children.Count == 0 ? Transform.Identity : g;
        if (_ready) UpdateOverlay();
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
    private void UpdateLogoPreview(Rect area, int outW, int outH)
    {
        if (_probe == null || ActiveLogoPath == null || PreviewLogo.Source is not BitmapSource img || img.PixelWidth <= 0)
        {
            PreviewLogo.Visibility = Visibility.Collapsed;
            return;
        }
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
        => ExportMixButton.IsEnabled = SaveButton.IsEnabled = ExportAudioButton.IsEnabled =
           ExportDiscordButton.IsEnabled = ExportGifButton.IsEnabled = enabled;

    private async void ExportMix_Click(object sender, RoutedEventArgs e) => await ExportAsync(ExportMode.Mixed, false);
    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_exporting) return;
        var s = App.Ctl.Settings;
        bool firstIsMix = s.FirstTrackIsMix && _tracks.Count > 1;
        var choice = SaveDialog.Ask(this, _clip.FileName, _tracks.Count, firstIsMix, s.SaveKeepTracks);
        if (choice is not { } c) return;
        if (_tracks.Count > 1 && s.SaveKeepTracks != c.KeepTracks)
        {
            s.SaveKeepTracks = c.KeepTracks;
            s.Save();
        }

        if (c.Overwrite && Dialog.Show(
                $"„{_clip.FileName}“ wird durch deine bearbeitete Version ersetzt.\n\n" +
                "Das alte Original kommt in den Papierkorb. Dort kannst du es zurückholen, solange du ihn nicht leerst. Weitermachen?",
                "Original ersetzen", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        var mode = c.KeepTracks && _tracks.Count > 1 ? ExportMode.Separate : ExportMode.Mixed;
        await ExportAsync(mode, false, c.Overwrite, keepAllTracks: mode == ExportMode.Separate);
    }
    private async void ExportAudio_Click(object sender, RoutedEventArgs e) => await ExportAsync(ExportMode.AudioOnly, false);
    private async void ExportDiscord_Click(object sender, RoutedEventArgs e) => await ExportAsync(ExportMode.Mixed, true);
    private async void ExportGif_Click(object sender, RoutedEventArgs e) => await ExportAsync(ExportMode.Gif, false);

    private async Task ExportAsync(ExportMode mode, bool forDiscord, bool overwrite = false, bool keepAllTracks = false)
    {
        if (_exporting) return;
        bool gif = mode == ExportMode.Gif;
        // Alle Spuren behalten: Spur 1 (Gesamtmix) ist im Editor nur stumm, damit man nichts doppelt hört.
        // In der Datei soll sie hörbar bleiben, sonst klingt der Clip in anderen Programmen leer.
        bool firstIsMix = App.Ctl.Settings.FirstTrackIsMix && _tracks.Count > 1;
        var tracks = _tracks.Select(t => new ExportTrack(t.Index, t.Name, t.Volume,
            t.Muted && !(keepAllTracks && firstIsMix && t.Index == 0))).ToList();
        var active = keepAllTracks ? tracks.ToList() : tracks.Where(t => !t.Muted && t.VolumePercent > 0).ToList();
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
        var busyText = forDiscord ? "Mache Discord-Version … " : gif ? "Mache GIF … " : overwrite ? "Speichere … " : "Exportiere … ";
        ExportStatus.Text = busyText;

        var name = Path.GetFileNameWithoutExtension(_clip.Path);
        var kind = forDiscord ? "discord" : mode switch
        {
            ExportMode.Separate => "spuren", ExportMode.AudioOnly => "ton", ExportMode.Gif => "gif", _ => "mix",
        };
        var ext = mode switch { ExportMode.AudioOnly => ".mp3", ExportMode.Gif => ".gif", _ => ".mp4" };
        var file = $"{name}_{kind}_{DateTime.Now:HHmmss}{ext}";
        var output = Path.Combine(App.Ctl.ExportFolder, file);
        // Original ersetzen: erst in eine Zwischendatei neben dem Original, ersetzt wird erst am Schluss
        if (overwrite) output = OriginalReplace.TempPath(_clip.Path);

        var req = new ExportRequest
        {
            InputPath = _clip.Path,
            OutputPath = output,
            Start = Bar.Start,
            End = Bar.End,
            Mode = mode,
            KeepAllTracks = keepAllTracks,
            Tracks = tracks,
            Frame = mode == ExportMode.AudioOnly || CurrentFrame.IsIdentity ? null : CurrentFrame,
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
            if (overwrite)
            {
                await ReplaceOriginalAsync(req, output, mode == ExportMode.Separate ? active.Count : Math.Min(1, active.Count));
                return;
            }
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
            if (overwrite) OriginalReplace.DeleteTemp(output);
            ExportStatus.Text = overwrite ? "Speichern fehlgeschlagen, das Original ist unverändert" : "Export fehlgeschlagen";
            Dialog.Show(ex.Message, overwrite ? "Original nicht ersetzt" : "Export fehlgeschlagen",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _exporting = false;
            SetExportButtons(true);
            ExportProgress.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>
    /// Prüft die fertige Zwischendatei und tauscht sie gegen das Original (das in den Papierkorb kommt).
    /// Danach geht der Editor mit der neuen Datei nochmals auf. Wirft bei Problemen, dann bleibt das Original.
    /// </summary>
    private async Task ReplaceOriginalAsync(ExportRequest req, string temp, int expectedTracks)
    {
        var check = await App.Ctl.FFmpeg.ProbeAsync(temp);
        var problem = OriginalReplace.Check(check, new FileInfo(temp).Length, _probe?.HasVideo ?? true,
            expectedTracks, FFmpegService.OutputDuration(req));
        if (problem != null) throw new IOException(problem + " Das Original wurde nicht angefasst.");

        // Der Editor selbst hat das Original vielleicht offen (Video-Vorschau), darum zuerst loslassen
        Video.Stop();
        Video.Close();
        Video.Source = null;
        string final;
        try
        {
            final = OriginalReplace.Replace(_clip.Path, temp, Native.MoveToRecycleBin);
        }
        catch
        {
            if (_videoSource != null && File.Exists(_videoSource))
            {
                _sourceSetAt = DateTime.Now;
                Video.Source = new Uri(_videoSource);
                Video.Play(); // Video_MediaOpened hält an und springt an die alte Stelle
            }
            throw;
        }

        App.Ctl.Library.MoveMeta(_clip.Path, final);
        Log.Write($"Original ersetzt: {_clip.Path} -> {final}");
        App.Ctl.NotifyClipsChanged();

        // Mit der neuen Datei weitermachen (Start/Ende usw. sind jetzt schon eingerechnet)
        var app = (App)Application.Current;
        var path = final;
        Dispatcher.BeginInvoke(() => app.OpenEditor(path));
        Close();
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

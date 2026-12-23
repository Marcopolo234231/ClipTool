using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using NAudio.Wave;

namespace ClipTool.Controls;

/// <summary>
/// Zeichnet die Tonwelle einer Spur. Gleiche Zeitachse wie die TrimBar (10 px Rand links und rechts),
/// damit alles genau untereinander passt. Die Lautstärke wird eingerechnet, rot = übersteuert.
/// </summary>
public class WaveformView : FrameworkElement
{
    private const double Pad = 10;
    private float[] _peaks = Array.Empty<float>();
    private double _duration = 1, _start, _end = 1;

    public Color Color { get; set; } = Color.FromRgb(0x4E, 0xA8, 0xFF);
    public double VolumePercent { get; set; } = 100;
    public bool Muted { get; set; }

    public event Action<double>? SeekRequested;

    public WaveformView()
    {
        Height = 24;
        Cursor = Cursors.Hand;
    }

    public void SetPeaks(float[] peaks, double duration)
    {
        _peaks = peaks;
        _duration = Math.Max(0.1, duration);
        InvalidateVisual();
    }

    public void SetTrim(double start, double end)
    {
        _start = start;
        _end = end;
        InvalidateVisual();
    }

    public void Refresh() => InvalidateVisual();

    private double Usable => Math.Max(1, ActualWidth - 2 * Pad);
    public double ToX(double t) => Pad + t / _duration * Usable;

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        dc.DrawRoundedRectangle(Application.Current.TryFindResource("CardBrush") as Brush ?? Brushes.Black, null, new Rect(0, 0, w, h), 5, 5);
        if (_peaks.Length == 0) return;

        // Lautstärke in dB dazu, Anzeige von -60 dB (leer) bis 0 dB (voll)
        double gainDb = VolumePercent <= 0 ? -200 : 20 * Math.Log10(VolumePercent / 100.0);
        var normal = new SolidColorBrush(Muted ? Color.FromArgb(70, 150, 158, 172) : Color);
        var clip = new SolidColorBrush(Color.FromRgb(0xFF, 0x5C, 0x7A));
        normal.Freeze();
        clip.Freeze();

        int bars = (int)Math.Max(1, Usable / 2.0); // ein Balken alle 2 px
        double mid = h / 2;
        for (int b = 0; b < bars; b++)
        {
            int i0 = (int)((long)b * _peaks.Length / bars);
            int i1 = Math.Max(i0 + 1, (int)((long)(b + 1) * _peaks.Length / bars));
            float peak = 0;
            for (int i = i0; i < i1 && i < _peaks.Length; i++) peak = Math.Max(peak, _peaks[i]);
            if (peak <= 0.00001f) continue;

            double db = 20 * Math.Log10(peak) + gainDb;
            double level = Math.Clamp((db + 60) / 60, 0, 1);
            if (level <= 0) continue;
            bool clipped = !Muted && db > -0.1;
            double bh = Math.Max(1, level * (h - 4));
            dc.DrawRectangle(clipped ? clip : normal, null, new Rect(Pad + b * 2.0, mid - bh / 2, 1.4, bh));
        }

        // Teile ausserhalb vom Ausschnitt abdunkeln
        var back = (Application.Current.TryFindResource("BgBrush") as SolidColorBrush)?.Color ?? Color.FromRgb(15, 17, 21);
        var dim = new SolidColorBrush(Color.FromArgb(170, back.R, back.G, back.B));
        dim.Freeze();
        var sx = ToX(_start);
        var ex = ToX(_end);
        if (sx > 0) dc.DrawRectangle(dim, null, new Rect(0, 0, sx, h));
        if (ex < w) dc.DrawRectangle(dim, null, new Rect(ex, 0, w - ex, h));
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var x = e.GetPosition(this).X;
        SeekRequested?.Invoke(Math.Clamp((x - Pad) / Usable * _duration, 0, _duration));
        e.Handled = true;
    }

    /// <summary>
    /// Liest eine WAV-Datei und berechnet die Spitzenwerte (0..1) in vielen kleinen Stücken.
    /// Läuft im Hintergrund, weil das bei langen Clips etwas dauert.
    /// </summary>
    public static float[] ComputePeaks(string wavFile, int buckets = 2000)
    {
        using var reader = new WaveFileReader(wavFile);
        if (reader.WaveFormat.Encoding != WaveFormatEncoding.Pcm || reader.WaveFormat.BitsPerSample != 16)
            return Array.Empty<float>();

        long totalSamples = reader.Length / 2; // 16 Bit = 2 Bytes pro Sample
        if (totalSamples == 0) return Array.Empty<float>();
        var peaks = new float[buckets];
        long perBucket = Math.Max(1, totalSamples / buckets);

        var buffer = new byte[65536];
        long sampleIndex = 0;
        int read;
        while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
        {
            for (int i = 0; i + 1 < read; i += 2)
            {
                short s = (short)(buffer[i] | (buffer[i + 1] << 8));
                float v = Math.Abs(s / 32768f);
                int bucket = (int)Math.Min(buckets - 1, sampleIndex / perBucket);
                if (v > peaks[bucket]) peaks[bucket] = v;
                sampleIndex++;
            }
        }
        return peaks;
    }
}

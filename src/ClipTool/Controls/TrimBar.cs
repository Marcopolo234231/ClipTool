using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using ClipTool.Core;

namespace ClipTool.Controls;

/// <summary>
/// Zeitleiste im Editor: Bilder aus dem Clip, Schnitte, Tempo-Bereiche und die aktuelle Position.
/// Klicken/Ziehen springt an die Stelle. Die Griffe für Start und Ende gibt es nur, wenn
/// <see cref="HandlesEnabled"/> an ist (Werkzeug „Kürzen“), damit man nicht aus Versehen etwas verschiebt.
/// </summary>
public class TrimBar : FrameworkElement
{
    private double _duration = 1, _start, _end = 1, _position;
    private enum DragMode { None, Start, End, Seek }
    private DragMode _drag;
    private const double HandleWidth = 10;

    // Tempo- und Schnitt-Bereiche: langsamer = orange, schneller = grün, rausgeschnitten = rot
    private IReadOnlyList<EditRange> _ranges = Array.Empty<EditRange>();
    private Segment? _selected;
    private IReadOnlyList<double> _splits = Array.Empty<double>();
    private IReadOnlyList<ImageSource> _filmstrip = Array.Empty<ImageSource>();
    private bool _handlesEnabled;
    private double _downX;

    public IReadOnlyList<EditRange> Ranges { get => _ranges; set { _ranges = value ?? Array.Empty<EditRange>(); InvalidateVisual(); } }
    /// <summary>Gewähltes Stück (weisser Rahmen).</summary>
    public Segment? Selected { get => _selected; set { _selected = value; InvalidateVisual(); } }
    /// <summary>Stellen, an denen mit „Teilen“ geschnitten wurde.</summary>
    public IReadOnlyList<double> Splits { get => _splits; set { _splits = value ?? Array.Empty<double>(); InvalidateVisual(); } }
    /// <summary>Kleine Bilder aus dem Clip, gleichmässig über die ganze Länge verteilt.</summary>
    public IReadOnlyList<ImageSource> Filmstrip { get => _filmstrip; set { _filmstrip = value ?? Array.Empty<ImageSource>(); InvalidateVisual(); } }
    /// <summary>Griffe für Start und Ende anzeigen und ziehen lassen.</summary>
    public bool HandlesEnabled { get => _handlesEnabled; set { _handlesEnabled = value; InvalidateVisual(); } }

    public static readonly Color SlowColor = Color.FromRgb(0xFF, 0xB5, 0x47);
    public static readonly Color FastColor = Color.FromRgb(0x3D, 0xDC, 0x97);
    public static readonly Color CutColor = Color.FromRgb(0xFF, 0x5C, 0x7A);

    public static Color ColorFor(EditRange r) => r.IsCut ? CutColor : r.Factor < 1 ? SlowColor : FastColor;

    public event Action<double>? StartChanged;
    public event Action<double>? EndChanged;
    /// <summary>Benutzer hat in die Leiste geklickt/gezogen.</summary>
    public event Action<double>? SeekRequested;
    /// <summary>Nur geklickt, nicht gezogen (zum Auswählen von einem Stück).</summary>
    public event Action<double>? Clicked;
    /// <summary>Gleich wird an einem Griff gezogen (für „Rückgängig“).</summary>
    public event Action? TrimStarting;

    public TrimBar()
    {
        Height = 52;
        Cursor = Cursors.Hand;
        Focusable = false;
    }

    public double Duration
    {
        get => _duration;
        set { _duration = Math.Max(0.1, value); InvalidateVisual(); }
    }

    public double Start
    {
        get => _start;
        set { _start = Math.Clamp(value, 0, Math.Max(0, _end - 0.2)); InvalidateVisual(); }
    }

    public double End
    {
        get => _end;
        set { _end = Math.Clamp(value, _start + 0.2, _duration); InvalidateVisual(); }
    }

    public double Position
    {
        get => _position;
        set { _position = Math.Clamp(value, 0, _duration); InvalidateVisual(); }
    }

    private double Usable => Math.Max(1, ActualWidth - 2 * HandleWidth);
    private double ToX(double t) => HandleWidth + t / _duration * Usable;
    private double ToTime(double x) => Math.Clamp((x - HandleWidth) / Usable * _duration, 0, _duration);

    protected override void OnRender(DrawingContext dc)
    {
        var accent = ColorOf("AccentBrush", Color.FromRgb(0x7C, 0x5C, 0xFF));
        var background = ColorOf("BgBrush", Color.FromRgb(0x0F, 0x11, 0x15));
        var h = ActualHeight;
        var w = ActualWidth;

        dc.DrawRoundedRectangle(new SolidColorBrush(ColorOf("CardBrush", Color.FromRgb(0x1E, 0x22, 0x2B))), null, new Rect(0, 0, w, h), 8, 8);
        DrawFilmstrip(dc, h);

        // Feine Sekunden-Striche
        var tickPen = new Pen(new SolidColorBrush(Color.FromArgb(90, 255, 255, 255)), 1);
        double step = _duration > 120 ? 10 : _duration > 40 ? 5 : 1;
        for (double t = 0; t <= _duration; t += step)
        {
            var x = ToX(t);
            dc.DrawLine(tickPen, new Point(x, h - 8), new Point(x, h - 3));
        }

        // Tempo-Bereiche als farbige Balken unten, gelöschte Teile abgedunkelt mit roter Linie
        foreach (var r in _ranges)
        {
            var a = ToX(Math.Clamp(r.Start, 0, _duration));
            var b = ToX(Math.Clamp(r.End, 0, _duration));
            if (b - a < 0.5) continue;
            var c = ColorFor(r);
            if (r.IsCut)
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(205, 0x12, 0x14, 0x1A)), null, new Rect(a, 3, b - a, h - 6));
                dc.DrawLine(new Pen(new SolidColorBrush(c), 2), new Point(a, h / 2), new Point(b, h / 2));
            }
            else
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(70, c.R, c.G, c.B)), null, new Rect(a, 3, b - a, h - 6));
            }
            dc.DrawRoundedRectangle(new SolidColorBrush(c), null, new Rect(a, h - 9, b - a, 5), 2, 2);
        }

        // Schnitte: schmale Lücke zwischen den Stücken
        foreach (var t in _splits)
            dc.DrawRectangle(new SolidColorBrush(background), null, new Rect(ToX(t) - 1.5, 0, 3, h));

        // Was mit „Kürzen“ wegfällt, abdunkeln
        var sx = ToX(_start);
        var ex = ToX(_end);
        var dim = new SolidColorBrush(Color.FromArgb(190, background.R, background.G, background.B));
        if (_start > 0) dc.DrawRectangle(dim, null, new Rect(0, 0, sx, h));
        if (_end < _duration) dc.DrawRectangle(dim, null, new Rect(ex, 0, Math.Max(0, w - ex), h));

        // Gewähltes Stück
        if (_selected is { } sel && sel.Length > 0)
        {
            var a = ToX(Math.Clamp(sel.Start, 0, _duration));
            var b = ToX(Math.Clamp(sel.End, 0, _duration));
            dc.DrawRoundedRectangle(null, new Pen(Brushes.White, 2.5), new Rect(a + 1, 2, Math.Max(1, b - a - 2), h - 4), 4, 4);
        }

        // Griffe zum Kürzen
        if (_handlesEnabled)
        {
            var handleBrush = new SolidColorBrush(accent);
            dc.DrawRectangle(null, new Pen(handleBrush, 2), new Rect(sx, 3, Math.Max(0, ex - sx), h - 6));
            dc.DrawRoundedRectangle(handleBrush, null, new Rect(sx - HandleWidth, 2, HandleWidth, h - 4), 3, 3);
            dc.DrawRoundedRectangle(handleBrush, null, new Rect(ex, 2, HandleWidth, h - 4), 3, 3);
            var grip = new Pen(Brushes.White, 1.5);
            dc.DrawLine(grip, new Point(sx - HandleWidth / 2, h / 2 - 7), new Point(sx - HandleWidth / 2, h / 2 + 7));
            dc.DrawLine(grip, new Point(ex + HandleWidth / 2, h / 2 - 7), new Point(ex + HandleWidth / 2, h / 2 + 7));
        }

        // Aktuelle Position
        var px = ToX(_position);
        dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(140, 0, 0, 0)), null, new Rect(px - 2, 0, 4, h));
        dc.DrawRectangle(Brushes.White, null, new Rect(px - 1, 0, 2, h));
        dc.DrawEllipse(Brushes.White, null, new Point(px, 2), 5, 5);
    }

    private static Color ColorOf(string key, Color fallback)
        => (Application.Current.TryFindResource(key) as SolidColorBrush)?.Color ?? fallback;

    /// <summary>Füllt die Leiste mit Bildern. Jede Kachel zeigt das Bild, das zeitlich am nächsten liegt.</summary>
    private void DrawFilmstrip(DrawingContext dc, double h)
    {
        if (_filmstrip.Count == 0 || _filmstrip[0].Height <= 0) return;
        double ih = h - 6, tile = Math.Max(12, ih * _filmstrip[0].Width / _filmstrip[0].Height);
        dc.PushClip(new RectangleGeometry(new Rect(HandleWidth, 3, Usable, ih), 4, 4));
        for (double x = 0; x < Usable; x += tile)
        {
            var share = Math.Min(1, (x + tile / 2) / Usable);
            var img = _filmstrip[Math.Min(_filmstrip.Count - 1, (int)(share * _filmstrip.Count))];
            dc.DrawImage(img, new Rect(HandleWidth + x, 3, tile, ih));
        }
        dc.Pop();
    }

    private bool OnStartHandle(double x) => _handlesEnabled && x >= ToX(_start) - HandleWidth - 3 && x <= ToX(_start) + 3;
    private bool OnEndHandle(double x) => _handlesEnabled && x >= ToX(_end) - 3 && x <= ToX(_end) + HandleWidth + 3;

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var x = e.GetPosition(this).X;
        _downX = x;
        _drag = OnStartHandle(x) ? DragMode.Start : OnEndHandle(x) ? DragMode.End : DragMode.Seek;

        CaptureMouse();
        if (_drag != DragMode.Seek)
        {
            // Nur angefasst, noch nicht gezogen: nichts verschieben
            TrimStarting?.Invoke();
            e.Handled = true;
            return;
        }
        HandleDrag(x);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var x = e.GetPosition(this).X;
        if (_drag != DragMode.None && e.LeftButton == MouseButtonState.Pressed)
        {
            HandleDrag(x);
        }
        else
        {
            Cursor = OnStartHandle(x) || OnEndHandle(x) ? Cursors.SizeWE : Cursors.Hand;
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        var x = e.GetPosition(this).X;
        bool click = _drag == DragMode.Seek && Math.Abs(x - _downX) < 4;
        _drag = DragMode.None;
        ReleaseMouseCapture();
        if (click) Clicked?.Invoke(ToTime(x));
    }

    private void HandleDrag(double x)
    {
        var t = ToTime(x);
        switch (_drag)
        {
            case DragMode.Start:
                Start = t;
                StartChanged?.Invoke(_start);
                break;
            case DragMode.End:
                End = t;
                EndChanged?.Invoke(_end);
                break;
            case DragMode.Seek:
                Position = t;
                SeekRequested?.Invoke(t);
                break;
        }
    }
}

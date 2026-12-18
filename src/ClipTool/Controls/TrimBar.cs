using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using ClipTool.Core;

namespace ClipTool.Controls;

/// <summary>
/// Zeitleiste zum Zuschneiden: zwei Griffe für Start und Ende, dazu die aktuelle Position.
/// Klicken/Ziehen in der Leiste springt an die Stelle.
/// </summary>
public class TrimBar : FrameworkElement
{
    private double _duration = 1, _start, _end = 1, _position;
    private enum DragMode { None, Start, End, Seek }
    private DragMode _drag;
    private const double HandleWidth = 10;

    // Tempo- und Schnitt-Bereiche: langsamer = orange, schneller = grün, rausgeschnitten = rot
    private IReadOnlyList<EditRange> _ranges = Array.Empty<EditRange>();
    private (double A, double B)? _pending;

    public IReadOnlyList<EditRange> Ranges { get => _ranges; set { _ranges = value ?? Array.Empty<EditRange>(); InvalidateVisual(); } }
    /// <summary>Bereich, der gerade gewählt wird (weisser Rahmen), noch ohne Tempo.</summary>
    public (double A, double B)? Pending { get => _pending; set { _pending = value; InvalidateVisual(); } }

    public static readonly Color SlowColor = Color.FromRgb(0xFF, 0xB5, 0x47);
    public static readonly Color FastColor = Color.FromRgb(0x3D, 0xDC, 0x97);
    public static readonly Color CutColor = Color.FromRgb(0xFF, 0x5C, 0x7A);

    public static Color ColorFor(EditRange r) => r.IsCut ? CutColor : r.Factor < 1 ? SlowColor : FastColor;

    public event Action<double>? StartChanged;
    public event Action<double>? EndChanged;
    /// <summary>Benutzer hat in die Leiste geklickt/gezogen.</summary>
    public event Action<double>? SeekRequested;

    public TrimBar()
    {
        Height = 46;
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
        var accent = (Application.Current.TryFindResource("AccentBrush") as SolidColorBrush)?.Color ?? Color.FromRgb(0x7C, 0x5C, 0xFF);
        var h = ActualHeight;
        var w = ActualWidth;

        // Hintergrund
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(0x1E, 0x22, 0x2B)), null, new Rect(0, 0, w, h), 8, 8);

        // Feine Sekunden-Striche
        var tickPen = new Pen(new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)), 1);
        double step = _duration > 120 ? 10 : _duration > 40 ? 5 : 1;
        for (double t = 0; t <= _duration; t += step)
        {
            var x = ToX(t);
            dc.DrawLine(tickPen, new Point(x, h - 8), new Point(x, h - 3));
        }

        // Ausgewählter Bereich
        var sx = ToX(_start);
        var ex = ToX(_end);
        var sel = new Rect(sx, 3, Math.Max(0, ex - sx), h - 6);
        dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(70, accent.R, accent.G, accent.B)),
            new Pen(new SolidColorBrush(accent), 2), sel);

        // Tempo-Bereiche als farbige Balken unten, rausgeschnittene Teile abgedunkelt mit roter Linie
        foreach (var r in _ranges)
        {
            var a = ToX(Math.Clamp(r.Start, 0, _duration));
            var b = ToX(Math.Clamp(r.End, 0, _duration));
            if (b - a < 0.5) continue;
            var c = ColorFor(r);
            if (r.IsCut)
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(150, 0x12, 0x14, 0x1A)), null, new Rect(a, 3, b - a, h - 6));
                var pen = new Pen(new SolidColorBrush(c), 2);
                dc.DrawLine(pen, new Point(a, h / 2), new Point(b, h / 2));
            }
            else
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(55, c.R, c.G, c.B)), null, new Rect(a, 3, b - a, h - 6));
            }
            dc.DrawRoundedRectangle(new SolidColorBrush(c), null, new Rect(a, h - 9, b - a, 5), 2, 2);
        }

        // Bereich, der gerade gewählt wird
        if (_pending is { } p && p.B > p.A)
        {
            var a = ToX(Math.Clamp(p.A, 0, _duration));
            var b = ToX(Math.Clamp(p.B, 0, _duration));
            var dash = new Pen(Brushes.White, 1.5) { DashStyle = DashStyles.Dash };
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(30, 255, 255, 255)), dash, new Rect(a, 5, Math.Max(1, b - a), h - 10));
        }

        // Griffe
        var handleBrush = new SolidColorBrush(accent);
        dc.DrawRoundedRectangle(handleBrush, null, new Rect(sx - HandleWidth, 3, HandleWidth, h - 6), 3, 3);
        dc.DrawRoundedRectangle(handleBrush, null, new Rect(ex, 3, HandleWidth, h - 6), 3, 3);
        var grip = new Pen(Brushes.White, 1.5);
        dc.DrawLine(grip, new Point(sx - HandleWidth / 2, h / 2 - 7), new Point(sx - HandleWidth / 2, h / 2 + 7));
        dc.DrawLine(grip, new Point(ex + HandleWidth / 2, h / 2 - 7), new Point(ex + HandleWidth / 2, h / 2 + 7));

        // Aktuelle Position
        var px = ToX(_position);
        dc.DrawRectangle(Brushes.White, null, new Rect(px - 1, 0, 2, h));
        dc.DrawEllipse(Brushes.White, null, new Point(px, 2), 5, 5);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var x = e.GetPosition(this).X;
        var sx = ToX(_start);
        var ex = ToX(_end);

        if (x >= sx - HandleWidth - 3 && x <= sx + 3) _drag = DragMode.Start;
        else if (x >= ex - 3 && x <= ex + HandleWidth + 3) _drag = DragMode.End;
        else _drag = DragMode.Seek;

        CaptureMouse();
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
            var sx = ToX(_start);
            var ex = ToX(_end);
            bool onHandle = (x >= sx - HandleWidth - 3 && x <= sx + 3) || (x >= ex - 3 && x <= ex + HandleWidth + 3);
            Cursor = onHandle ? Cursors.SizeWE : Cursors.Hand;
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        _drag = DragMode.None;
        ReleaseMouseCapture();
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

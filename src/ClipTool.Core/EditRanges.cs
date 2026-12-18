namespace ClipTool.Core;

/// <summary>
/// Ein Bereich im Original-Clip (Sekunden) mit eigenem Tempo.
/// Factor: 0.5 = halb so schnell, 2 = doppelt so schnell, 0 = wird rausgeschnitten.
/// </summary>
public record EditRange(double Start, double End, double Factor)
{
    public const double Cut = 0;
    public bool IsCut => Factor <= 0;
    public double Length => End - Start;
}

/// <summary>Hilfen für die Liste der Tempo- und Schnitt-Bereiche.</summary>
public static class EditRanges
{
    /// <summary>Kürzere Stücke als das werden weggelassen.</summary>
    public const double MinLength = 0.05;

    /// <summary>Tempo-Stufen, die man im Editor wählen kann.</summary>
    public static readonly double[] Speeds = { 0.25, 0.5, 0.75, 1.5, 2 };

    /// <summary>
    /// Fügt einen Bereich hinzu. Was sich mit schon vorhandenen Bereichen überschneidet, wird dort
    /// weggeschnitten (der neue gewinnt). Faktor 1 setzt den Bereich wieder auf normal.
    /// Ergebnis ist nach Start sortiert und ohne Überschneidungen.
    /// </summary>
    public static List<EditRange> Add(IEnumerable<EditRange> existing, EditRange range)
    {
        var a = Math.Min(range.Start, range.End);
        var b = Math.Max(range.Start, range.End);
        var result = new List<EditRange>();
        foreach (var e in existing)
        {
            if (e.End <= a || e.Start >= b)
            {
                result.Add(e);
                continue;
            }
            if (a - e.Start >= MinLength) result.Add(e with { End = a });
            if (e.End - b >= MinLength) result.Add(e with { Start = b });
        }
        if (b - a >= MinLength && Math.Abs(range.Factor - 1) > 1e-9)
            result.Add(new EditRange(a, b, Math.Max(0, range.Factor)));
        return result.OrderBy(r => r.Start).ToList();
    }

    /// <summary>Bringt beliebige Bereiche in Ordnung (später genannte gewinnen bei Überschneidungen).</summary>
    public static List<EditRange> Normalize(IEnumerable<EditRange> ranges)
    {
        var list = new List<EditRange>();
        foreach (var r in ranges) list = Add(list, r);
        return list;
    }

    /// <summary>Der Rausschneide-Bereich, in dem t liegt, sonst null.</summary>
    public static EditRange? CutAt(IEnumerable<EditRange> ranges, double t)
        => ranges.FirstOrDefault(r => r.IsCut && t >= r.Start && t < r.End - 0.02);

    /// <summary>Tempo als Text, z.B. "50 %" oder "Rausgeschnitten".</summary>
    public static string Describe(double factor)
        => factor <= 0 ? "Rausgeschnitten" : $"{Math.Round(factor * 100)} %";
}

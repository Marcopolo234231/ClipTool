namespace ClipTool.Core;

/// <summary>Ein Stück der Zeitleiste zwischen zwei Schnitten (Sekunden im Original).</summary>
public record Segment(double Start, double End)
{
    public double Length => End - Start;
}

/// <summary>
/// Teilt den Clip in Stücke auf, wie in einer Schnitt-App: „Teilen“ setzt einen Schnitt, danach kann man ein
/// Stück antippen und löschen oder schneller/langsamer machen.
/// Schnitte sind nur Markierungen, der Export arbeitet weiterhin mit den <see cref="EditRange"/>.
/// </summary>
public static class Segments
{
    /// <summary>So nah am Rand oder an einem anderen Schnitt wird nicht nochmals geteilt.</summary>
    public const double MinSplitGap = 0.1;

    /// <summary>
    /// Alle Stücke zwischen start und end. Grenzen sind die Schnitte und die Ränder von Tempo- und Lösch-Bereichen.
    /// </summary>
    public static List<Segment> Build(double start, double end, IEnumerable<double> splits, IEnumerable<EditRange> ranges)
    {
        var result = new List<Segment>();
        if (end - start < EditRanges.MinLength) return result;
        var points = splits.Concat(ranges.SelectMany(r => new[] { r.Start, r.End }))
            .Where(p => p > start && p < end)
            .Append(end)
            .OrderBy(p => p);
        var from = start;
        foreach (var p in points)
        {
            // Fast gleiche Grenzen zusammenlegen, sonst gäbe es winzige Stücke, die man nicht treffen kann
            if (p - from < EditRanges.MinLength) continue;
            result.Add(new Segment(from, p));
            from = p;
        }
        // Rest, der zu kurz für ein eigenes Stück ist, gehört zum letzten
        if (from < end && result.Count > 0) result[^1] = result[^1] with { End = end };
        return result;
    }

    /// <summary>Das Stück, in dem t liegt, sonst null.</summary>
    public static Segment? At(IReadOnlyList<Segment> segments, double t)
        => segments.FirstOrDefault(s => t >= s.Start && t < s.End)
           ?? (segments.Count > 0 && Math.Abs(t - segments[^1].End) < 0.01 ? segments[^1] : null);

    /// <summary>Darf man bei t teilen? Nicht direkt am Rand oder auf einem vorhandenen Schnitt.</summary>
    public static bool CanSplit(IReadOnlyList<Segment> segments, double t)
        => At(segments, t) is { } s && t - s.Start >= MinSplitGap && s.End - t >= MinSplitGap;
}

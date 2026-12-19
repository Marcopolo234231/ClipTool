namespace ClipTool.Core;

/// <summary>Bildformat (Seitenverhältnis) vom fertigen Video.</summary>
public enum FrameFormat
{
    /// <summary>Wie das Original (nach dem Drehen). Zuschneiden = reinzoomen.</summary>
    Original,
    /// <summary>9:16 Hochformat (TikTok, Shorts, Reels).</summary>
    Vertical916,
    /// <summary>1:1 Quadrat.</summary>
    Square,
    /// <summary>4:5 (Instagram-Feed).</summary>
    Portrait45,
    /// <summary>16:9 Querformat.</summary>
    Wide169,
    /// <summary>Freier Ausschnitt, beliebiges Seitenverhältnis.</summary>
    Free,
}

/// <summary>Wie das Bild ins neue Format kommt.</summary>
public enum FillMode
{
    /// <summary>Ausschnitt wählen, der Rest fällt weg.</summary>
    Crop,
    /// <summary>Ganzes Bild in die Mitte, der leere Platz wird mit einer unscharfen Kopie gefüllt.</summary>
    Blur,
}

/// <summary>Ausschnitt in Anteilen (0–1) vom gedrehten Bild.</summary>
public record CropBox(double X, double Y, double W, double H)
{
    public static readonly CropBox Full = new(0, 0, 1, 1);
    public double Right => X + W;
    public double Bottom => Y + H;

    public bool IsFull => X <= 1e-6 && Y <= 1e-6 && W >= 1 - 1e-6 && H >= 1 - 1e-6;
}

/// <summary>Drehen, Spiegeln, Format und Ausschnitt für den Export.</summary>
public record VideoFrame
{
    /// <summary>0, 90, 180 oder 270 Grad im Uhrzeigersinn.</summary>
    public int Rotation { get; init; }
    /// <summary>Links/rechts spiegeln (nach dem Drehen, also so wie man es sieht).</summary>
    public bool FlipH { get; init; }
    /// <summary>Oben/unten spiegeln (nach dem Drehen).</summary>
    public bool FlipV { get; init; }
    public FrameFormat Format { get; init; } = FrameFormat.Original;
    public FillMode Fill { get; init; } = FillMode.Crop;
    /// <summary>Ausschnitt im gedrehten Bild (wird bei „Unscharfer Rand“ nicht benutzt).</summary>
    public CropBox Crop { get; init; } = CropBox.Full;

    /// <summary>Nichts gedreht, gespiegelt oder zugeschnitten.</summary>
    public bool IsIdentity => FrameMath.NormalizeRotation(Rotation) == 0 && !FlipH && !FlipV
                              && Format == FrameFormat.Original && Crop.IsFull;

    /// <summary>Nur bei festen Formaten, die nicht Original/Frei sind, gibt es den unscharfen Rand.</summary>
    public bool UsesBlur => Fill == FillMode.Blur && FrameMath.PresetRatio(Format) != null;
}

/// <summary>Rechnungen für Drehen und Zuschneiden. Ohne WPF, damit man sie testen kann.</summary>
public static class FrameMath
{
    /// <summary>Kleinster Ausschnitt in Pixeln (kürzere Seite), damit man ihn noch anfassen kann.</summary>
    public const int MinCropPixels = 64;

    public static int NormalizeRotation(int deg) => ((deg % 360) + 360) % 360 / 90 * 90;

    /// <summary>Breite/Höhe fürs Format; null = Original oder Frei.</summary>
    public static double? PresetRatio(FrameFormat f) => f switch
    {
        FrameFormat.Vertical916 => 9.0 / 16,
        FrameFormat.Square => 1,
        FrameFormat.Portrait45 => 4.0 / 5,
        FrameFormat.Wide169 => 16.0 / 9,
        _ => null,
    };

    /// <summary>Grösse vom Bild nach dem Drehen (bei 90/270 werden Breite und Höhe getauscht).</summary>
    public static (int W, int H) RotatedSize(int w, int h, int rotation)
    {
        if (w <= 0 || h <= 0) (w, h) = (1920, 1080);
        var r = NormalizeRotation(rotation);
        return r is 90 or 270 ? (h, w) : (w, h);
    }

    /// <summary>
    /// Seitenverhältnis (Breite/Höhe in Pixeln), an das der Ausschnitt gebunden ist.
    /// Original = wie das gedrehte Bild, Frei = null (nicht gebunden).
    /// </summary>
    public static double? LockedRatio(FrameFormat f, int rw, int rh)
        => f == FrameFormat.Free ? null : PresetRatio(f) ?? (double)rw / rh;

    /// <summary>Grösster Ausschnitt mit dem Seitenverhältnis, mittig.</summary>
    public static CropBox DefaultCrop(double? ratio, int rw, int rh)
    {
        if (ratio is not { } r || r <= 0) return CropBox.Full;
        double w = rw, h = rw / r;
        if (h > rh) { h = rh; w = rh * r; }
        double nw = Math.Min(1, w / rw), nh = Math.Min(1, h / rh);
        return new CropBox((1 - nw) / 2, (1 - nh) / 2, nw, nh);
    }

    /// <summary>Ausschnitt ins Bild schieben (Grösse bleibt, nur wenn er zu gross ist, wird er kleiner).</summary>
    public static CropBox Clamp(CropBox c)
    {
        double w = Math.Clamp(c.W, 0.01, 1), h = Math.Clamp(c.H, 0.01, 1);
        return new CropBox(Math.Clamp(c.X, 0, 1 - w), Math.Clamp(c.Y, 0, 1 - h), w, h);
    }

    public static CropBox Move(CropBox c, double dx, double dy) => Clamp(c with { X = c.X + dx, Y = c.Y + dy });

    /// <summary>
    /// Ausschnitt an einer Ecke ziehen. (ax, ay) ist die gegenüberliegende Ecke, die stehen bleibt,
    /// (px, py) wo die Maus ist (beides in Anteilen). Mit ratio bleibt das Seitenverhältnis gleich.
    /// </summary>
    public static CropBox ResizeFromCorner(double ax, double ay, double px, double py, double? ratio, int rw, int rh)
    {
        double dx = px - ax, dy = py - ay;
        int sx = dx >= 0 ? 1 : -1, sy = dy >= 0 ? 1 : -1;
        // Platz bis zum Rand in Pixeln
        double maxW = (sx > 0 ? 1 - ax : ax) * rw, maxH = (sy > 0 ? 1 - ay : ay) * rh;
        double w = Math.Abs(dx) * rw, h = Math.Abs(dy) * rh;
        double min = Math.Min(MinCropPixels, Math.Min(rw, rh));

        if (ratio is { } r && r > 0)
        {
            // Der Maus folgen: die Seite nehmen, die weiter gezogen wurde
            w = Math.Max(w, h * r);
            w = Math.Max(w, min * Math.Max(1, r));
            h = w / r;
            double scale = Math.Min(1, Math.Min(maxW / w, maxH / h));
            w *= scale; h *= scale;
        }
        else
        {
            w = Math.Clamp(w, Math.Min(min, maxW), maxW);
            h = Math.Clamp(h, Math.Min(min, maxH), maxH);
        }

        double nw = w / rw, nh = h / rh;
        double x = sx > 0 ? ax : ax - nw, y = sy > 0 ? ay : ay - nh;
        return Clamp(new CropBox(x, y, nw, nh));
    }

    /// <summary>Rein- (factor &lt; 1) oder rauszoomen (factor &gt; 1) um die Mitte vom Ausschnitt.</summary>
    public static CropBox Zoom(CropBox c, double factor, double? ratio, int rw, int rh)
    {
        double cx = c.X + c.W / 2, cy = c.Y + c.H / 2;
        double w = c.W * rw * factor, h = c.H * rh * factor;
        double min = Math.Min(MinCropPixels, Math.Min(rw, rh));
        if (Math.Min(w, h) < min) { var s = min / Math.Min(w, h); w *= s; h *= s; }
        // Nicht grösser als das Bild (bei festem Verhältnis beide Seiten gleich verkleinern)
        double fit = Math.Min(1, Math.Min(rw / w, rh / h));
        if (ratio != null) { w *= fit; h *= fit; }
        else { w = Math.Min(w, rw); h = Math.Min(h, rh); }
        double nw = w / rw, nh = h / rh;
        return Clamp(new CropBox(cx - nw / 2, cy - nh / 2, nw, nh));
    }

    /// <summary>Passt einen Ausschnitt an ein neues Seitenverhältnis an (gleiche Mitte, möglichst gleich gross).</summary>
    public static CropBox FitToRatio(CropBox c, double? ratio, int rw, int rh)
    {
        if (ratio is not { } r) return Clamp(c);
        double area = c.W * rw * c.H * rh;
        double w = Math.Sqrt(area * r), h = w / r;
        double fit = Math.Min(1, Math.Min(rw / w, rh / h));
        w *= fit; h *= fit;
        double cx = c.X + c.W / 2, cy = c.Y + c.H / 2;
        return Clamp(new CropBox(cx - w / rw / 2, cy - h / rh / 2, w / rw, h / rh));
    }

    private static int EvenDown(double v) => Math.Max(2, (int)Math.Floor(v / 2) * 2);
    private static int Even(double v) => Math.Max(2, (int)Math.Round(v / 2) * 2);

    /// <summary>Ausschnitt in Pixeln vom gedrehten Bild (gerade Grössen, ganz im Bild).</summary>
    public static (int X, int Y, int W, int H) CropPixels(CropBox c, int rw, int rh)
    {
        c = Clamp(c);
        int x = Math.Clamp((int)Math.Round(c.X * rw), 0, rw - 2);
        int y = Math.Clamp((int)Math.Round(c.Y * rh), 0, rh - 2);
        int w = EvenDown(Math.Min(c.W * rw + 0.5, rw - x));
        int h = EvenDown(Math.Min(c.H * rh + 0.5, rh - y));
        return (x, y, w, h);
    }

    /// <summary>
    /// Endgrösse vom Video. maxShort begrenzt die kürzere Seite (wie „720p“).
    /// Hochformat und Quadrat werden wie bei TikTok auf 1080 Pixel Breite gebracht.
    /// </summary>
    public static (int W, int H) OutputSize(VideoFrame f, int srcW, int srcH, int? maxShort)
    {
        var (rw, rh) = RotatedSize(srcW, srcH, f.Rotation);
        var preset = PresetRatio(f.Format);
        double ratio;
        double shortSide;

        if (preset is { } p)
        {
            ratio = p;
            // Hochformat/Quadrat: Standard 1080 breit (auch wenn der Ausschnitt kleiner ist)
            shortSide = ratio <= 1 ? 1080 : Math.Min(rw, rh);
        }
        else
        {
            var (_, _, cw, ch) = CropPixels(f.Crop, rw, rh);
            if (f.Format == FrameFormat.Free)
            {
                ratio = (double)cw / ch;
                shortSide = Math.Min(cw, ch);
            }
            else
            {
                // Original: gleiche Auflösung wie das Bild, ein Ausschnitt wird also hochgezoomt
                ratio = (double)rw / rh;
                shortSide = Math.Min(rw, rh);
            }
        }

        if (maxShort is { } m && m > 0) shortSide = Math.Min(shortSide, m);
        return ratio < 1
            ? (Even(shortSide), Even(shortSide / ratio))
            : (Even(shortSide * ratio), Even(shortSide));
    }

    /// <summary>Drehen und Spiegeln als FFmpeg-Filter (leer = nichts zu tun).</summary>
    public static List<string> RotateFilters(VideoFrame f)
    {
        var list = new List<string>();
        var rot = NormalizeRotation(f.Rotation);
        if (rot == 90) list.Add("transpose=clock");
        else if (rot == 270) list.Add("transpose=cclock");
        bool h = (rot == 180) ^ f.FlipH, v = (rot == 180) ^ f.FlipV;
        if (h) list.Add("hflip");
        if (v) list.Add("vflip");
        return list;
    }

    /// <summary>
    /// Ganze Bild-Kette als ein Stück filter_complex: von input bis output (z.B. "[0:v]" → "[vfr]").
    /// before kommt ganz am Anfang (z.B. fps=…).
    /// </summary>
    public static string BuildFilter(VideoFrame f, int srcW, int srcH, int outW, int outH, string input, string output,
        IEnumerable<string>? before = null, bool lanczos = false)
    {
        var (rw, rh) = RotatedSize(srcW, srcH, f.Rotation);
        var chain = new List<string>(before ?? Array.Empty<string>());
        chain.AddRange(RotateFilters(f));
        var flags = lanczos ? ":flags=lanczos" : "";

        if (f.UsesBlur)
        {
            // Hintergrund: klein rechnen, füllen, stark verwischen, etwas dunkler; vorne das ganze Bild
            int bw = Even(outW / 8.0), bh = Even(outH / 8.0);
            var head = chain.Count > 0 ? string.Join(",", chain) + "," : "";
            return $"{input}{head}split[fbg][ffg];" +
                   $"[fbg]scale={bw}:{bh}:force_original_aspect_ratio=increase,crop={bw}:{bh},boxblur=8:2," +
                   $"scale={outW}:{outH},eq=brightness=-0.08[fbb];" +
                   $"[ffg]scale={outW}:{outH}:force_original_aspect_ratio=decrease:force_divisible_by=2{flags}[fff];" +
                   $"[fbb][fff]overlay=x=(W-w)/2:y=(H-h)/2{output}";
        }

        if (!f.Crop.IsFull)
        {
            var (x, y, w, h) = CropPixels(f.Crop, rw, rh);
            chain.Add($"crop={w}:{h}:{x}:{y}");
            if (w != outW || h != outH) chain.Add($"scale={outW}:{outH}{flags}");
        }
        else if (rw != outW || rh != outH)
        {
            chain.Add($"scale={outW}:{outH}{flags}");
        }

        return chain.Count == 0 ? $"{input}null{output}" : $"{input}{string.Join(",", chain)}{output}";
    }
}

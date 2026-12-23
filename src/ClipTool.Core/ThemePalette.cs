using System.Globalization;

namespace ClipTool.Core;

/// <summary>Einfache Farbe ohne WPF, damit sich die Farbschemas auch testen lassen.</summary>
public readonly record struct Rgb(byte R, byte G, byte B)
{
    public static readonly Rgb White = new(255, 255, 255);
    public static readonly Rgb Black = new(0, 0, 0);

    /// <summary>Liest "#7C5CFF" oder "7C5CFF" (auch kurz "#75F"). Alles andere ist ungültig.</summary>
    public static bool TryParse(string? hex, out Rgb color)
    {
        color = default;
        var h = (hex ?? "").Trim().TrimStart('#');
        if (h.Length == 3) h = string.Concat(h.Select(c => new string(c, 2)));
        if (h.Length != 6 || !int.TryParse(h, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var v)) return false;
        color = new Rgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);
        return true;
    }

    public static Rgb Parse(string? hex, Rgb fallback) => TryParse(hex, out var c) ? c : fallback;

    /// <summary>Mischt mit einer anderen Farbe (0 = bleibt gleich, 1 = ganz die andere).</summary>
    public Rgb Mix(Rgb other, double amount) => new(
        (byte)Math.Round(R + (other.R - R) * amount),
        (byte)Math.Round(G + (other.G - G) * amount),
        (byte)Math.Round(B + (other.B - B) * amount));

    /// <summary>Kontrast zwischen zwei Farben nach WCAG (1 = gleich, 21 = Schwarz auf Weiss).</summary>
    public static double Contrast(Rgb a, Rgb b)
    {
        double x = a.Luminance, y = b.Luminance;
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    public double Luminance
    {
        get
        {
            static double Lin(byte v)
            {
                var s = v / 255.0;
                return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
            }
            return 0.2126 * Lin(R) + 0.7152 * Lin(G) + 0.0722 * Lin(B);
        }
    }

    public override string ToString() => $"#{R:X2}{G:X2}{B:X2}";
}

/// <summary>Ein fertiges Farbschema zum Auswählen.</summary>
public record ThemePreset(string Id, string Name, string Background);

/// <summary>
/// Alle Farben der Oberfläche. Aus einer Hintergrundfarbe werden die restlichen Töne berechnet,
/// und zwar so, dass die Schrift immer lesbar bleibt.
/// </summary>
public class ThemePalette
{
    public const string DefaultId = "dark";
    /// <summary>Eigene Hintergrundfarbe statt einem fertigen Schema.</summary>
    public const string CustomId = "custom";
    public const string DefaultAccent = "#7C5CFF";

    public static readonly IReadOnlyList<ThemePreset> Presets = new ThemePreset[]
    {
        new(DefaultId, "Dunkel", "#0F1115"),
        new("black", "Schwarz", "#000000"),
        new("midnight", "Mitternacht", "#0B1428"),
        new("forest", "Wald", "#0C1712"),
        new("wine", "Weinrot", "#1A0D13"),
        new("light", "Hell", "#F1F3F7"),
    };

    public required bool IsLight { get; init; }
    public required Rgb Bg { get; init; }
    public required Rgb Panel { get; init; }
    public required Rgb Card { get; init; }
    public required Rgb CardHover { get; init; }
    public required Rgb Line { get; init; }
    public required Rgb Menu { get; init; }
    public required Rgb Text { get; init; }
    public required Rgb SubText { get; init; }
    public required Rgb Scroll { get; init; }
    /// <summary>Punkt im ausgeschalteten Schalter.</summary>
    public required Rgb Knob { get; init; }
    public required Rgb Danger { get; init; }
    public required Rgb DangerSoft { get; init; }
    public required Rgb DangerLine { get; init; }
    public required Rgb Success { get; init; }
    public required Rgb Warn { get; init; }
    public required Rgb Accent { get; init; }
    /// <summary>Schrift auf der Akzentfarbe: weiss, ausser die Akzentfarbe ist sehr hell.</summary>
    public required Rgb OnAccent { get; init; }

    /// <summary>Hintergrundfarbe zum gespeicherten Schema. Unbekanntes Schema = Standard.</summary>
    public static Rgb BackgroundFor(string? themeId, string? customBackground)
    {
        var standard = Rgb.Parse(Presets[0].Background, Rgb.Black);
        if (themeId == CustomId) return Rgb.Parse(customBackground, standard);
        return Rgb.Parse(Presets.FirstOrDefault(p => p.Id == themeId)?.Background, standard);
    }

    public static ThemePalette Create(UserProfile p) => Create(BackgroundFor(p.Theme, p.CustomBackground), p.AccentColor);

    public static ThemePalette Create(Rgb background, string? accentHex)
    {
        bool light = Rgb.Contrast(background, Rgb.Black) > Rgb.Contrast(background, Rgb.White);

        // Mittlere Töne so weit abdunkeln oder aufhellen, bis man die Schrift überall gut lesen kann
        var p = Build(background, light, accentHex);
        for (int i = 0; i < 60 && !p.IsReadable; i++)
        {
            background = background.Mix(light ? Rgb.White : Rgb.Black, 0.05);
            p = Build(background, light, accentHex);
        }
        return p;
    }

    private bool IsReadable =>
        new[] { Bg, Panel, Card, CardHover }.All(b => Rgb.Contrast(Text, b) >= 7 && Rgb.Contrast(SubText, b) >= 4.5);

    private static ThemePalette Build(Rgb bg, bool light, string? accentHex)
    {
        static Rgb C(string hex) => Rgb.Parse(hex, Rgb.Black);

        // Akzentfarbe muss sich vom Hintergrund abheben, sonst sieht man Regler und Auswahl nicht
        var accent = Rgb.Parse(accentHex, C(DefaultAccent));
        for (int i = 0; i < 40 && Rgb.Contrast(accent, bg) < 1.5; i++)
            accent = accent.Mix(light ? Rgb.Black : Rgb.White, 0.05);
        var onAccent = Rgb.Contrast(accent, Rgb.White) >= 1.6 ? Rgb.White : C("#14161B");

        if (light)
        {
            return new ThemePalette
            {
                IsLight = true, Bg = bg, Panel = bg.Mix(Rgb.White, 0.55), Card = bg.Mix(Rgb.White, 0.85),
                CardHover = bg.Mix(Rgb.Black, 0.06), Line = bg.Mix(Rgb.Black, 0.15), Menu = bg.Mix(Rgb.White, 0.9),
                Text = C("#171A21"), SubText = C("#4F5766"), Scroll = bg.Mix(Rgb.Black, 0.25), Knob = Rgb.White,
                Danger = C("#D0264A"), DangerSoft = C("#FCE4E9"), DangerLine = C("#F0B3C0"),
                Success = C("#0F8A54"), Warn = C("#A65F00"), Accent = accent, OnAccent = onAccent,
            };
        }

        // Beim Standard-Schema genau die bisherigen Farben
        bool standard = bg == C(Presets[0].Background);
        Rgb Tone(string hex, double amount) => standard ? C(hex) : bg.Mix(Rgb.White, amount);
        return new ThemePalette
        {
            IsLight = false, Bg = bg, Panel = Tone("#161920", 0.035), Card = Tone("#1E222B", 0.075),
            CardHover = Tone("#262B36", 0.12), Line = Tone("#2C313D", 0.15), Menu = Tone("#1B1F27", 0.06),
            Text = C("#E8EAF0"), SubText = standard ? C("#9AA3B2") : C("#A3ABB9"), Scroll = Tone("#353B48", 0.2), Knob = C("#C9CED8"),
            Danger = C("#FF5C7A"), DangerSoft = C("#3A1C24"), DangerLine = C("#5A2633"),
            Success = C("#3DDC97"), Warn = C("#FFB547"), Accent = accent, OnAccent = onAccent,
        };
    }
}

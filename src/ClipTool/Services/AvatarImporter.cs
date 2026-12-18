using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ClipTool.Core;

namespace ClipTool.Services;

/// <summary>
/// Übernimmt ein Profilbild in fast jedem Format: schneidet es quadratisch zu, macht es 256×256 gross
/// und speichert es als PNG im Datenordner. Zuerst mit Windows, falls das nicht geht mit FFmpeg.
/// </summary>
public static class AvatarImporter
{
    public const string FileFilter =
        "Bilder|*.png;*.jpg;*.jpeg;*.jpe;*.jfif;*.bmp;*.gif;*.webp;*.tif;*.tiff;*.ico;*.heic;*.heif;*.avif;*.jxr;*.wdp|Alle Dateien|*.*";

    private const int Size = 256;
    private const int MaxLogoSize = 1024;

    /// <summary>Gibt den neuen Dateinamen (im Datenordner) zurück. Wirft eine Exception, wenn das Format nicht geht.</summary>
    /// <param name="prefix">Anfang des Dateinamens, z.B. "avatar" oder "appicon".</param>
    /// <param name="keepShape">true = nicht quadratisch zuschneiden, Durchsichtiges behalten und nur
    /// verkleinern, wenn es grösser als 1024 px ist (für Logos).</param>
    public static async Task<string> ImportAsync(string source, FFmpegService ff, string prefix = "avatar", bool keepShape = false)
    {
        var file = $"{prefix}_{DateTime.Now:yyyyMMddHHmmss}.png";
        var dest = Path.Combine(AppPaths.DataDir, file);

        if (TryWithWindows(source, dest, keepShape)) return file;
        if (ff.IsAvailable && await TryWithFfmpeg(ff, source, dest, keepShape)) return file;

        var ext = Path.GetExtension(source).ToLowerInvariant();
        var tip = ext is ".heic" or ".heif"
            ? "Für HEIC-Bilder (vom iPhone) braucht Windows die „HEIF-Bilderweiterungen“ aus dem Microsoft Store. Oder speicher das Bild als JPG."
            : ext is ".avif"
                ? "Für AVIF braucht Windows die „AV1 Video Extension“ aus dem Microsoft Store. Oder speicher das Bild als JPG oder PNG."
                : "Speicher das Bild am besten als JPG oder PNG und versuch es nochmals.";
        throw new Exception("Dieses Bild konnte nicht gelesen werden. " + tip);
    }

    private static bool TryWithWindows(string source, string dest, bool keepShape)
    {
        try
        {
            BitmapSource frame;
            ushort orientation = 1;
            using (var fs = File.OpenRead(source))
            {
                var decoder = BitmapDecoder.Create(fs, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
                frame = decoder.Frames[0]; // bei GIFs das erste Bild
                try
                {
                    if (frame.Metadata is BitmapMetadata meta && meta.GetQuery("System.Photo.Orientation") is ushort o)
                        orientation = o;
                }
                catch { }
            }

            BitmapSource img = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);

            // Handyfotos sind oft nur "als gedreht markiert"
            double angle = orientation switch { 3 => 180, 6 => 90, 8 => 270, _ => 0 };
            if (angle != 0) img = new TransformedBitmap(img, new RotateTransform(angle));

            if (keepShape)
            {
                int longest = Math.Max(img.PixelWidth, img.PixelHeight);
                if (longest > MaxLogoSize)
                    img = new TransformedBitmap(img, new ScaleTransform((double)MaxLogoSize / longest, (double)MaxLogoSize / longest));
                SavePng(img, dest);
                return true;
            }

            // Quadrat aus der Mitte
            int side = Math.Min(img.PixelWidth, img.PixelHeight);
            img = new CroppedBitmap(img, new Int32Rect((img.PixelWidth - side) / 2, (img.PixelHeight - side) / 2, side, side));
            if (side != Size)
                img = new TransformedBitmap(img, new ScaleTransform((double)Size / side, (double)Size / side));

            SavePng(img, dest);
            return true;
        }
        catch (Exception ex)
        {
            Log.Write($"Profilbild mit Windows ging nicht ({Path.GetExtension(source)}): {ex.Message}");
            try { if (File.Exists(dest)) File.Delete(dest); } catch { }
            return false;
        }
    }

    private static void SavePng(BitmapSource img, string dest)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(img));
        using var outFs = File.Create(dest);
        encoder.Save(outFs);
    }

    private static async Task<bool> TryWithFfmpeg(FFmpegService ff, string source, string dest, bool keepShape)
    {
        try
        {
            var exe = ff.FindTool("ffmpeg");
            if (exe == null) return false;
            var (code, _, err) = await FFmpegService.RunAsync(exe, new[]
            {
                "-hide_banner", "-loglevel", "error", "-y", "-i", source, "-frames:v", "1",
                "-vf", keepShape
                    ? $"scale='min({MaxLogoSize},iw)':'min({MaxLogoSize},ih)':force_original_aspect_ratio=decrease:flags=lanczos"
                    : $"crop=w='min(iw,ih)':h='min(iw,ih)',scale={Size}:{Size}:flags=lanczos",
                dest,
            }, null, CancellationToken.None);
            if (code == 0 && File.Exists(dest)) return true;
            Log.Write("Profilbild mit FFmpeg ging nicht: " + err.Trim());
        }
        catch (Exception ex)
        {
            Log.Write("Profilbild mit FFmpeg: " + ex.Message);
        }
        return false;
    }
}

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ClipTool.Core;

namespace ClipTool.Services;

/// <summary>
/// Verknüpfungen mit dem eigenen App-Namen (und Bild) im Startmenü und auf dem Desktop.
/// So kann man die App in der Windows-Suche (Windows-Taste, Namen tippen) unter dem eigenen Namen öffnen.
/// Wird der Name geändert, wird die alte Verknüpfung durch eine neue ersetzt.
/// </summary>
public static class AppShortcuts
{
    private static string StartMenuDir => Environment.GetFolderPath(Environment.SpecialFolder.Programs);
    private static string DesktopDir => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

    /// <summary>
    /// Bringt die Verknüpfungen auf den Stand des Profils (anlegen, umbenennen, löschen).
    /// Gibt eine Meldung zurück, wenn etwas nicht ging, sonst null. Speichert ShortcutName im Profil (nicht die Datei).
    /// </summary>
    public static string? Sync(UserProfile p)
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return null;

            var newName = ShortcutNaming.FileName(p.DisplayAppName);
            var oldName = string.IsNullOrEmpty(p.ShortcutName) ? null : p.ShortcutName;
            var icon = EnsureIcon(p, p.StartMenuShortcut || p.DesktopShortcut);
            string? problem = null;

            foreach (var (dir, wanted) in new[] { (StartMenuDir, p.StartMenuShortcut), (DesktopDir, p.DesktopShortcut) })
            {
                if (string.IsNullOrEmpty(dir)) continue;
                var newPath = Path.Combine(dir, newName + ".lnk");

                // Alte eigene Verknüpfung weg (anderer Name oder ausgeschaltet)
                if (oldName != null && (!wanted || !string.Equals(oldName, newName, StringComparison.OrdinalIgnoreCase)))
                    DeleteIfOurs(Path.Combine(dir, oldName + ".lnk"), exe);

                if (!wanted) continue;

                // Nie eine fremde Verknüpfung mit gleichem Namen überschreiben (z.B. wenn die App "Discord" heisst)
                if (File.Exists(newPath) && !PointsTo(newPath, exe))
                {
                    problem = $"Es gibt schon eine andere Verknüpfung „{newName}“. Wähl einen anderen Namen.";
                    continue;
                }

                if (!IsUpToDate(newPath, exe, icon))
                {
                    Create(newPath, exe, icon, p.DisplayAppName);
                    SHChangeNotify(SHCNE_UPDATEITEM, SHCNF_PATHW, newPath, IntPtr.Zero);
                }
            }

            p.ShortcutName = p.StartMenuShortcut || p.DesktopShortcut ? newName : "";
            return problem;
        }
        catch (Exception ex)
        {
            Log.Write("Verknüpfung konnte nicht angelegt werden: " + ex.Message);
            return "Die Verknüpfung konnte nicht angelegt werden: " + ex.Message;
        }
    }

    // ---------- Symbol ----------

    /// <summary>
    /// Pfad zum Symbol für die Verknüpfung: eine .ico aus dem eigenen Bild, oder null (dann das Symbol der exe).
    /// Die .ico heisst wie das Bild (das bei jeder Änderung einen neuen Namen bekommt), so zeigt Windows nie ein altes Symbol.
    /// </summary>
    private static string? EnsureIcon(UserProfile p, bool needed)
    {
        var png = p.AppIconPath;
        string? ico = needed && png != null && File.Exists(png) ? Path.ChangeExtension(png, ".ico") : null;

        // Alte .ico-Dateien aufräumen (nur unsere eigenen)
        foreach (var old in Directory.GetFiles(AppPaths.DataDir, "appicon_*.ico"))
            if (!string.Equals(old, ico, StringComparison.OrdinalIgnoreCase))
                try { File.Delete(old); } catch { }

        if (ico == null) return null;
        if (File.Exists(ico)) return ico;
        try
        {
            File.WriteAllBytes(ico, BuildIcoFromImage(png!));
            return ico;
        }
        catch (Exception ex)
        {
            Log.Write("Symbol für Verknüpfung ging nicht: " + ex.Message);
            return null;
        }
    }

    private static byte[] BuildIcoFromImage(string pngPath)
    {
        BitmapSource src;
        using (var fs = File.OpenRead(pngPath))
            src = BitmapFrame.Create(fs, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);

        var images = new List<(int, byte[])>();
        foreach (var size in new[] { 16, 24, 32, 48, 64, 256 })
        {
            // Quadratisch einpassen (das App-Bild ist schon quadratisch, aber sicher ist sicher)
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                double scale = Math.Min((double)size / src.PixelWidth, (double)size / src.PixelHeight);
                double w = src.PixelWidth * scale, h = src.PixelHeight * scale;
                RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
                dc.DrawImage(src, new Rect((size - w) / 2, (size - h) / 2, w, h));
            }
            var rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(visual);

            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using var ms = new MemoryStream();
            enc.Save(ms);
            images.Add((size, ms.ToArray()));
        }
        return ShortcutNaming.BuildIco(images);
    }

    // ---------- .lnk lesen/schreiben (Windows Shell, ohne Zusatzpakete) ----------

    private static void Create(string path, string exe, string? icon, string description)
    {
        var link = (IShellLinkW)new ShellLink();
        try
        {
            link.SetPath(exe);
            link.SetWorkingDirectory(Path.GetDirectoryName(exe) ?? "");
            link.SetDescription(description);
            link.SetIconLocation(icon ?? exe, 0);
            ((IPersistFile)link).Save(path, true);
        }
        finally { Marshal.FinalReleaseComObject(link); }
    }

    private static (string Target, string Icon)? Read(string path)
    {
        if (!File.Exists(path)) return null;
        var link = (IShellLinkW)new ShellLink();
        try
        {
            ((IPersistFile)link).Load(path, 0);
            var target = new StringBuilder(1024);
            link.GetPath(target, target.Capacity, IntPtr.Zero, SLGP_RAWPATH);
            var icon = new StringBuilder(1024);
            link.GetIconLocation(icon, icon.Capacity, out _);
            return (target.ToString(), icon.ToString());
        }
        catch { return null; }
        finally { Marshal.FinalReleaseComObject(link); }
    }

    private static bool SamePath(string a, string b)
    {
        try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    private static bool PointsTo(string lnk, string exe) => Read(lnk) is { } r && SamePath(r.Target, exe);

    private static bool IsUpToDate(string lnk, string exe, string? icon)
        => Read(lnk) is { } r && SamePath(r.Target, exe) && SamePath(r.Icon, icon ?? exe);

    private static void DeleteIfOurs(string lnk, string exe)
    {
        if (!PointsTo(lnk, exe)) return;
        try { File.Delete(lnk); } catch (Exception ex) { Log.Write("Alte Verknüpfung nicht gelöscht: " + ex.Message); }
    }

    private const uint SLGP_RAWPATH = 0x4;
    private const int SHCNE_UPDATEITEM = 0x2000;
    private const uint SHCNF_PATHW = 0x5;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern void SHChangeNotify(int wEventId, uint uFlags, string dwItem1, IntPtr dwItem2);

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink { }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cch, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }
}

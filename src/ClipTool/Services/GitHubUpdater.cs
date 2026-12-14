using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using ClipTool.Core;

namespace ClipTool.Services;

public record ReleaseInfo(Version Version, string Tag, string ZipUrl, long ZipSize, string Notes, string PageUrl);

/// <summary>
/// Sucht auf GitHub nach einer neueren Version und installiert sie.
/// Es wird nur die Versionsnummer abgefragt, es werden keine Daten von dir hochgeladen.
/// </summary>
public static class GitHubUpdater
{
    public const string Repo = "Marcopolo234231/ClipTool";
    public const string RepoUrl = "https://github.com/" + Repo;

    public static Version CurrentVersion
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }
    }

    private static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"ClipTool/{CurrentVersion}");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return http;
    }

    /// <summary>Neuestes Release holen. null, wenn es keins gibt.</summary>
    public static async Task<ReleaseInfo?> GetLatestAsync()
    {
        using var http = CreateClient();
        using var resp = await http.GetAsync($"https://api.github.com/repos/{Repo}/releases/latest");
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return null; // noch kein Release
        resp.EnsureSuccessStatusCode();

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        var tag = root.GetProperty("tag_name").GetString() ?? "";
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var version)) return null;

        foreach (var asset in root.GetProperty("assets").EnumerateArray())
        {
            var name = asset.GetProperty("name").GetString() ?? "";
            if (name.EndsWith("-win-x64.zip", StringComparison.OrdinalIgnoreCase))
            {
                return new ReleaseInfo(
                    new Version(version.Major, version.Minor, Math.Max(0, version.Build)),
                    tag,
                    asset.GetProperty("browser_download_url").GetString()!,
                    asset.TryGetProperty("size", out var size) ? size.GetInt64() : 0,
                    root.TryGetProperty("body", out var body) ? body.GetString() ?? "" : "",
                    root.TryGetProperty("html_url", out var html) ? html.GetString() ?? RepoUrl : RepoUrl);
            }
        }
        return null;
    }

    /// <summary>
    /// Lädt das Release herunter, packt es aus und startet ein Skript, das die App ersetzt, sobald ClipTool zu ist.
    /// Danach muss sich ClipTool sofort beenden.
    /// </summary>
    public static async Task DownloadAndInstallAsync(ReleaseInfo release, IProgress<double>? progress)
    {
        var temp = Path.Combine(Path.GetTempPath(), "ClipTool_Update");
        if (Directory.Exists(temp)) Directory.Delete(temp, true);
        Directory.CreateDirectory(temp);
        var zip = Path.Combine(temp, "update.zip");

        using (var http = CreateClient())
        {
            http.Timeout = TimeSpan.FromMinutes(10);
            using var resp = await http.GetAsync(release.ZipUrl, HttpCompletionOption.ResponseHeadersRead);
            resp.EnsureSuccessStatusCode();
            var total = resp.Content.Headers.ContentLength ?? release.ZipSize;
            await using var src = await resp.Content.ReadAsStreamAsync();
            await using var dst = File.Create(zip);
            var buffer = new byte[81920];
            long done = 0;
            int n;
            while ((n = await src.ReadAsync(buffer)) > 0)
            {
                await dst.WriteAsync(buffer.AsMemory(0, n));
                done += n;
                if (total > 0) progress?.Report((double)done / total);
            }
        }

        var extracted = Path.Combine(temp, "neu");
        ZipFile.ExtractToDirectory(zip, extracted);
        // Falls im ZIP noch ein Unterordner ist, den nehmen
        var sourceDir = File.Exists(Path.Combine(extracted, "ClipTool.exe"))
            ? extracted
            : Directory.GetDirectories(extracted).FirstOrDefault(d => File.Exists(Path.Combine(d, "ClipTool.exe")))
              ?? throw new Exception("Im Update-ZIP wurde keine ClipTool.exe gefunden.");

        var appDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        var exe = Path.Combine(appDir, "ClipTool.exe");
        var pid = Environment.ProcessId;

        var sb = new StringBuilder();
        sb.AppendLine("@echo off");
        sb.AppendLine("chcp 65001 >nul");
        sb.AppendLine("title ClipTool Update");
        sb.AppendLine($"echo ClipTool wird auf Version {release.Version} aktualisiert ...");
        sb.AppendLine(":warten");
        sb.AppendLine($"tasklist /FI \"PID eq {pid}\" | find \"{pid}\" >nul && (timeout /t 1 /nobreak >nul & goto warten)");
        // robocopy: Rückgabewert unter 8 heisst "hat geklappt"
        sb.AppendLine($"robocopy \"{sourceDir}\" \"{appDir}\" /E /R:3 /W:1 /NFL /NDL /NJH /NJS /NP >nul");
        sb.AppendLine("if errorlevel 8 (");
        sb.AppendLine("  echo Das Update konnte nicht kopiert werden. Ist ClipTool noch offen?");
        sb.AppendLine("  pause");
        sb.AppendLine(")");
        sb.AppendLine($"echo gebaut > \"{Path.Combine(appDir, "build.stamp")}\"");
        sb.AppendLine($"start \"\" \"{exe}\" --no-update --updated");
        sb.AppendLine($"rmdir /s /q \"{temp}\" >nul 2>nul");

        var script = Path.Combine(Path.GetTempPath(), "ClipTool_GitHubUpdate.cmd");
        File.WriteAllText(script, sb.ToString().Replace("\r\n", "\n").Replace("\n", "\r\n"), new UTF8Encoding(false));
        Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"{script}\"")
        {
            UseShellExecute = true,
            WindowStyle = ProcessWindowStyle.Minimized,
        });
        Log.Write($"GitHub-Update auf {release.Version} gestartet.");
    }
}

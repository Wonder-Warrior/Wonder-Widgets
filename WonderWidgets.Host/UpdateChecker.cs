using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;

namespace WonderWidgets.Host;

public sealed record UpdateInfo(
    bool UpdateAvailable,
    string CurrentVersion,
    string LatestVersion,
    string ReleaseUrl,
    string? InstallerDownloadUrl,
    string? InstallerFileName,
    string ReleaseNotes,
    string? ErrorMessage = null);

public static class UpdateChecker
{
    private const string LatestReleaseApi = "https://api.github.com/repos/Wonder-Warrior/Wonder-Widgets/releases/latest";
    private const string ReleasesPageUrl = "https://github.com/Wonder-Warrior/Wonder-Widgets/releases/latest";

    private static readonly HttpClient Http = CreateClient();
    private static readonly HttpClient DownloadHttp = CreateDownloadClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("WonderWidgets-Updater/1.0");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    private static HttpClient CreateDownloadClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("WonderWidgets-Updater/1.0");
        c.DefaultRequestHeaders.Accept.ParseAdd("*/*");
        return c;
    }

    public static string CurrentVersion
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version;
            return v != null ? $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}" : "2.4.0";
        }
    }

    public static async Task<UpdateInfo> CheckAsync(CancellationToken ct = default)
    {
        string cur = CurrentVersion;
        try
        {
            using var resp = await Http.GetAsync(LatestReleaseApi, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return new UpdateInfo(false, cur, cur, ReleasesPageUrl, null, null, "",
                    resp.StatusCode == System.Net.HttpStatusCode.NotFound
                        ? "No releases published yet."
                        : $"GitHub API returned HTTP {(int)resp.StatusCode}.");
            }

            string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            string tag = root.TryGetProperty("tag_name", out var tp) ? (tp.GetString() ?? "") : "";
            string latest = tag.TrimStart('v', 'V').Trim();
            if (string.IsNullOrEmpty(latest)) latest = cur;

            string htmlUrl = root.TryGetProperty("html_url", out var hp) && !string.IsNullOrWhiteSpace(hp.GetString())
                ? hp.GetString()!
                : ReleasesPageUrl;

            string body = root.TryGetProperty("body", out var bp) ? (bp.GetString() ?? "").Trim() : "";

            string? setupUrl = null;
            string? setupName = null;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in assets.EnumerateArray())
                {
                    string name = a.TryGetProperty("name", out var np) ? (np.GetString() ?? "") : "";
                    string dl = a.TryGetProperty("browser_download_url", out var dp) ? (dp.GetString() ?? "") : "";
                    if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(dl))
                    {
                        setupUrl = dl;
                        setupName = name;
                        break;
                    }
                }
            }

            bool newer = IsVersionNewer(latest, cur);
            return new UpdateInfo(newer, cur, latest, htmlUrl, setupUrl, setupName, body);
        }
        catch (Exception ex)
        {
            return new UpdateInfo(false, cur, cur, ReleasesPageUrl, null, null, "", $"Could not check for updates ({ex.GetType().Name}).");
        }
    }

    public static async Task<string?> DownloadInstallerAsync(UpdateInfo info, IProgress<int>? progress = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(info.InstallerDownloadUrl)) return null;
        string baseName = Path.GetFileNameWithoutExtension(
            string.IsNullOrWhiteSpace(info.InstallerFileName)
                ? $"WonderWidgets-Setup-{info.LatestVersion}.exe"
                : info.InstallerFileName);
        string dest = Path.Combine(Path.GetTempPath(), $"{baseName}-{Environment.TickCount64 & 0xFFFF}.exe");

        using var resp = await DownloadHttp.GetAsync(info.InstallerDownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        long total = resp.Content.Headers.ContentLength ?? -1L;
        await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var dst = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);

        byte[] buf = new byte[81920];
        long readTotal = 0;
        int n;
        while ((n = await src.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
        {
            await dst.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
            readTotal += n;
            if (total > 0)
                progress?.Report((int)Math.Clamp(readTotal * 100 / total, 0, 100));
        }

        progress?.Report(100);
        return dest;
    }

    public static void LaunchInstallerAndExit(string installerPath, Action exitAppAction)
    {
        string installDir = AppContext.BaseDirectory.TrimEnd('\\', '/');
        Process.Start(new ProcessStartInfo(installerPath)
        {
            Arguments = $"--update \"{installDir}\"",
            UseShellExecute = true
        });
        exitAppAction();
    }

    private static bool IsVersionNewer(string candidate, string current)
    {
        if (Version.TryParse(NormalizeVer(candidate), out var vNew) &&
            Version.TryParse(NormalizeVer(current), out var vCur))
            return vNew > vCur;
        return false;
    }

    private static string NormalizeVer(string v)
    {
        string clean = v.Split('-', '+')[0].Trim();
        int dots = clean.Count(c => c == '.');
        return dots switch
        {
            0 => clean + ".0.0",
            1 => clean + ".0",
            _ => clean
        };
    }
}

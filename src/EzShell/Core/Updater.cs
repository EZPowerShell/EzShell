using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace EzShell.Core;

/// <summary>Which releases the updater offers.</summary>
public enum UpdateChannel
{
    /// <summary>The channel this build came from (see <see cref="Updater.BuildChannel"/>).</summary>
    Auto,
    /// <summary>Numbered releases only (tags vX.Y.Z).</summary>
    Stable,
    /// <summary>Numbered releases and previews (tags vX.Y.Z-beta.N / -rc.N).</summary>
    Preview,
    /// <summary>The rolling "latest" pre-release, rebuilt on every push to main.</summary>
    LatestBuild,
}

public enum UpdateStatus { Idle, Checking, UpToDate, Available, Downloading, Installing, Failed }

/// <summary>A release the updater can install.</summary>
public sealed record UpdateInfo(string Version, string ReleasePageUrl, string SetupUrl, string SetupName, long SetupSize, string SumsUrl);

/// <summary>
/// Updates EzShell from the GitHub releases of EZPowerShell/EzShell: finds a newer installer for the chosen
/// channel, downloads it, checks it against the release's SHA256SUMS.txt and runs it silently. The installer
/// closes this copy and starts the new one. Only installed copies update themselves; the
/// portable zip opens the release page instead.
/// Nothing is sent but the HTTPS requests to api.github.com (and the download redirect to GitHub's file
/// storage), with an optional read-only token while the repository is private.
/// </summary>
public static class Updater
{
    public const string Owner = "EZPowerShell";
    public const string Repo = "EzShell";
    private const string LatestTag = "latest";
    private static readonly Regex SetupName = new(@"^EzShell-Setup-(?<v>\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?)\.exe$", RegexOptions.IgnoreCase);

    private static readonly object Gate = new();
    private static HttpClient? s_http;
    private static int s_busy;

    public static UpdateStatus Status { get; private set; } = UpdateStatus.Idle;
    /// <summary>The newer release found by the last check, if any.</summary>
    public static UpdateInfo? Available { get; private set; }
    /// <summary>A short sentence for the settings window about the last check.</summary>
    public static string Message { get; private set; } = "";
    public static DateTime? LastChecked { get; private set; }

    /// <summary>Raised on a thread-pool thread whenever Status, Available or Message changes.</summary>
    public static event Action? StateChanged;

    /// <summary>This build's version, including any -beta.N / -rc.N suffix (no +commit part).</summary>
    public static string CurrentVersion { get; } = ReadCurrentVersion();

    /// <summary>The channel this build came from (set by the CI build); "stable" for local builds.</summary>
    public static UpdateChannel BuildChannel { get; } = ReadBuildChannel();

    /// <summary>True when this copy was installed by the installer (and can update itself in place).</summary>
    public static bool IsInstalled { get; } = File.Exists(Path.Combine(AppContext.BaseDirectory, "unins000.exe"));

    public static string ReleasesUrl => $"https://github.com/{Owner}/{Repo}/releases";

    private static string UpdatesDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EzShell", "Updates");

    // ---------- check ----------

    /// <summary>Looks for a newer release on <paramref name="channel"/>. Never throws; the result is in Status/Message.</summary>
    public static async Task<UpdateInfo?> CheckAsync(UpdateChannel channel)
    {
        if (Interlocked.CompareExchange(ref s_busy, 1, 0) != 0) return Available;
        try
        {
            Set(UpdateStatus.Checking, L.T("Checking for updates…"));
            var found = await FindNewerAsync(channel).ConfigureAwait(false);
            LastChecked = DateTime.Now;
            Available = found;
            if (found != null)
            {
                Log.Info($"Update available: {found.Version} (running {CurrentVersion}, channel {channel})");
                Set(UpdateStatus.Available, L.F("EzShell {0} is available. You have {1}.", found.Version, CurrentVersion));
            }
            else
            {
                Set(UpdateStatus.UpToDate, L.F("You have the newest version ({0}).", CurrentVersion));
            }
            return found;
        }
        catch (Exception ex)
        {
            Log.Warn($"Update check failed: {ex.Message}");
            Set(UpdateStatus.Failed, FriendlyError(ex, L.T("Couldn't check for updates")));
            return null;
        }
        finally { Interlocked.Exchange(ref s_busy, 0); }
    }

    private static async Task<UpdateInfo?> FindNewerAsync(UpdateChannel channel)
    {
        using var doc = await GetJsonAsync($"https://api.github.com/repos/{Owner}/{Repo}/releases?per_page=50").ConfigureAwait(false);
        UpdateInfo? best = null;
        foreach (var rel in doc.RootElement.EnumerateArray())
        {
            if (rel.GetProperty("draft").GetBoolean()) continue;
            string tag = rel.GetProperty("tag_name").GetString() ?? "";
            bool pre = rel.GetProperty("prerelease").GetBoolean();
            bool isLatestBuild = tag == LatestTag;
            bool wanted = channel switch
            {
                UpdateChannel.Stable => !pre && !isLatestBuild,
                UpdateChannel.Preview => !isLatestBuild,
                _ => isLatestBuild,
            };
            if (!wanted) continue;
            var info = ToInfo(rel);
            if (info == null) continue;
            if (best == null || SemVer.Compare(info.Version, best.Version) > 0) best = info;
        }
        if (best == null) return null;

        // The rolling build's number (0.1.<run>) isn't comparable with numbered releases: offer it whenever it's
        // a different build from this one. Numbered releases must be newer.
        bool newer = channel == UpdateChannel.LatestBuild
            ? !string.Equals(best.Version, CurrentVersion, StringComparison.OrdinalIgnoreCase)
            : SemVer.Compare(best.Version, CurrentVersion) > 0;
        return newer ? best : null;
    }

    private static UpdateInfo? ToInfo(JsonElement rel)
    {
        string page = rel.TryGetProperty("html_url", out var h) ? h.GetString() ?? ReleasesUrl : ReleasesUrl;
        string? setupUrl = null, setupName = null, sumsUrl = null, version = null;
        long size = 0;
        foreach (var a in rel.GetProperty("assets").EnumerateArray())
        {
            string name = a.GetProperty("name").GetString() ?? "";
            string url = a.GetProperty("url").GetString() ?? ""; // API URL: works for private repositories too
            if (name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase)) sumsUrl = url;
            var m = SetupName.Match(name);
            if (m.Success)
            {
                setupUrl = url; setupName = name; version = m.Groups["v"].Value;
                size = a.GetProperty("size").GetInt64();
            }
        }
        // No checksum file, no update: the installer is never run unverified.
        return setupUrl != null && sumsUrl != null && version != null
            ? new UpdateInfo(version, page, setupUrl, setupName!, size, sumsUrl)
            : null;
    }

    // ---------- install ----------

    /// <summary>
    /// Downloads the update, checks its SHA-256 and runs the installer silently. The installer closes this process,
    /// so this normally never returns; it returns false (with Status Failed and a Message) if anything went wrong.
    /// </summary>
    public static async Task<bool> DownloadAndInstallAsync(UpdateInfo info, UpdateChannel channel)
    {
        if (!IsInstalled)
        {
            OpenReleasePage(info);
            return false;
        }
        if (Interlocked.CompareExchange(ref s_busy, 1, 0) != 0) return false;
        try
        {
            Set(UpdateStatus.Downloading, L.F("Downloading EzShell {0}…", info.Version));
            // Look the release up again: every push to main replaces the "latest" one, so the addresses found by
            // the last check (up to a day ago) may no longer exist.
            info = await FindNewerAsync(channel).ConfigureAwait(false)
                ?? throw new InvalidDataException(L.T("that version is no longer available. Check for updates again."));
            Available = info;
            Set(UpdateStatus.Downloading, L.F("Downloading EzShell {0}…", info.Version));
            Directory.CreateDirectory(UpdatesDir);
            foreach (var old in Directory.EnumerateFiles(UpdatesDir))
                try { File.Delete(old); } catch { }

            string sums = Encoding.UTF8.GetString(await GetAssetAsync(info.SumsUrl).ConfigureAwait(false));
            string? expected = ExpectedHash(sums, info.SetupName)
                ?? throw new InvalidDataException(L.F("SHA256SUMS.txt has no line for {0}.", info.SetupName));

            string path = Path.Combine(UpdatesDir, info.SetupName);
            long written = await DownloadToFileAsync(info.SetupUrl, path).ConfigureAwait(false);
            if (info.SetupSize > 0 && written != info.SetupSize)
                throw new InvalidDataException(L.T("the download is incomplete."));
            string actual;
            await using (var fs = File.OpenRead(path))
                actual = Convert.ToHexString(await SHA256.HashDataAsync(fs).ConfigureAwait(false));
            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(path); } catch { }
                throw new InvalidDataException(L.T("the download doesn't match its published checksum."));
            }

            Set(UpdateStatus.Installing, L.F("Installing EzShell {0}. EzShell will restart…", info.Version));
            Log.Info($"Installing update {info.Version} from {path}");
            // /VERYSILENT: no wizard. The installer asks this copy to exit and, because it
            // is silent, starts the new one when it's done (see installer\EzShell.iss).
            // /DIR: update this copy where it is, also when it was installed in another folder than the default.
            string dir = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
            using var setup = Process.Start(new ProcessStartInfo(path, $"/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /DIR=\"{dir}\"")
            {
                UseShellExecute = false,
                WorkingDirectory = UpdatesDir,
            }) ?? throw new InvalidOperationException("The installer didn't start.");
            // A successful installer ends this process long before it finishes itself.
            await setup.WaitForExitAsync().ConfigureAwait(false);
            Log.Warn($"The installer ended with code {setup.ExitCode} while EzShell was still running");
            throw new InvalidDataException(L.T("the installer stopped before it was done. You can also install it from the releases page."));
        }
        catch (Exception ex)
        {
            Log.Warn($"Update to {info.Version} failed: {ex}");
            Set(UpdateStatus.Failed, FriendlyError(ex, L.T("Couldn't install the update")));
            return false;
        }
        finally { Interlocked.Exchange(ref s_busy, 0); }
    }

    public static void OpenReleasePage(UpdateInfo? info)
    {
        try { Process.Start(new ProcessStartInfo(info?.ReleasePageUrl ?? ReleasesUrl) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Error("Opening the release page failed", ex); }
    }

    /// <summary>Finds "&lt;hash&gt;  &lt;name&gt;" (sha256sum format, optional '*' before the name).</summary>
    private static string? ExpectedHash(string sums, string name)
    {
        foreach (var raw in sums.Split('\n'))
        {
            var line = raw.Trim();
            int sp = line.IndexOf(' ');
            if (sp != 64) continue;
            string file = line[sp..].Trim().TrimStart('*');
            if (file.Equals(name, StringComparison.OrdinalIgnoreCase)) return line[..64];
        }
        return null;
    }

    // ---------- HTTP ----------

    private static HttpClient Http
    {
        get
        {
            lock (Gate)
            {
                if (s_http != null) return s_http;
                // HttpClientHandler drops the Authorization header when GitHub redirects a download to its file
                // storage, so the token is only ever sent to api.github.com.
                var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = true }) { Timeout = TimeSpan.FromMinutes(5) };
                http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("EzShell-Updater", CurrentVersion.Split('-')[0]));
                http.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
                return s_http = http;
            }
        }
    }

    private static HttpRequestMessage Request(string url, string accept)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
        var token = UpdateToken.Load();
        if (!string.IsNullOrEmpty(token) && new Uri(url).Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return req;
    }

    private static async Task<JsonDocument> GetJsonAsync(string url)
    {
        using var req = Request(url, "application/vnd.github+json");
        using var res = await Http.SendAsync(req).ConfigureAwait(false);
        await EnsureOk(res).ConfigureAwait(false);
        await using var s = await res.Content.ReadAsStreamAsync().ConfigureAwait(false);
        return await JsonDocument.ParseAsync(s).ConfigureAwait(false);
    }

    private static async Task<byte[]> GetAssetAsync(string assetApiUrl)
    {
        using var req = Request(assetApiUrl, "application/octet-stream");
        using var res = await Http.SendAsync(req).ConfigureAwait(false);
        EnsureAssetOk(res);
        return await res.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
    }

    private static async Task<long> DownloadToFileAsync(string assetApiUrl, string path)
    {
        using var req = Request(assetApiUrl, "application/octet-stream");
        using var res = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        EnsureAssetOk(res);
        await using var src = await res.Content.ReadAsStreamAsync().ConfigureAwait(false);
        await using var dst = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        await CopyAsync(src, dst, IdleTimeout).ConfigureAwait(false);
        return dst.Length;
    }

    /// <summary>HttpClient.Timeout ends with the response headers, so a stalled download needs its own limit.</summary>
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(60);

    /// <summary>Copies until the end; throws TimeoutException when no data arrives for <paramref name="idle"/>.</summary>
    internal static async Task CopyAsync(Stream src, Stream dst, TimeSpan idle)
    {
        var buffer = new byte[81920];
        using var cts = new CancellationTokenSource();
        while (true)
        {
            cts.CancelAfter(idle);
            int n;
            try { n = await src.ReadAsync(buffer, cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (cts.IsCancellationRequested)
            {
                throw new TimeoutException($"No data for {idle.TotalSeconds:0} seconds");
            }
            if (n == 0) return;
            cts.CancelAfter(Timeout.InfiniteTimeSpan); // a slow disk isn't a stalled connection
            await dst.WriteAsync(buffer.AsMemory(0, n)).ConfigureAwait(false);
        }
    }

    private static Task EnsureOk(HttpResponseMessage res)
    {
        if (res.IsSuccessStatusCode) return Task.CompletedTask;
        throw new UpdateHttpException((int)res.StatusCode);
    }

    /// <summary>The release was found a moment ago, so a missing file means it was just replaced, not a missing token.</summary>
    private static void EnsureAssetOk(HttpResponseMessage res)
    {
        if (res.StatusCode == System.Net.HttpStatusCode.NotFound)
            throw new InvalidDataException(L.T("a newer build has just replaced this one. Check for updates again in a few minutes."));
        if (!res.IsSuccessStatusCode) throw new UpdateHttpException((int)res.StatusCode);
    }

    private sealed class UpdateHttpException(int status) : Exception($"GitHub answered HTTP {status}")
    {
        public int Status { get; } = status;
    }

    private static string FriendlyError(Exception ex, string what) => ex switch
    {
        UpdateHttpException { Status: 404 } when string.IsNullOrEmpty(UpdateToken.Load()) =>
            what + ": " + L.T("the releases can't be reached. While the repository is private, add a GitHub token under About → Updates in EzShell's settings."),
        UpdateHttpException { Status: 401 or 404 } => what + ": " + L.T("GitHub didn't accept the token. Check it hasn't expired."),
        UpdateHttpException { Status: 403 or 429 } => what + ": " + L.T("GitHub is limiting requests. Try again in an hour."),
        TimeoutException => what + ": " + L.T("the download stopped. Check your internet connection and try again."),
        HttpRequestException or TaskCanceledException => what + ": " + L.T("no connection to GitHub."),
        InvalidDataException => what + ": " + ex.Message,
        _ => what + ". " + L.T("Details are in the log."),
    };

    private static void Set(UpdateStatus status, string message)
    {
        Status = status;
        Message = message;
        try { StateChanged?.Invoke(); } catch (Exception ex) { Log.Error("Update state handler failed", ex); }
    }

    // ---------- build info ----------

    private static string ReadCurrentVersion()
    {
        var asm = typeof(Updater).Assembly;
        var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrEmpty(info))
        {
            int plus = info.IndexOf('+');
            return plus >= 0 ? info[..plus] : info;
        }
        return asm.GetName().Version?.ToString(3) ?? "0.0.0";
    }

    private static UpdateChannel ReadBuildChannel()
    {
        var v = typeof(Updater).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "UpdateChannel")?.Value;
        return v?.ToLowerInvariant() switch
        {
            "latest" => UpdateChannel.LatestBuild,
            "preview" => UpdateChannel.Preview,
            _ => UpdateChannel.Stable,
        };
    }
}

/// <summary>Semantic version ordering (X.Y.Z with an optional -prerelease; build metadata ignored).</summary>
public static class SemVer
{
    public static int Compare(string a, string b)
    {
        Split(a, out var ca, out var pa);
        Split(b, out var cb, out var pb);
        for (int i = 0; i < 3; i++)
        {
            int c = ca[i].CompareTo(cb[i]);
            if (c != 0) return c;
        }
        // A release ranks above its own pre-releases.
        if (pa.Length == 0 || pb.Length == 0) return (pa.Length == 0 ? 1 : 0) - (pb.Length == 0 ? 1 : 0);
        for (int i = 0; i < Math.Min(pa.Length, pb.Length); i++)
        {
            bool na = long.TryParse(pa[i], out long xa), nb = long.TryParse(pb[i], out long xb);
            int c = na && nb ? xa.CompareTo(xb) : na ? -1 : nb ? 1 : string.CompareOrdinal(pa[i], pb[i]);
            if (c != 0) return c;
        }
        return pa.Length.CompareTo(pb.Length);
    }

    private static void Split(string v, out long[] core, out string[] pre)
    {
        v = v.Trim().TrimStart('v', 'V');
        int plus = v.IndexOf('+');
        if (plus >= 0) v = v[..plus];
        int dash = v.IndexOf('-');
        pre = dash >= 0 ? v[(dash + 1)..].Split('.') : Array.Empty<string>();
        var parts = (dash >= 0 ? v[..dash] : v).Split('.');
        core = new long[3];
        for (int i = 0; i < 3 && i < parts.Length; i++) long.TryParse(parts[i], out core[i]);
    }
}

/// <summary>
/// The optional GitHub token for reading releases of a private repository. Kept out of settings.json (so Export
/// never includes it), encrypted with Windows DPAPI for the current user, in %AppData%\EzShell\update-token.bin.
/// </summary>
public static class UpdateToken
{
    private static readonly string FilePath = Path.Combine(AppSettings.DataDir, "update-token.bin");
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("EzShell.UpdateToken");
    private static string? s_cached;
    private static bool s_loaded;

    public static bool IsSet => !string.IsNullOrEmpty(Load());

    public static string? Load()
    {
        if (s_loaded) return s_cached;
        try
        {
            s_cached = File.Exists(FilePath) ? Encoding.UTF8.GetString(Unprotect(File.ReadAllBytes(FilePath))) : null;
        }
        catch (Exception ex)
        {
            Log.Warn($"Couldn't read the update token: {ex.Message}");
            s_cached = null;
        }
        s_loaded = true;
        return s_cached;
    }

    public static void Save(string? token)
    {
        token = token?.Trim();
        if (string.IsNullOrEmpty(token))
        {
            try { File.Delete(FilePath); } catch (Exception ex) { Log.Warn($"Couldn't delete the update token: {ex.Message}"); }
            s_cached = null;
        }
        else
        {
            Directory.CreateDirectory(AppSettings.DataDir);
            File.WriteAllBytes(FilePath, Protect(Encoding.UTF8.GetBytes(token)));
            s_cached = token;
        }
        s_loaded = true;
    }

    // DPAPI via P/Invoke (CryptProtectData), so no extra package is needed.
    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob { public int cbData; public IntPtr pbData; }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(ref DataBlob dataIn, string? description, ref DataBlob entropy,
        IntPtr reserved, IntPtr prompt, int flags, out DataBlob dataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(ref DataBlob dataIn, IntPtr description, ref DataBlob entropy,
        IntPtr reserved, IntPtr prompt, int flags, out DataBlob dataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr mem);

    private const int CRYPTPROTECT_UI_FORBIDDEN = 0x1;

    private static byte[] Protect(byte[] data) => Run(data, protect: true);
    private static byte[] Unprotect(byte[] data) => Run(data, protect: false);

    private static byte[] Run(byte[] data, bool protect)
    {
        var hData = GCHandle.Alloc(data, GCHandleType.Pinned);
        var hEnt = GCHandle.Alloc(Entropy, GCHandleType.Pinned);
        try
        {
            var input = new DataBlob { cbData = data.Length, pbData = hData.AddrOfPinnedObject() };
            var ent = new DataBlob { cbData = Entropy.Length, pbData = hEnt.AddrOfPinnedObject() };
            DataBlob output;
            bool ok;
            if (protect)
                ok = CryptProtectData(ref input, "EzShell update token", ref ent, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out output);
            else
                ok = CryptUnprotectData(ref input, IntPtr.Zero, ref ent, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out output);
            if (!ok) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                var result = new byte[output.cbData];
                Marshal.Copy(output.pbData, result, 0, output.cbData);
                return result;
            }
            finally { LocalFree(output.pbData); }
        }
        finally { hData.Free(); hEnt.Free(); }
    }
}

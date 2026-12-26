using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace EzShell.Core;

/// <summary>Which releases the updater offers (see <see cref="Updater.Choose"/>).</summary>
public enum UpdateChannel
{
    /// <summary>The channel this build came from (see <see cref="Updater.BuildChannel"/>). A build of main moves on
    /// to the next stable release when there is one.</summary>
    Auto,
    /// <summary>Numbered releases only (tags vX.Y.Z).</summary>
    Stable,
    /// <summary>Numbered releases and previews (tags vX.Y.Z-beta.N / -rc.N).</summary>
    Preview,
    /// <summary>Whichever is newer: the rolling "latest" pre-release, rebuilt on every push to main, or a stable release.</summary>
    LatestBuild,
}

public enum UpdateStatus { Idle, Checking, UpToDate, Available, Downloading, Installing, Failed }

/// <summary>A release the updater can install. Kind is the narrowest channel it belongs to (never Auto).</summary>
public sealed record UpdateInfo(string Version, UpdateChannel Kind, string ReleasePageUrl, string SetupUrl, string SetupName, long SetupSize, string SumsUrl)
{
    /// <summary>Older than the running copy: only offered after the user picked a channel this copy isn't from.</summary>
    public bool IsOlder { get; init; }
}

/// <summary>
/// Updates EzShell from the GitHub releases of EZPowerShell/EzShell: finds a newer installer for the chosen
/// channel, downloads it, checks it against the release's SHA256SUMS.txt and runs it silently. The installer
/// closes this copy (EzShell.exe --exit) and starts the new one. Only installed copies update themselves; the
/// portable zip opens the release page instead.
/// Nothing is sent but the HTTPS requests themselves: to api.github.com for the list of releases, and to github.com
/// (which redirects to GitHub's file storage) for a download.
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

    /// <summary>Where the installer of a silent update writes down what it did.</summary>
    private static string SetupLog => Path.Combine(UpdatesDir, "setup.log");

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
                Set(UpdateStatus.Available, AvailableMessage(found, CurrentVersion));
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

    internal static string AvailableMessage(UpdateInfo info, string current) => info.IsOlder
        ? L.F("{0} is the newest version of the kind you picked, but it's older than the one you have ({1}). Install it only if you want to go back.", info.Version, current)
        : L.F("EzShell {0} is available. You have {1}.", info.Version, current);

    /// <summary>How long to wait for the next automatic check after this many failed ones in a row. A PC that was
    /// offline at sign-in shouldn't wait a day, but one that stays offline is soon left alone.</summary>
    public static TimeSpan NextCheckIn(int failures) => failures switch
    {
        1 => TimeSpan.FromMinutes(15),
        2 => TimeSpan.FromHours(1),
        3 => TimeSpan.FromHours(4),
        _ => TimeSpan.FromHours(24),
    };

    private static async Task<UpdateInfo?> FindNewerAsync(UpdateChannel channel)
    {
        using var doc = await GetJsonAsync($"https://api.github.com/repos/{Owner}/{Repo}/releases?per_page=50").ConfigureAwait(false);
        return Choose(ReadReleases(doc.RootElement), channel, BuildChannel, CurrentVersion);
    }

    /// <summary>The releases in GitHub's answer that can be offered.</summary>
    internal static List<UpdateInfo> ReadReleases(JsonElement answer)
    {
        var releases = new List<UpdateInfo>();
        foreach (var rel in answer.EnumerateArray())
        {
            if (rel.GetProperty("draft").GetBoolean()) continue;
            if (ToInfo(rel) is { } info) releases.Add(info);
        }
        return releases;
    }

    /// <summary>
    /// Null when the version and the pre-release mark don't belong together. That is how a maintainer withdraws a
    /// release (RELEASING.md): 0.2.0 marked as a pre-release, or 0.3.0-beta.1 no longer marked as one.
    /// </summary>
    internal static UpdateChannel? KindOf(string tag, string version, bool prerelease) =>
        tag == LatestTag ? UpdateChannel.LatestBuild
        : version.Contains('-') != prerelease ? null
        : prerelease ? UpdateChannel.Preview : UpdateChannel.Stable;

    /// <summary>
    /// The release to offer, or null when there's nothing to do. <paramref name="chosen"/> is the user's setting,
    /// <paramref name="build"/> the channel the running copy (<paramref name="current"/>) came from. Never an older
    /// version, with one exception: the user picked a channel the running copy isn't from. Then going back is the
    /// only way to get there, and the result says so (<see cref="UpdateInfo.IsOlder"/>).
    /// </summary>
    internal static UpdateInfo? Choose(IReadOnlyCollection<UpdateInfo> releases, UpdateChannel chosen, UpdateChannel build, string current)
    {
        UpdateInfo? Newest(params UpdateChannel[] kinds) => releases.Where(r => kinds.Contains(r.Kind))
            .OrderByDescending(r => r.Version, Comparer<string>.Create(SemVer.Compare)).FirstOrDefault();
        UpdateInfo? Newer(UpdateInfo? r) => r != null && SemVer.Compare(r.Version, current) > 0 ? r : null;

        // Early testers on builds of main move over to stable releases, even if main has newer builds.
        if (chosen == UpdateChannel.Auto && build == UpdateChannel.LatestBuild)
            return Newer(Newest(UpdateChannel.Stable)) ?? Newer(Newest(UpdateChannel.LatestBuild));

        var channel = chosen == UpdateChannel.Auto ? build : chosen;
        var best = channel switch
        {
            UpdateChannel.Stable => Newest(UpdateChannel.Stable),
            UpdateChannel.Preview => Newest(UpdateChannel.Stable, UpdateChannel.Preview),
            // No previews: 0.2.0-rc.1 sorts above the builds of main that follow it (0.2.0-dev.N).
            _ => Newest(UpdateChannel.Stable, UpdateChannel.LatestBuild),
        };
        if (best == null || SemVer.Compare(best.Version, current) == 0) return null;
        // The channels are ordered: Stable < Preview < LatestBuild. Each also takes everything more stable.
        return Newer(best) ?? (build > channel ? best with { IsOlder = true } : null);
    }

    private static UpdateInfo? ToInfo(JsonElement rel)
    {
        string page = rel.TryGetProperty("html_url", out var h) ? h.GetString() ?? ReleasesUrl : ReleasesUrl;
        string? setupUrl = null, setupName = null, sumsUrl = null, version = null;
        long size = 0;
        foreach (var a in rel.GetProperty("assets").EnumerateArray())
        {
            string name = a.GetProperty("name").GetString() ?? "";
            string url = a.GetProperty("browser_download_url").GetString() ?? "";
            if (name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase)) sumsUrl = url;
            var m = SetupName.Match(name);
            if (m.Success)
            {
                setupUrl = url; setupName = name; version = m.Groups["v"].Value;
                size = a.GetProperty("size").GetInt64();
            }
        }
        // No checksum file, no update: the installer is never run unverified.
        if (setupUrl == null || sumsUrl == null || version == null) return null;
        return KindOf(rel.GetProperty("tag_name").GetString() ?? "", version, rel.GetProperty("prerelease").GetBoolean()) is { } kind
            ? new UpdateInfo(version, kind, page, setupUrl, setupName!, size, sumsUrl)
            : null;
    }

    // ---------- install ----------

    /// <summary>
    /// Downloads the update, checks its SHA-256 and starts the installer silently. The installer closes this
    /// process. Looks up the newest release on <paramref name="channel"/> again first: <paramref name="info"/> may be
    /// a day old, and the files of the rolling build are gone as soon as there's a new one.
    /// Returns false (the reason is in Status and Message) if the installer wasn't started.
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
            string path;
            for (int attempt = 1; ; attempt++)
            {
                var found = await FindNewerAsync(channel).ConfigureAwait(false);
                Available = found;
                if (found == null)
                {
                    Set(UpdateStatus.UpToDate, L.F("EzShell {0} isn't offered any more. You have the newest version ({1}).", info.Version, CurrentVersion));
                    return false;
                }
                if (found.IsOlder && !info.IsOlder)
                {
                    // Not what the user agreed to.
                    Set(UpdateStatus.Available, AvailableMessage(found, CurrentVersion));
                    return false;
                }
                info = found;
                Set(UpdateStatus.Downloading, L.F("Downloading EzShell {0}…", info.Version));
                try
                {
                    path = await DownloadAsync(info).ConfigureAwait(false);
                    break;
                }
                catch (UpdateHttpException ex) when (ex.Status == 404 && attempt == 1)
                {
                    // Replaced by a newer build between the two requests.
                    Log.Info($"The files of {info.Version} are gone; looking again");
                }
            }

            Set(UpdateStatus.Installing, L.F("Installing EzShell {0}. EzShell will restart…", info.Version));
            Log.Info($"Installing update {info.Version} from {path}");
            // /VERYSILENT: no wizard. The installer runs "EzShell.exe --exit" to close this copy and, because it
            // is silent, starts the new one when it's done, or this one again if it fails (see installer\EzShell.iss).
            var setup = Process.Start(new ProcessStartInfo(path, $"/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /LOG=\"{SetupLog}\"")
            {
                UseShellExecute = false,
                WorkingDirectory = UpdatesDir,
            });
            if (setup != null) _ = WatchSetupAsync(setup, info.Version);
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn($"Update to {info.Version} failed: {ex}");
            DeleteDownloads();
            Set(UpdateStatus.Failed, FriendlyError(ex, L.T("Couldn't install the update")));
            return false;
        }
        finally { Interlocked.Exchange(ref s_busy, 0); }
    }

    /// <summary>Downloads the installer into the Updates folder and returns its path. Throws unless it matches its checksum.</summary>
    private static async Task<string> DownloadAsync(UpdateInfo info)
    {
        Directory.CreateDirectory(UpdatesDir);
        DeleteDownloads();

        string sums = Encoding.UTF8.GetString(await GetBytesAsync(info.SumsUrl).ConfigureAwait(false));
        string expected = ExpectedHash(sums, info.SetupName)
            ?? throw new InvalidDataException(L.F("SHA256SUMS.txt has no line for {0}.", info.SetupName));

        string path = Path.Combine(UpdatesDir, info.SetupName);
        long written = await DownloadToFileAsync(info.SetupUrl, path).ConfigureAwait(false);
        if (info.SetupSize > 0 && written != info.SetupSize)
            throw new InvalidDataException(L.T("The download is incomplete."));
        string actual;
        await using (var fs = File.OpenRead(path))
            actual = Convert.ToHexString(await SHA256.HashDataAsync(fs).ConfigureAwait(false));
        if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(L.T("The download doesn't match its published checksum."));
        return path;
    }

    /// <summary>The installer closes this process, so if it ends while we're still here, it didn't get that far.</summary>
    private static async Task WatchSetupAsync(Process setup, string version)
    {
        try
        {
            using (setup)
            {
                await setup.WaitForExitAsync().ConfigureAwait(false);
                await Task.Delay(TimeSpan.FromSeconds(5)).ConfigureAwait(false); // we may be closing right now
                Log.Warn($"The installer of {version} ended with exit code {setup.ExitCode}, and EzShell is still running. See {SetupLog}");
                if (setup.ExitCode == 0) Set(UpdateStatus.UpToDate, L.F("EzShell {0} is installed. Exit EzShell and start it again to use it.", version));
                else Set(UpdateStatus.Failed, L.F("Couldn't install EzShell {0}. Details are in {1}.", version, SetupLog));
            }
        }
        catch (Exception ex) { Log.Error("Watching the installer failed", ex); }
    }

    /// <summary>
    /// Called some time after startup: deletes the installer of the last update. Returns its version if that's newer
    /// than this copy, because then the update didn't go through (its log is kept until the next one).
    /// </summary>
    public static string? FinishLastUpdate()
    {
        if (Interlocked.CompareExchange(ref s_busy, 1, 0) != 0) return null; // a new download is already running
        try
        {
            // Its installer is running right now and is about to close this copy: that update hasn't failed.
            if (Status == UpdateStatus.Installing) return null;
            if (!Directory.Exists(UpdatesDir)) return null;
            string? failed = Directory.EnumerateFiles(UpdatesDir).Select(f => SetupName.Match(Path.GetFileName(f)))
                .Where(m => m.Success).Select(m => m.Groups["v"].Value)
                .FirstOrDefault(v => SemVer.Compare(v, CurrentVersion) > 0);
            DeleteDownloads();
            if (failed != null) Log.Warn($"The update to {failed} didn't finish. See {SetupLog}");
            return failed;
        }
        catch (Exception ex) { Log.Warn($"Cleaning up the last update failed: {ex.Message}"); return null; }
        finally { Interlocked.Exchange(ref s_busy, 0); }
    }

    private static void DeleteDownloads()
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(UpdatesDir, "*.exe"))
                try { File.Delete(file); } catch (Exception ex) { Log.Warn($"Couldn't delete {file}: {ex.Message}"); }
        }
        catch (Exception ex) { Log.Warn($"Cleaning up {UpdatesDir} failed: {ex.Message}"); }
    }

    public static void OpenReleasePage(UpdateInfo? info)
    {
        try { Process.Start(new ProcessStartInfo(info?.ReleasePageUrl ?? ReleasesUrl) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Error("Opening the release page failed", ex); }
    }

    /// <summary>Finds "&lt;hash&gt;  &lt;name&gt;" (sha256sum format, optional '*' before the name).</summary>
    internal static string? ExpectedHash(string sums, string name)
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
                var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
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

    private static async Task<byte[]> GetBytesAsync(string url)
    {
        using var req = Request(url, "application/octet-stream");
        using var res = await Http.SendAsync(req).ConfigureAwait(false);
        await EnsureOk(res).ConfigureAwait(false);
        return await res.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
    }

    private static async Task<long> DownloadToFileAsync(string url, string path)
    {
        using var req = Request(url, "application/octet-stream");
        using var res = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        await EnsureOk(res).ConfigureAwait(false);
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

    private sealed class UpdateHttpException(int status) : Exception($"GitHub answered HTTP {status}")
    {
        public int Status { get; } = status;
    }

    private static string FriendlyError(Exception ex, string what) => ex switch
    {
        UpdateHttpException { Status: 404 } => L.F("{0}: {1}", what, L.T("the files weren't found on GitHub. Try again later.")),
        UpdateHttpException { Status: 403 or 429 } => L.F("{0}: {1}", what, L.T("GitHub is limiting requests. Try again in an hour.")),
        TimeoutException => L.F("{0}: {1}", what, L.T("the download stopped. Check your internet connection and try again.")),
        HttpRequestException or TaskCanceledException => L.F("{0}: {1}", what, L.T("no connection to GitHub.")),
        InvalidDataException => L.F("{0}: {1}", what, ex.Message),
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

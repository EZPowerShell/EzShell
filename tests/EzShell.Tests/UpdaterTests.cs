using System.Text.Json;
using EzShell.Core;
using static EzShell.Core.UpdateChannel;

namespace EzShell.Tests;

public static class UpdaterTests
{
    [Test]
    public static void Versions_are_ordered_like_semantic_versions()
    {
        string[] ascending = { "0.1.20", "0.2.0-beta.1", "0.2.0-beta.2", "0.2.0-beta.10", "0.2.0-dev.21", "0.2.0-dev.130", "0.2.0-rc.1", "0.2.0", "0.2.1-dev.131", "0.2.1", "0.10.0", "1.0.0" };
        for (int i = 0; i < ascending.Length; i++)
            for (int j = 0; j < ascending.Length; j++)
                Check.Equal(Math.Sign(i - j), Math.Sign(SemVer.Compare(ascending[i], ascending[j])), $"{ascending[i]} vs {ascending[j]}");
    }

    [Test]
    public static void A_leading_v_and_build_metadata_do_not_change_a_version()
    {
        Check.Equal(0, SemVer.Compare("v1.0.0", "1.0.0+abc123"));
        Check.Equal(0, SemVer.Compare("0.2.0-dev.5+abc", "0.2.0-dev.5"));
    }

    [Test]
    public static void Builds_of_pull_requests_and_branches_sort_below_builds_of_main()
    {
        foreach (var ci in new[] { "0.2.1-ci.pr57.999", "0.2.1-ci.999" })
        {
            Check.True(SemVer.Compare(ci, "0.2.1-dev.1") < 0, ci + " should be below 0.2.1-dev.1");
            Check.Equal("0.2.1-dev.1", Offered(Auto, LatestBuild, ci, "0.2.1-dev.1"), ci);
        }
    }

    [Test]
    public static void Copies_numbered_0_1_x_are_offered_the_new_dev_builds() =>
        Check.Equal("0.2.0-dev.21", Offered(Auto, LatestBuild, "0.1.20", "0.2.0-dev.21"));

    [Test]
    public static void Automatic_on_a_build_of_main_moves_to_a_newer_stable_release()
    {
        // Even when main has builds that are numbered higher than that release.
        Check.Equal("0.2.0", Offered(Auto, LatestBuild, "0.2.0-dev.21", "0.2.1-dev.30", "0.2.0"));
        Check.Equal("0.2.1", Offered(Auto, LatestBuild, "0.2.1-dev.30", "0.2.2-dev.31", "0.2.1", "0.2.0"));
    }

    [Test]
    public static void Automatic_on_a_build_of_main_stays_on_main_when_the_stable_release_is_behind() =>
        Check.Equal("0.2.1-dev.31", Offered(Auto, LatestBuild, "0.2.1-dev.30", "0.2.1-dev.31", "0.2.0"));

    [Test]
    public static void Automatic_on_a_build_of_main_does_not_move_to_a_preview() =>
        Check.Equal("-", Offered(Auto, LatestBuild, "0.2.0-dev.21", "0.3.0-beta.1", "0.2.0-dev.21"));

    [Test]
    public static void Automatic_on_a_stable_release_ignores_previews_and_builds_of_main()
    {
        Check.Equal("-", Offered(Auto, Stable, "0.2.0", "0.2.1-dev.30", "0.3.0-beta.1", "0.2.0"));
        Check.Equal("0.2.1", Offered(Auto, Stable, "0.2.0", "0.2.1-dev.30", "0.2.1"));
    }

    [Test]
    public static void Automatic_on_a_preview_takes_later_previews_and_the_final_release()
    {
        Check.Equal("0.3.0-beta.2", Offered(Auto, Preview, "0.3.0-beta.1", "0.3.0-beta.2", "0.2.9"));
        Check.Equal("0.3.0", Offered(Auto, Preview, "0.3.0-rc.1", "0.3.0", "0.3.0-rc.1"));
    }

    [Test]
    public static void Every_build_takes_the_newest_of_main_and_stable_but_no_previews()
    {
        Check.Equal("0.2.1-dev.30", Offered(LatestBuild, LatestBuild, "0.2.0-dev.21", "0.2.1-dev.30", "0.2.0"));
        Check.Equal("0.2.0", Offered(LatestBuild, LatestBuild, "0.2.0-dev.21", "0.2.0-dev.30", "0.2.0"));
        Check.Equal("0.2.1-dev.3", Offered(LatestBuild, Stable, "0.2.0", "0.2.1-dev.3", "0.2.0"));
        // A release candidate sorts above the builds of main that come after it.
        Check.Equal("0.2.0-dev.31", Offered(LatestBuild, LatestBuild, "0.2.0-dev.30", "0.2.0-dev.31", "0.2.0-rc.1"));
    }

    [Test]
    public static void Picking_a_more_cautious_channel_offers_to_go_back_and_says_so()
    {
        Check.Equal("0.2.0 older", Offered(Stable, LatestBuild, "0.2.1-dev.30", "0.2.1-dev.31", "0.2.0"));
        Check.Equal("0.2.0-beta.1 older", Offered(Preview, LatestBuild, "0.2.0-dev.30", "0.2.0-beta.1"));
        Check.Equal("0.2.0 older", Offered(Stable, Preview, "0.3.0-beta.1", "0.3.0-beta.2", "0.2.0"));
        // Newer is just newer.
        Check.Equal("0.2.0", Offered(Stable, LatestBuild, "0.2.0-dev.30", "0.2.0"));
        // Nothing of that kind yet.
        Check.Equal("-", Offered(Stable, LatestBuild, "0.2.0-dev.30", "0.2.0-dev.31"));
    }

    [Test]
    public static void Nothing_older_is_offered_unless_the_user_picked_a_more_cautious_channel()
    {
        string[] versions = { "0.1.20", "0.2.0-beta.1", "0.2.0-dev.21", "0.2.0", "0.2.1-dev.30", "0.3.0-rc.1", "0.3.0" };
        // Every set of releases the list can hold, and every version a copy can be.
        for (int set = 1; set < 1 << versions.Length; set++)
        {
            var releases = versions.Where((_, i) => (set >> i & 1) != 0).ToArray();
            foreach (var current in versions)
                foreach (var build in new[] { Stable, Preview, LatestBuild })
                    foreach (var chosen in new[] { Auto, Stable, Preview, LatestBuild })
                    {
                        if (chosen != Auto && chosen < build) continue; // that is "picked a more cautious channel"
                        var u = Updater.Choose(releases.Select(Release).ToList(), chosen, build, current);
                        if (u == null) continue;
                        Check.True(!u.IsOlder && SemVer.Compare(u.Version, current) > 0,
                            $"{chosen} on a {build} build {current} offered {u.Version} from [{string.Join(' ', releases)}]");
                    }
        }
    }

    [Test]
    public static void A_withdrawn_release_is_not_offered_on_any_channel()
    {
        // RELEASING.md: a bad release gets the pre-release mark, a bad preview loses it.
        var releases = Read(("v0.2.1", "0.2.1", true), ("v0.3.0-beta.1", "0.3.0-beta.1", false), ("v0.2.0", "0.2.0", false));
        Check.List(new[] { "0.2.0 Stable" }, releases.Select(r => $"{r.Version} {r.Kind}"));
        foreach (var chosen in new[] { Auto, Stable, Preview, LatestBuild })
            Check.True(Updater.Choose(releases, chosen, Stable, "0.2.0") == null, chosen + " offers a withdrawn release");
    }

    [Test]
    public static void The_channel_of_a_release_comes_from_its_tag_version_and_mark()
    {
        var releases = Read(("latest", "0.2.1-dev.30", true), ("v0.3.0-rc.1", "0.3.0-rc.1", true), ("v0.2.0", "0.2.0", false),
            ("latest", "0.1.20", true)); // builds of main before 0.2.0 had no suffix
        Check.List(new[] { "0.2.1-dev.30 LatestBuild", "0.3.0-rc.1 Preview", "0.2.0 Stable", "0.1.20 LatestBuild" },
            releases.Select(r => $"{r.Version} {r.Kind}"));
    }

    [Test]
    public static void Drafts_and_releases_without_checksums_are_not_offered()
    {
        string good = Answer("v0.2.0", "0.2.0", false);
        using var doc = JsonDocument.Parse($"[{good.Replace("\"draft\":false", "\"draft\":true")},{good.Replace("SHA256SUMS", "other")}]");
        Check.Equal(0, Updater.ReadReleases(doc.RootElement).Count);
    }

    /// <summary>One release as GitHub describes it.</summary>
    private static string Answer(string tag, string version, bool prerelease) => $$"""
        {"tag_name":"{{tag}}","draft":false,"prerelease":{{(prerelease ? "true" : "false")}},"html_url":"page","assets":[
          {"name":"SHA256SUMS.txt","browser_download_url":"sums","size":1},
          {"name":"EzShell-Setup-{{version}}.exe","browser_download_url":"setup","size":1}]}
        """;

    private static List<UpdateInfo> Read(params (string Tag, string Version, bool Prerelease)[] releases)
    {
        using var doc = JsonDocument.Parse("[" + string.Join(',', releases.Select(r => Answer(r.Tag, r.Version, r.Prerelease))) + "]");
        return Updater.ReadReleases(doc.RootElement);
    }

    [Test]
    public static void The_message_for_a_newer_version_names_both_versions() =>
        Check.Equal("EzShell 0.2.1 is available. You have 0.2.0.", Updater.AvailableMessage(Release("0.2.1"), "0.2.0"));

    [Test]
    public static void The_message_for_an_older_version_warns_that_it_goes_back()
    {
        string message = Updater.AvailableMessage(Release("0.2.0") with { IsOlder = true }, "0.2.1-dev.30");
        Check.True(message.Contains("older than the one you have (0.2.1-dev.30)") && message.Contains("0.2.0 is"), message);
    }

    [Test]
    public static void Failed_checks_are_retried_soon_at_first_and_then_once_a_day()
    {
        Check.List(new[] { 24 * 60, 15, 60, 4 * 60, 24 * 60, 24 * 60 },
            new[] { 0, 1, 2, 3, 4, 100 }.Select(n => (int)Updater.NextCheckIn(n).TotalMinutes));
    }

    // Versions as CI numbers them: -dev.N and the old 0.1.x are builds of main, -beta.N / -rc.N previews.
    private static UpdateInfo Release(string v) => new(v,
        v.Contains("-dev.") ? LatestBuild : v.Contains('-') ? Preview : Stable, "", "", "", 0, "");

    /// <summary>"-" for nothing, else the version, with " older" when it goes back.</summary>
    private static string Offered(UpdateChannel chosen, UpdateChannel build, string current, params string[] releases)
    {
        var u = Updater.Choose(releases.Select(Release).ToList(), chosen, build, current);
        return u == null ? "-" : u.Version + (u.IsOlder ? " older" : "");
    }

    [Test]
    public static void A_download_that_stalls_ends()
    {
        var dst = new MemoryStream();
        try { Updater.CopyAsync(new StalledStream(), dst, TimeSpan.FromMilliseconds(200)).GetAwaiter().GetResult(); }
        catch (TimeoutException) { Check.Equal(3L, dst.Length); return; }
        Check.True(false, "it ended without an error");
    }

    /// <summary>Gives three bytes and then nothing, like a connection that died.</summary>
    private sealed class StalledStream : MemoryStream
    {
        private int _reads;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (_reads++ == 0) return 3;
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        }
    }

    [Test]
    public static void Only_a_wrong_start_at_sign_in_entry_is_repaired()
    {
        const string mine = @"C:\Users\a\EzShell\EzShell.exe", other = @"D:\Portable\EzShell.exe", quotedOther = "\"" + other + "\"";
        static bool Wrong(string? entry, bool installed, bool otherExists) =>
            StartupRegistration.NeedsRepair(entry, mine, installed, f => otherExists && f == other);
        Check.Equal(true, Wrong(null, installed: false, otherExists: false), "missing");
        Check.Equal(false, Wrong("\"" + mine.ToLowerInvariant() + "\"", installed: true, otherExists: false), "already right");
        Check.Equal(false, Wrong(quotedOther, installed: false, otherExists: true), "a portable copy leaves the installed one alone");
        Check.Equal(true, Wrong(quotedOther, installed: false, otherExists: false), "that copy is gone");
        Check.Equal(true, Wrong(quotedOther, installed: true, otherExists: true), "the installed copy takes over");
    }

    [Test]
    public static void The_checksum_is_the_one_of_exactly_this_installer()
    {
        const string name = "EzShell-Setup-0.2.0.exe";
        string right = new('a', 64), other = new('b', 64);
        string sums = $"{other}  EzShell-portable-0.2.0.zip\r\n{other}  old-{name}\r\n{other}  {name}.sig\r\n{right}  {name}\r\n";
        Check.Equal(right, Updater.ExpectedHash(sums, name)?.ToLowerInvariant());
        Check.Equal(right, Updater.ExpectedHash($"{right} *{name}\n", name)?.ToLowerInvariant(), "sha256sum's binary mark");
        Check.Equal(null, Updater.ExpectedHash($"{other}  EzShell-Setup-0.2.1.exe\n", name), "another version");
        Check.Equal(null, Updater.ExpectedHash("", name), "empty file");
        Check.Equal(null, Updater.ExpectedHash("<html>Not found</html>", name), "an error page");
    }
}

using Microsoft.Win32;
using EzShell.Core;
using EzShell.Tweaks;

namespace EzShell.Tests;

/// <summary>
/// The five Explorer switches against the real registry. They change this machine's settings for a moment (and put
/// them back), so they need --registry and the CI variable. Explorer is never restarted.
/// </summary>
public static class RegistryRoundTripTests
{
    private const string Explorer = @"Software\Microsoft\Windows\CurrentVersion\Explorer";
    private const string Advanced = Explorer + @"\Advanced";
    private const string Search = @"Software\Microsoft\Windows\CurrentVersion\Search";
    private const string Classes = @"Software\Classes\CLSID\";
    private const string NewMenu = Classes + "{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}";
    private const string NewMenu2 = Classes + "{51668040-5e31-4023-bbe3-149163bd80f1}";
    private const string Home = Classes + "{f874310e-b6b7-47dc-bc84-b9e6b38f5903}";
    private const string Gallery = Classes + "{e88865ea-0e1c-4e20-9aa6-edcd0212c87c}";
    private const string Pinned = "System.IsPinnedToNameSpaceTree";

    // Everything a switch can write: single values in keys Windows also uses, and whole keys.
    private static readonly (string Key, string Name)[] Values =
        { (Explorer, "AltTabSettings"), (Advanced, "LastActiveClick"), (Search, "BingSearchEnabled"), (Search, "CortanaConsent") };
    private static readonly string[] Trees = { NewMenu, NewMenu2, Home, Gallery };

    [Test]
    public static void Each_switch_turned_on_and_off_again_leaves_other_tools_values_as_they_were() => OnRealRegistry(() =>
    {
        SeedOtherTools();
        string seed = Dump();
        foreach (var prop in typeof(ExplorerSettings).GetProperties())
        {
            var s = Captured();
            Check.Equal((bool?)false, (bool?)prop.GetValue(s.Explorer), prop.Name + " before");
            var shown = Captured().Explorer;
            TweakEngine.Apply(s, TweakEngine.Changed(shown, s.Explorer), false);
            Check.Equal(seed, Dump(), "opening the settings writes nothing");

            Flip(s, prop.Name, true);
            Check.True(Dump() != seed, prop.Name + " on wrote nothing");
            Check.Equal((bool?)true, (bool?)prop.GetValue(Captured().Explorer), prop.Name + " reads back as on");

            Flip(s, prop.Name, false);
            Check.Equal(seed, Dump(), prop.Name + " off again");
        }
    });

    [Test]
    public static void Restore_all_after_using_every_switch_puts_back_every_value_and_kind() => OnRealRegistry(() =>
    {
        SeedOtherTools();
        string seed = Dump();
        SetAll(true);
        SetAll(false);
        SetAll(true);
        TestData.ForgetBackup(); // as in a later session
        var r = RegistryBackup.RestoreAll();
        Check.Equal(true, r.Complete, r.Message ?? "restore");
        Check.Equal(seed, Dump());
        Check.Equal(0, Directory.GetFiles(AppSettings.DataDir, "backup*").Length, "backup files left");
    });

    [Test]
    public static void Reset_this_page_puts_back_every_value_and_kind() => OnRealRegistry(() =>
    {
        SeedOtherTools();
        string seed = Dump();
        SetAll(true);
        var r = TweakEngine.RestoreTweaks(restartExplorerIfNeeded: false);
        Check.Equal(true, r.Complete, r.Message ?? "restore");
        Check.Equal(seed, Dump());
    });

    [Test]
    public static void Switches_that_were_already_on_can_be_turned_off_and_are_restored() => OnRealRegistry(() =>
    {
        Set(Explorer, "AltTabSettings", 1);
        Set(Advanced, "LastActiveClick", 1);
        Set(Search, "BingSearchEnabled", 0);
        Set(Search, "CortanaConsent", 0);
        Set(Home, Pinned, 0);
        Set(Gallery, Pinned, 0);
        Set(NewMenu + @"\InprocServer32", "", "", RegistryValueKind.String);
        Set(NewMenu2 + @"\InprocServer32", "", "", RegistryValueKind.String);
        string seed = Dump();
        foreach (var prop in typeof(ExplorerSettings).GetProperties())
            Check.Equal((bool?)true, (bool?)prop.GetValue(Captured().Explorer), prop.Name + " before");
        SetAll(false);
        foreach (var prop in typeof(ExplorerSettings).GetProperties())
            Check.Equal((bool?)false, (bool?)prop.GetValue(Captured().Explorer), prop.Name + " after switching off");
        Check.Equal(true, RegistryBackup.RestoreAll().Complete, "restore");
        Check.Equal(seed, Dump());
    });

    [Test]
    public static void On_a_clean_PC_nothing_is_left_behind() => OnRealRegistry(() =>
    {
        string clean = Dump();
        SetAll(true);
        SetAll(false);
        Check.Equal(clean, Dump(), "on and off");
        SetAll(true);
        Check.Equal(true, RegistryBackup.RestoreAll().Complete, "restore");
        Check.Equal(clean, Dump(), "on and restore");
    });

    // ---- helpers ----

    /// <summary>What "other tools" may have set: none of it reads as one of EzShell's switches being on.</summary>
    private static void SeedOtherTools()
    {
        Set(Explorer, "AltTabSettings", 3);
        Set(Advanced, "LastActiveClick", 3);
        Set(Home, Pinned, 1); // explicitly shown
        Set(Home, "Other", new byte[] { 1, 2, 3 }, RegistryValueKind.Binary);
        Set(Search, "BingSearchEnabled", "1", RegistryValueKind.String);
        Set(NewMenu2 + @"\InprocServer32", "", @"%SystemRoot%\other.dll", RegistryValueKind.ExpandString);
        Set(NewMenu2 + @"\InprocServer32", "ThreadingModel", "Apartment", RegistryValueKind.String);
        Set(NewMenu2 + @"\Extra\Deep", "list", new[] { "a", "b" }, RegistryValueKind.MultiString);
    }

    private static AppSettings Captured()
    {
        var s = new AppSettings();
        TweakEngine.CaptureCurrentState(s);
        return s;
    }

    /// <summary>What the settings window does when the user moves one switch.</summary>
    private static void Flip(AppSettings s, string name, bool on)
    {
        var shown = Captured().Explorer;
        var prop = typeof(ExplorerSettings).GetProperty(name)!;
        prop.SetValue(s.Explorer, (bool?)on);
        var ids = TweakEngine.Changed(shown, s.Explorer);
        Check.Equal(1, ids.Count, $"{name}: switches to write");
        var r = TweakEngine.Apply(s, ids, restartExplorerIfNeeded: false);
        Check.Equal("", string.Join("; ", r.Failures.Select(f => f.Message)), name);
    }

    private static void SetAll(bool on)
    {
        var s = Captured();
        foreach (var prop in typeof(ExplorerSettings).GetProperties())
            if ((bool?)prop.GetValue(s.Explorer) != on) Flip(s, prop.Name, on);
    }

    /// <summary>Runs on an empty slate and puts back what this machine had, also when the test fails.</summary>
    private static void OnRealRegistry(Action test)
    {
        if (!Program.RegistryRequested) throw new SkipException("changes the registry; run with --registry in CI");
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI"))) throw new SkipException("changes the registry; runs only in CI");
        if (!OperatingSystem.IsWindows()) throw new SkipException("needs Windows");

        var values = Values.Select(v => (v.Key, v.Name, Had: Read(v.Key, v.Name), KeyExisted: Read(v.Key) != null)).ToList();
        var trees = Trees.Select(t => (Key: t, Had: Read(t))).ToList();
        try
        {
            TestData.Fresh();
            foreach (var (key, name) in Values) Delete(key, name);
            foreach (var key in Trees) Registry.CurrentUser.DeleteSubKeyTree(key, false);
            test();
        }
        finally
        {
            foreach (var v in values)
            {
                if (v.Had is { } had) Set(v.Key, v.Name, had.Data, had.Kind);
                else Delete(v.Key, v.Name);
                if (!v.KeyExisted && Read(v.Key) is { Values.Count: 0, Keys.Count: 0 }) Registry.CurrentUser.DeleteSubKeyTree(v.Key, false);
            }
            foreach (var t in trees)
            {
                Registry.CurrentUser.DeleteSubKeyTree(t.Key, false);
                if (t.Had != null) Write(t.Key, t.Had);
            }
            TestData.Fresh();
        }
    }

    private sealed record Node(SortedDictionary<string, (RegistryValueKind Kind, object Data)> Values, SortedDictionary<string, Node> Keys);

    private static Node? Read(string path)
    {
        using var k = Registry.CurrentUser.OpenSubKey(path);
        if (k == null) return null;
        var node = new Node(new(StringComparer.OrdinalIgnoreCase), new(StringComparer.OrdinalIgnoreCase));
        foreach (var n in k.GetValueNames())
            node.Values[n] = (k.GetValueKind(n), k.GetValue(n, null, RegistryValueOptions.DoNotExpandEnvironmentNames)!);
        foreach (var sub in k.GetSubKeyNames()) node.Keys[sub] = Read(path + "\\" + sub)!;
        return node;
    }

    private static (RegistryValueKind Kind, object Data)? Read(string path, string name) =>
        Read(path) is { } node && node.Values.TryGetValue(name, out var v) ? v : null;

    private static void Write(string path, Node node)
    {
        using (Registry.CurrentUser.CreateSubKey(path, true)) { }
        foreach (var (name, v) in node.Values) Set(path, name, v.Data, v.Kind);
        foreach (var (name, sub) in node.Keys) Write(path + "\\" + name, sub);
    }

    private static void Set(string path, string name, object data, RegistryValueKind kind = RegistryValueKind.DWord)
    {
        using var k = Registry.CurrentUser.CreateSubKey(path, true);
        k.SetValue(name, data, kind);
    }

    private static void Delete(string path, string name)
    {
        using var k = Registry.CurrentUser.OpenSubKey(path, true);
        k?.DeleteValue(name, false);
    }

    /// <summary>Every value and its kind, as one text to compare.</summary>
    private static string Dump()
    {
        static string Show((RegistryValueKind Kind, object Data)? v) => v is not { } x ? "absent" : x.Kind + ":" + x.Data switch
        {
            byte[] b => Convert.ToHexString(b),
            string[] m => string.Join("|", m),
            var other => other.ToString(),
        };
        static string Tree(Node? n) => n == null ? "absent" : "{"
            + string.Concat(n.Values.Select(v => $"'{v.Key}'={Show(v.Value)};"))
            + string.Concat(n.Keys.Select(k => k.Key + Tree(k.Value))) + "}";
        return string.Join("\n", Values.Select(v => $"{v.Name} {Show(Read(v.Key, v.Name))}")
            .Concat(Trees.Select(t => $"{t[Classes.Length..]} {Tree(Read(t))}")));
    }
}

using EzShell.StartMenu;

namespace EzShell.Tests;

public static class LaunchAndPowerTests
{
    // Offsets in Windows' SYSTEM_POWER_CAPABILITIES.
    private const int S1 = 3, S3 = 5, S4 = 6, S5 = 7, HiberFile = 8, Hiberboot = 18, ModernStandby = 20, HiberFileType = 22;

    private static PowerSupport Support(params int[] set)
    {
        var caps = new byte[PowerSupport.CapabilitiesSize];
        foreach (int offset in set) caps[offset] = 1;
        return PowerSupport.From(caps);
    }

    [Test]
    public static void Sleep_and_hibernate_follow_what_Windows_reports()
    {
        Check.Equal(new PowerSupport(Sleep: true, Hibernate: true, ModernStandby: false), Support(S3, S4, S5, HiberFile), "classic PC");
        Check.Equal(new PowerSupport(Sleep: true, Hibernate: false, ModernStandby: false), Support(S1, S5), "old standby only");
        Check.Equal(new PowerSupport(Sleep: true, Hibernate: true, ModernStandby: true), Support(S4, S5, HiberFile, ModernStandby), "Modern Standby");
        Check.Equal(new PowerSupport(Sleep: true, Hibernate: false, ModernStandby: false), Support(S3, S4, S5), "hibernation switched off");
        Check.Equal(new PowerSupport(Sleep: true, Hibernate: false, ModernStandby: false), Support(S3, S4, HiberFile, HiberFileType), "file only for Fast Startup");
        Check.Equal(new PowerSupport(Sleep: true, Hibernate: false, ModernStandby: false), Support(S3, ModernStandby), "S3 switched on in the firmware: use it");
        Check.Equal(new PowerSupport(Sleep: false, Hibernate: false, ModernStandby: false), Support(S5), "server");
        Check.Equal(true, Support(S3, S4, HiberFile, Hiberboot).FastStartup, "Fast Startup");
    }

    [Test]
    public static void The_power_button_never_offers_what_the_PC_cannot_do()
    {
        var none = Support(S5);
        Check.List([PowerItem.Sleep, PowerItem.Hibernate], PowerActions.MenuOrder.Where(i => !none.Offers(i)), "left out");
        Check.Equal(PowerItem.ShutDown, none.ButtonItem(PowerItem.Sleep));
        Check.Equal(PowerItem.ShutDown, none.ButtonItem(PowerItem.Hibernate));
        Check.Equal(PowerItem.Restart, none.ButtonItem(PowerItem.Restart));
        Check.Equal(PowerItem.Sleep, Support(S3).ButtonItem(PowerItem.Sleep));
    }

    [Test]
    public static void The_log_never_gets_the_rest_of_a_link()
    {
        foreach (var (target, logged) in new[]
                 {
                     ("search-ms:query=my%20secret", "search-ms:"), ("https://x.example/?token=1", "https:"), ("ms-settings:", "ms-settings:"),
                     (@"C:\a\b.lnk", @"C:\a\b.lnk"), (@"\\srv\s\a.lnk", @"\\srv\s\a.lnk"), ("cmd.exe", "cmd.exe"),
                     (@"shell:AppsFolder\X!App", @"shell:AppsFolder\X!App"),
                 })
            Check.Equal(logged, Launcher.LogName(target), target);
    }

    private static Dictionary<string, string> Vars(params (string Name, string Value)[] vars) =>
        vars.ToDictionary(v => v.Name, v => v.Value, StringComparer.OrdinalIgnoreCase);

    [Test]
    public static void The_users_variables_replace_the_machines_and_PATH_is_joined()
    {
        var merged = ShellEnvironment.Merge(
            machine: Vars(("Path", @"%SystemRoot%\system32;%JAVA_HOME%\bin;"), ("JAVA_HOME", @"%ProgramFiles%\Java"), ("USERNAME", "SYSTEM"), ("TEMP", @"%SystemRoot%\TEMP")),
            user: Vars(("PATH", @"%USERPROFILE%\bin"), ("TEMP", @"%USERPROFILE%\Temp")),
            process: Vars(("SystemRoot", @"C:\Windows"), ("ProgramFiles", @"C:\Program Files"), ("USERPROFILE", @"C:\Users\a")));
        Check.Equal(@"C:\Windows\system32;C:\Program Files\Java\bin;C:\Users\a\bin", merged["PATH"]);
        Check.Equal(@"C:\Users\a\Temp", merged["TEMP"]);
        Check.True(!merged.ContainsKey("USERNAME"), "USERNAME is Windows' business");
    }

    [Test]
    public static void Odd_variables_are_kept_and_never_loop()
    {
        Check.Equal(@"C:\p;C:\x", ShellEnvironment.Merge(Vars(), Vars(("Path", @"%Path%;C:\x")), Vars(("Path", @"C:\p")))["Path"], "refers to itself");
        var merged = ShellEnvironment.Merge(Vars(("A", "%B%"), ("B", "%A%"), ("C", "100% %nope% 5%")), Vars(), Vars());
        Check.Equal("100% %nope% 5%", merged["C"], "text with %");
        Check.True(merged.ContainsKey("A") && merged.ContainsKey("B"), "two that refer to each other");
    }

    [Test]
    public static void Only_variables_whose_definition_changed_are_touched()
    {
        var before = Vars(("same", "1"), ("changed", "2"), ("removed", "3"));
        var after = Vars(("SAME", "1"), ("changed", "9"), ("added", "4"));
        Check.List([("changed", "9"), ("added", "4"), ("removed", null)], ShellEnvironment.Changes(before, after));
        Check.List([], ShellEnvironment.Changes(before, before));
    }
}

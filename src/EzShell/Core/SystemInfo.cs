using Microsoft.Win32;

namespace EzShell.Core;

/// <summary>Windows version details for the log, so reports can be matched to 23H2 / 24H2 behaviour.</summary>
public static class SystemInfo
{
    /// <summary>Windows 11 24H2 (build 26100) and later ignore the value behind the classic Alt+Tab.</summary>
    public static bool HasClassicAltTab => Environment.OSVersion.Version.Build < 26100;

    /// <param name="translate">For the screen. The log and the diagnostic info stay English.</param>
    public static string Describe(bool translate = false)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            string product = key?.GetValue("ProductName") as string ?? "Windows";
            // ProductName still says "Windows 10" on Windows 11; the build number tells them apart.
            string display = key?.GetValue("DisplayVersion") as string ?? "?";
            string build = key?.GetValue("CurrentBuildNumber") as string ?? Environment.OSVersion.Version.Build.ToString();
            object? ubr = key?.GetValue("UBR");
            if (int.TryParse(build, out int b) && b >= 22000) product = product.Replace("Windows 10", "Windows 11");
            return $"{product} {display} (build {build}.{ubr ?? 0}), {(Environment.Is64BitOperatingSystem ? "x64" : "x86")}, " +
                   (translate ? L.F("scale {0}%", GetScalePercent()) : $"scale {GetScalePercent()}%");
        }
        catch (Exception ex)
        {
            return $"{Environment.OSVersion} ({ex.GetType().Name})";
        }
    }

    private static int GetScalePercent()
    {
        try { return (int)Math.Round(System.Windows.SystemParameters.PrimaryScreenHeight > 0
                ? 100 * System.Windows.Forms.Screen.PrimaryScreen!.Bounds.Height / System.Windows.SystemParameters.PrimaryScreenHeight
                : 100); }
        catch { return 100; }
    }
}

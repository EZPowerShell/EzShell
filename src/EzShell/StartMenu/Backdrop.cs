using System.Runtime.InteropServices;

namespace EzShell.StartMenu;

/// <summary>
/// Blur-behind for the borderless menu window via the (undocumented but long-stable) accent policy of
/// SetWindowCompositionAttribute. The documented DWMWA_SYSTEMBACKDROP_TYPE backdrop is only drawn for
/// windows with a DWM frame; on our WS_POPUP window it stays invisible, so the menu looked solid.
/// The accent policy works on popups (Windows 10 1803+ and 11), keeps the DWM rounded corners and costs
/// nothing in WPF (no AllowsTransparency/software rendering).
/// </summary>
internal static class Backdrop
{
    private const int WCA_ACCENT_POLICY = 19;
    private const int ACCENT_DISABLED = 0;
    private const int ACCENT_ENABLE_BLURBEHIND = 3;
    private const int ACCENT_ENABLE_ACRYLICBLURBEHIND = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct AccentPolicy
    {
        public int AccentState;
        public int AccentFlags;
        public uint GradientColor; // AABBGGRR
        public int AnimationId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowCompositionAttributeData
    {
        public int Attribute;
        public IntPtr Data;
        public int SizeOfData;
    }

    [DllImport("user32.dll")]
    private static extern bool SetWindowCompositionAttribute(IntPtr hwnd, ref WindowCompositionAttributeData data);

    /// <summary>Acrylic (blurred) backdrop; falls back to plain blur where acrylic isn't supported.</summary>
    public static bool EnableAcrylic(IntPtr hwnd, bool dark)
    {
        // A near-transparent tint: the WPF columns paint the real tint on top. Alpha 0 renders as opaque
        // black on some builds, so keep it at least 1.
        uint tint = dark ? 0x10202020u : 0x10F3F3F3u;
        bool acrylic = Environment.OSVersion.Version.Build >= 17134;
        return Set(hwnd, acrylic ? ACCENT_ENABLE_ACRYLICBLURBEHIND : ACCENT_ENABLE_BLURBEHIND, tint)
            || (acrylic && Set(hwnd, ACCENT_ENABLE_BLURBEHIND, tint));
    }

    public static void Disable(IntPtr hwnd) => Set(hwnd, ACCENT_DISABLED, 0);

    private static bool Set(IntPtr hwnd, int state, uint tint)
    {
        var accent = new AccentPolicy { AccentState = state, GradientColor = tint };
        int size = Marshal.SizeOf<AccentPolicy>();
        IntPtr p = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(accent, p, false);
            var data = new WindowCompositionAttributeData { Attribute = WCA_ACCENT_POLICY, Data = p, SizeOfData = size };
            return SetWindowCompositionAttribute(hwnd, ref data);
        }
        catch
        {
            return false;
        }
        finally
        {
            Marshal.FreeHGlobal(p);
        }
    }
}

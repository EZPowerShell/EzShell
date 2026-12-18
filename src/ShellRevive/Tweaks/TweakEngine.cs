using ShellRevive.Core;

namespace ShellRevive.Tweaks;

// STUB: replaced by the tweaks implementation.
public static class TweakEngine
{
    public static void CaptureCurrentState(AppSettings settings) { }
    public static void ApplyAll(AppSettings settings, bool restartExplorerIfNeeded) { }
    public static void RestoreAll() { }
}

public static class ExplorerRestart
{
    public static void Restart() { }
}

public sealed class TaskbarStyler : IDisposable
{
    public TaskbarStyler(AppSettings settings) { }
    public void Start() { }
    public void Dispose() { }
}

using System.Runtime;
using System.Runtime.InteropServices;

namespace EzShell.Core;

/// <summary>
/// Gives memory back to Windows after activity, with zero idle wake-ups: a single one-shot timer is armed
/// by <see cref="NotifyActivity"/> (startup, settings opened/closed/saved) and fires once, after which
/// nothing is scheduled until the next activity. At most one trim per <see cref="MinGap"/>.
/// </summary>
public sealed class MemoryTrimmer : IDisposable
{
    private static readonly TimeSpan Delay = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan MinGap = TimeSpan.FromMinutes(3);

    private readonly object _gate = new();
    private readonly Func<bool> _enabled;
    private readonly Func<bool> _busy;
    private Timer? _timer;
    private long _lastTrimTicks = -MinGap.Ticks;
    private bool _disposed;

    /// <param name="enabled">Reads GeneralSettings.TrimMemoryWhenIdle.</param>
    /// <param name="busy">True while something is open that shouldn't be trimmed (settings window, classic Start menu).</param>
    public MemoryTrimmer(Func<bool> enabled, Func<bool> busy)
    {
        _enabled = enabled;
        _busy = busy;
    }

    /// <summary>Schedules a trim shortly after the last activity (or cancels it when the feature is off). Any thread.</summary>
    public void NotifyActivity()
    {
        lock (_gate)
        {
            if (_disposed) return;
            if (!_enabled())
            {
                _timer?.Dispose();
                _timer = null;
                return;
            }
            long sinceLast = DateTime.UtcNow.Ticks - _lastTrimTicks;
            var due = Delay;
            if (sinceLast < MinGap.Ticks) due = TimeSpan.FromTicks(Math.Max(Delay.Ticks, MinGap.Ticks - sinceLast));
            if (_timer == null) _timer = new Timer(OnTimer, null, due, Timeout.InfiniteTimeSpan);
            else _timer.Change(due, Timeout.InfiniteTimeSpan);
        }
    }

    private void OnTimer(object? _)
    {
        try
        {
            lock (_gate)
            {
                if (_disposed || !_enabled()) return;
                if (_busy()) return; // re-armed by NotifyActivity when the settings window / Start menu closes
                _lastTrimTicks = DateTime.UtcNow.Ticks;
            }
            long before = PrivateBytes();
            Trim();
            Log.Info($"Memory trimmed: private bytes {before / 1048576} -> {PrivateBytes() / 1048576} MB, GC heap {GC.GetTotalMemory(false) / 1048576} MB");
        }
        catch (Exception ex) { Log.Warn("Memory trim failed: " + ex.Message); }
    }

    /// <summary>
    /// Releases committed memory:
    /// 1. A full collection, then finalizers: dropped icons (WIC bitmaps), released menu/settings visuals, COM
    ///    wrappers and GDI handles free their native memory only when their finalizers/SafeHandles run.
    /// 2. An aggressive, blocking, compacting full collection: collects what the finalizers released and makes
    ///    the GC decommit its free regions and shrink gen0 back to its minimum, instead of keeping them for
    ///    reuse. (The old Optimized + non-blocking call was allowed to skip the collection entirely.)
    /// 3. Compact the process heap, where WPF's and the runtime's native code allocate, so large free blocks are
    ///    decommitted. Only that one: other heaps belong to Windows components or drivers loaded into this process,
    ///    which may use them without the lock HeapCompact takes, or destroy them meanwhile.
    /// The working set is deliberately not emptied: that frees nothing, and paging the hook code back in can take
    /// longer than Windows waits for a hook, so the first Win key after a while opened the Windows Start menu.
    /// Runs on a thread-pool thread while nothing is open, so the pause (tens of ms) is not noticed.
    /// </summary>
    private static void Trim()
    {
        GC.Collect(2, GCCollectionMode.Forced, blocking: true);
        GC.WaitForPendingFinalizers();
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        HeapCompact(GetProcessHeap(), 0);
    }

    private static long PrivateBytes()
    {
        try
        {
            using var p = System.Diagnostics.Process.GetCurrentProcess();
            return p.PrivateMemorySize64;
        }
        catch { return 0; }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _timer?.Dispose();
            _timer = null;
        }
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetProcessHeap();

    [DllImport("kernel32.dll")]
    private static extern UIntPtr HeapCompact(IntPtr heap, uint flags);
}

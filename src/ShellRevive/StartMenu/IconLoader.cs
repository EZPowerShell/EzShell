using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ShellRevive.Core;
using static ShellRevive.StartMenu.Native;

namespace ShellRevive.StartMenu;

/// <summary>
/// Loads shell icons (files, folders, "shell:AppsFolder\AUMID") on a background STA thread via
/// IShellItemImageFactory and caches them as frozen bitmaps.
/// </summary>
internal sealed class IconLoader : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly ConcurrentDictionary<string, ImageSource?> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly BlockingCollection<(string path, int px, Action<ImageSource?> done)> _queue = new();
    private readonly Thread _thread;
    private int _errors;
    /// <summary>Failed loads and when to retry them (the file may appear later, e.g. mid-install).</summary>
    private readonly ConcurrentDictionary<string, long> _failed = new(StringComparer.OrdinalIgnoreCase);
    private const long RetryAfterMs = 60_000;

    public IconLoader(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _thread = new Thread(Worker) { IsBackground = true, Name = "ShellRevive icons", Priority = ThreadPriority.BelowNormal };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    private double _scale = 1.0;

    /// <summary>
    /// Physical pixels per logical pixel for new requests: the DPI scale of the monitor the menu is on
    /// (set by the menu window). Icons are cached per (path, pixel size), so switching back and forth
    /// between monitors does not reload them.
    /// </summary>
    public double Scale
    {
        get => _scale;
        set => _scale = double.IsFinite(value) && value > 0.1 && value < 10 ? value : 1.0;
    }

    /// <summary>Remembers the latest request per Image so a slow, outdated one cannot overwrite it.</summary>
    private static readonly DependencyProperty RequestKeyProperty = DependencyProperty.RegisterAttached(
        "SRIconRequestKey", typeof(string), typeof(IconLoader), new PropertyMetadata(null));

    /// <summary>Sets <paramref name="target"/>.Source to the icon of <paramref name="path"/> when it is ready.</summary>
    public void Request(Image target, string? path, int logicalSize)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        string key = Key(path, PixelSize(logicalSize));
        try { target.SetValue(RequestKeyProperty, key); } catch { }
        Request(path, logicalSize, img =>
        {
            if (target.GetValue(RequestKeyProperty) is string latest && latest != key) return; // superseded
            // A failed load must clear the icon, or a recycled Image keeps the previous item's icon.
            target.Source = img;
        });
    }

    private int PixelSize(int logicalSize) => Math.Clamp((int)Math.Round(logicalSize * _scale), 8, 256);

    /// <summary>Calls <paramref name="done"/> on the UI thread with the icon (or null).</summary>
    public void Request(string path, int logicalSize, Action<ImageSource?> done)
    {
        int px = PixelSize(logicalSize);
        string k = Key(path, px);
        if (_cache.TryGetValue(k, out var cached))
        {
            done(cached);
            return;
        }
        if (_failed.TryGetValue(k, out long retryAt) && Environment.TickCount64 < retryAt)
        {
            done(null);
            return;
        }
        try { _queue.Add((path, px, done)); }
        catch (InvalidOperationException) { /* disposed */ }
    }

    public void Dispose()
    {
        try { _queue.CompleteAdding(); } catch { }
    }

    private static string Key(string path, int px) => px + "|" + path;

    private void Worker()
    {
        try
        {
            foreach (var (path, px, done) in _queue.GetConsumingEnumerable())
            {
                try
                {
                    string key = Key(path, px);
                    if (!_cache.TryGetValue(key, out var img))
                    {
                        img = Load(path, px);
                        if (img != null)
                        {
                            _cache[key] = img;
                            _failed.TryRemove(key, out _);
                        }
                        else _failed[key] = Environment.TickCount64 + RetryAfterMs;
                    }
                    var result = img;
                    _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                    {
                        try { done(result); } catch (Exception ex) { Log.Error("Icon callback failed", ex); }
                    }));
                }
                catch (Exception ex)
                {
                    // One bad request must not kill the icon thread for the rest of the session.
                    Log.Error("Icon request failed", ex);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error("Icon thread stopped", ex);
        }
    }

    private ImageSource? Load(string path, int px)
    {
        object? obj = null;
        IntPtr hbm = IntPtr.Zero;
        try
        {
            Guid iid = typeof(IShellItemImageFactory).GUID;
            int hr = SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out obj);
            if (hr != 0 || obj is not IShellItemImageFactory factory) return null;
            hr = factory.GetImage(new SIZE(px, px), SIIGBF_ICONONLY, out hbm);
            if (hr != 0 || hbm == IntPtr.Zero)
            {
                if (hbm != IntPtr.Zero) { DeleteObject(hbm); hbm = IntPtr.Zero; }
                hr = factory.GetImage(new SIZE(px, px), SIIGBF_RESIZETOFIT, out hbm);
                if (hr != 0 || hbm == IntPtr.Zero) return null;
            }
            return ToBitmapSource(hbm);
        }
        catch (Exception ex)
        {
            if (_errors++ < 20) Log.Warn($"Icon load failed for {path}: {ex.Message}");
            return null;
        }
        finally
        {
            if (hbm != IntPtr.Zero) DeleteObject(hbm);
            if (obj != null && Marshal.IsComObject(obj))
            {
                try { Marshal.ReleaseComObject(obj); } catch { }
            }
        }
    }

    /// <summary>Copies a 32-bit HBITMAP into a frozen premultiplied BGRA bitmap (top-down).</summary>
    private static BitmapSource? ToBitmapSource(IntPtr hbm)
    {
        if (GetObject(hbm, Marshal.SizeOf<BITMAP>(), out BITMAP bm) == 0) return null;
        int w = bm.bmWidth, h = Math.Abs(bm.bmHeight);
        if (w <= 0 || h <= 0 || w > 1024 || h > 1024) return null;

        var bmi = new BITMAPINFO
        {
            bmiHeader = new BITMAPINFOHEADER
            {
                biSize = Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = w,
                biHeight = -h, // top-down
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0, // BI_RGB
            },
        };
        int stride = w * 4;
        var pixels = new byte[stride * h];
        IntPtr hdc = GetDC(IntPtr.Zero);
        if (hdc == IntPtr.Zero) return null;
        try
        {
            if (GetDIBits(hdc, hbm, 0, (uint)h, pixels, ref bmi, 0) == 0) return null;
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, hdc);
        }

        // Bitmaps without an alpha channel come back fully transparent: make them opaque.
        bool anyAlpha = false;
        for (int i = 3; i < pixels.Length; i += 4)
            if (pixels[i] != 0) { anyAlpha = true; break; }
        if (!anyAlpha)
            for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;

        var src = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, pixels, stride);
        src.Freeze();
        return src;
    }
}

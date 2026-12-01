using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ProcessResourceMonitor.ViewModels;

namespace ProcessResourceMonitor.Services;

/// <summary>
/// 按可执行文件路径提取并缓存文件图标（SHGetFileInfo）。
/// 返回的 BitmapSource 已 Freeze，可跨线程使用；加载走单线程队列，避免启动时并发扫盘。
/// </summary>
public static class ProcessIconProvider
{
    private static readonly ConcurrentDictionary<string, ImageSource?> Cache =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly ConcurrentQueue<(string Path, ProcessRowViewModel Row)> Pending = new();
    private static readonly object PumpGate = new();
    private static bool _pumping;

    public static ImageSource? GetIcon(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath)) return null;
        return Cache.GetOrAdd(executablePath, Load);
    }

    /// <summary>排队异步加载图标，完成后回填到行模型。</summary>
    public static void RequestIcon(string executablePath, ProcessRowViewModel row)
    {
        if (Cache.TryGetValue(executablePath, out var cached))
        {
            if (cached is not null) row.SetIcon(cached);
            return;
        }

        Pending.Enqueue((executablePath, row));
        lock (PumpGate)
        {
            if (_pumping) return;
            _pumping = true;
        }
        _ = Task.Run(Pump);
    }

    private static void Pump()
    {
        while (true)
        {
            lock (PumpGate)
            {
                if (Pending.IsEmpty)
                {
                    _pumping = false;
                    return;
                }
            }

            var batch = new List<(string Path, ProcessRowViewModel Row)>();
            while (batch.Count < 16 && Pending.TryDequeue(out var item))
                batch.Add(item);

            foreach (var (path, row) in batch)
            {
                var icon = GetIcon(path);
                if (icon is null) continue;
                Application.Current?.Dispatcher.BeginInvoke(new Action(() => row.SetIcon(icon)));
            }
        }
    }

    private static ImageSource? Load(string path)
    {
        nint hIcon = 0;
        try
        {
            var info = new ShFileInfo();
            var result = SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf<ShFileInfo>(),
                ShgfiIcon | ShgfiLargeIcon);
            if (result == 0 || info.HIcon == 0) return null;
            hIcon = info.HIcon;

            var source = Imaging.CreateBitmapSourceFromHIcon(
                hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (hIcon != 0)
            {
                try { DestroyIcon(hIcon); } catch { }
            }
        }
    }

    private const uint ShgfiIcon = 0x000000100;
    private const uint ShgfiLargeIcon = 0x000000000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileInfo
    {
        public nint HIcon;
        public int IIcon;
        public uint DwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string SzDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string SzTypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SHGetFileInfo(string pszPath, uint dwFileAttributes,
        ref ShFileInfo psfi, uint cbFileInfo, uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(nint hIcon);
}

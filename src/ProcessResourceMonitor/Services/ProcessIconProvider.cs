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
/// 所有请求进入单线程队列渐进加载；已选中行的请求会被提升到队首优先处理。
/// 返回的 BitmapSource 已 Freeze，可跨线程使用。
/// </summary>
public static class ProcessIconProvider
{
    private static readonly ConcurrentDictionary<string, ImageSource?> Cache =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly object Gate = new();
    private static readonly LinkedList<PendingItem> Pending = new();
    private static bool _pumping;

    private sealed record PendingItem(string? Path, int Pid, ProcessRowViewModel Row);

    public static ImageSource? GetIcon(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath)) return null;
        return Cache.GetOrAdd(executablePath, Load);
    }

    /// <summary>已知 exe 路径时直接入队加载；同一行只入队一次。</summary>
    public static void RequestIcon(string executablePath, ProcessRowViewModel row)
        => Enqueue(new PendingItem(executablePath, row.Pid, row));

    /// <summary>路径未知时入队探测（与图标加载共用串行队列，避免并发扫句柄）。</summary>
    public static void RequestProbe(int pid, ProcessRowViewModel row)
        => Enqueue(new PendingItem(null, pid, row));

    private static void Enqueue(PendingItem item)
    {
        if (item.Path is not null && Cache.TryGetValue(item.Path, out var cached))
        {
            if (cached is not null) item.Row.SetIcon(cached);
            return;
        }

        lock (Gate)
        {
            foreach (var pending in Pending)
            {
                if (ReferenceEquals(pending.Row, item.Row)) return;
            }
            Pending.AddLast(item);
            EnsurePumpLocked();
        }
    }

    /// <summary>把该行的待加载请求提升到队首（用于优先刷新已选中行）。</summary>
    public static void Promote(ProcessRowViewModel row)
    {
        lock (Gate)
        {
            var node = Pending.First;
            while (node is not null && !ReferenceEquals(node.Value.Row, row))
                node = node.Next;
            if (node is null || Pending.First == node) return;

            Pending.Remove(node);
            Pending.AddFirst(node);
            EnsurePumpLocked();
        }
    }

    /// <summary>行被移除时清掉其待加载请求。</summary>
    public static void Forget(ProcessRowViewModel row)
    {
        lock (Gate)
        {
            var node = Pending.First;
            while (node is not null)
            {
                var next = node.Next;
                if (ReferenceEquals(node.Value.Row, row)) Pending.Remove(node);
                node = next;
            }
        }
    }

    private static void EnsurePumpLocked()
    {
        if (_pumping || Pending.Count == 0) return;
        _pumping = true;
        _ = Task.Run(Pump);
    }

    private static void Pump()
    {
        while (true)
        {
            var batch = new List<PendingItem>(16);
            lock (Gate)
            {
                if (Pending.Count == 0)
                {
                    _pumping = false;
                    return;
                }
                while (batch.Count < 16 && Pending.First is not null)
                {
                    batch.Add(Pending.First.Value);
                    Pending.RemoveFirst();
                }
            }

            foreach (var item in batch)
            {
                var path = item.Path;
                if (path is null)
                {
                    try
                    {
                        path = ProcessDetailsProvider.GetExecutablePath(item.Pid);
                    }
                    catch
                    {
                        path = null;
                    }
                    if (string.IsNullOrWhiteSpace(path)) continue;
                }

                var icon = GetIcon(path);
                if (icon is null) continue;
                var row = item.Row;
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

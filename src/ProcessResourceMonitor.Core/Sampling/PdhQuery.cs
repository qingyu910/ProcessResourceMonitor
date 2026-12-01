using System.Runtime.InteropServices;

namespace ProcessResourceMonitor.Core.Sampling;

/// <summary>
/// PDH（性能数据助手）最小封装。使用英文计数器名（PdhAddEnglishCounterW），
/// 避免中文系统上计数器名被本地化导致添加失败。
/// </summary>
internal sealed class PdhQuery : IDisposable
{
    private nint _query;

    public nint Handle => _query;

    public static PdhQuery? TryCreate()
    {
        nint h;
        var status = PdhOpenQuery(null, 0, out h);
        if (status != 0 || h == 0) return null;
        var q = new PdhQuery { _query = h };
        return q;
    }

    /// <summary>添加英文计数器，返回计数器句柄；失败返回 0。</summary>
    public nint AddCounter(string path)
    {
        nint counter;
        var status = PdhAddEnglishCounter(_query, path, 0, out counter);
        return status == 0 ? counter : 0;
    }

    public bool Collect()
        => PdhCollectQueryData(_query) == 0;

    /// <summary>读取原始格式的计数器值（PDH_FMT_DOUBLE=0x00000200）。</summary>
    public double ReadDouble(nint counter)
    {
        var item = new PdhFmtCounterValue();
        var status = PdhGetFormattedCounterValue(counter, PdhFmtDouble | PdhFmtNoScale, 0, ref item);
        if (status != 0 || item.CStatus != 0) return 0;
        return item.DoubleValue;
    }

    /// <summary>读取带实例名的原始值（需先调用 GetFormattedCounterArray）。</summary>
    public bool ReadWildcard(nint counter, out List<(string Name, double Value)> values)
    {
        values = new List<(string, double)>();
        uint bufSize = 0, itemCount = 0;
        var status = PdhGetFormattedCounterArray(counter, PdhFmtDouble | PdhFmtNoScale,
            ref bufSize, ref itemCount, nint.Zero);
        if (status != 0 && status != PdhMoreData) return false;
        if (bufSize == 0 || itemCount == 0) return true;

        var buffer = Marshal.AllocHGlobal((int)bufSize);
        try
        {
            status = PdhGetFormattedCounterArray(counter, PdhFmtDouble | PdhFmtNoScale,
                ref bufSize, ref itemCount, buffer);
            if (status != 0) return false;

            // PDH_FMT_COUNTERVALUE_ITEM_W 等步长数组：
            //   { LPWSTR szName; PDH_FMT_COUNTERVALUE FmtValue; }
            // 64 位下 Marshal.SizeOf 为 24（szName 8 + CStatus 4 + pad 4 + double 8）。
            var stride = Marshal.SizeOf<PdhFmtCounterValueItem>();
            for (uint i = 0; i < itemCount; i++)
            {
                var item = Marshal.PtrToStructure<PdhFmtCounterValueItem>(buffer + (int)(i * (uint)stride));
                if (item.CStatus != 0 || item.SzName == 0) continue;
                var name = Marshal.PtrToStringUni(item.SzName);
                if (string.IsNullOrEmpty(name)) continue;
                values.Add((name, item.DoubleValue));
            }
            return true;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public void Dispose()
    {
        if (_query != 0)
        {
            try { PdhCloseQuery(_query); } catch { }
            _query = 0;
        }
    }

    private const uint PdhFmtDouble = 0x00000200;
    private const uint PdhFmtNoScale = 0x00001000;
    private const int PdhMoreData = unchecked((int)0x800007D2);

    [StructLayout(LayoutKind.Sequential)]
    private struct PdhFmtCounterValue
    {
        public uint CStatus;
        public double DoubleValue;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PdhFmtCounterValueItem
    {
        public nint SzName;
        public uint CStatus;
        public double DoubleValue;
    }

    [DllImport("pdh.dll", SetLastError = true)]
    private static extern int PdhOpenQuery(string? dataSource, nint userData, out nint query);

    [DllImport("pdh.dll", SetLastError = true)]
    private static extern int PdhCloseQuery(nint query);

    [DllImport("pdh.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "PdhAddEnglishCounterW")]
    private static extern int PdhAddEnglishCounter(nint query, string counterPath, nint userData, out nint counter);

    [DllImport("pdh.dll", SetLastError = true)]
    private static extern int PdhCollectQueryData(nint query);

    [DllImport("pdh.dll", SetLastError = true)]
    private static extern int PdhGetFormattedCounterValue(nint counter, uint format, nint type, ref PdhFmtCounterValue value);

    // 必须显式 Wide 版本，否则实例名字节按 ANSI 解释成乱码
    [DllImport("pdh.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "PdhGetFormattedCounterArrayW")]
    private static extern int PdhGetFormattedCounterArray(nint counter, uint format, ref uint bufferSize, ref uint itemCount, nint buffer);
}

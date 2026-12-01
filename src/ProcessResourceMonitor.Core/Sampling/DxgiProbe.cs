using System.Runtime.InteropServices;
using ProcessResourceMonitor.Core.Models;

namespace ProcessResourceMonitor.Core.Sampling;

/// <summary>
/// 通过 DXGI 枚举物理显卡适配器（含 LUID，用于匹配 PDH GPU Engine 实例名）。
/// 手写 COM vtable 调用，不使用 ComImport。
/// </summary>
internal static class DxgiProbe
{
    private static Guid IID_IDXGIFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");

    public static List<GpuInfo> Enumerate()
    {
        var list = new List<GpuInfo>();
        nint factory = 0;
        try
        {
            if (CreateDXGIFactory1(ref IID_IDXGIFactory1, out factory) != 0 || factory == 0)
                return list;

            var enumFn = GetDelegate<EnumAdapters1Fn>(factory, 12);
            var releaseFn = GetDelegate<ReleaseFn>(factory, 2);

            uint index = 0;
            while (true)
            {
                nint adapter = 0;
                var hr = enumFn(factory, index, out adapter);
                if (hr != 0 || adapter == 0) break;

                try
                {
                    var getDesc = GetDelegate<GetDesc1Fn>(adapter, 10);
                    var desc = new AdapterDesc1();
                    if (getDesc(adapter, ref desc) == 0 && (desc.Flags & 2) == 0)
                    {
                        var name = desc.Description ?? "GPU";
                        list.Add(new GpuInfo(
                            (int)index,
                            name.Trim(),
                            desc.Luid.LowPart,
                            desc.Luid.HighPart,
                            desc.DedicatedVideoMemory));
                    }
                }
                finally
                {
                    if (adapter != 0)
                    {
                        var rel = GetDelegate<ReleaseFn>(adapter, 2);
                        rel(adapter);
                    }
                }
                index++;
            }

            releaseFn(factory);
            factory = 0;
        }
        catch
        {
        }
        finally
        {
            if (factory != 0)
            {
                try { Marshal.Release(factory); } catch { }
            }
        }
        return list;
    }

    private static T GetDelegate<T>(nint instance, int vtableIndex) where T : Delegate
    {
        var vtable = Marshal.ReadIntPtr(instance);
        var fn = Marshal.ReadIntPtr(vtable, vtableIndex * IntPtr.Size);
        return Marshal.GetDelegateForFunctionPointer<T>(fn);
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int EnumAdapters1Fn(nint self, uint index, out nint adapter);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int GetDesc1Fn(nint self, ref AdapterDesc1 desc);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int ReleaseFn(nint self);

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct AdapterDesc1
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Description;
        public uint VendorId;
        public uint DeviceId;
        public uint SubSysId;
        public uint Revision;
        public ulong DedicatedVideoMemory;
        public ulong DedicatedSystemMemory;
        public ulong SharedSystemMemory;
        public Luid Luid;
        public uint Flags;
    }

    [DllImport("dxgi.dll", SetLastError = true)]
    private static extern int CreateDXGIFactory1(ref Guid riid, out nint factory);
}

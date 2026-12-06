using System.Runtime.InteropServices;

namespace Composer.Desktop;

// DirectML's device index follows DXGI adapter enumeration, not WebView2's GPU preference.
internal static class PreferredGpu
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct AdapterDesc
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint VendorId, DeviceId, SubSysId, Revision;
        public UIntPtr DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public uint LuidLow;
        public int LuidHigh;
        public uint Flags;
    }

    [DllImport("dxgi.dll", ExactSpelling = true)]
    private static extern int CreateDXGIFactory1(ref Guid iid, out IntPtr factory);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int EnumAdapters1(IntPtr self, uint index, out IntPtr adapter);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetDesc1(IntPtr self, out AdapterDesc desc);

    private static T Method<T>(IntPtr instance, int index) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), index * IntPtr.Size));

    [StructLayout(LayoutKind.Sequential)]
    internal struct VideoMemory
    {
        public ulong Budget, Usage, AvailableForReservation, CurrentReservation;
    }
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int QueryVideoMemoryInfo(IntPtr self, uint nodeIndex, int segmentGroup, out VideoMemory info);

    public static VideoMemory? Memory(int index)
    {
        IntPtr factory = IntPtr.Zero, adapter = IntPtr.Zero, adapter3 = IntPtr.Zero;
        try
        {
            var iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
            if (CreateDXGIFactory1(ref iid, out factory) < 0 || factory == IntPtr.Zero) return null;
            if (Method<EnumAdapters1>(factory, 12)(factory, (uint)index, out adapter) < 0 || adapter == IntPtr.Zero) return null;
            var iid3 = new Guid("645967a4-1392-4310-a798-8053ce3e93fd");
            if (Marshal.QueryInterface(adapter, ref iid3, out adapter3) < 0 || adapter3 == IntPtr.Zero) return null;
            return Method<QueryVideoMemoryInfo>(adapter3, 14)(adapter3, 0, 0, out var memory) >= 0 ? memory : null;
        }
        catch { return null; }
        finally
        {
            if (adapter3 != IntPtr.Zero) Marshal.Release(adapter3);
            if (adapter != IntPtr.Zero) Marshal.Release(adapter);
            if (factory != IntPtr.Zero) Marshal.Release(factory);
        }
    }

    public static int Select()
    {
        IntPtr factory = IntPtr.Zero;
        try
        {
            var iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
            if (CreateDXGIFactory1(ref iid, out factory) < 0 || factory == IntPtr.Zero) return 0;
            var enumerate = Method<EnumAdapters1>(factory, 12);
            ulong bestMemory = 0;
            int best = -1;
            string? name = null;
            for (uint i = 0; i < 64; i++)
            {
                if (enumerate(factory, i, out var adapter) < 0 || adapter == IntPtr.Zero) break;
                try
                {
                    if (Method<GetDesc1>(adapter, 10)(adapter, out var desc) < 0 || (desc.Flags & 2) != 0) continue;
                    var memory = desc.DedicatedVideoMemory.ToUInt64();
                    if (best < 0 || memory > bestMemory)
                    {
                        best = (int)i;
                        bestMemory = memory;
                        name = desc.Description;
                    }
                }
                finally { Marshal.Release(adapter); }
            }
            System.Diagnostics.Trace.TraceInformation("Native DirectML adapter: {0}", name ?? "default");
            return Math.Max(0, best);
        }
        catch (Exception error)
        {
            System.Diagnostics.Trace.TraceWarning("DXGI adapter selection failed: {0}", error.Message);
            return 0;
        }
        finally { if (factory != IntPtr.Zero) Marshal.Release(factory); }
    }
}

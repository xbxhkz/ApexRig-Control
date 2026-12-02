using System.Runtime.InteropServices;

namespace ApexRig.Windows.Native;

internal static partial class PerfNative
{
    [StructLayout(LayoutKind.Sequential)]
    public struct PERFORMANCE_INFORMATION
    {
        public uint cb;
        public nuint CommitTotal, CommitLimit, CommitPeak, PhysicalTotal, PhysicalAvailable, SystemCache,
            KernelTotal, KernelPaged, KernelNonpaged, PageSize;
        public uint HandleCount, ProcessCount, ThreadCount;
    }

    [LibraryImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetPerformanceInfo(out PERFORMANCE_INFORMATION info, uint size);

    /// <summary>Resolutions are in 100-ns units.</summary>
    [LibraryImport("ntdll.dll")]
    public static partial int NtQueryTimerResolution(out uint maximumResolution, out uint minimumResolution, out uint currentResolution);
}

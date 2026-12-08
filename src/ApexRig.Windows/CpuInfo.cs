using System.Runtime.InteropServices;
using ApexRig.Core.Cpu;
using ApexRig.Core.Platform;
using Microsoft.Win32;

namespace ApexRig.Windows;

/// <summary>Reads this PC's CPU once: vendor, name and microcode from the registry, hybrid cores from the kernel.</summary>
public sealed partial class CpuInfo : ICpuInfo
{
    private const string DefaultKey = @"HARDWARE\DESCRIPTION\System\CentralProcessor\0";
    private const string VcacheService = @"SYSTEM\CurrentControlSet\Services\amd3dvcache";

    /// <summary>The one read every <see cref="LiveConditions"/> shares (the CPU doesn't change while the app runs).</summary>
    public static CpuInfo Shared { get; } = new();

    private readonly Lazy<CpuFacts> _facts;

    public CpuInfo() : this(DefaultKey) { }

    /// <param name="processorKey">HKLM key to read; tests point it at a key that doesn't exist.</param>
    internal CpuInfo(string processorKey) => _facts = new Lazy<CpuFacts>(() => Read(processorKey));

    public CpuFacts Facts => _facts.Value;

    private static CpuFacts Read(string processorKey)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(processorKey);
            if (key is null) return CpuFacts.Unknown;
            var vendor = CpuModel.VendorFrom(key.GetValue("VendorIdentifier") as string);
            if (vendor == CpuVendor.Unknown) return CpuFacts.Unknown;
            var name = (key.GetValue("ProcessorNameString") as string)?.Trim() ?? "";
            var microcode = CpuModel.MicrocodeFrom(key.GetValue("Update Revision") as byte[]);
            bool? vcache = null;
            if (vendor == CpuVendor.Amd)
            {
                using var svc = Registry.LocalMachine.OpenSubKey(VcacheService);
                vcache = VcacheDriverInstalled(svc);
            }
            return new CpuFacts(vendor, name, microcode, IsHybrid(), vcache);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return CpuFacts.Unknown;
        }
    }

    /// <summary>
    /// A real driver service has an ImagePath. The key alone isn't enough: writing the X3D tweak's DefaultType creates
    /// <c>amd3dvcache\Preferences</c>, which would otherwise read as "driver installed" forever.
    /// </summary>
    internal static bool VcacheDriverInstalled(RegistryKey? service) =>
        service?.GetValue("ImagePath") is string path && !string.IsNullOrWhiteSpace(path);

    /// <summary>More than one core efficiency class (performance + efficiency cores). False when it can't be read.</summary>
    private static bool IsHybrid()
    {
        uint length = 0;
        GetLogicalProcessorInformationEx(RelationProcessorCore, 0, ref length);
        if (length == 0) return false;
        var buffer = Marshal.AllocHGlobal((int)length);
        try
        {
            if (!GetLogicalProcessorInformationEx(RelationProcessorCore, buffer, ref length)) return false;
            var classes = new HashSet<byte>();
            for (var offset = 0; offset + 10 <= length;)
            {
                // SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX: Relationship (4), Size (4), then PROCESSOR_RELATIONSHIP:
                // Flags (1), EfficiencyClass (1), ...
                var size = Marshal.ReadInt32(buffer, offset + 4);
                if (size <= 0) break;
                classes.Add(Marshal.ReadByte(buffer, offset + 9));
                offset += size;
            }
            return classes.Count > 1;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    private const int RelationProcessorCore = 0;

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetLogicalProcessorInformationEx(int relationship, nint buffer, ref uint length);
}

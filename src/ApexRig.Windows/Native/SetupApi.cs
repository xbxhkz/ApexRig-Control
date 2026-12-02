using System.Runtime.InteropServices;

namespace ApexRig.Windows.Native;

/// <summary>setupapi.dll device enumeration (read-only).</summary>
internal static partial class SetupApi
{
    public const uint DIGCF_PRESENT = 0x2;
    public const uint DIGCF_ALLCLASSES = 0x4;

    public const uint SPDRP_DEVICEDESC = 0x0;
    public const uint SPDRP_COMPATIBLEIDS = 0x2;
    public const uint SPDRP_FRIENDLYNAME = 0xC;
    public const uint SPDRP_LOCATION_INFORMATION = 0xD;

    public static readonly nint InvalidHandle = -1;

    [StructLayout(LayoutKind.Sequential)]
    public struct SP_DEVINFO_DATA
    {
        public uint cbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public nint Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DEVPROPKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    /// <summary>DEVPKEY_PciDevice_* property set.</summary>
    public static readonly Guid PciDeviceProps = Guid.Parse("3ab22e31-8264-4b4e-9af5-a8d2d8e33e62");
    public const uint PID_InterruptSupport = 14;
    public const uint PID_InterruptMessageMaximum = 15;

    [LibraryImport("setupapi.dll", EntryPoint = "SetupDiGetClassDevsW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    public static partial nint SetupDiGetClassDevs(nint classGuid, string? enumerator, nint hwndParent, uint flags);

    [LibraryImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetupDiEnumDeviceInfo(nint set, uint index, ref SP_DEVINFO_DATA data);

    [LibraryImport("setupapi.dll", EntryPoint = "SetupDiGetDeviceInstanceIdW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetupDiGetDeviceInstanceId(nint set, ref SP_DEVINFO_DATA data, Span<char> buffer, uint size, out uint required);

    [LibraryImport("setupapi.dll", EntryPoint = "SetupDiGetDeviceRegistryPropertyW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetupDiGetDeviceRegistryProperty(nint set, ref SP_DEVINFO_DATA data, uint property,
        out uint regType, Span<byte> buffer, uint size, out uint required);

    [LibraryImport("setupapi.dll", EntryPoint = "SetupDiGetDevicePropertyW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetupDiGetDeviceProperty(nint set, ref SP_DEVINFO_DATA data, in DEVPROPKEY key,
        out uint propType, Span<byte> buffer, uint size, out uint required, uint flags);

    [LibraryImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetupDiDestroyDeviceInfoList(nint set);
}

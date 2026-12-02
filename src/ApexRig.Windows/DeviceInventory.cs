using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using ApexRig.Core.Platform;
using static ApexRig.Windows.Native.SetupApi;

namespace ApexRig.Windows;

/// <summary>Present PCI devices and their interrupt capabilities, read through SetupAPI. Read-only.</summary>
public sealed partial class DeviceInventory : IDeviceInventory
{
    [GeneratedRegex(@"PCI\\CC_([0-9A-F]{4})", RegexOptions.IgnoreCase)]
    private static partial Regex ClassCode();

    public IReadOnlyList<PciDevice> PresentPciDevices()
    {
        var set = SetupDiGetClassDevs(0, "PCI", 0, DIGCF_PRESENT | DIGCF_ALLCLASSES);
        if (set == InvalidHandle) throw new Win32Exception(Marshal.GetLastPInvokeError());
        try
        {
            var result = new List<PciDevice>();
            var data = new SP_DEVINFO_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVINFO_DATA>() };
            for (uint i = 0; SetupDiEnumDeviceInfo(set, i, ref data); i++)
            {
                try
                {
                    if (Read(set, ref data) is { } d) result.Add(d);
                }
                catch (Exception ex) when (ex is Win32Exception or ArgumentException or FormatException)
                {
                    // One unreadable device never fails the list.
                }
            }
            return result;
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
    }

    private static PciDevice? Read(nint set, ref SP_DEVINFO_DATA data)
    {
        Span<char> idBuf = stackalloc char[512];
        if (!SetupDiGetDeviceInstanceId(set, ref data, idBuf, (uint)idBuf.Length, out var idLen)) return null;
        var id = new string(idBuf[..(int)Math.Max(0, idLen - 1)]);

        var name = RegString(set, ref data, SPDRP_FRIENDLYNAME) ?? RegString(set, ref data, SPDRP_DEVICEDESC) ?? id;
        var location = RegString(set, ref data, SPDRP_LOCATION_INFORMATION);

        int? classCode = null;
        foreach (var compat in RegMultiString(set, ref data, SPDRP_COMPATIBLEIDS))
        {
            var m = ClassCode().Match(compat);
            if (m.Success) { classCode = int.Parse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture); break; }
        }

        var support = DevPropUInt(set, ref data, PID_InterruptSupport) is { } s ? (InterruptSupport)(s & 0x7) : InterruptSupport.None;
        var max = DevPropUInt(set, ref data, PID_InterruptMessageMaximum) is { } mx ? (int?)mx : null;

        return new PciDevice(id, name, data.ClassGuid, classCode, support, max, location);
    }

    private static byte[]? RegBytes(nint set, ref SP_DEVINFO_DATA data, uint property)
    {
        SetupDiGetDeviceRegistryProperty(set, ref data, property, out _, [], 0, out var required);
        if (required == 0 || required > 64 * 1024) return null;
        var buf = new byte[required];
        return SetupDiGetDeviceRegistryProperty(set, ref data, property, out _, buf, required, out _) ? buf : null;
    }

    private static string? RegString(nint set, ref SP_DEVINFO_DATA data, uint property) =>
        RegBytes(set, ref data, property) is { } b && Encoding.Unicode.GetString(b).TrimEnd('\0') is { Length: > 0 } s ? s : null;

    private static IEnumerable<string> RegMultiString(nint set, ref SP_DEVINFO_DATA data, uint property) =>
        RegBytes(set, ref data, property) is { } b
            ? Encoding.Unicode.GetString(b).Split('\0', StringSplitOptions.RemoveEmptyEntries)
            : [];

    private static uint? DevPropUInt(nint set, ref SP_DEVINFO_DATA data, uint pid)
    {
        var key = new DEVPROPKEY { fmtid = PciDeviceProps, pid = pid };
        Span<byte> buf = stackalloc byte[4];
        return SetupDiGetDeviceProperty(set, ref data, key, out _, buf, 4, out var required, 0) && required == 4
            ? BitConverter.ToUInt32(buf)
            : null;
    }
}

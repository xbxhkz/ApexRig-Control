using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using ApexRig.Core.Platform;
using static ApexRig.Windows.Native.PowrProf;

namespace ApexRig.Windows;

/// <summary>Power plans through powrprof.dll. Writes to the active plan are re-applied immediately.</summary>
public sealed class PowerAccess : IPowerAccess
{
    public IReadOnlyList<PowerScheme> Schemes()
    {
        var active = ActiveScheme();
        var result = new List<PowerScheme>();
        Span<byte> buffer = stackalloc byte[16];
        for (uint i = 0; ; i++)
        {
            uint size = 16;
            var rc = PowerEnumerate(0, 0, 0, ACCESS_SCHEME, i, buffer, ref size);
            if (rc == ERROR_NO_MORE_ITEMS) break;
            if (rc != 0) throw new Win32Exception((int)rc);
            var id = new Guid(buffer);
            result.Add(new PowerScheme(id, FriendlyName(id), id == active));
        }
        return result;
    }

    public Guid ActiveScheme()
    {
        Check(PowerGetActiveScheme(0, out var ptr));
        try { return Marshal.PtrToStructure<Guid>(ptr); }
        finally { LocalFree(ptr); }
    }

    public (uint Ac, uint Dc)? Read(Guid scheme, Guid subgroup, Guid setting)
    {
        if (PowerReadACValueIndex(0, scheme, subgroup, setting, out var ac) != 0) return null;
        if (PowerReadDCValueIndex(0, scheme, subgroup, setting, out var dc) != 0) return null;
        return (ac, dc);
    }

    public void Write(Guid scheme, Guid subgroup, Guid setting, uint ac, uint dc)
    {
        Check(PowerWriteACValueIndex(0, scheme, subgroup, setting, ac));
        Check(PowerWriteDCValueIndex(0, scheme, subgroup, setting, dc));
        if (scheme == ActiveScheme()) Check(PowerSetActiveScheme(0, scheme)); // re-apply so the change takes effect now
    }

    public PowerValueRange? Range(Guid subgroup, Guid setting)
    {
        Span<byte> buffer = stackalloc byte[512];
        // Numeric settings have a min/max; for them PowerReadPossibleFriendlyName reports success on any index,
        // so the range must be checked first.
        if (PowerReadValueMin(0, subgroup, setting, out var min) == 0)
        {
            PowerReadValueMax(0, subgroup, setting, out var max);
            PowerReadValueIncrement(0, subgroup, setting, out var inc);
            uint unitSize = (uint)buffer.Length;
            var unit = PowerReadValueUnitsSpecifier(0, subgroup, setting, buffer, ref unitSize) == 0 ? Utf16(buffer[..(int)unitSize]) : "";
            return new PowerValueRange(min, max, inc, unit, []);
        }

        var possible = new List<string>();
        for (uint i = 0; i < 64; i++)
        {
            uint size = (uint)buffer.Length;
            if (PowerReadPossibleFriendlyName(0, subgroup, setting, i, buffer, ref size) != 0) break;
            var name = Utf16(buffer[..(int)size]);
            if (name.Length == 0) break;
            possible.Add(name);
        }
        return possible.Count > 0 ? new PowerValueRange(0, (uint)possible.Count - 1, 1, "", possible) : null;
    }

    public bool? IsHidden(Guid subgroup, Guid setting) =>
        (PowerReadSettingAttributes(subgroup, setting) & ATTRIBUTE_HIDE) != 0;

    public void SetHidden(Guid subgroup, Guid setting, bool hidden)
    {
        var attrs = PowerReadSettingAttributes(subgroup, setting);
        attrs = hidden ? attrs | ATTRIBUTE_HIDE : attrs & ~ATTRIBUTE_HIDE;
        Check(PowerWriteSettingAttributes(subgroup, setting, attrs));
    }

    public Guid Duplicate(Guid source, string newName)
    {
        nint dest = 0;
        Check(PowerDuplicateScheme(0, source, ref dest));
        Guid id;
        try { id = Marshal.PtrToStructure<Guid>(dest); }
        finally { LocalFree(dest); }
        Rename(id, newName);
        return id;
    }

    public void Rename(Guid scheme, string name)
    {
        var bytes = Encoding.Unicode.GetBytes(name + "\0");
        Check(PowerWriteFriendlyName(0, scheme, 0, 0, bytes, (uint)bytes.Length));
    }

    public void Delete(Guid scheme) => Check(PowerDeleteScheme(0, scheme));

    public void Activate(Guid scheme) => Check(PowerSetActiveScheme(0, scheme));

    private static string FriendlyName(Guid scheme)
    {
        uint size = 0;
        PowerReadFriendlyName(0, scheme, 0, 0, [], ref size);
        if (size == 0) return scheme.ToString();
        var buffer = new byte[size];
        return PowerReadFriendlyName(0, scheme, 0, 0, buffer, ref size) == 0 ? Utf16(buffer.AsSpan(0, (int)size)) : scheme.ToString();
    }

    private static string Utf16(ReadOnlySpan<byte> bytes) => Encoding.Unicode.GetString(bytes).TrimEnd('\0');

    private static void Check(uint rc)
    {
        if (rc != 0) throw new Win32Exception((int)rc);
    }
}

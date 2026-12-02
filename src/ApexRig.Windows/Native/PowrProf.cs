using System.Runtime.InteropServices;

namespace ApexRig.Windows.Native;

/// <summary>powrprof.dll. All functions return a Win32 error code (0 = success) unless noted.</summary>
internal static partial class PowrProf
{
    public const uint ACCESS_SCHEME = 16;
    public const uint ATTRIBUTE_HIDE = 1;
    public const uint ERROR_NO_MORE_ITEMS = 259;
    public const uint ERROR_MORE_DATA = 234;

    [LibraryImport("powrprof.dll")]
    public static partial uint PowerEnumerate(nint root, nint scheme, nint subgroup, uint accessFlags, uint index, Span<byte> buffer, ref uint size);

    [LibraryImport("powrprof.dll")]
    public static partial uint PowerReadFriendlyName(nint root, in Guid scheme, nint subgroup, nint setting, Span<byte> buffer, ref uint size);

    [LibraryImport("powrprof.dll")]
    public static partial uint PowerWriteFriendlyName(nint root, in Guid scheme, nint subgroup, nint setting, ReadOnlySpan<byte> buffer, uint size);

    [LibraryImport("powrprof.dll")]
    public static partial uint PowerGetActiveScheme(nint root, out nint activePolicyGuid);

    [LibraryImport("powrprof.dll")]
    public static partial uint PowerSetActiveScheme(nint root, in Guid scheme);

    [LibraryImport("powrprof.dll")]
    public static partial uint PowerReadACValueIndex(nint root, in Guid scheme, in Guid subgroup, in Guid setting, out uint value);

    [LibraryImport("powrprof.dll")]
    public static partial uint PowerReadDCValueIndex(nint root, in Guid scheme, in Guid subgroup, in Guid setting, out uint value);

    [LibraryImport("powrprof.dll")]
    public static partial uint PowerWriteACValueIndex(nint root, in Guid scheme, in Guid subgroup, in Guid setting, uint value);

    [LibraryImport("powrprof.dll")]
    public static partial uint PowerWriteDCValueIndex(nint root, in Guid scheme, in Guid subgroup, in Guid setting, uint value);

    [LibraryImport("powrprof.dll")]
    public static partial uint PowerReadValueMin(nint root, in Guid subgroup, in Guid setting, out uint value);

    [LibraryImport("powrprof.dll")]
    public static partial uint PowerReadValueMax(nint root, in Guid subgroup, in Guid setting, out uint value);

    [LibraryImport("powrprof.dll")]
    public static partial uint PowerReadValueIncrement(nint root, in Guid subgroup, in Guid setting, out uint value);

    [LibraryImport("powrprof.dll")]
    public static partial uint PowerReadValueUnitsSpecifier(nint root, in Guid subgroup, in Guid setting, Span<byte> buffer, ref uint size);

    [LibraryImport("powrprof.dll")]
    public static partial uint PowerReadPossibleFriendlyName(nint root, in Guid subgroup, in Guid setting, uint index, Span<byte> buffer, ref uint size);

    /// <summary>Returns the attribute flags directly (not an error code).</summary>
    [LibraryImport("powrprof.dll")]
    public static partial uint PowerReadSettingAttributes(in Guid subgroup, in Guid setting);

    [LibraryImport("powrprof.dll")]
    public static partial uint PowerWriteSettingAttributes(in Guid subgroup, in Guid setting, uint attributes);

    [LibraryImport("powrprof.dll")]
    public static partial uint PowerDuplicateScheme(nint root, in Guid source, ref nint destination);

    [LibraryImport("powrprof.dll")]
    public static partial uint PowerDeleteScheme(nint root, in Guid scheme);

    [LibraryImport("kernel32.dll")]
    public static partial nint LocalFree(nint mem);
}

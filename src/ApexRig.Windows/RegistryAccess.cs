using ApexRig.Core.Catalog;
using ApexRig.Core.Platform;
using Microsoft.Win32;

namespace ApexRig.Windows;

/// <summary>
/// Machine maps to 64-bit HKLM. User maps to HKEY_USERS\&lt;interactive SID&gt; — never HKCU, because the
/// elevated process may be running as a different account than the signed-in user.
/// </summary>
public sealed class RegistryAccess(InteractiveUser? user) : IRegistryAccess
{
    public RegistryValue? Read(RegHive hive, string path, string name)
    {
        using var key = OpenBase(hive).OpenSubKey(FullPath(hive, path), writable: false);
        if (key is null || !key.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase)) return null;
        var kind = key.GetValueKind(name);
        return FromRaw(kind, key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames));
    }

    internal static RegistryValue FromRaw(RegistryValueKind kind, object? data) =>
        (kind, data) switch
        {
            (RegistryValueKind.String, string s) => new RegistryValue(RegKind.String, s),
            (RegistryValueKind.ExpandString, string s) => new RegistryValue(RegKind.ExpandString, s),
            (RegistryValueKind.DWord, int i) => new RegistryValue(RegKind.DWord, unchecked((uint)i)),
            (RegistryValueKind.QWord, long l) => new RegistryValue(RegKind.QWord, unchecked((ulong)l)),
            (RegistryValueKind.MultiString, string[] a) => new RegistryValue(RegKind.MultiString, a),
            (_, byte[] b) => new RegistryValue(RegKind.Binary, b),
            _ => new RegistryValue(RegKind.Binary, Array.Empty<byte>()),
        };

    public void Write(RegHive hive, string path, string name, RegistryValue value)
    {
        using var key = OpenBase(hive).CreateSubKey(FullPath(hive, path), writable: true)
                        ?? throw new IOException($"Could not open or create {hive}\\{path}");
        var (data, kind) = value.Data switch
        {
            uint u => ((object)unchecked((int)u), RegistryValueKind.DWord),
            ulong l => (unchecked((long)l), RegistryValueKind.QWord),
            _ => (value.Data, value.Kind switch
            {
                RegKind.String => RegistryValueKind.String,
                RegKind.ExpandString => RegistryValueKind.ExpandString,
                RegKind.Binary => RegistryValueKind.Binary,
                RegKind.MultiString => RegistryValueKind.MultiString,
                _ => throw new ArgumentException($"{value.Kind} data has the wrong type {value.Data.GetType().Name}"),
            }),
        };
        key.SetValue(name, data, kind);
    }

    public void Delete(RegHive hive, string path, string name)
    {
        using var key = OpenBase(hive).OpenSubKey(FullPath(hive, path), writable: true);
        key?.DeleteValue(name, throwOnMissingValue: false);
    }

    private static RegistryKey OpenBase(RegHive hive) => hive == RegHive.Machine
        ? RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
        : RegistryKey.OpenBaseKey(RegistryHive.Users, RegistryView.Registry64);

    private string FullPath(RegHive hive, string path) => hive == RegHive.Machine
        ? path
        : $@"{(user ?? throw new InvalidOperationException("No signed-in user was found, so per-user settings can't be changed.")).Sid}\{path}";
}

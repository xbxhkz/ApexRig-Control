using System.Text.RegularExpressions;
using ApexRig.Core.NvidiaDriver.DeepClean;
using Microsoft.Win32;

namespace ApexRig.Windows.NvidiaDriver.DeepClean;

/// <summary>Safe Mode on the current boot entry through <c>bcdedit</c>.</summary>
public sealed partial class SafeBoot : ISafeBoot
{
    [GeneratedRegex(@"^\s*safeboot\s", RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SafeBootElement();

    /// <summary>Windows writes <c>Control\SafeBoot\Option\OptionValue</c> only for a Safe Mode boot.</summary>
    public bool IsSafeMode
    {
        get
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SafeBoot\Option");
            return key?.GetValue("OptionValue") is int v && v != 0;
        }
    }

    public void EnableMinimal()
    {
        var r = SystemTools.Run("bcdedit.exe", "/set", "{current}", "safeboot", "minimal");
        if (r.ExitCode != 0) throw new InvalidOperationException($"bcdedit couldn't set Safe Mode (exit code {r.ExitCode}): {r.Output.Trim()}");
    }

    public void Clear()
    {
        var r = SystemTools.Run("bcdedit.exe", "/deletevalue", "{current}", "safeboot");
        if (r.ExitCode == 0) return;
        // Fails too when safeboot isn't set: only a still-set value is a failure.
        if (IsSet()) throw new InvalidOperationException($"bcdedit couldn't switch Safe Mode off (exit code {r.ExitCode}): {r.Output.Trim()}");
    }

    /// <summary>Whether the current boot entry has a <c>safeboot</c> element (read-only; needs elevation).</summary>
    /// <exception cref="InvalidOperationException">bcdedit couldn't read the boot entry.</exception>
    public static bool IsSet()
    {
        var r = SystemTools.Run("bcdedit.exe", "/enum", "{current}");
        if (r.ExitCode != 0) throw new InvalidOperationException($"bcdedit couldn't read the boot entry (exit code {r.ExitCode}): {r.Output.Trim()}");
        return SafeBootElement().IsMatch(r.Output);
    }
}

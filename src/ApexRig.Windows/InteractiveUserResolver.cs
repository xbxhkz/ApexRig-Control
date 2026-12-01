using System.Diagnostics;
using System.Security.Principal;
using ApexRig.Core.Platform;
using ApexRig.Windows.Native;

namespace ApexRig.Windows;

/// <summary>
/// Finds the signed-in user by asking who owns Explorer in the active console session (or, over RDP,
/// the newest Explorer). This is the account per-user tweaks must target, even when the elevated
/// process runs under a different admin account or Windows' Administrator Protection.
/// </summary>
public sealed class InteractiveUserResolver : IInteractiveUserResolver
{
    public InteractiveUser? Resolve()
    {
        var console = Kernel32.WTSGetActiveConsoleSessionId();
        var explorers = Process.GetProcessesByName("explorer");
        var candidate = explorers.FirstOrDefault(p => console != Kernel32.NoConsoleSession && p.SessionId == (int)console)
                        ?? explorers.OrderByDescending(SafeStartTime).FirstOrDefault();
        return candidate is null ? null : OwnerOf(candidate);
    }

    private static DateTime SafeStartTime(Process p)
    {
        try { return p.StartTime; }
        catch (Exception) { return DateTime.MinValue; }
    }

    private static InteractiveUser? OwnerOf(Process p)
    {
        var proc = Kernel32.OpenProcess(Kernel32.PROCESS_QUERY_LIMITED_INFORMATION, false, p.Id);
        if (proc == 0) return null;
        try
        {
            if (!Kernel32.OpenProcessToken(proc, Kernel32.TOKEN_QUERY, out var token)) return null;
            try
            {
                using var id = new WindowsIdentity(token);
                return id.User is null ? null : new InteractiveUser(id.User.Value, id.Name, p.SessionId);
            }
            finally { Kernel32.CloseHandle(token); }
        }
        finally { Kernel32.CloseHandle(proc); }
    }
}

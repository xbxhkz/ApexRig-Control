using System.Diagnostics;
using ApexRig.Core.Platform;

namespace ApexRig.Windows;

/// <summary>
/// Restarts Explorer for the signed-in user only. Windows' AutoRestartShell relaunches it in that user's
/// own session, which an elevated process running as another account could not do itself.
/// </summary>
public sealed class ShellControl(InteractiveUser? user) : IShellControl
{
    public void RestartExplorer()
    {
        if (user is null) return;
        var before = Explorers().Select(p => p.Id).ToHashSet();
        foreach (var p in Explorers())
        {
            try { p.Kill(); p.WaitForExit(5000); }
            catch (InvalidOperationException) { /* already exited */ }
        }

        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < TimeSpan.FromSeconds(5))
        {
            if (Explorers().Any(p => !before.Contains(p.Id))) return;
            Thread.Sleep(200);
        }
        throw new InvalidOperationException("Explorer did not restart — sign out and back in.");
    }

    private IEnumerable<Process> Explorers() =>
        Process.GetProcessesByName("explorer").Where(p => p.SessionId == user!.SessionId);
}

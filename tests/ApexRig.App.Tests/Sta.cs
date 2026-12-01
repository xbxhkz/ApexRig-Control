using System.Runtime.ExceptionServices;

namespace ApexRig.App.Tests;

/// <summary>Runs test code on a dedicated STA thread, as WPF objects require.</summary>
public static class Sta
{
    public static void Run(Action action)
    {
        ExceptionDispatchInfo? error = null;
        var t = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { error = ExceptionDispatchInfo.Capture(ex); }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        error?.Throw();
    }
}

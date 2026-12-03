using System.Runtime.CompilerServices;
using System.ServiceProcess;

namespace ApexRig.App;

internal enum StartRoute { Wpf, DeepCleanService, BadArguments }

/// <summary>
/// ApexRig's entry point (<c>StartupObject</c>). The deep-clean boot service runs as LocalSystem before sign-in, possibly
/// in Safe Mode: it never constructs the WPF <see cref="App"/> (no resources, themes or catalog), and goes straight to
/// <see cref="DeepCleanServiceHost"/>, whose first action is switching Safe Mode off. Everything else, including
/// <c>--selftest</c>, starts WPF exactly as App.xaml's generated Main did.
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var (route, state) = RouteFor(args);
        switch (route)
        {
            case StartRoute.DeepCleanService:
                using (var host = new DeepCleanServiceHost(state!)) ServiceBase.Run(host);
                return 0;
            case StartRoute.BadArguments:
                return 1;
        }

        return RunWpf();
    }

    /// <summary>Kept out of <see cref="Main"/> so JIT-compiling Main never loads WPF types on the service path.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunWpf()
    {
        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }

    /// <summary>Which start-up path <paramref name="args"/> take (pure: decides before anything is constructed).</summary>
    internal static (StartRoute Route, string? StatePath) RouteFor(IReadOnlyList<string> args) =>
        DeepCleanServiceHost.StatePathFrom(args) switch
        {
            null => (StartRoute.Wpf, null),
            "" => (StartRoute.BadArguments, null),
            var state => (StartRoute.DeepCleanService, state),
        };
}

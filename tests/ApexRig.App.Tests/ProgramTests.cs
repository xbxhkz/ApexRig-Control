namespace ApexRig.App.Tests;

public sealed class ProgramTests
{
    [Fact]
    public void Service_switch_routes_to_the_service_without_wpf()
    {
        Program.RouteFor(["--driver-deep-clean-service", @"D:\W\deep-clean.json"])
            .ShouldBe((StartRoute.DeepCleanService, @"D:\W\deep-clean.json"));
        Program.RouteFor(["--DRIVER-DEEP-CLEAN-SERVICE", @"D:\W\s.json"]).Route.ShouldBe(StartRoute.DeepCleanService);
    }

    [Fact]
    public void Service_switch_without_a_state_file_exits_without_wpf()
    {
        Program.RouteFor(["--driver-deep-clean-service"]).ShouldBe((StartRoute.BadArguments, null));
        Program.RouteFor(["--driver-deep-clean-service", ""]).ShouldBe((StartRoute.BadArguments, null));
    }

    [Theory]
    [InlineData]
    [InlineData("--selftest")]
    [InlineData("something-else")]
    public void Everything_else_starts_wpf(params string[] args)
    {
        Program.RouteFor(args).ShouldBe((StartRoute.Wpf, null));   // --selftest is still handled by App.OnStartup
    }
}

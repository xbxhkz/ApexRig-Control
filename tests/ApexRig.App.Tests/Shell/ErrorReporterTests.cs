using ApexRig.App.Services;
using Microsoft.Extensions.Time.Testing;

namespace ApexRig.App.Tests.Shell;

public sealed class ErrorReporterTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("apexrig-err").FullName;
    private string Log => Path.Combine(_dir, "error.log");
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void Report_logs_and_shows()
    {
        var shown = new List<string>();
        new ErrorReporter(Log, shown.Add, TimeProvider.System).Report(new InvalidOperationException("boom"));
        shown.Single().ShouldContain("boom");
        File.ReadAllText(Log).ShouldContain("boom");
    }

    [Fact]
    public void Reentrant_report_while_showing_does_not_show_again()
    {
        var shows = 0;
        ErrorReporter? r = null;
        r = new ErrorReporter(Log, _ => { shows++; r!.Report(new Exception("again")); }, TimeProvider.System);
        r.Report(new Exception("first"));
        shows.ShouldBe(1);
        File.ReadAllText(Log).ShouldContain("again"); // still logged
    }

    [Fact]
    public void Repeats_within_five_seconds_are_logged_but_not_shown()
    {
        var time = new FakeTimeProvider();
        var shows = 0;
        var r = new ErrorReporter(Log, _ => shows++, time);
        r.Report(new Exception("1"));
        time.Advance(TimeSpan.FromSeconds(2));
        r.Report(new Exception("2"));
        shows.ShouldBe(1);
        time.Advance(TimeSpan.FromSeconds(6));
        r.Report(new Exception("3"));
        shows.ShouldBe(2);
        File.ReadAllText(Log).ShouldContain("2");
    }

    [Fact]
    public void Log_write_failure_does_not_throw()
    {
        var shows = 0;
        // The "log file" path is a directory, so writing it fails with an access error.
        Should.NotThrow(() => new ErrorReporter(_dir, _ => shows++, TimeProvider.System).Report(new Exception("x")));
        shows.ShouldBe(1);
    }
}

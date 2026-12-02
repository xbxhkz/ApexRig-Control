namespace ApexRig.App.Services;

/// <summary>
/// Logs unexpected errors to &lt;data root&gt;\error.log and tells the user — at most one message at a time and
/// one every five seconds, so an error that repeats (a timer, layout) can't stack dialogs. Every error is
/// still logged, and a failure to write the log never escapes the handler.
/// </summary>
public sealed class ErrorReporter(string? logPath, Action<string> show, TimeProvider time)
{
    public static readonly TimeSpan MinInterval = TimeSpan.FromSeconds(5);

    private bool _showing;
    private DateTimeOffset? _lastShown;

    public void Report(Exception exception)
    {
        Log(exception);
        var now = time.GetUtcNow();
        if (_showing || (_lastShown is { } last && now - last < MinInterval)) return;

        _showing = true;
        _lastShown = now;
        try
        {
            var where = logPath is null ? "" : $"{Environment.NewLine}{Environment.NewLine}Details were saved to {logPath}.";
            show($"Something went wrong: {exception.Message}{where}");
        }
        finally { _showing = false; }
    }

    private void Log(Exception exception)
    {
        if (logPath is null) return;
        try
        {
            var nl = Environment.NewLine;
            File.AppendAllText(logPath, $"[{time.GetLocalNow():O}] {exception}{nl}{nl}");
        }
        catch (Exception) { /* logging must never throw from the error handler */ }
    }
}

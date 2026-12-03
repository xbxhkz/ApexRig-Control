using System.Diagnostics;
using System.Text;

namespace ApexRig.Windows.NvidiaDriver.DeepClean;

/// <param name="Output">Standard output followed by standard error.</param>
public sealed record ToolResult(int ExitCode, string Output);

/// <summary>
/// Windows' own tools (<c>bcdedit</c>, <c>pnputil</c>, <c>manage-bde</c>, <c>shutdown</c>, <c>sc</c>), always by full
/// path under System32, never through <c>PATH</c>, with arguments passed one by one.
/// </summary>
public static class SystemTools
{
    public static readonly TimeSpan Timeout = TimeSpan.FromMinutes(10);

    public static string Path(string name) => System.IO.Path.Combine(Environment.SystemDirectory, name);

    /// <param name="encoding">Of standard output; null = the console's (OEM) code page.</param>
    /// <exception cref="InvalidOperationException">The tool couldn't be started or didn't finish within <see cref="Timeout"/>.</exception>
    public static ToolResult Run(string tool, Encoding? encoding, params string[] args)
    {
        var psi = new ProcessStartInfo(Path(tool))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = Environment.SystemDirectory,
        };
        if (encoding is not null) psi.StandardOutputEncoding = encoding;
        foreach (var a in args) psi.ArgumentList.Add(a);
        try
        {
            using var p = Process.Start(psi) ?? throw new InvalidOperationException($"{tool} couldn't be started.");
            var error = p.StandardError.ReadToEndAsync();
            var output = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(Timeout)) throw new InvalidOperationException($"{tool} didn't finish within {Timeout.TotalMinutes:0} minutes.");
            p.WaitForExit();   // flushes the redirected streams
            return new ToolResult(p.ExitCode, output.Result + error.Result);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new InvalidOperationException($"{tool} couldn't be started: {ex.Message}", ex);
        }
    }

    public static ToolResult Run(string tool, params string[] args) => Run(tool, null, args);
}

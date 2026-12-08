using ApexRig.Core.Cpu;

namespace ApexRig.App.Pages;

/// <summary>The Dashboard's one-line note when a CPU check found a problem.</summary>
/// <param name="Category">The Tweaks category holding the check, for the note's link.</param>
public sealed record CheckNote(string Text, string Category)
{
    /// <returns>Null when no check found a problem (OK and couldn't-check show nothing).</returns>
    public static CheckNote? From(IEnumerable<(CheckDefinition Definition, CheckResult Result)> results)
    {
        var problems = results.Where(r => r.Result.Outcome == CheckOutcome.Problem)
            .OrderByDescending(r => r.Definition.Severity).Select(r => r.Definition).ToList();
        if (problems.Count == 0) return null;
        var top = problems[0];
        var more = problems.Count > 1 ? $" (+{problems.Count - 1} more)" : "";
        return new CheckNote($"⚠ {top.Title} — see Tweaks › {top.Category}{more}", top.Category);
    }
}

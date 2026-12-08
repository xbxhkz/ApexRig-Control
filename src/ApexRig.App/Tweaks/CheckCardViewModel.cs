using ApexRig.Core.Catalog;
using ApexRig.Core.Cpu;

namespace ApexRig.App.Tweaks;

/// <summary>A check card: what the check found and how to fix it. No toggle: there is nothing to apply.</summary>
public sealed class CheckCardViewModel(CheckDefinition definition, CheckResult result)
{
    public CheckDefinition Definition { get; } = definition;
    public string Id => Definition.Id;
    public string Title => Definition.Title;
    public string Category => Definition.Category;
    public Severity Severity => Definition.Severity;
    public CheckOutcome Outcome => result.Outcome;
    public bool IsProblem => result.Outcome == CheckOutcome.Problem;
    public bool IsOk => result.Outcome == CheckOutcome.Ok;
    public bool IsUnknown => result.Outcome == CheckOutcome.Unknown;
    public string Fix => Definition.Fix;
    public IReadOnlyList<string> Sources => Definition.Sources;

    public string OutcomeLabel => result.Outcome switch
    {
        CheckOutcome.Problem => "Needs attention",
        CheckOutcome.Ok => "OK",
        _ => "Couldn't check",
    };

    /// <summary>"Couldn't check" never reads as OK.</summary>
    public string Text => result.Outcome switch
    {
        CheckOutcome.Problem => Definition.Problem,
        CheckOutcome.Ok => Definition.Ok,
        _ => "Couldn't check: " + result.UnknownReason,
    };

    public bool Matches(string query) =>
        query.Length == 0
        || Title.Contains(query, StringComparison.OrdinalIgnoreCase)
        || Text.Contains(query, StringComparison.OrdinalIgnoreCase)
        || Id.Contains(query, StringComparison.OrdinalIgnoreCase);

    /// <summary>Problems first (highest severity first), then OK, then couldn't-check.</summary>
    public static IEnumerable<CheckCardViewModel> Order(IEnumerable<CheckCardViewModel> cards) =>
        cards.OrderBy(c => c.Outcome switch { CheckOutcome.Problem => 0, CheckOutcome.Ok => 1, _ => 2 })
            .ThenByDescending(c => c.Severity);
}

using ApexRig.App.Pages;
using ApexRig.App.Tests.Tweaks;
using ApexRig.Core.Catalog;
using ApexRig.Core.Cpu;

namespace ApexRig.App.Tests.Pages;

public class CheckNoteTests
{
    private static CheckDefinition Def(string title, Severity s, string category = CpuCategories.Intel) =>
        new("check.intel." + title.ToLowerInvariant().Replace(' ', '-'), title, category, [], s, "p", "o", "f", ["https://x"]);

    private static (CheckDefinition, CheckResult) R(CheckDefinition d, CheckOutcome o) => (d, new CheckResult(d.Id, o, o == CheckOutcome.Unknown ? "why" : null));

    [Fact]
    public void No_problem_no_note() =>
        CheckNote.From([R(Def("A", Severity.High), CheckOutcome.Ok), R(Def("B", Severity.High), CheckOutcome.Unknown)]).ShouldBeNull();

    [Fact]
    public void Problem_shows_note_with_category()
    {
        var n = CheckNote.From([R(Def("Instability fix", Severity.High), CheckOutcome.Problem)])!;
        n.Text.ShouldBe("⚠ Instability fix — see Tweaks › Intel CPU");
        n.Category.ShouldBe(CpuCategories.Intel);
    }

    [Fact]
    public void Highest_severity_wins_and_counts_others()
    {
        var n = CheckNote.From([
            R(Def("Minor thing", Severity.Medium, CpuCategories.Amd), CheckOutcome.Problem),
            R(Def("Big thing", Severity.High, CpuCategories.Amd), CheckOutcome.Problem),
            R(Def("Fine thing", Severity.High), CheckOutcome.Ok),
        ])!;
        n.Text.ShouldBe("⚠ Big thing — see Tweaks › AMD CPU (+1 more)");
    }

    [Fact]
    public void Note_from_check_state_follows_the_cpu()
    {
        CheckNote.From(CheckCardTests.State(CheckCardTests.I9OldMicrocode).Visible).ShouldNotBeNull();
        CheckNote.From(CheckCardTests.State(CheckCardTests.OwnersPc).Visible).ShouldBeNull();
    }
}

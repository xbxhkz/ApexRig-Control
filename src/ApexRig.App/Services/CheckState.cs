using ApexRig.Core.Catalog;
using ApexRig.Core.Cpu;
using ApexRig.Core.Platform;

namespace ApexRig.App.Services;

/// <summary>
/// The CPU checks that apply to this PC and their results. A check shows only when every condition it requires is
/// true; CPU conditions come from the same <see cref="CpuFacts"/> the checks run on, so the two never disagree.
/// </summary>
public sealed class CheckState(ICpuInfo cpu, CpuReference reference, IReadOnlyList<CheckDefinition> checks, ILiveConditions conditions)
{
    private IReadOnlyList<(CheckDefinition Definition, CheckResult Result)>? _visible;

    public CpuVendor Vendor => cpu.Facts.Vendor;

    public IReadOnlyList<(CheckDefinition Definition, CheckResult Result)> Visible => _visible ??= Evaluate();

    public event EventHandler? Changed;

    /// <summary>True when every CPU condition in <paramref name="requires"/> holds for this PC; other conditions are ignored.</summary>
    public bool CpuConditionsMet(IEnumerable<string> requires)
    {
        var facts = cpu.Facts;
        return requires.Where(KnownConditions.Cpu.Contains).All(c => CpuConditions.Evaluate(c, facts, reference));
    }

    public void Refresh()
    {
        _visible = Evaluate();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private List<(CheckDefinition, CheckResult)> Evaluate()
    {
        var facts = cpu.Facts;
        bool Met(string condition) => KnownConditions.Cpu.Contains(condition)
            ? CpuConditions.Evaluate(condition, facts, reference)
            : conditions.IsTrue(condition);
        return checks.Where(c => c.Requires.All(Met))
            .Select(c => (c, CpuChecks.Run(c.Id, facts, reference)))
            .ToList();
    }
}

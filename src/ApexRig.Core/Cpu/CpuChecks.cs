using VminClass = ApexRig.Core.Cpu.RaptorLakeVmin;

namespace ApexRig.Core.Cpu;

/// <summary>The logic behind each check in catalog/cpu-checks.yaml. A check that can't tell says Unknown, never Ok.</summary>
public static class CpuChecks
{
    public const string RaptorLakeVmin = "check.intel.raptor-lake-vmin";
    public const string AmdVcacheDriver = "check.amd.vcache-driver";

    public static IReadOnlySet<string> Ids { get; } = new HashSet<string>([RaptorLakeVmin, AmdVcacheDriver], StringComparer.Ordinal);

    /// <exception cref="ArgumentException">for an id not in <see cref="Ids"/>.</exception>
    public static CheckResult Run(string id, CpuFacts facts, CpuReference reference) => id switch
    {
        RaptorLakeVmin => Vmin(facts, reference),
        AmdVcacheDriver => Vcache(facts),
        _ => throw new ArgumentException($"no logic for check '{id}'", nameof(id)),
    };

    private static CheckResult Vmin(CpuFacts facts, CpuReference reference)
    {
        if (facts.Vendor != CpuVendor.Intel) return new(RaptorLakeVmin, CheckOutcome.Unknown, "This isn't an Intel processor.");
        return CpuModel.VminClass(facts.Name) switch
        {
            VminClass.Unaffected => new(RaptorLakeVmin, CheckOutcome.Ok),
            VminClass.Affected when facts.Microcode is null =>
                new(RaptorLakeVmin, CheckOutcome.Unknown, "Windows didn't report the processor's microcode version."),
            VminClass.Affected when facts.Microcode >= reference.VminFixMicrocode => new(RaptorLakeVmin, CheckOutcome.Ok),
            VminClass.Affected => new(RaptorLakeVmin, CheckOutcome.Problem),
            _ => new(RaptorLakeVmin, CheckOutcome.Unknown, "This check is only for 13th/14th Gen Intel Core desktop processors."),
        };
    }

    private static CheckResult Vcache(CpuFacts facts) => facts.AmdVcacheServiceInstalled switch
    {
        true => new(AmdVcacheDriver, CheckOutcome.Ok),
        false => new(AmdVcacheDriver, CheckOutcome.Problem),
        null => new(AmdVcacheDriver, CheckOutcome.Unknown, "ApexRig couldn't read whether AMD's V-Cache driver is installed."),
    };
}

using ApexRig.Core.Catalog;

namespace ApexRig.Core.Cpu;

/// <summary>Evaluates the catalog's <c>cpu.*</c> conditions from what was read about the CPU.</summary>
public static class CpuConditions
{
    /// <exception cref="ArgumentException">for ids not in <see cref="KnownConditions.Cpu"/>.</exception>
    public static bool Evaluate(string conditionId, CpuFacts facts, CpuReference reference) => conditionId switch
    {
        KnownConditions.CpuIntel => facts.Vendor == CpuVendor.Intel,
        KnownConditions.CpuAmd => facts.Vendor == CpuVendor.Amd,
        KnownConditions.CpuIntelHybrid => facts is { Vendor: CpuVendor.Intel, IsHybrid: true },
        KnownConditions.CpuAmdDualCcdX3d => facts.Vendor == CpuVendor.Amd
                                            && CpuModel.AmdModel(facts.Name) is { } model && reference.AmdDualCcdX3d.Contains(model),
        KnownConditions.CpuAmdVcacheDriver => facts is { Vendor: CpuVendor.Amd, AmdVcacheServiceInstalled: true },
        KnownConditions.CpuRaptorLakeDesktop => facts.Vendor == CpuVendor.Intel && CpuModel.IsRaptorLakeDesktop(facts.Name),
        _ => throw new ArgumentException($"'{conditionId}' is not a CPU condition.", nameof(conditionId)),
    };
}

using ApexRig.Core.Catalog;
using ApexRig.Core.Cpu;

namespace ApexRig.Core.Tests.Cpu;

public class CpuChecksTests
{
    private static readonly CpuReference Reference = new(0x12F, new HashSet<string>(["9950X3D"], StringComparer.OrdinalIgnoreCase));
    private static CpuFacts Intel(string name, uint? microcode) => new(CpuVendor.Intel, name, microcode, true, null);
    private static CpuFacts Amd(bool? vcache) => new(CpuVendor.Amd, "AMD Ryzen 9 9950X3D 16-Core Processor", null, false, vcache);
    private static CheckResult Vmin(CpuFacts f) => CpuChecks.Run(CpuChecks.RaptorLakeVmin, f, Reference);
    private static CheckResult Vcache(CpuFacts f) => CpuChecks.Run(CpuChecks.AmdVcacheDriver, f, Reference);

    [Fact]
    public void Vmin_affected_old_microcode_is_problem() =>
        Vmin(Intel("14th Gen Intel(R) Core(TM) i9-14900K", 0x129)).Outcome.ShouldBe(CheckOutcome.Problem);

    [Fact]
    public void Vmin_affected_fixed_microcode_is_ok()
    {
        Vmin(Intel("14th Gen Intel(R) Core(TM) i9-14900K", 0x12F)).Outcome.ShouldBe(CheckOutcome.Ok);
        Vmin(Intel("14th Gen Intel(R) Core(TM) i9-14900K", 0x130)).Outcome.ShouldBe(CheckOutcome.Ok);
    }

    [Fact]
    public void Vmin_unaffected_class_is_ok_whatever_the_microcode() =>
        Vmin(Intel("13th Gen Intel(R) Core(TM) i5-13400", 0x100)).Outcome.ShouldBe(CheckOutcome.Ok);

    [Fact]
    public void Vmin_affected_unreadable_microcode_is_unknown()
    {
        var r = Vmin(Intel("14th Gen Intel(R) Core(TM) i9-14900K", null));
        r.Outcome.ShouldBe(CheckOutcome.Unknown);
        r.UnknownReason!.ShouldContain("microcode");
    }

    [Fact]
    public void Vmin_on_another_cpu_is_unknown_not_ok() =>
        Vmin(Intel("Intel(R) Core(TM) Ultra 9 275HX", 0x11A)).Outcome.ShouldBe(CheckOutcome.Unknown);

    [Fact]
    public void Vcache_service_missing_is_problem() => Vcache(Amd(false)).Outcome.ShouldBe(CheckOutcome.Problem);

    [Fact]
    public void Vcache_service_present_is_ok() => Vcache(Amd(true)).Outcome.ShouldBe(CheckOutcome.Ok);

    [Fact]
    public void Vcache_service_unreadable_is_unknown() => Vcache(Amd(null)).Outcome.ShouldBe(CheckOutcome.Unknown);

    [Fact]
    public void Ids_are_the_two_checks() => CpuChecks.Ids.ShouldBe([CpuChecks.RaptorLakeVmin, CpuChecks.AmdVcacheDriver], ignoreOrder: true);

    // ---- validation ----

    private static CheckDefinition Def(string id = CpuChecks.RaptorLakeVmin, string category = CpuCategories.Intel,
        string requires = KnownConditions.CpuRaptorLakeDesktop, string fix = "Update the BIOS.") =>
        new(id, "Title", category, [requires], Severity.High, "Problem text", "Ok text", fix, ["https://www.intel.com/x"]);

    private static IEnumerable<string> Rules(params CheckDefinition[] checks) =>
        CheckCatalog.Validate(checks, new HashSet<string>([CpuChecks.RaptorLakeVmin]), KnownConditions.All).Select(e => e.Rule);

    [Fact]
    public void Valid_check_passes() => Rules(Def()).ShouldBeEmpty();

    [Fact]
    public void Yaml_id_without_logic_rejected() => Rules(Def(), Def(id: "check.intel.other")).ShouldContain("check-logic");

    [Fact]
    public void Logic_id_without_yaml_rejected() => Rules().ShouldContain("check-yaml");

    [Fact]
    public void Unknown_condition_rejected() => Rules(Def(requires: "made.up")).ShouldContain("known-condition");

    [Fact]
    public void Missing_fix_rejected() => Rules(Def(fix: " ")).ShouldContain("text-required");

    [Fact]
    public void Category_must_be_a_cpu_category() => Rules(Def(category: "Power")).ShouldContain("check-category");

    [Fact]
    public void Id_format_checked() => Rules(Def(id: "intel.vmin")).ShouldContain("id-format");

    [Fact]
    public void Yaml_unknown_key_rejected_with_line() =>
        Should.Throw<CatalogLoadException>(() => CheckCatalog.LoadFromYaml("cpu-checks.yaml", "- id: check.intel.x\n  colour: red\n"))
            .Message.ShouldContain("line 2");

    // ---- categories ----

    [Fact]
    public void Other_vendors_category_is_hidden()
    {
        CpuCategories.IsHidden(CpuCategories.Amd, CpuVendor.Intel).ShouldBeTrue();
        CpuCategories.IsHidden(CpuCategories.Intel, CpuVendor.Intel).ShouldBeFalse();
        CpuCategories.IsHidden(CpuCategories.Intel, CpuVendor.Amd).ShouldBeTrue();
        CpuCategories.IsHidden(CpuCategories.Intel, CpuVendor.Unknown).ShouldBeTrue();
        CpuCategories.IsHidden(CpuCategories.Amd, CpuVendor.Unknown).ShouldBeTrue();
        CpuCategories.IsHidden("Power", CpuVendor.Unknown).ShouldBeFalse();
    }
}

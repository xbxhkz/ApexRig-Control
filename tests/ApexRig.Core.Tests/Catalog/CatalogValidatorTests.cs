using ApexRig.Core.Catalog;
using ApexRig.Core.Tests.Fakes;
using static ApexRig.Core.Tests.Fakes.TweakBuilder;

namespace ApexRig.Core.Tests.Catalog;

public class CatalogValidatorTests
{
    private static IReadOnlyList<ValidationError> V(params TweakBuilder[] b) =>
        CatalogValidator.Validate(TweakBuilder.Catalog(b), KnownConditions.All);

    private static void ShouldFail(IReadOnlyList<ValidationError> errors, string rule) =>
        errors.Select(e => e.Rule).ShouldContain(rule);

    [Fact]
    public void Valid_sample_has_no_errors() =>
        V(Safe("a.b"), Critical("c.d").DependsOn("a.b").Warn("network.activeIsWifi")).ShouldBeEmpty();

    [Fact]
    public void KnownConditions_has_exactly_the_plan_conditions() =>
        KnownConditions.All.OrderBy(x => x, StringComparer.Ordinal).ShouldBe(new[]
        {
            "cpu.amd", "cpu.amdDualCcdX3d", "cpu.amdVcacheDriver", "cpu.intel", "cpu.intelHybrid", "cpu.raptorLakeDesktop", "gpu.amdPresent", "gpu.intelPresent", "gpu.nvidiaPresent", "hardware.hasWifiAdapter", "network.activeIsWifi", "power.isLaptop",
            "power.onBattery", "security.bitlockerOn", "virtualization.hypervisorPresent",
        });

    [Theory]
    [InlineData("NoDot")]
    [InlineData("Upper.Case")]
    [InlineData("a.")]
    [InlineData("a..b")]
    public void Rule_id_format_rejects_bad_ids(string id) => ShouldFail(V(Safe(id)), "id-format");

    [Fact]
    public void Rule_text_required_rejects_blank_description() =>
        ShouldFail(V(Safe("a.b").With(t => t with { Description = "  " })), "text-required");

    [Fact]
    public void Rule_text_required_rejects_blank_implications() =>
        ShouldFail(V(Safe("a.b").With(t => t with { Implications = "" })), "text-required");

    [Fact]
    public void Rule_text_required_rejects_blank_title() =>
        ShouldFail(V(Safe("a.b").With(t => t with { Title = "" })), "text-required");

    [Fact]
    public void Rule_critical_recovery_rejects_missing_recovery() =>
        ShouldFail(V(Critical("a.b").With(t => t with { Recovery = null })), "critical-recovery");

    [Fact]
    public void Rule_reversibility_tier_rejects_safe_needs_internet() =>
        ShouldFail(V(Safe("a.b").With(t => t with { Reversibility = Reversibility.NeedsInternet })), "reversibility-tier");

    [Fact]
    public void Rule_dependency_exists_rejects_missing_dependency() =>
        ShouldFail(V(Safe("a.b").DependsOn("x.y")), "dependency-exists");

    [Fact]
    public void Rule_dependency_exists_rejects_missing_conflict() =>
        ShouldFail(V(Safe("a.b").ConflictsWith("x.y")), "dependency-exists");

    [Fact]
    public void Rule_self_reference_rejects_self_dependency() =>
        ShouldFail(V(Safe("a.b").DependsOn("a.b")), "self-reference");

    [Fact]
    public void Rule_known_condition_rejects_unknown_warning() =>
        ShouldFail(V(Safe("a.b").Warn("made.up")), "known-condition");

    [Fact]
    public void Rule_known_condition_rejects_unknown_requirement() =>
        ShouldFail(V(Safe("a.b").Applies(new AppliesTo(26100, null, null, ["made.up"]))), "known-condition");

    [Fact]
    public void Rule_has_actions_rejects_empty_actions() =>
        ShouldFail(V(Safe("a.b").WithActions()), "has-actions");

    [Fact]
    public void Rule_default_differs_rejects_noop_registry() =>
        ShouldFail(V(Safe("a.b").WithActions(Reg("n") with { WindowsDefault = new RegistryValue(RegKind.DWord, 1u) })), "default-differs");

    [Fact]
    public void Rule_default_differs_rejects_noop_service() =>
        ShouldFail(V(Safe("a.b").WithActions(new ServiceStartAction("S", ServiceStart.Manual, ServiceStart.Manual, false))), "default-differs");

    [Fact]
    public void Rule_default_differs_rejects_noop_task() =>
        ShouldFail(V(Safe("a.b").WithActions(new ScheduledTaskAction(@"\T", false, false))), "default-differs");

    [Fact]
    public void Rule_build_range_rejects_max_below_min() =>
        ShouldFail(V(Safe("a.b").Applies(new AppliesTo(26100, 22000, null, []))), "build-range");

    [Fact]
    public void Validate_returns_all_errors_not_just_first()
    {
        var errors = V(Safe("Bad").With(t => t with { Description = "" }));
        errors.Select(e => e.Rule).ShouldBe(["id-format", "text-required"], ignoreOrder: true);
        errors.ShouldAllBe(e => e.TweakId == "Bad");
    }
}

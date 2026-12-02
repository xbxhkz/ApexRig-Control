using ApexRig.Core.Updates;

namespace ApexRig.Core.Tests.Updates;

public class ReleaseVersionTests
{
    private static ReleaseVersion P(string s) => ReleaseVersion.TryParse(s, out var v) ? v! : throw new FormatException(s);

    [Theory]
    [InlineData("v0.4.0")]
    [InlineData("0.4.0")]
    public void Parses_plain_and_v_prefixed(string text)
    {
        ReleaseVersion.TryParse(text, out var v).ShouldBeTrue();
        v.ShouldBe(new ReleaseVersion(0, 4, 0, null));
        v!.IsPreRelease.ShouldBeFalse();
        v.ToString().ShouldBe("0.4.0");
    }

    [Fact]
    public void Parses_suffix_as_prerelease()
    {
        var v = P("v0.5.0-beta.1");
        v.Suffix.ShouldBe("beta.1");
        v.IsPreRelease.ShouldBeTrue();
        v.ToString().ShouldBe("0.5.0-beta.1");
    }

    [Theory]
    [InlineData("v1.2")]
    [InlineData("v1.2.3-")]
    [InlineData("v01.2.3")]
    [InlineData("v1.2.3.4")]
    [InlineData("v1.-2.3")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData(" v1.2.3")]
    [InlineData("v1.2.3\n")]
    [InlineData("latest")]
    [InlineData("v99999999999.0.0")]
    public void Rejects_malformed(string? text)
    {
        ReleaseVersion.TryParse(text, out var v).ShouldBeFalse();
        v.ShouldBeNull();
    }

    [Fact]
    public void Orders_numerically_and_prerelease_below_release()
    {
        P("1.10.0").CompareTo(P("1.9.0")).ShouldBeGreaterThan(0);
        P("0.5.0-beta.1").CompareTo(P("0.5.0")).ShouldBeLessThan(0);
        P("0.5.0").CompareTo(P("0.5.0-beta.1")).ShouldBeGreaterThan(0);
        P("0.5.0-beta.2").CompareTo(P("0.5.0-beta.1")).ShouldBeGreaterThan(0);
        P("0.4.0").CompareTo(P("v0.4.0")).ShouldBe(0);
        P("0.4.1").CompareTo(P("0.4.0")).ShouldBeGreaterThan(0);
        P("1.0.0").CompareTo(P("0.99.99")).ShouldBeGreaterThan(0);
    }
}

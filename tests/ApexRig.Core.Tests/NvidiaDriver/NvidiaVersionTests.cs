using ApexRig.Core.NvidiaDriver;

namespace ApexRig.Core.Tests.NvidiaDriver;

public class NvidiaVersionTests
{
    [Theory]
    [InlineData("32.0.15.9147", "591.47")]
    [InlineData("32.0.16.2147", "621.47")]
    [InlineData("31.0.15.3623", "536.23")]
    [InlineData("32.0.15.0601", "506.01")]
    public void Converts_windows_driver_version(string windows, string nvidia) => NvidiaVersion.FromWindows(windows).ShouldBe(nvidia);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("32.0.15")]
    [InlineData("32.0.x.9147")]
    [InlineData("1.0.0.1")]
    public void Unreadable_versions_are_null(string? windows) => NvidiaVersion.FromWindows(windows).ShouldBeNull();
}

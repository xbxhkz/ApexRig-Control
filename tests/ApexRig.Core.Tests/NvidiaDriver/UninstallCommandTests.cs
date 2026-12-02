using ApexRig.Core.NvidiaDriver;

namespace ApexRig.Core.Tests.NvidiaDriver;

public class UninstallCommandTests
{
    private const string Windir = @"C:\WINDOWS";
    private const string ProgramFiles = @"C:\Program Files";
    private const string Real =
        "\"C:\\WINDOWS\\SysWOW64\\RunDll32.EXE\" \"C:\\Program Files\\NVIDIA Corporation\\Installer2\\InstallerCore\\NVI2.DLL\",UninstallPackage Display.NvApp";

    [Fact]
    public void Parses_nvidia_uninstall_string()
    {
        UninstallCommand.TryParse(Real, "Display.NvApp", Windir, ProgramFiles, out var exe, out var args).ShouldBeTrue();
        exe.ShouldBe(@"C:\WINDOWS\SysWOW64\RunDll32.EXE");
        args.ShouldBe("\"C:\\Program Files\\NVIDIA Corporation\\Installer2\\InstallerCore\\NVI2.DLL\",UninstallPackage Display.NvApp -silent");
    }

    [Fact]
    public void Windows_folder_case_differences_are_fine() =>
        UninstallCommand.TryParse(Real.Replace("WINDOWS", "Windows"), "Display.NvApp", Windir, ProgramFiles, out _, out _).ShouldBeTrue();

    [Theory]
    [InlineData("\"C:\\Temp\\RunDll32.EXE\" \"C:\\Program Files\\NVIDIA Corporation\\Installer2\\InstallerCore\\NVI2.DLL\",UninstallPackage Display.NvApp")]
    [InlineData("\"C:\\WINDOWS\\SysWOW64\\RunDll32.EXE\" \"C:\\Users\\x\\NVI2.DLL\",UninstallPackage Display.NvApp")]
    [InlineData("\"C:\\WINDOWS\\SysWOW64\\RunDll32.EXE\" \"C:\\Program Files\\NVIDIA Corporation\\Installer2\\..\\..\\evil\\NVI2.DLL\",UninstallPackage Display.NvApp")]
    [InlineData("\"C:\\WINDOWS\\SysWOW64\\RunDll32.EXE\" \"C:\\Program Files\\NVIDIA Corporation\\Installer2\\InstallerCore\\evil.dll\",UninstallPackage Display.NvApp")]
    [InlineData("\"C:\\WINDOWS\\SysWOW64\\RunDll32.EXE\" \"C:\\Program Files\\NVIDIA Corporation\\Installer2\\InstallerCore\\NVI2.DLL\",UninstallPackage Display.Driver")]
    [InlineData("\"C:\\WINDOWS\\SysWOW64\\RunDll32.EXE\" \"C:\\Program Files\\NVIDIA Corporation\\Installer2\\InstallerCore\\NVI2.DLL\",UninstallPackage Display.NvApp & calc")]
    [InlineData("cmd /c del C:\\*")]
    [InlineData("")]
    public void Rejects_anything_else(string s) =>
        UninstallCommand.TryParse(s, "Display.NvApp", Windir, ProgramFiles, out _, out _).ShouldBeFalse();
}

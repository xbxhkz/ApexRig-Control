namespace ApexRig.Core.Tests.NvidiaDriver;

/// <summary>
/// A miniature NVIDIA driver package with the same shape as the real 621.47 one: component folders with .nvi files,
/// a shared NvContainer folder, a templated .nvi that must be skipped, and setup.cfg referencing components.
/// </summary>
public static class FixturePackage
{
    public static string Create(string root)
    {
        Directory.CreateDirectory(root);
        Nvi(root, "Display.Driver", "DisplayDriver.nvi", "Display.Driver", [], ["nvlddmkm.sys", "nv_dispi.inf"]);
        Nvi(root, "NvApp", "NvApp.nvi", "Display.NvApp", ["NvTelemetry", "ShadowPlay", "NvContainer.Session", "Display.NvApp.NvCPL"], ["NVIDIA app.exe"]);
        Nvi(root, "NvTelemetry", "NvTelemetry.nvi", "NvTelemetry", ["NvContainer.LocalSystem"], ["NvTelemetry64.dll"]);
        Nvi(root, "ShadowPlay", "ShadowPlay.nvi", "ShadowPlay", ["NvContainer.LocalSystem"], ["nvsphelper64.exe"]);
        Nvi(root, "NvCpl", "NvCPL.nvi", "Display.NvApp.NvCPL", ["NvContainer.Session", "NvContainer.LocalSystem"], ["nvcplui.exe"]);
        Nvi(root, "NvContainer", "NvContainerSession.nvi", "NvContainer.Session", [], ["NvContainer.exe"]);
        Nvi(root, "NvContainer", "NvContainerLocalSystem.nvi", "NvContainer.LocalSystem", [], ["NvContainer.exe"]);
        Nvi(root, "NvContainer", "NvContainerTemplate.nvi", "${{PackageId}}", ["${{RequiredPackage}}"], []);
        Nvi(root, "PhysX", "PhysX.nvi", "Display.PhysX", [], ["PhysX.msi"]);
        Nvi(root, "HDAudio", "HDAudio.nvi", "HDAudio.Driver", [], ["nvhda64v.sys"]);
        File.WriteAllText(Path.Combine(root, "setup.exe"), "fake");
        File.WriteAllText(Path.Combine(root, "setup.cfg"), """
            <?xml version="1.0" encoding="UTF-8"?>
            <setup title="NVIDIA Graphics Driver" version="621.47">
              <phases>
                <standard phase="createShortcuts">
                  <package type="after" package="Display.Driver"/>
                  <package type="after" package="ShadowPlay"/>
                  <package type="uninstalls" package="NvTelemetry" when="uninstall"/>
                </standard>
              </phases>
              <manifest>
                <file name="setup.exe" core="true"/>
                <file name="setup.cfg"/>
              </manifest>
            </setup>
            """);
        return root;
    }

    private static void Nvi(string root, string folder, string file, string name, string[] requires, string[] files)
    {
        var dir = Path.Combine(root, folder);
        Directory.CreateDirectory(dir);
        foreach (var f in files) File.WriteAllText(Path.Combine(dir, f), "x");
        var deps = string.Concat(requires.Select(r => $"<package type=\"requires\" package=\"{r}\"/>"));
        var manifest = string.Concat(files.Prepend(file).Select(f => $"<file name=\"{f}\"/>"));
        File.WriteAllText(Path.Combine(dir, file), $"""
            <?xml version="1.0" encoding="utf-8"?>
            <nvi name="{name}" title="Fixture component" version="1.0" hidden="true">
              <dependencies>{deps}<package type="after" package="Display.Driver"/></dependencies>
              <manifest><if filter="x64">{manifest}</if></manifest>
            </nvi>
            """);
    }
}

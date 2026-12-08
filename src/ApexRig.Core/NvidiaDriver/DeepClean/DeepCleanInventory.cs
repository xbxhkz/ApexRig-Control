namespace ApexRig.Core.NvidiaDriver.DeepClean;

/// <summary>A driver-store package as <c>pnputil /enum-drivers</c> lists it.</summary>
/// <param name="PublishedName">The store name, e.g. <c>oem12.inf</c>.</param>
/// <param name="Signer">Subject of the package catalog's signer (e.g. <c>CN=NVIDIA Corporation, O=NVIDIA Corporation, …</c>),
/// or null when it couldn't be read.</param>
public sealed record StoreDriver(string PublishedName, string Provider, string Class, string? Signer);

/// <summary>A present device, by Plug and Play instance id and setup class name.</summary>
public sealed record PnpDevice(string InstanceId, string Class);

/// <summary>A user profile on the PC (from <c>ProfileList</c>): its SID names the hive under <c>HKU</c>.</summary>
public sealed record UserProfile(string Sid, string ProfilePath);

/// <summary>What is on the PC before a deep clean, gathered by the Windows layer.</summary>
/// <param name="Packages">NVIDIA package names from NVIDIA's uninstall entries (as <see cref="IDriverInstaller.InstalledPackages"/>).</param>
/// <param name="Services">Names of the services installed on the PC.</param>
public sealed record DeepCleanInventory(IReadOnlyList<string> Packages, IReadOnlyList<PnpDevice> Devices, IReadOnlyList<StoreDriver> Drivers,
    IReadOnlyList<string> Services, IReadOnlyList<UserProfile> UserProfiles);

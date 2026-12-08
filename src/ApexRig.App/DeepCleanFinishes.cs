using ApexRig.Core.AmdDriver;
using ApexRig.Core.Journal;
using ApexRig.Core.NvidiaDriver;
using ApexRig.Core.NvidiaDriver.DeepClean;
using ApexRig.Windows;
using ApexRig.Windows.AmdDriver;
using ApexRig.Windows.NvidiaDriver;

namespace ApexRig.App;

/// <summary>Every vendor finish the deep-clean runner can pick from (the boot service and the Driver tab's resume both use it).</summary>
internal static class DeepCleanFinishes
{
    public static IReadOnlyList<IDeepCleanFinish> All(IDriverInstaller installer, IJournal journal) =>
    [
        new NvidiaFinish(installer, new NvidiaSignature(), new ShaderCaches(new InteractiveUserResolver()), journal, TimeProvider.System),
        new AmdDeepCleanFinish(new AmdSignature(), new PnpUtil()),
    ];
}

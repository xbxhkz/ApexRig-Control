using ApexRig.Core.Cpu;

namespace ApexRig.Core.Platform;

/// <summary>This PC's CPU, read once. Never throws: what can't be read is <see cref="CpuFacts.Unknown"/>.</summary>
public interface ICpuInfo
{
    CpuFacts Facts { get; }
}

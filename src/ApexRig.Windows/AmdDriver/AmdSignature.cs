using System.Text.RegularExpressions;
using ApexRig.Core.AmdDriver;
using ApexRig.Windows.NvidiaDriver;

namespace ApexRig.Windows.AmdDriver;

/// <summary>Authenticode check (WinVerifyTrust) plus "the signer is Advanced Micro Devices, Inc.".</summary>
public sealed partial class AmdSignature : IAmdSignature
{
    [GeneratedRegex(@"(^|,\s*)O=""?Advanced Micro Devices, Inc\.""?(,|$)")]
    private static partial Regex AmdOrg();

    public bool IsSignedByAmd(string file) => NvidiaSignature.SignerSubject(file) is { } subject && IsAmdSubject(subject);

    public static bool IsAmdSubject(string subject) => AmdOrg().IsMatch(subject);
}

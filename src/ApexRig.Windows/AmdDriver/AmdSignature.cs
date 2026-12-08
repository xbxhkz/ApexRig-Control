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

    [GeneratedRegex(@"(^|,\s*)CN=""?Microsoft Windows Hardware Compatibility Publisher""?,.*(^|,\s*)O=""?Microsoft Corporation""?(,|$)")]
    private static partial Regex WhqlPublisher();

    public bool IsDriverCatalogTrusted(string cat) =>
        cat.EndsWith(".cat", StringComparison.OrdinalIgnoreCase)
        && NvidiaSignature.SignerSubject(cat) is { } subject && (IsAmdSubject(subject) || IsWhqlSubject(subject));

    public static bool IsWhqlSubject(string subject) => WhqlPublisher().IsMatch(subject);
}

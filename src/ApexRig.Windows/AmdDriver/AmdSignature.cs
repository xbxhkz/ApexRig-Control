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

    // Two separate field matches: a single "CN=…,.*,O=" pattern consumed the comma before O= and missed the real subject.
    [GeneratedRegex(@"(^|,\s*)CN=""?Microsoft Windows Hardware Compatibility Publisher""?(,|$)")]
    private static partial Regex WhqlCn();

    [GeneratedRegex(@"(^|,\s*)O=""?Microsoft Corporation""?(,|$)")]
    private static partial Regex MicrosoftOrg();

    public bool IsDriverCatalogTrusted(string cat) =>
        cat.EndsWith(".cat", StringComparison.OrdinalIgnoreCase)
        && NvidiaSignature.SignerSubject(cat) is { } subject && (IsAmdSubject(subject) || IsWhqlSubject(subject));

    public static bool IsWhqlSubject(string subject) => WhqlCn().IsMatch(subject) && MicrosoftOrg().IsMatch(subject);
}

using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using ApexRig.Core.NvidiaDriver;

namespace ApexRig.Windows.NvidiaDriver;

/// <summary>Authenticode check (WinVerifyTrust) plus "the signer is NVIDIA Corporation".</summary>
public sealed partial class NvidiaSignature : INvidiaSignature
{
    [GeneratedRegex(@"(^|,\s*)O=""?NVIDIA Corporation""?(,|$)")]
    private static partial Regex NvidiaOrg();

    public bool IsSignedByNvidia(string file) => SignerSubject(file) is { } subject && NvidiaOrg().IsMatch(subject);

    /// <summary>
    /// The signer certificate's subject when WinVerifyTrust accepts the file's own signature (embedded Authenticode, or
    /// a catalog file's signature); null when unsigned, invalid or only catalog-signed.
    /// </summary>
    public static string? SignerSubject(string file)
    {
        if (!File.Exists(file) || !WinTrust.Verify(file)) return null;
        try
        {
#pragma warning disable SYSLIB0057 // no non-obsolete API reads the signer certificate of a signed file
            using var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(file));
#pragma warning restore SYSLIB0057
            return cert.Subject;
        }
        catch (System.Security.Cryptography.CryptographicException) { return null; }
    }

    private static class WinTrust
    {
        private static readonly Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

        [StructLayout(LayoutKind.Sequential)]
        private struct FileInfo
        {
            public uint cbStruct;
            public nint pcwszFilePath;
            public nint hFile;
            public nint pgKnownSubject;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Data
        {
            public uint cbStruct;
            public nint pPolicyCallbackData;
            public nint pSIPClientData;
            public uint dwUIChoice;
            public uint fdwRevocationChecks;
            public uint dwUnionChoice;
            public nint pFile;
            public uint dwStateAction;
            public nint hWVTStateData;
            public nint pwszURLReference;
            public uint dwProvFlags;
            public uint dwUIContext;
            public nint pSignatureSettings;
        }

        [DllImport("wintrust.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        private static extern int WinVerifyTrust(nint hwnd, ref Guid action, ref Data data);

        /// <summary>Valid, trusted chain, not tampered. Revocation isn't checked online (works offline).</summary>
        public static bool Verify(string path)
        {
            var name = Marshal.StringToHGlobalUni(path);
            var fileInfo = Marshal.AllocHGlobal(Marshal.SizeOf<FileInfo>());
            try
            {
                Marshal.StructureToPtr(new FileInfo { cbStruct = (uint)Marshal.SizeOf<FileInfo>(), pcwszFilePath = name }, fileInfo, false);
                var data = new Data
                {
                    cbStruct = (uint)Marshal.SizeOf<Data>(), dwUIChoice = 2 /* WTD_UI_NONE */, fdwRevocationChecks = 0 /* WTD_REVOKE_NONE */,
                    dwUnionChoice = 1 /* WTD_CHOICE_FILE */, pFile = fileInfo, dwStateAction = 0,
                };
                var action = GenericVerifyV2;
                return WinVerifyTrust(-1 /* INVALID_HANDLE_VALUE: no UI */, ref action, ref data) == 0;
            }
            finally
            {
                Marshal.FreeHGlobal(fileInfo);
                Marshal.FreeHGlobal(name);
            }
        }
    }
}

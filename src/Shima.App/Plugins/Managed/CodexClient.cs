using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Shima.Plugins;

internal static class CodexClient
{
    // Prefer the registered desktop package. A standalone CLI must be a signed native executable.
    // Never use the working directory, a script shim, a shell or a plugin-provided command.
    internal static string? Find()
    {
        try
        {
            var manager = new Windows.Management.Deployment.PackageManager();
            foreach (var package in manager.FindPackagesForUser("", "OpenAI.Codex_2p2nqsd0c76g0"))
            {
                var candidate = Path.Combine(package.InstalledLocation.Path, "app", "resources", "codex.exe");
                if (File.Exists(candidate)) return candidate;
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or COMException or IOException or InvalidOperationException)
        { Shima.Core.Diag.RecordSwallowed("CodexClient", e); /* Some desktop environments do not expose package enumeration. */ }
        foreach (var part in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
        {
            var folder = part.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(folder) || !char.IsAsciiLetter(folder[0]) || folder[1] != ':') continue;
            var path = Path.Combine(folder, "codex.exe");
            if (!File.Exists(path)) continue;
            try
            {
                if (Trusted(path)) return path;
            }
            catch (Exception e) when (e is CryptographicException or IOException or UnauthorizedAccessException) { Shima.Core.Diag.RecordSwallowed("CodexClient", e); }
        }
        return null;
    }

    private static unsafe bool Trusted(string path)
    {
        var policy = new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
        fixed (char* name = path)
        {
            var file = new FileInfoTrust { Size = (uint)sizeof(FileInfoTrust), Path = (nint)name };
            var data = new TrustData
            {
                Size = (uint)sizeof(TrustData), Ui = 2, UnionChoice = 1, File = (nint)(&file),
                Revocation = 1, Flags = 0x1000 // WTD_REVOKE_WHOLECHAIN, cache-only URL retrieval
            };
            data.Action = 1; // WTD_STATEACTION_VERIFY
            try
            {
                if (WinVerifyTrust(-1, ref policy, ref data) != 0) return false;
                var provider = WTHelperProvDataFromStateData(data.State);
                if (provider == 0) return false;
                var signer = WTHelperGetProvSignerFromChain(provider, 0, false, 0);
                if (signer == 0) return false;
                var leaf = WTHelperGetProvCertFromChain(signer, 0);
                if (leaf == null || leaf->Certificate == 0) return false;
                var publisher = new StringBuilder(256);
                return CertGetNameStringW(leaf->Certificate, 4, 0, 0, publisher, 256) > 1 &&
                    publisher.ToString() is "OpenAI OpCo, LLC" or "OpenAI, L.L.C.";
            }
            finally
            {
                data.Action = 2; // WTD_STATEACTION_CLOSE
                WinVerifyTrust(-1, ref policy, ref data);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProviderCert { public uint Size; public nint Certificate; }
    [DllImport("wintrust.dll")]
    private static extern nint WTHelperProvDataFromStateData(nint state);
    [DllImport("wintrust.dll")]
    private static extern nint WTHelperGetProvSignerFromChain(nint data, uint index, bool counter, uint counterIndex);
    [DllImport("wintrust.dll")]
    private static extern unsafe ProviderCert* WTHelperGetProvCertFromChain(nint signer, uint index);
    [DllImport("crypt32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint CertGetNameStringW(nint context, uint type, uint flags, nint param, StringBuilder name, uint size);

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInfoTrust { public uint Size; public nint Path, Handle, Subject; }
    [StructLayout(LayoutKind.Sequential)]
    private struct TrustData
    {
        public uint Size;
        public nint Policy, Sip;
        public uint Ui, Revocation, UnionChoice;
        public nint File;
        public uint Action;
        public nint State, Url;
        public uint Flags, Context;
        public nint SignatureSettings;
    }
    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern int WinVerifyTrust(nint hwnd, ref Guid policy, ref TrustData data);
}

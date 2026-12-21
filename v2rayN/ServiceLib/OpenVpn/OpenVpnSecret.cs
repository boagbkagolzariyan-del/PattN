namespace ServiceLib.OpenVpn;

/// <summary>
/// PattN-Proton: the OpenVPN password of a profile, as stored in ProfileItem.Password. On Windows it is protected with
/// DPAPI (CurrentUser scope, CryptProtectData): only this Windows user on this machine reads it back, and a backup or a
/// copied database carries no usable password. Elsewhere (the test runner) it is kept as "plain:" base64.
/// </summary>
public static class OpenVpnSecret
{
    private const string DpapiPrefix = "dpapi:";
    private const string PlainPrefix = "plain:";
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("PattN-Proton/openvpn-auth/v1");

    public static string Protect(string? plain)
    {
        if (plain.IsNullOrEmpty())
        {
            return string.Empty;
        }
        var bytes = Encoding.UTF8.GetBytes(plain);
        if (OperatingSystem.IsWindows())
        {
            try
            {
                return DpapiPrefix + Convert.ToBase64String(Dpapi.Protect(bytes, Entropy));
            }
            catch (Exception ex)
            {
                Logging.SaveLog("OpenVpnSecret: DPAPI protect failed", ex);
            }
        }
        return PlainPrefix + Convert.ToBase64String(bytes);
    }

    /// <summary>The password, or empty when there is none or it cannot be read back (another user or machine).</summary>
    public static string Unprotect(string? stored)
    {
        if (stored.IsNullOrEmpty())
        {
            return string.Empty;
        }
        try
        {
            if (stored.StartsWith(DpapiPrefix, StringComparison.Ordinal))
            {
                return OperatingSystem.IsWindows()
                    ? Encoding.UTF8.GetString(Dpapi.Unprotect(Convert.FromBase64String(stored[DpapiPrefix.Length..]), Entropy))
                    : string.Empty;
            }
            if (stored.StartsWith(PlainPrefix, StringComparison.Ordinal))
            {
                return Encoding.UTF8.GetString(Convert.FromBase64String(stored[PlainPrefix.Length..]));
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog("OpenVpnSecret: the stored password cannot be read back", ex);
            return string.Empty;
        }
        // Written by hand or by an older build: taken as it is.
        return stored;
    }

    public static bool IsProtected(string? stored)
    {
        return stored != null && (stored.StartsWith(DpapiPrefix, StringComparison.Ordinal) || stored.StartsWith(PlainPrefix, StringComparison.Ordinal));
    }

    /// <summary>CryptProtectData / CryptUnprotectData, without a package for them.</summary>
    [SupportedOSPlatform("windows")]
    private static class Dpapi
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct DataBlob
        {
            public int cbData;
            public IntPtr pbData;
        }

        private const int CryptProtectUiForbidden = 0x1;

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptProtectData(ref DataBlob pDataIn, string? szDataDescr, ref DataBlob pOptionalEntropy,
            IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, ref DataBlob pDataOut);

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptUnprotectData(ref DataBlob pDataIn, IntPtr ppszDataDescr, ref DataBlob pOptionalEntropy,
            IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, ref DataBlob pDataOut);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr hMem);

        public static byte[] Protect(byte[] data, byte[] entropy)
        {
            return Run(data, entropy, true);
        }

        public static byte[] Unprotect(byte[] data, byte[] entropy)
        {
            return Run(data, entropy, false);
        }

        private static byte[] Run(byte[] data, byte[] entropy, bool protect)
        {
            var input = Pin(data);
            var ent = Pin(entropy);
            var output = new DataBlob();
            try
            {
                var ok = protect
                    ? CryptProtectData(ref input, "PattN-Proton", ref ent, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, ref output)
                    : CryptUnprotectData(ref input, IntPtr.Zero, ref ent, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, ref output);
                if (!ok)
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                }
                var result = new byte[output.cbData];
                Marshal.Copy(output.pbData, result, 0, output.cbData);
                return result;
            }
            finally
            {
                Marshal.FreeHGlobal(input.pbData);
                Marshal.FreeHGlobal(ent.pbData);
                if (output.pbData != IntPtr.Zero)
                {
                    LocalFree(output.pbData);
                }
            }
        }

        private static DataBlob Pin(byte[] bytes)
        {
            var ptr = Marshal.AllocHGlobal(Math.Max(1, bytes.Length));
            Marshal.Copy(bytes, 0, ptr, bytes.Length);
            return new DataBlob { cbData = bytes.Length, pbData = ptr };
        }
    }
}

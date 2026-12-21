namespace ServiceLib.OpenVpn;

/// <summary>
/// PattN-Proton: finds openvpn.exe (an installed OpenVPN: the registry, Program Files), and the official OpenVPN
/// community MSI bundled in bin\openvpn, which installs it with its TAP-Windows6 driver in one step. OpenVPN 2.7 has no
/// wintun, and socks-proxy turns DCO off, so tap-windows6 is the adapter the chain runs on.
/// </summary>
public static class OpenVpnLocator
{
    /// <summary>The MSI's features: the core, its service, and both drivers (TAP-Windows6 is what socks-proxy needs).</summary>
    public const string MsiFeatures = "ADDLOCAL=OpenVPN,OpenVPN.Service,Drivers,Drivers.TAPWindows6,Drivers.OvpnDco";

    /// <summary>bin\openvpn beside the program, where the release puts the MSI.</summary>
    public static string BundleDir => Path.Combine(Utils.GetBaseDirectory("bin"), "openvpn");

    /// <summary>Where a run's rewritten profile, auth file and log go.</summary>
    public static string RunDir
    {
        get
        {
            var dir = Path.Combine(Utils.GetBinConfigPath(), "openvpn");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string? Find()
    {
        if (Environment.GetEnvironmentVariable("PATTN_OPENVPN_EXE") is { Length: > 0 } forced && File.Exists(forced))
        {
            return forced;
        }
        if (!OperatingSystem.IsWindows())
        {
            foreach (var p in new[] { "/usr/sbin/openvpn", "/usr/bin/openvpn", "/usr/local/sbin/openvpn", "/opt/homebrew/sbin/openvpn" })
            {
                if (File.Exists(p))
                {
                    return p;
                }
            }
            return null;
        }
        var fromReg = FromRegistry();
        if (fromReg != null && File.Exists(fromReg))
        {
            return fromReg;
        }
        foreach (var root in new[] { Environment.GetEnvironmentVariable("ProgramW6432"), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) })
        {
            if (root.IsNullOrEmpty())
            {
                continue;
            }
            var p = Path.Combine(root, "OpenVPN", "bin", "openvpn.exe");
            if (File.Exists(p))
            {
                return p;
            }
        }
        var bundled = Path.Combine(BundleDir, "openvpn.exe");
        return File.Exists(bundled) ? bundled : null;
    }

    [SupportedOSPlatform("windows")]
    private static string? FromRegistry()
    {
        try
        {
            using var key = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry64)
                .OpenSubKey(@"SOFTWARE\OpenVPN");
            return key?.GetValue("exe_path") as string;
        }
        catch
        {
            return null;
        }
    }

    public static string? BundledMsi()
    {
        try
        {
            return Directory.Exists(BundleDir)
                ? Directory.GetFiles(BundleDir, "OpenVPN-*.msi").OrderByDescending(x => x, StringComparer.OrdinalIgnoreCase).FirstOrDefault()
                : null;
        }
        catch
        {
            return null;
        }
    }

    public static async Task<string?> VersionAsync(string exe)
    {
        try
        {
            var psi = new ProcessStartInfo(exe, "--version")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var p = Process.Start(psi)!;
            var o = await p.StandardOutput.ReadToEndAsync();
            await p.WaitForExitAsync();
            var m = Regex.Match(o, @"OpenVPN (\d+\.\d+\.\d+)");
            return m.Success ? m.Groups[1].Value : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Installs the bundled MSI silently (core, service, TAP-Windows6 and DCO drivers, no GUI). From a process that is not
    /// elevated, msiexec is started with the "runas" verb, so Windows asks the user (UAC). The exit code of msiexec;
    /// 0 or 3010 (restart recommended) is success; -1 when it could not be started.
    /// </summary>
    public static async Task<int> InstallMsiAsync(string msi, Func<string, Task>? log)
    {
        var logFile = Path.Combine(RunDir, "openvpn-msi.log");
        var args = $"/i \"{msi}\" {MsiFeatures} /qn /norestart /l*v \"{logFile}\"";
        if (log != null)
        {
            await log("msiexec " + args);
        }
        try
        {
            var elevated = !OperatingSystem.IsWindows() || Utils.IsAdministrator();
            var psi = new ProcessStartInfo("msiexec.exe", args)
            {
                UseShellExecute = !elevated,
                CreateNoWindow = true,
                Verb = elevated ? string.Empty : "runas",
            };
            using var p = Process.Start(psi);
            if (p == null)
            {
                return -1;
            }
            await p.WaitForExitAsync();
            if (log != null)
            {
                await log("msiexec exit code " + p.ExitCode + (p.ExitCode == 3010 ? " (restart recommended)" : ""));
            }
            return p.ExitCode;
        }
        catch (Exception ex)
        {
            // The user said no to UAC (ERROR_CANCELLED), or msiexec is missing.
            Logging.SaveLog("OpenVpnLocator: the OpenVPN installer could not run", ex);
            if (log != null)
            {
                await log(ex.Message);
            }
            return -1;
        }
    }
}

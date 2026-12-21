// PattN-Proton chain test: runs PattN's own chain code (ServiceLib: AetherCoreManager, CoreManager, OpenVpnChainRunner,
// OpenVpnChainManager) end to end, as the main window does when an OpenVPN profile is connected:
//   WARP MASQUE keys -> an Aether profile (PattN defaults, MASQUE) started by CoreManager (Xray + aether) -> its SOCKS
//   verified with a real HTTPS request -> OpenVPN through that SOCKS to Proton, with DUMMY credentials.
// The expected end is AUTH_FAILED from Proton's server: it proves the TCP connection, the TLS handshake and the auth
// exchange all went through the chain. Run from a folder whose bin\ holds PattN's bin (aether, xray).
//   usage: PattN.ChainTest live <proton.ovpn> [h2|h3]
using System.Net;
using ServiceLib;
using ServiceLib.Aether;
using ServiceLib.Common;
using ServiceLib.Enums;
using ServiceLib.Handler.Data;
using ServiceLib.Manager;
using ServiceLib.Models.Entities;
using ServiceLib.OpenVpn;

var failures = 0;
void Check(bool ok, string what)
{
    Console.WriteLine((ok ? "PASS " : "FAIL ") + what);
    if (!ok)
    {
        failures++;
    }
}
void Log(string line)
{
    Console.WriteLine("  | " + (line.Length > 220 ? line[..220] : line));
}

if (args.Length < 2 || args[0] != "live")
{
    Console.WriteLine("usage: PattN.ChainTest live <proton.ovpn> [h2|h3]");
    return 2;
}
var ovpnPath = args[1];
var transport = args.Length > 2 ? args[2] : "h2";

Console.WriteLine("== 0. PattN environment in " + Utils.StartupPath());
Check(AppManager.Instance.InitApp(), "InitApp");
AppManager.Instance.InitComponents();
var config = ConfigTextHandler.Config;
config.TunModeItem.EnableTun = false;
var sawVerify = false;
var sawPeer = false;
var sawAuthFailed = false;
var sawSocks = false;
await CoreManager.Instance.Init(config, async (_, msg) =>
{
    foreach (var line in (msg ?? "").Split('\n'))
    {
        if (line.Contains("VERIFY OK", StringComparison.Ordinal)) sawVerify = true;
        if (line.Contains("Peer Connection Initiated", StringComparison.Ordinal)) sawPeer = true;
        if (line.Contains("AUTH_FAILED", StringComparison.Ordinal)) sawAuthFailed = true;
        if (line.Contains("socks-proxy", StringComparison.OrdinalIgnoreCase) || line.Contains("SOCKS proxy", StringComparison.OrdinalIgnoreCase)) sawSocks = true;
        Log(line.TrimEnd());
    }
    await Task.CompletedTask;
});
Check(File.Exists(Path.Combine(AetherBinaries.Folder, OperatingSystem.IsWindows() ? "aether.exe" : "aether")), "aether core present in " + AetherBinaries.Folder);
var ovpnExe = OpenVpnLocator.Find();
Check(ovpnExe != null, "openvpn found: " + ovpnExe);
if (ovpnExe != null)
{
    Console.WriteLine("  openvpn version " + await OpenVpnLocator.VersionAsync(ovpnExe));
}

Console.WriteLine("== 1. WARP MASQUE keys (PattN's key run)");
var keySettings = new AetherKeysSettings { Kind = AetherKeyKind.Masque };
var keys = await AetherIdentityManager.RenewAsync(AetherKeyKind.Masque, AetherKeys.RunArguments(keySettings), keySettings.Exit, Log);
Check(keys is { Count: > 0 }, "MASQUE keys registered: " + (keys == null ? "none" : string.Join(", ", keys.Select(k => Path.GetFileName(k.File)))));

Console.WriteLine("== 2. Profiles: an Aether profile (MASQUE, " + transport + ") and the OpenVPN profile chained through it");
var aether = new ProfileItem { ConfigType = EConfigType.Aether, Remarks = "ci-aether", Subid = "", IsSub = false };
aether.SetProtocolExtra(aether.GetProtocolExtra() with { AetherProtocol = "masque", AetherTransport = transport });
await ConfigDbHandler.AddAetherServer(aether);
var ovpn = OpenVpnProfiles.FromOvpn(await File.ReadAllTextAsync(ovpnPath), "ci-proton", "");
Check(ovpn != null, "the .ovpn file reads as an OpenVPN profile");
if (ovpn == null)
{
    return 1;
}
ovpn.Username = "dummy-user";
ovpn.Password = "dummy-pass";
ovpn.SetProtocolExtra(ovpn.GetProtocolExtra() with { OvpnUpstream = aether.IndexId });
await ConfigDbHandler.AddOpenVpnServer(ovpn);
var stored = await ConfigDbQuery.GetProfileItem(ovpn.IndexId);
Check(stored != null && OpenVpnSecret.IsProtected(stored.Password) && !stored.Password.Contains("dummy-pass"), "password stored protected (" + stored?.Password[..6] + "...)");
Check(stored != null && OpenVpnSecret.Unprotect(stored.Password) == "dummy-pass", "password reads back");
await ConfigTextHandler.SetDefaultServerIndex(ovpn.IndexId);

Console.WriteLine("== 3. Connect the chain (expect AUTH_FAILED for the dummy credentials)");
string? warpTrace = null;
var chain = await OpenVpnChainRunner.ConnectAsync(config, stored!, async session =>
{
    var outcome = await AetherCoreManager.Instance.AwaitWarmUpAsync(session);
    Console.WriteLine("  aether warm-up: " + outcome + ", SOCKS port " + session.Port);
    if (outcome != AetherWarmUpOutcome.Listening)
    {
        return false;
    }
    using var handler = new HttpClientHandler { Proxy = new WebProxy("socks5://127.0.0.1:" + session.Port), UseProxy = true };
    using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
    for (var i = 0; i < 3 && warpTrace == null; i++)
    {
        try
        {
            var trace = await http.GetStringAsync("https://www.cloudflare.com/cdn-cgi/trace");
            warpTrace = string.Join(" ", trace.Split('\n').Where(l => l.StartsWith("ip=") || l.StartsWith("loc=") || l.StartsWith("warp=")));
        }
        catch (Exception ex)
        {
            Console.WriteLine("  trace through SOCKS failed: " + ex.Message);
        }
    }
    return true;
}, async m => Log("[chain] " + m));
Console.WriteLine("  outcome: " + chain.Start.Outcome + " - " + chain.Start.Message);
Check(warpTrace != null, "Aether SOCKS carried a real HTTPS request: " + warpTrace);
Check(chain.SocksPort != null, "OpenVPN dialled through the Aether SOCKS port " + chain.SocksPort);
Check(sawVerify, "OpenVPN verified Proton's TLS certificate through the chain (VERIFY OK)");
Check(sawPeer, "OpenVPN peer connection initiated through the chain");
Check(chain.Start.Outcome == OpenVpnOutcome.AuthFailed && sawAuthFailed, "Proton answered AUTH_FAILED for the dummy credentials");

Console.WriteLine("== 4. Clean up");
await CoreManager.Instance.CoreStop();
await Task.Delay(1000);
Check(!OpenVpnChainManager.Instance.IsActive, "OpenVPN not running");
Check(!AetherCoreManager.Instance.IsRunning, "Aether session stopped");
Check(!Directory.GetFiles(OpenVpnLocator.RunDir, "auth-*.txt").Any(), "temporary auth file deleted");
Console.WriteLine(failures == 0 ? "ALL PASS" : failures + " FAILED");
return failures == 0 ? 0 : 1;

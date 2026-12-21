namespace ServiceLib.OpenVpn;

/// <summary>PattN-Proton: how a chain connect ended, and through which Aether profile.</summary>
public sealed record OpenVpnChainResult(OpenVpnStartResult Start, ProfileItem? Upstream, int? SocksPort);

/// <summary>
/// PattN-Proton: connects an OpenVPN profile as one chain: the Aether profile it is chained through runs as any profile
/// does (CoreManager.LoadCore: Xray and the Aether core), and once the Aether core carries traffic, OpenVPN starts through
/// the core's own loopback SOCKS listener, with the core's endpoints routed around its tunnel. Anything that keeps the
/// chain from coming up stops the cores again. The main window and the CI chain test run this same code.
/// </summary>
public static class OpenVpnChainRunner
{
    /// <param name="awaitAether">Waits for the Aether session to carry traffic; true once it does.</param>
    /// <param name="say">Messages for the user (the message view).</param>
    public static async Task<OpenVpnChainResult> ConnectAsync(Config config, ProfileItem profile, Func<AetherSession, Task<bool>> awaitAether,
        Func<string, Task> say, CancellationToken ct = default)
    {
        var (upstream, direct) = await OpenVpnProfiles.ResolveUpstreamAsync(profile);
        int? socksPort = null;
        var bypassHosts = new List<string>();
        if (direct)
        {
            await CoreManager.Instance.CoreStop();
        }
        else
        {
            if (upstream == null)
            {
                await CoreManager.Instance.CoreStop();
                return Failed(ResUI.MsgOpenVpnNoAether, null);
            }
            await say(string.Format(ResUI.MsgOpenVpnStartingAether, upstream.Remarks));
            OpenVpnChainManager.Instance.ResetEdges();
            var allResult = await CoreConfigContextBuilder.BuildAll(config, upstream);
            if (!allResult.Success)
            {
                var why = string.Join(Environment.NewLine, allResult.CombinedValidatorResult.Errors);
                await CoreManager.Instance.CoreStop();
                return Failed(string.Format(ResUI.MsgOpenVpnAetherFailed, upstream.Remarks) + (why.IsNullOrEmpty() ? "" : Environment.NewLine + why), upstream);
            }
            await CoreManager.Instance.LoadCore(allResult.MainResult.Context, allResult.PreSocksResult?.Context);
            var session = AetherCoreManager.Instance.Session;
            if (session == null || !await awaitAether(session))
            {
                await CoreManager.Instance.CoreStop();
                return Failed(string.Format(ResUI.MsgOpenVpnAetherFailed, upstream.Remarks), upstream);
            }
            socksPort = session.Port;
            if (upstream.Address.IsNotEmpty())
            {
                bypassHosts.Add(upstream.Address);
            }
            await say(string.Format(ResUI.MsgOpenVpnChainVia, upstream.Remarks, socksPort));
        }

        // OpenVPN carries all traffic; the system proxy would send it around the OpenVPN server.
        await SysProxyHandler.UpdateSysProxy(config, true);
        var result = await OpenVpnChainManager.Instance.StartAsync(profile, socksPort, bypassHosts, ct);
        if (result.Outcome != OpenVpnOutcome.Connected)
        {
            await CoreManager.Instance.CoreStop();
        }
        return new OpenVpnChainResult(result, upstream, socksPort);
    }

    private static OpenVpnChainResult Failed(string message, ProfileItem? upstream)
    {
        return new OpenVpnChainResult(new OpenVpnStartResult(OpenVpnOutcome.Failed, message), upstream, null);
    }
}

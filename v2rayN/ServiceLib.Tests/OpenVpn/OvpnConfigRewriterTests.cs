namespace ServiceLib.Tests.OpenVpn;

// PattN-Proton: the .ovpn rewriter of the Aether -> OpenVPN chain. The profiles are shaped as Proton's free-tier
// downloads from account.protonvpn.com are (the CA and key are placeholders).
public class OvpnConfigRewriterTests
{
    private const string ProtonUdp = """
        # ==============================================================================
        # Copyright (c) 2023 Proton AG (Switzerland)
        # ==============================================================================
        client
        dev tun
        proto udp

        remote 185.107.44.200 80
        remote 185.107.44.200 51820
        remote 212.92.104.209 4569
        remote 212.92.104.209 1194
        remote-random
        resolv-retry infinite
        nobind
        cipher AES-256-GCM
        setenv CLIENT_CERT 0
        tun-mtu 1500
        mssfix 0
        persist-key
        persist-tun
        reneg-sec 0
        remote-cert-tls server
        auth-user-pass
        pull
        fast-io
        script-security 2
        up /etc/openvpn/update-resolv-conf
        down /etc/openvpn/update-resolv-conf
        <ca>
        -----BEGIN CERTIFICATE-----
        MIIFnTCCA4WgAwIBAgIUCI574SM3Lyh47GyNl0WAOYrqb5QwDQYJKoZIhvcNAQEL
        -----END CERTIFICATE-----
        </ca>
        <tls-crypt>
        -----BEGIN OpenVPN Static key V1-----
        6acef03f62675b4b1bbd03e53b187727
        -----END OpenVPN Static key V1-----
        </tls-crypt>
        """;

    private const string ProtonTcp = """
        client
        dev tun
        proto tcp

        remote 62.112.9.164 8443
        remote 212.92.104.209 443
        remote 190.2.132.124 7770
        remote-random
        auth-user-pass
        <ca>
        -----BEGIN CERTIFICATE-----
        AAAA
        -----END CERTIFICATE-----
        </ca>
        """;

    private static OvpnRewriteOptions Options(int? socks = 40000)
    {
        return new OvpnRewriteOptions
        {
            SocksPort = socks,
            AuthFile = @"C:\PattN\binConfigs\openvpn\auth-1.txt",
            Bypass = [("162.159.198.1", "255.255.255.255"), .. OvpnConfigRewriter.WarpRanges],
            ManagementPort = 45678,
            ManagementPasswordFile = @"C:\PattN\binConfigs\openvpn\mgmt-1.txt",
            Windows = true,
        };
    }

    private static List<string> LinesOf(string config)
    {
        return config.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
    }

    [Test]
    public async Task AUdpProfileIsMovedToTcp443OnTheSameServers()
    {
        var r = OvpnConfigRewriter.Rewrite(ProtonUdp, Options());
        await r.WasUdp.Should().BeTrue();
        var lines = LinesOf(r.Config);
        await lines.Should().Contain("proto tcp-client");
        await lines.Should().NotContain("proto udp");
        await lines.Where(l => l.StartsWith("remote ", StringComparison.Ordinal)).ToList().Should()
            .BeEquivalentTo(new List<string> { "remote 185.107.44.200 443", "remote 212.92.104.209 443" });
        // UDP-only directives go
        await lines.Should().NotContain("fast-io");
    }

    [Test]
    public async Task ATcpProfileKeepsItsTcpRemotesAndPorts()
    {
        var r = OvpnConfigRewriter.Rewrite(ProtonTcp, Options());
        await r.WasUdp.Should().BeFalse();
        await r.Remotes.Select(x => x.Host + ":" + x.Port).ToList().Should()
            .BeEquivalentTo(new List<string> { "62.112.9.164:8443", "212.92.104.209:443", "190.2.132.124:7770" });
    }

    [Test]
    public async Task TheChainDirectivesAreAdded()
    {
        var lines = LinesOf(OvpnConfigRewriter.Rewrite(ProtonUdp, Options()).Config);
        await lines.Should().Contain("socks-proxy 127.0.0.1 40000");
        await lines.Should().Contain("auth-user-pass \"C:\\\\PattN\\\\binConfigs\\\\openvpn\\\\auth-1.txt\"");
        await lines.Should().Contain("auth-nocache");
        await lines.Should().Contain("auth-retry none");
        await lines.Should().Contain("route 162.159.198.1 255.255.255.255 net_gateway");
        await lines.Should().Contain("route 162.159.192.0 255.255.240.0 net_gateway");
        await lines.Should().Contain("route 188.114.96.0 255.255.240.0 net_gateway");
        await lines.Should().Contain("disable-dco");
        await lines.Should().Contain("block-outside-dns");
        await lines.Should().Contain("management 127.0.0.1 45678 \"C:\\\\PattN\\\\binConfigs\\\\openvpn\\\\mgmt-1.txt\"");
        await lines.Count(l => l == "verb 3").Should().BeEqualTo(1);
    }

    [Test]
    public async Task UnsafeAndConflictingDirectivesAreDropped()
    {
        var lines = LinesOf(OvpnConfigRewriter.Rewrite(ProtonUdp, Options()).Config);
        await lines.Should().NotContain("script-security 2");
        await lines.Should().NotContain("up /etc/openvpn/update-resolv-conf");
        await lines.Should().NotContain("down /etc/openvpn/update-resolv-conf");
        await lines.Should().NotContain("auth-user-pass");
        await lines.Count(l => l.StartsWith("auth-user-pass", StringComparison.Ordinal)).Should().BeEqualTo(1);
    }

    [Test]
    public async Task InlineBlocksAndOtherDirectivesAreKept()
    {
        var config = OvpnConfigRewriter.Rewrite(ProtonUdp, Options()).Config;
        await config.Should().Contain("<ca>\n-----BEGIN CERTIFICATE-----\nMIIFnTCCA4WgAwIBAgIUCI574SM3Lyh47GyNl0WAOYrqb5QwDQYJKoZIhvcNAQEL\n-----END CERTIFICATE-----\n</ca>");
        await config.Should().Contain("<tls-crypt>");
        await config.Should().Contain("remote-cert-tls server");
        await config.Should().Contain("cipher AES-256-GCM");
        await config.Should().Contain("setenv CLIENT_CERT 0");
        await LinesOf(config).Count(l => l == "client").Should().BeEqualTo(1);
    }

    [Test]
    public async Task ADirectRunHasNoProxyAndNoWindowsDirectivesOffWindows()
    {
        var o = new OvpnRewriteOptions { SocksPort = null, AuthFile = "/tmp/a", Windows = false };
        var lines = LinesOf(OvpnConfigRewriter.Rewrite(ProtonTcp, o).Config);
        await lines.Any(l => l.StartsWith("socks-proxy", StringComparison.Ordinal)).Should().BeFalse();
        await lines.Should().NotContain("block-outside-dns");
        await lines.Any(l => l.StartsWith("management", StringComparison.Ordinal)).Should().BeFalse();
    }

    [Test]
    public async Task InlineAuthAndConnectionBlocksAreNotCarried()
    {
        const string text = """
            client
            remote 1.2.3.4 443 tcp
            <auth-user-pass>
            someone
            secret
            </auth-user-pass>
            <connection>
            remote 5.6.7.8 1194 udp
            </connection>
            """;
        var config = OvpnConfigRewriter.Rewrite(text, Options()).Config;
        await config.Should().NotContain("secret");
        await config.Should().NotContain("<connection>");
        await config.Should().NotContain("5.6.7.8");
        await config.Should().Contain("remote 1.2.3.4 443");
    }

    [Test]
    public async Task CrLfAndBomAreRead()
    {
        var text = "\uFEFFclient\r\nproto tcp\r\nremote example.com 443\r\n<ca>\r\nX\r\n</ca>\r\n";
        await OvpnConfigRewriter.LooksLikeOvpn(text).Should().BeTrue();
        var r = OvpnConfigRewriter.Rewrite(text, Options());
        await r.Remotes.Single().Should().BeEqualTo(new OvpnRemote("example.com", 443, null));
        await r.Config.Should().NotContain("\r");
    }

    [Test]
    public async Task ARemoteProtoOverridesTheDefault()
    {
        const string text = "client\nproto udp\nremote a.example 1194\nremote b.example 443 tcp\n";
        var r = OvpnConfigRewriter.Rewrite(text, Options());
        await r.WasUdp.Should().BeFalse();
        await r.Remotes.Select(x => x.Host).ToList().Should().BeEquivalentTo(new List<string> { "b.example" });
    }

    [Test]
    public async Task AProfileWithoutRemoteIsRefused()
    {
        await OvpnConfigRewriter.LooksLikeOvpn("client\ndev tun\n").Should().BeFalse();
        var threw = false;
        try
        {
            OvpnConfigRewriter.Rewrite("client\ndev tun\n", Options());
        }
        catch (InvalidDataException)
        {
            threw = true;
        }
        await threw.Should().BeTrue();
    }

    [Test]
    public async Task OtherTextIsNotTakenForAProfile()
    {
        await OvpnConfigRewriter.LooksLikeOvpn("vless://abc@1.2.3.4:443?type=tcp#x").Should().BeFalse();
        await OvpnConfigRewriter.LooksLikeOvpn("[Interface]\nPrivateKey=x\n[Peer]\nEndpoint=1.2.3.4:51820").Should().BeFalse();
        await OvpnConfigRewriter.LooksLikeOvpn(null).Should().BeFalse();
        await OvpnConfigRewriter.LooksLikeOvpn(ProtonUdp).Should().BeTrue();
    }

    [Test]
    public async Task RemotesAreCapped()
    {
        var text = "client\nproto tcp\n" + string.Join("\n", Enumerable.Range(1, 40).Select(i => $"remote 10.0.0.{i} 443"));
        var r = OvpnConfigRewriter.Rewrite(text, Options());
        await r.Remotes.Count.Should().BeEqualTo(16);
    }

    [Test]
    public async Task PublicAddressesAreToldFromPrivateOnes()
    {
        await OpenVpnChainManager.IsPublic(IPAddress.Parse("162.159.198.1")).Should().BeTrue();
        await OpenVpnChainManager.IsPublic(IPAddress.Parse("127.0.0.1")).Should().BeFalse();
        await OpenVpnChainManager.IsPublic(IPAddress.Parse("192.168.1.1")).Should().BeFalse();
        await OpenVpnChainManager.IsPublic(IPAddress.Parse("10.2.0.2")).Should().BeFalse();
        await OpenVpnChainManager.IsPublic(IPAddress.Parse("172.20.0.1")).Should().BeFalse();
        await OpenVpnChainManager.IsPublic(IPAddress.Parse("100.64.0.1")).Should().BeFalse();
        await OpenVpnChainManager.IsPublic(IPAddress.Parse("2606:4700::1")).Should().BeFalse();
    }

    [Test]
    public async Task APasswordIsProtectedAndReadBack()
    {
        var stored = OpenVpnSecret.Protect("p@ss wörd");
        await OpenVpnSecret.IsProtected(stored).Should().BeTrue();
        await stored.Should().NotContain("p@ss");
        await OpenVpnSecret.Unprotect(stored).Should().BeEqualTo("p@ss wörd");
        await OpenVpnSecret.Protect("").Should().BeEqualTo("");
        await OpenVpnSecret.Unprotect("").Should().BeEqualTo("");
        await OpenVpnSecret.Unprotect("legacy").Should().BeEqualTo("legacy");
        if (OperatingSystem.IsWindows())
        {
            await stored.Should().StartWith("dpapi:");
        }
    }

    [Test]
    public async Task AProfileIsMadeFromOvpnText()
    {
        var item = OpenVpnProfiles.FromOvpn(ProtonUdp, "NL-FREE#1");
        await (item != null).Should().BeTrue();
        await item!.ConfigType.Should().BeEqualTo(EConfigType.OpenVPN);
        await item.Remarks.Should().BeEqualTo("NL-FREE#1");
        await item.Address.Should().BeEqualTo("185.107.44.200");
        await item.Port.Should().BeEqualTo(0);
        await item.IsValid().Should().BeTrue();
        await item.GetProtocolExtra().OvpnUpstream.Should().BeEqualTo(OpenVpnProfiles.Auto);
        await item.GetSummary().Should().Contain("NL-FREE#1");
        await OpenVpnProfiles.FromOvpn("not a profile", null).Should().BeNull();
    }
}

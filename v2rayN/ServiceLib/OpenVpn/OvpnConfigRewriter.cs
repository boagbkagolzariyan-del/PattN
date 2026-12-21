using System.Globalization;

namespace ServiceLib.OpenVpn;

/// <summary>PattN-Proton: a "remote" line of an .ovpn profile.</summary>
public sealed record OvpnRemote(string Host, int Port, string? Proto);

/// <summary>PattN-Proton: how <see cref="OvpnConfigRewriter.Rewrite" /> rewrites a profile for the chain.</summary>
public sealed class OvpnRewriteOptions
{
    /// <summary>The loopback SOCKS5 port OpenVPN dials through (the Aether core's own listener); null for a direct run.</summary>
    public int? SocksPort { get; init; }

    /// <summary>The auth-user-pass file (two lines, user and password), written for one run.</summary>
    public string AuthFile { get; init; } = "";

    /// <summary>IPv4 hosts or ranges ("ip", "mask") that must leave through the physical gateway, around the tunnel.</summary>
    public List<(string Ip, string Mask)> Bypass { get; init; } = [];

    public int? ManagementPort { get; init; }
    public string? ManagementPasswordFile { get; init; }

    /// <summary>Windows-only directives (disable-dco, block-outside-dns).</summary>
    public bool Windows { get; init; } = OperatingSystem.IsWindows();

    /// <summary>The most remotes kept; OpenVPN tries them in order through the proxy.</summary>
    public int MaxRemotes { get; init; } = 16;
}

public sealed class OvpnRewriteResult
{
    public string Config { get; init; } = "";

    /// <summary>The profile had no TCP remote and was moved to TCP 443 on the same servers.</summary>
    public bool WasUdp { get; init; }

    public List<OvpnRemote> Remotes { get; init; } = [];
}

/// <summary>
/// PattN-Proton: reads an .ovpn profile and rewrites it for the chain PC -> Aether (local SOCKS5) -> OpenVPN TCP: TCP is
/// forced (OpenVPN's socks-proxy carries TCP only; a UDP-only profile goes to TCP 443 on the same servers, which Proton's
/// servers answer), credentials come from a temporary file, the Aether core's own outbound endpoints are routed around the
/// tunnel through the physical gateway so its traffic does not loop, and OpenVPN is stopped through its management port.
/// Ported from AetherProton's OvpnProfile, verified there against Proton's servers.
/// </summary>
public static class OvpnConfigRewriter
{
    /// <summary>Cloudflare's WARP ingress ranges, kept outside the tunnel so that Aether can reconnect and rescan.</summary>
    public static readonly (string Ip, string Mask)[] WarpRanges =
    [
        ("162.159.192.0", "255.255.240.0"), // 162.159.192.0/20: WireGuard and MASQUE endpoints
        ("188.114.96.0", "255.255.240.0"), // 188.114.96.0/20: the other WARP endpoints
    ];

    // Directives always dropped: re-added in the chain's own form, or unsafe/irrelevant for this runner.
    private static readonly HashSet<string> Drop = new(StringComparer.OrdinalIgnoreCase)
    {
        "proto", "remote", "auth-user-pass", "socks-proxy", "socks-proxy-retry", "http-proxy", "http-proxy-option",
        "http-proxy-retry", "management", "management-hold", "management-query-passwords", "log", "log-append",
        "daemon", "script-security", "up", "down", "route-up", "route-pre-down", "ipchange", "tls-verify",
        "windows-driver", "block-outside-dns", "disable-dco", "dev-node", "service", "connect-retry-max",
        "auth-retry", "status", "writepid", "cd", "chroot", "user", "group", "plugin", "learn-address",
        "client-connect", "client-disconnect", "auth-user-pass-verify", "verb", "mute-replay-warnings",
        "explicit-exit-notify", "lport", "bind", "fast-io", "auth-nocache",
    };

    private static readonly string[] InlineTags =
    [
        "ca", "cert", "key", "tls-auth", "tls-crypt", "tls-crypt-v2", "extra-certs", "pkcs12", "secret", "dh", "connection",
        "http-proxy-user-pass", "auth-user-pass",
    ];

    /// <summary>Whether <paramref name="text" /> reads as an OpenVPN client profile (a remote line and a client or CA).</summary>
    public static bool LooksLikeOvpn(string? text)
    {
        if (text.IsNullOrEmpty())
        {
            return false;
        }
        try
        {
            var remotes = ParseRemotes(text, out _);
            if (remotes.Count == 0)
            {
                return false;
            }
            var lower = text.ToLowerInvariant();
            return lower.Contains("<ca>") || Regex.IsMatch(lower, @"(^|\n)\s*(client|tls-client|dev\s+tun|dev\s+tap)\b");
        }
        catch
        {
            return false;
        }
    }

    public static List<OvpnRemote> ParseRemotes(string text, out string defaultProto)
    {
        defaultProto = "udp";
        var remotes = new List<OvpnRemote>();
        foreach (var raw in Lines(text, out _))
        {
            var t = Tokens(raw);
            if (t.Count == 0)
            {
                continue;
            }
            if (t[0].Equals("proto", StringComparison.OrdinalIgnoreCase) && t.Count > 1)
            {
                defaultProto = t[1].ToLowerInvariant();
            }
            if (t[0].Equals("remote", StringComparison.OrdinalIgnoreCase) && t.Count > 1)
            {
                var port = 1194;
                if (t.Count > 2 && int.TryParse(t[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var p) && p is > 0 and < 65536)
                {
                    port = p;
                }
                remotes.Add(new OvpnRemote(t[1], port, t.Count > 3 ? t[3].ToLowerInvariant() : null));
            }
        }
        return remotes;
    }

    public static bool IsTcp(string? proto)
    {
        return proto != null && proto.StartsWith("tcp", StringComparison.OrdinalIgnoreCase);
    }

    public static OvpnRewriteResult Rewrite(string text, OvpnRewriteOptions o)
    {
        var remotes = ParseRemotes(text, out var defProto);
        if (remotes.Count == 0)
        {
            throw new InvalidDataException("The profile has no 'remote' line.");
        }

        var tcp = remotes.Where(r => IsTcp(r.Proto ?? defProto)).ToList();
        var wasUdp = tcp.Count == 0;
        // A UDP profile: Proton's servers answer TCP 443 on the same addresses; other providers may not.
        var use = (wasUdp ? remotes.Select(r => r with { Port = 443 }) : tcp)
            .Select(r => r with { Proto = null })
            .Distinct()
            .Take(o.MaxRemotes)
            .ToList();

        var sb = new StringBuilder();
        sb.Append("# Generated by PattN-Proton at runtime. Chain: PC -> Aether (local SOCKS5) -> OpenVPN (TCP)\n");
        var lines = Lines(text, out var inlineBlocks);
        var hasClient = false;
        foreach (var raw in lines)
        {
            if (raw.StartsWith("\u0000INLINE", StringComparison.Ordinal))
            {
                var block = inlineBlocks[int.Parse(raw[7..], CultureInfo.InvariantCulture)];
                // Never carry an inline <auth-user-pass> or <connection> block.
                if (block.Tag is "auth-user-pass" or "connection")
                {
                    continue;
                }
                sb.Append('<').Append(block.Tag).Append(">\n").Append(block.Body.TrimEnd('\r', '\n')).Append("\n</").Append(block.Tag).Append(">\n");
                continue;
            }
            var t = Tokens(raw);
            if (t.Count == 0)
            {
                continue;
            }
            var key = t[0].TrimStart('-');
            if (Drop.Contains(key))
            {
                continue;
            }
            if (key.Equals("client", StringComparison.OrdinalIgnoreCase) || key.Equals("tls-client", StringComparison.OrdinalIgnoreCase))
            {
                hasClient = true;
            }
            sb.Append(raw.Trim()).Append('\n');
        }
        if (!hasClient)
        {
            sb.Append("client\n");
        }

        sb.Append("\n# --- PattN-Proton chain ---\n");
        sb.Append("proto tcp-client\n");
        foreach (var r in use)
        {
            sb.Append("remote ").Append(r.Host).Append(' ').Append(r.Port.ToString(CultureInfo.InvariantCulture)).Append('\n');
        }
        if (o.SocksPort is { } socks)
        {
            sb.Append("socks-proxy 127.0.0.1 ").Append(socks.ToString(CultureInfo.InvariantCulture)).Append('\n');
        }
        sb.Append("auth-user-pass ").Append(Quote(o.AuthFile)).Append('\n');
        sb.Append("auth-retry none\n");
        sb.Append("auth-nocache\n");
        // The Aether core's own connections must not enter the OpenVPN tunnel, or traffic loops.
        foreach (var (ip, mask) in o.Bypass.Distinct())
        {
            sb.Append("route ").Append(ip).Append(' ').Append(mask).Append(" net_gateway\n");
        }
        if (o.Windows)
        {
            // socks-proxy disables DCO anyway: tap-windows6 is used (OpenVPN 2.7 dropped wintun).
            sb.Append("disable-dco\n");
            sb.Append("block-outside-dns\n");
        }
        if (o.ManagementPort is { } mp)
        {
            sb.Append("management 127.0.0.1 ").Append(mp.ToString(CultureInfo.InvariantCulture));
            if (!o.ManagementPasswordFile.IsNullOrEmpty())
            {
                sb.Append(' ').Append(Quote(o.ManagementPasswordFile!));
            }
            sb.Append('\n');
        }
        sb.Append("verb 3\n");
        return new OvpnRewriteResult { Config = sb.ToString(), WasUdp = wasUdp, Remotes = use };
    }

    private static string Quote(string path)
    {
        return "\"" + path.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }

    private sealed record Inline(string Tag, string Body);

    /// <summary>Splits into logical lines; inline blocks become placeholder lines "\0INLINE{n}".</summary>
    private static List<string> Lines(string text, out List<Inline> blocks)
    {
        blocks = [];
        var result = new List<string>();
        var all = text.Replace("\r\n", "\n").Split('\n');
        for (var i = 0; i < all.Length; i++)
        {
            var l = all[i].Trim().TrimStart('\uFEFF');
            if (l.StartsWith('<') && l.EndsWith('>') && !l.StartsWith("</", StringComparison.Ordinal))
            {
                var tag = l[1..^1].Trim();
                if (InlineTags.Contains(tag, StringComparer.OrdinalIgnoreCase))
                {
                    var body = new StringBuilder();
                    var j = i + 1;
                    for (; j < all.Length; j++)
                    {
                        if (all[j].Trim().Equals("</" + tag + ">", StringComparison.OrdinalIgnoreCase))
                        {
                            break;
                        }
                        body.Append(all[j].TrimEnd('\r')).Append('\n');
                    }
                    blocks.Add(new Inline(tag.ToLowerInvariant(), body.ToString()));
                    result.Add("\u0000INLINE" + (blocks.Count - 1).ToString(CultureInfo.InvariantCulture));
                    i = j;
                    continue;
                }
            }
            if (l.Length == 0 || l.StartsWith('#') || l.StartsWith(';'))
            {
                continue;
            }
            result.Add(l);
        }
        return result;
    }

    private static List<string> Tokens(string line)
    {
        var t = new List<string>();
        var cur = new StringBuilder();
        var q = false;
        foreach (var c in line)
        {
            if (c == '"')
            {
                q = !q;
                continue;
            }
            if (!q && char.IsWhiteSpace(c))
            {
                if (cur.Length > 0)
                {
                    t.Add(cur.ToString());
                    cur.Clear();
                }
                continue;
            }
            if (!q && (c == '#' || c == ';') && cur.Length == 0)
            {
                break;
            }
            cur.Append(c);
        }
        if (cur.Length > 0)
        {
            t.Add(cur.ToString());
        }
        return t;
    }
}

namespace ServiceLib.OpenVpn;

/// <summary>PattN-Proton: an Aether profile an OpenVPN profile can be chained through, as the editor lists it.</summary>
public sealed record OpenVpnUpstreamChoice(string Value, string Label)
{
    public override string ToString()
    {
        return Label;
    }
}

/// <summary>PattN-Proton: OpenVPN profiles, made from .ovpn text, and the Aether profile each is chained through.</summary>
public static class OpenVpnProfiles
{
    /// <summary>The upstream value for a run without Aether (OpenVPN dials the server directly), for testing.</summary>
    public const string Direct = "direct";

    /// <summary>The upstream value for the best Aether profile at connect time (the lowest tested delay, else the first).</summary>
    public const string Auto = "";

    /// <summary>A new OpenVPN profile from .ovpn text; null when the text is not an OpenVPN profile.</summary>
    public static ProfileItem? FromOvpn(string text, string? remarks, string subid = "")
    {
        if (!OvpnConfigRewriter.LooksLikeOvpn(text))
        {
            return null;
        }
        var remotes = OvpnConfigRewriter.ParseRemotes(text, out _);
        var item = new ProfileItem
        {
            ConfigType = EConfigType.OpenVPN,
            Subid = subid,
            IsSub = false,
            Remarks = remarks.IsNullOrEmpty() ? remotes[0].Host : remarks!,
        };
        item.SetProtocolExtra(item.GetProtocolExtra() with { OvpnConfig = text.Replace("\r\n", "\n"), OvpnUpstream = Auto });
        Fill(item);
        return item;
    }

    /// <summary>Sets the columns the list shows from the profile's .ovpn text: the first remote as its address.</summary>
    public static void Fill(ProfileItem item)
    {
        item.ConfigType = EConfigType.OpenVPN;
        item.CoreType = null;
        var text = item.GetProtocolExtra().OvpnConfig ?? string.Empty;
        var remotes = OvpnConfigRewriter.ParseRemotes(text, out _);
        item.Address = remotes.FirstOrDefault()?.Host ?? string.Empty;
        // No port: latency and speed tests, which go through Xray, skip a profile without one.
        item.Port = 0;
        item.Network = string.Empty;
        item.StreamSecurity = string.Empty;
    }

    /// <summary>Remarks for a profile made from the file <paramref name="path" />: its name without the extension.</summary>
    public static string RemarksOfFile(string path)
    {
        return Path.GetFileNameWithoutExtension(path);
    }

    /// <summary>Every Aether profile, in the order of the list.</summary>
    public static async Task<List<ProfileItem>> AetherProfilesAsync()
    {
        var all = await SQLiteHelper.Instance.TableAsync<ProfileItem>().Where(t => t.ConfigType == EConfigType.Aether).ToListAsync();
        return all.OrderBy(t => ProfileExManager.Instance.GetSort(t.IndexId)).ToList();
    }

    /// <summary>The choices of the editor's "chain via" box: automatic, each Aether profile, then direct.</summary>
    public static async Task<List<OpenVpnUpstreamChoice>> UpstreamChoicesAsync()
    {
        var subs = (await ConfigDbQuery.SubItems() ?? []).ToDictionary(s => s.Id, s => s.Remarks);
        var list = new List<OpenVpnUpstreamChoice> { new(Auto, ResUI.TbOpenVpnUpstreamAuto) };
        foreach (var p in await AetherProfilesAsync())
        {
            var label = p.Remarks.IsNullOrEmpty() ? p.IndexId : p.Remarks;
            if (p.Subid.IsNotEmpty() && subs.TryGetValue(p.Subid, out var sub) && sub.IsNotEmpty())
            {
                label += $"  [{sub}]";
            }
            list.Add(new OpenVpnUpstreamChoice(p.IndexId, label));
        }
        list.Add(new OpenVpnUpstreamChoice(Direct, ResUI.TbOpenVpnUpstreamDirect));
        return list;
    }

    /// <summary>
    /// The Aether profile <paramref name="ovpn" /> is chained through: the one it names, or the best one (lowest tested
    /// delay, else the selected one if it is an Aether profile, else the first). Null with <paramref name="direct" /> set
    /// for a direct run; null otherwise when there is no Aether profile.
    /// </summary>
    public static async Task<(ProfileItem? Upstream, bool Direct)> ResolveUpstreamAsync(ProfileItem ovpn)
    {
        var want = ovpn.GetProtocolExtra().OvpnUpstream ?? Auto;
        if (want == Direct)
        {
            return (null, true);
        }
        if (want != Auto && await ConfigDbQuery.GetProfileItem(want) is { ConfigType: EConfigType.Aether } named)
        {
            return (named, false);
        }
        var aether = await AetherProfilesAsync();
        if (aether.Count == 0)
        {
            return (null, false);
        }
        var exs = (await ProfileExManager.Instance.GetProfileExs()).ToDictionary(e => e.IndexId, e => e.Delay);
        var best = aether
            .Select(p => (p, delay: exs.TryGetValue(p.IndexId, out var d) ? d : 0))
            .Where(x => x.delay > 0)
            .OrderBy(x => x.delay)
            .Select(x => x.p)
            .FirstOrDefault();
        return (best ?? aether[0], false);
    }
}

namespace ServiceLib.OpenVpn;

public enum OpenVpnOutcome
{
    Connected,
    AuthFailed,
    Exited,
    Timeout,
    Failed,
}

public sealed record OpenVpnStartResult(OpenVpnOutcome Outcome, string Message, string? ExitIp = null, bool WasUdp = false);

/// <summary>
/// PattN-Proton: runs openvpn.exe on an OpenVPN profile rewritten for the chain (OvpnConfigRewriter), through the local
/// SOCKS of the Aether core PattN runs, and stops it through its management port so it removes its routes and DNS
/// settings. Its output goes to PattN's message view. One OpenVPN runs at a time.
/// </summary>
public sealed class OpenVpnChainManager
{
    private static readonly Lazy<OpenVpnChainManager> _instance = new(() => new OpenVpnChainManager());
    public static OpenVpnChainManager Instance => _instance.Value;

    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(120);
    private const string StateFileName = "openvpn-routes.txt";

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly HashSet<string> _edges = [];
    private Process? _process;
    private int _mgmtPort;
    private string? _mgmtPassword;
    private string? _authFile;
    private string? _mgmtPassFile;
    private bool _stopping;

    private OpenVpnChainManager()
    {
        AetherCoreManager.Instance.SessionOutput += OnAetherLine;
    }

    /// <summary>Where the output and the messages go: CoreManager's message view (notify, message).</summary>
    public Func<bool, string, Task>? Report { get; set; }

    /// <summary>
    /// A yes/no question to the user, set by the Windows app; null where there is no window to ask in, which counts as
    /// no.
    /// </summary>
    public Func<string, Task<bool>>? Confirm { get; set; }

    /// <summary>Whether the app has an editor for OpenVPN profiles (the Windows app).</summary>
    public bool EditorAvailable { get; set; }

    /// <summary>Whether an OpenVPN run is up, or starting.</summary>
    public bool IsActive => _process is { HasExited: false };

    /// <summary>The profile whose OpenVPN runs now.</summary>
    public string? ActiveIndexId { get; private set; }

    /// <summary>Raised when a running OpenVPN exits on its own, with the message the user was told.</summary>
    public event Action<string>? Dropped;

    /// <summary>
    /// Starts OpenVPN for <paramref name="profile" />: through the Aether SOCKS port <paramref name="socksPort" />, or
    /// directly when it is null, with <paramref name="bypassHosts" /> (the Aether profile's pinned endpoint) routed around
    /// the tunnel besides the WARP ranges and the endpoints the Aether core reported. Waits up to two minutes for the
    /// tunnel, then reads the exit IP.
    /// </summary>
    public async Task<OpenVpnStartResult> StartAsync(ProfileItem profile, int? socksPort, IEnumerable<string> bypassHosts, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await StopInGateAsync();
            _stopping = false;
            RecoverLeftovers();

            var exe = OpenVpnLocator.Find();
            if (exe == null)
            {
                return new(OpenVpnOutcome.Failed, ResUI.MsgOpenVpnNotInstalled);
            }
            var user = profile.Username?.Trim() ?? string.Empty;
            var pass = OpenVpnSecret.Unprotect(profile.Password);
            if (user.IsNullOrEmpty() || pass.IsNullOrEmpty())
            {
                return new(OpenVpnOutcome.Failed, ResUI.MsgOpenVpnNoCredentials);
            }
            var text = profile.GetProtocolExtra().OvpnConfig;
            if (text.IsNullOrEmpty())
            {
                return new(OpenVpnOutcome.Failed, ResUI.MsgOpenVpnNoConfig);
            }

            var bypass = new List<(string Ip, string Mask)>();
            if (socksPort != null)
            {
                lock (_edges)
                {
                    foreach (var host in _edges.Concat(bypassHosts))
                    {
                        if (IPAddress.TryParse(host, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork && IsPublic(ip))
                        {
                            bypass.Add((ip.ToString(), "255.255.255.255"));
                        }
                    }
                }
                bypass.AddRange(OvpnConfigRewriter.WarpRanges);
            }

            if (bypass.Count > 0)
            {
                await Say(false, $"OpenVPN: {bypass.Count} Aether endpoint route(s) kept outside the tunnel: "
                                 + string.Join(", ", bypass.Take(6).Select(b => b.Mask == "255.255.255.255" ? b.Ip : b.Ip + "/" + b.Mask))
                                 + (bypass.Count > 6 ? ", ..." : ""));
            }
            var runDir = OpenVpnLocator.RunDir;
            _authFile = WriteSecretFile(runDir, "auth", user + "\n" + pass);
            _mgmtPort = FreeTcpPort();
            _mgmtPassword = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            _mgmtPassFile = WriteSecretFile(runDir, "mgmt", _mgmtPassword);
            OvpnRewriteResult rewritten;
            try
            {
                rewritten = OvpnConfigRewriter.Rewrite(text, new OvpnRewriteOptions
                {
                    SocksPort = socksPort,
                    AuthFile = _authFile,
                    Bypass = bypass,
                    ManagementPort = _mgmtPort,
                    ManagementPasswordFile = _mgmtPassFile,
                });
            }
            catch (InvalidDataException ex)
            {
                CleanupFiles();
                return new(OpenVpnOutcome.Failed, ex.Message);
            }
            if (rewritten.WasUdp)
            {
                await Say(false, ResUI.MsgOpenVpnUdpToTcp);
            }
            var cfg = Path.Combine(runDir, "chain.ovpn");
            await File.WriteAllTextAsync(cfg, rewritten.Config, ct);
            SaveState(runDir, bypass);
            await Say(false, $"OpenVPN: {exe} --config {cfg}");
            await Say(false, string.Format(ResUI.MsgOpenVpnStarting,
                string.Join(", ", rewritten.Remotes.Take(4).Select(r => r.Host + ":" + r.Port)) + (rewritten.Remotes.Count > 4 ? ", ..." : ""),
                socksPort is { } sp ? "127.0.0.1:" + sp : ResUI.TbOpenVpnUpstreamDirect));

            var outcome = await RunAsync(exe, cfg, ct);
            if (outcome != OpenVpnOutcome.Connected)
            {
                await StopInGateAsync();
                return outcome switch
                {
                    OpenVpnOutcome.AuthFailed => new(outcome, ResUI.MsgOpenVpnAuthFailed),
                    OpenVpnOutcome.Timeout => new(outcome, ResUI.MsgOpenVpnTimeout),
                    _ => new(outcome, ResUI.MsgOpenVpnExited),
                };
            }
            ActiveIndexId = profile.IndexId;

            await Task.Delay(1500, ct);
            var exitIp = await ExitIpAsync(ct);
            var msg = exitIp != null ? string.Format(ResUI.MsgOpenVpnConnected, exitIp) : ResUI.MsgOpenVpnConnectedNoIp;
            await Say(true, msg);
            return new(OpenVpnOutcome.Connected, msg, exitIp, rewritten.WasUdp);
        }
        catch (Exception ex)
        {
            Logging.SaveLog("OpenVpnChainManager", ex);
            await StopInGateAsync();
            return new(OpenVpnOutcome.Failed, ex.Message);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Stops OpenVPN, if it runs: SIGTERM over the management port, then a kill as the last resort.</summary>
    public async Task StopAsync()
    {
        await _gate.WaitAsync();
        try
        {
            await StopInGateAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Blocks up to ten seconds, for the app's exit.</summary>
    public void StopBlocking()
    {
        try
        {
            Task.Run(StopAsync).Wait(TimeSpan.FromSeconds(10));
        }
        catch
        {
            // Exiting anyway.
        }
    }

    private async Task<OpenVpnOutcome> RunAsync(string exe, string cfg, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<OpenVpnOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(cfg)!,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add("--config");
        psi.ArgumentList.Add(cfg);
        var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        void OnLine(string? line)
        {
            if (line == null)
            {
                return;
            }
            _ = Say(false, "openvpn: " + line);
            if (line.Contains("Initialization Sequence Completed", StringComparison.Ordinal))
            {
                tcs.TrySetResult(OpenVpnOutcome.Connected);
            }
            else if (line.Contains("AUTH_FAILED", StringComparison.Ordinal) || line.Contains("auth-failure", StringComparison.Ordinal))
            {
                tcs.TrySetResult(OpenVpnOutcome.AuthFailed);
            }
        }
        p.OutputDataReceived += (_, e) => OnLine(e.Data);
        p.ErrorDataReceived += (_, e) => OnLine(e.Data);
        p.Exited += (_, _) =>
        {
            tcs.TrySetResult(OpenVpnOutcome.Exited);
            OnExited(p);
        };
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        _process = p;
        if (OperatingSystem.IsWindows())
        {
            // The job object ends OpenVPN with PattN, as it ends the cores.
            CoreManager.Instance.AddProcessJob(p);
        }
        using var reg = ct.Register(() => tcs.TrySetResult(OpenVpnOutcome.Failed));
        var done = await Task.WhenAny(tcs.Task, Task.Delay(ConnectTimeout, ct).ContinueWith(_ => { }, TaskScheduler.Default));
        return done == tcs.Task ? tcs.Task.Result : OpenVpnOutcome.Timeout;
    }

    private void OnExited(Process p)
    {
        if (_stopping || !ReferenceEquals(p, _process) || ActiveIndexId == null)
        {
            return;
        }
        _ = Task.Run(async () =>
        {
            var msg = ResUI.MsgOpenVpnDropped;
            await Say(true, msg);
            await StopAsync();
            Dropped?.Invoke(msg);
        });
    }

    private async Task StopInGateAsync()
    {
        _stopping = true;
        ActiveIndexId = null;
        var p = _process;
        _process = null;
        if (p != null)
        {
            try
            {
                if (!p.HasExited)
                {
                    await SendSigTermAsync();
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                    try
                    {
                        await p.WaitForExitAsync(cts.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        p.Kill(true);
                    }
                    await Say(false, ResUI.MsgOpenVpnStopped);
                }
            }
            catch (Exception ex)
            {
                Logging.SaveLog("OpenVpnChainManager: stop", ex);
            }
            p.Dispose();
        }
        CleanupFiles();
        CleanupRoutes(LoadState());
        try
        {
            File.Delete(Path.Combine(OpenVpnLocator.RunDir, StateFileName));
            File.Delete(Path.Combine(OpenVpnLocator.RunDir, "chain.ovpn"));
        }
        catch
        {
            // Gone already.
        }
    }

    private async Task SendSigTermAsync()
    {
        try
        {
            using var c = new TcpClient();
            var connect = c.ConnectAsync(Global.Loopback, _mgmtPort);
            if (await Task.WhenAny(connect, Task.Delay(1500)) == connect && c.Connected)
            {
                var s = c.GetStream();
                if (!_mgmtPassword.IsNullOrEmpty())
                {
                    await s.WriteAsync(Encoding.ASCII.GetBytes(_mgmtPassword + "\r\n"));
                    await Task.Delay(300);
                }
                await s.WriteAsync(Encoding.ASCII.GetBytes("signal SIGTERM\r\n"));
                await s.FlushAsync();
                await Task.Delay(300);
            }
        }
        catch
        {
            // Killed below then.
        }
    }

    private void OnAetherLine(string line)
    {
        // Every public IPv4 endpoint the Aether core names (candidate ok IP:PORT, using cloudflare edge IP:PORT, ...)
        // is one its traffic may go to; it is routed around the tunnel on the next start.
        foreach (Match m in Regex.Matches(line, @"(?<![\d.])(\d{1,3}(?:\.\d{1,3}){3}):\d{1,5}\b"))
        {
            if (IPAddress.TryParse(m.Groups[1].Value, out var ip) && IsPublic(ip))
            {
                lock (_edges)
                {
                    if (_edges.Count < 256)
                    {
                        _edges.Add(ip.ToString());
                    }
                }
            }
        }
    }

    /// <summary>Forgets the endpoints the last Aether session reported, when a new session starts.</summary>
    public void ResetEdges()
    {
        lock (_edges)
        {
            _edges.Clear();
        }
    }

    public static bool IsPublic(IPAddress ip)
    {
        if (ip.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }
        var b = ip.GetAddressBytes();
        return !(b[0] is 0 or 10 or 127 or >= 224
                 || (b[0] == 100 && b[1] >= 64 && b[1] < 128)
                 || (b[0] == 169 && b[1] == 254)
                 || (b[0] == 172 && b[1] >= 16 && b[1] < 32)
                 || (b[0] == 192 && b[1] == 168));
    }

    private static async Task<string?> ExitIpAsync(CancellationToken ct)
    {
        using var handler = new SocketsHttpHandler { UseProxy = false };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
        for (var i = 0; i < 3; i++)
        {
            try
            {
                var trace = await http.GetStringAsync("https://www.cloudflare.com/cdn-cgi/trace", ct);
                var kv = trace.Split('\n').Select(l => l.Split('=', 2)).Where(a => a.Length == 2).ToDictionary(a => a[0], a => a[1].Trim());
                if (kv.TryGetValue("ip", out var ip))
                {
                    return kv.TryGetValue("loc", out var loc) ? $"{ip} ({loc})" : ip;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                await Task.Delay(1000, ct);
            }
        }
        return null;
    }

    private async Task Say(bool notify, string msg)
    {
        if (Report is { } report)
        {
            await report(notify, msg);
        }
    }

    private static int FreeTcpPort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private static string WriteSecretFile(string dir, string kind, string content)
    {
        var path = Path.Combine(dir, $"{kind}-{Guid.NewGuid():N}.txt");
        using (var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        using (var w = new StreamWriter(fs, new UTF8Encoding(false)))
        {
            w.NewLine = "\n";
            foreach (var line in content.Split('\n'))
            {
                w.WriteLine(line);
            }
        }
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            catch
            {
                // Best effort.
            }
        }
        return path;
    }

    private void CleanupFiles()
    {
        SafeDelete(_authFile);
        SafeDelete(_mgmtPassFile);
        _authFile = null;
        _mgmtPassFile = null;
    }

    private static void SafeDelete(string? path)
    {
        if (path.IsNullOrEmpty())
        {
            return;
        }
        try
        {
            if (File.Exists(path))
            {
                // Overwritten first, so that the password does not linger in freed clusters.
                File.WriteAllBytes(path, new byte[Math.Max(1, new FileInfo(path).Length)]);
                File.Delete(path);
            }
        }
        catch
        {
            // Best effort.
        }
    }

    /// <summary>After a crash or a kill: the auth files and bypass routes a previous run left behind.</summary>
    private static void RecoverLeftovers()
    {
        try
        {
            foreach (var pattern in new[] { "auth-*.txt", "mgmt-*.txt" })
            {
                foreach (var f in Directory.GetFiles(OpenVpnLocator.RunDir, pattern))
                {
                    SafeDelete(f);
                }
            }
            CleanupRoutes(LoadState());
        }
        catch
        {
            // Best effort.
        }
    }

    private sealed class RunState
    {
        public List<string[]> Routes { get; set; } = [];
    }

    private static void SaveState(string dir, List<(string Ip, string Mask)> routes)
    {
        try
        {
            File.WriteAllLines(Path.Combine(dir, StateFileName), routes.Select(r => r.Ip + " " + r.Mask));
        }
        catch
        {
            // Best effort.
        }
    }

    private static RunState LoadState()
    {
        try
        {
            var path = Path.Combine(OpenVpnLocator.RunDir, StateFileName);
            if (File.Exists(path))
            {
                var routes = File.ReadAllLines(path).Select(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Where(a => a.Length == 2).ToList();
                File.Delete(path);
                return new RunState { Routes = routes };
            }
        }
        catch
        {
            // Nothing to clean then.
        }
        return new RunState();
    }

    /// <summary>OpenVPN removes its routes on a clean stop; this covers a kill.</summary>
    private static void CleanupRoutes(RunState state)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        foreach (var r in state.Routes)
        {
            if (r.Length < 2)
            {
                continue;
            }
            try
            {
                var psi = new ProcessStartInfo("route.exe")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                psi.ArgumentList.Add("delete");
                psi.ArgumentList.Add(r[0]);
                psi.ArgumentList.Add("mask");
                psi.ArgumentList.Add(r[1]);
                using var p = Process.Start(psi);
                p?.WaitForExit(3000);
            }
            catch
            {
                // Best effort.
            }
        }
    }
}

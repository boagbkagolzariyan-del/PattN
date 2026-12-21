namespace ServiceLib.ViewModels;

/// <summary>
/// PattN-Proton: OpenVPN profiles in the main window: adding and importing them, and connecting one, which chains
/// openvpn.exe through the local SOCKS of an Aether profile PattN runs (PC -> Aether -> OpenVPN TCP -> internet).
/// </summary>
public partial class MainWindowViewModel
{
    /// <summary>The .ovpn files the user picks to import; null or empty when the dialog was cancelled.</summary>
    public Interaction<RxVoid, string[]?> BrowseOvpnFilesInteraction { get; } = new();

    public ReactiveCommand<RxVoid, RxVoid> AddOpenVpnServerCmd { get; private set; } = null!;
    public ReactiveCommand<RxVoid, RxVoid> ImportOpenVpnFilesCmd { get; private set; } = null!;

    private void InitOpenVpn()
    {
        AddOpenVpnServerCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await AddServerAsync(EConfigType.OpenVPN);
        });
        ImportOpenVpnFilesCmd = ReactiveCommand.CreateFromTask(ImportOpenVpnFilesAsync);
        OpenVpnChainManager.Instance.Dropped += msg =>
        {
            _ = StatusBarViewModel.TestServerAvailabilityResult(msg);
        };
    }

    public async Task ImportOpenVpnFilesAsync()
    {
        var files = await BrowseOvpnFilesInteraction.HandleSafe(RxVoid.Default);
        if (files == null || files.Length == 0)
        {
            return;
        }
        var count = await ConfigDbHandler.AddOpenVpnFiles(files, _config.SubIndexId);
        if (count > 0)
        {
            await RefreshServersDispatcherAsync();
            NoticeManager.Instance.Enqueue(string.Format(ResUI.MsgOpenVpnImported, count));
            NoticeManager.Instance.SendMessageEx(string.Format(ResUI.MsgOpenVpnImported, count));
        }
        else
        {
            NoticeManager.Instance.Enqueue(ResUI.MsgOpenVpnInvalidConfig);
        }
    }

    /// <summary>
    /// Connects the OpenVPN profile <paramref name="profile" />: the Aether profile it is chained through runs as any
    /// profile does (Xray and the Aether core), and once the Aether core carries traffic, OpenVPN starts through its local
    /// SOCKS. Anything that stops the chain from coming up stops the cores again and says why.
    /// </summary>
    private async Task ReloadOpenVpnAsync(ProfileItem profile)
    {
        var ovpn = OpenVpnChainManager.Instance;
        if (!ovpn.EditorAvailable)
        {
            await StopWith(ResUI.MsgOpenVpnWindowsOnly);
            return;
        }

        if (Utils.IsWindows() && !Utils.IsAdministrator())
        {
            await CoreManager.Instance.CoreStop();
            if (ovpn.Confirm is { } ask && await ask(ResUI.MsgOpenVpnNeedsAdmin))
            {
                await AppManager.Instance.RebootAsAdmin();
                return;
            }
            await StopWith(ResUI.MsgOpenVpnNeedsAdminNoUi);
            return;
        }

        if (OpenVpnLocator.Find() == null)
        {
            var msi = OpenVpnLocator.BundledMsi();
            if (msi != null && ovpn.Confirm is { } ask
                && await ask(string.Format(ResUI.MsgOpenVpnInstallAsk, Path.GetFileNameWithoutExtension(msi))))
            {
                var code = await OpenVpnLocator.InstallMsiAsync(msi, async m => NoticeManager.Instance.SendMessageEx(m));
                if (OpenVpnLocator.Find() is { } installed)
                {
                    NoticeManager.Instance.SendMessageEx(string.Format(ResUI.MsgOpenVpnInstalled, installed));
                }
                else
                {
                    await StopWith(string.Format(ResUI.MsgOpenVpnInstallFailed, code));
                    return;
                }
            }
            else
            {
                await StopWith(msi == null ? ResUI.TbOpenVpnStatusNoMsi : ResUI.MsgOpenVpnNotInstalled);
                return;
            }
        }

        if (profile.Username.IsNullOrEmpty() || OpenVpnSecret.Unprotect(profile.Password).IsNullOrEmpty())
        {
            await StopWith(ResUI.MsgOpenVpnNoCredentials);
            return;
        }

        // OpenVPN tunnels the whole system itself; PattN's TUN cannot run beside it.
        if (_config.TunModeItem.EnableTun)
        {
            _config.TunModeItem.EnableTun = false;
            await ConfigTextHandler.SaveConfig();
            RxSchedulers.MainThreadScheduler.Schedule(() => StatusBarViewModel.EnableTun = false);
            NoticeManager.Instance.Enqueue(ResUI.MsgOpenVpnTunOff);
            NoticeManager.Instance.SendMessageEx(ResUI.MsgOpenVpnTunOff);
        }

        await StatusBarViewModel.TestServerAvailabilityResult("OpenVPN ...");
        var chain = await Task.Run(() => OpenVpnChainRunner.ConnectAsync(_config, profile, AwaitAetherSessionAsync,
            async m => NoticeManager.Instance.SendMessageEx(m)));
        var result = chain.Start;
        NoticeManager.Instance.Enqueue(result.Message);
        if (result.Outcome == OpenVpnOutcome.Failed)
        {
            NoticeManager.Instance.SendMessageEx(result.Message);
        }
        await StatusBarViewModel.TestServerAvailabilityResult(result.Message);
        if (result.Outcome == OpenVpnOutcome.Connected)
        {
            if (_config.SystemProxyItem.SysProxyType == ESysProxyType.ForcedChange)
            {
                NoticeManager.Instance.SendMessageEx(ResUI.MsgOpenVpnSysProxyOff);
            }
            await ProfilesViewModel.SetSpeedTestResult(new()
            {
                IndexId = profile.IndexId,
                IpInfo = result.ExitIp ?? string.Empty,
            });
        }
    }

    private async Task StopWith(string message)
    {
        await CoreManager.Instance.CoreStop();
        NoticeManager.Instance.Enqueue(message);
        NoticeManager.Instance.SendMessageEx(message);
        await StatusBarViewModel.TestServerAvailabilityResult(message);
    }
}

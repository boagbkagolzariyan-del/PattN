namespace ServiceLib.ViewModels;

/// <summary>
/// PattN-Proton: the editor of an OpenVPN profile: its .ovpn text (pasted or loaded from a file), the OpenVPN username
/// and password (Proton's OpenVPN / IKEv2 credentials), and the Aether profile it is chained through. It also says whether
/// OpenVPN is installed, and installs the bundled one.
/// </summary>
public partial class AddServerOpenVpnViewModel : MyReactiveObject, ICloseable
{
    public event EventHandler? RequestClose;

    public Interaction<RxVoid, string?> BrowseOvpnFileInteraction { get; } = new();

    [Reactive]
    public partial ProfileItem SelectedSource { get; set; }

    [Reactive]
    public partial string Remarks { get; set; }

    [Reactive]
    public partial string OvpnText { get; set; }

    [Reactive]
    public partial string Username { get; set; }

    [Reactive]
    public partial string Password { get; set; }

    [Reactive]
    public partial OpenVpnUpstreamChoice? SelectedUpstream { get; set; }

    [Reactive]
    public partial string OpenVpnStatus { get; set; }

    [Reactive]
    public partial bool CanInstall { get; set; }

    public BulkObservableCollection<OpenVpnUpstreamChoice> UpstreamChoices { get; } = [];

    public ReactiveCommand<RxVoid, RxVoid> BrowseCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> InstallCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> SaveCmd { get; }

    /// <summary>Filled once the choices are read: the UI tests wait on it.</summary>
    public Task Loaded { get; }

    public AddServerOpenVpnViewModel(ProfileItem profileItem)
    {
        _config = ConfigTextHandler.Config;
        SelectedSource = profileItem.IndexId.IsNullOrEmpty() ? profileItem : JsonUtils.DeepCopy(profileItem);
        SelectedSource.ConfigType = EConfigType.OpenVPN;
        Remarks = SelectedSource.Remarks ?? string.Empty;
        OvpnText = SelectedSource.GetProtocolExtra().OvpnConfig ?? string.Empty;
        Username = SelectedSource.Username ?? string.Empty;
        Password = OpenVpnSecret.Unprotect(SelectedSource.Password);
        OpenVpnStatus = string.Empty;

        BrowseCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            var fileName = await BrowseOvpnFileInteraction.HandleSafe(RxVoid.Default);
            if (!fileName.IsNullOrEmpty())
            {
                await LoadFileAsync(fileName);
            }
        });
        InstallCmd = ReactiveCommand.CreateFromTask(InstallAsync);
        SaveCmd = ReactiveCommand.CreateFromTask(SaveAsync);

        RefreshStatus();
        Loaded = LoadChoicesAsync();
    }

    private async Task LoadChoicesAsync()
    {
        List<OpenVpnUpstreamChoice> choices;
        try
        {
            choices = await OpenVpnProfiles.UpstreamChoicesAsync();
        }
        catch (Exception ex)
        {
            Logging.SaveLog("AddServerOpenVpnViewModel", ex);
            choices = [new(OpenVpnProfiles.Auto, ResUI.TbOpenVpnUpstreamAuto), new(OpenVpnProfiles.Direct, ResUI.TbOpenVpnUpstreamDirect)];
        }
        var want = SelectedSource.GetProtocolExtra().OvpnUpstream ?? OpenVpnProfiles.Auto;
        RxSchedulers.MainThreadScheduler.Schedule(() =>
        {
            UpstreamChoices.Clear();
            UpstreamChoices.AddRange(choices);
            SelectedUpstream = choices.FirstOrDefault(c => c.Value == want) ?? choices[0];
        });
    }

    public void RefreshStatus()
    {
        var exe = OpenVpnLocator.Find();
        if (exe != null)
        {
            OpenVpnStatus = string.Format(ResUI.TbOpenVpnStatusFound, exe);
            CanInstall = false;
            return;
        }
        var msi = OpenVpnLocator.BundledMsi();
        OpenVpnStatus = msi != null ? ResUI.TbOpenVpnStatusMissing : ResUI.TbOpenVpnStatusNoMsi;
        CanInstall = msi != null && OperatingSystem.IsWindows();
    }

    public async Task LoadFileAsync(string fileName)
    {
        try
        {
            var text = await File.ReadAllTextAsync(fileName);
            if (!OvpnConfigRewriter.LooksLikeOvpn(text))
            {
                NoticeManager.Instance.Enqueue(ResUI.MsgOpenVpnInvalidConfig);
                return;
            }
            OvpnText = text.Replace("\r\n", "\n");
            if (Remarks.IsNullOrEmpty())
            {
                Remarks = OpenVpnProfiles.RemarksOfFile(fileName);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            NoticeManager.Instance.Enqueue(ex.Message);
        }
    }

    private async Task InstallAsync()
    {
        var msi = OpenVpnLocator.BundledMsi();
        if (msi == null)
        {
            RefreshStatus();
            return;
        }
        CanInstall = false;
        var code = await OpenVpnLocator.InstallMsiAsync(msi, async m => NoticeManager.Instance.SendMessageEx(m));
        RefreshStatus();
        if (OpenVpnLocator.Find() is { } exe)
        {
            NoticeManager.Instance.Enqueue(string.Format(ResUI.MsgOpenVpnInstalled, exe));
        }
        else
        {
            NoticeManager.Instance.Enqueue(string.Format(ResUI.MsgOpenVpnInstallFailed, code));
        }
    }

    private async Task SaveAsync()
    {
        var text = OvpnText ?? string.Empty;
        if (!OvpnConfigRewriter.LooksLikeOvpn(text))
        {
            NoticeManager.Instance.Enqueue(ResUI.MsgOpenVpnInvalidConfig);
            return;
        }
        var remarks = Remarks?.Trim();
        if (remarks.IsNullOrEmpty())
        {
            remarks = OvpnConfigRewriter.ParseRemotes(text, out _).First().Host;
        }
        SelectedSource.Remarks = remarks!;
        SelectedSource.Username = Username?.Trim() ?? string.Empty;
        // Protected by AddOpenVpnServer (DPAPI).
        SelectedSource.Password = Password ?? string.Empty;
        SelectedSource.SetProtocolExtra(SelectedSource.GetProtocolExtra() with
        {
            OvpnConfig = text.Replace("\r\n", "\n"),
            OvpnUpstream = SelectedUpstream?.Value ?? OpenVpnProfiles.Auto,
        });
        if (await ConfigDbHandler.AddOpenVpnServer(SelectedSource) == 0)
        {
            NoticeManager.Instance.Enqueue(ResUI.OperationSuccess);
            RequestClose?.Invoke(this, EventArgs.Empty);
        }
        else
        {
            NoticeManager.Instance.Enqueue(ResUI.OperationFailed);
        }
    }
}

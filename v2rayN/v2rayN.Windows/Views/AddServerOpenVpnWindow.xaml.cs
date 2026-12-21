namespace v2rayN.Views;

/// <summary>PattN-Proton: the editor of an OpenVPN profile, for an <see cref="AddServerOpenVpnViewModel" />.</summary>
public partial class AddServerOpenVpnWindow
{
    public AddServerOpenVpnWindow()
    {
        InitializeComponent();

        Loaded += Window_Loaded;
        txtPassword.PasswordChanged += (_, _) =>
        {
            if (ViewModel != null && ViewModel.Password != txtPassword.Password)
            {
                ViewModel.Password = txtPassword.Password;
            }
        };

        this.WhenActivated(disposables =>
        {
            this.Bind(ViewModel, vm => vm.Remarks, v => v.txtRemarks.Text).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.Username, v => v.txtUsername.Text).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.OvpnText, v => v.txtOvpn.Text).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.UpstreamChoices, v => v.cmbUpstream.ItemsSource).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.SelectedUpstream, v => v.cmbUpstream.SelectedItem).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.OpenVpnStatus, v => v.txtOpenVpnStatus.Text).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.CanInstall, v => v.btnInstall.Visibility).DisposeWith(disposables);

            this.BindCommand(ViewModel, vm => vm.BrowseCmd, v => v.btnBrowse).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.InstallCmd, v => v.btnInstall).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.SaveCmd, v => v.btnSave).DisposeWith(disposables);

            ViewModel.BrowseOvpnFileInteraction.RegisterHandler(interaction =>
            {
                if (UI.OpenFileDialog(out var fileName, "OpenVPN|*.ovpn;*.conf|All|*.*") != true)
                {
                    interaction.SetOutput(null);
                    return;
                }
                interaction.SetOutput(fileName);
            }).DisposeWith(disposables);

            if (txtPassword.Password != ViewModel.Password)
            {
                txtPassword.Password = ViewModel.Password ?? string.Empty;
            }
        });
        WindowsUtils.SetDarkBorder(this, ConfigTextHandler.Config.UiItem.CurrentTheme);
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        txtRemarks.Focus();
    }
}

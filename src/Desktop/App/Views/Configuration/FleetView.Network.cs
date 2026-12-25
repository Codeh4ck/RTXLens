using Avalonia.Controls;
using RTXLens.App.Controls;
using RTXLens.Contracts.Configuration;
using static RTXLens.App.Views.Configuration.ConfigurationPage;
using static RTXLens.App.Views.Configuration.WarningsConfigurationView;
using static RTXLens.App.Views.Shell.DesktopControls;

namespace RTXLens.App.Views.Configuration;

internal sealed partial class FleetView
{
    private readonly ComboBox _mode = new() { ItemsSource = new[] { "Local network (LAN)", "VPN", "Custom address" } };
    private readonly TextBox _address = new() { MaxLength = 253, PlaceholderText = "Hostname or IP address" };
    private readonly NumericUpDown _listenPort = Number(1, 65535, 1);
    private readonly NumericUpDown _externalPort = Number(1, 65535, 1);
    private readonly ToggleSwitch _discoverable = Switch("Allow LAN discovery during pairing");
    private readonly TextBlock _networkNote = Caption();
    private readonly TextBlock _destination = Title("", "PrimaryBrush", 14);
    private readonly ContentControl _networkAlert = Alert();
    private readonly Dictionary<ManagerAddressMode, string?> _hosts = [];
    private readonly Button _saveNetwork;

    private ManagerAddressMode _currentMode;
    private bool _loadingNetwork;
    private bool _samePort;

    private Task SaveNetworkAsync() => RunAsync(_networkAlert, async api =>
    {
        var options = NetworkOptions(_status!.Options);
        options.ValidateNetwork();

        var restart = _status.InvitationExpires is not null && NetworkDirty(_status.Options);

        await ConfigureAsync(api, options);
        LoadNetwork(options, _status.Name);

        SetAlert(_networkAlert, restart ? "Settings saved. Start pairing again to use the new address or discovery settings."
            : "Manager network settings saved.", "success");
    });

    private SectionPanel NetworkSettings()
    {
        var address = Field("Hostname or IP address", _address);
        var external = Field("External TCP port", _externalPort);
        var fields = Columns(Field("Connection mode", _mode), address, Field("Listening TCP port", _listenPort), external);

        StackAtNarrowWidth(fields, 850);

        var panel = Section("Manager network settings", Stack(fields, _networkNote, _discoverable,
            Inset(Actions(Caption("Invitation address"), _destination)), _networkAlert));

        panel.HeaderActions = _saveNetwork;

        _mode.SelectionChanged += (_, _) =>
        {
            if (_mode.SelectedIndex < 0)
            {
                return;
            }

            if (!_loadingNetwork)
            {
                _hosts[_currentMode] = _address.Text;
            }

            _currentMode = (ManagerAddressMode)_mode.SelectedIndex;

            external.IsVisible = _currentMode == ManagerAddressMode.Custom;
            _address.IsReadOnly = _currentMode == ManagerAddressMode.Lan;

            if (!_loadingNetwork)
            {
                _address.Text = _address.IsReadOnly ? _status?.Name : _hosts.GetValueOrDefault(_currentMode);
            }

            NetworkChanged();
        };

        _listenPort.ValueChanged += (_, _) =>
        {
            if (_samePort)
            {
                _externalPort.Value = _listenPort.Value;
            }

            NetworkChanged();
        };

        _externalPort.ValueChanged += (_, _) =>
        {
            _samePort = _externalPort.Value == _listenPort.Value;
            NetworkChanged();
        };

        _discoverable.IsCheckedChanged += (_, _) => NetworkChanged();
        _address.TextChanged += (_, _) => NetworkChanged();

        return panel;
    }

    private void LoadNetwork(FleetManagementOptions options, string name)
    {
        _loadingNetwork = true;

        _hosts.Clear();

        _mode.SelectedIndex = (int)options.AddressMode;
        _address.Text = options.InvitationHost(name);
        _listenPort.Value = options.Port;
        _externalPort.Value = options.ExternalPort ?? options.Port;
        _samePort = _externalPort.Value == _listenPort.Value;
        _discoverable.IsChecked = options.DiscoveryEnabled;
        _loadingNetwork = false;

        NetworkChanged();
    }

    private FleetManagementOptions NetworkOptions(FleetManagementOptions options) => options with
    {
        AddressMode = _currentMode,
        AdvertisedHost = _currentMode == ManagerAddressMode.Lan ? null : _address.Text?.Trim(),
        Port = Whole(_listenPort, "Listening TCP port"),
        ExternalPort = _currentMode == ManagerAddressMode.Custom && !_samePort ? Whole(_externalPort, "External TCP port") : null,
        DiscoveryEnabled = _discoverable.IsChecked == true
    };

    private bool NetworkDirty(FleetManagementOptions saved)
    {
        try
        {
            return NetworkOptions(saved) != saved;
        }
        catch (ArgumentException)
        {
            return true;
        }
    }

    private void NetworkChanged()
    {
        if (_loadingNetwork || _status is not { } status)
        {
            return;
        }

        _networkNote.Text = _currentMode switch
        {
            ManagerAddressMode.Custom => "For a dynamic IP, enter your No-IP or DDNS hostname. Your router or DDNS updater keeps it current.",
            ManagerAddressMode.Vpn => "Use the manager address that workstations can reach through the VPN.",
            _ => "Private invitations include this PC’s local hostname and listening port."
        };

        var dirty = NetworkDirty(status.Options);
        _saveNetwork.IsEnabled = dirty || status.Issue is not null;

        if (dirty)
        {
            SetAlert(_networkAlert, null);
        }

        try
        {
            var options = NetworkOptions(status.Options);
            options.ValidateNetwork();

            _destination.Text = Endpoint(options.InvitationHost(status.Name), options.InvitationPort()) + (dirty ? "  ·  Unsaved changes" : "");
        }
        catch (ArgumentException)
        {
            _destination.Text = "Check address and ports";
        }
    }

    private static string Endpoint(string host, int port) => host.Contains(':') ? $"[{host}]:{port}" : $"{host}:{port}";
}

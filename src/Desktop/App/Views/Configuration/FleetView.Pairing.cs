using Avalonia.Controls;
using Avalonia.Input.Platform;
using RTXLens.App.Controls;
using RTXLens.Client.Http;
using RTXLens.Contracts.Fleet;
using static RTXLens.App.Views.Configuration.ConfigurationPage;
using static RTXLens.App.Views.Configuration.WarningsConfigurationView;
using static RTXLens.App.Views.Shell.DesktopControls;

namespace RTXLens.App.Views.Configuration;

internal sealed partial class FleetView
{
    private readonly TextBox _code = new() { PlaceholderText = "Paste the single-use invitation", PasswordChar = '●', MaxLength = 1200 };
    private readonly TextBlock _inviteAddress = Caption();
    private readonly StackPanel _discovered = new() { Spacing = 8, IsVisible = false };

    private TextBlock? _countdown;

    private Task StartPairingAsync() => RunAsync(async api =>
    {
        var current = _status!.Options;

        if (NetworkDirty(current))
        {
            throw new ArgumentException("Save manager network settings before starting pairing.");
        }

        if (!_status.Listening)
        {
            await SetRolesAsync(api, true, current is { Enabled: true, AgentEnabled: true });
        }

        if (_status!.Agents.Length > 0 && !current.ManagerEnabled)
        {
            return;
        }

        _invitation = await api.CreateEnrollmentInvitationAsync(Shell.StopToken);
        await RefreshPanelsAsync(api);
    });

    private void UpdateCountdown()
    {
        if (_countdown is null || _status?.InvitationExpires is not { } expires)
        {
            return;
        }

        var left = expires - DateTimeOffset.UtcNow;
        _countdown.Text = left > TimeSpan.Zero ? $"{(int)left.TotalMinutes}:{left.Seconds:00} remaining" : "Expired";
    }

    private Control PairingWindow(FleetStatus status)
    {
        var lan = status.Options.DiscoveryEnabled && status.Issue is null;

        _countdown = Title("", "PrimaryBrush");
        UpdateCountdown();

        var body = Stack(Actions(Title(lan ? "Ready for LAN search" : "Private invitation"), _countdown));

        if (lan)
        {
            body.Children.Add(Caption($"On the other PC, open Configuration → Fleet, choose Search LAN and select {status.Name}."));
        }

        if (_invitation is { } current)
        {
            var address = Endpoint(status.Options.InvitationHost(status.Name), status.Options.InvitationPort());

            var copy = ActionButton("Copy invitation", "chart-import", async () =>
            {
                if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
                {
                    SetAlert(_workstationAlert, "Clipboard unavailable.", "warning");
                    return;
                }

                await clipboard.SetTextAsync(current.Code);
                SetAlert(_workstationAlert, "Invitation copied. Send it privately to the other PC and choose Use a private invitation there.", "success");
            });

            body.Children.Add(Actions(copy, Caption($"Single use  ·  {address}")));
        }
        else
        {
            body.Children.Add(Caption("Cancel and restart pairing to copy a new invitation."));
        }

        if (!status.Options.DiscoveryEnabled)
        {
            body.Children.Add(Actions(ActionButton("Enable LAN discovery", "refresh", () => RunAsync(_workstationAlert, async api =>
            {
                if (NetworkDirty(status.Options))
                {
                    throw new ArgumentException("Save manager network settings before restarting pairing.");
                }

                var options = status.Options with { DiscoveryEnabled = true };

                await ConfigureAsync(api, options);
                LoadNetwork(options, _status!.Name);

                _invitation = await api.CreateEnrollmentInvitationAsync(Shell.StopToken);

                await RefreshPanelsAsync(api);
            })), Caption("Restarts pairing with a new invitation. LAN search is available only during pairing.")));
        }

        return Inset(body);
    }

    private async Task BeginJoinAsync(IMonitoringApi api)
    {
        var options = _status!.Options;
        _joining = true;

        if (!options.Enabled || !options.AgentEnabled)
        {
            await SetRolesAsync(api, options is { Enabled: true, ManagerEnabled: true }, true);
        }
        else
        {
            Render(_status);
        }
    }

    private Task OpenInvitationAsync() => RunAsync(BeginJoinAsync);

    private Task SearchAsync() => RunAsync(async api =>
    {
        await BeginJoinAsync(api);
        if (_status?.Manager is not null)
        {
            return;
        }

        await SearchLanAsync(api);
    });

    private async Task SearchLanAsync(IMonitoringApi api)
    {
        _discovered.Children.Clear();
        _discovered.IsVisible = false;

        SetAlert(_enrollmentAlert, "Searching the LAN…");

        try
        {
            var endpoints = await api.DiscoverFleetManagersAsync(Shell.StopToken);
            SetAlert(_enrollmentAlert, endpoints.Length == 0 ? "No managers found on your LAN. Start pairing with LAN discovery enabled or paste a private invitation." : null);

            if (endpoints.Length == 0)
            {
                return;
            }

            _discovered.IsVisible = true;
            _discovered.Children.Add(Title("Managers on your LAN"));

            foreach (var endpoint in endpoints)
            {
                var request = new EnrollmentRequest(endpoint.Host, endpoint.Port, null)
                {
                    LanFingerprint = endpoint.Fingerprint, PairingWindow = endpoint.PairingWindow
                };

                _discovered.Children.Add(Actions(Title(endpoint.Name), Caption(Endpoint(endpoint.Host, endpoint.Port)),
                    ActionButton("Pair via LAN", "display-action", () => RunAsync(_enrollmentAlert, a => JoinAsync(a, request)))));
            }
        }
        catch (Exception error) when (error is HttpRequestException or MonitoringApiException or IOException or OperationCanceledException)
        {
            SetAlert(_enrollmentAlert, "LAN search failed. Try again or paste a private invitation.", "warning");
        }
    }

    private async Task JoinAsync(IMonitoringApi api, EnrollmentRequest request)
    {
        await api.RequestFleetEnrollmentAsync(request, Shell.StopToken);

        _code.Clear();
        _discovered.Children.Clear();

        _discovered.IsVisible = false;

        await RefreshPanelsAsync(api);
    }

    private void PreviewInvitation()
    {
        _inviteAddress.Text = "";

        try
        {
            var decoded = PairingInvitation.Parse(_code.Text);

            _inviteAddress.Text = $"Manager  ·  {Endpoint(decoded.Host, decoded.Port)}";
        }
        catch (ArgumentException)
        {
            if (!string.IsNullOrWhiteSpace(_code.Text))
            {
                _inviteAddress.Text = "Paste a complete RTX Lens invitation.";
            }
        }

        _inviteAddress.IsVisible = _inviteAddress.Text.Length > 0;
    }

    private SectionPanel EnrollmentForm()
    {
        var paste = ActionButton("Paste invitation", "chart-import", () => RunAsync(_enrollmentAlert, async _ =>
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
            {
                throw new ArgumentException("Paste the invitation into the field.");
            }

            var value = await clipboard.TryGetTextAsync();

            PairingInvitation.Parse(value);
            _code.Text = value?.Trim();
        }));

        var join = CommitButton("Request pairing", () => RunAsync(_enrollmentAlert, async api =>
        {
            PairingInvitation.Parse(_code.Text);
            await JoinAsync(api, new EnrollmentRequest(null, 0, _code.Text));
        }));

        var section = Section("Connect to a manager", Stack(_discovered, _enrollmentAlert,
            Field("Private invitation", _code), _inviteAddress,
            Actions(paste, join, Caption("Monitoring only until you grant more access."))));

        section.HeaderActions = ActionButton("Search LAN", "refresh", () => RunAsync(_enrollmentAlert, SearchLanAsync));

        return section;
    }
}

using RTXLens.Plugins.Asus.Contracts;
using RTXLens.Presentation.Telemetry;
using RTXLens.Presentation.Settings;
using RTXLens.Contracts.Discovery;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using RTXLens.App.ViewModels.Shell;
using RTXLens.Client.Http;
using RTXLens.Contracts.Configuration;
using RTXLens.Presentation.Configuration;
using static RTXLens.App.Views.Configuration.ConfigurationPage;
using static RTXLens.App.Views.Configuration.WarningsConfigurationView;
using static RTXLens.App.Views.Shell.DesktopControls;

namespace RTXLens.App.Views.Configuration;

internal sealed partial class DeviceWarningProfilesView : ProfileRequestView
{
    private KeyValuePair<string, PluginHardwareMetadata>[] _sources = [];
    private HashSet<string> _availableSources = new(StringComparer.Ordinal);
    private KeyValuePair<string, PluginHardwareMetadata>? SelectedSource =>
        _source.SelectedIndex >= 0 && _source.SelectedIndex < _sources.Length ? _sources[_source.SelectedIndex] : null;

    private PinProfileSupport? SelectedSupport => SelectedSource?.Value.PinProfiles;

    private bool CanSelectAllConnectors => SelectedSupport is { Connectors.Length: > 0 } support
        && (support.SupportsAllConnectors || (_draft is { } draft && draft.Id == support.DefaultProfile?.Id));

    private readonly ComboBox _profiles = new()
    {
        Width = 220,
        PlaceholderText = "Select a profile",
        VerticalAlignment = VerticalAlignment.Center,
        ItemTemplate = new FuncDataTemplate<ProfileOption>((item, _) => new TextBlock
        {
            Text = item?.ToString(),
            TextTrimming = TextTrimming.CharacterEllipsis
        })
    };

    private readonly ToggleSwitch _enabled = Switch("Enabled");
    private readonly ComboBox _source = new();
    private readonly ComboBox _device = new();
    private readonly ContentControl _legacyDeviceNotice = Alert();
    private readonly ComboBox _connector = new();
    private readonly ToggleSwitch _useDefaults = Switch("Use detected GPU defaults");
    private readonly Control _limitFields;
    private readonly TextBlock _mixedDefaults = Caption("Each Astral uses its own GPU preset. Select a device to see its thresholds.");
    private readonly NumericUpDown _overcurrent = Number(6, 10.5m, 0.1m);
    private readonly NumericUpDown _overcurrentDuration = Number(100, 30000, 1);
    private readonly NumericUpDown _activation = Number(1, 10, 1);
    private readonly NumericUpDown _imbalance = Number(10, 50, 1);
    private readonly NumericUpDown _imbalanceDuration = Number(100, 30000, 1);
    private readonly NumericUpDown _low = Number(5, 11.99m, 0.1m);
    private readonly NumericUpDown _high = Number(12.01m, 20, 0.1m);
    private readonly WarningPolicyEditorViewModel _policy = new();
    private readonly ToggleSwitch _overridePolicy = Switch("Customize notifications for this profile");
    private readonly ToggleSwitch _shutdown = Switch("Shut down Windows if a warning persists");
    private readonly NumericUpDown _minutes = Number(0, 1439, 1);
    private readonly NumericUpDown _seconds = Number(0, 59, 1);
    private readonly Button _add;
    private readonly Button _delete;
    private readonly StackPanel _editor;
    private readonly DockPanel _deviceFields;
    private readonly Grid _sourceFields;
    private readonly Button _save;
    private readonly StackPanel _deviceField;
    private readonly StackPanel _connectorField;
    private readonly Grid _voltageFields;
    private readonly StackPanel _policyFields;
    private readonly Grid _shutdownFields;

    private DeviceWarningProfileCatalog? _catalog;
    private DeviceWarningProfile? _draft;
    private WarningProfileTarget[] _devices = [];

    private bool _loading;
    private bool _localProfiles;

    public DeviceWarningProfilesView(ShellViewModel shell) : base(shell)
    {
        AutomationProperties.SetName(_profiles, "Warning profile");
        AutomationProperties.SetName(_source, "Reading source");
        AutomationProperties.SetName(_enabled, "Profile enabled");

        _enabled.Margin = new Thickness(0, 0, 12, 0);
        _enabled.VerticalAlignment = VerticalAlignment.Center;

        _add = IconButton("Add warning profile", "add-action", async () =>
        {
            var api = ProfileApi;

            if (TopLevel.GetTopLevel(this) is Window owner &&
                await RequestProfileNameAsync(owner, "New warning profile") is { } name && ReferenceEquals(api, ProfileApi) && _catalog is not null)
            {
                var source = _sources.FirstOrDefault(item => _availableSources.Contains(item.Key)).Key;
                if (source is null)
                {
                    return;
                }

                var connector = _sources.FirstOrDefault(item => item.Key == source).Value?.PinProfiles?.Connectors.FirstOrDefault();
                var draft = new DeviceWarningProfile
                {
                    PluginId = source,
                    Id = Guid.NewGuid().ToString("N"),
                    Name = name,
                    ConnectorId = connector
                };

                _profiles.ItemsSource = _catalog!.Profiles.Append(draft).Select(profile => new ProfileOption(profile)).ToArray();
                _profiles.SelectedIndex = _profiles.ItemCount - 1;

                Report(null);
            }
        });

        _delete = IconButton("Delete warning profile", DesktopIcons.ChartClear, async () =>
        {
            var originalApi = ProfileApi;

            if (_draft is { } profile && TopLevel.GetTopLevel(this) is Window owner
                && await ConfirmAsync(owner, "Delete warning profile", $"Delete {profile.Name}?", "Delete")
                && ReferenceEquals(originalApi, ProfileApi) && ReferenceEquals(profile, _draft))
            {
                if (_catalog?.Profiles.Any(saved => saved.Id == profile.Id) == true)
                {
                    await RunAsync(api => DeleteAsync(api, profile));
                }
                else
                {
                    LoadCatalog(_catalog!);
                }
            }
        });

        _save = CommitButton("Save profile configuration", () => RunAsync(SaveAsync));
        _save.HorizontalAlignment = HorizontalAlignment.Right;
        _save.VerticalAlignment = VerticalAlignment.Bottom;

        DockPanel.SetDock(_save, Dock.Right);

        _deviceField = Field("Device", _device);
        _connectorField = Field("PSU connector", _connector);
        _voltageFields = Columns(Field("Low pin voltage (V)", _low), Field("High pin voltage (V)", _high));
        _policyFields = PolicyFields(_policy);
        _shutdownFields = Columns(Field("Minutes", _minutes), Field("Seconds", _seconds));

        _limitFields = Stack(
            Columns(Field("Per-pin overcurrent (A)", _overcurrent), Field("Overcurrent duration (ms)", _overcurrentDuration)),
            Columns(Field("Highest pin to check imbalance (A)", _activation), Field("Current imbalance (%)", _imbalance),
                Field("Imbalance duration (ms)", _imbalanceDuration)),
            _voltageFields);

        var thresholds = Section("Warning thresholds", Stack(_useDefaults, _mixedDefaults, _limitFields));
        var advanced = Section("Notifications", Stack(_overridePolicy, _policyFields));

        var info = IconButton("How warning profiles work", DesktopIcons.Info, async () =>
        {
            if (TopLevel.GetTopLevel(this) is Window owner)
            {
                var defaults = _mixedDefaults.IsVisible ? "the model preset for each Astral"
                    : _catalog is { } catalog ? $"the RTX {catalog.GpuModel} preset" : "the preset for the detected GPU";

                await ShowInformationAsync(owner, "Warning profiles", UsageGuide(
                    "Choose All detected devices to check each device from the selected source independently. Choose a specific device to restrict the profile. WireView Pro II firmware alerts still work independently.",
                    "Add a profile, give it a name, and select a reading source. Select the PSU connector that feeds the GPU "
                        + "when using MSI PSU telemetry.",
                    $"Keep detected GPU defaults to use {defaults}, or turn them off to set your own limits. "
                        + "Current warnings require the configured duration to elapse. "
                        + "The imbalance check also requires at least one pin to reach the activation current.",
                    "Use Notifications to override notification timing for this profile. In Warning reactions, "
                        + "you can request a Windows shutdown after a warning persists for the delay you set. "
                        + "Recovery or unavailable readings reset the shutdown countdown.",
                    "Turn on Enabled and select Save profile configuration to save the profile shown in the selector."));
            }
        });

        _sourceFields = Columns(Field("Reading source", _source), _deviceField, _connectorField);
        _deviceFields = new DockPanel { Children = { _save, _sourceFields } };

        _deviceFields.SizeChanged += (_, args) =>
        {
            var compact = args.NewSize.Width < 720;
            DockPanel.SetDock(_save, compact ? Dock.Bottom : Dock.Right);
            _save.Margin = compact ? new Thickness(0, 10, 0, 0) : new Thickness(12, 0, 0, 0);
        };

        var simulationNotice = Alert();
        Watch(simulationNotice, Shell, () => SetAlert(simulationNotice, !Shell.IsSimulation ? null : Shell.IsMultiGpuSimulation
            ? "Multi-GPU profile changes stay in this simulation. All detected devices includes both live and simulated devices."
            : "Simulation uses saved warning profiles. Saving changes updates live monitoring too."), nameof(Shell.SimulatedWarningSources));

        var deviceBody = Stack(simulationNotice, _legacyDeviceNotice, _deviceFields, Status);
        var panel = Section("Device warning profiles", deviceBody);

        var profileActions = new WrapPanel
        {
            ItemSpacing = 8,
            LineSpacing = 8,
            Children = { _enabled, _profiles, _add, _delete, info }
        };

        panel.HeaderActions = profileActions;
        panel.SizeChanged += (_, args) =>
        {
            var useHeader = args.NewSize.Width >= 640;

            switch (useHeader)
            {
                case true when panel.HeaderActions is null:
                    deviceBody.Children.Remove(profileActions);
                    panel.HeaderActions = profileActions;
                    break;
                case false when panel.HeaderActions is not null:
                    panel.HeaderActions = null;
                    deviceBody.Children.Insert(0, profileActions);
                    break;
            }
        };

        _editor = Stack(thresholds, advanced, BuildReactions());
        Content = Stack(panel, _editor, _heldActions);

        _profiles.SelectionChanged += (_, _) =>
        {
            if (!_loading && _profiles.SelectedItem is ProfileOption selected)
            {
                ShowDraft(selected.Profile);
                Report(null);
            }
        };

        _source.SelectionChanged += (_, _) =>
        {
            if (!_loading && _source.SelectedIndex >= 0)
            {
                UpdateSourceFields();
            }
        };

        Watch(_source, Shell, RefreshSources, nameof(Shell.SimulatedWarningSources));

        _useDefaults.IsCheckedChanged += (_, _) =>
        {
            if (!_loading)
            {
                if (_useDefaults.IsChecked == true)
                {
                    SetLimits(DefaultLimits());
                }
            }

            UpdateAvailability();
        };

        _overridePolicy.IsCheckedChanged += (_, _) => UpdateAvailability();
        _shutdown.IsCheckedChanged += (_, _) => UpdateAvailability();
        _enabled.IsCheckedChanged += (_, _) => UpdateSaveState();

        _device.SelectionChanged += (_, _) =>
        {
            if (!_loading)
            {
                PopulatePowerTargets(null);
                if (_useDefaults.IsChecked == true)
                {
                    SetLimits(DefaultLimits());
                }
            }

            UpdateAvailability();
        };

        _connector.SelectionChanged += (_, _) =>
        {
            UpdatePowerAvailability();
            UpdateSaveState();
        };

        _policy.Edited += UpdateSaveState;

        foreach (var input in new[] { _overcurrent, _overcurrentDuration, _activation, _imbalance, _imbalanceDuration, _low, _high, _minutes, _seconds })
        {
            input.ValueChanged += (_, _) => UpdateSaveState();
        }

        UpdateAvailability();

        AttachedToVisualTree += async (_, _) =>
        {
            if (_catalog is null)
            {
                await RunAsync(api => LoadAsync(api));
            }
        };
    }

    protected override IMonitoringApi ProfileApi => Shell.WarningProfileApi;

    private string? PluginId => SelectedSource?.Key;

    protected override void UpdateAvailability()
    {
        _add.IsEnabled = !IsBusy && _sources.Any(source => _availableSources.Contains(source.Key));
        _profiles.IsEnabled = !IsBusy && _catalog is not null;
        _editor.IsEnabled = _deviceFields.IsEnabled = _enabled.IsEnabled = !IsBusy && _draft is not null;
        _delete.IsEnabled = !IsBusy && _draft is not null;

        var hasConnectors = SelectedSupport?.Connectors.Length > 0;
        _connectorField.IsVisible = hasConnectors;
        _voltageFields.IsVisible = SelectedSupport?.SupportsVoltage == true;
        _sourceFields.ColumnDefinitions[1].Width = hasConnectors ? new GridLength(1.25, GridUnitType.Star) : GridLength.Star;
        _sourceFields.ColumnDefinitions[2].Width = hasConnectors ? new GridLength(0.8, GridUnitType.Star) : new GridLength(0);

        Grid.SetColumnSpan(_deviceField, hasConnectors ? 1 : 2);

        _mixedDefaults.IsVisible = _useDefaults.IsChecked == true && SelectedSupport?.UseAutomaticLimits == true
            && _device.SelectedIndex == 0 && _catalog?.AstralDefaultsByDevice.Values.Distinct().Skip(1).Any() == true;
        _limitFields.IsVisible = !_mixedDefaults.IsVisible;

        foreach (var input in new[] { _overcurrent, _overcurrentDuration, _activation, _imbalance, _imbalanceDuration, _low, _high })
        {
            input.IsEnabled = _useDefaults.IsChecked != true;
        }

        UpdatePowerAvailability();

        _policyFields.IsEnabled = _overridePolicy.IsChecked == true;
        _shutdownFields.IsEnabled = _shutdown.IsChecked == true;

        UpdateSaveState();
    }

    private void UpdateSaveState()
    {
        if (_loading)
        {
            return;
        }

        var hasChanges = false;
        if (_draft is { } draft && PluginId is { } pluginId)
        {
            var saved = _catalog?.Profiles.FirstOrDefault(profile => profile.Id == draft.Id);
            try
            {
                hasChanges = saved is null || BuildProfile(draft, pluginId) != saved;
            }
            catch (ArgumentException)
            {
                hasChanges = true;
            }
        }

        _save.IsEnabled = hasChanges && !IsBusy;
        _save.Classes.Set("unsaved-profile", _save.IsEnabled);
    }

    private async Task LoadAsync(IMonitoringApi api, string? selectedId = null)
    {
        var catalog = await Shell.LoadWarningProfilesAsync(api);
        if (ReferenceEquals(api, ProfileApi))
        {
            LoadCatalog(catalog, selectedId);
        }
    }

    private void LoadCatalog(DeviceWarningProfileCatalog catalog, string? selectedId = null)
    {
        var options = catalog.Profiles.Select(profile => new ProfileOption(profile)).ToArray();
        var selected = options.FirstOrDefault(option => option.Profile.Id == selectedId) ?? options.FirstOrDefault();

        _localProfiles = Shell.IsMultiGpuSimulation;
        _catalog = catalog;

        ShowHeld(catalog.HeldLimits);

        var affected = catalog.Profiles.Where(profile => NeedsGpuReselection(profile, catalog.Targets)).Select(profile => profile.Name).ToArray();

        var notice = affected.Length == 0 ? null
            : $"Select a GPU again for {string.Join(", ", affected)}. These profiles use an older GPU number and cannot match pin readings reported under the new GPU ID. "
            + "Open each listed profile, choose the intended GPU under Device, then click Save profile configuration. "
            + "Choose All detected devices to monitor every reporting Astral.";

        SetAlert(_legacyDeviceNotice, notice, "warning");

        _loading = true;
        _profiles.ItemsSource = options;
        _profiles.SelectedItem = selected;
        _loading = false;

        ShowDraft(selected?.Profile);
        Report(null);
    }

    private static bool NeedsGpuReselection(DeviceWarningProfile profile, WarningProfileTarget[] targets)
    {
        const string prefix = "/gpu-nvidia/";
        return profile is { PluginId: AsusIdentity.Id, DeviceId: { } id }
               && id.StartsWith(prefix, StringComparison.Ordinal) && id.Length > prefix.Length
               && !id.AsSpan(prefix.Length).ContainsAnyExceptInRange('0', '9')
               && !targets.Any(target => target.PluginId == profile.PluginId && target.DeviceId == id);
    }

    private void RefreshSources()
    {
        if (Shell.WorkstationCatalog is { } local)
        {
            if (!_localProfiles || !ReferenceEquals(_catalog?.Profiles, local.Profiles))
            {
                LoadCatalog(local, _draft?.Id);
                return;
            }

            _catalog = local;
        }
        else if (_catalog is null)
        {
            return;
        }
        else if (_localProfiles)
        {
            // Discard virtual device selections before the editor can save to the service again.
            LoadCatalog(_catalog with { Profiles = [], Targets = [], PowerTargets = [] });

            _catalog = null;
            UpdateAvailability();

            _ = RunAsync(api => LoadAsync(api));
            return;
        }

        var previousSource = PluginId;
        var saved = _catalog.Profiles.FirstOrDefault(profile => profile.Id == _draft?.Id);

        PopulateSources(previousSource ?? _draft?.PluginId, saved?.PluginId);

        if (_draft is not null && previousSource != PluginId)
        {
            UpdateSourceFields(saved?.PluginId == PluginId ? saved : null);
        }
        else
        {
            if (_localProfiles && _draft is not null)
            {
                var selected = _devices.ElementAtOrDefault(_device.SelectedIndex)?.DeviceId;
                _loading = true;

                try
                {
                    PopulateDevices(string.IsNullOrEmpty(selected) ? null : selected);
                    PopulatePowerTargets(CurrentPowerSelection());
                }
                finally
                {
                    _loading = false;
                }
            }

            UpdateAvailability();
        }
    }

    private void PopulateSources(string? preferredSource, string? savedSource)
    {
        var catalog = _catalog!;
        var detected = catalog.Targets.Select(target => target.PluginId).ToHashSet(StringComparer.Ordinal);
        var simulated = Shell.SimulatedWarningSources.ToHashSet(StringComparer.Ordinal);

        _availableSources = [.. detected, .. simulated];

        _sources = [.. (catalog.Sources ?? LegacyHardwareCatalog.Sources)
            .Where(source => source.Value.PinProfiles is not null && (_availableSources.Contains(source.Key) || source.Key == savedSource))
            .OrderByDescending(source => source.Value.PinProfiles?.DefaultProfile is not null)
            .ThenBy(source => source.Value.DisplayName, StringComparer.Ordinal)];

        var wasLoading = _loading;
        _loading = true;

        try
        {
            _source.ItemsSource = _sources.Select(source => source.Value.DisplayName + (detected.Contains(source.Key) ? ""
                : simulated.Contains(source.Key) ? " (simulated)" : " (unavailable)")).ToArray();

            var selected = Array.FindIndex(_sources, source => source.Key == preferredSource);
            _source.SelectedIndex = selected >= 0 ? selected : Array.FindIndex(_sources, source => source.Key == savedSource);
        }
        finally
        {
            _loading = wasLoading;
        }
    }

    private void UpdateSourceFields(DeviceWarningProfile? saved = null)
    {
        // Selection changes from these dependent pickers must see the same source and connector list.
        _loading = true;
        try
        {
            PopulateDevices(saved?.DeviceId);
            PopulateConnectors(saved is null ? SelectedSupport?.Connectors.FirstOrDefault() : saved.ConnectorId);
            PopulatePowerTargets(saved?.PowerReduction);

            if (_useDefaults.IsChecked == true)
            {
                SetLimits(DefaultLimits());
            }
        }
        finally
        {
            _loading = false;
        }

        UpdateAvailability();
    }

    private void ShowDraft(DeviceWarningProfile? profile)
    {
        _draft = profile;
        var savedSource = _catalog?.Profiles.FirstOrDefault(saved => saved.Id == profile?.Id)?.PluginId;
        PopulateSources(profile?.PluginId, savedSource);
        if (profile is not null)
        {
            _loading = true;
            try
            {
                _enabled.IsChecked = profile.Enabled;

                PopulateDevices(profile.DeviceId);
                PopulateConnectors(profile.ConnectorId);

                _reducePower.IsChecked = profile.PowerReduction is not null;
                _autoRestore.IsChecked = profile.PowerReduction?.AutoRestore ?? true;

                PopulatePowerTargets(profile.PowerReduction);

                _useDefaults.IsChecked = profile.Limits is null;

                SetLimits(profile.Limits ?? DefaultLimits());

                _overridePolicy.IsChecked = profile.NotificationPolicy is not null;
                _policy.Load(profile.NotificationPolicy ?? _catalog!.DefaultPolicy);
                _shutdown.IsChecked = profile.ShutdownAfterSeconds is not null;

                var seconds = profile.ShutdownAfterSeconds ?? 30;
                _minutes.Value = seconds / 60;
                _seconds.Value = seconds % 60;
            }
            finally
            {
                _loading = false;
            }
        }

        UpdateAvailability();
    }

    private void PopulateConnectors(string? selected)
    {
        var connectors = SelectedSupport?.Connectors ?? [];
        var choices = connectors.Select(id => $"Connector {id}");

        _connector.ItemsSource = (CanSelectAllConnectors && connectors.Length > 0 ? choices.Prepend("All connectors") : choices).ToArray();

        _connector.SelectedIndex = connectors.Length == 0
            ? -1
            : CanSelectAllConnectors
                ? Array.IndexOf(connectors, selected) + 1
                : Math.Max(0, Array.IndexOf(connectors, selected));
    }

    private void PopulateDevices(string? selectedId)
    {
        var pluginId = PluginId;
        var devices = _catalog!.Targets.Where(target => target.PluginId == pluginId).ToList();

        if (selectedId is not null && devices.All(target => target.DeviceId != selectedId))
        {
            devices.Add(new WarningProfileTarget(pluginId ?? "", selectedId, $"{selectedId} (unavailable)"));
        }

        devices.Insert(0, new WarningProfileTarget(pluginId ?? "", "", "All detected devices"));

        _devices = [.. devices];
        _device.ItemsSource = _devices.Select(target => target.Name).ToArray();
        _device.SelectedIndex = Math.Max(0, Array.FindIndex(_devices, target => target.DeviceId == selectedId));
    }

    private ConnectorWarningLimits DefaultLimits()
    {
        var catalog = _catalog!;
        if (SelectedSupport?.UseAutomaticLimits != true)
        {
            return catalog.Defaults;
        }

        var id = _devices.ElementAtOrDefault(_device.SelectedIndex)?.DeviceId;
        return id is { Length: > 0 } ? catalog.AstralDefaultsByDevice.GetValueOrDefault(id) ?? catalog.AstralDefaults
            : catalog.AstralDefaultsByDevice.Values.FirstOrDefault() ?? catalog.AstralDefaults;
    }

    private void SetLimits(ConnectorWarningLimits limits)
    {
        _overcurrent.Value = (decimal)limits.OvercurrentAmperes;
        _overcurrentDuration.Value = limits.OvercurrentMilliseconds;
        _activation.Value = limits.ImbalanceActivationAmperes;
        _imbalance.Value = limits.ImbalancePercentage;
        _imbalanceDuration.Value = limits.ImbalanceMilliseconds;
        _low.Value = (decimal)limits.LowPinVoltage;
        _high.Value = (decimal)limits.HighPinVoltage;
    }

    private DeviceWarningProfile BuildProfile(DeviceWarningProfile draft, string pluginId)
    {
        var device = _devices.ElementAtOrDefault(_device.SelectedIndex)?.DeviceId;

        var limits = _useDefaults.IsChecked == true ? null : new ConnectorWarningLimits(ReadNumber(_overcurrent, "per-pin overcurrent"),
            Whole(_overcurrentDuration, "Overcurrent duration"), Whole(_activation, "Imbalance activation"),
            Whole(_imbalance, "Imbalance percentage"), Whole(_imbalanceDuration, "Imbalance duration"),
            SelectedSupport?.SupportsVoltage != true ? draft.Limits?.LowPinVoltage ?? DefaultLimits().LowPinVoltage : ReadNumber(_low, "low pin voltage"),
            SelectedSupport?.SupportsVoltage != true ? draft.Limits?.HighPinVoltage ?? DefaultLimits().HighPinVoltage : ReadNumber(_high, "high pin voltage"));

        return draft with
        {
            PluginId = pluginId,
            DeviceId = string.IsNullOrEmpty(device) ? null : device,
            ConnectorId = SelectedSupport?.Connectors.ElementAtOrDefault(_connector.SelectedIndex - (CanSelectAllConnectors ? 1 : 0)),
            Enabled = _enabled.IsChecked == true,
            Limits = limits,
            NotificationPolicy = _overridePolicy.IsChecked == true ? _policy.Build() : null,
            PowerReduction = ReadReaction(),
            ShutdownAfterSeconds = _shutdown.IsChecked == true ? (Whole(_minutes, "Minutes") * 60) + Whole(_seconds, "Seconds") : null
        };
    }

    private void EnsureProfileScope(IMonitoringApi api)
    {
        if (_localProfiles != Shell.IsMultiGpuSimulation || !ReferenceEquals(api, ProfileApi))
        {
            throw new ArgumentException("Simulation changed. Reopen the profile before saving.");
        }
    }

    private async Task SaveAsync(IMonitoringApi api)
    {
        if (_draft is not { } draft || PluginId is not { } pluginId)
        {
            return;
        }

        EnsureProfileScope(api);
        var profile = BuildProfile(draft, pluginId);

        if (!profile.IsValid())
        {
            throw new ArgumentException("Enter valid thresholds. A shutdown delay must be between 00:01 and 1439:59.");
        }

        var previous = _catalog?.Profiles.FirstOrDefault(item => item.Id == profile.Id);
        await api.SaveDeviceWarningProfileAsync(profile, Shell.StopToken);

        if (api is MonitoringApiClient)
        {
            await Shell.LocalEvents.RecordAsync($"Warning profile ({profile.Name})", previous, profile);
        }

        await LoadAsync(api, profile.Id);
        Report($"Saved {profile.Name}.", "success");
    }

    private async Task DeleteAsync(IMonitoringApi api, DeviceWarningProfile profile)
    {
        EnsureProfileScope(api);

        await api.DeleteDeviceWarningProfileAsync(profile.Id, Shell.StopToken);

        if (api is MonitoringApiClient)
        {
            await Shell.LocalEvents.RecordAsync<DeviceWarningProfile?>($"Warning profile ({profile.Name})", profile, null);
        }

        await LoadAsync(api);
        Report($"Deleted {profile.Name}.", "success");
    }

    private sealed record ProfileOption(DeviceWarningProfile Profile)
    {
        public override string ToString() => Profile.Enabled ? Profile.Name : $"{Profile.Name} (disabled)";
    }
}

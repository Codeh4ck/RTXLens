using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using RTXLens.App.ViewModels.Shell;
using RTXLens.App.Views.Hardware;
using RTXLens.Client.Http;
using RTXLens.Contracts.Discovery;
using RTXLens.Plugins.GenericNvidia.Contracts;
using RTXLens.Plugins.Msi.Contracts;
using RTXLens.Plugins.WireView.Contracts;
using static RTXLens.App.Views.Configuration.ConfigurationPage;
using static RTXLens.App.Views.Configuration.WarningsConfigurationView;
using static RTXLens.App.Views.Shell.DesktopControls;

namespace RTXLens.App.Views.Configuration;

internal sealed class HardwareAssociationsView : ProfileRequestView
{
    private readonly StackPanel _content = new() { Spacing = 12 };
    private readonly Button _save;
    private readonly Button _refresh;
    private readonly Dictionary<MonitorSource, HardwareLink> _links = [];
    private readonly Dictionary<string, string> _names = [];
    private readonly Dictionary<MonitorSource, TextBlock> _methods = [];
    private readonly Dictionary<MonitorSource, string> _labels = [];
    private readonly Dictionary<MonitorSource, ComboBox> _choices = [];

    private AssociationOverview? _overview;
    private bool _dirty;
    private string? _address;
    private string? _connector;
    private IMonitoringApi? _loadedApi;

    public HardwareAssociationsView(ShellViewModel shell) : base(shell)
    {
        _save = CommitButton("Save associations", () => RunAsync(SaveAsync));
        _refresh = ActionButton("Refresh", "refresh", () => RunAsync(LoadAsync));

        var heading = Section("Hardware associations",
            Stack(Caption("Choose the GPU connected to each monitor and PSU output. These connections stay on this machine."), Status));

        heading.HeaderActions = Actions(_refresh, _save, IconButton("About hardware associations", "info-action", HelpAsync));
        Content = Stack(heading, _content);

        AttachedToVisualTree += async (_, _) =>
        {
            if (!ReferenceEquals(_loadedApi, Shell.Api))
            {
                await RunAsync(LoadAsync);
            }
        };

        UpdateAvailability();
    }

    internal void SelectMonitor(string? address, string? connector)
    {
        _address = address;
        _connector = connector;

        if (address is null || _overview is null)
        {
            return;
        }

        var device = _overview.Inventory.Devices.FirstOrDefault(item => string.Equals(item.DeviceId, address, StringComparison.OrdinalIgnoreCase));

        if (device?.HardwareId is { } id && _choices.TryGetValue(new(device.PluginId, id, connector ?? device.Connectors.FirstOrDefault()), out var choice))
        {
            Dispatcher.UIThread.Post(() =>
            {
                choice.BringIntoView();
                choice.Focus();
            }, DispatcherPriority.Loaded);
        }
    }

    private static WrapPanel Actions(params Control[] controls)
    {
        var panel = new WrapPanel { ItemSpacing = 8, LineSpacing = 6 };
        panel.Children.AddRange(controls);

        return panel;
    }

    private async Task HelpAsync()
    {
        if (TopLevel.GetTopLevel(this) is Window window)
        {
            await ShowInformationAsync(window, "Hardware associations", Stack(
                DialogText("Onboard sensors"), Caption("ROG Astral pins already belong to their GPU. No assignment is needed."),
                DialogText("External monitors"), Caption("Choose one GPU per WireView or PSU connector. More than one source can feed the same card. Choose Unused for an empty connector."),
                DialogText("Automatic connections"), Caption("With one GPU, RTX Lens can match one reporting WireView and one active PSU output. These matches follow live readings. Select a GPU and save to keep a fixed assignment. Choose Unused to exclude a source."),
                DialogText("Identify"), Caption("A supported WireView shows a temporary color or rotation. The service restores its original display after 15 seconds or when you close the dialog."),
                DialogText("After recabling"), Caption("Review the connections again. A cable move may leave every hardware ID unchanged. Saving connections does not modify existing power reactions.")));
        }
    }

    private async Task LoadAsync(IMonitoringApi api)
    {
        if (_dirty && TopLevel.GetTopLevel(this) is Window owner
                   && !await ConfirmAsync(owner, "Refresh hardware", "Discard unsaved associations and reload the inventory?", "Reload"))
        {
            return;
        }

        Report("Checking connected devices…");
        LoadOverview(api, await api.GetAssociationsAsync(Shell.StopToken));
    }

    private void LoadOverview(IMonitoringApi api, AssociationOverview overview)
    {
        if (!ReferenceEquals(api, Shell.Api))
        {
            return;
        }

        Shell.UseAssociations(api, overview);

        _loadedApi = api;
        _overview = overview;
        _dirty = false;

        _links.Clear();
        _names.Clear();
        _methods.Clear();
        _labels.Clear();
        _choices.Clear();

        foreach (var link in overview.Settings.Links)
        {
            _links.Add(link.Source, link);
        }

        foreach (var alias in overview.Settings.Names)
        {
            _names.Add(alias.HardwareId, alias.Name);
        }

        var (_, machineName, devices, unavailablePlugins) = overview.Inventory;

        var gpus = devices.Where(item => item.PluginId == NvidiaIdentity.Id).ToArray();
        var monitors = devices.Where(item => item.PluginId is WireViewIdentity.Id or MsiIdentity.Id).ToArray();
        var meters = monitors.Where(CanIdentify).ToArray();

        _content.Children.Clear();

        var cards = new WrapPanel { ItemSpacing = 16, LineSpacing = 12 };

        for (var index = 0; index < gpus.Length; index++)
        {
            var gpu = gpus[index];
            var name = new TextBox
            {
                PlaceholderText = "Optional name", MaxLength = 40, Text = _names.GetValueOrDefault(gpu.HardwareId ?? ""),
                IsEnabled = gpu.HardwareId is not null
            };

            AutomationProperties.SetName(name, $"GPU {index + 1} name");

            name.TextChanged += (_, _) =>
            {
                if (gpu.HardwareId is { } id && (name.Text?.Trim() ?? "") != (_names.GetValueOrDefault(id) ?? ""))
                {
                    _names[id] = name.Text?.Trim() ?? "";
                    Changed();
                }
            };

            var description = gpu.HardwareId is null ? "Identity unavailable" : gpu.AdditionalPlugins.Contains("asus-astral") ? "ROG Astral · Onboard pins linked automatically" : "NVIDIA";
            var card = Field(GpuLabel(gpu, index), name);

            card.Children.Add(Caption(description));
            card.Width = 320;

            ToolTip.SetTip(card, gpu.DeviceId);

            cards.Children.Add(card);
        }

        _content.Children.Add(Section($"Graphics cards · {machineName}", gpus.Length == 0 ? Caption("No graphics cards detected.") : cards));

        var rows = new StackPanel { Spacing = 12 };
        var connections = Section("Monitors and connectors", rows);
        var tools = Actions();

        connections.HeaderActions = tools;
        _content.Children.Add(connections);

        if (monitors.Any(device => device.HardwareId is not null) && gpus.Length > 0)
        {
            tools.Children.Add(ActionButton(gpus.Length == 1 ? "Verify connections" : "Check connections", "refresh", () => RunAsync(CheckAsync)));
        }

        if (meters.Length is > 1 and <= 6)
        {
            tools.Children.Add(ActionButton("Identify all", "display-action", () => IdentifyAsync(meters)));
        }

        if (monitors.Length == 0)
        {
            rows.Children.Add(Caption("No external monitors detected. Connect a WireView or MSI PSU and refresh."));
        }

        var available = gpus.Where(gpu => gpu.HardwareId is not null).ToArray();
        foreach (var device in monitors)
        {
            var title = device.PluginId == WireViewIdentity.Id
                ? $"{device.Name} · {device.DeviceId.ToUpperInvariant()}"
                : device.Name + (monitors.Count(item => item.Name == device.Name) > 1 ? $" · #{Array.IndexOf(monitors, device) + 1}" : "");

            foreach (var connector in device.Connectors.Length == 0 ? new string?[] { null } : device.Connectors)
            {
                var label = connector is null ? title : $"{title} · Connector {connector}";
                var heading = DialogText(label);

                ToolTip.SetTip(heading, device.DeviceId);

                var actions = Actions();
                if (CanIdentify(device))
                {
                    actions.Children.Add(ActionButton("Identify", "display-action", () => IdentifyAsync([device])));
                }

                if (device.HardwareId is not { } id)
                {
                    rows.Children.Add(Columns(heading, Caption("Unique hardware identity unavailable. Refresh to retry.")));
                    continue;
                }

                var source = new MonitorSource(device.PluginId, id, connector);
                var saved = _links.GetValueOrDefault(source);
                var automatic = gpus.Length == 1 && available.Length == 1;

                List<string> options =
                [
                    automatic ? "Automatic" : "Unassigned", "Unused",
                    .. available.Select(gpu => overview.GpuName(gpu) == gpu.Name
                        ? GpuLabel(gpu, Array.IndexOf(gpus, gpu))
                        : $"{overview.GpuName(gpu)} · GPU {Array.IndexOf(gpus, gpu) + 1}")
                ];

                var selected = saved is null ? 0 : saved.GpuId is null ? 1 : Array.FindIndex(available, gpu => gpu.HardwareId == saved.GpuId) + 2;

                if (saved?.GpuId is not null && selected == 1)
                {
                    selected = options.Count;
                    options.Add("Saved GPU unavailable");
                }

                var choice = new ComboBox { ItemsSource = options, SelectedIndex = selected, HorizontalAlignment = HorizontalAlignment.Stretch };
                AutomationProperties.SetName(choice, label + " GPU");

                _choices.Add(source, choice);

                var method = Caption();
                Watch(method, Shell, UpdateMethod, nameof(Shell.Associations));

                _methods.Add(source, method);
                _labels.Add(source, label);

                choice.SelectionChanged += (_, _) =>
                {
                    var index = choice.SelectedIndex;
                    switch (index)
                    {
                        case < 0:
                            return;
                        case 0:
                            _links.Remove(source);
                            break;
                        default:
                            {
                                if (index >= available.Length + 2 && saved is not null)
                                {
                                    _links[source] = saved;
                                }
                                else
                                {
                                    _links[source] = new(source, index == 1 ? null : available[index - 2].HardwareId,
                                        index == 1 ? "Unused" : "Manual", default);
                                }

                                break;
                            }
                    }

                    UpdateMethod();
                    Changed();
                };

                var row = Columns(new StackPanel { Spacing = 3, Children = { heading, method } }, choice, actions);

                StackAtNarrowWidth(row, 760);
                rows.Children.Add(row);

                continue;

                void UpdateMethod()
                {
                    method.Text = _links.GetValueOrDefault(source)?.Method
                                  ?? (automatic && Shell.AutomaticSources.Contains(source)
                                      ? $"{overview.GpuName(available[0])} · Only GPU detected"
                                      : "Unassigned");
                }
            }
        }

        foreach (var missing in _links.Values.Where(link => !_choices.ContainsKey(link.Source)).ToArray())
        {
            var forget = new CheckBox { Content = "Forget this connection" };
            forget.IsCheckedChanged += (_, _) =>
            {
                if (forget.IsChecked == true)
                {
                    _links.Remove(missing.Source);
                }
                else
                {
                    _links[missing.Source] = missing;
                }

                Changed();
            };

            var id = missing.Source.HardwareId;
            rows.Children.Add(Columns(Caption($"Disconnected · {missing.Source.PluginId} · {id[Math.Max(0, id.Length - 8)..]} {missing.Source.ConnectorId}"), forget));
        }

        foreach (var pending in overview.Displays)
        {
            rows.Children.Add(Columns(Caption($"WireView · {pending.Cue} · {pending.Error ?? "Restoration pending"}"),
                ActionButton("Restore display", "refresh", () => RunAsync(async current =>
                {
                    if (!ReferenceEquals(current, _loadedApi))
                    {
                        throw new ArgumentException("Refresh before restoring this device.");
                    }

                    await current.IdentifyDisplayAsync(new(pending.HardwareId, 0), true, Shell.StopToken);
                    await LoadAsync(current);
                }))));
        }

        SelectMonitor(_address, _connector);

        Report(unavailablePlugins.Length > 0
            ? "Unavailable plugins · " + string.Join(", ", unavailablePlugins)
            : Shell.IsSimulation ? "Simulation starts with your live connections. Checks replay simulated readings. Changes are discarded when simulation ends." : null);
    }

    private async Task CheckAsync(IMonitoringApi api)
    {
        if (_overview is null || !ReferenceEquals(_loadedApi, api) || TopLevel.GetTopLevel(this) is not Window owner)
        {
            return;
        }

        var wizard = new IdentificationWindow(Shell, _overview, _labels, _links);
        var results = await wizard.ShowDialog<HardwareLink[]?>(owner);

        if (wizard.RefreshRequested)
        {
            await LoadAsync(Shell.Api);
            return;
        }

        if (results is null || !ReferenceEquals(api, Shell.Api))
        {
            return;
        }

        var available = _overview.Inventory.Devices.Where(gpu => gpu is { PluginId: NvidiaIdentity.Id, HardwareId: not null }).ToArray();

        foreach (var result in results)
        {
            var index = Array.FindIndex(available, gpu => gpu.HardwareId == result.GpuId);
            if (index >= 0)
            {
                _choices[result.Source].SelectedIndex = index + 2;
                _links[result.Source] = result;
                _methods[result.Source].Text = result.Method;

                Changed();
            }
        }
    }

    private static bool CanIdentify(HardwareDevice device) => device is { PluginId: WireViewIdentity.Id, HardwareId: not null }
                                                              && device.Capabilities.Contains(PluginCapability.DeviceConfigurationRead);

    private Task IdentifyAsync(HardwareDevice[] devices) => ReferenceEquals(_loadedApi, Shell.Api) && TopLevel.GetTopLevel(this) is Window owner
        ? IdentifyDisplayWindow.OpenAsync(owner, Shell, devices) : Task.CompletedTask;

    internal static string GpuLabel(HardwareDevice gpu, int index)
    {
        var parts = gpu.DeviceId.Split('/');
        var location = parts.Length > 1 ? $" · Bus {parts[1]}" : "";
        var name = gpu.Name.StartsWith("Virtual GPU ", StringComparison.Ordinal) ? gpu.Name.Split(" · ").Last() : gpu.Name;

        return $"GPU {index + 1}{location} · {name}";
    }

    private void Changed()
    {
        _dirty = true;

        Report("Review the connections, then save. Existing power reaction targets remain unchanged.");
        UpdateAvailability();
    }

    private async Task SaveAsync(IMonitoringApi api)
    {
        if (_overview is null || !ReferenceEquals(_loadedApi, api))
        {
            throw new ArgumentException("Monitoring changed. Refresh before saving.");
        }

        var draft = _overview.Settings with
        {
            Links = [.. _links.Values],
            Names = [.. _names.Where(pair => pair.Value.Length > 0).Select(pair => new GpuAlias(pair.Key, pair.Value))]
        };

        var result = await api.SaveAssociationsAsync(draft, Shell.StopToken);
        LoadOverview(api, result);

        Report("Hardware associations saved.", "success");
    }

    protected override void UpdateAvailability()
    {
        _save.IsEnabled = !IsBusy && _dirty;
        _refresh.IsEnabled = !IsBusy;
        _content.IsEnabled = !IsBusy;
    }
}

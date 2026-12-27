using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Styling;
using RTXLens.App.Views.Hardware;
using RTXLens.Contracts.Enums;
using RTXLens.Contracts.Fleet;
using RTXLens.Contracts.Sensors;
using RTXLens.Presentation.Settings;
using RTXLens.Presentation.Telemetry;
using static RTXLens.App.Views.Shell.DesktopControls;
using static RTXLens.App.Views.Configuration.WarningsConfigurationView;

namespace RTXLens.App.Views.Shell;

internal sealed partial class FleetDashboardPage
{
    private PinMetric _inspectionMetric;

    private void SelectGpu(string? id)
    {
        _gpu = id;
        _source = null;
        _unassigned = id is null;
        _scroll.Offset = default;

        Render();
    }

    private static StackPanel InspectionTabs(StackPanel parent, string name, List<(string Header, bool Selected, Action Select)> choices)
    {
        var content = new StackPanel { Spacing = 10 };

        var tabs = new TabControl
        {
            Theme = (ControlTheme)Application.Current!.FindResource("ConfigurationTabStripTheme")!,
            ItemsPanel = new FuncTemplate<Panel?>(() => new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 })
        };

        AutomationProperties.SetName(tabs, name);

        var theme = (ControlTheme)Application.Current!.FindResource("ConfigurationTabTheme")!;
        foreach (var choice in choices)
        {
            tabs.Items.Add(new TabItem { Header = choice.Header, Theme = theme, Content = choice.Selected ? content : null });
        }

        tabs.SelectedIndex = choices.FindIndex(choice => choice.Selected);
        parent.Children.Add(tabs);

        tabs.SelectionChanged += (_, e) =>
        {
            if (ReferenceEquals(e.Source, tabs) && tabs.SelectedIndex >= 0)
            {
                choices[tabs.SelectedIndex].Select();
            }
        };

        return content;
    }

    private void Inspection(FleetWorkstation pc, FleetTelemetry sample)
    {
        var cards = new List<(string Header, bool Selected, Action Select)>();
        foreach (var (index, candidate) in sample.Gpus.Index())
        {
            cards.Add(($"GPU {index + 1} · {candidate.Name}", candidate.Id == _gpu, () => SelectGpu(candidate.Id)));
        }

        if (sample.HasUnassignedMonitors || _unassigned)
        {
            cards.Add(("Unassigned monitors", _unassigned, () => SelectGpu(null)));
        }

        var card = sample.Gpus.FirstOrDefault(g => g.Id == _gpu);
        if (_gpu is not null && card is null)
        {
            cards.Add(("GPU unavailable", true, () => { }));
        }

        var gpuPage = InspectionTabs(_body, "Graphics cards", cards);
        if (_gpu is not null && card is null)
        {
            gpuPage.Children.Add(Message("This GPU is no longer reporting.", "warning"));
            return;
        }

        if (sample.Inspection is not { } inspection || inspection.GpuId != _gpu || sample.Monitors is null)
        {
            gpuPage.Children.Add(Message("Requesting live readings from " + pc.Name + "…", "info"));
            return;
        }

        var monitors = sample.Monitors.Where(m => m.GpuId == _gpu).ToArray();
        var devices = new List<(string Header, bool Selected, Action Select)>();

        if (card is not null)
        {
            devices.Add(("GPU Status", _source is null, () => SelectGpu(card.Id)));
        }
        else
        {
            _source ??= monitors.FirstOrDefault()?.Source;
        }

        foreach (var monitor in monitors)
        {
            var name = SourceName(monitor.Source);
            if (monitors.Count(m => SourceName(m.Source) == name) > 1)
            {
                name += $" · {monitor.Source.DeviceId}";
            }

            devices.Add((name, monitor.Source == _source, () =>
            {
                _source = monitor.Source;
                Render();
            }));
        }

        var selected = monitors.FirstOrDefault(m => m.Source == _source);
        if (_source is not null && selected is null)
        {
            devices.Add(($"{SourceName(_source)} · Unavailable", true, () => { }));
        }

        var content = devices.Count == 0 ? gpuPage : InspectionTabs(gpuPage, "Hardware readings", devices);
        if (selected is not null)
        {
            var source = selected.Source;
            content.Children.Add(Caption($"{selected.Name}   ·   {source.DeviceId}" +
                (source.ConnectorId is { } id ? $"   ·   Connector {id}" : "")));
        }

        var warnings = sample.Warnings.Where(w => w.GpuId == _gpu && (card is not null || w.Source == _source)).ToArray();
        if (warnings.Length > 0)
        {
            content.Children.Add(AdaptiveCards(width => width >= 960 && warnings.Length > 1 ? 2 : 1,
                [.. warnings.Select(w => WarningBanner(pc, w))]));
        }

        if (selected is null && (_source is not null || card is null))
        {
            content.Children.Add(Message("The selected monitor is no longer reporting for this connection.", "warning"));
            return;
        }

        var preferences = new AppPreferences { PinMetric = _inspectionMetric };
        var gpu = new GpuStatusViewModel();

        if (card is not null)
        {
            BindReading(() =>
            {
                var now = DateTimeOffset.UtcNow;
                var current = Current(pc.LinkId).Telemetry!.Inspection!;
                var source = new FleetSource("generic-nvidia", card.DeviceId ?? card.Id, null);

                // ReSharper disable once AccessToModifiedClosure - Preferences modification here is fine, nobody else is using it
                gpu.Apply(Snapshot(source, current.GpuSensors, now), null, preferences, now, source.DeviceId, card.Name);

                gpu.CoreTemperature.IsWarning = TemperatureWarning(false);
                gpu.MemoryTemperature.IsWarning = TemperatureWarning(true);
            });
        }

        if (selected is null)
        {
            if (inspection.GpuSensors.Length == 0)
            {
                content.Children.Add(Message("GPU status sensors are unavailable. Select a connected monitor to see its readings.", "info"));
                return;
            }

            AddColumns(GpuStatusPanel.Create(gpu, null, true, showPower: true),
                Stack(GpuStatusPanel.CreatePower(gpu.Diagnostics), GpuStatusPanel.CreatePcie(gpu.Diagnostics)));

            return;
        }

        var sourceId = selected.Source;
        var mask = warnings.Where(w => w.Source == sourceId).Aggregate(0, (bits, w) => bits | (w.Evidence?.PinMask ?? 0));

        Control pins;

        switch (sourceId.PluginId)
        {
            case "msi-psu" when int.TryParse(sourceId.ConnectorId, out var number):
                {
                    var connector = new MsiConnectorViewModel(number);

                    BindReading(() =>
                    {
                        var monitor = Monitor(sourceId);
                        connector.Update(Readings(sourceId, monitor.Sensors, DateTimeOffset.UtcNow), preferences, currentLimit: monitor.Limit);
                    });

                    pins = HardwarePage.CreateMsiConnector(connector, mask);
                    break;
                }
            case "wireview-pro2" or "asus-astral":
                {
                    var panel = new HardwarePanelViewModel(new(sourceId.PluginId, selected.Name, true, PluginState.Ready, null, null, []));

                    var supplies = monitors
                        .Where(m => card is not null && m.Source.PluginId == "msi-psu")
                        .ToArray();

                    BindReading(UpdatePanel);

                    if (supplies is [var supply] && int.TryParse(supply.Source.ConnectorId, out var connector))
                    {
                        preferences = preferences with { ShowWireViewPsuCurrent = true, ShowAsusPsuCurrent = true };

                        BindReading(() => panel.UpdatePsuComparison(Readings(supply.Source, Monitor(supply.Source).Sensors, DateTimeOffset.UtcNow),
                            preferences, connector, supply.Name));
                    }

                    if (panel.IsWireView)
                    {
                        var faults = HardwarePage.CreateFaults(panel);
                        BindTo(faults, IsVisibleProperty, panel, nameof(panel.HasFaults));

                        content.Children.Add(faults);
                    }

                    content.Children.Add(HardwarePage.CreateConnectorSummary(panel, gpu));

                    var chart = HardwarePage.CreateGpuPins(panel, _inspectionMetric, metric =>
                    {
                        _inspectionMetric = metric;
                        Render();
                    }, mask);

                    pins = panel.IsWireView
                        ? Stack(chart, Columns(HardwarePage.Readout(panel.BoardTemperatures, true), HardwarePage.Readout(panel.ExternalTemperatures, true)))
                        : chart;

                    break;

                    void UpdatePanel()
                    {
                        var monitor = Monitor(sourceId);
                        var now = DateTimeOffset.UtcNow;

                        var snapshot = Snapshot(sourceId, monitor.Sensors, now) with
                        {
                            PinWarningLimits = monitor.Limit is { } limit ? [new(sourceId.PluginId, sourceId.DeviceId, limit)] : []
                        };

                        // ReSharper disable once AccessToModifiedClosure - Preferences modification here is fine, nobody else is using it (same as before)
                        panel.Apply(snapshot, preferences with { ShowHeadroom = monitor.Limit.HasValue }, now);
                    }
                }
            default:
                content.Children.Add(Message("This monitor does not support pin inspection.", "info"));
                return;
        }

        if (card is not null && inspection.GpuSensors.Length > 0)
        {
            AddColumns(pins, GpuStatusPanel.Create(gpu, null, false, showPower: true));
        }
        else
        {
            content.Children.Add(pins);
        }

        return;

        bool TemperatureWarning(bool vram) => sample.Warnings
            .Any(w => w.GpuId == _gpu && w.Source.PluginId == "generic-nvidia" && w.Evidence is { Unit: SensorUnit.Celsius } evidence && evidence.Vram == vram);

        FleetMonitor Monitor(FleetSource source) => Current(pc.LinkId).Telemetry!.Monitors!.First(m => m.Source == source && m.GpuId == _gpu);

        void AddColumns(Control left, Control right)
        {
            var columns = Columns(left, right);
            StackAtNarrowWidth(columns, 910, 1.15);

            content.Children.Add(columns);
        }
    }

    private static SensorSnapshot Snapshot(FleetSource source, FleetSensor[] sensors, DateTimeOffset now) =>
        new(0, 0, now, Readings(source, sensors, now), [new(source.PluginId, PluginState.Ready, now, null)], []);

    private static SensorReading[] Readings(FleetSource source, FleetSensor[] sensors, DateTimeOffset now) =>
    [
        .. sensors.Select(s => new SensorReading(new(source.PluginId, source.DeviceId, s.Component, s.Metric, s.Channel, source.ConnectorId),
            s.Unit, s.Value, now))
    ];
}

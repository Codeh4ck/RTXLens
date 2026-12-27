using Avalonia;
using Avalonia.Automation;
using Avalonia.Media;
using RTXLens.Contracts.Enums;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using RTXLens.App.Controls;
using RTXLens.App.Views.Configuration;
using RTXLens.Contracts.Fleet;
using static RTXLens.App.Views.Shell.DesktopControls;
using static RTXLens.App.Views.Configuration.WarningsConfigurationView;

namespace RTXLens.App.Views.Shell;

internal sealed partial class FleetDashboardPage
{
    private static string SourceName(FleetSource source)
    {
        var name = source.PluginId switch
        {
            "asus-astral" => "ROG Astral",
            "wireview-pro2" => "WireView Pro II",
            "msi-psu" => "MSI PSU",
            "generic-nvidia" => "NVIDIA",
            _ => source.PluginId
        };

        return source.ConnectorId is { } connector ? $"{name} · Connector {connector}" : name;
    }

    private void Workstation(FleetWorkstation pc)
    {
        var actions = Choice("Remote actions", true, () =>
        {
            if (TopLevel.GetTopLevel(this) is Window owner)
            {
                var dialog = new RemoteActionsWindow(Current(pc.LinkId), _gpu, _source, _send);
                _ = dialog.ShowDialog(owner);
            }
        });

        actions.IsEnabled = pc.Connection == FleetConnection.Connected && (Monitoring(pc) || !pc.Permissions.HasFlag(FleetPermissions.Monitor));

        var canAct = (pc.Permissions & (FleetPermissions.All & ~(FleetPermissions.Monitor | FleetPermissions.History | FleetPermissions.Notifications))) != 0;

        var body = new StackPanel();

        var panel = Surface(body);
        panel.Padding = new Thickness(0);

        _body.Children.Add(panel);

        var back = Choice("← Fleet", false, () =>
        {
            SelectedLink = null;
            _scroll.Offset = default;

            Render();
        });

        AutomationProperties.SetName(back, "← Fleet");

        back.Content = $"←  Back to {_tab.ToString().ToLowerInvariant()}";
        back.HorizontalAlignment = HorizontalAlignment.Left;

        var heading = Label("Workstation overview", 16);
        heading.HorizontalAlignment = HorizontalAlignment.Center;

        var state = Caption(Monitoring(pc) ? "Live readings" : Health(pc));
        state.HorizontalAlignment = HorizontalAlignment.Right;

        var title = Cells("*,Auto,*", back, heading, state);
        title.Margin = new Thickness(12, 10);

        body.Children.Add(title);

        var health = Health(pc);

        var color = health switch
        {
            "Warning" => "ErrorBrush",
            "Healthy" => "PrimaryBrush",
            "Stale" => "WarningBrush",
            _ => "MutedTextBrush"
        };

        var identity = Cells("Auto,*", Computer(color), Tight(Label(pc.Name), Caption(pc.Host)));

        var badge = Message(health == "Warning" ? $"{pc.Telemetry!.Warnings.Length} active" : health,
            health switch
            {
                "Warning" => "error",
                "Healthy" => "success",
                "Stale" => "warning",
                _ => "info"
            }, true);

        body.Children.Add(Band(Pair(identity, Flow(badge, IconChoice("Permissions", "Protection", _permissions, () =>
        {
            _permissions = !_permissions;
            Render();
        }), canAct ? actions : IconTitle("Protection", "Read-only", "MutedTextBrush", 13))), 14));

        if (_permissions)
        {
            body.Children.Add(Section("Permissions granted on " + pc.Name, FleetView.PermissionChecklist(pc.Permissions)));
        }

        var live = Monitoring(pc);
        if (!live)
        {
            var reason = !pc.Permissions.HasFlag(FleetPermissions.Monitor) ? "Live monitoring is disabled on this workstation." :
                pc.LastReading is { } last ? $"{health} · Last known readings from {last.ObservedAt.LocalDateTime:g}. Excluded from live totals." :
                pc.LastSeen is { } seen ? $"{health} · Last seen {seen.LocalDateTime:g}" : "Waiting for fresh readings.";

            body.Children.Add(Band(Message(reason, "info")));

            if (Cards(pc).Length == 0)
            {
                return;
            }
        }

        var total = Live(() => Format(Power(Cards(Current(pc.LinkId))), "W"), 23);

        var plot = Tight(Pair(Tight(Caption(live ? "Total GPU board power" : "Last recorded GPU board power"), total),
            Live(
                () => Current(pc.LinkId).PowerTrend is { Length: > 0 } trend ? $"{trend.Length} s   ·   Peak {Format(trend.Max(), "W")}" :
                    live ? "" : "Saved snapshot", 13, "MutedTextBrush")));

        if (live)
        {
            plot.Children.Add(Trend(pc.LinkId, total, 94));
            plot.Children.Add(Pair(Live(() => $"−{Current(pc.LinkId).PowerTrend.Length} s", 12, "MutedTextBrush"), Caption("Now")));
        }

        body.Children.Add(Band(plot));

        foreach (var (index, card) in Cards(pc).Index())
        {
            var warnings = pc.Telemetry?.Warnings.Where(w => w.GpuId == card.Id).ToArray() ?? [];
            var targeted = warnings.Length > 0;
            var viewing = _gpu == card.Id;

            var name = Tight(Caption($"GPU {index + 1}"), Label(card.Name, 14));

            var line = Cells("1.9*,1.2*,*,*,*,16", name, Tight(Caption("Board power"), Live(() => Format(ReadCard().Watts, "W"))),
                Temperature(false), Temperature(true), Tight(Caption("Load"), Live(() => Format(ReadCard().Usage, "%"))),
                live ? Marker("Next", viewing ? "PrimaryBrush" : "MutedTextBrush") : Caption(""));

            var group = new StackPanel { Spacing = 6 };

            if (live)
            {
                var choose = Choice(card.Name, false, () =>
                {
                    _gpu = viewing ? null : card.Id;
                    _source = null;

                    Render();

                    if (!viewing)
                    {
                        _scroll.ScrollToEnd();
                    }
                });

                choose.Content = line;
                choose.Classes.Add("column-sort");
                choose.HorizontalAlignment = choose.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                choose.Padding = new Thickness(0);

                AutomationProperties.SetName(choose, $"Inspect GPU {index + 1}");

                group.Children.Add(choose);
            }
            else
            {
                group.Children.Add(line);
            }

            if (targeted)
            {
                var alerts = Flow();

                foreach (var warning in warnings)
                {
                    var value = warning.Evidence is { Measured: { } reading } evidence ? " · " + Reading(evidence, reading) : "";
                    var alert = Choice(warning.Title + value, false, () => Inspect(pc.LinkId, warning));

                    alert.Content = IconTitle(Symbol(warning.Evidence), warning.Title + value, "ErrorBrush", 13);
                    alert[!BorderBrushProperty] = new DynamicResourceExtension("ErrorBrush");

                    AutomationProperties.SetName(alert, warning.Title);

                    alerts.Children.Add(alert);
                }

                group.Children.Add(alerts);
            }

            var section = Band(group, 13);
            if (targeted)
            {
                section.Background = new SolidColorBrush(Color.FromArgb(17, 255, 121, 151));
                section.BorderBrush = new SolidColorBrush(Color.FromArgb(110, 255, 121, 151));
                section.BorderThickness = new Thickness(1);
                section.CornerRadius = new CornerRadius(6);
                section.Margin = new Thickness(10, 0, 10, 10);
            }

            if (viewing)
            {
                section[!BorderBrushProperty] = new DynamicResourceExtension("PrimaryBrush");
            }

            body.Children.Add(section);
            continue;

            FleetGpu ReadCard() => Cards(Current(pc.LinkId))[index];

            Control Temperature(bool memory)
            {
                var alarm = warnings.Any(w => w.Evidence is { Unit: SensorUnit.Celsius } e && e.Vram == memory);

                return Tight(Caption(memory ? "VRAM" : "Core"),
                    Live(() => Format(memory ? ReadCard().VramCelsius : ReadCard().CoreCelsius, "°C"), 15, alarm ? "ErrorBrush" : "TextBrush"));
            }
        }

        if (!live || pc.Telemetry is not { } sample)
        {
            return;
        }

        if (sample.Monitors?.Any(m => m.GpuId is null) == true)
        {
            _body.Children.Add(Choice("Unassigned monitors", _gpu is null, () =>
            {
                _gpu = null;
                _source = sample.Monitors.First(m => m.GpuId is null).Source;

                Render();
                _scroll.ScrollToEnd();
            }));
        }

        if (_gpu is null && _source is null)
        {
            return;
        }

        foreach (var warning in sample.Warnings.Where(w => w.GpuId == _gpu || w.GpuId is null))
        {
            _body.Children.Add(WarningBanner(pc, warning));
        }

        var pins = PinReadings(pc.LinkId, sample);
        if (sample.Gpus.FirstOrDefault(card => card.Id == _gpu) is not { } selected)
        {
            if (_gpu is not null)
            {
                _body.Children.Add(Message("The selected GPU is no longer reporting."));
            }
            else
            {
                _body.Children.Add(pins);
            }

            return;
        }

        var status = Section("GPU status", Stack(
            Metric("Board power", () => Format(Read().Watts, "W")),
            Metric("GPU usage", () => Format(Read().Usage, "%")),
            Metric("Core temperature", () => Format(Read().CoreCelsius, "°C")),
            Metric("VRAM temperature", () => Format(Read().VramCelsius, "°C")),
            Metric("VRAM used", () => Read() is { MemoryUsedMb: { } used, MemoryTotalMb: { } memoryTotal }
                ? $"{used / 1024:N2} / {memoryTotal / 1024:N2} GB"
                : "—"),
            Metric("Power limit", () => Format(Read().PowerLimit, "W"))));

        var columns = Columns(pins, status);
        StackAtNarrowWidth(columns, 880, 1.3);

        _body.Children.Add(columns);

        return;

        FleetGpu Read() => Current(pc.LinkId).Telemetry!.Gpus.First(g => g.Id == selected.Id);
    }

    private Control Metric(string label, Func<string> value) =>
        Surface(Pair(Label(label), Live(value, 16, "PrimaryBrush")), fill: "InsetBrush");

    private Control PinReadings(Guid link, FleetTelemetry sample)
    {
        if (sample.Monitors is null)
        {
            return Section("Pin current", Caption("Requesting device readings…"));
        }

        var sources = sample.Monitors.Where(m => m.GpuId == _gpu).ToArray();
        if (sources.Length == 0)
        {
            return Section("Pin current", Caption("No pin monitor is reporting for this selection."));
        }

        if (_source?.PluginId == "generic-nvidia")
        {
            _source = null;
        }

        _source ??= sources[0].Source;

        var choices = new WrapPanel { ItemSpacing = 6, LineSpacing = 6 };
        foreach (var monitor in sources)
        {
            var name = SourceName(monitor.Source);
            if (sources.Count(item => SourceName(item.Source) == name) > 1)
            {
                name += $" · {monitor.Source.DeviceId}";
            }

            choices.Children.Add(Choice(name, monitor.Source == _source, () => { _source = monitor.Source; Render(); }));
        }

        if (sources.FirstOrDefault(m => m.Source == _source) is not { } selected)
        {
            return Section("Pin current", Stack(choices, Caption("The selected monitor is no longer reporting for this GPU.")));
        }

        Control[] pins =
        [
            .. Enumerable.Range(1, 6).Select(pin =>
            {
                var bar = new PinBar { Label = $"P{pin}" };
                BindReading(() =>
                {
                    var device = Read();
                    var amps = device.Amps[pin - 1];

                    bar.Reading = amps.HasValue ? $"{amps:N2} A" : "—";
                    bar.FillFraction = Math.Clamp(amps.GetValueOrDefault() / 10, 0, 1);

                    bar.Classes.Set("overflow", amps > 10);
                    bar.Classes.Set("error", device.Limit is > 0 && amps >= device.Limit);
                });

                return bar;
            })
        ];

        var summary = Live(() =>
        {
            var device = Read();
            var total = device.Amps.All(value => value.HasValue) ? $"{device.Amps.Sum():N2} A" : "—";

            return device.Voltage.HasValue ? $"{total}   ·   {device.Voltage:N2} V" : total;
        });

        var spread = Live(() =>
        {
            var amps = Read().Amps;
            return amps.All(v => v.HasValue) ? $"{amps.Max() - amps.Min():N2} A" : "—";
        });

        return Section("Pin current", Stack(choices, Pair(Caption(selected.Name), summary), Columns(pins),
            Pair(Caption("Current spread"), spread)));

        FleetMonitor Read() => Current(link).Telemetry!.Monitors!.First(m => m.Source == selected.Source);
    }
}

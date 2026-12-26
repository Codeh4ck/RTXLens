using Avalonia;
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

        actions.IsEnabled = pc.Connection == FleetConnection.Connected;

        _body.Children.Add(Pair(Pair(Choice("← Fleet", false, () =>
            {
                SelectedLink = null;
                _scroll.Offset = default;

                Render();
            }), Stack(Label(pc.Name, 22), Caption($"Remote   ·   {pc.Host}   ·   {pc.Connection}")), "Auto,*"),
            Pair(Choice("Permissions", _permissions, () =>
            {
                _permissions = !_permissions;
                Render();
            }), actions, "Auto,Auto")));

        if (_permissions)
        {
            _body.Children.Add(Section("Permissions granted on " + pc.Name, FleetView.PermissionChecklist(pc.Permissions)));
        }

        if (pc.Connection != FleetConnection.Connected)
        {
            _body.Children.Add(Message(pc.LastSeen is { } seen ? $"Offline · Last seen {seen.LocalDateTime:g}" : pc.Connection.ToString()));
            return;
        }

        var sample = pc.Telemetry;
        if (!pc.Permissions.HasFlag(FleetPermissions.Monitor) || sample is null)
        {
            _body.Children.Add(Message(!pc.Permissions.HasFlag(FleetPermissions.Monitor)
                ? "Live monitoring is disabled on this workstation."
                : "Waiting for fresh readings from this workstation.", "info"));

            return;
        }

        if (_gpu is null && sample.Gpus.Length > 0 && !IsUnassigned(sample))
        {
            _gpu = sample.Gpus[0].Id;
        }

        Control[] cards =
        [
            .. sample.Gpus.Select((card, index) =>
            {
                var button = Choice(card.Name, _gpu == card.Id, () =>
                {
                    _gpu = card.Id;
                    _source = null;

                    Render();
                });

                button.HorizontalAlignment = HorizontalAlignment.Stretch;
                button.HorizontalContentAlignment = HorizontalAlignment.Stretch;

                var count = sample.Warnings.Count(w => w.GpuId == card.Id);
                var description = Stack(Label($"GPU {index + 1} · {card.Name}"),
                    Live(() => Format(Gpu().CoreCelsius, "°C") + (count > 0 ? $"   ·   {count} active" : ""), 13,
                        count > 0 ? "ErrorBrush" : "MutedTextBrush"));

                button.Content = Pair(Pair(new Image { Source = Icon("connection-gpu"), Width = 70, Height = 40 }, description, "Auto,*"),
                    Live(() => Format(Gpu().Watts, "W"), 17, "PrimaryBrush"));

                return button;

                FleetGpu Gpu() => Current(pc.LinkId).Telemetry!.Gpus[index];
            })
        ];

        if (cards.Length > 0)
        {
            _body.Children.Add(AdaptiveCards(w => Math.Min(cards.Length, w < 850 ? 1 : w < 1350 ? 2 : 3), cards));
        }

        if (sample.Monitors?.Any(m => m.GpuId is null) == true)
        {
            _body.Children.Add(Choice("Unassigned monitors", _gpu is null, () =>
            {
                _gpu = null;
                _source = sample.Monitors.First(m => m.GpuId is null).Source;

                Render();
            }));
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
            Metric("VRAM used", () => Read() is { MemoryUsedMb: { } used, MemoryTotalMb: { } total }
                ? $"{used / 1024:N2} / {total / 1024:N2} GB"
                : "—"),
            Metric("Power limit", () => Format(Read().PowerLimit, "W"))));

        var columns = Columns(pins, status);
        StackAtNarrowWidth(columns, 880, 1.3);

        _body.Children.Add(columns);

        return;

        FleetGpu Read() => Current(pc.LinkId).Telemetry!.Gpus.First(g => g.Id == selected.Id);
    }

    private bool IsUnassigned(FleetTelemetry sample) => _source is not null &&
                                                        (sample.Monitors?.Any(m => m.Source == _source && m.GpuId is null) == true ||
                                                         sample.Warnings.Any(w => w.Source == _source && w.GpuId is null));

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

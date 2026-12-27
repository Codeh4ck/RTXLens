using Avalonia;
using Avalonia.Automation;
using Avalonia.Media;
using RTXLens.Contracts.Enums;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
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

        var canAct = (pc.Permissions & (FleetPermissions.EditProfiles | FleetPermissions.LimitPower | FleetPermissions.RestorePower | FleetPermissions.ClearFaults | FleetPermissions.Shutdown | FleetPermissions.ApprovedActions)) != 0;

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

        Control heading = Inspecting ? Choice("← Workstation overview", false, () => Inspect(pc.LinkId, null)) : Label("Workstation overview", 16);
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
            "Stale" or "Attention" => "WarningBrush",
            _ => "MutedTextBrush"
        };

        var identity = Cells("Auto,*", Computer(color), Tight(Label(pc.Name), Caption(pc.Host)));

        var badge = Message(health == "Warning" ? $"{pc.Telemetry!.Warnings.Length} active" : health,
            health switch
            {
                "Warning" => "error",
                "Healthy" => "success",
                "Stale" or "Attention" => "warning",
                _ => "info"
            }, true);

        var controls = Flow(badge);
        controls.HorizontalAlignment = HorizontalAlignment.Right;

        if (!Inspecting && pc.Permissions.HasFlag(FleetPermissions.Notifications))
        {
            controls.Children.Add(TestNotification(pc));
        }

        controls.Children.Add(IconChoice("Permissions", "Protection", _permissions, () =>
        {
            _permissions = !_permissions;
            Render();
        }));

        controls.Children.Add(canAct ? actions : IconTitle("Protection", "Read-only", "MutedTextBrush", 13));

        var headingRow = Pair(identity, controls);
        StackAtNarrowWidth(headingRow, 750, 1);

        body.Children.Add(Band(headingRow, 14));

        if (_dashboard!.Policies.Any(p => p.Includes(pc.LinkId, _dashboard.Groups)))
        {
            body.Children.Add(Band(PolicySummary(pc, _gpu)));
        }

        if (!Inspecting)
        {
            MonitoringNotices([pc], body);
        }

        if (_permissions)
        {
            body.Children.Add(Section("Permissions granted on " + pc.Name, FleetView.PermissionChecklist(pc.Permissions)));
        }

        if (!Inspecting)
        {
            var memberships = Flow(Caption("Groups"));

            foreach (var group in _fleet!.Groups.Where(g => g.Members.Contains(pc.LinkId)))
            {
                memberships.Children.Add(IconChoice(group.Name, "Groups", false, () => NavigateTo(SectionTab.Workstations, group.Id)));
            }

            if (memberships.Children.Count == 1)
            {
                memberships.Children.Add(Label("Ungrouped", 13));
            }

            body.Children.Add(Band(Pair(memberships, Choice("Manage groups", false, () => NavigateTo(SectionTab.Groups, null)))));
        }

        var live = Monitoring(pc);

        switch (live)
        {
            case false:
                {
                    var reason = !pc.Permissions.HasFlag(FleetPermissions.Monitor) ? "Live monitoring is disabled on this workstation." :
                        pc.LastReading is { } last ? $"{health} · Last known readings from {last.ObservedAt.LocalDateTime:g}. Excluded from live totals." :
                        pc.LastSeen is { } seen ? $"{health} · Last seen {seen.LocalDateTime:g}" : "Waiting for fresh readings.";

                    body.Children.Add(Band(Message(reason, "info")));

                    if (Cards(pc).Length == 0)
                    {
                        return;
                    }

                    break;
                }
            case true when Inspecting:
                Inspection(pc, pc.Telemetry!);
                return;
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

            var name = Tight(Caption($"GPU {index + 1}"), Label(card.Name, 14));

            var line = Cells("1.9*,1.2*,*,*,*,16", name, Tight(Caption("Board power"), Live(() => Format(ReadCard().Watts, "W"))),
                Temperature(false), Temperature(true), Tight(Caption("Load"), Live(() => Format(ReadCard().Usage, "%"))),
                live ? Marker("Next", "MutedTextBrush") : Caption(""));

            var group = new StackPanel { Spacing = 6 };

            if (live)
            {
                var choose = Choice(card.Name, false, () => SelectGpu(card.Id));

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

        if (live && pc.Telemetry is { HasUnassignedMonitors: true })
        {
            _body.Children.Add(Choice("Unassigned monitors", false, () => SelectGpu(null)));
        }
    }
}

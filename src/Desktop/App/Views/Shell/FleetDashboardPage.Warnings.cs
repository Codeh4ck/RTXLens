using RTXLens.Contracts.Enums;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using RTXLens.App.Views.Configuration;
using RTXLens.Contracts.Fleet;
using static RTXLens.App.Views.Shell.DesktopControls;
using static RTXLens.App.Views.Configuration.WarningsConfigurationView;

namespace RTXLens.App.Views.Shell;

internal sealed partial class FleetDashboardPage
{
    private static string GpuName(FleetWorkstation pc, string? id)
    {
        var index = Array.FindIndex(Cards(pc), g => g.Id == id);
        return index >= 0 ? $"GPU {index + 1}" : id is null ? "Unassigned" : "Unavailable";
    }

    private void Warnings(FleetWorkstation[] pcs, StackPanel results)
    {
        MonitoringNotices(pcs, results);

        var count = 0;
        var affected = 0;

        foreach (var pc in pcs)
        {
            var warnings = (pc.Telemetry?.Warnings ?? [])
                .Where(w => _topic == 0 || _topic == w.Evidence?.Unit switch
                {
                    SensorUnit.Amperes or SensorUnit.Percent => 1, SensorUnit.Volts => 2, SensorUnit.Celsius => 3, _ => 4
                })
                .OrderByDescending(w => w.StartedAt)
                .ToArray();

            if (warnings.Length == 0)
            {
                continue;
            }

            count += warnings.Length;
            affected += warnings.Select(w => w.GpuId).OfType<string>().Distinct().Count();

            var permissions = _permissionsLink == pc.LinkId;

            var controls = Flow();
            controls.HorizontalAlignment = HorizontalAlignment.Right;

            if (pc.Permissions.HasFlag(FleetPermissions.Notifications))
            {
                controls.Children.Add(TestNotification(pc));
            }

            controls.Children.Add(IconChoice("Permissions", "Protection", permissions, () =>
            {
                _permissionsLink = permissions ? null : pc.LinkId;
                RenderResults();
            }));

            controls.Children.Add(IconChoice("View PC", "Next", false, () => Inspect(pc.LinkId, null)));

            var header = Pair(Flow(Computer("ErrorBrush"),
                    Label(pc.Name, 16), Caption(pc.Host), Message($"{warnings.Length} active", "error", true)),
                controls);

            StackAtNarrowWidth(header, 730, 1);

            var heading = Band(header, 7);
            heading.BorderThickness = new Thickness(0);
            heading.Background = new SolidColorBrush(Color.FromArgb(22, 255, 121, 151));

            var group = new StackPanel
            {
                Children =
                {
                    heading
                }
            };

            if (permissions)
            {
                group.Children.Add(Section("Permissions granted on " + pc.Name, FleetView.PermissionChecklist(pc.Permissions)));
            }

            foreach (var warning in warnings)
            {
                group.Children.Add(WarningRow(pc, warning));
            }

            var panel = Surface(group, fill: "InsetBrush");
            panel.Padding = new Thickness(0);

            var frame = new Border
            {
                BorderThickness = new Thickness(3, 0, 0, 0),
                CornerRadius = new CornerRadius(8),
                [!Border.BorderBrushProperty] = new DynamicResourceExtension("ErrorBrush"),
                Margin = new Thickness(12, 0, 12, 12),
                Child = panel
            };

            results.Children.Add(frame);
        }

        results.Children.Add(Band(count > 0 ? Caption($"{count} active · {Gpus(affected)} affected") :
            Message("No active warnings match this selection.", "info")));
    }

    private static Control Gauge(FleetEvidence? evidence)
    {
        switch (evidence)
        {
            case { PinMask: > 0 }:
                {
                    var strip = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 3
                    };

                    for (var i = 0; i < 6; i++)
                    {
                        var flagged = (evidence.PinMask & (1 << i)) != 0;

                        var cell = Surface(Label($"{i + 1}", 12, flagged ? "WindowBackgroundBrush" : "MutedTextBrush"),
                            flagged ? "ErrorBrush" : "PanelBorderBrush", flagged ? "ErrorBrush" : "PanelBrush");

                        cell.CornerRadius = new CornerRadius(3);
                        cell.Padding = new Thickness(5, 4);

                        strip.Children.Add(cell);
                    }

                    return strip;
                }
            case { Unit: SensorUnit.Celsius, Measured: { } temperature }:
                {
                    var max = Math.Max(110, Math.Max(temperature, evidence.Limit));

                    const int segments = 24;

                    var gauge = new Grid { Height = 23, Width = 128, HorizontalAlignment = HorizontalAlignment.Left, ColumnSpacing = 1.5 };
                    var tick = Math.Clamp((int)(evidence.Limit * segments / max), 0, segments - 1);

                    for (var i = 0; i < segments; i++)
                    {
                        gauge.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));

                        var color = i == tick ? "TextBrush" :
                            i * max / segments >= temperature ? "PanelBorderBrush" :
                            i > tick ? "ErrorBrush" : "HudInputStrokeBrush";

                        var segment = new Border { [!Border.BackgroundProperty] = new DynamicResourceExtension(color) };
                        Grid.SetColumn(segment, i);

                        gauge.Children.Add(segment);
                    }

                    return gauge;
                }
            default:
                return Caption("");
        }
    }

    private Control WarningRow(FleetWorkstation pc, FleetWarning warning)
    {
        var key = (pc.LinkId, warning.EpisodeId);
        var expanded = _expanded == key;
        var acting = _actions == key;
        var gpu = Cards(pc).FirstOrDefault(c => c.Id == warning.GpuId);
        var name = GpuName(pc, warning.GpuId);
        var identity = Pair(new Image { Source = Icon("connection-gpu"), Width = 50, Height = 34 },
            Tight(Label(name, 14, "ErrorBrush"), Caption(gpu?.Name ?? warning.Source.DeviceId)), "Auto,*");

        var description = Tight(Pair(Marker(Symbol(warning.Evidence), "ErrorBrush"), Label(warning.Title, 15), "Auto,*"),
            Caption(SourceName(warning.Source) + PinNames(warning.Evidence)),
            Live(() => Elapsed(warning.StartedAt, DateTimeOffset.Now), 12, "MutedTextBrush"));

        var held = gpu?.DeviceId is { } id ? pc.State?.HeldLimits.FirstOrDefault(l => l.GpuId == id) : null;

        var status = held is not null ? $"{held.Applied / 1000m:0.##} W · {(held.Restoring ? "Restoring" : "Limit held")}" :
            warning.LastNotificationAt is { } at ? $"Last notification · {at.LocalDateTime:t}" : "Active warning";

        var tray = new WrapPanel { ItemSpacing = 8, LineSpacing = 6 };

        if (gpu is not null)
        {
            if (held is null)
            {
                Offer(WorkstationAction.LimitPower, "Limit GPU power");
            }
            else if (!held.Restoring)
            {
                Offer(WorkstationAction.RestorePower, "Restore power");
            }
        }

        if (warning.Source.PluginId == "wireview-pro2")
        {
            Offer(WorkstationAction.ClearFaults, "Clear WireView faults");
        }

        Offer(WorkstationAction.RunSafeguard, "Safeguard+");
        Offer(WorkstationAction.SaveProfile, "Warning profiles");
        Offer(WorkstationAction.Shutdown, "Shut down PC");

        var reactions = Tight(Label(status, 12, held is null ? "MutedTextBrush" : "PrimaryBrush"),
            tray.Children.Count == 0
                ? IconTitle("Protection", "Read-only", "MutedTextBrush", 12)
                : IconChoice("Remote actions", "Adjust", acting, () =>
                {
                    _actions = acting ? null : key;
                    RenderResults();
                }));

        if (pc.AcknowledgedEpisodes.Contains(warning.EpisodeId))
        {
            reactions.Children.Add(IconTitle("Cleared", "Acknowledged", "SuccessBrush", 13));
        }
        else
        {
            var acknowledge = Choice("Acknowledge", false, () => _ = AcknowledgeAsync(pc, warning));
            acknowledge.IsEnabled = !_acknowledging.Contains(key);

            ToolTip.SetTip(acknowledge, "Dismiss this episode on the manager. Protection stays active.");
            reactions.Children.Add(acknowledge);
        }

        var detail = Disclosure(expanded, () =>
        {
            _expanded = expanded ? null : key;
            RenderResults();
        });

        var info = Cells("1.2*,1.5*,0.85*", identity, description, Values(warning.Evidence, "ErrorBrush"));

        reactions.MinWidth = 128;

        var tools = Cells("*,Auto,Auto", Gauge(warning.Evidence), detail, reactions);
        var line = Columns(info, tools);

        StackAtNarrowWidth(line, 830, 1.4);

        var row = Stack(line);

        if (expanded)
        {
            row.Children.Add(Pair(Tight(Label(warning.Detail),
                    Caption($"{warning.Source.DeviceId}   ·   Started {warning.StartedAt.LocalDateTime:g}")),
                Choice(gpu is null ? "View source" : "Inspect GPU", false, () => Inspect(pc.LinkId, warning))));
        }

        if (acting && tray.Children.Count > 0)
        {
            var actions = Surface(Stack(Pair(IconTitle("Adjust", "Remote actions", "PrimaryBrush"), Caption(warning.Title)),
                Label($"{pc.Name} · {name} · {gpu?.Name ?? warning.Source.DeviceId}", 13), tray), "PrimaryBrush");

            actions.BorderThickness = new Thickness(3, 0, 0, 0);
            actions.CornerRadius = new CornerRadius(0);
            actions.Background = new SolidColorBrush(Color.FromArgb(13, 49, 229, 211));
            actions.Margin = new Thickness(-14, 0, -14, -9);

            row.Children.Add(actions);
        }

        return Band(row, 9);

        void Offer(WorkstationAction action, string label)
        {
            if (Monitoring(pc) && pc.Permissions.HasFlag(WorkstationCommand.Required(action)))
            {
                var icon = action switch
                {
                    WorkstationAction.LimitPower => "Power",
                    WorkstationAction.RestorePower => "History",
                    WorkstationAction.ClearFaults => "Delete",
                    WorkstationAction.RunSafeguard => "Protection",
                    WorkstationAction.Shutdown => "Warning",
                    _ => "Adjust"
                };

                tray.Children.Add(IconChoice(label, icon, false, () =>
                {
                    var current = Current(pc.LinkId);

                    if (TopLevel.GetTopLevel(this) is Window owner
                        && Monitoring(current)
                        && current.Telemetry!.Warnings.Any(w => w.EpisodeId == warning.EpisodeId &&
                                                                w.Source == warning.Source &&
                                                                w.GpuId == warning.GpuId)
                        && current.Permissions.HasFlag(WorkstationCommand.Required(action)))
                    {
                        var dialog = new RemoteActionsWindow(current, warning.GpuId, warning.Source,
                            (link, command, token) => _send(link, command.Action == action
                                ? command with { WarningEpisodeId = warning.EpisodeId }
                                : command, token), action);

                        _ = dialog.ShowDialog(owner);
                    }
                }));
            }
        }
    }
}

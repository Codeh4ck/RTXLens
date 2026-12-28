using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using RTXLens.App.Controls;
using RTXLens.Contracts.Fleet;
using static RTXLens.App.Views.Configuration.ConfigurationPage;
using static RTXLens.App.Views.Configuration.WarningsConfigurationView;
using static RTXLens.App.Views.Shell.DesktopControls;

namespace RTXLens.App.Views.Configuration;

internal sealed partial class FleetView
{
    private static readonly (FleetPermissions Permission, string Name)[] Grants =
    [
        (FleetPermissions.Monitor, "View live readings"),
        (FleetPermissions.History, "View warning history"),
        (FleetPermissions.Notifications, "Receive notifications"),
        (FleetPermissions.EditProfiles, "Edit warning profiles"),
        (FleetPermissions.ApprovedActions, "Run approved actions"),
        (FleetPermissions.LimitPower, "Limit GPU power"),
        (FleetPermissions.RestorePower, "Restore GPU power"),
        (FleetPermissions.ClearFaults, "Clear device faults"),
        (FleetPermissions.Shutdown, "Shut down this PC"),
        (FleetPermissions.ManageMonitoring, "Manage monitoring settings"),
        (FleetPermissions.ManageNotifications, "Manage notifications"),
        (FleetPermissions.ManageRetention, "Manage event log retention"),
        (FleetPermissions.ConfigurePower, "Configure automatic power limits"),
        (FleetPermissions.ConfigureShutdown, "Configure automatic shutdown"),
        (FleetPermissions.EnforcePolicies, "Enforce policies")
    ];

    private readonly ContentControl _permissionsAlert = Alert();
    private readonly HashSet<Guid> _approvedBindings = [];

    private Guid? _editingLink;
    private FleetPermissions _rights;
    private FleetPermissions _savedRights;
    private Guid[] _savedBindings = [];

    private static Control Badge(FleetPeer peer) =>
        Message(peer.Connection == FleetConnection.Pending ? "Awaiting approval" : peer.Connection.ToString(),
            peer.Connection == FleetConnection.Connected ? "success" : "warning", true);

    private static readonly Geometry TrashIcon = Geometry.Parse("M8 3H16V5H21V7H3V5H8Z M5 9H19L18 21H6Z M9 11L9.5 19H11L10.5 11Z M13.5 11L13 19H14.5L15 11Z");

    private static Button TrashButton(string label, Func<Task> click)
    {
        var icon = new PathIcon { Data = TrashIcon, Width = 16, Height = 16 };
        var button = IconButton(label, icon, click);

        button.Classes.Add("error-action");
        return button;
    }

    private static Button RemoveButton(string label, Func<Task> click)
    {
        var button = ActionButton(label, click);
        button[!BorderBrushProperty] = new DynamicResourceExtension("ErrorBrush");

        return button;
    }

    internal static Control PermissionChecklist(FleetPermissions permissions)
    {
        Control[] grants =
        [
            .. Grants.Select(item =>
            {
                var enabled = permissions.HasFlag(item.Permission);

                return new CheckBox
                {
                    Content = Title(item.Name, enabled ? "TextBrush" : "MutedTextBrush", 14),
                    IsChecked = enabled,
                    IsEnabled = false,
                    Opacity = enabled ? 1 : 0.7,
                    Resources =
                    {
                        ["CheckBoxCheckBackgroundFillCheckedDisabled"] = Application.Current!.FindResource("HudAccentBrush")!,
                        ["CheckBoxCheckGlyphForegroundCheckedDisabled"] = Application.Current!.FindResource("HudOnAccentBrush")!
                    }
                };
            })
        ];

        return AdaptiveCards(w => w >= 750 ? 3 : w >= 475 ? 2 : 1, grants);
    }

    private SectionPanel Workstations(FleetStatus status)
    {
        var list = Stack(_workstationAlert);
        var section = Section("Managed workstations", list);

        if (status.InvitationExpires is not null)
        {
            section.HeaderActions = ActionButton("Cancel pairing", "cancel-action", () => RunAsync(_workstationAlert, async api =>
            {
                await api.CancelEnrollmentInvitationAsync(Shell.StopToken);
                await RefreshPanelsAsync(api);
            }));

            list.Children.Add(PairingWindow(status));
        }
        else
        {
            section.HeaderActions = ActionButton("Add a PC", "display-action", StartPairingAsync);
        }

        if (status.Agents.Length == 0 && status.InvitationExpires is null)
        {
            list.Children.Add(Caption("Select Add a PC to start a 10-minute pairing window."));
        }

        foreach (var peer in status.Agents.OrderByDescending(p => p.Connection == FleetConnection.Pending))
        {
            var pending = peer.Connection == FleetConnection.Pending;
            var expanded = _inspected == peer.LinkId;
            var name = Actions(Computer(true, 80), Stack(Title(peer.Name), Caption(peer.Host)));
            var info = Stack(Badge(peer));

            info.HorizontalAlignment = HorizontalAlignment.Left;
            info.VerticalAlignment = VerticalAlignment.Center;

            if (peer.Connection != FleetConnection.Connected && peer.LastSeen is { } seen)
            {
                info.Children.Add(Caption($"Last seen {seen.LocalDateTime:g}"));
            }

            var actions = Actions();
            actions.HorizontalAlignment = HorizontalAlignment.Right;

            var row = Columns(name, info, actions);
            StackAtNarrowWidth(row, 690);

            var contents = Stack(row);

            if (pending)
            {
                actions.Children.Add(RemoveButton("Decline", () => RemovePeerAsync(peer, "Decline")));
                if (peer.ComparisonCode is { } code)
                {
                    contents.Children.Add(CompareCode(peer, code, true));
                }
                else
                {
                    contents.Children.Add(Caption($"Confirm the fingerprint shown on {peer.Name}  ·  {peer.Fingerprint[..16]}"));
                    actions.Children.Add(CommitButton("Approve", () => ApproveAsync(peer)));
                }
            }
            else
            {
                actions.Children.Add(ActionButton(expanded ? "Hide permissions" : "Permissions", "display-action", () =>
                {
                    _inspected = expanded ? null : peer.LinkId;
                    Render(_status!);
                }));

                actions.Children.Add(TrashButton($"Unpair {peer.Name}", () => RemovePeerAsync(peer, "Unpair")));

                if (expanded)
                {
                    contents.Children.Add(Actions(Title($"{peer.Name} permissions", size: 14),
                        Caption("Read-only · Edit on the agent PC")));

                    contents.Children.Add(PermissionChecklist(peer.Permissions));
                }
            }

            list.Children.Add(Inset(contents));
        }

        return section;
    }

    private Control CompareCode(FleetPeer peer, string code, bool manager) =>
        Actions(Title(code.Insert(3, " "), "PrimaryBrush", 26), Caption($"Check that {peer.Name} shows the same number."),
            CommitButton("Codes match · Pair", () => RunAsync(manager ? _workstationAlert : _managerAlert, async api =>
            {
                if (manager)
                {
                    await api.ApproveWorkstationAsync(peer.LinkId, Shell.StopToken);
                }
                else
                {
                    await api.ConfirmManagerAsync(peer.LinkId, Shell.StopToken);
                }

                await RefreshPanelsAsync(api);
            })));

    private async Task ApproveAsync(FleetPeer peer)
    {
        if (TopLevel.GetTopLevel(this) is Window window && await ConfirmAsync(window, "Approve workstation",
            $"Does {peer.Name} show this fingerprint?  {peer.Fingerprint[..16]}", "Approve"))
        {
            await RunAsync(_workstationAlert, async api =>
            {
                await api.ApproveWorkstationAsync(peer.LinkId, Shell.StopToken);
                await RefreshPanelsAsync(api);
            });
        }
    }

    private async Task RemovePeerAsync(FleetPeer peer, string action)
    {
        var message = peer.Connection == FleetConnection.Pending
            ? $"Decline the pairing request from {peer.Name} ({peer.Host})?"
            : $"Unpair {peer.Name} ({peer.Host})? This removes its saved Fleet data from this manager. To reconnect, pair the PC again.";

        if (TopLevel.GetTopLevel(this) is Window window && await ConfirmAsync(window, $"{action} workstation", message, action))
        {
            await RunAsync(_workstationAlert, async api =>
            {
                await api.RevokeWorkstationAsync(peer.LinkId, Shell.StopToken);
                _inspected = null;

                await RefreshPanelsAsync(api);
            });
        }
    }

    private static Control ConnectionDiagram(string name, FleetPeer manager)
    {
        var online = manager.Connection == FleetConnection.Connected;

        var line = new Border
        {
            Height = 1, [!Border.BackgroundProperty] = new DynamicResourceExtension(online ? "SuccessBrush" : "PanelBorderBrush")
        };

        var marker = Title(online ? "✓" : "···", online ? "SuccessBrush" : "MutedTextBrush", 20);
        marker.HorizontalAlignment = HorizontalAlignment.Center;

        var circle = new Border
        {
            Width = 38, Height = 38, CornerRadius = new CornerRadius(19), BorderThickness = new Thickness(1),
            [!Border.BackgroundProperty] = new DynamicResourceExtension("PanelBrush"),
            [!Border.BorderBrushProperty] = new DynamicResourceExtension(online ? "SuccessBrush" : "PanelBorderBrush"),
            Child = marker
        };

        var bridge = new Grid { Children = { line, circle }, VerticalAlignment = VerticalAlignment.Center };
        var map = Columns(Node(true, name, "Agent · This PC"), bridge, Node(false, manager.Name, "Manager"));

        map.MaxWidth = 750;

        return map;

        static Control Node(bool agent, string name, string role)
        {
            var title = Title(name);
            title.TextAlignment = TextAlignment.Center;

            var label = Title(role, agent ? "TertiaryBrush" : "PrimaryBrush", 12);
            label.TextAlignment = TextAlignment.Center;

            return new StackPanel { Spacing = 6, Children = { Computer(agent, 155), label, title } };
        }
    }

    private void ShowManager(FleetStatus status, FleetPeer peer)
    {
        var pending = peer.Connection == FleetConnection.Pending;
        var body = Stack(ConnectionDiagram(status.Name, peer), _managerAlert);
        var section = Section("Manager connection", body);

        section.HeaderActions = Badge(peer);

        if (peer.Connection == FleetConnection.Rejected && peer.ApprovalExpires <= DateTimeOffset.UtcNow)
        {
            body.Children.Add(Alert("Pairing expired. Unpair and start again.", "warning"));
        }
        else if (peer.ComparisonCode is { } code)
        {
            body.Children.Add(CompareCode(peer, code, false));
        }
        else if (pending)
        {
            body.Children.Add(Caption($"Waiting for approval on {peer.Name}. Local fingerprint  ·  {status.Fingerprint?[..16]}"));
        }
        else if (peer.Connection == FleetConnection.Rejected)
        {
            body.Children.Add(Alert("The manager rejected the connection. Unpair and try again.", "warning"));
        }

        var actions = Actions(Title(Endpoint(peer.Host, peer.Port), size: 14),
            Caption(peer.Permissions == FleetPermissions.Monitor ? "Monitoring only" : $"{Grants.Count(g => peer.Permissions.HasFlag(g.Permission))} permissions"),
            ActionButton(_showDetails ? "Hide details" : "Details", "display-action", () =>
            {
                _showDetails = !_showDetails;
                Render(_status!);
            }), RemoveButton(pending ? "Cancel request" : "Unpair", async () =>
            {
                var restore = new CheckBox { Content = "Restore settings from before management", IsChecked = true };
                var prompt = Stack(Caption($"Stop sharing with {peer.Name} and remove this pairing?"));

                if (status.AppliedPolicy is { Settings.Length: > 0 })
                {
                    prompt.Children.Add(restore);
                    prompt.Children.Add(Caption("Clear this option to keep current values as local settings."));
                }

                if (TopLevel.GetTopLevel(this) is Window owner && await ConfirmAsync(owner, "Disconnect manager", prompt, "Disconnect"))
                {
                    await RunAsync(_managerAlert, async api =>
                    {
                        await api.LeaveFleetAsync(peer.LinkId, Shell.StopToken, status.AppliedPolicy is not null && restore.IsChecked == true);
                        _joining = true;

                        await RefreshPanelsAsync(api);
                    });
                }
            }));

        body.Children.Add(actions);

        if (_showDetails)
        {
            body.Children.Add(Caption($"Manager fingerprint  ·  {peer.Fingerprint}"));
        }

        _content.Children.Add(section);

        if (!pending && peer.Connection != FleetConnection.Rejected && peer.ComparisonCode is null)
        {
            if (status.AppliedPolicy is { Settings.Length: > 0 } report)
            {
                _content.Children.Add(ManagedSettings(report));
            }

            _content.Children.Add(PermissionsEditor(peer, status.Safeguards));
        }
    }

    private SectionPanel ManagedSettings(AgentPolicyReport report)
    {
        var panel = Stack(Caption($"Applied {report.Applied.LocalDateTime:g}   ·   Deployment {report.Id}"));

        foreach (var (field, localValue) in report.Settings)
        {
            var spec = PolicyField.For(field.Key);
            var editable = field.CanOverride || field.Mode == PolicyMode.CopyOnce;

            var mode = field.Mode == PolicyMode.CopyOnce
                ? "Local copy"
                : localValue.HasValue ? "Local override" : editable ? "Override allowed" : "Locked by manager";

            var row = Actions(Title($"{field.Name}   ·   {spec.Label}", size: 14),
                Caption($"{field.Policy}   ·   {mode}"), Title(spec.Format(localValue ?? field.Value), size: 14));

            if (editable)
            {
                var value = new NumericUpDown
                {
                    Width = 112,
                    Minimum = (decimal)spec.Minimum,
                    Maximum = (decimal)spec.Maximum,
                    Increment = (decimal)spec.Step,
                    Value = (decimal)(localValue ?? field.Value)
                };

                var toggle = Switch(spec.Label);
                toggle.IsChecked = Math.Abs((localValue ?? field.Value) - 1) < 0.001;

                row.Children.Add(spec.Toggle ? toggle : value);

                row.Children.Add(CommitButton("Apply", async () =>
                {
                    if (value.Value.HasValue)
                    {
                        await ChangeAsync(spec.Toggle ? toggle.IsChecked == true ? 1 : 0 : (double)value.Value.Value);
                    }
                }));

                if (localValue.HasValue)
                {
                    row.Children.Add(ActionButton("Reset to " + spec.Format(field.Value), "refresh", () => ChangeAsync(null)));
                }
            }

            panel.Children.Add(row);
            continue;

            Task ChangeAsync(double? next) => RunAsync(_managerAlert, async api =>
            {
                await api.EditLocalPolicyAsync(new(report.Id, field.Target, field.Key, next), Shell.StopToken);
                await RefreshPanelsAsync(api);
            });
        }

        return Section("Managed settings", panel);
    }

    private SectionPanel PermissionsEditor(FleetPeer peer, ApprovedSafeguard[] actions)
    {
        if (_editingLink != peer.LinkId || peer.Permissions != _savedRights || !_savedBindings.SequenceEqual(peer.ApprovedBindings))
        {
            _editingLink = peer.LinkId;
            _rights = _savedRights = peer.Permissions;
            _savedBindings = peer.ApprovedBindings;

            _approvedBindings.Clear();
            _approvedBindings.UnionWith(_savedBindings);
        }

        _approvedBindings.IntersectWith(actions.Select(action => action.Id));

        var save = CommitButton("Save permissions", () => SavePermissionsAsync(peer));
        var approvals = Stack(LabelForActions());

        foreach (var action in actions)
        {
            var check = new CheckBox
            {
                Content = $"{action.Name} · Connector {action.Connector} · {action.DelayMs} ms · {action.Id.ToString("N")[..8]}",
                IsChecked = _approvedBindings.Contains(action.Id)
            };

            check.IsCheckedChanged += (_, _) =>
            {
                if (check.IsChecked == true)
                {
                    _approvedBindings.Add(action.Id);
                }
                else
                {
                    _approvedBindings.Remove(action.Id);
                }
                Update();
            };

            approvals.Children.Add(check);
        }

        Update();

        Control[] controls =
        [
            .. Grants.Select(item =>
            {
                var toggle = Switch(item.Name);

                toggle.IsChecked = _rights.HasFlag(item.Permission);
                toggle.IsCheckedChanged += (_, _) =>
                {
                    _rights = toggle.IsChecked == true ? _rights | item.Permission : _rights & ~item.Permission;
                    Update();
                };

                return toggle;
            })
        ];

        var panel = Section("Manager permissions", Stack(Caption($"Choose what {peer.Name} can access on this PC."),
            AdaptiveCards(w => w >= 740 ? 3 : w >= 500 ? 2 : 1, controls), approvals, _permissionsAlert));

        panel.HeaderActions = save;
        return panel;

        TextBlock LabelForActions() => Caption(actions.Length == 0
            ? "No saved Safeguard+ actions. Configure one on this PC first."
            : "Approved Safeguard+ actions · Real workflows also require Limit GPU power and Shut down this PC.");

        void Update()
        {
            approvals.IsVisible = _rights.HasFlag(FleetPermissions.ApprovedActions);
            save.IsEnabled = _rights != _savedRights || (approvals.IsVisible && !_approvedBindings.SetEquals(_savedBindings));
        }
    }

    private async Task SavePermissionsAsync(FleetPeer peer)
    {
        var rights = _rights;

        Guid[] selected = rights.HasFlag(FleetPermissions.ApprovedActions) ? [.. _approvedBindings] : [];

        var added = Grants
            .Where(g => rights.HasFlag(g.Permission) && !peer.Permissions.HasFlag(g.Permission))
            .Select(g => g.Name)
            .Concat(_status!.Safeguards.Where(a => selected.Contains(a.Id) && !_savedBindings.Contains(a.Id))
                .Select(a => $"{a.Name} · Connector {a.Connector} · {a.DelayMs} ms"))
            .ToArray();

        if (added.Length > 0 && (TopLevel.GetTopLevel(this) is not Window owner || !await ConfirmAsync(owner,
            "Grant manager permissions", $"Allow {peer.Name} to use these permissions?\n\n{string.Join("\n", added)}", "Allow")))
        {
            return;
        }

        await RunAsync(_permissionsAlert, async api =>
        {
            await api.SetManagerPermissionsAsync(peer.LinkId, rights, Shell.StopToken, selected);
            await RefreshPanelsAsync(api);

            SetAlert(_permissionsAlert, "Manager permissions saved.", "success");
        });
    }
}

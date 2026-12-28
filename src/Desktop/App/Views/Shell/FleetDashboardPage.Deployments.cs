using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using RTXLens.Contracts.Fleet;
using static RTXLens.App.Views.Shell.DesktopControls;
using static RTXLens.App.Views.Configuration.WarningsConfigurationView;
using static RTXLens.Contracts.Fleet.DeploymentStatus;
// ReSharper disable CompareOfFloatsByEqualityOperator

namespace RTXLens.App.Views.Shell;

internal sealed partial class FleetDashboardPage
{
    private Guid? _deploymentId;
    private WorkstationDeployment[] _deploymentDetails = [];
    private string? _deploymentError;
    private bool _deploying;

    private async Task ShowDeploymentAsync(Guid id)
    {
        _deploymentError = null;
        _deploymentId = id;

        try
        {
            var rows = await _api.GetFleetDeploymentAsync(id, _stopToken);
            if (_deploymentId != id)
            {
                return;
            }

            _deploymentDetails = rows;
        }
        catch (Exception ex) when (IsFleetRequestError(ex))
        {
            if (_deploymentId != id)
            {
                return;
            }

            _deploymentId = null;
            _deploymentError = "Could not read the deployment. Refresh and try again.";
        }

        PolicyPage();
    }

    private static string PolicyHealth(FleetWorkstation pc, AgentPolicyReport report)
    {
        if (pc.Connection != FleetConnection.Connected)
        {
            return "Last reported";
        }

        if (report.Drift is { } problem)
        {
            return problem;
        }

        foreach (var (field, localValue) in report.Settings)
        {
            var target = pc.State?.PolicyTargets.FirstOrDefault(t => DeploymentTarget.From(t) == field.Target);

            if (target is null || target.Unavailable || target.Ambiguous || target.ProfileId != field.ProfileId
                || (field.Binding.HasValue && target.ApprovedBinding != field.Binding))
            {
                return "Target unavailable";
            }

            if (target.Values.Where(v => v.Key == field.Key).Select(v => (double?)v.Value).FirstOrDefault() != (localValue ?? field.Value))
            {
                return "Settings drift";
            }
        }

        var overrides = report.Settings.Count(s => s.LocalValue.HasValue);
        return overrides > 0 ? $"Local overrides · {overrides}" : "In sync";
    }

    private static Control DeploymentFields(IEnumerable<DeploymentField> fields)
    {
        var list = new StackPanel
        {
            Spacing = 8
        };

        foreach (var group in fields.GroupBy(f => (f.Target, f.Name, f.Policy, f.Mode, f.CanOverride)))
        {
            var key = group.Key;

            list.Children.Add(Caption($"{key.Name}   ·   {key.Policy}   ·   {Modes[(int)key.Mode]}" + (key.CanOverride ? "   ·   Override allowed" : "")));

            foreach (var item in group)
            {
                var field = PolicyField.For(item.Key);
                var before = item.Before is { } old ? field.Format(old) : "Unset";
                var after = field.Format(item.Value);

                list.Children.Add(Pair(Label(field.Label, 13), item.Before == item.Value
                    ? Caption(after + " · Unchanged")
                    : Label($"{before}   →   {after}", 13, "PrimaryBrush")));
            }
        }

        return list;
    }

    private async Task ReviewDeploymentAsync(FleetDashboard fleet, Guid? policy)
    {
        if (_deploying || TopLevel.GetTopLevel(this) is not Window owner)
        {
            return;
        }

        var plans = DeploymentPreview.Review(fleet, policy);

        var dialog = new LensWindow
        {
            Title = "Review deployment",
            Width = 820,
            Height = Math.Clamp(owner.Bounds.Height - 60, 480, 1020),
            MinWidth = 540,
            MinHeight = 420,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };

        var body = new StackPanel
        {
            Spacing = 12,
            Margin = new Thickness(18)
        };

        var choices = new List<(DeploymentPreview Plan, CheckBox Select, CheckBox? Consent)>();
        var confirm = Choice("Deploy selected", true, () => dialog.Close(true));
        var count = Label("");

        var ready = plans.Count(p => p.Blocker is null && p is { Offline: false, Risk: null });

        body.Children
            .Add(Tight(Label(fleet.Policies.FirstOrDefault(p => p.Id == policy)?.Name ?? "Effective policies", 19),
                Caption($"Ready {ready}   ·   Review risk {plans.Count(p => p.Blocker is null && p.Risk is not null)}   ·   Offline {plans.Count(p => p.Offline)}   ·   Blocked {plans.Count(p => p.Blocker is not null)}")));

        if (plans.Length == 0)
        {
            body.Children.Add(Message("No PCs match a deployable policy.", "warning"));
        }

        foreach (var plan in plans)
        {
            var select = new CheckBox { Content = plan.Name, IsEnabled = plan.Blocker is null,
                IsChecked = plan.Blocker is null && plan is { Offline: false, Risk: null } };

            var title = Pair(select, Message(plan.Blocker is not null ? "Blocked" : plan.Offline ? "Offline" :
                plan.Risk is not null ? "Review risk" : "Ready", plan.Blocker is not null ? "error" :
                plan.Offline || plan.Risk is not null ? "warning" : "success", true));

            var card = new StackPanel
            {
                Spacing = 10,
                Children = { title }
            };

            CheckBox? consent = null;
            if (plan.Blocker is { } reason)
            {
                card.Children.Add(Message(reason, "error"));
            }
            else
            {
                if (plan.Offline)
                {
                    card.Children.Add(Caption("Select to queue for reconnect. The agent will recheck these settings."));
                }

                if (fleet.Deployments.Any(d => d.LinkId == plan.LinkId && d.Status == Pending))
                {
                    card.Children.Add(Message("This will replace the pending deployment.", "warning"));
                }

                if (plan.Risk is { } risk)
                {
                    card.Children.Add(Message(risk, "warning"));

                    consent = new CheckBox
                    {
                        Content = "I accept that protection may activate immediately"
                    };

                    consent.IsCheckedChanged += (_, _) => Refresh();
                    card.Children.Add(consent);
                }

                card.Children.Add(DeploymentFields(plan.Changes));
            }

            choices.Add((plan, select, consent));
            select.IsCheckedChanged += (_, _) => Refresh();

            body.Children.Add(Band(card, 14, "InsetBrush"));
        }

        Refresh();

        var footer = Band(Pair(count, Flow(Choice("Cancel", false, () => dialog.Close(false)), confirm)), 16);
        DockPanel.SetDock(footer, Dock.Bottom);

        dialog.Body = new DockPanel
        {
            Children =
            {
                footer,
                new ScrollViewer
                {
                    Content = body
                }
            }
        };

        if (!await dialog.ShowDialog<bool>(owner) || !confirm.IsEnabled)
        {
            return;
        }

        var selected = choices.Where(x => x.Select.IsChecked == true).Select(x => x.Plan);

        await SubmitDeploymentAsync(new(DeploymentAction.Publish,
            [.. selected.Select(p => new DeploymentSelection(p.LinkId, p.Changes, p.Offline, p.Risk))], policy));

        return;

        void Refresh()
        {
            var selectedItem = choices
                .Where(x => x.Select.IsChecked == true)
                .ToArray();

            count.Text = $"{selectedItem.Length} selected   ·   {selectedItem.Count(x => x.Plan.Offline)} queued offline";
            confirm.IsEnabled = selectedItem.Length > 0 && selectedItem.All(x => x.Consent is null || x.Consent.IsChecked == true);
        }
    }

    private async Task SubmitDeploymentAsync(DeploymentRequest request)
    {
        if (_deploying)
        {
            return;
        }

        _deploying = true;
        _deploymentError = null;

        try
        {
            await _api.DeployFleetPoliciesAsync(request, _stopToken);

            _deploymentId = request.Action is DeploymentAction.Retry or DeploymentAction.Cancel ? request.DeploymentId : null;
            Update(await _api.GetFleetDashboardAsync(null, _stopToken));
        }
        catch (Exception ex) when (IsFleetRequestError(ex))
        {
            _deploymentError = "Could not confirm deployment. Refresh the workstation state and review the settings again.";
        }
        finally
        {
            _deploying = false;

            if (!_stopToken.IsCancellationRequested)
            {
                NavigateTo(SectionTab.Deployments, null);
            }
        }
    }

    private async Task DeploymentActionAsync(WorkstationDeployment row, DeploymentAction action)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner || _deploying)
        {
            return;
        }

        var question = action switch
        {
            DeploymentAction.Cancel => "Remove the queued deployment?",
            DeploymentAction.Rollback => "Restore the settings saved immediately before this deployment?",
            _ when row.Confirmation is not null => row.Detail + "\n\nAllow these reactions to activate immediately?",
            _ => "Recheck the original settings and apply them if the agent accepts them?"
        };

        var label = action switch
        {
            DeploymentAction.Rollback => "Roll back",
            DeploymentAction.Cancel => "Cancel deployment",
            _ => "Retry"
        };

        if (!await ConfirmAsync(owner, label, $"{row.Workstation} · {row.Name}\n\n{question}", label))
        {
            return;
        }

        await SubmitDeploymentAsync(new(action, [new(row.LinkId, row.Changes, Confirmation: row.Confirmation)], DeploymentId: row.Id));
    }

    private void Deployments(FleetDashboard fleet, StackPanel results)
    {
        if (_deploymentError is not null)
        {
            results.Children.Add(Message(_deploymentError, "error"));
        }

        var batches = fleet.Deployments.GroupBy(d => d.Id).ToArray();
        var selected = batches.FirstOrDefault(g => g.Key == _deploymentId);

        if (selected is null)
        {
            results.Children.Add(Band(Pair(Tight(Label("Deployments", 18), Caption("Track delivery and restore previous settings on individual PCs.")),
                Choice("View policies", false, () => NavigateTo(SectionTab.Policies, null))), 14));

            if (batches.Length == 0)
            {
                results.Children.Add(Band(Caption("Deploy a saved policy to see results here.")));
            }

            foreach (var group in batches)
            {
                var first = group.First();
                var complete = group.Count(d => d.Status is Applied or RolledBack);
                var problems = group.Count(d => d.Status is Blocked or Failed or RecoveryFailed);
                var pending = group.Count(d => d.Status is Pending or Sending);

                var title = problems > 0 ? complete > 0 ? "Partial failure" : "Needs attention" :
                    pending > 0 ? "In progress" :
                    complete == group.Count() ? first.RollbackOf.HasValue ? "Restored" : "Applied" : "Closed";

                var head = Flow(Label(first.Name, 16),
                    Message(title, problems > 0 ? "warning" : pending > 0 ? "info" : complete > 0 ? "success" : "info", true));

                var card = Tight(head, Caption($"{first.Created.LocalDateTime:g}   ·   {group.Key.ToString("N")[..8]}"),
                    new ProgressBar { Height = 5, Maximum = group.Count(), Value = complete },
                    Label(string.Join("     ·     ", group.GroupBy(d => d.Status).Select(g => $"{g.Count()} {g.Key}")), 13));

                results.Children.Add(Band(Pair(card, Choice("Details", false, () => _ = ShowDeploymentAsync(group.Key))), 14));
            }
            return;
        }

        results.Children.Add(Band(Pair(Tight(Label(selected.First().Name, 18), Caption($"Deployment   ·   {selected.Key}")),
            Choice("All deployments", false, () =>
            {
                _deploymentId = null;
                _deploymentDetails = [];
                PolicyPage();
            })), 14));

        foreach (var summary in selected)
        {
            var detail = _deploymentDetails.FirstOrDefault(d => d.LinkId == summary.LinkId && d.Id == summary.Id);
            if (detail is null)
            {
                results.Children.Add(Caption("Loading deployment…"));
                break;
            }

            var row = summary with { Changes = detail.Changes };
            var pc = fleet.Workstations.FirstOrDefault(p => p.LinkId == row.LinkId);
            var actions = Flow();

            switch (row.Status)
            {
                case Pending:
                    actions.Children.Add(Choice("Cancel deployment", false, () => _ = DeploymentActionAsync(row, DeploymentAction.Cancel)));
                    break;
                case Blocked or Failed when !fleet.Deployments.Any(d => d.LinkId == row.LinkId && d.Created > row.Created && d.Status != Cancelled):
                    actions.Children.Add(Choice(row.Confirmation is null ? "Retry" : "Review risk", false, () => _ = DeploymentActionAsync(row, DeploymentAction.Retry)));
                    break;
            }

            if (row.CanRollback && pc?.Connection == FleetConnection.Connected &&
                !fleet.Deployments.Any(d => d.LinkId == row.LinkId && d.Status is Pending or Sending))
            {
                actions.Children.Add(Choice("Roll back", false, () => _ = DeploymentActionAsync(row, DeploymentAction.Rollback)));
            }

            var marker = Message(row.Status.ToString(), row.Status is Blocked or Failed or RecoveryFailed ? "error" :
                row.Status is Applied or RolledBack ? "success" : "info", true);

            var card = new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    Pair(Flow(Label(row.Workstation, 16), marker), actions), Caption(row.Detail), Caption($"SHA-256   ·   {row.Checksum}")
                }
            };

            if (pc?.State?.AppliedPolicy is { } report)
            {
                var state = report.Id != row.Id
                    ? $"Last applied   ·   {report.Id.ToString("N")[..8]}"
                    : report.Checksum != row.Checksum ? "Checksum mismatch" : PolicyHealth(pc, report);

                card.Children.Add(Message(state, state == "In sync" ? "success" : "warning", true));
            }

            if (!row.RollbackOf.HasValue)
            {
                card.Children.Add(DeploymentFields(row.Changes));
            }
            else
            {
                card.Children.Add(Caption($"Restore from backup   ·   {row.RollbackOf}"));
            }

            results.Children.Add(Band(card, 14));
        }
    }
}

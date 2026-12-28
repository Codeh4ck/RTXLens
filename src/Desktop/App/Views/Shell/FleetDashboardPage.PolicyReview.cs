using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using RTXLens.Contracts.Fleet;
using static RTXLens.App.Views.Shell.DesktopControls;
using static RTXLens.App.Views.Configuration.WarningsConfigurationView;

namespace RTXLens.App.Views.Shell;

internal sealed partial class FleetDashboardPage
{
    private static string TargetName(FleetWorkstation pc, PolicyTarget target)
    {
        if (target.GpuId is null)
        {
            return target.Name;
        }

        var index = Array.FindIndex(Cards(pc), card => card.Id == target.GpuId);

        if (index < 0)
        {
            index = Array.FindIndex([.. (pc.State?.PolicyTargets ?? []).Where(t => t.Plugin == "generic-nvidia")], t => t.GpuId == target.GpuId);
        }

        return index >= 0 ? $"GPU {index + 1} · {target.Name}" : target.Name;
    }

    private void PolicyReview(FleetDashboard fleet, StackPanel results)
    {
        var preview = _editingPolicy is { } draft ? DraftPreview(fleet, draft) : _policyPreview;

        var review = preview.Decisions
            .Where(d => (!_reviewLink.HasValue || d.LinkId == _reviewLink)
                        && (_reviewGpu is null || d.Target.GpuId == _reviewGpu)
                        && (!_reviewPolicy.HasValue || d.Candidates.Any(c => c.Policy.Id == _reviewPolicy)))
            .ToArray();

        var rows = review
            .Where(d => !_conflictsOnly || d.Conflict)
            .OrderByDescending(d => d.Conflict)
            .ThenByDescending(d => d.Blocker is not null)
            .ToArray();

        var missing = preview.Unmatched
            .Where(u => !_conflictsOnly && (_reviewPolicy is null || u.PolicyId == _reviewPolicy) && (_reviewLink is null || u.LinkId == _reviewLink))
            .ToArray();

        var heading = _editingPolicy is null ? "Effective settings" : "Draft preview · " + _editingPolicy.Name;

        var back = Choice(_editingPolicy is null ? "Back to policies" : "Back to editor", false, () =>
        {
            _showPolicyReview = _conflictsOnly = false;
            _policyPage = 0;

            PolicyPage();
        });

        var filter = Choice(_conflictsOnly ? "All settings" : "Conflicts only", _conflictsOnly, () =>
        {
            _conflictsOnly = !_conflictsOnly;
            _policyPage = 0;

            PolicyPage();
        });

        var conflicts = review.Count(d => d.Conflict);

        var header = Pair(
            Tight(Label(heading, 17), Caption($"{review.Length} settings   ·   {conflicts} conflicts   ·   {missing.Length} unmatched assignments")),
            Flow(filter, back));

        header.Children[1].HorizontalAlignment = HorizontalAlignment.Right;
        StackAtNarrowWidth(header, 700);

        results.Children.Add(Band(header, 14));

        if (conflicts > 0)
        {
            results.Children.Add(Band(Message(
                "Conflicting policies have equal priority. Edit a value or assignment to resolve the conflict. Current protection stays active.", "warning")));
        }

        if (missing.Length > 0)
        {
            var issues = Stack();

            foreach (var group in missing.GroupBy(u => (u.PolicyId, u.Reason)))
            {
                var policy = _editingPolicy?.Id == group.Key.PolicyId ? _editingPolicy : fleet.Policies.First(p => p.Id == group.Key.PolicyId);
                var names = group.Select(u => fleet.Workstations.First(pc => pc.LinkId == u.LinkId).Name);

                issues.Children.Add(Tight(Label($"{policy.Name} · {string.Join(", ", names)}", 13, "WarningBrush"), Caption(group.Key.Reason)));
            }

            results.Children.Add(Band(issues, 12, "InsetBrush"));
        }

        const int size = 5;
        _policyPage = Math.Clamp(_policyPage, 0, Math.Max(0, (rows.Length - 1) / size));

        switch (rows.Length)
        {
            case > size:
                {
                    var prev = Choice("Previous", false, () => { _policyPage--; PolicyPage(); });
                    var next = Choice("Next", false, () => { _policyPage++; PolicyPage(); });

                    prev.IsEnabled = _policyPage > 0;
                    next.IsEnabled = (_policyPage + 1) * size < rows.Length;

                    results.Children.Add(Band(Flow(prev, Caption($"Page {_policyPage + 1} of {((rows.Length - 1) / size) + 1}"), next)));
                    break;
                }
            case 0:
                results.Children.Add(Band(Caption(_conflictsOnly ? "No conflicting settings." : "No matching settings.")));
                break;
        }

        foreach (var row in rows.Skip(_policyPage * size).Take(size))
        {
            results.Children.Add(DecisionRow(fleet, row));
        }
    }

    private Control DecisionRow(FleetDashboard fleet, PolicyDecision row)
    {
        var pc = fleet.Workstations.First(p => p.LinkId == row.LinkId);
        var field = row.Field;
        var current = row.Current is { } v ? field.Format(v.Value) : "Unknown";

        var managed = pc.State?.AppliedPolicy?.Settings.FirstOrDefault(s =>
            s.Field.Target == DeploymentTarget.From(row.Target) && s.Field.Key == field.Key);

        var owner = managed is null ? row.Target.Owner ?? "Local settings" :
            managed.Field.Policy + " · " + (managed.LocalValue.HasValue ? "Local override" : Modes[(int)managed.Field.Mode]);

        var title = Tight(Label($"{pc.Name}   /   {TargetName(pc, row.Target)}", 13, "MutedTextBrush"), Label(field.Label, 16));
        var proposed = row.Conflict ? "Unresolved" : row.Proposed() is { } result ? field.Format(result) : "Monitor only";
        var tone = row.Conflict ? "ErrorBrush" : row.Blocker is null ? "PrimaryBrush" : "WarningBrush";

        var actual = Monitoring(pc) && !row.Target.Unavailable
            ? "In effect"
            : pc.StateReportedAt is { } time ? $"Last reported · {time.LocalDateTime:g}" : "Last reported · Unknown";

        var winner = row.Conflict ? "Equal priority" : string.Join(", ", row.Preferred.Select(c => c.Policy.Name));

        var comparison = AdaptiveCards(w => w < 580 ? 1 : 3, title,
            Tight(Caption(actual), Label(current, 16), Caption(owner)),
            Tight(Caption("Proposed"), Label(proposed, 16, tone), Caption(winner)));

        var content = Stack(comparison);

        if (field.Key == PolicySetting.Safeguard && row.Target.ApprovedAction is { } action)
        {
            content.Children.Add(Caption("Agent-approved action · " + action));
        }

        if (row.Blocker is not null)
        {
            content.Children.Add(IconTitle("Warning", row.Blocker, "WarningBrush", 13));
        }

        if (row.AllowsOverride)
        {
            var simulate = new CheckBox { Content = "Simulate a local override" };
            var local = Number((decimal)field.Minimum, (decimal)field.Maximum, (decimal)field.Step);

            local.Width = 150;
            local.Value = (decimal)(row.Current is { } reading && field.Valid(reading.Value) ? reading.Value : row.Proposed()!.Value);
            local.IsVisible = false;

            var outcome = Label("", 13, "PrimaryBrush");

            simulate.IsCheckedChanged += (_, _) => Simulate();
            local.ValueChanged += (_, _) => Simulate();
            content.Children.Add(Flow(simulate, local, outcome));

            void Simulate()
            {
                local.IsVisible = simulate.IsChecked == true;

                outcome.Text = local is { IsVisible: true, Value: not null } && field.Valid((double)local.Value.Value)
                    ? "Local override · " + field.Format(row.Proposed((double)local.Value.Value)!.Value)
                    : "";
            }
        }

        foreach (var candidate in row.Candidates.OrderByDescending(c => c.Policy.Priority))
        {
            var p = candidate.Policy;
            var state = row.Status(candidate);

            var color = state switch
            {
                "Conflict" => "ErrorBrush",
                "Blocked" or "Differs" => "WarningBrush",
                "Proposed" or "Compliant" => "PrimaryBrush",
                _ => "MutedTextBrush"
            };

            var priority = p.Priority switch
            {
                3 => "GPU / device",
                2 => "PC",
                1 => "Group",
                _ => "Fleet"
            };

            var origin = Flow(IconTitle(state is "Conflict" or "Blocked" ? "Warning" : "Policies", state, color, 13),
                Label(p.Name, 13), Caption($"{priority} · {Audience(p, fleet)}"), Caption(Modes[(int)p.Mode]), Label(field.Format(candidate.Setting.Value), 13));

            if (_editingPolicy is null)
            {
                var edit = Choice("Edit policy", false, () => EditPolicy(p, (int)field.Area + 2));

                AutomationProperties.SetName(edit, "Edit " + p.Name);
                content.Children.Add(Pair(origin, edit));
            }
            else
            {
                content.Children.Add(origin);
            }
        }

        return Band(content, 14, row.Conflict ? "ErrorSurfaceBrush" : "PanelBrush");
    }
}

using System.Text.Json;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using RTXLens.Client.Serialization;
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
    private static readonly string[] Modes = ["Monitor only", "One-time copy", "Managed with overrides", "Enforced"];
    private static readonly string[] HardwareLabels = ["All devices", "ROG Astral", "WireView Pro II", "MSI PSU", "Per-pin monitoring"];

    private FleetPolicyPreview _policyPreview = new([], []);
    private FleetPolicy? _editingPolicy;
    private string? _policyMessage;
    private bool _policyError;
    private bool _policyBusy;
    private bool _showPolicyReview;
    private bool _conflictsOnly;
    private Guid? _reviewLink;
    private Guid? _reviewPolicy;
    private string? _reviewGpu;
    private int _policyPage;
    private int _editorSection;

    private void ResetPolicies()
    {
        _editingPolicy = null;
        _policyMessage = _reviewGpu = null;
        _reviewPolicy = _reviewLink = null;
        _policyError = _conflictsOnly = _showPolicyReview = false;
        _policyPage = _editorSection = 0;
    }

    private void PolicyPage()
    {
        _scroll.Offset = default;
        RenderResults();
    }

    private void PolicyMessage(string message, bool error = true)
    {
        _policyMessage = message;
        _policyError = error;

        PolicyPage();
    }

    private void EditPolicy(FleetPolicy policy, int section = 0)
    {
        ResetPolicies();

        _editingPolicy = policy;
        _editorSection = section;

        PolicyPage();
    }

    private void ReviewPolicies(Guid? policy = null, Guid? link = null, string? gpu = null, bool conflicts = false)
    {
        _showPolicyReview = true;
        _reviewPolicy = policy;
        _reviewLink = link;
        _reviewGpu = gpu;
        _conflictsOnly = conflicts;
        _policyMessage = null;
        _policyPage = 0;

        if (_tab != SectionTab.Policies || SelectedLink.HasValue)
        {
            _scroll.Offset = default;
            NavigateTo(SectionTab.Policies, null);
        }
        else
        {
            PolicyPage();
        }
    }

    private Control PolicySummary(FleetWorkstation pc, string? gpu)
    {
        var rows = _policyPreview.Decisions
            .Where(d => d.LinkId == pc.LinkId && (gpu is null || d.Target.GpuId == gpu))
            .ToArray();

        var conflicts = rows.Count(d => d.Conflict);
        var label = conflicts > 0 ? $"Policy conflicts · {conflicts}" : $"Policy settings · {rows.Length}";

        if (pc.State?.AppliedPolicy is { } report)
        {
            label += $"  ·  {report.Settings.Length} applied  ·  {PolicyHealth(pc, report)}";
        }

        return Pair(IconTitle(conflicts > 0 ? "Warning" : "Policies", label, conflicts > 0 ? "WarningBrush" : "TextBrush"),
            Choice("Review policies", false, () => ReviewPolicies(link: pc.LinkId, gpu: gpu)));
    }

    private static string Audience(FleetPolicy p, FleetDashboard fleet) =>
        string.Join("  ·  ",
            new[]
            {
                p.Scope(fleet), HardwareLabels[(int)p.Hardware], p.Model, p.GpuId is null ? null : "Selected GPU",
                p.DeviceId is null ? null : "Selected device", p.Connector is null ? null : "Connector " + p.Connector
            }.OfType<string>());

    private void Policies(FleetDashboard fleet, StackPanel results)
    {
        if (_policyMessage is not null)
        {
            results.Children.Add(Band(Message(_policyMessage, _policyError ? "error" : "success")));
        }

        if (_policyBusy)
        {
            results.Children.Add(Band(Caption("Updating policies…")));
            return;
        }

        if (_showPolicyReview)
        {
            PolicyReview(fleet, results);
            return;
        }

        if (_editingPolicy is { } draft)
        {
            PolicyEditor(fleet, results, draft);
            return;
        }

        var conflicts = _policyPreview.Decisions.Where(d => d.Conflict).ToArray();

        var actions = Flow(Choice("Import", false, () => _ = PolicyFileAsync(null)),
            Choice("Deploy all", false, () => _ = ReviewDeploymentAsync(fleet, null)),
            Choice("Review settings", false, () => ReviewPolicies()),
            IconChoice("Create policy", "Add", true, () => EditPolicy(new())));

        actions.HorizontalAlignment = HorizontalAlignment.Right;

        var header = Pair(Tight(Label("Policies", 18), Caption("Saved on this manager. Changes require deployment.")), actions);
        StackAtNarrowWidth(header, 730);

        results.Children.Add(Band(header, 14));

        if (conflicts.Length > 0 || _conflictsOnly)
        {
            var alert = Pair(Tight(IconTitle("Warning", $"{conflicts.Length} conflicting settings", "WarningBrush"),
                    Caption($"{Pcs(conflicts.DistinctBy(d => d.LinkId).Count())} affected · Current protection stays active")),
                Flow(Choice(_conflictsOnly ? "Show all" : "Conflicts only", _conflictsOnly, () =>
                {
                    _conflictsOnly = !_conflictsOnly;
                    RenderResults();
                }), Choice("Review conflicts", true, () => ReviewPolicies(conflicts: true))));

            alert.Children[1].HorizontalAlignment = HorizontalAlignment.Right;
            StackAtNarrowWidth(alert, 685);

            results.Children.Add(Band(alert, 12, "InsetBrush"));
        }

        if (fleet.Policies.Length == 0)
        {
            results.Children.Add(Band(Caption("Create a policy from scratch, RTX Lens defaults or a workstation.")));
        }

        foreach (var policy in fleet.Policies)
        {
            var rows = _policyPreview.Decisions.Where(d => d.Candidates.Any(c => c.Policy.Id == policy.Id)).ToArray();
            var conflicting = rows.Count(d => d.Conflict && d.Preferred.Any(c => c.Policy.Id == policy.Id));

            if (_conflictsOnly && conflicting == 0)
            {
                continue;
            }

            var missing = _policyPreview.Unmatched.Count(u => u.PolicyId == policy.Id);
            var overridden = rows.Count(d => policy.Mode != PolicyMode.MonitorOnly && d.Preferred.All(c => c.Policy.Id != policy.Id));
            var blocked = rows.Count(d => d.Blocker is not null && d.Preferred.Any(c => c.Policy.Id == policy.Id));

            var status = conflicting > 0
                ? $"Conflict · {conflicting}"
                :
                missing > 0 || blocked > 0
                    ? "Needs review"
                    :
                    rows.Length == 0
                        ? "No targets"
                        :
                        overridden > 0
                            ? $"Overridden · {overridden}"
                            :
                            policy.Mode == PolicyMode.MonitorOnly && rows.Any(d => d.Current is null || d.Blocker is not null)
                                ? "Awaiting readings"
                                :
                                policy.Mode == PolicyMode.MonitorOnly &&
                                rows.Any(d => d.Current?.Value != policy.Settings.First(v => v.Key == d.Field.Key).Value)
                                    ?
                                    "Differs"
                                    :
                                    "Preview ready";

            var name = Flow(Label(policy.Name, 15), Message(status, conflicting > 0 ? "error" :
                status == "Preview ready" ? "success" : "warning", true));

            var summary = Tight(name, Caption(Audience(policy, fleet)),
                Caption($"{Modes[(int)policy.Mode]}   ·   {policy.Settings.Length} {(policy.Settings.Length == 1 ? "setting" : "settings")}   ·   {Pcs(rows.DistinctBy(d => d.LinkId).Count())} matched"));

            var remove = Choice("", false, () => _ = SavePolicyAsync(policy, true));
            remove.Content = Marker("Delete", "ErrorBrush");
            remove.Background = Brushes.Transparent;
            remove[!BorderBrushProperty] = new DynamicResourceExtension("ErrorBrush");
            remove.Width = remove.Height = 34;
            remove.Padding = new Thickness(6);

            ToolTip.SetTip(remove, "Delete policy");
            AutomationProperties.SetName(remove, "Delete " + policy.Name);

            var buttons = Flow(Choice("Review", false, () => ReviewPolicies(policy.Id)),
                Choice("Edit", false, () => EditPolicy(policy)),
                Choice("Duplicate", false, () => EditPolicy(policy with { Id = Guid.Empty, Name = CopyName(policy.Name) })),
                Choice("Export", false, () => _ = PolicyFileAsync(policy)),
                remove);

            if (policy.Mode != PolicyMode.MonitorOnly)
            {
                buttons.Children.Insert(1, Choice("Deploy", false, () => _ = ReviewDeploymentAsync(fleet, policy.Id)));
            }

            buttons.HorizontalAlignment = HorizontalAlignment.Right;

            var row = Pair(summary, buttons);
            StackAtNarrowWidth(row, 1000);

            results.Children.Add(Band(row, 14));
        }
    }

    private static string CopyName(string name) => name[..Math.Min(57, name.Length)] + " · Copy";

    private async Task SavePolicyAsync(FleetPolicy policy, bool delete = false)
    {
        if (_policyBusy || _fleet is not { } fleet)
        {
            return;
        }

        if (delete && (TopLevel.GetTopLevel(this) is not Window owner
                       || !await ConfirmAsync(owner, "Delete policy",
                           $"Delete {policy.Name} from this manager? Current workstation settings will stay unchanged.", "Delete")))
        {
            return;
        }

        if (!delete && !ValidDraft(policy, fleet))
        {
            return;
        }

        _policyBusy = true;
        RenderResults();

        try
        {
            if (delete)
            {
                await _api.DeleteFleetPolicyAsync(policy.Id, _stopToken);
            }
            else
            {
                policy = await _api.SaveFleetPolicyAsync(policy, _stopToken);
            }

            if (_fleet is not { } current)
            {
                return;
            }

            var policies = current.Policies.Where(p => p.Id != policy.Id).ToList();
            if (!delete)
            {
                policies.Insert(0, policy);
            }

            ResetPolicies();

            _policyMessage = delete ? "Policy deleted." : "Policy saved on the manager. Workstation settings are unchanged.";
            Update(current with { Policies = [.. policies] });
        }
        catch (Exception error) when (IsFleetRequestError(error))
        {
            _policyError = true;
            _policyMessage = "Could not update the policy. Check the manager connection and assignment.";
        }
        finally
        {
            _policyBusy = false;

            if (_tab == SectionTab.Policies)
            {
                PolicyPage();
            }
        }
    }

    private bool ValidDraft(FleetPolicy policy, FleetDashboard fleet)
    {
        try
        {
            policy.Validate();
            if (fleet.Policies.Any(p => p.Id != policy.Id && p.Name.Equals(policy.Name.Trim(), StringComparison.OrdinalIgnoreCase)))
            {
                throw new ArgumentException("Choose a unique policy name.");
            }

            if ((policy.LinkId is { } link && fleet.Workstations.All(pc => pc.LinkId != link))
                || (policy.GroupId is { } group && fleet.Groups.All(g => g.Id != group)))
            {
                throw new ArgumentException("This assignment no longer exists. Choose a new target.");
            }

            return true;
        }
        catch (ArgumentException error)
        {
            PolicyMessage(error.Message);
            return false;
        }
    }

    private async Task PolicyFileAsync(FleetPolicy? policy)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner)
        {
            return;
        }

        try
        {
            var storage = owner.StorageProvider;
            var type = new FilePickerFileType("RTX Lens policy") { Patterns = ["*.json"] };

            if (policy is null)
            {
                var files = await storage.OpenFilePickerAsync(new() { Title = "Import policy", FileTypeFilter = [type] });
                if (files.Count == 0)
                {
                    return;
                }

                using var file = files[0];

                await using var stream = await file.OpenReadAsync();

                var bytes = new byte[65537];
                var length = await stream.ReadAtLeastAsync(bytes, bytes.Length, false, _stopToken);

                if (length == bytes.Length)
                {
                    throw new InvalidDataException();
                }

                var imported = JsonSerializer.Deserialize(bytes.AsSpan(0, length), ClientJsonContext.Default.FleetPolicy) ?? throw new InvalidDataException();
                imported.Validate();

                EditPolicy(imported.AsTemplate(), 1);
                PolicyMessage("Imported draft · Local assignments were removed. Choose the intended scope before saving.", false);
            }
            else
            {
                using var file = await storage.SaveFilePickerAsync(new()
                {
                    Title = "Export policy",
                    SuggestedFileName = "rtxlens-policy.json",
                    DefaultExtension = "json",
                    FileTypeChoices = [type]
                });

                if (file is null)
                {
                    return;
                }

                await using var stream = await file.OpenWriteAsync();
                if (stream.CanSeek)
                {
                    stream.SetLength(0);
                }

                await JsonSerializer.SerializeAsync(stream, policy.AsTemplate(), ClientJsonContext.Default.FleetPolicy, _stopToken);
                PolicyMessage("Exported the policy without workstation, group or hardware identifiers.", false);
            }
        }
        catch (Exception error) when (IsFleetRequestError(error) || error is ArgumentException or UnauthorizedAccessException or NotSupportedException)
        {
            PolicyMessage("Could not read or write the policy. Check the JSON settings and file access.");
        }
    }
}

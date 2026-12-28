using Avalonia;
using Avalonia.Automation;
using Avalonia.VisualTree;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using RTXLens.Client.Http;
using RTXLens.Contracts.Fleet;
using static RTXLens.App.Views.Shell.DesktopControls;
using static RTXLens.App.Views.Configuration.WarningsConfigurationView;

namespace RTXLens.App.Views.Shell;

internal sealed partial class FleetDashboardPage
{
    private FleetDashboard? _fleet;
    private Guid? _groupId;
    private FleetGroup? _draft;
    private string? _groupError;
    private bool _savingGroup;

    private FleetDashboard ScopedDashboard()
    {
        var fleet = _fleet!;

        if (_groupId is not { } id)
        {
            return fleet;
        }

        var ungrouped = id == Guid.Empty;

        var members = fleet.Groups
            .Where(g => ungrouped || g.Id == id)
            .SelectMany(g => g.Members)
            .ToHashSet();

        return fleet with
        {
            Workstations = [.. fleet.Workstations.Where(pc => ungrouped ? !members.Contains(pc.LinkId) : members.Contains(pc.LinkId))]
        };
    }

    private void NavigateTo(SectionTab tab, Guid? group)
    {
        if (group != _groupId || _tab == SectionTab.Groups)
        {
            _search = "";
            _health = 0;
        }

        if (tab != SectionTab.Policies)
        {
            ResetPolicies();
        }

        if (tab != SectionTab.Deployments)
        {
            _deploymentId = null;
            _deploymentDetails = [];
            _deploymentError = null;
        }

        _tab = tab;
        _groupId = group;

        SelectedLink = null;

        _gpu = null;
        _unassigned = false;
        _draft = null;
        _groupError = null;

        ResetFilters();

        if (_fleet is null)
        {
            return;
        }

        _dashboard = ScopedDashboard();
        Render();
    }

    private Control GroupSelector(FleetGroup[] groups)
    {
        Guid?[] ids = [null, .. groups.Select(g => (Guid?)g.Id), Guid.Empty];

        var picker = Filter(["All workstations", .. groups.Select(g => g.Name), "Ungrouped"],
            Array.IndexOf(ids, _groupId), "Workstation group", i => NavigateTo(_tab, ids[i]));

        return Flow(IconTitle("Groups", "Group", "MutedTextBrush", 13, "PrimaryBrush"), picker);
    }

    private void Groups(FleetDashboard dashboard, StackPanel results)
    {
        if (_groupError is { } error)
        {
            results.Children.Add(Band(Message(error, "error")));
        }

        if (_draft is { } draft)
        {
            results.Children.Add(GroupEditor(draft, dashboard.Workstations));
            return;
        }

        var add = IconChoice("New group", "Add", true, () => EditGroup(new(Guid.Empty, "", [])));
        add.IsEnabled = !_savingGroup;

        results.Children.Add(Band(Pair(Caption("Groups can share PCs. Fleet totals count each PC once."), add)));

        var cards = new StackPanel { Spacing = 10, Margin = new Thickness(12, 0, 12, 12) };
        foreach (var group in dashboard.Groups)
        {
            cards.Children.Add(GroupCard(group, [.. dashboard.Workstations.Where(p => group.Members.Contains(p.LinkId))]));
        }

        if (dashboard.Groups.Length == 0)
        {
            cards.Children.Add(Message("Create a group to view its workstations, warnings and history together.", "info"));
        }

        results.Children.Add(cards);
    }

    private Control GroupCard(FleetGroup group, FleetWorkstation[] pcs)
    {
        var count = pcs.Sum(pc => pc.Telemetry?.Warnings.Length ?? 0);
        var badge = Message(count == 0 ? "No warnings" : count == 1 ? "1 warning" : $"{count} warnings", count == 0 ? "success" : "error", true);
        var remove = Choice("", false, () => _ = DeleteGroupAsync(group));

        remove.Content = Marker("Delete", "ErrorBrush");
        remove.Background = Brushes.Transparent;
        remove[!BorderBrushProperty] = new DynamicResourceExtension("ErrorBrush");
        remove.Width = remove.Height = 34;
        remove.Padding = new Thickness(6);

        ToolTip.SetTip(remove, "Delete group");
        AutomationProperties.SetName(remove, "Delete " + group.Name);

        var edit = IconChoice("Edit group", "Edit", false, () => EditGroup(group));
        edit.IsEnabled = remove.IsEnabled = !_savingGroup;

        var actions = Flow(badge, edit, remove);
        actions.HorizontalAlignment = HorizontalAlignment.Right;

        var title = Pair(Cells("Auto,*", Marker("Groups", "PrimaryBrush"),
                Tight(Label(group.Name, 16), Caption(pcs.Length == 0 ? "No workstations" : string.Join(" · ", pcs.Select(p => p.Name))))),
            actions);

        StackAtNarrowWidth(title, 590);

        title.Margin = new Thickness(14, 10);

        var reporting = pcs.Where(Reporting).ToArray();

        var metrics = AdaptiveCards(w => w < 620 ? 3 : 5,
            Tight(Caption("Reporting PCs"), Label($"{reporting.Length} / {pcs.Length}", 17)),
            Tight(Caption("Reporting GPUs"), Label($"{reporting.Sum(p => Cards(p).Length)} / {pcs.Sum(p => Cards(p).Length)}", 17)),
            Tight(Caption("Board power"), Live(() => TotalPower(LiveMembers()), 17)),
            Tight(Caption("Peak core"), Live(() => Format(LiveCards().Max(c => c.CoreCelsius), "°C"), 17)),
            Tight(Caption("Peak VRAM"), Live(() => Format(LiveCards().Max(c => c.VramCelsius), "°C"), 17)));

        var links = Flow();

        foreach (var tab in new[] { SectionTab.Workstations, SectionTab.Warnings, SectionTab.History, SectionTab.Activity })
        {
            var link = IconChoice(tab.ToString(), tab.ToString(), false, () => NavigateTo(tab, group.Id));
            link.Background = link.BorderBrush = Brushes.Transparent;

            AutomationProperties.SetName(link, $"{group.Name} · {tab}");
            links.Children.Add(link);
        }

        var unavailable = pcs.Where(pc => !Reporting(pc)).Select(p => $"{p.Name} · {Health(p)}");

        var note = Caption(string.Join("   /   ", unavailable));
        note.HorizontalAlignment = HorizontalAlignment.Right;

        var footer = Pair(links, note, "Auto,*");
        StackAtNarrowWidth(footer, 645, 2);

        var card = Surface(Tight(title, Band(metrics, 12, "InsetBrush"), Band(footer, 4, "InsetBrush")));
        card.ClipToBounds = true;
        card.Padding = new Thickness(0);

        return card;

        IEnumerable<FleetWorkstation> LiveMembers() => reporting.Select(p => Current(p.LinkId));
        IEnumerable<FleetGpu> LiveCards() => LiveMembers().SelectMany(Cards);
    }

    private void EditGroup(FleetGroup group)
    {
        _draft = group;
        _groupError = null;
        _scroll.Offset = default;

        RenderResults();
    }

    private Control GroupEditor(FleetGroup draft, FleetWorkstation[] pcs)
    {
        var creating = draft.Id == Guid.Empty;

        var name = new TextBox
        {
            Text = draft.Name,
            MaxLength = FleetGroup.MaxNameLength,
            PlaceholderText = "Group name",
            Width = 380,
            HorizontalAlignment = HorizontalAlignment.Left
        };

        AutomationProperties.SetName(name, "Group name");

        name.TextChanged += (_, _) =>
        {
            if (_draft is { } current && name.IsAttachedToVisualTree())
            {
                _draft = current with { Name = name.Text ?? "" };
            }
        };

        var selected = draft.Members.Intersect(pcs.Select(pc => pc.LinkId)).ToHashSet();
        var tally = Caption($"{selected.Count} selected");

        Control[] members =
        [
            .. pcs.Select(pc =>
            {
                var box = new CheckBox
                {
                    IsChecked = selected.Contains(pc.LinkId),
                    Content = Tight(Label(pc.Name), Caption($"{pc.Host}   ·   {Gpus(Cards(pc).Length)}   ·   {Health(pc)}")),
                    HorizontalAlignment = HorizontalAlignment.Stretch
                };

                AutomationProperties.SetName(box, pc.Name);

                box.IsCheckedChanged += (_, _) =>
                {
                    if (box.IsChecked == true)
                    {
                        selected.Add(pc.LinkId);
                    }
                    else
                    {
                        selected.Remove(pc.LinkId);
                    }

                    tally.Text = $"{selected.Count} selected";

                    _draft = draft with { Name = name.Text ?? "", Members = [.. selected] };
                };

                return Surface(box, fill: "InsetBrush");
            })
        ];

        var save = Choice(creating ? "Create group" : "Save changes", true, () =>
            _ = SaveGroupAsync(draft with { Name = (name.Text ?? "").Trim(), Members = [.. selected] }));

        var cancel = Choice("Cancel", false, () => { _draft = null; _groupError = null; RenderResults(); });

        var header = Pair(IconTitle("Groups", creating ? "New group" : "Edit group", "TextBrush", 16, "PrimaryBrush"),
            Caption(_fleet!.Manager + " · Manager"));

        var editor = Stack(header, Tight(Caption("Group name"), name), Pair(Label("Workstations"), tally),
            AdaptiveCards(w => w < 640 ? 1 : 2, members), Flow(cancel, save));

        editor.IsEnabled = !_savingGroup;

        return Band(editor, 14);
    }

    private async Task DeleteGroupAsync(FleetGroup group)
    {
        if (TopLevel.GetTopLevel(this) is Window window &&
            await ConfirmAsync(window, "Delete group", $"Delete {group.Name}? All PCs stay paired and their history is kept.", "Delete"))
        {
            await SaveGroupAsync(group, delete: true);
        }
    }

    private async Task SaveGroupAsync(FleetGroup group, bool delete = false)
    {
        if (_savingGroup)
        {
            return;
        }

        if (!delete && !group.CanSaveName(_fleet!.Groups))
        {
            _groupError = "Choose a unique group name.";

            RenderResults();
            return;
        }

        _savingGroup = true;
        RenderResults();

        try
        {
            if (delete)
            {
                await _api.DeleteFleetGroupAsync(group.Id, _stopToken);
            }
            else
            {
                group = await _api.SaveFleetGroupAsync(group, _stopToken);
            }

            if (_fleet is { } fleet)
            {
                var groups = fleet.Groups.Where(g => g.Id != group.Id).ToList();
                if (!delete)
                {
                    var index = Array.FindIndex(fleet.Groups, g => g.Id == group.Id);
                    groups.Insert(index < 0 ? groups.Count : index, group);
                }

                _draft = null;
                _groupError = null;

                Update(fleet with { Groups = [.. groups] });
            }
        }
        catch (Exception error) when (IsFleetRequestError(error))
        {
            _groupError = "Unable to update the group. Check the manager connection and try again.";
        }
        finally
        {
            _savingGroup = false;

            if (_tab == SectionTab.Groups)
            {
                RenderResults();
            }
        }
    }

    private static bool IsFleetRequestError(Exception error) => error is HttpRequestException or MonitoringApiException or
        OperationCanceledException or ObjectDisposedException or System.Text.Json.JsonException or IOException or InvalidDataException;
}

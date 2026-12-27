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
    private static readonly string[] PolicySections =
        ["General", "Assignments", "Connector warnings", "GPU temperatures", "Notifications", "Reactions", "Monitoring", "Retention"];

    private void PolicyEditor(FleetDashboard fleet, StackPanel results, FleetPolicy draft)
    {
        var title = draft.Id == Guid.Empty ? "New policy" : "Edit policy";

        var header = Pair(IconTitle("Policies", title, "TextBrush", 17, "PrimaryBrush"),
            Flow(Choice("Cancel", false, () =>
                {
                    ResetPolicies();
                    PolicyPage();
                }),
                Choice("Preview", false, () =>
                {
                    if (_editingPolicy is { } changed && ValidDraft(changed, fleet))
                    {
                        ReviewPolicies(changed.Id);
                    }
                }), Choice("Save policy", true, () => _ = SavePolicyAsync(_editingPolicy!))));

        header.Children[1].HorizontalAlignment = HorizontalAlignment.Right;
        StackAtNarrowWidth(header, 560);

        results.Children.Add(Band(header, 14));

        var sections = Flow();
        foreach (var (index, name) in PolicySections.Index())
        {
            sections.Children.Add(Choice(name, _editorSection == index, () =>
            {
                _policyMessage = null;
                _editorSection = index;

                PolicyPage();
            }));
        }

        results.Children.Add(Band(sections, 10, "InsetBrush"));

        switch (_editorSection)
        {
            case 0:
                GeneralPolicy(fleet, results, draft);
                break;
            case 1:
                AssignPolicy(fleet, results, draft);
                break;
            default:
                PolicyFields(fleet, results, draft, (PolicyArea)(_editorSection - 2));
                break;
        }
    }

    private static ComboBox PolicySelect(string title, string[] labels, int selected, Action<int> changed)
    {
        var select = Filter(labels, selected, title, changed);

        select.MaxWidth = double.PositiveInfinity;
        select.HorizontalAlignment = HorizontalAlignment.Stretch;
        select.FontSize = 14;

        return select;
    }

    private void GeneralPolicy(FleetDashboard fleet, StackPanel results, FleetPolicy policy)
    {
        var name = new TextBox { Text = policy.Name, PlaceholderText = "Policy name", MaxLength = 64 };
        var description = new TextBox { Text = policy.Description, PlaceholderText = "Optional description", MaxLength = 256 };

        AutomationProperties.SetName(name, "Policy name");
        AutomationProperties.SetName(description, "Policy description");

        name.TextChanging += (_, _) => _editingPolicy = _editingPolicy! with { Name = name.Text ?? "" };
        description.TextChanging += (_, _) => _editingPolicy = _editingPolicy! with { Description = description.Text ?? "" };

        string[] hints =
        [
            "Compare values without changing settings.",
            "Apply once during deployment. The workstation owns subsequent changes.",
            "Allow local overrides only for settings you mark as editable.",
            "Lock selected settings after deployment. Requires agent permission."
        ];

        var mode = PolicySelect("Management mode", Modes, (int)policy.Mode, index =>
        {
            var current = _editingPolicy!;

            _editingPolicy = current with
            {
                Mode = (PolicyMode)index, Settings = [.. current.Settings.Select(s => s with { AllowOverride = false })]
            };

            RenderResults();
        });

        var form = Stack(Pair(Tight(Caption("Policy name"), name), Tight(Caption("Management mode"), mode), "*,*"),
            Tight(Caption("Description"), description), Message(hints[(int)policy.Mode], "info"),
            Pair(Tight(Label(Audience(policy, fleet)), Caption($"{policy.Settings.Length} settings selected")),
                Choice("Choose assignments", false, () =>
                {
                    _editorSection = 1;
                    PolicyPage();
                })));

        results.Children.Add(Band(form, 16));

        if (policy.Id != Guid.Empty || policy.Settings.Length != 0)
        {
            return;
        }

        var templates = fleet.Workstations
            .Where(Monitoring)
            .SelectMany(pc => (pc.State?.PolicyTargets ?? [])
                .Where(t => t is { Ambiguous: false, Unavailable: false, Values.Length: > 0 })
                .Select(t => (Pc: pc, Target: t)))
            .ToArray();

        var sources = PolicySelect("Copy settings from workstation",
            ["Select workstation and source", .. templates.Select(item => $"{item.Pc.Name} · {TargetName(item.Pc, item.Target)}")], 0,
            index =>
            {
                if (index == 0)
                {
                    return;
                }

                var (pc, target) = templates[index - 1];
                var values = target.Values.Where(v => PolicyField.For(v.Key).Valid(v.Value)).ToArray();

                var hardware = target.Plugin switch
                {
                    "asus-astral" => PolicyHardware.Astral, "wireview-pro2" => PolicyHardware.WireView,
                    "msi-psu" => PolicyHardware.Msi, _ => PolicyHardware.All
                };

                _editingPolicy = _editingPolicy! with
                {
                    LinkId = pc.LinkId, GroupId = null, GpuId = target.GpuId, Hardware = hardware,
                    DeviceId = target.Plugin == "generic-nvidia" ? null : target.Device,
                    Model = null, Connector = target.Connector, Settings = [.. values]
                };

                PolicyMessage("Copied reported settings. Review the assignment and values before saving.", false);
            });

        sources.IsEnabled = templates.Length > 0;

        var defaults = Choice("Use RTX Lens defaults", false, () =>
        {
            _editingPolicy = _editingPolicy! with
            {
                Settings =
                [
                    .. PolicyField.Fields
                        .Where(f => f.Area is PolicyArea.Connector or PolicyArea.Temperature)
                        .Select(f => new PolicyValue(f.Key, f.Default))
                ]
            };

            PolicyMessage("Loaded RTX 5090 connector and temperature defaults. Check the target hardware.", false);
        });

        results.Children.Add(Band(Stack(Label("Start blank or copy settings"), Pair(defaults, sources, "Auto,*")), 16));
    }

    private void AssignPolicy(FleetDashboard fleet, StackPanel results, FleetPolicy p)
    {
        List<(string Name, Guid? Group, Guid? Link)> scopes =
        [
            ("Entire fleet", null, null),
            .. fleet.Groups.Select(g => ($"Group · {g.Name}", (Guid?)g.Id, (Guid?)null)),
            .. fleet.Workstations.Select(pc => ($"PC · {pc.Name}", (Guid?)null, (Guid?)pc.LinkId))
        ];

        var scope = PolicySelect("Assignment", [.. scopes.Select(s => s.Name)],
            scopes.FindIndex(s => s.Link == p.LinkId && s.Group == p.GroupId), i =>
            {
                _editingPolicy = _editingPolicy! with { GroupId = scopes[i].Group, LinkId = scopes[i].Link, GpuId = null, DeviceId = null };
                RenderResults();
            });

        var targets = fleet.Workstations
            .Where(pc => p.Includes(pc.LinkId, fleet.Groups))
            .SelectMany(pc => pc.State?.PolicyTargets ?? [])
            .ToArray();

        var hardware = PolicySelect("Hardware", HardwareLabels, (int)p.Hardware, i =>
        {
            _editingPolicy = _editingPolicy! with
            {
                Hardware = (PolicyHardware)i,
                DeviceId = null,
                Connector = null
            };

            RenderResults();
        });

        var model = new TextBox { Text = p.Model, PlaceholderText = "Any model, e.g. RTX 5090", MaxLength = 80 };
        AutomationProperties.SetName(model, "GPU model");

        model.TextChanging += (_, _) => _editingPolicy = _editingPolicy! with
        {
            Model = string.IsNullOrWhiteSpace(model.Text) ? null : model.Text.Trim()
        };

        var selectors = new List<Control>
        {
            Tight(Caption("Assignment"), scope),
            Tight(Caption("Hardware"), hardware),
            Tight(Caption("GPU model filter"), model)
        };

        if (p.LinkId is not null)
        {
            var gpus = targets.Where(t => t is { Plugin: "generic-nvidia", GpuId: not null }).ToArray();
            var gpuIds = new string?[] { null }.Concat(gpus.Select(g => g.GpuId)).ToArray();

            selectors.Add(Tight(Caption("GPU"), PolicySelect("Target GPU",
                ["All detected GPUs", .. gpus.Select((t, i) => $"GPU {i + 1} · {t.Name}")],
                Array.IndexOf(gpuIds, p.GpuId),
                i =>
                {
                    _editingPolicy = _editingPolicy! with { GpuId = gpuIds[i], DeviceId = null };
                    RenderResults();
                })));

            var devices = targets
                .Where(t => t.Device is not null && t.Plugin != "generic-nvidia" &&
                            (p.GpuId is null || p.GpuId == t.GpuId) && p.Hardware switch
                            {
                                PolicyHardware.Astral => t.Plugin == "asus-astral",
                                PolicyHardware.Msi => t.Plugin == "msi-psu",
                                PolicyHardware.WireView => t.Plugin == "wireview-pro2",
                                _ => true
                            })
                .DistinctBy(t => t.Device)
                .ToArray();

            if (devices.Length > 0 || p.DeviceId is not null)
            {
                var ids = new string?[] { null }.Concat(devices.Select(d => d.Device)).ToArray();

                selectors.Add(Tight(Caption("Monitoring device"), PolicySelect("Target monitor",
                    ["All detected devices", .. devices.Select((d, i) => $"{i + 1} · {d.Name.Split(" · Connector ")[0]}")],
                    Array.IndexOf(ids, p.DeviceId), i => _editingPolicy = _editingPolicy! with { DeviceId = ids[i] })));
            }
        }
        if (p.Hardware == PolicyHardware.Msi)
        {
            string?[] ids =
            [
                null, .. targets
                    .Where(t => t.Plugin == "msi-psu")
                    .Select(t => t.Connector)
                    .OfType<string>()
                    .Concat(["1", "2"])
                    .Distinct()
                    .Order()
            ];

            selectors.Add(Tight(Caption("PSU output"), PolicySelect("PSU output",
                [.. ids.Select(id => id is null ? "All connectors" : "Connector " + id)],
                Array.IndexOf(ids, p.Connector), i => _editingPolicy = _editingPolicy! with { Connector = ids[i] })));
        }

        results.Children.Add(Band(Stack(Label("Apply to matching hardware"),
            AdaptiveCards(w => w < 580 ? 1 : w < 880 ? 2 : 3, [.. selectors]),
            Caption("Each agent uses its own GPU associations. PC-wide settings require an assignment without hardware filters.")), 16));
    }

    private void PolicyFields(FleetDashboard fleet, StackPanel results, FleetPolicy policy, PolicyArea area)
    {
        var preview = DraftPreview(fleet, policy);
        var selected = policy.Settings.ToDictionary(v => v.Key);
        var fields = PolicyField.Fields.Where(f => f.Area == area).ToArray();

        var heading = area == PolicyArea.Reactions
            ? "Connector warning reactions · Power follows the associated GPU. Shutdown affects the entire PC."
            : fields[0].Machine ? "Workstation defaults · Select only the settings to manage." : "Unchecked settings inherit their current values.";

        results.Children.Add(Band(Pair(Caption(heading), Choice("Clear section", false, () =>
        {
            if (_editingPolicy is not { } current)
            {
                return;
            }

            _editingPolicy = current with { Settings = [.. current.Settings.Where(s => PolicyField.For(s.Key).Area != area)] };
            RenderResults();
        }))));

        foreach (var field in fields)
        {
            var enabled = selected.TryGetValue(field.Key, out var item);
            var value = enabled ? item.Value : field.Default;
            var include = new CheckBox { Content = field.Label, IsChecked = enabled };

            var local = new CheckBox
            {
                Content = "Allow local override",
                IsChecked = item.AllowOverride,
                IsVisible = policy.Mode == PolicyMode.Managed
            };

            AutomationProperties.SetName(include, field.Label);

            var number = Number((decimal)field.Minimum, (decimal)field.Maximum, (decimal)field.Step);
            number.FormatString = "0.###";
            number.Value = (decimal)value;
            number.Width = 150;

            var flag = new CheckBox { Content = "Enabled", IsChecked = Math.Abs(value - 1) < 0.001 };
            Control input = field.Toggle ? flag : number;

            AutomationProperties.SetName(input, field.Label + " value");

            var conflict = IconTitle("Warning", "Conflict", "WarningBrush", 12);
            var controls = Flow(input, Caption(field.Unit), local);
            var row = Pair(Flow(include, conflict), controls);

            StackAtNarrowWidth(row, policy.Mode == PolicyMode.Managed ? 780 : 540);
            results.Children.Add(Band(row, 8));

            UpdateRow(preview);

            include.IsCheckedChanged += (_, _) => Change();
            local.IsCheckedChanged += (_, _) => Change();
            flag.IsCheckedChanged += (_, _) => Change();
            number.ValueChanged += (_, _) => Change();

            continue;

            void UpdateRow(FleetPolicyPreview state)
            {
                input.IsEnabled = local.IsEnabled = include.IsChecked == true;
                conflict.IsVisible = state.Decisions.Any(d => d.Field.Key == field.Key && d.Conflict && d.Preferred.Any(c => c.Policy.Id == policy.Id));
            }

            void Change()
            {
                if (_editingPolicy is not { } current)
                {
                    return;
                }

                var settings = current.Settings.Where(v => v.Key != field.Key).ToList();

                if (include.IsChecked == true)
                {
                    var setting = field.Toggle ? flag.IsChecked == true ? 1 : 0 : (double)(number.Value ?? (decimal)field.Default);
                    settings.Add(new(field.Key, setting, local.IsChecked == true));
                }

                _editingPolicy = current with { Settings = [.. settings] };
                UpdateRow(DraftPreview(fleet, _editingPolicy));
            }
        }
    }

    private static FleetPolicyPreview DraftPreview(FleetDashboard fleet, FleetPolicy draft) =>
        FleetPolicyPreview.Evaluate(fleet with { Policies = [.. fleet.Policies.Where(p => p.Id != draft.Id), draft] });
}

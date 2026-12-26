using Avalonia.Controls;
using RTXLens.Contracts.Configuration;
using RTXLens.Contracts.Fleet;
using static RTXLens.App.Views.Shell.DesktopControls;
using static RTXLens.App.Views.Configuration.WarningsConfigurationView;

namespace RTXLens.App.Views.Shell;

internal sealed partial class FleetDashboardPage
{
    internal sealed partial class RemoteActionsWindow
    {
        private void Profiles()
        {
            Page("Warning profiles", Footer(Choice("Back", false, Menu), Choice("New profile", true, () => EditProfile(null))));

            foreach (var profile in _options.Profiles)
            {
                var open = Choice("Edit", false, () => EditProfile(profile));
                open.IsEnabled = !profile.LocalOnly;

                var title = profile.Name + (profile.Enabled ? "  ·  Enabled" : "  ·  Disabled");
                var hint = profile.LocalOnly ? "Power or shutdown reaction · Edit on the Agent" : ProfileTarget(profile);

                _content.Children.Add(Surface(Pair(Stack(Label(title), Caption(hint)), open)));
            }

            FitPage();
        }

        private static string ProfileTarget(RemoteWarningProfile profile) =>
            SourceName(new(profile.PluginId, "", profile.ConnectorId)) + " · " + (profile.DeviceId ?? "All detected devices");

        private void EditProfile(RemoteWarningProfile? original)
        {
            var title = original is null ? "Create warning profile" : "Edit warning profile";
            var name = new TextBox { Text = original?.Name, MaxLength = 80, PlaceholderText = "Profile name" };
            var enabled = new CheckBox { Content = "Enabled", IsChecked = original?.Enabled ?? true };

            var sources = _options.Sources
                .GroupBy(s => s.PluginId)
                .SelectMany(group => new[] { (PluginId: group.Key, DeviceId: (string?)null) }
                    .Concat(group.Select(s => (s.PluginId, DeviceId: (string?)s.DeviceId))))
                .ToArray();

            var index = Array.FindIndex(sources, item => item == (original?.PluginId, original?.DeviceId));

            var source = Select(
                [.. sources.Select(item => SourceName(new(item.PluginId, "", null)) + " · " + (item.DeviceId ?? "All detected devices"))], index);

            if (original is not null && index < 0)
            {
                source.SelectedIndex = -1;
                source.PlaceholderText = "Source unavailable · Select a new source";
            }

            var connector = Select(["Both connectors", "Connector 1", "Connector 2"], original?.ConnectorId switch { "1" => 1, "2" => 2, _ => 0 });
            var port = Setting("MSI PSU", connector);

            source.SelectionChanged += (_, _) =>
            {
                UpdatePort();
                FitPage();
            };

            UpdatePort();

            var custom = new CheckBox { Content = "Custom thresholds", IsChecked = original?.Limits is not null };
            var defaults = original?.Limits ?? _options.Defaults!;
            var amps = Field(6, 10.5m, .1m, defaults.OvercurrentAmperes);
            var duration = Field(100, 30000, 1, defaults.OvercurrentMilliseconds);
            var activation = Field(1, 10, 1, defaults.ImbalanceActivationAmperes);
            var percent = Field(10, 50, 1, defaults.ImbalancePercentage);
            var imbalance = Field(100, 30000, 1, defaults.ImbalanceMilliseconds);
            var low = Field(5, 11.99m, .01m, defaults.LowPinVoltage);
            var high = Field(12.01m, 20, .01m, defaults.HighPinVoltage);

            var thresholds = Stack(Columns(Input("Pin current (A)", amps), Input("Duration (ms)", duration)),
                Columns(Input("Activation (A)", activation), Input("Imbalance (%)", percent), Input("Duration (ms)", imbalance)),
                Columns(Input("Low pin voltage (V)", low), Input("High pin voltage (V)", high)));

            thresholds.IsVisible = custom.IsChecked == true;

            custom.IsCheckedChanged += (_, _) =>
            {
                thresholds.IsVisible = custom.IsChecked == true;
                FitPage();
            };

            var error = Alert();
            var fields = Stack(Pair(name, enabled), Setting("Source", source), port, custom, thresholds, error);

            fields.Children.Add(Footer(Choice("Back", false, Profiles), Choice("Review profile", true, ReviewProfile)));

            ShowFields();
            return;

            void UpdatePort() => port.IsVisible = source.SelectedIndex >= 0 && sources[source.SelectedIndex].PluginId == "msi-psu";

            static Control Input(string label, NumericUpDown number) => Stack(Caption(label), number);

            void ShowFields() => Page(title, fields);

            void ReviewProfile()
            {
                try
                {
                    if (source.SelectedIndex < 0 || string.IsNullOrWhiteSpace(name.Text))
                    {
                        throw new ArgumentException("Enter a name and choose a reporting source.");
                    }

                    var selected = sources[source.SelectedIndex];
                    var limits = custom.IsChecked == true
                        ? new ConnectorWarningLimits(ReadNumber(amps, "current"), Whole(duration, "Duration"),
                            Whole(activation, "Activation"), Whole(percent, "Imbalance"), Whole(imbalance, "Duration"),
                            ReadNumber(low, "low voltage"), ReadNumber(high, "high voltage"))
                        : null;

                    if (limits?.IsValid() == false)
                    {
                        throw new ArgumentException("Check the threshold values.");
                    }

                    var draft = new RemoteWarningProfile(original?.Id ?? Guid.NewGuid().ToString("N"), name.Text.Trim(),
                        selected.PluginId, selected.DeviceId,
                        port.IsVisible && connector.SelectedIndex > 0 ? connector.SelectedIndex.ToString() : null,
                        enabled.IsChecked == true, limits);

                    var settings = limits is null
                        ? "Use Agent defaults"
                        : $"Current {limits.OvercurrentAmperes} A for {limits.OvercurrentMilliseconds} ms\n" +
                          $"Imbalance {limits.ImbalancePercentage}% at {limits.ImbalanceActivationAmperes} A for {limits.ImbalanceMilliseconds} ms\n" +
                          $"Voltage {limits.LowPinVoltage} – {limits.HighPinVoltage} V";

                    Review(new(Guid.NewGuid(), WorkstationAction.SaveProfile) { Profile = draft, Original = original },
                        title, ProfileTarget(draft), $"{draft.Name} · {(draft.Enabled ? "Enabled" : "Disabled")}\n{settings}", ShowFields);
                }
                catch (ArgumentException exception)
                {
                    SetAlert(error, exception.Message, "error");
                }
            }

            static NumericUpDown Field(decimal min, decimal max, decimal step, double value)
            {
                var field = Number(min, max, step);
                field.Value = (decimal)value;

                return field;
            }
        }
    }
}

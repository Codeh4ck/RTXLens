using static RTXLens.UI.Tests.Controls.AvaloniaControlsTests;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RTXLens.App.Themes;
using RTXLens.App.ViewModels.Appearance;
using RTXLens.App.ViewModels.Shell;
using RTXLens.App.Views.Configuration;
using RTXLens.App.Views.Settings;
using RTXLens.App.Views.Shell;
using RTXLens.Client.Serialization;
using RTXLens.Contracts.Configuration;
using RTXLens.Contracts.Warnings;
using RTXLens.Plugins.Asus.Contracts.Common;
using RTXLens.Plugins.GenericNvidia.Contracts.Devices;
using RTXLens.Plugins.Msi.Contracts.Devices;
using RTXLens.Presentation.Settings;
using RTXLens.Tests.Infrastructure;

namespace RTXLens.UI.Tests.Controls;

internal static class AvaloniaSettingsParityTests
{
    public static void ExercisesSettingsAndProfiles(string? screenshots)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"rtxlens-{Guid.NewGuid():N}");
        var store = new PreferencesStore(Path.Combine(directory, "preferences.json"));
        var fixture = new SettingsService
        {
            WarningTargets =
            [
                new("asus-astral", "astral", "Test Astral"),
                new("wireview-pro2", "wireview", "Test WireView"),
                new("msi-psu", "msi", "Test MSI PSU")
            ]
        };
        var appearanceStore = new AppearanceStore(Path.Combine(directory, "appearance.json"));
        var appearance = new AppearanceViewModel(Application.Current!, appearanceStore);
        using var shell = new ShellViewModel(store, appearance, address => new HttpClient(fixture, false) { BaseAddress = address });
        shell.SetPreferences(shell.Preferences with { Theme = AppTheme.Dark });
        shell.Configuration.Receive(new ConfigurationSnapshot(1, new ServiceConfiguration
        {
            Plugins = new Dictionary<string, PluginSettings>
            {
                ["generic-nvidia"] = new(), ["asus-astral"] = new(), ["msi-psu"] = new()
            }
        }, Version: "test-1"));

        var window = new Window { Width = 1280, Height = 1160, RequestedThemeVariant = ThemeVariant.Dark, Content = new SettingsPage(shell) };
        window.Show();

        try
        {
            Dispatcher.UIThread.RunJobs();
            var settingsTabs = window.GetVisualDescendants().OfType<TabControl>().Single();
            TestAssert.Equal(Dock.Left, settingsTabs.TabStripPlacement);
            foreach (var name in new[] { "Appearance", "Desktop behavior", "Software updates", "Service connection" })
            {
                OpenTab(name, settingsTabs);
                TestAssert.True(window.GetVisualDescendants().OfType<RTXLens.App.Controls.SectionPanel>()
                    .Any(section => Equals(section.Header, name)), $"Missing {name} settings.");
            }

            OpenTab("Appearance", settingsTabs);
            var scale = window.GetVisualDescendants().OfType<NumericUpDown>()
                .Single(input => AutomationProperties.GetName(input) == "Text scale");
            var primary = window.GetVisualDescendants().OfType<ColorPicker>()
                .Single(input => AutomationProperties.GetName(input) == "Primary accent");
            var initialColor = appearance.Primary;
            var paletteTheme = window.GetVisualDescendants().OfType<ComboBox>()
                .Single(input => AutomationProperties.GetName(input) == "Theme");
            var colorMode = window.GetVisualDescendants().OfType<ComboBox>()
                .Single(input => AutomationProperties.GetName(input) == "Color mode");
            TestAssert.Equal(7, paletteTheme.ItemCount);
            TestAssert.False(window.GetVisualDescendants().OfType<ToggleSwitch>()
                .Any(input => AutomationProperties.GetName(input) == "Reduce visual effects"), "The header glow setting should be gone.");

            var ultraviolet = ThemePreset.All.Single(preset => preset.Id == "ultraviolet");
            paletteTheme.SelectedItem = ultraviolet.Name;
            TestAssert.Equal(ultraviolet.Dark.Primary, primary.Color);
            TestAssert.Equal(initialColor, appearance.Primary);
            Click("Apply");
            PumpUntil(() => appearance.SelectedPalette.Preset == ultraviolet);
            var savedTheme = appearanceStore.LoadAsync();
            Wait(savedTheme);
            TestAssert.Equal(ultraviolet.Id, savedTheme.Result!.PresetId);
            Capture(window, screenshots, "settings-ultraviolet.png");

            colorMode.SelectedItem = "Light";
            TestAssert.Equal(ultraviolet.Light.Primary, primary.Color);
            TestAssert.Equal(ultraviolet.Dark.Primary, appearance.Primary);
            Click("Apply");
            PumpUntil(() => appearance.Primary == ultraviolet.Light.Primary);
            colorMode.SelectedItem = "Dark";

            TestAssert.True(shell.Preferences.ShowFpsCounter, "The FPS counter setting defaults to on.");
            SetToggle("Show FPS counter", false);

            var newColor = Colors.Orange;
            scale.SetCurrentValue(NumericUpDown.ValueProperty, 1.2m);
            primary.Color = newColor;
            TestAssert.Equal("Custom", (string)paletteTheme.SelectedItem!);

            OpenTab("Desktop behavior", settingsTabs);
            SetToggle("Close to system tray", true);

            OpenTab("Service connection", settingsTabs);
            var address = window.GetVisualDescendants().OfType<TextBox>()
                .Single(input => AutomationProperties.GetName(input) == "Service address");
            var originalAddress = shell.Preferences.ServiceAddress;
            address.Text = "invalid";
            Click("Apply");
            TestAssert.True(window.GetVisualDescendants().OfType<ContentControl>().Any(alert =>
                alert.Classes.Contains("error") && alert is { IsEffectivelyVisible: true, Content: "Enter a valid HTTP or HTTPS service address." }),
                "An invalid service address should block Apply and show an error.");
            TestAssert.Equal(originalAddress, shell.Preferences.ServiceAddress);
            TestAssert.Equal(ultraviolet.Light.Primary, appearance.Primary);
            TestAssert.Equal(1d, store.Load().TextScale);
            TestAssert.False(shell.Preferences.CloseToTray, "Desktop behavior should remain unchanged before Apply.");
            TestAssert.True(shell.Preferences.ShowFpsCounter, "FPS visibility should remain enabled until Apply succeeds.");

            address.Text = "http://localhost:5000";
            var previousApi = shell.Api;
            Click("Apply");
            PumpUntil(() => appearance.Primary == newColor && shell.Preferences is { TextScale: 1.2, CloseToTray: true });
            TestAssert.Equal("http://localhost:5000/", store.Load().ServiceAddress);
            TestAssert.False(ReferenceEquals(previousApi, shell.Api), "Applying a new service address should reconnect.");
            TestAssert.Equal(1.2, store.Load().TextScale);
            TestAssert.Equal(14 * 1.2, (double)Application.Current!.Resources["DesktopFontSize"]!);
            TestAssert.True(store.Load().CloseToTray, "Desktop behavior should persist after Apply.");
            TestAssert.False(store.Load().ShowFpsCounter, "The FPS counter setting should persist after Apply.");

            OpenTab("Appearance", settingsTabs);
            scale.SetCurrentValue(NumericUpDown.ValueProperty, 1m);
            Click("Reset colors");
            TestAssert.Equal(newColor, appearance.Primary);
            Capture(window, screenshots, "settings-parity.png");

            OpenTab("Desktop behavior", settingsTabs);
            SetToggle("Close to system tray", false);
            Click("Apply");
            PumpUntil(() => appearance.Primary == initialColor && shell.Preferences is { TextScale: 1, CloseToTray: false, WarningNotifications: true });

            var nvidia = shell.Configuration.Plugins.Single(plugin => plugin.IsNvidia);
            var asus = shell.Configuration.Plugins.Single(plugin => plugin.IsAsus);
            var msi = shell.Configuration.Plugins.Single(plugin => plugin.IsMsi);
            Wait(Task.WhenAll(shell.RefreshDeviceListAsync(nvidia, true), shell.RefreshDeviceListAsync(asus, true),
                shell.RefreshDeviceListAsync(msi, true)));
            TestAssert.Equal(3, nvidia.Nvidia.Devices.Count);
            TestAssert.Equal(2, asus.Asus.Devices.Count);
            TestAssert.Equal(2, msi.Msi.Devices.Count);
            nvidia.Nvidia.SelectedDevice = nvidia.Nvidia.Devices.Last();
            fixture.ExtraGpu = true;
            Wait(shell.RefreshDeviceListAsync(nvidia, true));
            TestAssert.Equal("gpu-2", nvidia.Nvidia.SelectedDevice.Id);
            TestAssert.Equal(4, nvidia.Nvidia.Devices.Count);
            TestAssert.True(fixture.CachedDiscovery, "Background discovery should use the backend cache.");

            window.Height = 840;
            window.Content = new ConfigurationPage(shell);
            Dispatcher.UIThread.RunJobs();
            var tabs = window.GetVisualDescendants().OfType<TabControl>().Single();
            OpenTab("Nvidia");
            var gpuPicker = window.GetVisualDescendants().OfType<ComboBox>()
                .Single(input => AutomationProperties.GetName(input) == "Selected GPU");
            shell.Configuration.SetNvidiaDevices([]);
            Dispatcher.UIThread.RunJobs();
            TestAssert.Equal("gpu-2", nvidia.Nvidia.SelectedDevice.Id);
            TestAssert.Equal(nvidia.Nvidia.SelectedDevice, gpuPicker.SelectedItem);
            Wait(shell.RefreshDeviceListAsync(nvidia, true));
            TestAssert.Equal("GPU Two - gpu-2", nvidia.Nvidia.SelectedDevice.Name);
            TestAssert.Equal(nvidia.Nvidia.SelectedDevice, gpuPicker.SelectedItem);

            TestAssert.True(tabs.Items.OfType<TabItem>().Any(tab => Equals(tab.Header, "Mobile Access")),
                "Mobile Access should be a Configuration tab.");
            TestAssert.True(Equals(tabs.Items.OfType<TabItem>().Last().Header, "Maintenance"), "Maintenance should be the last tab.");
            OpenTab("Maintenance");
            Click("Collect diagnostic information");
            var diagnostics = window.OwnedWindows.Single();
            var timeframe = diagnostics.GetVisualDescendants().OfType<ComboBox>().Single();
            TestAssert.Equal("Last 48 hours", (string)timeframe.SelectedItem!);
            timeframe.SelectedItem = "Custom range";
            Dispatcher.UIThread.RunJobs();
            var dates = diagnostics.GetVisualDescendants().OfType<CalendarDatePicker>().ToArray();
            TestAssert.Equal(2, dates.Length);
            dates[0].SelectedDate = DateTime.Today.AddDays(1);
            Click("Collect", diagnostics);
            TestAssert.True(diagnostics.GetVisualDescendants().OfType<TextBlock>().Any(text =>
                text.IsVisible && text.Text?.StartsWith("Choose valid start and end times") == true),
                "An invalid time range should keep the dialog open and explain the problem.");
            Click("Cancel", diagnostics);
            OpenTab("iCUE Widget");
            var widgetTabs = window.GetVisualDescendants().OfType<TabControl>().Single(tab => tab.TabStripPlacement == Dock.Left);
            var panels = window.GetVisualDescendants().OfType<RTXLens.App.Controls.SectionPanel>().ToArray();
            TestAssert.Equal(3, panels.Count(panel => panel.Header is "Panel 1" or "Panel 2" or "Panel 3"));
            var panelOne = panels.Single(panel => Equals(panel.Header, "Panel 1"));
            var sourcePicker = panelOne.GetVisualDescendants().OfType<ComboBox>().Single();
            var hero = panelOne.GetVisualDescendants().OfType<ToggleSwitch>().Single();
            var titleInput = panelOne.GetVisualDescendants().OfType<TextBox>()
                .Single(box => AutomationProperties.GetName(box) == "Custom panel title (optional)");
            foreach (var item in sourcePicker.Items.OfType<WidgetSettingOption>())
            {
                sourcePicker.SelectedItem = item;
                TestAssert.Equal(item.Key is not ("asusPins" or "wireviewPins" or "off"), hero.IsEffectivelyEnabled);
                TestAssert.True(hero.IsVisible, "Summary control stays visible.");
                var pinPanel = item.Key is "autoPins" or "wireviewPins" or "asusPins" or "msiConnector1" or "msiConnector2";
                TestAssert.Equal(pinPanel ? 25 : 2000, titleInput.MaxLength);
                TestAssert.Equal(pinPanel ? "Pin Distribution" : null, titleInput.PlaceholderText);
            }
            sourcePicker.SelectedIndex = 0;
            var widgetHeader = (StackPanel)panels.Single(panel => Equals(panel.Header, "Widget profile")).HeaderActions!;
            TestAssert.True(widgetHeader.Children[0] is ComboBox && widgetHeader.Children[1] is Button, "Profile picker precedes help.");
            TestAssert.True(!widgetHeader.Children[2].IsEnabled, "Default cannot be deleted.");
            TestAssert.False(widgetTabs.GetVisualAncestors().OfType<RTXLens.App.Controls.SectionPanel>().Any(), "Tabs use the page background.");
            Capture(window, screenshots, "widget-panel-editors.png");
            NameProfile("Add widget profile", "Recording");
            PumpUntil(() => shell.Configuration.Widget.ProfileNames.Contains("Recording"));
            var widgetPicker = window.GetVisualDescendants().OfType<ComboBox>().Single(box => AutomationProperties.GetName(box) == "Widget profile");
            TestAssert.Equal("Recording", (string)widgetPicker.SelectedItem!);
            Click("Delete widget profile");
            Click("Delete", window.OwnedWindows.Single());
            PumpUntil(() => !shell.Configuration.Widget.ProfileNames.Contains("Recording"));
            OpenTab("Readings and alerts", widgetTabs);
            var fpsView = window.GetVisualDescendants().OfType<ComboBox>()
                .Single(box => AutomationProperties.GetName(box) == "Show FPS on");
            TestAssert.False(fpsView.IsEffectivelyEnabled, "FPS is disabled by default on the widget.");
            SetToggle("Show FPS counter", true);
            TestAssert.True(fpsView.IsEffectivelyEnabled, "Enabling FPS should enable its view selector.");
            fpsView.SelectedItem = fpsView.Items.OfType<WidgetSettingOption>().Single(option => option.Key == "asus-astral");
            TestAssert.Equal("asus-astral", shell.Configuration.Widget.Value("Default", WidgetSettingDefinition.ById["widgetFpsView"]));
            SetToggle("Show FPS counter", false);
            SetToggle("Hide fans and show Crossbar and System clocks", true);
            foreach (var title in new[] { "Show reported fan duty after RPM", "Show Crossbar clock", "Show System clock" })
            {
                var option = window.GetVisualDescendants().OfType<ToggleSwitch>().Single(input => AutomationProperties.GetName(input) == title);
                TestAssert.False(option.IsEffectivelyEnabled, "The fan replacement card controls these readings.");
            }
            SetToggle("Hide fans and show Crossbar and System clocks", false);
            SetToggle("Always show Crossbar and System clocks", true);
            TestAssert.Equal("true", shell.Configuration.Widget.Value("Default", WidgetSettingDefinition.ById["alwaysShowInternalClocks"]));
            foreach (var title in new[] { "Show reported fan duty after RPM", "Show Crossbar clock", "Show System clock" })
            {
                var option = window.GetVisualDescendants().OfType<ToggleSwitch>().Single(input => AutomationProperties.GetName(input) == title);
                TestAssert.Equal(title == "Show reported fan duty after RPM", option.IsEffectivelyEnabled);
            }
            SetToggle("Always show Crossbar and System clocks", false);
            var decimals = window.GetVisualDescendants().OfType<RadioButton>()
                .Where(button => button.Content is "No decimal places" or "1 decimal place" or "2 decimal places").ToArray();
            TestAssert.Equal(3, decimals.Length);
            TestAssert.True(decimals.All(button => button.TranslatePoint(default, window)!.Value.Y ==
                decimals[0].TranslatePoint(default, window)!.Value.Y), "Decimal choices share a row.");
            var temperatureUnit = window.GetVisualDescendants().OfType<ComboBox>().Single(box => AutomationProperties.GetName(box) == "Temperature unit");
            TestAssert.True(Math.Abs(decimals[0].TranslatePoint(default, window)!.Value.X -
                temperatureUnit.TranslatePoint(default, window)!.Value.X) < 1, "Decimal choices start at the editor column.");
            var scenario = window.GetVisualDescendants().OfType<ComboBox>().Single(box => AutomationProperties.GetName(box) == "Simulated warning");
            var queue = window.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Queue preview");
            TestAssert.Equal(temperatureUnit.Bounds.Width, scenario.Bounds.Width);
            TestAssert.Equal(scenario.Bounds.Width, queue.Bounds.Width);
            var copy = window.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Copy desktop preferences");
            TestAssert.Equal(HorizontalAlignment.Right, copy.HorizontalAlignment);
            TestAssert.Equal(DesktopControls.Icon("display-action"), queue.GetVisualDescendants().OfType<Image>().Single().Source!);
            foreach (var (name, toggle) in new[] { ("Current display axis maximum", "Override GPU chart profile current maximum"),
                ("Power display range", "Override GPU chart profile fallback power") })
            {
                var slider = window.GetVisualDescendants().OfType<Slider>().Single(item => AutomationProperties.GetName(item)?.StartsWith(name) == true);
                TestAssert.False(slider.IsEffectivelyEnabled, "A chart override begins off.");
                SetToggle(toggle, true);
                TestAssert.True(slider.IsEffectivelyEnabled, "Turning on the override enables its slider.");
                SetToggle(toggle, false);
                TestAssert.False(slider.IsEffectivelyEnabled, "Turning off the override disables its slider.");
            }
            SetToggle("Pulse active service alerts", true);
            SetToggle("Disable alert animation", true);
            var pulse = window.GetVisualDescendants().OfType<ToggleSwitch>().Single(input => AutomationProperties.GetName(input) == "Pulse active service alerts");
            TestAssert.True(pulse is { IsEffectivelyEnabled: false, IsChecked: true }, "Reduced motion takes precedence and preserves the pulse preference.");
            SetToggle("Disable alert animation", false);
            TestAssert.True(pulse.IsEffectivelyEnabled, "Turning animation back on restores pulse control.");
            SetToggle("Pulse active service alerts", false);
            decimals[2].IsChecked = true;
            TestAssert.Equal("2", shell.Configuration.Widget.Value("Default", WidgetSettingDefinition.ById["precision"]));
            TestAssert.Equal(1, decimals.Count(button => button.IsChecked == true));
            decimals[1].IsChecked = true;
            var pinOptions = window.GetVisualDescendants().OfType<ComboBox>().SelectMany(box => box.Items.OfType<WidgetSettingOption>()).ToArray();
            foreach (var label in new[] { "Amperes", "Volts", "Watts", "MSI Connector 1", "MSI Connector 2" })
            {
                TestAssert.Equal(2, pinOptions.Count(option => option.Label == label));
            }
            OpenTab("Widget Personalization", widgetTabs);
            var opacity = window.GetVisualDescendants().OfType<Slider>().Single(input => AutomationProperties.GetName(input) == "Panel opacity (%)");
            var oldOpacity = opacity.Value;
            opacity.Value = opacity.Minimum;
            TestAssert.Equal("20", shell.Configuration.Widget.Value("Default", WidgetSettingDefinition.ById["panelOpacity"]));
            opacity.Value = oldOpacity;
            Capture(window, screenshots, "widget-appearance-sliders.png");

            OpenTab("Warnings");
            var profilePanel = window.GetVisualDescendants().OfType<RTXLens.App.Controls.SectionPanel>()
                .Single(panel => Equals(panel.Header, "Device warning profiles"));
            var profileActions = (WrapPanel)profilePanel.HeaderActions!;
            TestAssert.True(profileActions.Children.OfType<ComboBox>()
                .Any(input => AutomationProperties.GetName(input) == "Warning profile"), "The profile selector belongs in the header.");
            var enabled = profileActions.Children.OfType<ToggleSwitch>().Single();
            TestAssert.True(profileActions.Children[0] == enabled && enabled.Margin.Right >= 12 &&
                AutomationProperties.GetName(profileActions.Children[^1]) == "How warning profiles work",
                "Enabled should sit on the left with room before the profile picker.");
            var warningTabs = window.GetVisualDescendants().OfType<TabControl>().Single(tab => tab.TabStripPlacement == Dock.Left);
            TestAssert.Equal("Device warning profiles", (string)((TabItem)warningTabs.SelectedItem!).Header!);
            TestAssert.True(!enabled.IsEnabled, "The checkbox should be disabled until a profile is selected.");
            var profileSections = window.GetVisualDescendants().OfType<RTXLens.App.Controls.SectionPanel>().ToArray();
            TestAssert.True(profileSections.Any(panel => Equals(panel.Header, "Warning thresholds"))
                && profileSections.Any(panel => Equals(panel.Header, "Notifications"))
                && profileSections.Any(panel => Equals(panel.Header, "Warning reactions")),
                "Profile thresholds, notifications, and reactions should have dedicated panels.");
            Click("How warning profiles work");
            var warningGuide = window.OwnedWindows.Single();
            TestAssert.True(warningGuide.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text?.Contains("RTX 5090 preset") == true),
                "The usage guide should show the detected preset.");
            TestAssert.Equal(4, warningGuide.GetVisualDescendants().OfType<TextBlock>().Count(text => text.Classes.Contains("guide-step")));
            Capture(warningGuide, screenshots, "warning-profiles-guide.png");
            Click("Close", warningGuide);
            NameProfile("Add warning profile", "PSU protection");
            TestAssert.True(enabled is { IsEnabled: true, IsChecked: true }, "The header checkbox should reflect the active draft.");
            var saveProfile = window.GetVisualDescendants().OfType<Button>()
                .Single(button => AutomationProperties.GetName(button) == "Save profile configuration");
            TestAssert.True(saveProfile.Classes.Contains("unsaved-profile"), "A new profile should show an unsaved cue.");
            var useDefaults = window.GetVisualDescendants().OfType<ToggleSwitch>()
                .Single(input => AutomationProperties.GetName(input) == "Use detected GPU defaults");
            var overcurrent = window.GetVisualDescendants().OfType<NumericUpDown>()
                .Single(input => AutomationProperties.GetName(input) == "Per-pin overcurrent (A)");
            TestAssert.True(!overcurrent.IsEnabled, "Detected thresholds should stay read-only.");
            useDefaults.IsChecked = false;
            TestAssert.True(overcurrent.IsEnabled, "Turning off detected defaults should enable custom thresholds.");
            useDefaults.IsChecked = true;
            var source = window.GetVisualDescendants().OfType<ComboBox>()
                .Single(input => input.Items.Contains("MSI PSU") && input.Items.Contains("WireView Pro II"));
            source.SelectedItem = "MSI PSU";
            var connector = window.GetVisualDescendants().OfType<ComboBox>().Single(input => input.Items.Contains("Connector 2"));
            connector.SelectedItem = "Connector 2";
            Dispatcher.UIThread.RunJobs();
            var device = window.GetVisualDescendants().OfType<ComboBox>().Single(input => AutomationProperties.GetName(input) == "Device");
            TestAssert.True(connector.TranslatePoint(default, window)!.Value.X > device.TranslatePoint(default, window)!.Value.X + device.Bounds.Width,
                "The connector selector should have its own column.");
            Click("Save profile configuration");
            PumpUntil(() => fixture.WarningProfiles.Any(profile => profile.Name == "PSU protection"));
            TestAssert.Equal("msi-psu", fixture.WarningProfiles.Single().PluginId);
            TestAssert.Equal("2", fixture.WarningProfiles.Single().ConnectorId);
            PumpUntil(() => window.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "Saved PSU protection."));
            TestAssert.True(!saveProfile.IsEnabled && !saveProfile.Classes.Contains("unsaved-profile"), "Saving should stop the cue.");
            enabled.IsChecked = false;
            TestAssert.True(saveProfile.IsEnabled && saveProfile.Classes.Contains("unsaved-profile"), "Changing Enabled should start the cue.");
            enabled.IsChecked = true;
            TestAssert.True(!saveProfile.IsEnabled && !saveProfile.Classes.Contains("unsaved-profile"), "Reverting the edit should stop the cue.");
            TestAssert.True(connector.Items.Contains("All connectors"), "Custom MSI profiles should offer both connectors.");
            connector.SelectedItem = "All connectors";
            Click("Save profile configuration");
            PumpUntil(() => fixture.WarningProfiles.Single().ConnectorId is null && !saveProfile.IsEnabled);
            TestAssert.Equal("All connectors", connector.SelectedItem as string);
            Capture(window, screenshots, "warning-profiles.png");

            window.Width = 720;
            Dispatcher.UIThread.RunJobs();
            TestAssert.True(profilePanel.HeaderActions is null && profileActions.IsEffectivelyVisible,
                "Profile controls should wrap below the header at narrow widths.");
            window.Width = 1280;
            Dispatcher.UIThread.RunJobs();

            warningTabs.SelectedIndex = 2;
            Dispatcher.UIThread.RunJobs();
            TestAssert.True(window.GetVisualDescendants().OfType<RTXLens.App.Controls.SectionPanel>()
                .Any(panel => Equals(panel.Header, "Notification delivery")), "The notification panel should open in the side tabs.");
            TestAssert.True(!window.GetVisualDescendants().OfType<Button>()
                .Any(button => AutomationProperties.GetName(button) == "Save profile configuration" && button.IsEffectivelyVisible),
                "Shared notification settings use the global Apply button.");
            TestAssert.True(!window.GetVisualDescendants().OfType<TextBlock>()
                .Any(text => text.Text == "Changes are applied live to the service and all consumers."), "Remove the default configuration banner.");

            var sounds = window.GetVisualDescendants().OfType<ComboBox>().Single(input => AutomationProperties.GetName(input) == "Warning sound");
            TestAssert.Equal("Warning1", sounds.SelectedItem as string);
            TestAssert.True(new[] { "Warning1", "Warning2", "Warning3", "Warning4" }.SequenceEqual(sounds.Items.Cast<string>()), "All bundled sounds should be selectable.");
            var volume = window.GetVisualDescendants().OfType<Slider>().Single(input => AutomationProperties.GetName(input) == "Warning sound volume");
            TestAssert.True(sounds.Bounds.Width is > 0 and <= 300 && volume.Bounds.Width is > 0 and <= 300,
                "The sound picker and volume slider should share a compact row.");
            TestAssert.True(store.Load().LoopWarningSound, "Live warning sounds loop by default.");
            SetToggle("Loop sound while a warning is active", false);
            PumpUntil(() => !store.Load().LoopWarningSound);
            sounds.SelectedItem = "Warning4";
            PumpUntil(() => store.Load().WarningSound == "Warning4");
            SetToggle("Show popups on this PC", false);
            PumpUntil(() => !store.Load().WarningNotifications);
            TestAssert.True(store.Load().PlayWarningSound, "The sound can remain enabled when popups are muted.");
            SetToggle("Show popups on this PC", true);
            PumpUntil(() => store.Load().WarningNotifications);
            ChangeSharedNotificationSettings();
            Click("Apply");
            PumpUntil(ApplyAlertVisible);
            shell.Configuration.Receive(fixture.LastConfiguration!);
            Dispatcher.UIThread.RunJobs();
            TestAssert.True(ApplyAlertVisible(), "A background configuration snapshot should preserve the apply confirmation.");
            TestAssert.Equal("Notifications", (string)((TabItem)warningTabs.SelectedItem!).Header!);
            var confirmation = window.GetVisualDescendants().OfType<ContentControl>().Single(IsApplyAlert);
            var tabStrip = tabs.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "TabStripFrame");
            TestAssert.Equal(tabStrip.TranslatePoint(new Point(tabStrip.Bounds.Width, 0), window)!.Value.X,
                confirmation.TranslatePoint(new Point(confirmation.Bounds.Width, 0), window)!.Value.X);
            Capture(window, screenshots, "warning-notifications.png");
            Click("Dismiss alert");
            PumpUntil(() => !ApplyAlertVisible());

            ChangeSharedNotificationSettings();
            Click("Apply");
            PumpUntil(ApplyAlertVisible);
            using (var expiry = new CancellationTokenSource(TimeSpan.FromSeconds(6)))
            {
                Dispatcher.UIThread.MainLoop(expiry.Token);
            }

            TestAssert.True(!ApplyAlertVisible(), "The apply confirmation should expire automatically.");

            OpenTab("Source selections");
            TestAssert.True(!window.GetVisualDescendants().OfType<RTXLens.App.Controls.EditableList>().Any(),
                "Source selections should open without priority lists when the service has no connector profiles.");
            Click("How source selections work");
            var sourcesGuide = window.OwnedWindows.Single();
            TestAssert.True(sourcesGuide.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text?.Contains("WireView Pro II first") == true),
                "The source guide should explain how to use different sources for each metric.");
            Click("Close", sourcesGuide);

            OpenTab("GPU chart profiles");
            var chartProfilePanel = window.GetVisualDescendants().OfType<RTXLens.App.Controls.SectionPanel>()
                .Single(panel => Equals(panel.Header, "GPU chart profiles"));
            var chartProfileActions = (StackPanel)chartProfilePanel.HeaderActions!;
            TestAssert.True(chartProfileActions.Children.OfType<ComboBox>()
                .Any(input => AutomationProperties.GetName(input) == "GPU chart profile"), "The chart profile selector belongs in the header.");
            TestAssert.True(chartProfileActions.Children.OfType<Button>().Select(AutomationProperties.GetName)
                .SequenceEqual(["Add GPU chart profile", "Delete GPU chart profile", "Use selected profile"]),
                "Profile actions belong in the header.");
            TestAssert.True(!window.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text?.StartsWith("Active chart profile:") == true),
                "The selector should show the profile without a separate active-profile notice.");
            Click("Save configuration");
            PumpUntil(() => fixture.ChartRequest is not null);
            TestAssert.Equal("auto", fixture.ChartRequest!.ProfileId);
            TestAssert.Equal(10d, fixture.ChartRequest.Settings!.CurrentCeiling);
            TestAssert.True(!fixture.ChartRequest.Save, "Applying for the session should not create a persistent profile.");
            PumpUntil(() => window.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "Applied for this service session."));
            NameProfile("Add GPU chart profile", "My chart");
            PumpUntil(() => fixture.CustomChart is not null);
            var customId = fixture.CustomChart!.Id;
            PumpUntil(() => window.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "Created My chart."));
            var current = window.GetVisualDescendants().OfType<NumericUpDown>()
                .Single(input => AutomationProperties.GetName(input) == "Current chart maximum per pin (A)");
            current.Value = 8;
            Click("Save configuration");
            PumpUntil(() => fixture.CustomChart?.CurrentCeiling == 8);
            TestAssert.Equal(customId, fixture.CustomChart!.Id);
            PumpUntil(() => window.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "Saved My chart."));
            Capture(window, screenshots, "gpu-chart-profiles.png");

            fixture.LegacyChartEndpoints = true;
            current.Value = 9;
            Click("Save configuration");
            PumpUntil(() => fixture.ChartRequest is { Save: false, Settings.CurrentCeiling: 9 });
            PumpUntil(() => window.GetVisualDescendants().OfType<ContentControl>().Any(alert => alert.Classes.Contains("warning")
                && alert.Content is string message && message.StartsWith("Applied for this session.", StringComparison.Ordinal)));
            TestAssert.Equal(8d, fixture.CustomChart!.CurrentCeiling);
            fixture.LegacyChartEndpoints = false;

            Click("Delete GPU chart profile");
            var deletePrompt = window.OwnedWindows.Single();
            var cancel = deletePrompt.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Cancel");
            var cancelIcon = cancel.GetVisualDescendants().OfType<Image>().Single();
            TestAssert.Equal(DesktopControls.Icon("cancel-action"), cancelIcon.Source!);
            Click("Delete", deletePrompt);
            PumpUntil(() => fixture.CustomChart is null);
            PumpUntil(() => window.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "Deleted My chart."));

            bool ApplyAlertVisible() => window.GetVisualDescendants().OfType<ContentControl>().Any(IsApplyAlert);

            static bool IsApplyAlert(ContentControl alert) => alert.Classes.Contains("success") && alert is { IsEffectivelyVisible: true, Content: "Your configuration has been applied." };

            void ChangeSharedNotificationSettings()
            {
                var notifications = window.GetVisualDescendants().OfType<ToggleSwitch>()
                    .Single(input => AutomationProperties.GetName(input) == "Send warning notifications to connected devices");
                notifications.SetCurrentValue(ToggleSwitch.IsCheckedProperty, notifications.IsChecked != true);
                Dispatcher.UIThread.RunJobs();
            }

            void NameProfile(string action, string name)
            {
                Click(action);
                var prompt = window.OwnedWindows.Single();
                var input = prompt.GetVisualDescendants().OfType<TextBox>().Single();
                Capture(prompt, screenshots, "profile-name.png");
                input.Text = name;
                Dispatcher.UIThread.RunJobs();
                Click("Create profile", prompt);
            }

            void SetToggle(string title, bool enabled)
            {
                var toggle = window.GetVisualDescendants().OfType<ToggleSwitch>()
                    .Single(input => AutomationProperties.GetName(input) == title);
                toggle.IsChecked = enabled;
            }

            void OpenTab(string title, TabControl? tabControl = null)
            {
                tabControl ??= window.GetVisualDescendants().OfType<TabControl>().First();
                tabControl.SelectedItem = tabControl.Items.OfType<TabItem>().Single(tab => Equals(tab.Header, title));
                Dispatcher.UIThread.RunJobs();
            }

            void Click(string title, Window? target = null)
            {
                var button = (target ?? window).GetVisualDescendants().OfType<Button>()
                    .Single(item => AutomationProperties.GetName(item) == title);
                TestAssert.True(button.IsEffectivelyEnabled, $"{title} should be enabled.");
                InvokeButton(button);
            }
        }
        finally
        {
            window.Close();
        }
    }

    public static void RepairsLegacyAstralWarningProfile()
    {
        const string pciId = "nvidia-pci/01/00/2b8510de/89e31043";
        var fixture = new SettingsService();
        var original = new DeviceWarningProfile
        {
            Id = Guid.NewGuid().ToString("N"), Name = "Cable guard", PluginId = "asus-astral", DeviceId = "/gpu-nvidia/0",
            Limits = ConnectorWarningLimits.From(SettingsProfile.Rtx5090), ShutdownAfterSeconds = 45
        };
        Add("Automatic GPU", "asus-astral", null);
        Add("Offline PCI card", "asus-astral", pciId + "-offline");
        Add("Other source", "msi-psu", "/gpu-nvidia/0");
        Add("Still reporting", "asus-astral", "/gpu-nvidia/1");
        fixture.WarningProfiles.Add(original);
        fixture.WarningTargets = [new("asus-astral", pciId, "Astral card"), new("asus-astral", "/gpu-nvidia/1", "Other GPU")];

        var directory = Path.Combine(Path.GetTempPath(), $"rtxlens-{Guid.NewGuid():N}");
        var preferences = new PreferencesStore(Path.Combine(directory, "preferences.json"));
        var appearance = new AppearanceViewModel(Application.Current!, new AppearanceStore(Path.Combine(directory, "appearance.json")));
        using var shell = new ShellViewModel(preferences, appearance, address => new HttpClient(fixture, false) { BaseAddress = address });
        var window = new Window { Width = 1000, Height = 800, Content = new DeviceWarningProfilesView(shell) };
        window.Show();
        try
        {
            ContentControl? Notice() => window.GetVisualDescendants().OfType<ContentControl>().FirstOrDefault(control =>
                control.IsEffectivelyVisible && control.Classes.Contains("warning") && control.Content is string text && text.StartsWith("Select a GPU again"));
            PumpUntil(() => Notice() is not null);
            TestAssert.True(((string)Notice()!.Content!).StartsWith("Select a GPU again for Cable guard."),
                "Only an unmatched, numbered Astral target needs repair, even when another profile is selected.");
            ComboBox Picker(string name) => window.GetVisualDescendants().OfType<ComboBox>()
                .Single(box => AutomationProperties.GetName(box) == name);
            Picker("Warning profile").SelectedIndex = fixture.WarningProfiles.IndexOf(original);
            Picker("Device").SelectedItem = "Astral card";
            TestAssert.True(Notice() is not null, "An unsaved change must keep the notice visible.");
            var save = window.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Save profile configuration");
            InvokeButton(save);
            PumpUntil(() => Notice() is null);
            TestAssert.Equal(original with { DeviceId = pciId }, fixture.WarningProfiles.Single(profile => profile.Id == original.Id));
        }
        finally
        {
            window.Close();
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
            }
        }

        return;

        void Add(string name, string source, string? deviceId) => fixture.WarningProfiles.Add(original with
            { Id = Guid.NewGuid().ToString("N"), Name = name, PluginId = source, DeviceId = deviceId });
    }

    private static void Wait(Task task)
    {
        PumpUntil(() => task.IsCompleted);
        task.GetAwaiter().GetResult();
    }

    private sealed class SettingsService : HttpMessageHandler
    {
        public WarningProfileTarget[] WarningTargets { get; set; } = [];
        public bool ExtraGpu { get; set; }
        public bool CachedDiscovery { get; private set; }
        public List<DeviceWarningProfile> WarningProfiles { get; } = [];
        public SettingsProfileRequest? ChartRequest { get; private set; }
        public SettingsProfile? CustomChart { get; private set; }
        public bool LegacyChartEndpoints { get; set; }
        public ConfigurationSnapshot? LastConfiguration { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            switch (uri.AbsolutePath)
            {
                case "/plugins/generic-nvidia/devices":
                    CachedDiscovery = uri.Query == "?refresh=false";
                    NvidiaDeviceInfo[] gpus = [new("gpu-1", "GPU One", "legacy-1"), new("gpu-2", "GPU Two", "legacy-2")];
                    return Respond(ExtraGpu ? [..gpus, new NvidiaDeviceInfo("gpu-3", "GPU Three", "legacy-3")] : gpus);
                case "/plugins/asus-astral/devices":
                    return Respond(new[] { new AsusDeviceInfo("gpu-1", "ROG Astral") });
                case "/plugins/msi-psu/devices":
                    return Respond(new[] { new MsiDeviceInfo("psu-1", "MSI MPG Ai1300TS") });
                case "/configuration" when request.Method == HttpMethod.Put:
                    var configuration = (await request.Content!.ReadFromJsonAsync(ClientJsonContext.Default.ServiceConfiguration,
                        cancellationToken))!;
                    var revision = (LastConfiguration?.Revision ?? 1) + 1;
                    LastConfiguration = new ConfigurationSnapshot(revision, configuration, Version: $"test-{revision}");
                    return Respond(LastConfiguration);
                case "/warning-profiles":
                    if (request.Method == HttpMethod.Put)
                    {
                        var profile = (await request.Content!.ReadFromJsonAsync(ClientJsonContext.Default.DeviceWarningProfile, cancellationToken))!;
                        WarningProfiles.RemoveAll(saved => saved.Id == profile.Id);
                        WarningProfiles.Add(profile);
                        return new HttpResponseMessage(HttpStatusCode.NoContent);
                    }

                    var defaults = ConnectorWarningLimits.From(SettingsProfile.Rtx5090);
                    return Respond(new DeviceWarningProfileCatalog([.. WarningProfiles], WarningTargets, defaults, defaults, "5090", new WarningPolicy()));
                case "/settings-profiles":
                    if (request.Method == HttpMethod.Put)
                    {
                        ChartRequest = await request.Content!.ReadFromJsonAsync(ClientJsonContext.Default.SettingsProfileRequest, cancellationToken);
                        if (ChartRequest is { Save: true, Settings: { } settings })
                        {
                            CustomChart = settings with { Id = Guid.NewGuid().ToString("N") };
                        }
                    }

                    return RespondChartCatalog();
                default:
                    if (!LegacyChartEndpoints && CustomChart is { } custom && uri.AbsolutePath == $"/settings-profiles/{custom.Id}")
                    {
                        CustomChart = request.Method == HttpMethod.Delete ? null :
                            await request.Content!.ReadFromJsonAsync(ClientJsonContext.Default.SettingsProfile, cancellationToken);
                        return RespondChartCatalog();
                    }

                    return new HttpResponseMessage(HttpStatusCode.NotFound);
            }
        }

        private HttpResponseMessage RespondChartCatalog()
        {
            SettingsProfile[] profiles = [SettingsProfile.Rtx5090, SettingsProfile.Rtx5080];
            if (CustomChart is { } custom)
            {
                profiles = [.. profiles, custom];
            }

            return Respond(new SettingsProfileCatalog(CustomChart?.Id ?? "auto", CustomChart ?? SettingsProfile.Rtx5090,
                profiles, SettingsProfile.Rtx5090));
        }

        private static HttpResponseMessage Respond<T>(T data) => new(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(data, options: new JsonSerializerOptions(JsonSerializerDefaults.Web))
        };
    }
}

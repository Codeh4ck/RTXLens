using System.Text.Json.Nodes;
using RTXLens.Presentation.Settings;
using RTXLens.Tests.Infrastructure;

namespace RTXLens.UI.Tests.Settings;

internal static class PreferenceTests
{
    public static async Task RunAsync(TestRunner runner)
    {
        runner.Run(RejectsInvalidPreferences);
        await runner.RunAsync(PersistsExitConfirmationChoiceAsync);
        await runner.RunAsync(RemembersHardwareAndComparisonChoicesAsync);
        await runner.RunAsync(PersistsAndRecoversFromCorruptPreferencesAsync);
        await runner.RunAsync(WindowPlacementPreferencesAreIndependentAsync);
    }

    private static async Task RemembersHardwareAndComparisonChoicesAsync()
    {
        var path = Path.Combine(Path.GetTempPath(), $"rtxlens-displays-{Guid.NewGuid():N}.json");
        try
        {
            var store = new PreferencesStore(path);
            var original = store.Load();
            TestAssert.True(original.RememberDevices && original.SynchronizeDevices && original.FollowDesktopDevices,
                "The default settings should keep the desktop and widget together.");
            var device = new DisplayDevice("msi-psu", "address", "hardware", "2");
            var comparison = new PinComparison("asus-astral", "gpu", "hardware", "1");
            await store.SaveAsync(original with
            {
                DisplayDevices = [device], PinComparisons = [comparison], FollowDesktopDevices = false,
                LastTab = "msi-psu", RememberLastTab = true
            });

            var saved = store.Load();
            TestAssert.Equal(device, saved.DisplayDevices!.Single());
            TestAssert.Equal(comparison, saved.PinComparisons!.Single());
            TestAssert.True(saved is { LastTab: "msi-psu", RememberLastTab: true, FollowDesktopDevices: false }, "Startup settings must round trip.");
            TestAssert.Throws<ArgumentException>(() => (saved with { DisplayDevices = [device with { Connector = "3" }] }).Validate());
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static async Task WindowPlacementPreferencesAreIndependentAsync()
    {
        var path = Path.Combine(Path.GetTempPath(), "rtxlens-window-layout-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var store = new PreferencesStore(path);
            var settings = new AppSettingsViewModel(store.Load());
            TestAssert.True(settings is { RememberWindowSize: true, RememberWindowPosition: true },
                "Both remember settings must be enabled by default.");

            settings.SaveWindowPlacement("main", new WindowPlacement(1100, 800, -1300, 50));
            settings.SaveWindowPlacement("release-notes", new WindowPlacement(700, 440, 100, 200));
            settings.RememberWindowPosition = false;
            await store.SaveAsync(settings.Value);

            var reloaded = new AppSettingsViewModel(store.Load());
            TestAssert.True(reloaded is { RememberWindowSize: true, RememberWindowPosition: false }, "Position is independent of the size mode.");
            TestAssert.Equal(new WindowPlacement(1100, 800, -1300, 50), reloaded.Value.WindowPlacements!["main"]);
            TestAssert.Equal(new WindowPlacement(700, 440, 100, 200), reloaded.Value.WindowPlacements!["release-notes"]);
            reloaded.RememberWindowPosition = true;
            reloaded.RememberWindowSize = false;
            TestAssert.True(reloaded.RememberWindowPosition, "Turning size persistence off must preserve position persistence.");
            await store.SaveAsync(reloaded.Value);
            TestAssert.False(store.Load().RememberWindowSize, "An explicit opt-out must survive reloading.");
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static async Task PersistsExitConfirmationChoiceAsync()
    {
        var path = Path.Combine(Path.GetTempPath(), "rtx-exit-test-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var store = new PreferencesStore(path);
            var settings = new AppSettingsViewModel(store.Load());
            TestAssert.True(settings.ConfirmBeforeExit, "New installations must confirm exits.");

            settings.ConfirmBeforeExit = false;
            await store.SaveAsync(settings.Value);
            TestAssert.True(store.Load().SuppressExitConfirmation, "Opting out must survive restarting the app.");

            var reloaded = new AppSettingsViewModel(store.Load()) { ConfirmBeforeExit = true };
            await store.SaveAsync(reloaded.Value);
            TestAssert.True(!store.Load().SuppressExitConfirmation, "Settings must allow confirmation to be restored.");

            var legacy = JsonNode.Parse(await File.ReadAllTextAsync(path))!.AsObject();
            legacy.Remove("suppressExitConfirmation");
            await File.WriteAllTextAsync(path, legacy.ToJsonString());
            TestAssert.True(new AppSettingsViewModel(store.Load()).ConfirmBeforeExit, "Existing installations must confirm exits after upgrading.");
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void RejectsInvalidPreferences()
    {
        TestAssert.Throws<ArgumentException>(() => (new AppPreferences { AccentColor = null! }).Validate());
        TestAssert.Throws<ArgumentException>(() => (new AppPreferences { StartupTabId = null }).Validate());
        TestAssert.Throws<ArgumentException>(() => (new AppPreferences { ServiceAddress = "file:///C:/Windows/" }).Validate());
        TestAssert.Throws<ArgumentException>(() => (new AppPreferences { ServiceAddress = "http://user:secret@localhost/" }).Validate());
        TestAssert.Throws<ArgumentException>(() => (new AppPreferences { TextScale = double.NaN }).Validate());
        TestAssert.Throws<ArgumentException>(() => (new AppPreferences { WireViewPsuConnector = 0 }).Validate());
        TestAssert.Throws<ArgumentException>(() => (new AppPreferences { AsusPsuConnector = 3 }).Validate());
    }

    private static async Task PersistsAndRecoversFromCorruptPreferencesAsync()
    {
        var path = Path.Combine(Path.GetTempPath(), "rtx-ui-test-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var store = new PreferencesStore(path);
            TestAssert.True(store.Load().ShowFpsCounter, "Fresh preferences should enable the FPS counter.");
            var value = new AppPreferences { Theme = AppTheme.Light, StartMinimized = true, ShowWireViewPsuCurrent = true,
                WireViewPsuConnector = 2, ShowAsusPsuCurrent = true, AsusPsuConnector = 1, ShowInternalClocksOnGpuStatusPanels = true, ShowFpsCounter = false };
            await store.SaveAsync(value);
            TestAssert.Equal(value, store.Load());

            var legacy = JsonNode.Parse(await File.ReadAllTextAsync(path))!.AsObject();
            legacy.Remove("showFpsCounter");
            await File.WriteAllTextAsync(path, legacy.ToJsonString());
            TestAssert.True(store.Load().ShowFpsCounter, "Preferences from earlier versions should enable the FPS counter.");

            await File.WriteAllTextAsync(path, "null");
            TestAssert.Equal(new AppPreferences(), store.Load());
            TestAssert.True(store.LastError is not null, "Null preferences must be reported.");

            await File.WriteAllTextAsync(path, "{broken");
            TestAssert.Equal(new AppPreferences(), store.Load());
            TestAssert.True(store.LastError is not null, "Corrupt preferences must be reported.");
        }
        finally { File.Delete(path); }
    }
}

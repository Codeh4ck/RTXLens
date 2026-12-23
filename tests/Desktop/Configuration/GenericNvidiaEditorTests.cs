using RTXLens.Plugins.GenericNvidia.Contracts.Configuration;
using RTXLens.Plugins.GenericNvidia.Contracts.Devices;
using RTXLens.Presentation.Configuration;
using RTXLens.Tests.Infrastructure;

namespace RTXLens.UI.Tests.Configuration;

internal static class GenericNvidiaEditorTests
{
    public static void Run(TestRunner runner)
    {
        runner.Run(RefreshPreservesSelectionWithoutEditingTheDraft);
        runner.Run(PreservesAdditionalGpusWhenDisconnected);
        runner.Run(DisabledWarningsAndTransientNumberInputRemainSafe);
        runner.Run(TemperatureProfilesSurviveReorderingAndDisconnection);
    }

    private static void PreservesAdditionalGpusWhenDisconnected()
    {
        var options = new GenericNvidiaOptions("pci-a") { PollingMode = GpuPollingMode.Multiple, AdditionalDeviceIds = ["pci-b"] };
        var editor = new GenericNvidiaSettingsEditorViewModel(options);
        editor.SetDevices([new("pci-a", "RTX 5090", "0")]);
        TestAssert.True(editor.Matches(options), "Temporary disappearance must not edit the polling selection.");
        TestAssert.Equal("pci-b", editor.Build().AdditionalDeviceIds.Single());
        editor.SetDevices([new("pci-b", "RTX 5090", "0"), new("pci-a", "RTX 5090", "1")]);
        var second = editor.AdditionalGpus.Single(gpu => gpu.Included);
        TestAssert.Equal("pci-b", second.Id);
        second.Included = false;
        TestAssert.False(editor.Matches(options), "Changing the selection must mark the editor dirty.");
        TestAssert.Equal(0, editor.Build().AdditionalDeviceIds.Length);
        editor.PollingModeIndex = (int)GpuPollingMode.All;
        TestAssert.Equal(GpuPollingMode.All, editor.Build().PollingMode);
    }

    private static void RefreshPreservesSelectionWithoutEditingTheDraft()
    {
        var options = new GenericNvidiaOptions { DeviceId = "/gpu-nvidia/0" };
        var editor = new GenericNvidiaSettingsEditorViewModel(options);
        var edits = 0;
        editor.Edited += () => edits++;
        editor.SetDevices([new NvidiaDeviceInfo("pci-stable", "RTX 5090", "/gpu-nvidia/0")]);
        editor.SelectedDevice = null;
        TestAssert.Equal("pci-stable", editor.SelectedDevice.Id);
        TestAssert.Equal(0, edits);
        TestAssert.True(editor.Matches(options), "Resolving a legacy device name must not dirty a draft.");
        TestAssert.Equal("pci-stable", editor.Build().DeviceId);
    }

    private static void TemperatureProfilesSurviveReorderingAndDisconnection()
    {
        var options = new GenericNvidiaOptions();
        var editor = new GenericNvidiaSettingsEditorViewModel(options);
        editor.SetDevices([new("gpu-1", "5090", "0"), new("gpu-2", "5090", "1")]);
        var second = editor.TemperaturesFor("gpu-2");
        second.Custom = true;
        second.CoreTemperatureWarningC = 76;
        second.MemoryWarningEnabled = false;
        second.CustomNotifications = true;
        second.Policy.NotifyOnStart = false;
        TestAssert.False(editor.Matches(options), "Changing one GPU should dirty the draft.");
        var saved = editor.Build();
        TestAssert.Equal(81d, saved.CoreTemperatureWarningC);
        TestAssert.True(saved.TemperatureOverrides["gpu-2"] is { CoreC: 76, MemoryC: null, Notifications.NotifyOnStart: false },
            "Only the selected GPU should have custom settings.");
        var reload = new GenericNvidiaSettingsEditorViewModel(saved);
        reload.SetDevices([new("gpu-1", "5090", "0")]);
        TestAssert.Equal(2, reload.TemperatureTargets.Length);
        reload.SetDevices([new("gpu-2", "5090", "1"), new("gpu-1", "5090", "0")]);
        TestAssert.True(reload.Matches(saved), "Discovery order should not change temperature settings.");
        reload.TemperaturesFor("gpu-2").Custom = false;
        TestAssert.True(reload.Matches(options), "Turning off the override restores shared settings.");
    }

    private static void DisabledWarningsAndTransientNumberInputRemainSafe()
    {
        var options = new GenericNvidiaOptions { CoreTemperatureWarningC = null };
        var editor = new GenericNvidiaSettingsEditorViewModel(options);
        TestAssert.True(editor.Build().CoreTemperatureWarningC is null, "A disabled threshold must round-trip.");
        editor.MemoryTemperatureWarningC = double.NaN;
        TestAssert.False(editor.Matches(options), "Blank NumberBox input must be a dirty draft, not an exception during live refresh.");
        TestAssert.Throws<ArgumentException>(() => editor.Build());
    }
}

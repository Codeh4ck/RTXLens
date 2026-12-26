using RTXLens.Plugins.Asus.Contracts.Warnings;
using System.Text.Json;
using RTXLens.Client.Serialization;
using RTXLens.App.ViewModels.Shell;
using RTXLens.Contracts.Mobile;
using RTXLens.Contracts.Alerts;
using RTXLens.Contracts.Configuration;
using RTXLens.Contracts.Discovery;
using RTXLens.Contracts.Enums;
using RTXLens.Contracts.Health;
using RTXLens.Contracts.Monitoring;
using RTXLens.Contracts.Sensors;
using RTXLens.Debugging;
using RTXLens.Debugging.Api;
using RTXLens.Debugging.Models;
using RTXLens.Debugging.ViewModels;
using RTXLens.Plugins.Msi.Contracts.Configuration;
using RTXLens.Plugins.WireView.Contracts.Input;
using RTXLens.Presentation.Notifications;
using RTXLens.Presentation.Settings;
using RTXLens.Presentation.Telemetry;
using RTXLens.Tests.Infrastructure;

namespace RTXLens.UI.Tests.Debugging;

internal static class DebugSessionTests
{
    public static async Task RunAsync(TestRunner runner)
    {
        runner.Run(StartsDisabledAndBuildsAllPluginsWithoutAService);
        await runner.RunAsync(SimulationAlertsFollowTheSelectedServiceAsync);
        runner.Run(SimulatesMultipleGpusThroughTheHardwareReader);
        runner.Run(SwitchingDevicesDoesNotChangeThePrimaryOrMixReadings);
        await runner.RunAsync(ReplaysLiveConnectionsIndependentlyOfSimulationEditsAsync);
        await runner.RunAsync(SimulatesIndependentWireViewsOnLiveAndVirtualCardsAsync);
        await runner.RunAsync(CombinesLiveAndVirtualGpusWithoutMixingReadingsAsync);
        runner.Run(EditsEveryMetricWithoutLosingItsIdentity);
        runner.Run(OverridesOnlySelectedMetricsAndPreservesTheLiveFrame);
        runner.Run(MultiGpuOverridesFollowOnlyTheInstalledAstral);
        runner.Run(SimulationKeepsLiveHeadroomUntilPinsAreOverridden);
        runner.Run(DoesNotRefreshLiveTimestampsOnSimulationTicks);
        runner.Run(SimulatesPluginInstallationEnablementAndRecovery);
        runner.Run(SupportsMissingStaleAndResetMetrics);
        runner.Run(DerivesTotalsAndAllowsIndependentOverrides);
        runner.Run(UsesProductionAlertDurationsAndPerPinRecovery);
        runner.Run(OtherPluginEditsDoNotResetAsusTimers);
        runner.Run(TriggersGroupedNotificationsAndDeduplicatesServerEvents);
        runner.Run(RejectsInvalidValuesAndKeepsFiniteReadings);
        runner.Run(ResetAllDiscardsLocalConfigurationAndOverrides);
        runner.Run(ResolvesSelectionsAgainstTheEffectiveReadings);
        await runner.RunAsync(ConfigurationAndDeviceCommandsRemainLocalAsync);
        await runner.RunAsync(WireViewSettingsAreEditableOnlyForTheCurrentSimulatedDeviceAsync);
    }

    private static async Task SimulationAlertsFollowTheSelectedServiceAsync()
    {
        var warning = new WarningNotification("test", "Low pin voltage", "P1: 10.6 V");
        var calls = new List<bool>();
        var response = new MobileAccessResponse(true, SimulationPushQueued: true);

        TestAssert.Equal("Mobile push queued.", await Publish("localhost", ServiceEndpoint.LivePort));
        response = new(true, SimulationPushQueued: false);
        TestAssert.True((await Publish("127.0.0.1", ServiceEndpoint.DebugPort)).Contains("In-app alert only"), "Push was not queued.");
        response = new(false, Error: "Simulation warnings require the Debug mobile listener.");
        TestAssert.True((await Publish("localhost", ServiceEndpoint.LivePort)).Contains("Update the installed"), "Old services require an update.");
        await Publish("workstation", ServiceEndpoint.LivePort);
        await Publish("localhost", 8000);
        TestAssert.True(calls.SequenceEqual([false, true, false]), "Only the selected local service should receive each alert.");
        return;

        Task<MobileAccessResponse> Send(bool debug, MobileAccessRequest request, CancellationToken token)
        {
            calls.Add(debug);
            TestAssert.Equal(MobileAccessOperation.PublishSimulationWarning, request.Operation);
            TestAssert.Equal(new MobileSimulationWarning(warning.Title, warning.Message), request.SimulationWarning);
            return Task.FromResult(response);
        }

        Task<string> Publish(string host, int port) =>
            ShellViewModel.SendMobileSimulationWarningAsync(new Uri($"http://{host}:{port}/"), warning, Send, CancellationToken.None);
    }

    private static async Task ReplaysLiveConnectionsIndependentlyOfSimulationEditsAsync()
    {
        var now = DateTimeOffset.UtcNow;
        var session = Live(now);
        session.Workstation.Enabled = true;
        var live = new SensorSnapshot(1, 1, now, [
            new(new("generic-nvidia", "gpu", SensorComponent.GpuBoard, SensorMetric.Power), SensorUnit.Watts, 32, now),
            new(new("msi-psu", "psu", SensorComponent.PsuConnector, SensorMetric.Current, ConnectorId: "1"), SensorUnit.Amperes, 0, now),
            new(new("msi-psu", "psu", SensorComponent.PsuConnector, SensorMetric.Current, ConnectorId: "2"), SensorUnit.Amperes, 3, now)
        ], [new("generic-nvidia", PluginState.Ready, now, "5090"), new("msi-psu", PluginState.Ready, now, null)], []);
        session.ReceiveSnapshot(live);

        var machine = Guid.NewGuid();
        var inventory = new HardwareInventory(machine, "Local", [
            new("generic-nvidia", "gpu", "5090", "uuid", []),
            new("msi-psu", "psu", "MSI", "serial", []) { Connectors = ["1", "2"] }
        ], []);
        var settings = new HardwareAssociations(machine, 6, [
            new(new("msi-psu", "serial", "1"), null, "Unused", now),
            new(new("msi-psu", "serial", "2"), "uuid", "Automatic", now)
        ], [new("uuid", "My Astral")]);

        var api = new DebugMonitoringApi(session, TimeProvider.System, new(inventory, settings, []), live);
        var overview = await api.GetAssociationsAsync(CancellationToken.None);
        TestAssert.Equal("My Astral", overview.GpuName(overview.Inventory.Devices.Single(item => item.DeviceId == "gpu")));
        TestAssert.Equal("Unused", overview.Settings.Links[0].Method);
        TestAssert.Equal("gpu", overview.Resolve("msi-psu", "psu", "2")?.DeviceId);
        var inferred = new DebugMonitoringApi(session, TimeProvider.System, new(inventory, HardwareAssociations.Empty(machine), []), live);
        TestAssert.Equal("gpu", (await inferred.GetAssociationsAsync(CancellationToken.None)).Resolve("msi-psu", "psu", "2")?.DeviceId);

        var snapshot = api.ProbeSnapshot(overview.Inventory, "gpu", 1, 140, now);
        var currents = snapshot.AllSensors().Where(item => item.Identity.PluginId == "msi-psu").ToArray();
        TestAssert.Equal(0d, currents.Single(item => item.Identity.ConnectorId == "1").Value);
        TestAssert.True(currents.Single(item => item.Identity.ConnectorId == "2").Value > 9, "Connector 2 should track the live card in replay.");

        var saved = await api.SaveAssociationsAsync(overview.Settings with { Links = [], Names = [] }, CancellationToken.None);
        TestAssert.Equal(0, saved.Settings.Links.Length);
        TestAssert.Equal("uuid", settings.Links[1].GpuId);
        TestAssert.Equal(6L, settings.Revision);
        TestAssert.True(api.ProbeSnapshot(saved.Inventory, "gpu", 1, 140, now).AllSensors()
            .Any(item => item.Identity.ConnectorId == "2" && item.Value > 9), "Edits must not rewire the test.");
    }

    private static async Task SimulatesIndependentWireViewsOnLiveAndVirtualCardsAsync()
    {
        const string wire = "wireview-pro2";
        var now = DateTimeOffset.UtcNow;
        var session = Live(now);
        var workstation = session.Workstation;
        workstation.Enabled = true;
        var api = new DebugMonitoringApi(session, TimeProvider.System);
        var first = workstation.Cards[0];
        var generic = workstation.Cards[2];
        var installed = workstation.LiveWireView!.Editor;
        var astralMeter = first.WireView.Editor;
        var genericMeter = generic.WireView.Editor;
        TestAssert.False(session.Compose(now).Snapshot.AllSensors().Any(item => item.Identity.PluginId == wire), "Meters start disabled.");

        installed.Enabled = astralMeter.Enabled = genericMeter.Enabled = true;
        var targets = session.WorkstationCatalog!.Targets.Where(target => target.PluginId == wire).ToArray();
        TestAssert.Equal(3, targets.Select(target => target.DeviceId).Distinct().Count());
        var profile = new DeviceWarningProfile { Id = "wire", Name = "WireView", PluginId = wire,
            Limits = ConnectorWarningLimits.From(SettingsProfile.Rtx5090) with { OvercurrentMilliseconds = 500 } };
        await api.SaveDeviceWarningProfileAsync(profile, CancellationToken.None);
        var current = Pin(genericMeter, SensorMetric.Current, 1);
        Set(current, 11);
        Set(genericMeter.Metrics.Single(item => item.Definition is { Component: SensorComponent.MonitorBoard, Metric: SensorMetric.Temperature, Channel: 1 }), 72);
        Set(astralMeter.Metrics.Single(item => item.Definition.Metric == SensorMetric.FaultStatus), 8);
        Set(installed.Metrics.Single(item => item.Definition.Metric == SensorMetric.FaultLog), 32);
        session.Compose(now);
        var frame = session.Compose(now.AddSeconds(1));
        var snapshot = frame.Snapshot;
        TestAssert.Equal(3, snapshot.PinWarningLimits!.Count(item => item.PluginId == wire));
        TestAssert.Equal(5d, Read(installed, SensorMetric.Current, 1));
        TestAssert.Equal(first.Pins[0].Amps, Read(astralMeter, SensorMetric.Current, 1));
        TestAssert.Equal(11d, Read(genericMeter, SensorMetric.Current, 1));
        TestAssert.Equal(132d, Read(genericMeter, SensorMetric.Power, 1));
        TestAssert.Equal(72d, Read(genericMeter, SensorMetric.Temperature, 1));
        TestAssert.Equal(40d, Read(astralMeter, SensorMetric.Temperature, 1));
        TestAssert.Equal(32d, Read(installed, SensorMetric.FaultLog));
        TestAssert.Equal(0d, Read(installed, SensorMetric.FaultStatus));
        TestAssert.Equal(astralMeter.DeviceId, snapshot.Warnings!.States.Single(item => item is { PluginId: wire, ProfileId: null }).DeviceId);
        TestAssert.True(snapshot.Warnings.States.Any(item => item.ProfileId == profile.Id && item.DeviceId == genericMeter.DeviceId),
            "An attached meter should trigger its own warning profile.");

        var dashboard = new DashboardViewModel { FindWireViewGpu = workstation.FindWireViewGpu };
        dashboard.SetCatalog(frame.Catalog);
        dashboard.SetConfiguration(frame.Configuration);
        dashboard.Apply(snapshot, new(), snapshot.Timestamp);
        var panel = dashboard.ReportingPanels.Single(item => item.IsWireView);
        dashboard.SelectDevice(panel, genericMeter.DeviceId);
        TestAssert.Equal(11d, panel.Pins[0].Current);
        TestAssert.Equal(generic.Device.Id, dashboard.GpuStatus.DeviceText);
        TestAssert.True(first.Primary, "Selecting a meter must not change the primary GPU.");

        await api.SaveDeviceWarningProfileAsync(profile with { DeviceId = installed.DeviceId }, CancellationToken.None);
        workstation.SelectLive();
        var astral = session.Plugins[1];
        astral.ModeIndex = (int)DebugSourceMode.Override;
        Set(Pin(astral, SensorMetric.Current, 1), 7.5);
        snapshot = session.Compose(now.AddMilliseconds(1500)).Snapshot;
        TestAssert.Equal(installed.DeviceId, snapshot.PinWarningLimits!.Single(item => item.PluginId == wire).DeviceId);
        TestAssert.Equal(7.5d, Read(installed, SensorMetric.Current, 1));
        TestAssert.Equal(11d, Read(genericMeter, SensorMetric.Current, 1));

        var config = await api.GetWireViewConfigurationAsync(astralMeter.DeviceId, CancellationToken.None);
        var other = await api.GetWireViewConfigurationAsync(installed.DeviceId, CancellationToken.None);
        TestAssert.Throws<InvalidOperationException>(() => session.ApplySimulatedWireViewConfiguration(installed.DeviceId, config));
        var saved = await api.ApplyWireViewConfigurationAsync(astralMeter.DeviceId, config with { FriendlyName = "First meter" }, CancellationToken.None);
        TestAssert.Equal(other, await api.GetWireViewConfigurationAsync(installed.DeviceId, CancellationToken.None));
        await api.ClearWireViewFaultsAsync(installed.DeviceId, new ClearFaultsRequest { FaultLogMask = 32 }, CancellationToken.None);

        workstation.Reorder();
        workstation.Select(generic);
        TestAssert.Equal(saved, await api.GetWireViewConfigurationAsync(astralMeter.DeviceId, CancellationToken.None));
        snapshot = session.Compose(now.AddSeconds(2)).Snapshot;
        TestAssert.Equal(11d, Read(genericMeter, SensorMetric.Current, 1));
        TestAssert.Equal(7.5d, Read(installed, SensorMetric.Current, 1));
        TestAssert.Equal(0d, Read(installed, SensorMetric.FaultLog));
        TestAssert.Equal(8d, Read(astralMeter, SensorMetric.FaultStatus));
        generic.Connected = false;
        TestAssert.False(session.WorkstationCatalog!.Targets.Any(target => target.DeviceId == genericMeter.DeviceId), "Disconnected meters leave the picker.");
        generic.Connected = true;
        current.Reset();
        snapshot = session.Compose(now.AddSeconds(3)).Snapshot;
        TestAssert.Equal(generic.Pins[0].Amps, Read(genericMeter, SensorMetric.Current, 1));
        TestAssert.Equal(8d, Read(astralMeter, SensorMetric.FaultStatus));
        workstation.Remove(first);
        installed.Enabled = genericMeter.Enabled = false;
        TestAssert.False(session.Compose(now.AddSeconds(4)).Catalog.Plugins.Any(item => item.Id == wire), "The last meter should remove the virtual plugin.");
        var standalone = session.Plugins.Single(item => item.Id == wire);
        standalone.ModeIndex = (int)DebugSourceMode.Simulated;
        snapshot = session.Compose(now.AddSeconds(5)).Snapshot;
        TestAssert.False(snapshot.PinWarningLimits!.Any(item => item.PluginId == wire && item.DeviceId == standalone.DeviceId), "A detached meter's profile must not transfer to the standalone meter.");
        session.ResetAll();
        TestAssert.False(workstation.Cards.Any(card => card.WireView.Editor.Enabled), "Reset clears meter attachments.");
        return;

        double? Read(DebugPluginViewModel meter, SensorMetric metric, int? pin = null) =>
            snapshot.AllSensors().Single(item => item.Identity.PluginId == wire && item.Identity.DeviceId == meter.DeviceId
                && item.Identity.Component == (metric == SensorMetric.Temperature || pin is null ? SensorComponent.MonitorBoard : SensorComponent.GpuPin)
                && item.Identity.Metric == metric && item.Identity.Channel == pin).Value;

        static void Set(DebugMetricViewModel metric, double value)
        {
            metric.ModeIndex = (int)DebugMetricMode.Fixed;
            metric.Value = value;
        }
    }

    private static void SwitchingDevicesDoesNotChangeThePrimaryOrMixReadings()
    {
        var session = new DebugSession { Enabled = true };
        var workstation = session.Workstation;
        workstation.Enabled = true;
        var first = workstation.Cards[0];
        var second = workstation.Cards[1];
        second.Pins[0].Amps = 8.25;
        var now = DateTimeOffset.UtcNow;
        var frame = session.Compose(now);
        var dashboard = new DashboardViewModel();
        dashboard.SetCatalog(frame.Catalog);
        dashboard.SetConfiguration(frame.Configuration);
        dashboard.Apply(frame.Snapshot, new(), now);
        var astral = dashboard.Panels.Single(panel => panel.IsAsus);
        var nvidia = dashboard.Panels.Single(panel => panel.IsNvidia);
        TestAssert.Equal(2, astral.DeviceIds.Length);
        TestAssert.Equal(3, nvidia.DeviceIds.Length);
        dashboard.SelectDevice(astral, second.Device.Id);
        TestAssert.Equal<double?>(8.25, astral.Pins[0].Current);
        TestAssert.Equal(second.Device.Id, dashboard.GpuStatus.DeviceText);
        TestAssert.Equal(first.Device.Id, nvidia.DisplayedDeviceId);
        TestAssert.True(first.Primary, "Viewing a different card must not change the primary.");
        workstation.Reorder();
        dashboard.Apply(session.Compose(now).Snapshot, new(), now, detailPanelId: astral.Id);
        TestAssert.Equal(second.Device.Id, astral.DisplayedDeviceId);
        second.Connected = false;
        dashboard.Apply(session.Compose(now).Snapshot, new(), now, detailPanelId: astral.Id);
        TestAssert.Equal(first.Device.Id, astral.DisplayedDeviceId);
        TestAssert.Equal(1, astral.DeviceIds.Length);
    }

    private static void SimulatesMultipleGpusThroughTheHardwareReader()
    {
        var session = new DebugSession { Enabled = true };
        var workstation = session.Workstation;
        workstation.Enabled = true;
        var now = DateTimeOffset.UtcNow;
        var first = workstation.Cards[0];
        var second = workstation.Cards[1];
        var generic = workstation.Cards[2];
        var frame = session.Compose(now);
        TestAssert.Equal(3, workstation.Telemetry.Select(gpu => gpu.HardwareId).Distinct().Count());
        TestAssert.Equal(2, workstation.Telemetry.Count(gpu => gpu.Pins is not null));
        TestAssert.True(frame.Snapshot.Sensors.All(sensor => sensor.Identity.DeviceId == first.Device.Id), "The dashboard must be scoped to the primary.");
        var power = frame.Snapshot.Selections.Single(selection => selection.Name == ConnectorProfiles.SelectionName(SensorMetric.Power));
        TestAssert.True(frame.Snapshot.Sensors.Any(sensor => sensor.Identity.PluginId == "asus-astral" && sensor.Identity.Key == power.SensorKey),
            "The primary Astral must supply its own connector power even without a service.");
        second.Pins[0].Amps = 10.1;
        workstation.Select(second);
        workstation.Reorder();
        frame = session.Compose(now);
        var pin = frame.Snapshot.Sensors.Single(sensor => sensor.Identity is { Component: SensorComponent.GpuPin, Metric: SensorMetric.Current, Channel: 1 });
        TestAssert.Equal(second.Device.Id, pin.Identity.DeviceId);
        TestAssert.Equal(10.1, Math.Round(pin.Value!.Value, 1));
        second.PinsAvailable = false;
        session.Compose(now);
        TestAssert.Equal<double?>(second.BoardWatts, workstation.Telemetry.Single(gpu => gpu.Primary).DisplayWatts);
        second.Connected = false;
        TestAssert.Equal(0, session.Compose(now).Snapshot.Sensors.Length);
        second.Connected = true;
        second.Timeout = true;
        session.Compose(now);
        TestAssert.Equal("GPU timed out", workstation.Telemetry.Single(gpu => gpu.Primary).Error);
        second.Timeout = false;
        workstation.ResetDriver(second);
        session.Compose(now);
        TestAssert.Equal(2, workstation.Telemetry.Count(gpu => gpu.Error is null));
        session.Compose(now.AddSeconds(6));
        TestAssert.Equal(3, workstation.Telemetry.Count(gpu => gpu.Error is null));
        workstation.Select(generic);
        frame = session.Compose(now.AddSeconds(7));
        TestAssert.True(frame.Snapshot.Sensors.All(sensor => sensor.Identity.PluginId == "generic-nvidia"), "A generic GPU must not inherit Astral pins.");
        session.Plugins[0].ModeIndex = (int)DebugSourceMode.Simulated;
        var external = session.Compose(now.AddSeconds(8)).Snapshot;
        TestAssert.True(external.Selections.All(item => item.SensorKey is null), "Unassociated meters must not supply a virtual card's power.");
        workstation.Remove(first);
        workstation.Add(true);
        TestAssert.Equal(3, workstation.Cards.Count);
        session.ResetAll();
        TestAssert.False(workstation.Enabled, "Reset must leave multi-GPU simulation off.");
    }

    private static async Task CombinesLiveAndVirtualGpusWithoutMixingReadingsAsync()
    {
        const string astral = "asus-astral";
        var now = DateTimeOffset.UtcNow;
        var session = Live(now);
        var workstation = session.Workstation;
        workstation.Enabled = true;
        var api = new DebugMonitoringApi(session, TimeProvider.System);
        var first = workstation.Cards[0];
        var second = workstation.Cards[1];
        var limits = ConnectorWarningLimits.From(SettingsProfile.Rtx5090) with { OvercurrentAmperes = 9, OvercurrentMilliseconds = 500 };
        var profile = new DeviceWarningProfile { Name = "Astral", Id = "automatic", PluginId = astral, Limits = limits };
        session.SetWarningProfiles(new([profile], [new(astral, "gpu", "Installed")], limits, limits, "5090", new()), null);

        var catalog = await api.GetDeviceWarningProfilesAsync(CancellationToken.None);
        TestAssert.Equal(3, catalog.Targets.Length);
        TestAssert.Equal(3, (await api.GetAsusDevicesAsync(CancellationToken.None)).Length);
        TestAssert.Equal(4, (await api.GetNvidiaDevicesAsync(CancellationToken.None)).Length);
        TestAssert.True(catalog.Targets.Select(item => item.DeviceId).ToHashSet().SetEquals(["gpu", first.Device.Id, second.Device.Id]),
            "Only the installed Astral and the two connected virtual Astrals should be pin targets.");

        var frame = session.Compose(now);
        var gpu = new GpuStatusViewModel();
        gpu.Apply(frame.Snapshot, frame.Configuration, new AppPreferences(), now);
        TestAssert.True(gpu is { HasSecondFan: true, HasVramUsage: true, HasHotspotTemperature: true, HasSystemClock: true, HasCrossbarClock: true }
                        && gpu.CoreVoltageText.Contains("mV") && gpu.CoreClock.Value.Contains("MHz") && gpu.MemoryClock.Value.Contains("MHz"),
            "A virtual primary should provide the full GPU status panel.");
        TestAssert.True(frame.Snapshot.Sensors.Any(item => item.Identity.Component == SensorComponent.GpuPcie)
            && frame.Snapshot.Sensors.Any(item => item.Identity.Component == SensorComponent.GpuPowerLimits), "Include PCIe and power diagnostics.");

        var panel = new HardwarePanelViewModel(frame.Catalog.Plugins.Single(item => item.Id == astral));
        panel.Apply(frame.Snapshot, new AppPreferences(), now);
        TestAssert.True(panel.Pins.All(pin => pin.Headroom.EndsWith(" A", StringComparison.Ordinal)), "All six pins should have headroom.");
        TestAssert.True(frame.Snapshot.PinWarningLimits!.Select(limit => limit.DeviceId).ToHashSet().SetEquals(["gpu", first.Device.Id, second.Device.Id]),
            "Automatic profiles must monitor installed and virtual Astrals together.");

        var pinned = profile with { Id = "secondary", DeviceId = second.Device.Id, Limits = limits with { OvercurrentAmperes = 7 } };
        await api.SaveDeviceWarningProfileAsync(pinned, CancellationToken.None);
        second.Pins[0].Amps = 8;
        session.Compose(now);
        var snapshot = session.Compose(now.AddSeconds(1)).Snapshot;
        TestAssert.True(snapshot.Warnings!.States.Any(state => state.ProfileId == pinned.Id && state.DeviceId == second.Device.Id),
            "An explicit secondary target should trigger while the primary is being displayed.");
        TestAssert.True(snapshot.Sensors.All(item => item.Identity.DeviceId == first.Device.Id), "Secondary pins must stay off the primary dashboard.");
        TestAssert.Equal(9d, snapshot.PinWarningLimits!.Single(limit => limit.DeviceId == first.Device.Id).OvercurrentAmperes);

        workstation.Select(second);
        TestAssert.Equal(7d, session.Compose(now.AddSeconds(2)).Snapshot.PinWarningLimits!.Single(limit => limit.DeviceId == second.Device.Id).OvercurrentAmperes);
        await api.DeleteDeviceWarningProfileAsync(pinned.Id, CancellationToken.None);
        await api.DeleteDeviceWarningProfileAsync(profile.Id, CancellationToken.None);
        TestAssert.Equal(0, session.Compose(now.AddSeconds(2)).Snapshot.PinWarningLimits!.Length);
        await api.SaveDeviceWarningProfileAsync(profile, CancellationToken.None);
        workstation.SelectLive();
        snapshot = session.Compose(now.AddSeconds(3)).Snapshot;
        TestAssert.Equal(9d, snapshot.PinWarningLimits!.Single(limit => limit.DeviceId == "gpu").OvercurrentAmperes);
        TestAssert.True(snapshot.Sensors.Length == 2 && snapshot.Sensors.All(item => item.Identity.DeviceId == "gpu" && item.ObservedAt == now),
            "The live primary must retain its original readings and time.");
        session.ReceiveSnapshot(null);
        TestAssert.Equal(0, session.Compose(now.AddSeconds(4)).Snapshot.Sensors.Length);
        workstation.Enabled = false;
        workstation.Enabled = true;
        TestAssert.Equal(profile, (await api.GetDeviceWarningProfilesAsync(CancellationToken.None)).Profiles.Single());
    }

    private static void StartsDisabledAndBuildsAllPluginsWithoutAService()
    {
        var session = new DebugSession();
        TestAssert.False(session.Enabled, "Debug builds must start with simulation disabled.");
        TestAssert.Throws<InvalidOperationException>(() => session.Compose(DateTimeOffset.UtcNow));
        foreach (var plugin in session.Plugins)
        {
            plugin.ModeIndex = (int)DebugSourceMode.Simulated;
        }

        session.Enabled = true;
        var frame = session.Compose(DateTimeOffset.UtcNow);
        TestAssert.Equal(4, frame.Catalog.Plugins.Length);
        TestAssert.Equal(12, frame.Snapshot.Sensors.Count(reading => reading.Identity.Component == SensorComponent.PsuPin));
        TestAssert.Equal(frame.Snapshot.Sensors.Length, frame.Snapshot.Sensors.Select(reading => reading.Identity.Key).Distinct().Count());
    }

    private static void EditsEveryMetricWithoutLosingItsIdentity()
    {
        var session = Simulated();
        foreach (var plugin in session.Plugins)
        {
            foreach (var metric in plugin.Metrics)
            {
                metric.ModeIndex = (int)DebugMetricMode.Fixed;
                metric.Value = metric.Definition.IsBoolean ? 1 : 17;
                var frame = session.Compose(DateTimeOffset.UtcNow);
                var reading = frame.Snapshot.Sensors.Single(reading => reading.Identity.PluginId == plugin.Id && metric.Definition.Matches(reading.Identity));
                TestAssert.Equal<double?>(metric.Value, reading.Value);
                TestAssert.Equal(metric.Definition.Unit, reading.Unit);
                TestAssert.Equal(plugin.DeviceId, reading.Identity.DeviceId);
            }
        }
    }

    private static void OverridesOnlySelectedMetricsAndPreservesTheLiveFrame()
    {
        var now = DateTimeOffset.UtcNow;
        var session = Live(now);
        var metric = Pin(session.Plugins[1], SensorMetric.Current, 1);
        metric.ModeIndex = (int)DebugMetricMode.Fixed;
        metric.Value = 9.75;
        session.Plugins[1].ModeIndex = (int)DebugSourceMode.Override;
        var frame = session.Compose(now);
        TestAssert.Equal<double?>(9.75, frame.Snapshot.Sensors.Single(reading => reading.Identity.Metric == SensorMetric.Current).Value);
        TestAssert.Equal<double?>(12, frame.Snapshot.Sensors.Single(reading => reading.Identity.Metric == SensorMetric.Voltage).Value);
        session.Plugins[1].ModeIndex = (int)DebugSourceMode.Live;
        frame = session.Compose(now);
        TestAssert.Equal<double?>(5, frame.Snapshot.Sensors.Single(reading => reading.Identity.Metric == SensorMetric.Current).Value);
        session.Enabled = false;
        TestAssert.Throws<InvalidOperationException>(() => session.Compose(now));
    }

    private static void MultiGpuOverridesFollowOnlyTheInstalledAstral()
    {
        var now = DateTimeOffset.UtcNow;
        var session = Live(now);
        var astral = session.Plugins[1];
        var pins = Enumerable.Range(1, 6).Select(pin => new SensorReading(
            new SensorIdentity(astral.Id, "gpu", SensorComponent.GpuPin, SensorMetric.Current, pin), SensorUnit.Amperes, 0.52, now)).ToArray();
        session.ReceiveSnapshot(new SensorSnapshot(1, 1, now, pins, [new PluginHealth(astral.Id, PluginState.Ready, now, null)], []));
        var limits = ConnectorWarningLimits.From(SettingsProfile.Rtx5090) with { OvercurrentAmperes = 9, OvercurrentMilliseconds = 500 };
        var profile = new DeviceWarningProfile { Id = "installed", Name = "Installed", PluginId = astral.Id, DeviceId = "gpu", Limits = limits };
        session.SetWarningProfiles(new([profile], [], limits, limits, "5090", new()), null);
        var workstation = session.Workstation;
        workstation.Enabled = true;
        workstation.SelectLive();
        astral.ModeIndex = (int)DebugSourceMode.Override;
        var p1 = Pin(astral, SensorMetric.Current, 1);
        p1.ModeIndex = (int)DebugMetricMode.Fixed;
        p1.Value = 14.7;

        var frame = session.Compose(now);
        TestAssert.Equal($"{0.52:0.###} A", p1.LiveText);
        TestAssert.Equal($"{14.7:0.###} A", p1.EffectiveValueText);
        var panel = new HardwarePanelViewModel(frame.Catalog.Plugins.Single(item => item.Id == astral.Id));
        panel.Apply(frame.Snapshot, new AppPreferences(), now);
        TestAssert.Equal<double?>(14.7, panel.Pins[0].Current);
        TestAssert.Equal<double?>(0.52, panel.Pins[1].Current);
        TestAssert.Equal($"{-5.7:0.##} A", panel.Pins[0].Headroom);
        TestAssert.True(session.Compose(now.AddSeconds(1)).Snapshot.Warnings!.States.Any(item =>
            item.ProfileId == profile.Id && item.DeviceId == "gpu" && item.TypeId.EndsWith("/monitor-overcurrent", StringComparison.Ordinal)),
            "A fixed live pin must trigger its local warning after the configured delay.");

        workstation.Select(workstation.Cards[0]);
        frame = session.Compose(now.AddSeconds(2));
        TestAssert.True(frame.Snapshot.Sensors.All(item => item.Identity.DeviceId == workstation.Cards[0].Device.Id),
            "An installed GPU override must not change the virtual primary.");
        TestAssert.True(frame.Snapshot.Warnings!.States.Any(item => item.DeviceId == "gpu" && item.ProfileId == profile.Id),
            "Explicit profiles for the installed GPU must still see its effective readings.");
        TestAssert.Equal($"{14.7:0.###} A", p1.EffectiveValueText);
        workstation.SelectLive();
        p1.Reset();
        session.Compose(now.AddSeconds(3));
        TestAssert.Equal(p1.LiveText, p1.EffectiveValueText);
        TestAssert.Equal<double?>(0.52, pins[0].Value);
    }

    private static void SimulationKeepsLiveHeadroomUntilPinsAreOverridden()
    {
        var now = DateTimeOffset.UtcNow;
        var session = Live(now);
        var astral = session.Plugins[1];
        var live = session.Compose(now).Snapshot with { PinWarningLimits = [new(astral.Id, "gpu", 9)] };
        session.ReceiveSnapshot(live);
        var panel = new HardwarePanelViewModel(session.Compose(now).Catalog.Plugins.Single(item => item.Id == astral.Id));

        CheckHeadroom("+4 A");
        var limits = ConnectorWarningLimits.From(SettingsProfile.Rtx5090) with { OvercurrentAmperes = 8 };
        var profile = new DeviceWarningProfile { Id = "astral", Name = "Astral", PluginId = astral.Id, Limits = limits };
        session.SetWarningProfiles(new([profile], [], limits, limits, "5090", new()), null);
        CheckHeadroom("+4 A");
        session.Workstation.Enabled = true;
        session.Workstation.SelectLive();
        CheckHeadroom("+3 A");
        session.Workstation.Enabled = false;
        CheckHeadroom("+4 A");

        astral.ModeIndex = (int)DebugSourceMode.Override;
        CheckHeadroom("+4 A");
        var pin = Pin(astral, SensorMetric.Current, 1);
        pin.ModeIndex = (int)DebugMetricMode.Fixed;
        pin.Value = 7;
        CheckHeadroom("+1 A");
        astral.ModeIndex = (int)DebugSourceMode.Live;
        CheckHeadroom("+4 A");

        session.ReceiveSnapshot(live with { PinWarningLimits = [] });
        panel.Apply(session.Compose(now).Snapshot, new AppPreferences(), now);
        TestAssert.Equal("—", panel.Pins[0].Headroom);
        return;

        void CheckHeadroom(string expected)
        {
            var snapshot = session.Compose(now).Snapshot;
            panel.Apply(snapshot, new AppPreferences(), now);
            TestAssert.Equal(expected, panel.Pins[0].Headroom);
            TestAssert.Equal(1, snapshot.PinWarningLimits!.Count(limit => limit.DeviceId == "gpu"));
        }
    }

    private static void DoesNotRefreshLiveTimestampsOnSimulationTicks()
    {
        var now = DateTimeOffset.UtcNow;
        var session = Live(now);
        session.Plugins[1].ModeIndex = (int)DebugSourceMode.Override;
        var frame = session.Compose(now.AddSeconds(30));
        TestAssert.True(frame.Snapshot.Sensors.All(reading => reading.ObservedAt == now), "Unmodified live readings must retain their original age.");
        var dashboard = new DashboardViewModel();
        dashboard.SetCatalog(frame.Catalog);
        dashboard.SetConfiguration(frame.Configuration);
        dashboard.Apply(frame.Snapshot, new AppPreferences(), now.AddSeconds(30));
        TestAssert.Equal(0, dashboard.ReportingPanels.Count);
    }

    private static void SimulatesPluginInstallationEnablementAndRecovery()
    {
        var session = Simulated();
        var plugin = session.Plugins[2];
        plugin.Installed = false;
        var frame = session.Compose(DateTimeOffset.UtcNow);
        TestAssert.Equal(3, frame.Catalog.Plugins.Length);
        TestAssert.False(frame.Configuration.Configuration.Plugins.ContainsKey(plugin.Id), "Uninstalled plugins must disappear from configuration.");
        plugin.Installed = true;
        plugin.Enabled = false;
        frame = session.Compose(DateTimeOffset.UtcNow);
        TestAssert.Equal(PluginState.Disabled, frame.Snapshot.Plugins.Single(item => item.PluginId == plugin.Id).State);
        TestAssert.False(frame.Snapshot.Sensors.Any(reading => reading.Identity.PluginId == plugin.Id), "Disabled plugins must not publish readings.");
        plugin.Enabled = true;
        plugin.StateIndex = (int)PluginState.NoDevice;
        frame = session.Compose(DateTimeOffset.UtcNow);
        TestAssert.False(frame.Snapshot.Sensors.Any(reading => reading.Identity.PluginId == plugin.Id), "Missing devices must not keep cached readings.");
        plugin.StateIndex = (int)PluginState.Ready;
        TestAssert.Equal(18, session.Compose(DateTimeOffset.UtcNow).Snapshot.Sensors.Count(reading => reading.Identity.PluginId == plugin.Id));
    }

    private static void SupportsMissingStaleAndResetMetrics()
    {
        var session = Simulated();
        var plugin = session.Plugins[2];
        var pin = plugin.Metrics.First(metric => metric.Definition is { Component: SensorComponent.PsuPin, ConnectorId: "2", Channel: 6 });
        pin.ModeIndex = (int)DebugMetricMode.Unavailable;
        var frame = session.Compose(DateTimeOffset.UtcNow);
        TestAssert.Equal<double?>(null, frame.Snapshot.Sensors.Single(reading => pin.Definition.Matches(reading.Identity)).Value);
        pin.ModeIndex = (int)DebugMetricMode.Stale;
        frame = session.Compose(DateTimeOffset.UtcNow);
        TestAssert.Equal(ReadingQuality.Stale, frame.Snapshot.Sensors.Single(reading => pin.Definition.Matches(reading.Identity)).Quality);
        pin.Reset();
        frame = session.Compose(DateTimeOffset.UtcNow);
        TestAssert.Equal(ReadingQuality.Valid, frame.Snapshot.Sensors.Single(reading => pin.Definition.Matches(reading.Identity)).Quality);
        session.ResetPlugin(plugin.Id);
        TestAssert.Equal(DebugSourceMode.Live, plugin.Mode);
    }

    private static void DerivesTotalsAndAllowsIndependentOverrides()
    {
        var session = Simulated();
        var plugin = session.Plugins[0];
        var pin = Pin(plugin, SensorMetric.Current, 1);
        pin.ModeIndex = (int)DebugMetricMode.Fixed;
        pin.Value = 8;
        var frame = session.Compose(DateTimeOffset.UtcNow);
        TestAssert.Equal<double?>(38, frame.Snapshot.Sensors.Single(reading => reading.Identity is { PluginId: "wireview-pro2", Component: SensorComponent.GpuConnector, Metric: SensorMetric.Current }).Value);
        var voltage = plugin.Metrics.Single(metric => metric.Definition is { Component: SensorComponent.GpuConnector, Metric: SensorMetric.Voltage });
        voltage.ModeIndex = (int)DebugMetricMode.Fixed;
        voltage.Value = 11.6;
        frame = session.Compose(DateTimeOffset.UtcNow);
        var panel = new HardwarePanelViewModel(frame.Catalog.Plugins.Single(item => item.Id == plugin.Id));
        panel.Apply(frame.Snapshot, new AppPreferences(), frame.Snapshot.Timestamp);
        TestAssert.True(panel.VoltageText.StartsWith(11.6.ToString("0.##", System.Globalization.CultureInfo.CurrentCulture), StringComparison.Ordinal), "Explicit voltage must be independently displayable.");
    }

    private static void UsesProductionAlertDurationsAndPerPinRecovery()
    {
        var session = Simulated();
        var plugin = session.Plugins[1];
        var first = Pin(plugin, SensorMetric.Current, 1);
        first.ModeIndex = (int)DebugMetricMode.Fixed;
        first.Value = 10;
        var now = DateTimeOffset.UtcNow;
        TestAssert.Equal(0, session.Compose(now).Snapshot.Alerts.Length);
        var frame = session.Compose(now.AddMilliseconds(3100));
        TestAssert.True(frame.Snapshot.Alerts.Any(alert => alert.Kind == AsusAlertKinds.WireOvercurrent), "Sustained pin current must use production timing.");
        TestAssert.True(frame.Snapshot.Alerts.Any(alert => alert.Kind == AsusAlertKinds.CurrentImbalance), "Imbalance must use production timing.");
        first.Value = 6;
        var second = Pin(plugin, SensorMetric.Current, 2);
        second.ModeIndex = (int)DebugMetricMode.Fixed;
        second.Value = 10;
        frame = session.Compose(now.AddMilliseconds(3200));
        TestAssert.False(frame.Snapshot.Alerts.Any(alert => alert.Kind == AsusAlertKinds.WireOvercurrent), "A different pin must start its own duration.");
        second.Value = 6;
        TestAssert.Equal(0, session.Compose(now.AddMilliseconds(3300)).Snapshot.Alerts.Length);
    }

    private static void TriggersGroupedNotificationsAndDeduplicatesServerEvents()
    {
        var session = Simulated();
        var fault = session.Plugins[0].Metrics.Single(metric => metric.Definition.Metric == SensorMetric.FaultStatus);
        fault.ModeIndex = (int)DebugMetricMode.Fixed;
        fault.Value = 8;
        var temperature = session.Plugins.Single(plugin => plugin.Id == "generic-nvidia").Metrics.Single(metric => metric.Definition is { Component: SensorComponent.GpuCore, Metric: SensorMetric.Temperature });
        temperature.ModeIndex = (int)DebugMetricMode.Fixed;
        temperature.Value = 90;
        var now = DateTimeOffset.UtcNow;
        var tracker = new WarningTransitionTracker();
        TestAssert.Equal(1, tracker.Evaluate(session.Compose(now).Snapshot, now).Length);
        TestAssert.Equal(0, tracker.Evaluate(session.Compose(now.AddSeconds(1)).Snapshot, now.AddSeconds(1)).Length);
        fault.Value = 0;
        temperature.Value = 60;
        TestAssert.Equal(0, tracker.Evaluate(session.Compose(now.AddSeconds(2)).Snapshot, now.AddSeconds(2)).Length);
    }

    private static void OtherPluginEditsDoNotResetAsusTimers()
    {
        var session = Simulated();
        var first = Pin(session.Plugins[1], SensorMetric.Current, 1);
        first.ModeIndex = (int)DebugMetricMode.Fixed;
        first.Value = 10;
        var now = DateTimeOffset.UtcNow;
        session.Compose(now);
        session.Plugins[2].Installed = false;
        var frame = session.Compose(now.AddMilliseconds(3100));
        TestAssert.True(frame.Snapshot.Alerts.Any(alert => alert.Kind == AsusAlertKinds.WireOvercurrent), "Editing PSU discovery must not reset the GPU's sustained-current timer.");
    }

    private static void RejectsInvalidValuesAndKeepsFiniteReadings()
    {
        var session = Simulated();
        var metric = Pin(session.Plugins[0], SensorMetric.Current, 1);
        metric.Value = double.NaN;
        TestAssert.True(metric.Error.Length > 0 && double.IsFinite(metric.Value), "NaN must never reach an effective frame.");
        var boolean = session.Plugins[2].Metrics.Single(item => item.Definition.Metric == SensorMetric.FanAutomatic);
        boolean.Value = 0.5;
        TestAssert.Equal(1d, boolean.Value);
    }

    private static void ResolvesSelectionsAgainstTheEffectiveReadings()
    {
        var session = Simulated();
        var frame = session.Compose(DateTimeOffset.UtcNow);
        var source = frame.Snapshot.Sensors.First(reading => reading.Identity.PluginId == "wireview-pro2").Identity;
        var configuration = frame.Configuration.Configuration with
        {
            Monitoring = new MonitoringOptions { Selections = [new SensorSelection { Name = "Debug source", PreferredSources = [source] }] }
        };
        session.SetConfiguration(configuration, frame.Configuration.Version!);
        var resolved = session.Compose(DateTimeOffset.UtcNow).Snapshot.Selections.Single();
        TestAssert.Equal(source.Key, resolved.SensorKey);
        TestAssert.Equal(SelectionState.Selected, resolved.State);
    }

    private static void ResetAllDiscardsLocalConfigurationAndOverrides()
    {
        var session = Simulated();
        var frame = session.Compose(DateTimeOffset.UtcNow);
        session.SetConfiguration(frame.Configuration.Configuration with { Monitoring = new MonitoringOptions { StreamIntervalMs = 500 } }, frame.Configuration.Version!);
        session.ResetAll();
        TestAssert.False(session.Enabled, "Reset all must disable simulation.");
        TestAssert.True(session.Plugins.All(plugin => plugin.Mode == DebugSourceMode.Live && plugin.Metrics.All(metric => metric.Mode == DebugMetricMode.Live)), "Reset all must clear every override.");
        session.Enabled = true;
        TestAssert.Equal(1000, session.Compose(DateTimeOffset.UtcNow).Configuration.Configuration.Monitoring.StreamIntervalMs);
    }

    private static async Task ConfigurationAndDeviceCommandsRemainLocalAsync()
    {
        var now = DateTimeOffset.UtcNow;
        var session = Live(now);
        var plugin = session.Plugins[2];
        plugin.ModeIndex = (int)DebugSourceMode.Simulated;
        var api = new DebugMonitoringApi(session, TimeProvider.System);
        var original = await api.GetConfigurationAsync(CancellationToken.None);
        var settings = new Dictionary<string, PluginSettings>(original.Configuration.Plugins)
        {
            [plugin.Id] = new() { Options = JsonSerializer.SerializeToElement(new MsiOptions { FanControl = MsiFanControl.Manual, FanDutyPercent = 75 }, ClientJsonContext.Default.MsiOptions) }
        };
        await api.SetConfigurationAsync(original.Configuration with { Plugins = settings }, original.Version!, CancellationToken.None);
        var snapshot = session.Compose(now).Snapshot;
        TestAssert.Equal<double?>(75, snapshot.Sensors.Single(reading => reading.Identity.PluginId == plugin.Id && reading.Identity.Metric == SensorMetric.FanDuty).Value);
        await api.RestartServiceAsync(CancellationToken.None);
        await api.RestartPluginAsync(plugin.Id, CancellationToken.None);
        TestAssert.Throws<IOException>(() => api.ClearWireViewFaultsAsync("missing", new ClearFaultsRequest { FaultStatusMask = ushort.MaxValue }, CancellationToken.None));
        TestAssert.Equal("debug.invalid", api.Address.Host);
        TestAssert.Throws<InvalidOperationException>(() => session.SetConfiguration(original.Configuration, original.Version!));
    }

    private static async Task WireViewSettingsAreEditableOnlyForTheCurrentSimulatedDeviceAsync()
    {
        var session = Simulated();
        var wireView = session.Plugins.Single(plugin => plugin.Id == "wireview-pro2");
        var api = new DebugMonitoringApi(session, TimeProvider.System);
        var initial = await api.GetWireViewConfigurationAsync(wireView.DeviceId, CancellationToken.None);
        var display = initial.Display ?? throw new InvalidOperationException("The editor requires a complete display configuration.");

        TestAssert.Throws<ArgumentException>(() => session.ApplySimulatedWireViewConfiguration(wireView.DeviceId,
            initial with { WireOcpFaultThresholdA = 9.25 }));

        var changes = initial with { FriendlyName = "Edited in simulation", Display = display with { Rotation = 1 } };
        var saved = await api.ApplyWireViewConfigurationAsync(wireView.DeviceId, changes, CancellationToken.None);

        TestAssert.Equal(changes.FriendlyName, saved.FriendlyName);
        TestAssert.Equal(changes.Display, saved.Display);
        var reloaded = await api.GetWireViewConfigurationAsync(wireView.DeviceId, CancellationToken.None);
        TestAssert.Equal(saved, reloaded);
        TestAssert.False(ReferenceEquals(saved, reloaded), "Refresh must return a new snapshot so the editor discards unsaved edits.");
        TestAssert.Throws<InvalidOperationException>(() => session.ApplySimulatedWireViewConfiguration(wireView.DeviceId, changes));

        wireView.ModeIndex = (int)DebugSourceMode.Override;
        TestAssert.Equal(null, session.GetSimulatedWireViewConfiguration(wireView.DeviceId));
        TestAssert.Throws<InvalidOperationException>(() => session.ApplySimulatedWireViewConfiguration(wireView.DeviceId, saved));

        wireView.ModeIndex = (int)DebugSourceMode.Simulated;
        wireView.DeviceId = "debug-wireview-replacement";
        TestAssert.Throws<InvalidOperationException>(() => session.ApplySimulatedWireViewConfiguration(wireView.DeviceId, saved));

        session.Enabled = false;
        session.Enabled = true;
        var restarted = await api.GetWireViewConfigurationAsync(wireView.DeviceId, CancellationToken.None);
        TestAssert.Equal(initial.FriendlyName, restarted.FriendlyName);
        TestAssert.Equal(display, restarted.Display);
        TestAssert.True(initial.EditToken != restarted.EditToken, "A new simulation must reject drafts from the previous session.");
    }

    private static DebugSession Simulated()
    {
        var session = new DebugSession();
        foreach (var plugin in session.Plugins)
        {
            plugin.ModeIndex = (int)DebugSourceMode.Simulated;
        }

        session.Enabled = true;
        return session;
    }

    private static DebugSession Live(DateTimeOffset now)
    {
        var session = new DebugSession();
        session.ReceiveCatalog(new PluginCatalog(1, [new PluginInfo("asus-astral", "Astral", true, PluginState.Ready, now, null, [])]));
        session.ReceiveConfiguration(new ConfigurationSnapshot(1, new ServiceConfiguration { Plugins = new Dictionary<string, PluginSettings> { ["asus-astral"] = new() } }));
        session.ReceiveSnapshot(new SensorSnapshot(1, 1, now, [
            new SensorReading(new SensorIdentity("asus-astral", "gpu", SensorComponent.GpuPin, SensorMetric.Current, 1), SensorUnit.Amperes, 5, now),
            new SensorReading(new SensorIdentity("asus-astral", "gpu", SensorComponent.GpuPin, SensorMetric.Voltage, 1), SensorUnit.Volts, 12, now)],
            [new PluginHealth("asus-astral", PluginState.Ready, now, null)], []));
        session.Enabled = true;
        return session;
    }

    private static DebugMetricViewModel Pin(DebugPluginViewModel plugin, SensorMetric metric, int channel) => plugin.Metrics.Single(item =>
        item.Definition is { Component: SensorComponent.GpuPin } && item.Definition.Metric == metric && item.Definition.Channel == channel);
}

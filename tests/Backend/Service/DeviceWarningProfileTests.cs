using Microsoft.Extensions.Configuration;
using System.Net.Http.Json;
using RTXLens.Core.Plugins;
using RTXLens.Contracts.Discovery;
using RTXLens.Plugins.Asus.Contracts;
using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using RTXLens.Client.Http;
using RTXLens.Contracts.Configuration;
using RTXLens.Contracts.Enums;
using RTXLens.Contracts.Health;
using RTXLens.Contracts.Sensors;
using RTXLens.Contracts.Warnings;
using RTXLens.Service.Configuration;
using RTXLens.Service.Services;
using RTXLens.Tests.Fixtures;
using RTXLens.Tests.Infrastructure;
using RTXLens.Tests.TestDoubles;
using RTXLens.Warnings;

namespace RTXLens.Tests.Service;

internal static class DeviceWarningProfileTests
{
    private static readonly DeviceWarningProfile Astral = AsusIdentity.Hardware.PinProfiles!.DefaultProfile!;
    private static readonly DeviceWarningProfile Msi = new()
    {
        Id = Guid.NewGuid().ToString("N"),
        Name = "GPU cable",
        PluginId = "msi-psu",
        ConnectorId = "2"
    };

    public static async Task RunAsync(TestRunner runner)
    {
        runner.Run(LoadsLegacyAndUnavailableSourcesFromDisk);
        await runner.RunAsync(PreservesLegacyProfileDefaultsAsync);
        await runner.RunAsync(DiscoversAnUnfamiliarPinSourceAsync);
        runner.Run(ProfilesUseIndependentSourcesAndReminderPolicies);
        runner.Run(AllDetectedDevicesKeepIndependentWarningTimers);
        runner.Run(MsiDefaultTracksBothConnectorsAndYieldsToCustomLimits);
        runner.Run(Uses5080ActivationAndRequiresFreshSustainedSamples);
        runner.Run(ShutdownRequiresContinuousWarningAndSurvivesReboot);
        runner.Run(EarliestShutdownDeadlineWinsAcrossDevices);
        runner.Run(CapturesOnlyTheAffectedConnectorAndGpu);
        runner.Run(RetriesReasonPersistenceAndHonorsCommandOutcome);
        await runner.RunAsync(PersistsProfilesThroughLocalDesktopApiAsync);
        runner.Run(MsiCustomProfileMonitorsBothConnectorsIndependently);
    }

    private static void LoadsLegacyAndUnavailableSourcesFromDisk()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var file = Path.Combine(directory.FullName, "device-warnings.json");
            var missingId = Guid.NewGuid().ToString("N");
            File.WriteAllText(file, $$"""
                [
                    { "enabled": false },
                    { "id": "{{missingId}}", "name": "Saved source", "pluginId": "uninstalled-device" }
                ]
                """);
            var options = new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?> { ["SettingsProfiles:Directory"] = directory.FullName }).Build();
            var settings = new SettingsProfileStore(options, NullLogger<SettingsProfileStore>.Instance);
            DeviceWarningProfileStore Open() => new(TestHardwareCatalog.Installed, settings, NullLogger<DeviceWarningProfileStore>.Instance);
            var store = Open();
            var saved = store.Catalog(null, Configuration()).Profiles;
            TestAssert.Equal(Astral with { Enabled = false }, saved.Single(profile => profile.Id == "automatic-astral"));
            TestAssert.Equal("uninstalled-device", saved.Single(profile => profile.Id == missingId).PluginId);
            store.Save(Msi);
            var reopened = Open();
            TestAssert.Equal(3, reopened.Catalog(null, Configuration()).Profiles.Length);
            reopened.Evaluate(Frame(0, 0, 0, 0), _ => { });
            var msi = reopened.Catalog(null, Configuration()).Profiles.Single(profile => profile.Id == "automatic-msi");
            TestAssert.True(msi.Enabled, "The default is enabled when the PSU is reporting.");
            reopened.Delete(msi.Id);
            var afterDelete = Open();
            afterDelete.Evaluate(Frame(0, 0, 0, 0), _ => { });
            TestAssert.False(afterDelete.Catalog(null, Configuration()).Profiles.Any(profile => profile.Id == msi.Id), "A removed default stays removed after restart.");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static async Task PreservesLegacyProfileDefaultsAsync()
    {
        await using var host = await MonitoringTestHost.StartWithInstalledPluginsDisabledAsync();
        var api = new MonitoringApiClient(host.Client);
        using var legacy = await host.Client.PutAsJsonAsync("/warning-profiles", new { enabled = false });
        legacy.EnsureSuccessStatusCode();
        var restored = (await api.GetDeviceWarningProfilesAsync(CancellationToken.None)).Profiles.Single();
        TestAssert.Equal("automatic-astral", restored.Id);
        TestAssert.Equal("Astral", restored.Name);
        TestAssert.Equal("asus-astral", restored.PluginId);
        TestAssert.False(restored.Enabled, "Reading old requests must preserve explicit values.");

        using var body = JsonContent.Create(Msi, options: new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = null });
        using var mixedCase = await host.Client.PutAsync("/warning-profiles", body);
        mixedCase.EnsureSuccessStatusCode();
        TestAssert.Equal(Msi, (await api.GetDeviceWarningProfilesAsync(CancellationToken.None)).Profiles.Single(p => p.Id == Msi.Id));

        using var invalid = await host.Client.PutAsJsonAsync("/warning-profiles", new { pluginId = "" });
        TestAssert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }

    private static async Task DiscoversAnUnfamiliarPinSourceAsync()
    {
        const string id = "test-pin-monitor";
        var factory = new TestSensorPluginFactory(id)
        {
            Hardware = new("Test monitor") { PinProfiles = new(SensorComponent.PsuPin) { Connectors = ["aux"] } }
        };
        await using var host = await MonitoringTestHost.StartWithFactoriesAsync(factory);
        var api = new MonitoringApiClient(host.Client);
        var catalog = await api.GetDeviceWarningProfilesAsync(CancellationToken.None);
        TestAssert.Equal("Test monitor", catalog.Sources![id].DisplayName);
        TestAssert.Equal(0, catalog.Profiles.Length);
        var profile = Msi with { PluginId = id, ConnectorId = "aux" };
        await api.SaveDeviceWarningProfileAsync(profile, CancellationToken.None);
        using var invalid = await host.Client.PutAsJsonAsync("/warning-profiles", profile with { ConnectorId = "2" });
        TestAssert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        TestAssert.Equal(profile, (await api.GetDeviceWarningProfilesAsync(CancellationToken.None)).Profiles.Single());

        var evaluator = new DeviceWarningEvaluator(new HardwareCatalog([factory]).Find);
        var configuration = Configuration();
        configuration.Plugins[id] = new PluginSettings();
        TestAssert.False(EvaluateAt(0).Warnings.Any(warning => warning.Observation.Active), "The first sample starts the timer.");
        var active = EvaluateAt(3).Warnings.Single(warning => warning.Observation.Active);
        TestAssert.Equal(id + "/monitor-overcurrent", active.Definition.Id);
        TestAssert.Equal("Test monitor connector aux · Pin overcurrent", active.Definition.Title);
        return;

        DeviceWarningEvaluation EvaluateAt(int seconds)
        {
            var frame = Frame(seconds, 0, 10, 0);
            var pins = frame.Sensors.Where(reading => reading.Identity is { PluginId: "msi-psu", ConnectorId: "2" });
            return evaluator.Evaluate(frame with
            {
                Sensors = [.. pins.Select(reading => reading with { Identity = reading.Identity with { PluginId = id, ConnectorId = "aux" } })],
                Plugins = [new PluginHealth(id, PluginState.Ready, frame.Timestamp, null)]
            }, configuration, [profile], SettingsProfile.Rtx5090);
        }
    }

    private static void AllDetectedDevicesKeepIndependentWarningTimers()
    {
        var evaluator = new DeviceWarningEvaluator(TestHardwareCatalog.Installed.Find);
        var wire = new DeviceWarningProfile { Id = "wire", Name = "WireView", PluginId = "wireview-pro2" };
        var limits = ConnectorWarningLimits.From(SettingsProfile.Rtx5080) with { OvercurrentMilliseconds = 2000 };
        var profiles = new[] { Astral, wire, Msi }.Select(profile => profile with { Limits = limits, ShutdownAfterSeconds = 30 }).ToArray();
        var configuration = Configuration();

        Evaluate(0, 5);
        Evaluate(1, 7);
        var first = Evaluate(2, 7);
        TestAssert.Equal(9, first.Snapshot.PinWarningLimits!.Length);
        TestAssert.Equal(6, first.Warnings.Count(item => item.Observation.Active));
        TestAssert.False(first.Warnings.Any(item => item.Observation is { Active: true, DeviceId: "third" }),
            "The third device started later and cannot inherit another device's timer.");

        var all = Evaluate(3, 7);
        var active = all.Warnings.Where(item => item.Observation.Active).Select(item => item.Observation).ToArray();
        TestAssert.Equal(9, active.Select(item => item.Id).Distinct().Count());
        TestAssert.Equal(9, all.Shutdowns.Select(item => item.Observation.Id).Distinct().Count());
        TestAssert.True(active.All(item => item.PluginId != Msi.PluginId || item.ConnectorId == "2"), "Respect MSI connector filtering.");

        var cleared = Evaluate(4, 1);
        TestAssert.Equal(6, cleared.Warnings.Count(item => item.Observation.Active));
        TestAssert.True(cleared.Warnings.All(item => !item.Observation.Active || item.Observation.DeviceId != "third"), "Devices recover independently.");

        var disconnected = evaluator.Evaluate(Frame(5, 7, 7, 7), configuration, profiles, SettingsProfile.Rtx5080);
        var missing = disconnected.Warnings.Where(item => item.Observation.DeviceId == "second").ToArray();
        TestAssert.True(missing.Length > 0 && missing.All(item => !item.Observation.Available), "A disconnect must not count as recovery.");
        TestAssert.True(disconnected.Shutdowns.All(item => item.Observation.DeviceId != "second"), "Only current readings may trigger a shutdown.");
        TestAssert.True(disconnected.Snapshot.PinWarningLimits!.All(item => item.DeviceId != "second"), "Do not publish headroom for missing devices.");

        profiles = [wire with { DeviceId = "second" }];
        var exact = Evaluate(5, 7);
        TestAssert.Equal("second", exact.Snapshot.PinWarningLimits!.Single().DeviceId);
        return;

        DeviceWarningEvaluation Evaluate(int seconds, double third)
        {
            var frame = Frame(seconds, 7, 7, 7);
            var pins = frame.Sensors.Where(item => item.Identity.Component is SensorComponent.GpuPin or SensorComponent.PsuPin);
            var extra = new[] { "second", "third" }.SelectMany(id => pins.Select(pin => pin with
            {
                Identity = pin.Identity with { DeviceId = id },
                Value = id == "third" && pin.Identity.Metric == SensorMetric.Current ? third : pin.Value
            }));
            return evaluator.Evaluate(frame with { AdditionalSensors = [.. extra] }, configuration, profiles, SettingsProfile.Rtx5080);
        }
    }

    private static void ProfilesUseIndependentSourcesAndReminderPolicies()
    {
        var evaluator = new DeviceWarningEvaluator(TestHardwareCatalog.Installed.Find);
        var warnings = new WarningEngine(WarningTestData.Registry());
        var configuration = Configuration();
        var wireView = new DeviceWarningProfile
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = "Inline monitor",
            PluginId = "wireview-pro2",
            NotificationPolicy = new WarningPolicy { RepeatWhileActive = true }
        };
        var profiles = new[] { Astral, Msi, wireView };

        var first = Evaluate(0);
        TestAssert.Equal(1, first.States.Length);
        TestAssert.Equal(null, first.States.Single().ProfileId);
        var active = Evaluate(3);
        TestAssert.Equal(4, active.States.Count(state => state.Phase == WarningPhase.Active));
        TestAssert.True(active.States.Any(state => state.ProfileId == Astral.Id && state.Title.StartsWith("ROG Astral")), "Astral warning source");
        var astralThresholds = active.States.First(state => state.ProfileId == Astral.Id).Thresholds;
        var overcurrent = astralThresholds.Single(threshold => threshold.Title == "Pin overcurrent");
        TestAssert.Equal(6d, overcurrent.Limit);
        TestAssert.Equal<double?>(6.5, overcurrent.Measured);
        TestAssert.Equal<bool?>(true, overcurrent.OutsideLimit);
        var imbalance = astralThresholds.Single(threshold => threshold.Title == "Imbalance");
        TestAssert.Equal(20d, imbalance.Limit);
        TestAssert.Equal<double?>(5, imbalance.MinimumCurrent);
        TestAssert.True(active.States.Any(state => state.ProfileId == Msi.Id && state.Title.StartsWith("MSI PSU connector 2")), "PSU connector warning source");
        TestAssert.True(active.States.Any(state => state.ProfileId == wireView.Id && state.Title.StartsWith("WireView Pro II")), "WireView warning source");

        var recovered = Evaluate(5, psu: 1);
        TestAssert.Equal(WarningPhase.Recovering, recovered.States.Single(state => state.ProfileId == Msi.Id).Phase);
        var reminder = Evaluate(8, psu: 1);
        TestAssert.False(reminder.States.Any(state => state.ProfileId == Msi.Id), "The other PSU connector must not keep the profile active.");
        TestAssert.Equal(wireView.Id, reminder.States.Single(state => state.NotificationSequence == reminder.Sequence).ProfileId);

        var normal = Frame(9, 5, 1, 1);
        var voltageFrame = normal with { Sensors = [.. normal.Sensors.Select(reading => reading.Identity is
            { PluginId: "asus-astral", Metric: SensorMetric.Voltage, Channel: 2 or 4 } ? reading with { Value = 12.9 } : reading)] };
        var voltageChecks = evaluator.Evaluate(voltageFrame, configuration, [Astral], SettingsProfile.Rtx5080).Warnings;
        var highVoltage = voltageChecks.Single(item => item.Definition.Id.EndsWith(PinWarningKind.HighVoltage, StringComparison.Ordinal)).Observation;
        TestAssert.True(highVoltage.Active, "A high pin voltage should trigger immediately.");
        TestAssert.True(highVoltage.Threshold!.OffendingPins.SequenceEqual([new WarningThresholdPin(2, 12.9), new WarningThresholdPin(4, 12.9)]),
            "The threshold must record every offending pin and exclude readings within range.");
        var lowVoltage = voltageChecks.Single(item => item.Definition.Id.EndsWith(PinWarningKind.LowVoltage, StringComparison.Ordinal)).Observation;
        TestAssert.Equal<bool?>(false, lowVoltage.Threshold!.OutsideLimit);
        TestAssert.Equal(0, lowVoltage.Threshold.OffendingPins.Length);
        return;

        WarningSnapshot Evaluate(int seconds, double astral = 6.5, double psu = 6.4, double wire = 6.2)
        {
            var snapshot = Frame(seconds, astral, psu, wire);
            var result = evaluator.Evaluate(snapshot, configuration, profiles, SettingsProfile.Rtx5080);

            TestAssert.Equal(3, result.Snapshot.PinWarningLimits!.Length);
            TestAssert.Equal(6d, result.Snapshot.PinWarningLimits[0].OvercurrentAmperes);
            return warnings.Evaluate(result.Snapshot, configuration, snapshot.Timestamp, result.Warnings,
                observation => TestHardwareCatalog.Installed.UsePluginWarning(observation.PluginId, observation.TypeId));
        }
    }

    private static void MsiDefaultTracksBothConnectorsAndYieldsToCustomLimits()
    {
        var evaluator = new DeviceWarningEvaluator(TestHardwareCatalog.Installed.Find);
        var automatic = TestHardwareCatalog.Installed.Find("msi-psu")!.PinProfiles!.DefaultProfile!;
        var configuration = Configuration();
        var profile = SettingsProfile.Rtx5080;

        Evaluate(0, automatic);
        var result = Evaluate(3, automatic);
        var warnings = result.Warnings.Where(item => item.Observation.Active).Select(item => item.Observation).ToArray();
        TestAssert.Equal(2, warnings.Length);
        TestAssert.Equal(2, warnings.Select(warning => warning.Id).Distinct().Count());
        TestAssert.True(warnings.All(warning => warning.ProfileId == automatic.Id), "Both warnings belong to the same default profile.");

        var custom = Msi with { Limits = ConnectorWarningLimits.From(profile) with { OvercurrentAmperes = 8 } };
        result = Evaluate(4, automatic, custom);
        TestAssert.Equal(6d, result.Snapshot.PinWarningLimits!.Single(limit => limit.ConnectorId == "1").OvercurrentAmperes);
        TestAssert.Equal(8d, result.Snapshot.PinWarningLimits!.Single(limit => limit.ConnectorId == "2").OvercurrentAmperes);
        TestAssert.True(result.Warnings.All(warning => warning.Observation.ConnectorId != "2" || warning.Observation.ProfileId == custom.Id), "The custom profile replaces the default for connector 2.");

        var offline = Frame(5, 0, 7, 0);
        offline = offline with { Plugins = [.. offline.Plugins.Where(plugin => plugin.PluginId != "msi-psu")] };
        result = evaluator.Evaluate(offline, configuration, [automatic], profile);
        TestAssert.Equal(0, result.Snapshot.PinWarningLimits!.Length);
        TestAssert.False(result.Warnings.Any(warning => warning.Observation.Active), "Stale readings cannot produce active warnings.");
        return;

        DeviceWarningEvaluation Evaluate(int seconds, params DeviceWarningProfile[] profiles)
            => evaluator.Evaluate(Frame(seconds, 0, 7, 0), configuration, profiles, profile);
    }

    private static void MsiCustomProfileMonitorsBothConnectorsIndependently()
    {
        var evaluator = new DeviceWarningEvaluator(TestHardwareCatalog.Installed.Find);
        var configuration = Configuration();
        var gpu = SettingsProfile.Rtx5080;
        var both = Msi with { ConnectorId = null, Limits = ConnectorWarningLimits.From(gpu) with { OvercurrentAmperes = 7 } };
        var defaultProfile = TestHardwareCatalog.Installed.Find("msi-psu")!.PinProfiles!.DefaultProfile!;

        Evaluate(0, 7.5, defaultProfile, both);
        var result = Evaluate(3, 7.5, defaultProfile, both);
        var warnings = result.Warnings.Where(item => item.Observation.Active).Select(item => item.Observation).ToArray();
        TestAssert.Equal(2, warnings.Length);
        TestAssert.Equal(2, warnings.Select(warning => warning.Id).Distinct().Count());
        TestAssert.True(result.Warnings.All(warning => warning.Observation.ProfileId == both.Id), "The all-connectors profile takes precedence on both connectors.");
        TestAssert.Equal(2, result.Snapshot.PinWarningLimits!.Length);
        TestAssert.True(result.Snapshot.PinWarningLimits.All(limit => limit.OvercurrentAmperes == 7), "Both connectors publish the custom limit.");

        result = Evaluate(4, 1, both);
        var remaining = result.Warnings.Single(item => item.Observation.Active).Observation;
        TestAssert.Equal("1", remaining.ConnectorId);
        TestAssert.Equal(warnings.Single(warning => warning.ConnectorId == "1").Id, remaining.Id);
        return;

        DeviceWarningEvaluation Evaluate(int seconds, double connector2, params DeviceWarningProfile[] profiles)
            => evaluator.Evaluate(Frame(seconds, 0, connector2, 0), configuration, profiles, gpu);
    }

    private static void Uses5080ActivationAndRequiresFreshSustainedSamples()
    {
        var evaluator = new DeviceWarningEvaluator(TestHardwareCatalog.Installed.Find);
        var configuration = Configuration();
        var start = Frame(0, 5, 0, 0, lowAstral: 4);

        TestAssert.False(Evaluate(start).Warnings.Any(item => item.Observation.Active), "The initial sample must not trigger a warning.");
        TestAssert.False(Evaluate(start with { Timestamp = start.Timestamp.AddSeconds(3) }).Warnings.Any(item => item.Observation.Active),
            "A repeated snapshot is not a fresh sample.");
        var active = Evaluate(Frame(3, 5, 0, 0, lowAstral: 4)).Warnings.Single(item => item.Observation.Active);
        TestAssert.Equal("asus-astral/monitor-imbalance", active.Observation.TypeId);

        var stale = Evaluate(Frame(3, 5, 0, 0, lowAstral: 4) with { Timestamp = start.Timestamp.AddSeconds(30) });
        TestAssert.False(stale.Warnings.Any(item => item.Observation.Available), "Stale samples must not sustain warnings.");
        return;

        DeviceWarningEvaluation Evaluate(SensorSnapshot snapshot) => evaluator.Evaluate(snapshot, configuration, [Astral], SettingsProfile.Rtx5080);
    }

    private static void CapturesOnlyTheAffectedConnectorAndGpu()
    {
        var frame = Frame(1, 0, 9, 0);
        var warning = new WarningState("test", Msi.PluginId, "psu", "current", "Overcurrent", "P1",
            WarningPhase.Active, "test", frame.Timestamp, new(), 1, frame.Timestamp) { ConnectorId = "2" };
        var first = frame.Sensors[0];
        var second = first with { Identity = first.Identity with { DeviceId = "gpu2" } };
        var incident = WarningIncident.Capture(Guid.NewGuid(), warning, frame.Timestamp, [.. frame.Sensors, second], true, "gpu2");
        TestAssert.Equal(6, incident.Readings.Length);
        TestAssert.True(incident.Readings.All(pin => pin.Identity.ConnectorId == "2"), "Exclude the other PSU cable.");
        TestAssert.Equal("gpu2", incident.GpuReadings.Single().Identity.DeviceId);
    }

    private static void EarliestShutdownDeadlineWinsAcrossDevices()
    {
        var root = Directory.CreateTempSubdirectory("rtxlens-shutdown-");
        try
        {
            var file = new RuntimeConfigurationFile(Path.Combine(root.FullName, "settings.json"));
            var clock = new TestTimeProvider();
            var action = new FakeShutdown(Path.Combine(root.FullName, "last-warning-shutdown.json"));
            var coordinator = new WarningShutdownCoordinator(file, clock, action, NullLogger<WarningShutdownCoordinator>.Instance);
            var limits = ConnectorWarningLimits.From(SettingsProfile.Rtx5090);
            var start = WarningTestData.Start;
            var slower = Candidate("gpu-1", 5);
            var faster = Candidate("gpu-2", 3);
            coordinator.Evaluate([slower, faster]);
            coordinator.Evaluate([slower with { ObservedAt = start.AddSeconds(5) }, faster with { ObservedAt = start.AddSeconds(5) }]);
            coordinator.Evaluate([slower with { ObservedAt = start.AddSeconds(6) }]);
            TestAssert.Equal(1, action.Count);
            clock.Advance(TimeSpan.FromMinutes(1));
            var reason = new WarningShutdownCoordinator(file, clock, action, NullLogger<WarningShutdownCoordinator>.Instance).ReadAfterBoot()!;
            TestAssert.Equal("gpu-2", reason.ProfileName);
            TestAssert.True(reason.Detail.Contains("gpu-1") && reason.Detail.Contains("gpu-2"), "Keep both devices in the shutdown report.");

            WarningShutdownCandidate Candidate(string id, int delay) => new(id, Astral with { Name = id, ShutdownAfterSeconds = delay },
                limits, new("current", Astral.PluginId, "Overcurrent"), new(Astral.PluginId, id, "current", true, true, "P1"),
                start, TimeSpan.FromSeconds(10), "Astral");
        }
        finally
        {
            root.Delete(true);
        }
    }

    private static void ShutdownRequiresContinuousWarningAndSurvivesReboot()
    {
        var path = Path.Combine(Path.GetTempPath(), "rtx-shutdown-test-" + Guid.NewGuid().ToString("N"));
        var configurationFile = new RuntimeConfigurationFile(Path.Combine(path, "appsettings.json"));
        var reasonPath = Path.Combine(path, "last-warning-shutdown.json");
        var clock = new TestTimeProvider();
        var action = new FakeShutdown(reasonPath);
        var coordinator = new WarningShutdownCoordinator(configurationFile, clock, action, NullLogger<WarningShutdownCoordinator>.Instance);
        var evaluator = new DeviceWarningEvaluator(TestHardwareCatalog.Installed.Find);
        var configuration = Configuration();
        var profile = Msi with { ShutdownAfterSeconds = 2 };

        try
        {
            Evaluate(0, 7);
            Evaluate(3, 7);
            Evaluate(5, 7, useNewSample: false);
            TestAssert.Equal(0, action.Count);

            Evaluate(5, 1);
            Evaluate(6, 7);
            Evaluate(9, 7);
            Evaluate(10, 7);
            TestAssert.Equal(0, action.Count);
            Evaluate(11, 7);
            Evaluate(12, 7);
            TestAssert.Equal(1, action.Count);
            TestAssert.Equal(null, coordinator.ReadAfterBoot());

            clock.Advance(TimeSpan.FromMinutes(1));
            var restarted = new WarningShutdownCoordinator(configurationFile, clock, action, NullLogger<WarningShutdownCoordinator>.Instance);
            var reason = restarted.ReadAfterBoot() ?? throw new InvalidOperationException("The next boot should see the reason.");
            TestAssert.Equal("MSI PSU connector 2", reason.Source);
            TestAssert.Equal(profile.Name, reason.ProfileName);
            restarted.Acknowledge("different-id");
            TestAssert.True(File.Exists(reasonPath), "A different id must not clear the reason.");
            restarted.Acknowledge(reason.Id);
            TestAssert.Equal(null, restarted.ReadAfterBoot());
        }
        finally
        {
            File.Delete(reasonPath);
            if (Directory.Exists(path))
            {
                Directory.Delete(path);
            }
        }

        return;

        void Evaluate(int seconds, double current, bool useNewSample = true)
        {
            var frame = Frame(seconds, 0, current, 0);
            if (!useNewSample)
            {
                frame = frame with { Sensors = [.. frame.Sensors.Select(sensor => sensor with { ObservedAt = frame.Timestamp.AddSeconds(-2) })] };
            }

            var result = evaluator.Evaluate(frame, configuration, [profile], SettingsProfile.Rtx5080);
            coordinator.Evaluate(result.Shutdowns);
        }
    }

    private static void RetriesReasonPersistenceAndHonorsCommandOutcome()
    {
        foreach (var outcome in new[] { ShutdownOutcome.Accepted, ShutdownOutcome.Unconfirmed, ShutdownOutcome.Rejected })
        {
            var root = Directory.CreateTempSubdirectory();
            try
            {
                var reason = Path.Combine(root.FullName, "last-warning-shutdown.json");
                Directory.CreateDirectory(reason); // Make the atomic file replacement fail before any command can run.
                var action = new FakeShutdown(reason, outcome);
                var coordinator = new WarningShutdownCoordinator(new RuntimeConfigurationFile(Path.Combine(root.FullName, "settings.json")),
                    new TestTimeProvider(), action, NullLogger<WarningShutdownCoordinator>.Instance);
                var evaluator = new DeviceWarningEvaluator(TestHardwareCatalog.Installed.Find);
                var profile = Msi with { ShutdownAfterSeconds = 2 };
                var configuration = Configuration();

                for (var seconds = 0; seconds <= 20; seconds++)
                {
                    var evaluation = evaluator.Evaluate(Frame(seconds, 0, 7, 0), configuration, [profile], SettingsProfile.Rtx5080);
                    coordinator.Evaluate(evaluation.Shutdowns);
                    if (seconds == 5)
                    {
                        TestAssert.Equal(0, action.Count);
                        Directory.Delete(reason);
                    }
                    if (seconds == 6)
                    {
                        TestAssert.Equal(0, action.Count);
                    }
                }

                TestAssert.Equal(1, action.Count);
                TestAssert.Equal(outcome != ShutdownOutcome.Rejected, File.Exists(reason));
            }
            finally
            {
                root.Delete(recursive: true);
            }
        }
    }

    private static async Task PersistsProfilesThroughLocalDesktopApiAsync()
    {
        await using var host = await MonitoringTestHost.StartWithInstalledPluginsDisabledAsync();
        var api = new MonitoringApiClient(host.Client);
        var token = CancellationToken.None;
        var catalog = await api.GetDeviceWarningProfilesAsync(token);
        TestAssert.Equal("automatic-astral", catalog.Profiles.Single().Id);

        await api.SaveDeviceWarningProfileAsync(Msi, token);
        var saved = await api.GetDeviceWarningProfilesAsync(token);
        TestAssert.Equal(Msi, saved.Profiles.Single(profile => profile.Id == Msi.Id));
        TestAssert.Equal(2, saved.Profiles.Count(profile => profile.Enabled));

        var both = Msi with { ConnectorId = null };
        await api.SaveDeviceWarningProfileAsync(both, token);
        saved = await api.GetDeviceWarningProfilesAsync(token);
        TestAssert.Equal(both, saved.Profiles.Single(profile => profile.Id == both.Id));

        using var crossOrigin = new HttpRequestMessage(HttpMethod.Delete, $"warning-profiles/{Msi.Id}");
        crossOrigin.Headers.Add("Origin", "https://example.com");
        using var forbidden = await host.Client.SendAsync(crossOrigin, token);
        TestAssert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        await api.DeleteDeviceWarningProfileAsync(Msi.Id, token);
        TestAssert.Equal(1, (await api.GetDeviceWarningProfilesAsync(token)).Profiles.Length);
        TestAssert.Equal(null, await api.GetWarningShutdownAsync(token));
    }

    private static ServiceConfiguration Configuration()
    {
        var configuration = WarningTestData.Configuration();
        configuration.Plugins["msi-psu"] = new PluginSettings();
        return configuration;
    }

    private static SensorSnapshot Frame(int seconds, double astral, double msi, double wire, double? lowAstral = null)
    {
        var now = WarningTestData.Start.AddSeconds(seconds);
        var fixture = WarningTestData.Frame(seconds, temperature: 70, faults: 8);
        return fixture with
        {
            Plugins = [.. fixture.Plugins, new PluginHealth("msi-psu", PluginState.Ready, now, null)],
            Sensors =
            [
                .. fixture.Sensors.Select(reading => reading.Identity is { PluginId: "asus-astral", Metric: SensorMetric.Current }
                    ? reading with { Value = reading.Identity.Channel == 1 ? astral : lowAstral ?? astral } : reading),
                .. Pins("msi-psu", "psu", SensorComponent.PsuPin, "1", 8),
                .. Pins("msi-psu", "psu", SensorComponent.PsuPin, "2", msi),
                .. Pins("wireview-pro2", "com3", SensorComponent.GpuPin, null, wire)
            ]
        };

        IEnumerable<SensorReading> Pins(string plugin, string device, SensorComponent component, string? connector, double value) =>
            Enumerable.Range(1, 6).Select(pin => new SensorReading(new SensorIdentity(plugin, device, component, SensorMetric.Current, pin, connector),
                SensorUnit.Amperes, value, now));
    }

    private sealed class FakeShutdown(string reasonPath, ShutdownOutcome outcome = ShutdownOutcome.Accepted) : IWarningShutdown
    {
        public int Count { get; private set; }

        public ShutdownOutcome Request()
        {
            TestAssert.True(File.Exists(reasonPath), "The reason must be saved before requesting Windows shutdown.");
            Count++;
            return outcome;
        }
    }
}

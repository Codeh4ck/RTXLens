using RTXLens.App.Platform;
using RTXLens.Contracts.Alerts;
using RTXLens.Contracts.Enums;
using RTXLens.Contracts.Discovery;
using RTXLens.Contracts.Sensors;
using RTXLens.Presentation.Notifications;
using RTXLens.Presentation.Settings;
using RTXLens.Presentation.Telemetry;
using RTXLens.Tests.Infrastructure;
using RTXLens.UI.Tests.Fixtures;

namespace RTXLens.UI.Tests.Telemetry;

internal static class TelemetryTests
{
    public static void Run(TestRunner runner)
    {
        runner.Run(MatchesSingleGpuOnlyToUnambiguousSources);
        runner.Run(MatchesIndependentActivityWithoutPinSensors);
        runner.Run(MatchesDelayedConnectorCurrentAgainstFluctuatingPower);
        runner.Run(PacesIdentificationOnFastAndSlowAdapters);
        runner.Run(AdjustsIdentificationUsingBoardPower);
        runner.Run(IdentifiesConnectorsWhenTheProbeReachesItsWorkLimit);
        runner.Run(FinishesLateIdentificationHoldDespiteBriefDip);
        runner.Run(RejectsUnstableIdentificationWindows);
        runner.Run(ResetsUnstableHoldsAndLimitsUnresponsiveAdapters);
        runner.Run(StopsIdentificationWhenPowerIsHighOrMissing);
        runner.Run(MatchesMeasuredStagesAcrossGpus);
        runner.Run(MatchesDelayedCurrentWhenIdlePowerIsNearTheFirstTarget);
        runner.Run(PinHeightUsesAFixedUpwardScale);
        runner.Run(MissingValuesNeverDisplayAsZero);
        runner.Run(PeakHistoryCanBeClearedAcrossDevices);
        runner.Run(StaleReadingsAreRemovedFromThePanel);
        runner.Run(MissingWireViewFaultsAreUnavailable);
        runner.Run(VoltageBarsFillUpwardFromTheAxisMinimum);
        runner.Run(PowerRangeFollowsCableRating);
        runner.Run(PinValuesUseAtMostTwoDecimals);
    }

    private static void MatchesSingleGpuOnlyToUnambiguousSources()
    {
        var inventory = new HardwareInventory(Guid.NewGuid(), "Test", [
            new("generic-nvidia", "pci1", "RTX 5090", "gpu1", []) { AdditionalPlugins = ["asus-astral"] },
            new("wireview-pro2", "COM7", "WireView", "meter", []),
            new("msi-psu", "psu", "PSU", "supply", []) { Connectors = ["1", "2"] }
        ], []);
        var overview = new AssociationOverview(inventory, HardwareAssociations.Empty(inventory.MachineId), []);
        var meter = new MonitorSource("wireview-pro2", "meter", null);
        var connector = new MonitorSource("msi-psu", "supply", "2");
        var now = DateTimeOffset.UtcNow;
        var snapshot = new SensorSnapshot(1, 1, now, [
            new(new("wireview-pro2", "COM7", SensorComponent.GpuConnector, SensorMetric.Current, 1), SensorUnit.Amperes, 3, now),
            new(new("msi-psu", "psu", SensorComponent.PsuConnector, SensorMetric.Current, ConnectorId: "1"), SensorUnit.Amperes, 0, now),
            new(new("msi-psu", "psu", SensorComponent.PsuConnector, SensorMetric.Current, ConnectorId: "2"), SensorUnit.Amperes, 3, now)
        ], [], []);

        var matches = ConnectionMatcher.AutomaticSources(overview, snapshot, now);
        TestAssert.True(matches.SetEquals([meter, connector]), "Only the reporting WireView and active MSI output should match.");
        TestAssert.Equal(0, overview.Settings.Links.Length);
        TestAssert.Equal(0, ConnectionMatcher.AutomaticSources(overview, snapshot, now.AddSeconds(6)).Count);

        var second = new HardwareDevice("generic-nvidia", "pci2", "RTX 5090", "gpu2", []);
        var multiple = overview with { Inventory = inventory with { Devices = [.. inventory.Devices, second] } };
        TestAssert.Equal(0, ConnectionMatcher.AutomaticSources(multiple, snapshot, now).Count);

        var saved = overview with { Settings = overview.Settings with { Links = [new(connector, null, "Unused", now), new(meter, "gpu1", "Manual", now)] } };
        TestAssert.Equal(0, ConnectionMatcher.AutomaticSources(saved, snapshot, now).Count);

        snapshot.Sensors[1] = snapshot.Sensors[1] with { Value = 2 };
        TestAssert.True(ConnectionMatcher.AutomaticSources(overview, snapshot, now).SetEquals([meter]), "Both outputs are active.");
        snapshot.Sensors[1] = snapshot.Sensors[1] with { Value = null };
        TestAssert.True(ConnectionMatcher.AutomaticSources(overview, snapshot, now).SetEquals([meter]), "An unknown output is not idle.");
    }

    private static void MatchesIndependentActivityWithoutPinSensors()
    {
        var inventory = new HardwareInventory(Guid.NewGuid(), "Test", [
            new("generic-nvidia", "pci1", "RTX 5090", "gpu1", []),
            new("generic-nvidia", "pci2", "RTX 5090", "gpu2", []),
            new("wireview-pro2", "COM7", "WireView", "meter", []),
            new("msi-psu", "psu", "PSU", "supply", []) { Connectors = ["1", "2"] }
        ], []);
        var meter = new MonitorSource("wireview-pro2", "meter", null);
        var connector = new MonitorSource("msi-psu", "supply", "1");
        var origin = DateTimeOffset.UtcNow;
        var independent = Replay();
        TestAssert.Equal("gpu2", independent.Match(meter).GpuId);
        TestAssert.Equal("gpu1", independent.Match(connector).GpuId);
        TestAssert.Equal(null, independent.Match(connector with { ConnectorId = "2" }).GpuId);
        TestAssert.Equal(null, Replay(tied: true).Match(meter).GpuId);
        TestAssert.Equal(null, Replay(stale: true).Match(meter).GpuId);
        TestAssert.Equal(null, Replay(quiet: true).Match(meter).GpuId);
        return;

        ConnectionMatcher Replay(bool tied = false, bool stale = false, bool quiet = false)
        {
            var matcher = new ConnectionMatcher(inventory);
            for (var t = 0; t < 45; t++)
            {
                var now = origin.AddSeconds(t);
                var a = t % 7 < 3 ? 1 : 0;
                var b = tied ? a : t % 12 < 6 ? 1 : 0;
                matcher.Add(new(1, t, now, [
                    new(new("generic-nvidia", "pci1", SensorComponent.GpuCore, SensorMetric.Utilization), SensorUnit.Percent, a * 75, now),
                    new(new("generic-nvidia", "pci2", SensorComponent.GpuBoard, SensorMetric.Power), SensorUnit.Watts, 60 + (b * 90), now),
                    new(new("wireview-pro2", "COM7", SensorComponent.GpuConnector, SensorMetric.Current, 1),
                        SensorUnit.Amperes, 2 + (b * (quiet ? 0.01 : 4)) + (Math.Sin(t) * 0.05), stale ? origin : now.AddSeconds(1)),
                    new(new("msi-psu", "psu", SensorComponent.PsuConnector, SensorMetric.Current, ConnectorId: "1"),
                        SensorUnit.Amperes, 3 + (a * 19), now)
                ], [], []), origin);
            }

            return matcher;
        }
    }

    private static void PacesIdentificationOnFastAndSlowAdapters()
    {
        foreach (var dispatchMs in new[] { 0.005, 0.5 })
        {
            for (var dutyPercent = 0; dutyPercent <= IdentificationLoad.MaximumDutyPercent; dutyPercent++)
            {
                var elapsed = 0d;
                var busy = 0d;
                IdentificationProbe.RunBatch(dutyPercent, () => elapsed, count =>
                {
                    TestAssert.True(count is >= 1 and <= 2, "Bound the number of outstanding dispatches.");
                    busy += dispatchMs * count;
                    elapsed += dispatchMs * count;
                }, delay => elapsed += delay, CancellationToken.None);

                TestAssert.True(elapsed is >= 100 and < 102, "Each command should finish in one batch.");
                TestAssert.True(busy >= dutyPercent - 0.01 && busy <= dutyPercent + 0.51, "Each slice should follow the requested work budget.");
            }
        }

        using var stop = new CancellationTokenSource();
        var groups = 0;
        TestAssert.Throws<OperationCanceledException>(() =>
            IdentificationProbe.RunBatch(3, () => 0, _ => { groups++; stop.Cancel(); }, _ => { }, stop.Token));
        TestAssert.Equal(1, groups);
    }

    private static void AdjustsIdentificationUsingBoardPower()
    {
        var origin = DateTimeOffset.UtcNow;
        foreach (var wattsPerPercent in new[] { 3d, 3.6, 6, 8 })
        {
            var load = new IdentificationLoad("pci1");
            var duty = 0;
            var held = new List<double>();
            for (var second = 0; second <= IdentificationLoad.MaximumSeconds && !load.Complete; second++)
            {
                var now = origin.AddSeconds(second);
                var elapsed = TimeSpan.FromSeconds(second);
                var watts = 30 + (duty * wattsPerPercent);
                var snapshot = BoardPower(now, watts);
                var stage = load.Stage;
                var target = load.TargetWatts;
                var next = load.Update(snapshot, now, elapsed);
                TestAssert.Equal(watts, load.BoardWatts);
                TestAssert.Equal(next, load.Update(snapshot, now.AddMilliseconds(800), elapsed.Add(TimeSpan.FromMilliseconds(800))));
                TestAssert.True(next >= 0 && next <= Math.Min(duty + 2, IdentificationLoad.MaximumDutyPercent),
                    "Limit both the rate of increase and the total work.");

                if (target > 0 && Math.Abs(target - watts) <= 5)
                {
                    held.Add(watts);
                }
                else
                {
                    held.Clear();
                }

                if (stage != load.Stage && target > 0)
                {
                    TestAssert.Equal(stage switch { 1 => 60, 2 => 100, _ => 140 }, target);
                    TestAssert.Equal(6, held.Count); // Six observations span five full seconds.
                    held.Clear();
                }

                duty = next;
            }

            TestAssert.True(load.Complete && duty == 0, "Return to idle after three measured holds.");
        }
    }

    private static void IdentifiesConnectorsWhenTheProbeReachesItsWorkLimit()
    {
        foreach (var wattsPerPercent in new[] { 1, 1.1, 1.2 })
        {
            VerifyLimitedResponse(wattsPerPercent);
        }
    }

    private static void VerifyLimitedResponse(double wattsPerPercent)
    {
        var matcher = new ConnectionMatcher(new(Guid.NewGuid(), "Test", [
            new("generic-nvidia", "pci1", "RTX 5090", "gpu1", []),
            new("wireview-pro2", "COM7", "WireView", "meter", []),
            new("msi-psu", "psu", "PSU", "supply", []) { Connectors = ["1", "2"] }
        ], []));
        var origin = DateTimeOffset.UtcNow;
        var load = new IdentificationLoad("pci1");
        // Approximate the observed ramp. Later steps model the same low response per duty percent.
        double[] ramp = [57.7, 48, 39, 31, 30, 28.75, 32, 34, 36, 38, 42, 44, 44, 45, 46, 47, 49, 49.6];
        var duty = 0;
        var ended = 0;
        var previous = 30d;
        var steps = new List<double>();
        for (var t = 0; ended < 3; t++)
        {
            var now = origin.AddSeconds(t);
            var stage = load.Stage;
            var watts = t < ramp.Length ? ramp[t] : 30 + (duty * wattsPerPercent) + Math.Sin(t);
            var snapshot = BoardPower(now, watts);
            var current = new SensorReading(new("msi-psu", "psu", SensorComponent.PsuConnector, SensorMetric.Current, ConnectorId: "2"),
                SensorUnit.Amperes, 2.8 + ((previous - 30) * 0.083), now);
            var unrelated = current with { Identity = current.Identity with { ConnectorId = "1" }, Value = watts > 40 ? 5 : 2 };
            var wireView = new SensorReading(new("wireview-pro2", "COM7", SensorComponent.GpuConnector, SensorMetric.Current, 1),
                SensorUnit.Amperes, watts * 0.07, now);
            previous = watts;

            matcher.Add(snapshot with { Sensors = [current, unrelated, wireView] }, origin);
            duty = load.Update(snapshot, now, TimeSpan.FromSeconds(t));
            TestAssert.True(duty <= (load.Stage switch { 1 => 18, 2 => 30, 3 => 40, _ => 0 }), "Preserve each duty ceiling.");
            if (stage != load.Stage)
            {
                matcher.RecordStage("gpu1", t);
                steps.Add(watts);
            }
            if (load.Complete)
            {
                ended++;
            }
        }

        TestAssert.True(steps[1] is > 45 and < 55 && steps[2] < 95 && steps[3] < 135, "Use the measured lower levels.");
        TestAssert.True(matcher.Responded("gpu1"), "A capped adapter can still produce distinct steps.");
        TestAssert.True(matcher.BoardStages("gpu1") is [_, > 45 and < 55, < 95, < 135, _], "Report actual stage medians.");
        TestAssert.Equal("gpu1", matcher.Match(new("msi-psu", "supply", "2")).GpuId);
        TestAssert.Equal("gpu1", matcher.Match(new("wireview-pro2", "meter", null)).GpuId);
        TestAssert.Equal(null, matcher.Match(new("msi-psu", "supply", "1")).GpuId);
    }

    private static void FinishesLateIdentificationHoldDespiteBriefDip()
    {
        // Approximate the 5090 trace from the verification dialog, including the late dip.
        double[] watts = [
            62, 66.29, 45, 44, 43, 42.39, 44, 44, 46, 46.5, 47, 46.8, 49.6, 50, 51,
            54.3, 55.5, 54.4, 56.2, 53.4, 50, 57, 59, 52, 60, 60.5, 59.3, 59.1, 59.1
        ];
        var origin = DateTimeOffset.UtcNow;
        var load = new IdentificationLoad("pci1");
        for (var t = 0; t < watts.Length && load.Stage < 2; t++)
        {
            var now = origin.AddSeconds(t);
            load.Update(BoardPower(now, watts[t]), now, TimeSpan.FromSeconds(t));
        }
        TestAssert.Equal(100, load.TargetWatts);

        // Start just before the ramp deadline. Duplicate observations cannot advance the hold.
        load = new IdentificationLoad("pci1");
        for (var t = 0; t <= 32; t++)
        {
            var now = origin.AddSeconds(t);
            var snapshot = BoardPower(now, t < 27 ? 44 : 59.1);
            load.Update(snapshot, now, TimeSpan.FromSeconds(t));
            load.Update(snapshot, now.AddMilliseconds(500), TimeSpan.FromSeconds(t + 0.5));
            if (t is >= 27 and < 32)
            {
                TestAssert.Equal(60, load.TargetWatts);
            }
        }
        TestAssert.Equal(100, load.TargetWatts);
    }

    private static void RejectsUnstableIdentificationWindows()
    {
        var origin = DateTimeOffset.UtcNow;
        var load = new IdentificationLoad("pci1");

        for (var t = 0; t <= 8; t++)
        {
            Next(t, t <= 3 ? 30 : 60);
        }
        Next(9, 54);
        TestAssert.Equal(60, load.TargetWatts);
        Next(10, 54);
        TestAssert.True(!load.Holding, "A sustained dip invalidates the window.");
        Next(11, 60);
        Next(12, 49);
        TestAssert.True(!load.Holding, "A large departure invalidates the window immediately.");
        Next(13, 61);
        for (var tick = 1; tick <= 20; tick++)
        {
            Next(13 + (tick / 4d), tick is 6 or 7 ? 54 : 60);
        }
        TestAssert.Equal(100, load.TargetWatts);
        for (var t = 19; t <= 24; t++)
        {
            Next(t, 100);
        }
        TestAssert.Equal(140, load.TargetWatts);
        Next(25, 140);
        var duty = Next(26, 140);
        TestAssert.True(Next(27, 147) < duty, "High-stage overshoot must back off immediately.");
        TestAssert.True(!load.Holding, "A reading over 145 W invalidates the high hold.");
        TestAssert.Throws<InvalidOperationException>(() => Next(27.1, 150));
        return;

        int Next(double t, double watts)
        {
            var now = origin.AddSeconds(t);
            return load.Update(BoardPower(now, watts), now, TimeSpan.FromSeconds(t));
        }
    }

    private static void ResetsUnstableHoldsAndLimitsUnresponsiveAdapters()
    {
        var origin = DateTimeOffset.UtcNow;
        var load = new IdentificationLoad("pci1");

        for (var second = 0; second <= 3; second++)
        {
            Next(second, 30);
        }

        TestAssert.Equal(60, load.TargetWatts);
        Next(4, 56);
        Next(5, 58);
        Next(6, 60);
        Next(7, 54);
        TestAssert.True(load.Holding, "One small dip can still recover.");
        Next(8, 61);
        Next(9, 61);
        Next(11, 61);
        TestAssert.Equal(0d, load.HeldSeconds);
        for (var t = 12; t <= 16; t++)
        {
            Next(t, 60);
        }

        TestAssert.Equal(100, load.TargetWatts);
        var before = Next(17, 100);
        TestAssert.True(Next(17.2, 146) < before, "Back off immediately even between adjustment intervals.");

        load = new IdentificationLoad("pci1");
        for (var t = 0; t < 3 + IdentificationLoad.StageTimeoutSeconds; t++)
        {
            TestAssert.True(Next(t, 30) <= 10, "A frozen sensor must not drive the probe to maximum duty.");
        }
        TestAssert.Throws<InvalidOperationException>(() => Next(3 + IdentificationLoad.StageTimeoutSeconds, 30));
        TestAssert.Throws<InvalidOperationException>(() => Next(IdentificationLoad.MaximumSeconds, 30));
        return;

        int Next(double second, double watts)
        {
            var now = origin.AddSeconds(second);
            return load.Update(BoardPower(now, watts), now, TimeSpan.FromSeconds(second));
        }
    }

    private static void StopsIdentificationWhenPowerIsHighOrMissing()
    {
        var now = DateTimeOffset.UtcNow;
        var missing = BoardPower(now, 30) with { AdditionalSensors = [] };
        foreach (var invalid in new[]
        {
            missing, BoardPower(now, 150), BoardPower(now, 151), BoardPower(now, 600), BoardPower(now, double.NaN),
            BoardPower(now.AddSeconds(-2), 30), BoardPower(now.AddSeconds(1), 30)
        })
        {
            var load = new IdentificationLoad("pci1");
            TestAssert.Throws<InvalidOperationException>(() => load.Update(invalid, now, TimeSpan.Zero));
            for (var t = 0; t <= 3; t++)
            {
                var time = now.AddSeconds(t - 4);
                load.Update(BoardPower(time, 30), time, TimeSpan.FromSeconds(t));
            }

            TestAssert.Equal(60, load.TargetWatts);
            TestAssert.Throws<InvalidOperationException>(() => load.Update(invalid, now, TimeSpan.FromSeconds(4)));
        }

        TestAssert.Throws<ArgumentOutOfRangeException>(() =>
            IdentificationProbe.RunBatch(IdentificationLoad.MaximumDutyPercent + 1, () => 0, _ => { }, _ => { }, CancellationToken.None));
    }

    private static SensorSnapshot BoardPower(DateTimeOffset now, double watts) => new(1, 1, now, [
        new(new("generic-nvidia", "pci2", SensorComponent.GpuBoard, SensorMetric.Power), SensorUnit.Watts, 200, now),
        new(new("generic-nvidia", "pci1", SensorComponent.GpuConnector, SensorMetric.Power), SensorUnit.Watts, 175, now)
    ], [], [])
    {
        AdditionalSensors = [new(new("generic-nvidia", "pci1", SensorComponent.GpuBoard, SensorMetric.Power), SensorUnit.Watts, watts, now)]
    };

    private static void MatchesDelayedCurrentWhenIdlePowerIsNearTheFirstTarget()
    {
        var matcher = new ConnectionMatcher(new(Guid.NewGuid(), "Test", [
            new("generic-nvidia", "pci1", "RTX 5090", "gpu1", []),
            new("msi-psu", "psu", "PSU", "supply", []) { Connectors = ["1", "2"] }
        ], []));
        var origin = DateTimeOffset.UtcNow;
        var load = new IdentificationLoad("pci1");
        var duty = 0;
        var finished = 0;
        var readings = new Queue<double>([57, 57]);
        for (var t = 0; finished < 3; t++)
        {
            var now = origin.AddSeconds(t);
            var stage = load.Stage;
            var watts = 57 + (duty * 4.2) + Math.Sin(t);
            var snapshot = BoardPower(now, watts);
            duty = load.Update(snapshot, now, TimeSpan.FromSeconds(t));
            readings.Enqueue(watts);
            var current = new SensorReading(new("msi-psu", "psu", SensorComponent.PsuConnector, SensorMetric.Current, ConnectorId: "2"),
                SensorUnit.Amperes, (readings.Dequeue() - 11) / 12, now);
            matcher.Add(snapshot with { Sensors = [.. snapshot.Sensors, current] }, origin);
            if (load.Stage != stage)
            {
                matcher.RecordStage("gpu1", t);
            }
            if (load.Complete)
            {
                finished++;
            }
        }

        TestAssert.True(matcher.Responded("gpu1"), "A 57 W baseline still permits two distinct rises.");
        TestAssert.Equal("gpu1", matcher.Match(new("msi-psu", "supply", "2")).GpuId);
    }

    private static void MatchesMeasuredStagesAcrossGpus()
    {
        var meter = new MonitorSource("wireview-pro2", "meter", null);
        var connector = new MonitorSource("msi-psu", "supply", "2");
        var matcher = StageReplay();
        TestAssert.True(matcher.Responded("gpu1") && matcher.Responded("gpu2"), "Each GPU must reach all three steps.");
        TestAssert.Equal("gpu1", matcher.Match(connector).GpuId);
        TestAssert.Equal("gpu2", matcher.Match(meter).GpuId);
        TestAssert.Equal(null, matcher.Match(connector with { ConnectorId = "1" }).GpuId);
        TestAssert.Equal(null, StageReplay(tied: true).Match(connector).GpuId);
        TestAssert.Equal(null, StageReplay(missing: true).Match(connector).GpuId);
        TestAssert.Equal(null, StageReplay(glitch: true).Match(connector).GpuId);
        TestAssert.Equal(null, StageReplay(noRecovery: true).Match(connector).GpuId);
        TestAssert.True(!StageReplay(levels: [30, 50, 63, 66, 30]).Responded("gpu1"), "Indistinct steps cannot verify a cable.");
        TestAssert.True(!StageReplay(levels: [30, 50, 63, 74, 70]).Responded("gpu1"), "The GPU must return toward idle.");
        TestAssert.True(!StageReplay(levels: [30, 35, 44, 54, 30]).Responded("gpu1"), "Small changes are inconclusive.");
        var idle = StageReplay(idle: true);
        TestAssert.True(!idle.Responded("gpu1"), "A startup spike alone cannot verify the GPU.");
        TestAssert.Equal(null, idle.Match(connector).GpuId);
    }

    private static ConnectionMatcher StageReplay(bool tied = false, bool missing = false, bool glitch = false,
        bool noRecovery = false, bool idle = false, int[]? levels = null)
    {
        var matcher = new ConnectionMatcher(new(Guid.NewGuid(), "Test", [
            new("generic-nvidia", "pci1", "RTX 5090", "gpu1", []),
            new("generic-nvidia", "pci2", "RTX 5080", "gpu2", []),
            new("wireview-pro2", "COM7", "WireView", "meter", []),
            new("msi-psu", "psu", "PSU", "supply", []) { Connectors = ["1", "2"] }
        ], []));
        var origin = DateTimeOffset.UtcNow;
        var second = 0;
        foreach (var gpu in new[] { 1, 2 })
        {
            int[] ends = gpu == 1 ? [5, 16, 25, 39, 43] : [5, 14, 28, 38, 42];
            int[] watts = levels ?? [29, 57, 103, 138, 30];
            double[] amps = [2.4, 4.5, 7.9, 10.7, 2.6];

            for (var t = 0; t <= ends[^1] + 2; t++, second++)
            {
                var now = origin.AddSeconds(second);
                var stage = Stage(t);
                var delayed = Stage(t - 2);
                var power = t == 1 ? 58 : idle ? 29 : watts[stage];
                var current = gpu == 1 || tied ? amps[delayed] : 2.4;
                if (glitch && delayed is 1 or 2 && t != 23)
                {
                    current = 2.4;
                }
                if (noRecovery && delayed == 4 && gpu == 1)
                {
                    current = amps[3];
                }

                matcher.Add(new(1, second, now, [
                    new(new("generic-nvidia", "pci" + gpu, SensorComponent.GpuBoard, SensorMetric.Power), SensorUnit.Watts, power, now),
                    new(new("msi-psu", "psu", SensorComponent.PsuConnector, SensorMetric.Current, ConnectorId: "2"),
                        SensorUnit.Amperes, missing && delayed == 2 ? null : current, now),
                    new(new("wireview-pro2", "COM7", SensorComponent.GpuConnector, SensorMetric.Current, 1),
                        SensorUnit.Amperes, gpu == 2 ? 1 + (power * 0.07) : 3, now)
                ], [], []), origin);
                if (ends.Contains(t))
                {
                    matcher.RecordStage("gpu" + gpu, second);
                }
            }

            continue;

            int Stage(int t)
            {
                var index = Array.FindIndex(ends, end => t <= end);
                return index == -1 ? 4 : index;
            }
        }

        return matcher;
    }

    private static void MatchesDelayedConnectorCurrentAgainstFluctuatingPower()
    {
        var inventory = new HardwareInventory(Guid.NewGuid(), "Test", [
            new("generic-nvidia", "pci1", "RTX 5090", "gpu1", []),
            new("msi-psu", "psu", "PSU", "supply", []) { Connectors = ["1", "2"] }
        ], []);
        var connector = new MonitorSource("msi-psu", "supply", "2");
        // Approximate the observed 45-second traces. The PSU follows broader changes with a delay.
        double[] watts = [
            55, 32, 28, 25, 29, 42, 41, 42, 44, 34, 29, 37, 36, 42, 29, 48, 37, 45, 32, 56, 63, 59, 53,
            47, 32, 44, 30, 29, 34, 32, 32, 59, 52, 32, 31, 28, 28, 37, 37, 37, 39, 42, 72, 61, 32
        ];
        double[] amps = [
            4.7, 4.3, 3.5, 3.2, 2.9, 2.5, 2.6, 2.8, 3.1, 3.2, 3, 3.1, 3.2, 3, 3.1, 3.3, 3.2, 3.3, 3.2, 3.4, 3.8, 4.3,
            4.3, 4.3, 4.3, 4, 3.5, 3, 3.1, 2.6, 2.9, 3.1, 3.3, 3.2, 3.2, 3.3, 2.9, 2.6, 2.7, 2.9, 3.1, 3.2, 4, 4.3, 4
        ];

        TestAssert.Equal("gpu1", Replay(0).GpuId);
        TestAssert.Equal(null, Replay(12).GpuId);
        return;

        ConnectionMatch Replay(int shift)
        {
            var matcher = new ConnectionMatcher(inventory);
            var origin = DateTimeOffset.UtcNow;
            for (var t = 0; t < watts.Length; t++)
            {
                var now = origin.AddSeconds(t);
                matcher.Add(new(1, t, now, [
                    new(new("generic-nvidia", "pci1", SensorComponent.GpuBoard, SensorMetric.Power), SensorUnit.Watts, watts[t], now),
                    new(new("msi-psu", "psu", SensorComponent.PsuConnector, SensorMetric.Current, ConnectorId: "2"),
                        SensorUnit.Amperes, amps[(t + shift) % amps.Length], now)
                ], [], []), origin);
            }

            return matcher.Match(connector);
        }
    }

    private static void PinHeightUsesAFixedUpwardScale()
    {
        var pin = new PinViewModel(1);
        pin.Update(5, 12, 60, PinMetric.Current, 9.2, true, true);
        TestAssert.Equal(95d, pin.BarHeight);
        TestAssert.Equal(95d, pin.PeakTop);
        pin.Update(20, 12, 240, PinMetric.Current, 9.2, true, true);
        TestAssert.Equal(190d, pin.BarHeight);
        TestAssert.Equal(0d, pin.PeakTop);
    }

    private static void VoltageBarsFillUpwardFromTheAxisMinimum()
    {
        var pin = new PinViewModel(1);
        pin.Update(1, 12, 12, PinMetric.Voltage, 9.2, false, false);
        TestAssert.Equal(95d, pin.BarHeight);
        TestAssert.Equal(95d, pin.BarTop);
        TestAssert.Equal(95d, pin.BaselineTop);
        pin.Update(1, 12.6, 12.6, PinMetric.Voltage, 9.2, false, false);
        TestAssert.Equal(190d, pin.BarHeight);
        TestAssert.Equal(0d, pin.BarTop);
        pin.Update(1, 11.4, 11.4, PinMetric.Voltage, 9.2, false, false);
        TestAssert.Equal(0d, pin.BarHeight);
        TestAssert.Equal(190d, pin.BarTop);
        pin.Update(null, null, null, PinMetric.Voltage, null, false, false);
        TestAssert.Equal(0d, pin.BarHeight);
        TestAssert.Equal(190d, pin.BarTop);
    }

    private static void PowerRangeFollowsCableRating()
    {
        var pin = new PinViewModel(1);
        pin.Update(5, 12, 60, PinMetric.Power, null, false, false);
        TestAssert.Equal(100d, pin.Scale.Maximum);
        TestAssert.Equal(114d, pin.BarHeight);
        pin.Update(5, 12, 25, PinMetric.Power, null, false, false, 300);
        TestAssert.Equal(50d, pin.Scale.Maximum);
        TestAssert.Equal(95d, pin.BarHeight);
        pin.Update(5, 12, 75, PinMetric.Power, null, false, false, 300);
        TestAssert.Equal(190d, pin.BarHeight);
        TestAssert.Equal("75 W", pin.DisplayValue);
    }

    private static void PinValuesUseAtMostTwoDecimals()
    {
        var pin = new PinViewModel(1);
        pin.Update(9.199999809, 12, 110.4, PinMetric.Current, 10, false, true);
        TestAssert.Equal(9.2.ToString("0.##", System.Globalization.CultureInfo.CurrentCulture) + " A", pin.DisplayValue);
        pin.Update(5, 12, 60, PinMetric.Current, 10, false, true);
        TestAssert.Equal("5 A", pin.DisplayValue);
        TestAssert.Equal("+5 A", pin.Headroom);
    }

    private static void MissingValuesNeverDisplayAsZero()
    {
        var pin = new PinViewModel(1);
        pin.Update(null, null, null, PinMetric.Power, null, true, true);
        TestAssert.Equal("—", pin.DisplayValue);
        TestAssert.Equal("—", pin.Headroom);
        TestAssert.False(pin.ShowPeak, "No peak should be invented for an absent reading.");
    }

    private static void PeakHistoryCanBeClearedAcrossDevices()
    {
        var pin = new PinViewModel(1);
        pin.Update(10, 12, 120, PinMetric.Current, 9.2, true, true);
        pin.ClearPeakHistory();
        pin.Update(2, 12, 24, PinMetric.Current, 9.2, true, true);
        TestAssert.True(pin.PeakTop > 150, "The previous device's peak must not survive.");
    }

    private static void StaleReadingsAreRemovedFromThePanel()
    {
        var panel = new HardwarePanelViewModel(UiTestData.Plugin);
        var now = DateTimeOffset.UtcNow;
        panel.Apply(UiTestData.Frame(timestamp: now), new AppPreferences(), now);
        TestAssert.Equal(5d, panel.Pins[0].Current);
        panel.MarkExpired(now.AddSeconds(6), new AppPreferences());
        TestAssert.Equal("Stale", panel.State);
        TestAssert.Equal<double?>(null, panel.Pins[0].Current);
    }

    private static void MissingWireViewFaultsAreUnavailable()
    {
        var frame = UiTestData.Frame();
        var panel = new HardwarePanelViewModel(UiTestData.Plugin with { Id = "wireview-pro2" });
        panel.Apply(frame with { Plugins = [frame.Plugins[0] with { PluginId = "wireview-pro2" }] }, new AppPreferences(), frame.Timestamp);
        TestAssert.Equal("Unavailable", panel.Metrics.Single(metric => metric.Label == "Fault Status").Value);
    }

}

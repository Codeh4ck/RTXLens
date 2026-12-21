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
        runner.Run(MatchesIndependentActivityWithoutPinSensors);
        runner.Run(PinHeightUsesAFixedUpwardScale);
        runner.Run(MissingValuesNeverDisplayAsZero);
        runner.Run(PeakHistoryCanBeClearedAcrossDevices);
        runner.Run(StaleReadingsAreRemovedFromThePanel);
        runner.Run(MissingWireViewFaultsAreUnavailable);
        runner.Run(VoltageBarsFillUpwardFromTheAxisMinimum);
        runner.Run(PowerRangeFollowsCableRating);
        runner.Run(PinValuesUseAtMostTwoDecimals);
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

        ConnectionMatcher Replay(bool tied = false, bool stale = false, bool quiet = false)
        {
            var matcher = new ConnectionMatcher(inventory);
            for (var t = 0; t < 45; t++)
            {
                var now = origin.AddSeconds(t);
                var a = t % 7 < 3 ? 1 : 0;
                var b = tied ? a : ConnectionMatcher.Level(t);
                matcher.Add(new(1, t, now, [
                    new(new("generic-nvidia", "pci1", SensorComponent.GpuCore, SensorMetric.Utilization), SensorUnit.Percent, a * 75, now),
                    new(new("generic-nvidia", "pci2", SensorComponent.GpuBoard, SensorMetric.Power), SensorUnit.Watts, 60 + b * 90, now),
                    new(new("wireview-pro2", "COM7", SensorComponent.GpuConnector, SensorMetric.Current, 1),
                        SensorUnit.Amperes, 2 + b * (quiet ? 0.01 : 4) + Math.Sin(t) * 0.05, stale ? origin : now.AddSeconds(1)),
                    new(new("msi-psu", "psu", SensorComponent.PsuConnector, SensorMetric.Current, ConnectorId: "1"),
                        SensorUnit.Amperes, 3 + a * 19, now)
                ], [], []), origin);
            }

            return matcher;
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

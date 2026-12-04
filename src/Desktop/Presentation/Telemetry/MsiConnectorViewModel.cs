using System.Collections.ObjectModel;
using System.Globalization;
using RTXLens.Contracts.Enums;
using RTXLens.Contracts.Sensors;
using RTXLens.Presentation.Infrastructure;
using RTXLens.Presentation.Settings;

namespace RTXLens.Presentation.Telemetry;

public sealed class MsiConnectorViewModel(int connector) : ObservableObject
{
    public string Id { get; } = connector.ToString(CultureInfo.InvariantCulture);
    public string Name => "12V-2x6 · Connector " + Id;

    public string Total
    {
        get;
        private set => Set(ref field, value);
    } = "—";

    public string Spread
    {
        get;
        private set => Set(ref field, value);
    } = "—";

    public ObservableCollection<PinViewModel> Pins { get; } = [.. Enumerable.Range(1, 6).Select(pin => new PinViewModel(pin))];

    public bool AllPinsAtZero => Pins.All(pin => pin.Current == 0);
    public bool HasCurrent => Pins.Any(pin => pin.Current > 0);
    public bool ShowHeadroom { get; private set => Set(ref field, value); }

    public void Update(SensorReading[] readings, AppPreferences preferences, bool updateDetails = true, double? currentLimit = null)
    {
        var showHeadroom = preferences.ShowHeadroom && currentLimit is not null;

        foreach (var pin in Pins)
        {
            var reading = readings.FirstOrDefault(item => item.Identity.Component == SensorComponent.PsuPin
                && item.Identity.ConnectorId == Id && item.Identity.Channel == pin.Channel && item.Identity.Metric == SensorMetric.Current);

            pin.Update(reading?.Value, null, null, PinMetric.Current, currentLimit, preferences.ShowPeakHold, showHeadroom, notifyChanges: updateDetails);
        }

        if (!updateDetails)
        {
            return;
        }

        ShowHeadroom = showHeadroom;

        var currents = Pins.Select(pin => pin.Current).ToArray();
        var complete = currents.All(current => current.HasValue);
        var total = readings.FirstOrDefault(reading => reading.Identity is { Component: SensorComponent.PsuConnector, Metric: SensorMetric.Current } && reading.Identity.ConnectorId == Id)?.Value;

        total ??= complete ? currents.Sum(current => current!.Value) : null;

        Total = total is { } value ? value.ToString("0.##", CultureInfo.CurrentCulture) + " A" : "—";
        Spread = complete ? (currents.Max() - currents.Min())!.Value.ToString("0.##", CultureInfo.CurrentCulture) + " A" : "—";
    }
}

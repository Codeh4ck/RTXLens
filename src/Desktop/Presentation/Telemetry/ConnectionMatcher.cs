using RTXLens.Contracts.Discovery;
using RTXLens.Contracts.Enums;
using RTXLens.Contracts.Sensors;
using RTXLens.Plugins.GenericNvidia.Contracts;
using RTXLens.Plugins.Msi.Contracts;
using RTXLens.Plugins.WireView.Contracts;

namespace RTXLens.Presentation.Telemetry;

public sealed record ConnectionMatch(MonitorSource Source, string? GpuId, string Reason);

public sealed class ConnectionMatcher(HardwareInventory inventory)
{
    public const int SequenceSeconds = 27;

    private readonly Dictionary<(string Device, string? Connector, SensorMetric Metric), SortedDictionary<int, double>> _samples = [];
    private readonly Dictionary<string, SortedDictionary<int, double>> _work = [];

    private readonly Dictionary<string, HardwareDevice> _devices = inventory.Devices
        .Where(device => device.HardwareId is not null)
        .ToDictionary(device => device.HardwareId!);

    public static int Level(int second) => second switch
    {
        >= 4 and < 8 => 1,
        >= 11 and < 15 => 2,
        >= 18 and < 23 => 3,
        _ => 0
    };

    public void RecordWork(string gpu, int second, int level)
    {
        if (!_work.TryGetValue(gpu, out var values))
        {
            _work.Add(gpu, values = []);
        }

        values[second] = level;
    }

    public void Add(SensorSnapshot snapshot, DateTimeOffset start)
    {
        foreach (var reading in snapshot.AllSensors())
        {
            if (reading is not { Quality: ReadingQuality.Valid, Value: { } value } || !double.IsFinite(value))
            {
                continue;
            }

            var identity = reading.Identity;

            if (identity is not ({ PluginId: NvidiaIdentity.Id, Component: SensorComponent.GpuBoard, Metric: SensorMetric.Power }
                or { PluginId: NvidiaIdentity.Id, Component: SensorComponent.GpuCore, Metric: SensorMetric.Utilization }
                or { PluginId: WireViewIdentity.Id, Component: SensorComponent.GpuConnector, Metric: SensorMetric.Current }
                or { PluginId: MsiIdentity.Id, Component: SensorComponent.PsuConnector, Metric: SensorMetric.Current }))
            {
                continue;
            }

            var second = (int)Math.Floor((reading.ObservedAt - start).TotalSeconds);
            if (second < 0 || reading.ObservedAt > snapshot.Timestamp.AddSeconds(1))
            {
                continue;
            }

            var key = (identity.DeviceId, identity.ConnectorId, identity.Metric);
            if (!_samples.TryGetValue(key, out var values))
            {
                _samples.Add(key, values = []);
            }

            values[second] = value;
        }
    }

    public IReadOnlyDictionary<int, double>? Current(MonitorSource source) =>
        _devices.TryGetValue(source.HardwareId, out var monitor) ? _samples.GetValueOrDefault((monitor.DeviceId, source.ConnectorId, SensorMetric.Current)) : null;

    public IReadOnlyDictionary<int, double>? Activity(string gpuId, out string unit)
    {
        var address = _devices[gpuId].DeviceId;
        if (_samples.TryGetValue((address, null, SensorMetric.Power), out var power))
        {
            unit = "W";
            return power;
        }

        unit = "%";
        return _samples.GetValueOrDefault((address, null, SensorMetric.Utilization));
    }

    public bool Responded(string gpuId)
    {
        var address = _devices[gpuId].DeviceId;

        return new[] { SensorMetric.Utilization, SensorMetric.Power }.Any(metric =>
            _samples.TryGetValue((address, null, metric), out var readings)
            && Similarity(_work[gpuId], readings, true) >= 0.65);
    }

    public ConnectionMatch Match(MonitorSource source)
    {
        if (!_devices.TryGetValue(source.HardwareId, out var monitor) ||
            !_samples.TryGetValue((monitor.DeviceId, source.ConnectorId, SensorMetric.Current), out var response) || response.Count < 15)
        {
            return new(source, null, "Insufficient samples");
        }

        if (response.Values.Max() - response.Values.Min() < 0.5)
        {
            return new(source, null, "No clear current change");
        }

        var candidates = new List<(string Id, double Score)>();
        foreach (var gpu in _devices.Values.Where(device => device.PluginId == NvidiaIdentity.Id))
        {
            var id = gpu.HardwareId!;
            if (_work.Count > 0)
            {
                if (!_work.TryGetValue(id, out var pattern))
                {
                    return new(source, null, "Incomplete GPU test");
                }

                var complete = pattern.Count >= SequenceSeconds - 2 && pattern.Keys.Count(response.ContainsKey) >= 15;
                if (!complete)
                {
                    return new(source, null, "Incomplete sensor coverage");
                }

                candidates.Add((id, Similarity(pattern, response, true)));
            }
            else
            {
                var score = double.NegativeInfinity;
                foreach (var metric in new[] { SensorMetric.Power, SensorMetric.Utilization })
                {
                    if (_samples.TryGetValue((gpu.DeviceId, null, metric), out var reference)
                        && reference.Count >= 15 && reference.Keys.Count(response.ContainsKey) >= 15)
                    {
                        score = Math.Max(score, Similarity(reference, response, false));
                    }
                }

                if (!double.IsFinite(score))
                {
                    return new(source, null, "Missing GPU readings");
                }

                candidates.Add((id, score));
            }
        }

        var ranked = candidates.OrderByDescending(item => item.Score).ToArray();
        if (ranked.Length == 0 || ranked[0].Score < 0.82)
        {
            return new(source, null, "No repeatable match");
        }

        if (ranked.Length > 1 && ranked[0].Score - ranked[1].Score < 0.18)
        {
            return new(source, null, "Several GPUs responded");
        }

        return new(source, ranked[0].Id, "Strong match");
    }

    private static double Similarity(SortedDictionary<int, double> reference, SortedDictionary<int, double> response, bool active)
    {
        var best = 0d;

        for (var delay = -2; delay <= 2; delay++)
        {
            var pairs = reference
                .Where(item => response.ContainsKey(item.Key + delay))
                .Select(item => (Time: item.Key, X: item.Value, Y: response[item.Key + delay]))
                .ToArray();

            if (pairs.Length < 15 || pairs.Length < reference.Count * 0.65)
            {
                continue;
            }

            var range = pairs.Max(pair => pair.X) - pairs.Min(pair => pair.X);
            if (range < (active ? 1 : 8) || pairs.Max(pair => pair.Y) - pairs.Min(pair => pair.Y) < 0.5)
            {
                continue;
            }

            var mid = pairs.Min(pair => pair.X) + range * (active ? 0.2 : 0.5);
            var rises = 0;
            var falls = 0;

            for (var index = 1; index < pairs.Length; index++)
            {
                if (pairs[index].Time - pairs[index - 1].Time > 2)
                {
                    continue;
                }

                if (pairs[index].X > mid && pairs[index - 1].X <= mid)
                {
                    rises++;
                }

                if (pairs[index].X <= mid && pairs[index - 1].X > mid)
                {
                    falls++;
                }
            }

            if (rises < 2 || falls < 2)
            {
                continue;
            }

            var x = pairs.Average(pair => pair.X);
            var y = pairs.Average(pair => pair.Y);
            var covariance = pairs.Sum(pair => (pair.X - x) * (pair.Y - y));
            var scale = Math.Sqrt(pairs.Sum(pair => Math.Pow(pair.X - x, 2)) * pairs.Sum(pair => Math.Pow(pair.Y - y, 2)));

            if (scale > 0)
            {
                best = Math.Max(best, covariance / scale);
            }
        }

        return best;
    }
}

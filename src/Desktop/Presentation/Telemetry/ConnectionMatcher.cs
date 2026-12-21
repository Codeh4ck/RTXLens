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
    public const int StageCount = 5;
    public const int HoldSeconds = 5;
    public const int MinimumStepWatts = 8;
    public const int MaximumDelay = 2;

    public int ElapsedSeconds { get; private set; }

    private readonly Dictionary<(string Device, string? Connector, SensorMetric Metric), SortedDictionary<int, double>> _samples = [];
    private readonly Dictionary<string, List<int>> _stageEnds = [];

    private readonly Dictionary<string, HardwareDevice> _devices = inventory.Devices
        .Where(device => device.HardwareId is not null)
        .ToDictionary(device => device.HardwareId!);

    public static HashSet<MonitorSource> AutomaticSources(AssociationOverview overview, SensorSnapshot? snapshot, DateTimeOffset now)
    {
        var inventory = overview.Inventory;
        var gpus = inventory.Devices.Where(device => device.PluginId == NvidiaIdentity.Id).ToArray();
        HashSet<MonitorSource> matches = [];

        if (snapshot is null || gpus is not [{ HardwareId: not null, PreviousHardwareId: null }]
            || inventory.UnavailablePlugins.Contains(NvidiaIdentity.Id))
        {
            return matches;
        }

        var currents = snapshot.AllSensors().Where(item => item is
        {
            Identity: { Component: SensorComponent.GpuConnector or SensorComponent.PsuConnector, Metric: SensorMetric.Current },
            Quality: ReadingQuality.Valid, Value: >= 0 and < double.PositiveInfinity
        } && now - item.ObservedAt < TimeSpan.FromSeconds(5)).ToArray();

        foreach (var plugin in new[] { WireViewIdentity.Id, MsiIdentity.Id })
        {
            var monitors = inventory.Devices.Where(device => device.PluginId == plugin).ToArray();
            if (monitors is not [{ HardwareId: { } id, PreviousHardwareId: null } monitor] || inventory.UnavailablePlugins.Contains(plugin))
            {
                continue;
            }

            var readings = currents.Where(item => item.Identity.PluginId == plugin && item.Identity.DeviceId == monitor.DeviceId).ToArray();
            var connectors = plugin == MsiIdentity.Id ? monitor.Connectors : new string?[] { null };

            if (readings.Length != connectors.Length || !readings.Select(item => item.Identity.ConnectorId).ToHashSet().SetEquals(connectors)
                || readings.Where(item => item.Value > 0.1).ToArray() is not [var active])
            {
                continue;
            }

            var source = new MonitorSource(plugin, id, active.Identity.ConnectorId);
            if (!overview.Settings.Links.Any(link => link.Source == source || (link.Source.PluginId == plugin && link.GpuId is not null)))
            {
                matches.Add(source);
            }
        }

        return matches;
    }

    public static int StageSeconds(int stage) => stage is 0 or 4 ? 3 : HoldSeconds;

    public void RecordStage(string gpu, int lastSecond)
    {
        if (!_stageEnds.TryGetValue(gpu, out var ends))
        {
            _stageEnds.Add(gpu, ends = []);
        }

        ends.Add(lastSecond);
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
            ElapsedSeconds = Math.Max(ElapsedSeconds, second + 1);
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

    public bool Responded(string gpuId) => BoardStages(gpuId) is { } watts && Responded(watts);

    private static bool Responded(double[] watts) =>
        watts[3] - watts[0] >= 30 && watts[2] - watts[1] >= MinimumStepWatts && watts[3] - watts[2] >= MinimumStepWatts
        && watts[3] - watts[4] >= (watts[3] - watts[0]) * 0.5;

    public double[]? BoardStages(string gpuId) =>
        _stageEnds.TryGetValue(gpuId, out var ends) &&
        _samples.TryGetValue((_devices[gpuId].DeviceId, null, SensorMetric.Power), out var watts)
            ? StageValues(ends, watts) : null;

    private static double[]? StageValues(List<int> ends, SortedDictionary<int, double> readings, int delay = 0)
    {
        if (ends.Count != StageCount)
        {
            return null;
        }

        var values = new double[StageCount];
        for (var stage = 0; stage < StageCount; stage++)
        {
            var seconds = StageSeconds(stage);

            var samples = Enumerable
                .Range(ends[stage] - seconds + 1 + delay, seconds)
                .Where(readings.ContainsKey)
                .Select(time => readings[time])
                .Order()
                .ToArray();

            if (samples.Length < seconds - 1)
            {
                return null;
            }

            values[stage] = (samples[(samples.Length - 1) / 2] + samples[samples.Length / 2]) / 2;
        }

        return values;
    }

    private static double StageSimilarity(double[] watts, double[] amps)
    {
        var rise = amps[3] - amps[0];
        if (rise < 0.5 || (watts[1] - watts[0] >= MinimumStepWatts && amps[1] - amps[0] < rise * 0.08)
            || amps[2] - amps[1] < rise * 0.1
            || amps[3] - amps[2] < rise * 0.1 || amps[3] - amps[4] < rise * 0.25)
        {
            return 0;
        }

        var span = watts[3] - watts[0];
        var error = Enumerable.Range(0, StageCount).Max(i => Math.Abs((watts[i] - watts[0]) / span - ((amps[i] - amps[0]) / rise)));

        return 1 - error;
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
            if (_stageEnds.Count > 0)
            {
                if (BoardStages(id) is not { } watts || !Responded(watts))
                {
                    return new(source, null, "Incomplete GPU test");
                }

                var score = double.NegativeInfinity;
                for (var delay = 0; delay <= MaximumDelay; delay++)
                {
                    if (StageValues(_stageEnds[id], response, delay) is { } amps)
                    {
                        score = Math.Max(score, StageSimilarity(watts, amps));
                    }
                }

                if (!double.IsFinite(score))
                {
                    return new(source, null, "Incomplete sensor coverage");
                }

                candidates.Add((id, score));
            }
            else
            {
                var score = double.NegativeInfinity;
                foreach (var metric in new[] { SensorMetric.Power, SensorMetric.Utilization })
                {
                    if (_samples.TryGetValue((gpu.DeviceId, null, metric), out var reference)
                        && reference.Count >= 15 && reference.Keys.Count(response.ContainsKey) >= 15)
                    {
                        score = Math.Max(score, CurrentSimilarity(reference, response));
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

    private static double CurrentSimilarity(SortedDictionary<int, double> reference, SortedDictionary<int, double> current)
    {
        var smoothed = new SortedDictionary<int, double>();
        var window = new Queue<double>();

        int? previous = null;

        foreach (var (second, value) in reference)
        {
            if (previous != second - 1)
            {
                window.Clear();
            }

            window.Enqueue(value);
            if (window.Count > 3)
            {
                window.Dequeue();
            }

            smoothed[second] = window.Average();
            previous = second;
        }

        return Math.Max(Similarity(reference, current), Similarity(smoothed, current));
    }

    private static double Similarity(SortedDictionary<int, double> reference, SortedDictionary<int, double> response)
    {
        var best = 0d;

        for (var delay = -MaximumDelay; delay <= MaximumDelay; delay++)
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
            var responseRange = pairs.Max(pair => pair.Y) - pairs.Min(pair => pair.Y);
            if (range < 8 || responseRange < 0.5)
            {
                continue;
            }

            var mid = pairs.Min(pair => pair.X) + range * 0.5;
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

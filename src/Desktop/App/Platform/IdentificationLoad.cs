using RTXLens.Contracts.Enums;
using RTXLens.Contracts.Sensors;
using RTXLens.Plugins.GenericNvidia.Contracts;
using RTXLens.Presentation.Telemetry;

namespace RTXLens.App.Platform;

internal sealed class IdentificationLoad(string deviceId)
{
    public const int MaximumDutyPercent = 40;
    public const int StageTimeoutSeconds = 25;
    public const int MaximumSeconds = (3 * StageTimeoutSeconds) + 15;
    private const int StopWatts = 150;
    private const int ToleranceWatts = 5;

    private static readonly TimeSpan MaximumSampleGap = TimeSpan.FromMilliseconds(1500);
    private static readonly TimeSpan ExcursionBudget = TimeSpan.FromSeconds(ConnectionMatcher.HoldSeconds / 4d);

    private int _dutyPercent;
    private TimeSpan _stageStarted;
    private DateTimeOffset _adjustAfter;
    private DateTimeOffset? _holdStarted;
    private TimeSpan _outsideBand;
    private double _previousWatts;
    private double _startingWatts;
    private int _startingDuty;
    private double _idleWatts;
    private int? _plateauWatts;

    private int DutyLimit => Stage switch { 1 => 18, 2 => 30, 3 => MaximumDutyPercent, _ => 0 };

    public double BoardWatts { get; private set; }
    public int Stage { get; private set; }
    public int TargetWatts => Stage switch { 1 => 60, 2 => 100, 3 => 140, _ => 0 };
    public int MeasuredTarget => _plateauWatts ?? TargetWatts;
    public bool Complete => Stage == ConnectionMatcher.StageCount;
    public bool Holding => _holdStarted.HasValue;
    public double HeldSeconds => _holdStarted is { } start ? (LastSample - start).TotalSeconds : 0;
    public DateTimeOffset LastSample { get; private set; }

    public DateTimeOffset CheckPower(SensorSnapshot snapshot, DateTimeOffset now)
    {
        var power = snapshot.AllSensors().FirstOrDefault(item =>
            item.Identity is { PluginId: NvidiaIdentity.Id, Component: SensorComponent.GpuBoard, Metric: SensorMetric.Power }
            && item.Identity.DeviceId == deviceId);

        if (power is not { Quality: ReadingQuality.Valid, Unit: SensorUnit.Watts, Value: > 0 and < double.PositiveInfinity }
            || power.ObservedAt > now || now - power.ObservedAt > MaximumSampleGap
            || power.ObservedAt < LastSample)
        {
            throw new InvalidOperationException("Automatic identification needs fresh GPU board power readings. Try Observe activity.");
        }

        BoardWatts = power.Value.Value;

        return BoardWatts >= StopWatts
            ? throw new InvalidOperationException($"Identification stopped at {BoardWatts:0.#} W of board power. Try Observe activity.")
            : power.ObservedAt;
    }

    public int Update(SensorSnapshot snapshot, DateTimeOffset now, TimeSpan elapsed)
    {
        var observed = CheckPower(snapshot, now);
        var stageTime = elapsed - _stageStarted;
        var rampLimit = TimeSpan.FromSeconds(StageTimeoutSeconds);
        var window = TimeSpan.FromSeconds(ConnectionMatcher.HoldSeconds) + MaximumSampleGap;

        if (observed > LastSample && !Holding && _dutyPercent > 0 && BoardWatts < TargetWatts - ToleranceWatts
            && BoardWatts - _startingWatts >= ConnectionMatcher.MinimumStepWatts
            && (_dutyPercent == DutyLimit || stageTime + window >= rampLimit))
        {
            _plateauWatts = (int)Math.Round(BoardWatts);
        }

        var deviation = TargetWatts == 0 ? 0 : Math.Abs(MeasuredTarget - BoardWatts);
        var inRange = deviation <= ToleranceWatts;
        var gap = observed - LastSample;

        // Measure excursons in sensor time so faster polling does not penalize a brief dip.
        if (Holding && gap > TimeSpan.Zero)
        {
            if (!inRange)
            {
                _outsideBand += gap;
            }

            if (gap > MaximumSampleGap || _outsideBand > ExcursionBudget || deviation > 2 * ToleranceWatts
                || (Stage == 0 && Math.Abs(BoardWatts - _idleWatts) > ConnectionMatcher.MinimumStepWatts)
                || (TargetWatts != 0 && BoardWatts > StopWatts - ToleranceWatts))
            {
                _holdStarted = null;
                _plateauWatts = null;
                inRange = TargetWatts == 0 || Math.Abs(TargetWatts - BoardWatts) <= ToleranceWatts;
            }
        }

        var grace = Holding && TargetWatts != 0 ? window : TimeSpan.Zero;
        if (elapsed.TotalSeconds >= MaximumSeconds || stageTime >= rampLimit + grace)
        {
            var stage = TargetWatts == 0 ? "idle readings" : $"a {ConnectionMatcher.HoldSeconds}-second window near {TargetWatts} W";
            throw new InvalidOperationException($"Could not verify {stage} in time. Last reading was {BoardWatts:0.#} W at {_dutyPercent}% probe duty. Try Observe activity.");
        }

        if (Complete || observed == LastSample)
        {
            return _dutyPercent;
        }

        LastSample = observed;
        if (inRange)
        {
            if (!Holding)
            {
                _holdStarted = observed;
                _outsideBand = TimeSpan.Zero;
                if (Stage == 0)
                {
                    _idleWatts = BoardWatts;
                }
            }

            if (HeldSeconds < ConnectionMatcher.StageSeconds(Stage))
            {
                return _dutyPercent;
            }

            Stage++;

            _holdStarted = null;
            _plateauWatts = null;
            _stageStarted = elapsed;
            _startingWatts = BoardWatts;
            _startingDuty = _dutyPercent;

            if (TargetWatts == 0)
            {
                _dutyPercent = 0;
                return 0;
            }
        }

        if (BoardWatts <= TargetWatts + ToleranceWatts && (Holding || LastSample < _adjustAfter))
        {
            return _dutyPercent;
        }

        var error = TargetWatts - BoardWatts;
        var change = error switch
        {
            < -15 => -4,
            < -ToleranceWatts => -1,
            <= ToleranceWatts => 0,
            _ when BoardWatts >= 120 && BoardWatts - _previousWatts > 10 => 0,
            _ when BoardWatts >= 120 || error < 20 => 1,
            _ => 2
        };

        var ceiling = DutyLimit;
        if (BoardWatts < _startingWatts + 5)
        {
            ceiling = Math.Min(ceiling, _startingDuty + 10);
        }

        _previousWatts = BoardWatts;
        _adjustAfter = now.AddMilliseconds(900);
        _dutyPercent = Math.Clamp(_dutyPercent + change, 0, ceiling);

        return _dutyPercent;
    }
}

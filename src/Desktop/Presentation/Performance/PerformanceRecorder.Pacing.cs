using RTXLens.Contracts.Monitoring;

namespace RTXLens.Presentation.Performance;

public sealed partial class PerformanceRecorder
{
    private Guid? _framePacingStream;
    private DateTimeOffset _framePacingFrom;

    public Guid? GetFramePacingCapture()
    {
        using (_recordingLock.EnterScope())
        {
            return _recording && _mode == "live" && _traces.GetValueOrDefault(PerformanceTrace.FrameTimeIdentity.Key)?.Selected == true
                ? Guid.ParseExact(_sessionId, "N") : null;
        }
    }

    public void StopFramePacingCapture(Guid capture)
    {
        using (_recordingLock.EnterScope())
        {
            if (!_recording || _sessionId != capture.ToString("N"))
            {
                return;
            }

            StopCore("Recording complete.");
        }

        Changed?.Invoke();
    }

    public void AcceptFramePacing(Guid capture, FramePacingPage page)
    {
        using (_recordingLock.EnterScope())
        {
            if (GetFramePacingCapture() != capture || !_traces.TryGetValue(PerformanceTrace.FrameTimeIdentity.Key, out var state))
            {
                return;
            }

            var now = _clock.GetUtcNow();
            if (page.Interrupted)
            {
                AddGap(state);
            }

            foreach (var batch in page.Batches)
            {
                foreach (var frame in batch.Frames)
                {
                    if (frame.DisplayedAt <= _framePacingFrom || frame.DisplayedAt > now || frame.DisplayedAt <= state.LastRecorded
                        || frame.Milliseconds is not (> 0 and <= 2000)
                        || frame.DisplayedAt.AddMilliseconds(-frame.Milliseconds) < _framePacingFrom)
                    {
                        continue;
                    }

                    if (_framePacingStream != batch.Stream)
                    {
                        AddGap(state);
                        _framePacingStream = batch.Stream;
                    }

                    if (!RecordSample(state, frame.DisplayedAt, frame.Milliseconds))
                    {
                        break;
                    }
                }
            }

            UpdateDuration();
        }

        Changed?.Invoke();
    }

    private void SetFramePacingAvailability(bool available, DateTimeOffset now)
    {
        var key = PerformanceTrace.FrameTimeIdentity.Key;
        if (!_traces.TryGetValue(key, out var state))
        {
            if (!available || _traces.Count >= MaximumTraces)
            {
                return;
            }

            state = CreateFrameRateTrace(PerformanceTrace.FrameTimeIdentity, _traces.Count, now);
            _traces.Add(key, state);
        }

        state.Available = available;
        state.LastSeen = now;

        if (!available)
        {
            AddGap(state);
        }
    }
}

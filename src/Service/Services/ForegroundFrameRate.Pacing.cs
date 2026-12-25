using RTXLens.Contracts.Monitoring;

namespace RTXLens.Service.Services;

internal sealed partial class ForegroundFrameRate
{
    private readonly Guid _pacingInstance = Guid.NewGuid();
    private readonly Queue<(long Sequence, FramePacingBatch Batch)> _pacingBatches = new();
    private Guid _pacingCapture;
    private int _pacingSession;
    private long _pacingSequence;
    private DateTimeOffset _pacingUntil;
    private (Target Target, PresentMonFrameSamples Samples)? _activePacing;

    public FramePacingPage ReadPacing(int session, Guid capture, Guid? instance, long after, bool flush = false)
    {
        using (_frameRateLock.EnterScope())
        {
            var now = time.GetUtcNow();
            var interrupted = instance.HasValue && instance != _pacingInstance;

            if (_pacingCapture != capture || _pacingSession != session || now >= _pacingUntil)
            {
                interrupted |= instance.HasValue;

                _pacingBatches.Clear();

                _pacingCapture = capture;
                _pacingSession = session;
            }

            _pacingUntil = now.Add(RequestLifetime);
            _lastDesktopRequest = now;

            ReadSession(session, includeDisplay: false, now);

            if (flush && _activePacing is { } active && active.Target.Session == session)
            {
                PublishPacing(active.Target, now, active.Samples.FlushPacing());
            }

            interrupted |= _pacingBatches.TryPeek(out var oldest) && after > 0 && after < oldest.Sequence - 1;

            var since = interrupted ? 0 : after;

            return new(_pacingInstance, _pacingSequence, interrupted,
                [.. _pacingBatches.Where(entry => entry.Sequence > since).Select(entry => entry.Batch)]);
        }
    }

    private void PublishPacing(Target target, DateTimeOffset now, FramePacingBatch? batch)
    {
        if (batch is null || target.Session != _pacingSession || now >= _pacingUntil)
        {
            return;
        }

        _pacingBatches.Enqueue((++_pacingSequence, batch));
        if (_pacingBatches.Count > 8)
        {
            _pacingBatches.Dequeue();
        }
    }
}

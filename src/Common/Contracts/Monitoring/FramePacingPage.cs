namespace RTXLens.Contracts.Monitoring;

public sealed record FramePacingPage(Guid Instance, long LastSequence, bool Interrupted, FramePacingBatch[] Batches);

public sealed record FramePacingBatch(Guid Stream, DisplayedFrame[] Frames);

public readonly record struct DisplayedFrame(DateTimeOffset DisplayedAt, double Milliseconds);

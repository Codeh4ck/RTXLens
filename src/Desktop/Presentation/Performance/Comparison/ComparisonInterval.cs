namespace RTXLens.Presentation.Performance.Comparison;

public readonly record struct ComparisonInterval(double Start, double End)
{
    public double Duration => Math.Max(0, End - Start);

    public ComparisonInterval Intersect(ComparisonInterval other) => new(Math.Max(Start, other.Start), Math.Min(End, other.End));
}

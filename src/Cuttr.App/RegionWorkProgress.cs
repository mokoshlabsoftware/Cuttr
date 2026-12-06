namespace Cuttr.App;

public sealed class RegionWorkProgress
{
    public int Completed { get; set; }
    public int Total { get; set; }
    public double Fraction { get; set; }
    public int Layers { get; set; }
    public int Prompts { get; set; }
    public int NewMasks { get; set; }
    public double? RemainingSeconds { get; set; }
}

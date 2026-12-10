namespace PixelWizard.Core.Timeline;

public sealed class TimelineOptions
{
    private int _max = 10_000;

    /// <summary>Maximum events kept in memory; the oldest are dropped first. Must be at least 1.</summary>
    public int MaxEventsInMemory
    {
        get => _max;
        set
        {
            if (value < 1) throw new ArgumentOutOfRangeException(nameof(value), "MaxEventsInMemory must be >= 1.");
            _max = value;
        }
    }

    /// <summary>Longest message or field value kept; longer text is truncated.</summary>
    public int MaxTextLength { get; set; } = 4096;
}

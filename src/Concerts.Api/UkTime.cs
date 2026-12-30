namespace Concerts.Api;

/// <summary>The site's clock: UK time (GMT/BST), which is what "today" means to its owner.</summary>
public static class UkTime
{
    public static readonly TimeZoneInfo Zone = Find();

    private static TimeZoneInfo Find()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById("Europe/London"); }
        catch (TimeZoneNotFoundException) { return TimeZoneInfo.Utc; }
    }

    public static DateOnly DayOf(DateTime utc) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utc, Zone));
    public static DateOnly Today() => DayOf(DateTime.UtcNow);
}

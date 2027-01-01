namespace Concerts.Api.Data;

public enum ConcertKind
{
    /// <summary>One night: a headliner (or a few) and their openers.</summary>
    Concert,

    /// <summary>A festival, over one or more days. Its acts are the ones you saw.</summary>
    Festival,
}

/// <summary>
/// One concert or festival you've been to, or have a ticket for. Which of the two is worked out from its date
/// (<see cref="IsUpcoming"/>), so a concert moves from Upcoming to the main list by itself the day after.
/// </summary>
public class Concert : ITimestamped
{
    public int Id { get; set; }
    public ConcertKind Kind { get; set; }

    /// <summary>Your own title for it. Usually empty: the page then shows the headliners, or the festival.</summary>
    public string? Name { get; set; }

    /// <summary>Always known, even when the day isn't. With a date, it's the date's year.</summary>
    public int Year { get; set; }

    /// <summary>The day (a festival: its first day), or null when only the year is known.</summary>
    public DateOnly? Date { get; set; }

    /// <summary>A festival's last day.</summary>
    public DateOnly? EndDate { get; set; }

    public int? VenueId { get; set; }
    public Venue? Venue { get; set; }
    public int? TourId { get; set; }
    public Tour? Tour { get; set; }
    public int? FestivalId { get; set; }
    public Festival? Festival { get; set; }

    /// <summary>What one ticket cost, in <see cref="Currency"/>. Null when you don't remember.</summary>
    public decimal? TicketPrice { get; set; }

    /// <summary>ISO 4217, e.g. "GBP".</summary>
    public string Currency { get; set; } = "GBP";

    /// <summary>The night as a whole, 0–10, or 11 for an all-time favourite. Each act has its own too.</summary>
    public decimal? Rating { get; set; }

    /// <summary>Who you went with.</summary>
    public List<string> Companions { get; set; } = [];

    public string? Notes { get; set; }

    /// <summary>Everyone who played, headliners and openers, in <see cref="Act.Order"/>.</summary>
    public List<Act> Acts { get; set; } = [];

    /// <summary>Your own photos of it, in no order (PhotosEndpoints.InOrder).</summary>
    public List<Photo> Photos { get; set; } = [];

    /// <summary>When your own poster (ConcertPoster) was last changed; null without one. Versions its link.</summary>
    public DateTime? PosterUpdatedAt { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    /// <summary>Still to come: it ends today or later. With only a year, that year hasn't started yet.</summary>
    public bool IsUpcoming(DateOnly today) => (EndDate ?? Date) is { } last ? last >= today : Year > today.Year;

    /// <summary>What it's called: your title, the festival and its year, or the headliners.</summary>
    public string Title()
    {
        if (!string.IsNullOrWhiteSpace(Name)) return Name;
        if (Kind == ConcertKind.Festival && Festival is not null)
            return Festival.Name.Contains(Year.ToString()) ? Festival.Name : $"{Festival.Name} {Year}";
        var headliners = Acts.Where(a => a.Role == ActRole.Headliner).OrderBy(a => a.Order).Select(a => a.Band.Name).ToList();
        if (headliners.Count == 0) headliners = Acts.OrderBy(a => a.Order).Take(1).Select(a => a.Band.Name).ToList();
        return headliners.Count switch
        {
            0 => "Concert",
            1 => headliners[0],
            _ => $"{string.Join(", ", headliners.SkipLast(1))} & {headliners[^1]}",
        };
    }
}

public enum ActRole
{
    Headliner,
    Opener,
}

/// <summary>A band's set at a concert. A concert can have any number.</summary>
public class Act
{
    public int Id { get; set; }
    public int ConcertId { get; set; }
    public Concert Concert { get; set; } = null!;
    public int BandId { get; set; }
    public Band Band { get; set; } = null!;

    public ActRole Role { get; set; }

    /// <summary>The order in the form: headliners first, then openers from the first one on stage.</summary>
    public int Order { get; set; }

    /// <summary>Which day of a festival.</summary>
    public DateOnly? Day { get; set; }

    /// <summary>How good their set was, 0–10, or 11 for an all-time favourite.</summary>
    public decimal? Rating { get; set; }

    public string? Notes { get; set; }

    /// <summary>
    /// Their set list on setlist.fm: only the pointer to it. The songs are asked for when the popup opens and
    /// kept in memory for a day (SetlistFmClient), never in the database.
    /// </summary>
    public string? SetlistFmId { get; set; }
    public string? SetlistFmUrl { get; set; }
}

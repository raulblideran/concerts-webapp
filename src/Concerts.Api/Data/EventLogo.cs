namespace Concerts.Api.Data;

/// <summary>A tour or a festival: both can have a logo of their own (EventLogo), shown on the ticket.</summary>
public interface IHasLogo
{
    int Id { get; }
    string Name { get; }

    /// <summary>When its logo was last changed; null without one. Versions the logo's link.</summary>
    DateTime? LogoUpdatedAt { get; set; }

    /// <summary>When it was looked up; null means not yet (or nobody answered), so it's tried again.</summary>
    DateTime? LogoLookedUpAt { get; set; }
}

/// <summary>Our own copy of a tour's or a festival's logo, see-through. It belongs to one or the other.</summary>
public class EventLogo
{
    public int Id { get; set; }
    public int? TourId { get; set; }
    public Tour? Tour { get; set; }
    public int? FestivalId { get; set; }
    public Festival? Festival { get; set; }
    public required string ContentType { get; set; }
    public required byte[] Data { get; set; }

    /// <summary>Where it came from, or null for one you added.</summary>
    public string? SourceUrl { get; set; }
}

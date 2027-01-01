namespace Concerts.Api.Data;

/// <summary>Where a concert was. Looked up on OpenStreetMap, or typed in.</summary>
public class Venue : ITimestamped
{
    public int Id { get; set; }
    public required string Name { get; set; }
    public string? Street { get; set; }
    public string? City { get; set; }
    public string? Region { get; set; }
    public string? Postcode { get; set; }
    public string? Country { get; set; }

    /// <summary>ISO 3166-1, e.g. "GB".</summary>
    public string? CountryCode { get; set; }

    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public string? Website { get; set; }
    public int? Capacity { get; set; }

    /// <summary>"node", "way" or "relation", with <see cref="OsmId"/>: the same place, however its name is spelt.</summary>
    public string? OsmType { get; set; }
    public long? OsmId { get; set; }
    public string? WikidataId { get; set; }

    /// <summary>When its place was last looked for, if it was saved without one (VenuePlaces). Null: still to do.</summary>
    public DateTime? LookedUpAt { get; set; }

    public List<Concert> Concerts { get; set; } = [];

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

/// <summary>A tour, by its headliner: two bands' tours can share a name.</summary>
public class Tour : ITimestamped, IHasLogo
{
    public int Id { get; set; }
    public required string Name { get; set; }
    public int? BandId { get; set; }
    public Band? Band { get; set; }
    public DateTime? LogoUpdatedAt { get; set; }
    public DateTime? LogoLookedUpAt { get; set; }
    public List<Concert> Concerts { get; set; } = [];
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

/// <summary>A festival, whichever year: "Download Festival". Each year you went is a Concert.</summary>
public class Festival : ITimestamped, IHasLogo
{
    public int Id { get; set; }
    public required string Name { get; set; }
    public DateTime? LogoUpdatedAt { get; set; }
    public DateTime? LogoLookedUpAt { get; set; }
    public List<Concert> Concerts { get; set; } = [];
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

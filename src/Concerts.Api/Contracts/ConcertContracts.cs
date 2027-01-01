using System.Text.RegularExpressions;
using Concerts.Api.Data;
using Concerts.Api.Endpoints;

namespace Concerts.Api.Contracts;

/// <summary>A tour or a festival.</summary>
public record EventDto(int Id, string Name, string? LogoUrl)
{
    public static EventDto? From(Tour? t) => t is null ? null : From(t, "tours");
    public static EventDto? From(Festival? f) => f is null ? null : From(f, "festivals");

    // The version makes the link change with the logo, so browsers can keep it for good.
    private static EventDto From(IHasLogo e, string kind) =>
        new(e.Id, e.Name, e.LogoUpdatedAt is { } at ? $"/api/{kind}/{e.Id}/logo?v={at.Ticks}" : null);
}

public record ConcertDto(
    int Id,
    ConcertKind Kind,
    // what to call it: your own name for it, the festival, or the headliners (Concert.Title).
    string Title,
    string? Name,
    int Year,
    DateOnly? Date,
    DateOnly? EndDate,
    bool Upcoming,
    VenueDto? Venue,
    EventDto? Tour,
    EventDto? Festival,
    decimal? TicketPrice,
    string Currency,
    decimal? Rating,
    List<string> Companions,
    string? Notes,
    string? PosterUrl,
    List<ActDto> Acts,
    // how many photos it has, and the first few for its ticket
    int PhotoCount,
    List<PhotoDto> Photos,
    DateTime CreatedAt,
    DateTime UpdatedAt)
{
    /// <summary>Expects the venue, tour, festival, photos and acts with their bands loaded (ConcertsEndpoints.Whole).</summary>
    public static ConcertDto From(Concert c) => new(
        c.Id, c.Kind, c.Title(), c.Name, c.Year, c.Date, c.EndDate, c.IsUpcoming(UkTime.Today()),
        c.Venue is null ? null : VenueDto.From(c.Venue),
        EventDto.From(c.Tour), EventDto.From(c.Festival),
        c.TicketPrice, c.Currency, c.Rating, c.Companions, c.Notes,
        c.PosterUpdatedAt is { } at ? $"/api/concerts/{c.Id}/poster?v={at.Ticks}" : null,
        c.Acts.OrderBy(a => a.Order).ThenBy(a => a.Id).Select(ActDto.From).ToList(),
        c.Photos.Count, c.Photos.InOrder().Take(6).Select(PhotoDto.From).ToList(),
        c.CreatedAt, c.UpdatedAt);
}

/// <summary>One of your photos. Its pictures are at /api/photos/{id}/{full|screen|small}?v={v}.</summary>
public record PhotoDto(int Id, int ConcertId, int? ActId, string V, DateTime? TakenAt, int Width, int Height)
{
    public static PhotoDto From(Photo p) => new(p.Id, p.ConcertId, p.ActId, p.Key[..8], p.TakenAt, p.Width, p.Height);
}

public record ActDto(
    int Id,
    BandSummaryDto Band,
    ActRole Role,
    DateOnly? Day,
    decimal? Rating,
    string? Notes,
    string? SetlistFmId,
    string? SetlistFmUrl)
{
    public static ActDto From(Act a) => new(a.Id, BandSummaryDto.From(a.Band), a.Role, a.Day, a.Rating, a.Notes, a.SetlistFmId, a.SetlistFmUrl);
}

/// <summary>A band as concerts carry it: enough to draw it and to filter by.</summary>
public record BandSummaryDto(
    int Id,
    string Name,
    List<string> Genres,
    string? Country,
    string? PhotoUrl,
    string? LogoUrl,
    string? ArtUrl,
    // false until it has been looked up, which happens just after it's added.
    bool Synced)
{
    public static BandSummaryDto From(Band b) => new(
        b.Id, b.Name, b.Genres, b.Country,
        ImageUrl(b.Id, "photo", b.PhotoUpdatedAt), ImageUrl(b.Id, "logo", b.LogoUpdatedAt), ImageUrl(b.Id, "art", b.ArtUpdatedAt),
        b.SyncedAt is not null);

    // The version makes the link change with the picture, so browsers can keep it for good.
    public static string? ImageUrl(int id, string kind, DateTime? updatedAt) =>
        updatedAt is { } at ? $"/api/bands/{id}/image/{kind}?v={at.Ticks}" : null;
}

public record BandDto(
    int Id,
    string Name,
    List<string> Genres,
    string? Country,
    int? FormedYear,
    string? Bio,
    string? Website,
    string? AudioDbId,
    string? MusicBrainzId,
    string? PhotoUrl,
    string? LogoUrl,
    string? ArtUrl,
    bool Synced,
    bool WantToSee,
    List<PictureCredit> Credits)
{
    public static BandDto From(Band b, List<PictureCredit>? credits = null)
    {
        var s = BandSummaryDto.From(b);
        return new(b.Id, b.Name, b.Genres, b.Country, b.FormedYear, b.Bio, b.Website, b.AudioDbId, b.MusicBrainzId,
            s.PhotoUrl, s.LogoUrl, s.ArtUrl, s.Synced, b.WantToSee, credits ?? []);
    }
}

/// <summary>Who took one of a band's pictures, for the ones whose licence asks for it to be said.</summary>
public record PictureCredit(BandImageKind Kind, string Text, string? Url);

/// <summary>One of the pictures offered for a band, chosen.</summary>
public record PictureChoice(string? Url, string? Credit, string? Page);

public record VenueDto(
    int Id,
    string Name,
    string? Street,
    string? City,
    string? Region,
    string? Postcode,
    string? Country,
    string? CountryCode,
    double? Latitude,
    double? Longitude,
    string? Website,
    int? Capacity,
    string? OsmType,
    long? OsmId,
    string? WikidataId)
{
    public static VenueDto From(Venue v) => new(
        v.Id, v.Name, v.Street, v.City, v.Region, v.Postcode, v.Country, v.CountryCode, v.Latitude, v.Longitude,
        v.Website, v.Capacity, v.OsmType, v.OsmId, v.WikidataId);
}

// ---------- requests ----------

/// <summary>
/// A concert to add or change. Its band, venue, tour and festival are found among the ones the site has, or added
/// (ConcertWriter), so the form never needs a separate step for them.
/// </summary>
public record ConcertUpsertRequest(
    ConcertKind Kind,
    string? Name,
    int? Year,
    DateOnly? Date,
    DateOnly? EndDate,
    VenueRequest? Venue,
    string? Tour,
    string? Festival,
    decimal? TicketPrice,
    string? Currency,
    decimal? Rating,
    List<string>? Companions,
    string? Notes,
    List<ActRequest>? Acts)
{
    public const int MaxActs = 200;

    public Dictionary<string, string[]> Validate()
    {
        var errors = new Dictionary<string, string[]>();
        void Add(string key, string message) => errors.TryAdd(key, [message]);

        if (!Enum.IsDefined(Kind)) Add(nameof(Kind), "It must be a concert or a festival.");
        if (Name?.Length > 300) Add(nameof(Name), "That name is too long.");

        // tickets go on sale a year or two ahead
        var thisYear = UkTime.Today().Year;
        if (Date is null && Year is null) Add(nameof(Date), "When was it? The year is enough.");
        if ((Date?.Year ?? Year) is { } y && (y < 1950 || y > thisYear + 5)) Add(nameof(Date), "That year looks wrong.");
        if (EndDate is { } end)
        {
            if (Kind != ConcertKind.Festival) Add(nameof(EndDate), "Only a festival has a last day.");
            else if (Date is not { } start) Add(nameof(EndDate), "Give its first day too.");
            else if (end < start) Add(nameof(EndDate), "Its last day is before its first.");
            else if (end.DayNumber - start.DayNumber > 31) Add(nameof(EndDate), "That's a very long festival. Check its days.");
        }
        if (Kind == ConcertKind.Festival && string.IsNullOrWhiteSpace(Festival)) Add(nameof(Festival), "Which festival was it?");
        if (Festival?.Length > 300) Add(nameof(Festival), "That festival's name is too long.");
        if (Tour?.Length > 300) Add(nameof(Tour), "That tour's name is too long.");

        if (TicketPrice is < 0 or > 100_000) Add(nameof(TicketPrice), "That ticket price looks wrong.");
        if (!string.IsNullOrWhiteSpace(Currency) && !Regex.IsMatch(Currency.Trim(), "^[A-Za-z]{3}$")) Add(nameof(Currency), "The currency must be three letters, like GBP.");
        if (Rating is < 0 or > 11) Add(nameof(Rating), "Ratings go from 0 to 11.");
        if (Companions?.Count > 50 || Companions?.Any(x => x?.Length > 100) == true) Add(nameof(Companions), "Too many people, or a name that's too long.");
        if (Notes?.Length > 4000) Add(nameof(Notes), "Those notes are too long.");

        if (Acts is not { Count: > 0 }) Add(nameof(Acts), "Who played?");
        else if (Acts.Count > MaxActs) Add(nameof(Acts), "That's a lot of bands.");
        else
        {
            if (Acts.Select(a => a.Error()).FirstOrDefault(e => e is not null) is { } error) Add(nameof(Acts), error);
            else if (Kind == ConcertKind.Concert && Acts.All(a => a.Role != ActRole.Headliner)) Add(nameof(Acts), "Who was the headliner?");
            else if (Acts.Any(a => a.Day is { } d && Date is { } first && (d < first || d > (EndDate ?? first))))
                Add(nameof(Acts), "A band's day is outside the festival's.");
        }
        if (Venue?.Error() is { } venueError) Add(nameof(Venue), venueError);
        return errors;
    }
}

/// <summary>
/// One band of a concert, in the order they're listed. With the id of an existing act it changes that one. The band
/// is one the site has (BandId) or is found, or added, by its name and ids.
/// </summary>
public record ActRequest(
    int? Id,
    int? BandId,
    string? Band,
    string? AudioDbId,
    string? MusicBrainzId,
    ActRole Role,
    DateOnly? Day,
    decimal? Rating,
    string? Notes,
    string? SetlistFmId,
    string? SetlistFmUrl)
{
    public string? Error() =>
        BandId is null && string.IsNullOrWhiteSpace(Band) ? "Every band needs a name."
        : Band?.Length > 200 ? "That band's name is too long."
        : !Enum.IsDefined(Role) ? "A band is a headliner or an opener."
        : Rating is < 0 or > 11 ? "Ratings go from 0 to 11."
        : Notes?.Length > 2000 ? "A band's notes are too long."
        : AudioDbId is not null && !Regex.IsMatch(AudioDbId, "^[0-9]{1,20}$") ? "That TheAudioDB id looks wrong."
        : MusicBrainzId is not null && !Guid.TryParse(MusicBrainzId, out _) ? "That MusicBrainz id looks wrong."
        : SetlistFmId is not null && !Regex.IsMatch(SetlistFmId, "^[0-9a-f]{1,20}$") ? "That setlist.fm id looks wrong."
        : SetlistFmUrl is not null && !SetlistFmUrl.StartsWith("https://www.setlist.fm/", StringComparison.Ordinal) ? "That isn't a setlist.fm link."
        : null;
}

/// <summary>
/// A venue: on a concert, one the site has (Id alone) or one to find or add by its name and place. Also what the
/// Venues page sends to change one.
/// </summary>
public record VenueRequest(
    int? Id,
    string? Name,
    string? Street,
    string? City,
    string? Region,
    string? Postcode,
    string? Country,
    string? CountryCode,
    double? Latitude,
    double? Longitude,
    string? Website,
    int? Capacity,
    string? OsmType,
    long? OsmId,
    string? WikidataId)
{
    public string? Error() =>
        Id is null && string.IsNullOrWhiteSpace(Name) ? "The venue needs a name."
        : Name?.Length > 200 || Street?.Length > 300 || City?.Length > 200 || Region?.Length > 200 || Country?.Length > 100 ? "The venue's name or address is too long."
        : Postcode?.Length > 20 ? "That postcode is too long."
        : CountryCode is { Length: > 0 } && !Regex.IsMatch(CountryCode, "^[A-Za-z]{2}$") ? "The country code must be two letters."
        : Latitude is < -90 or > 90 || Longitude is < -180 or > 180 || Latitude is null != Longitude is null ? "The venue's place on the map looks wrong."
        : Capacity is < 0 or > 1_000_000 ? "That capacity looks wrong."
        : Links.Error(Website, "The venue's website")
          ?? (OsmType is { Length: > 0 } and not ("node" or "way" or "relation") ? "That OpenStreetMap place looks wrong." : null)
          ?? (WikidataId is { Length: > 0 } && !Regex.IsMatch(WikidataId, "^Q[0-9]{1,15}$") ? "That Wikidata id looks wrong." : null);

    /// <summary>One the site has: its id is what counts, the rest is for the form to show.</summary>
    public static VenueRequest From(Venue v) => new(
        v.Id, v.Name, v.Street, v.City, v.Region, v.Postcode, v.Country, v.CountryCode, v.Latitude, v.Longitude,
        v.Website, v.Capacity, v.OsmType, v.OsmId, v.WikidataId);

    public void ApplyTo(Venue v)
    {
        static string? Text(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        v.Name = Name!.Trim();
        (v.Street, v.City, v.Region) = (Text(Street), Text(City), Text(Region));
        (v.Postcode, v.Country, v.CountryCode) = (Text(Postcode), Text(Country), Text(CountryCode)?.ToUpperInvariant());
        (v.Latitude, v.Longitude, v.Capacity) = (Latitude, Longitude, Capacity);
        v.Website = Text(Website);
        (v.OsmType, v.OsmId, v.WikidataId) = (Text(OsmType), OsmId, Text(WikidataId));
    }
}

/// <summary>A photo, to another concert.</summary>
public record PhotoMove(int ConcertId);

/// <summary>Whose set some of a concert's photos are from: one of its acts, or null for none.</summary>
public record PhotosOfAct(List<int>? Ids, int? ActId);

/// <summary>A band to add by itself, with no concert.</summary>
public record BandAddRequest(string? Name, bool WantToSee);

public record WantRequest(bool Want);

/// <summary>What can be changed about a band by hand.</summary>
public record BandRequest(string? Name, List<string>? Genres, string? Country, int? FormedYear, string? Bio, string? Website)
{
    public Dictionary<string, string[]> Validate()
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(Name)) errors[nameof(Name)] = ["The band needs a name."];
        else if (Name.Length > 200) errors[nameof(Name)] = ["That name is too long."];
        if (Genres?.Count > 20 || Genres?.Any(g => g?.Length > 60) == true) errors[nameof(Genres)] = ["Too many genres, or one that's too long."];
        if (Country?.Length > 200) errors[nameof(Country)] = ["That's too long for where they're from."];
        if (FormedYear is < 1900 or > 2200) errors[nameof(FormedYear)] = ["That year looks wrong."];
        if (Bio?.Length > 8000) errors[nameof(Bio)] = ["That's too long."];
        if (Links.Error(Website, "Their website") is { } link) errors[nameof(Website)] = [link];
        return errors;
    }
}

public static class Links
{
    /// <summary>Links are shown on the page, so only web ones: never javascript: and the like.</summary>
    public static string? Error(string? url, string what) =>
        string.IsNullOrWhiteSpace(url) ? null
        : url.Length > 500 ? $"{what} is too long."
        : Uri.TryCreate(url.Trim(), UriKind.Absolute, out var u) && (u.Scheme is "http" or "https") ? null
        : $"{what} must be a web link (https://…).";
}

using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace Concerts.Api.Services;

/// <summary>A place on OpenStreetMap that could be the venue, with its address.</summary>
public record VenueCandidate(
    string Name, string? Street, string? City, string? Region, string? Postcode, string? Country, string? CountryCode,
    double Latitude, double Longitude, string? Website, int? Capacity, string OsmType, long OsmId, string? WikidataId, string Kind);

/// <summary>
/// Finds venues on OpenStreetMap (nominatim.openstreetmap.org), and their capacity on Wikidata when the map doesn't
/// have it. Nominatim allows one request a second and no searching as you type, so the form asks on Enter or a
/// button, and answers are kept for a day.
/// </summary>
public class VenueLookup(HttpClient http, IMemoryCache cache, IOptions<LookupOptions> options, ILogger<VenueLookup> logger)
{
    private static readonly Pace Nominatim = new(TimeSpan.FromSeconds(1.1));

    // what OpenStreetMap calls the places concerts are in, best first
    private static readonly string[] Kinds = ["music_venue", "events_venue", "stadium", "arena", "theatre", "concert_hall", "nightclub", "arts_centre", "events_centre", "bar", "pub", "park", "exhibition_centre", "conference_centre", "sports_centre", "community_centre"];

    public async Task<List<VenueCandidate>> SearchAsync(string query, CancellationToken ct = default)
    {
        var key = $"venues:{Names.Key(query)}";
        if (cache.TryGetValue(key, out List<VenueCandidate>? known)) return known!;

        var url = $"https://nominatim.openstreetmap.org/search?q={Uri.EscapeDataString(query)}&format=jsonv2&addressdetails=1&extratags=1&accept-language=en&limit=8";
        using var doc = await Nominatim.RunAsync(() => http.GetJsonAsync("OpenStreetMap", url, ct), options.Value.Paced, ct);
        var found = doc is null || doc.RootElement.ValueKind != JsonValueKind.Array ? []
            : doc.RootElement.EnumerateArray().Select(Parse).OfType<VenueCandidate>()
                .OrderBy(v => Array.IndexOf(Kinds, v.Kind) is >= 0 and var i ? i < 11 ? 0 : 1 : 2) // stable: the map's own order within
                .Take(6).ToList();
        found = await WithCapacityAsync(found, ct);
        cache.Set(key, found, found.Count > 0 ? TimeSpan.FromDays(1) : TimeSpan.FromMinutes(10));
        return found;
    }

    private static VenueCandidate? Parse(JsonElement e)
    {
        if (e.Text("name") is not { } name || e.Text("osm_type") is not { } type || !long.TryParse(e.Text("osm_id"), out var id)
            || !double.TryParse(e.Text("lat"), NumberStyles.Float, CultureInfo.InvariantCulture, out var lat)
            || !double.TryParse(e.Text("lon"), NumberStyles.Float, CultureInfo.InvariantCulture, out var lon)) return null;
        var a = e.Get("address") ?? default;
        var tags = e.Get("extratags") ?? default;
        var road = a.Text("road") ?? a.Text("pedestrian") ?? a.Text("footway");
        var website = tags.Text("website") ?? tags.Text("contact:website");
        return new(
            name,
            road is null ? null : a.Text("house_number") is { } number ? $"{number} {road}" : road,
            CityName(a.Text("city") ?? a.Text("town") ?? a.Text("village") ?? a.Text("municipality") ?? a.Text("suburb")),
            a.Text("state"), a.Text("postcode"), a.Text("country"), a.Text("country_code")?.ToUpperInvariant(),
            lat, lon, Contracts.Links.Error(website, "") is null ? website : null,
            int.TryParse(tags.Text("capacity"), NumberStyles.None, CultureInfo.InvariantCulture, out var capacity) ? capacity : null,
            type, id, tags.Text("wikidata"), e.Text("type") ?? "");
    }

    /// <summary>The map has "City of Nottingham" in places; everyone else says Nottingham. London's boroughs are London.</summary>
    private static string? CityName(string? city) =>
        city is null ? null
        : city.StartsWith("London Borough of ", StringComparison.Ordinal) || city is "City of Westminster" or "City of London" or "Greater London" ? "London"
        : city.StartsWith("City of ", StringComparison.Ordinal) ? city["City of ".Length..]
        : city;

    private async Task<List<VenueCandidate>> WithCapacityAsync(List<VenueCandidate> venues, CancellationToken ct)
    {
        var ids = venues.Where(v => v.Capacity is null && v.WikidataId is not null).Select(v => v.WikidataId!).Distinct().ToList();
        if (ids.Count == 0) return venues;
        try
        {
            var url = $"https://www.wikidata.org/w/api.php?action=wbgetentities&ids={Uri.EscapeDataString(string.Join('|', ids))}&props=claims&format=json";
            using var doc = await http.GetJsonAsync("Wikidata", url, ct);
            var entities = doc?.RootElement.Get("entities") ?? default;
            return venues.Select(v => v.Capacity is null && v.WikidataId is { } id && Capacity(entities.Get(id) ?? default) is { } n ? v with { Capacity = n } : v).ToList();
        }
        catch (LookupUnavailableException e)
        {
            logger.LogInformation("No capacities: {Message}", e.Message); // the address is what matters
            return venues;
        }
    }

    /// <summary>P1083, "maximum capacity": the preferred one, else the last listed.</summary>
    private static int? Capacity(JsonElement entity)
    {
        var claims = (entity.Get("claims") ?? default).List("P1083").Where(c => c.Text("rank") != "deprecated").ToList();
        var claim = claims.FirstOrDefault(c => c.Text("rank") == "preferred");
        if (claim.ValueKind == JsonValueKind.Undefined) claim = claims.LastOrDefault();
        var amount = claim.Get("mainsnak")?.Get("datavalue")?.Get("value")?.Text("amount");
        return decimal.TryParse(amount, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n) && n is > 0 and < 1_000_000 ? (int)n : null;
    }
}

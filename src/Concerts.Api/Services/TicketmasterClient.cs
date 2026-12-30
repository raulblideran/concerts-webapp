using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace Concerts.Api.Services;

/// <summary>A show that's still to come: what the form is filled in with. LineUp starts with the headliner.</summary>
public record ComingShow(
    string Id, string? Url, string Band, DateOnly Date, DateOnly? EndDate,
    string? Venue, string? Street, string? City, string? Postcode, string? Country, string? CountryCode, double? Latitude, double? Longitude,
    string? Tour, string? Festival, List<string> LineUp);

/// <summary>
/// Ticketmaster, with your own key: the shows a band has coming up, which setlist.fm doesn't know until they've been
/// played. Its events are named for selling tickets ("Judas Priest: Faithkeepers Tour - VIP Package"), so the tour is
/// read out of the name, and the extras sold for a night count as that one night.
/// </summary>
public partial class TicketmasterClient(HttpClient http, IOptions<LookupOptions> options, IMemoryCache cache)
{
    private const string Site = "Ticketmaster";
    private static readonly Pace Turn = new(TimeSpan.FromMilliseconds(600)); // two a second, 5,000 a day

    public bool Enabled => !string.IsNullOrWhiteSpace(options.Value.TicketmasterKey);

    /// <summary>
    /// A band's shows from today on, the next one first: in a country (GB), a year or a city, or all of them. Similar
    /// has the names close to the one asked for, when there's nothing under exactly that one.
    /// </summary>
    public async Task<(List<ComingShow> Shows, List<string> Similar)> ComingUpAsync(string band, string? country, int? year, string? city, DateOnly today, CancellationToken ct = default)
    {
        using var doc = await GetAsync($"discovery/v2/events.json?keyword={Uri.EscapeDataString(band)}"
            + (string.IsNullOrWhiteSpace(country) ? "" : $"&countryCode={Uri.EscapeDataString(country.Trim())}")
            + "&classificationName=music&sort=date,asc&size=200&locale=*", ct);
        if (doc is null) return ([], []);
        var events = (doc.RootElement.Get("_embedded") ?? default).List("events").ToList();
        if (!events.Any(e => Parse(e, band) is not null))
            return ([], Names.Longer(band, events.SelectMany(e => (e.Get("_embedded") ?? default).List("attractions")).Select(a => a.Text("name")).OfType<string>()));
        return (events
            .Select(e => (Name: e.Text("name") ?? "", Show: Parse(e, band)))
            .Where(x => x.Show is not null && x.Show.Date >= today && (year is null || x.Show.Date.Year == year)
                        && (string.IsNullOrWhiteSpace(city) || x.Show.City?.Contains(city.Trim(), StringComparison.OrdinalIgnoreCase) == true))
            // one night is often sold several times over: the plain ticket is the one that says most about it
            .GroupBy(x => (x.Show!.Date, Names.Key(x.Show.City ?? x.Show.Venue ?? "")))
            .Select(g => g.OrderBy(x => Extra().IsMatch(x.Name)).ThenByDescending(x => x.Show!.LineUp.Count).ThenBy(x => x.Name.Length).First().Show!)
            .OrderBy(s => s.Date).ToList(), []);
    }

    private async Task<JsonDocument?> GetAsync(string path, CancellationToken ct)
    {
        if (!Enabled) throw new LookupUnavailableException(Site, "no key");
        var key = $"ticketmaster:{path}";
        if (cache.TryGetValue(key, out string? json)) return json is null ? null : JsonDocument.Parse(json);
        // the key goes in the address, the only way it takes one: it's never part of a message or the cache's key
        var doc = await Turn.RunAsync(() => http.GetJsonAsync(Site, $"{path}&apikey={Uri.EscapeDataString(options.Value.TicketmasterKey.Trim())}", ct), options.Value.Paced, ct);
        cache.Set(key, doc?.RootElement.GetRawText(), TimeSpan.FromHours(1));
        return doc;
    }

    /// <summary>Null for what isn't this band's show, was called off, or has no day yet.</summary>
    private static ComingShow? Parse(JsonElement e, string band)
    {
        var dates = e.Get("dates") ?? default;
        var start = dates.Get("start") ?? default;
        if (e.Text("id") is not { } id || e.Text("name") is not { } name || !Day(start, out var date) || Yes(start, "dateTBA") || Yes(start, "dateTBD")
            || (dates.Get("status") ?? default).Text("code") is "cancelled" or "canceled" or "postponed") return null;

        var inside = e.Get("_embedded") ?? default;
        var listed = inside.List("attractions").Select(a => a.Text("name")).OfType<string>().DistinctBy(Names.Key).ToList();
        // the search is by words, so it also finds tribute bands
        var found = listed.FirstOrDefault(a => Names.Same(a, band)) ?? (listed.Count == 0 && Names.Same(name, band) ? band : null);
        if (found is null) return null;

        var bands = listed.Where(a => !Fest().IsMatch(a) || Names.Same(a, band)).ToList();
        if (bands.Count == 0) bands.Add(found);
        // whoever the night is named after is the headliner; otherwise they're in order
        var key = Names.Key(name) + " ";
        var named = bands.FirstOrDefault(b => key.StartsWith(Names.Key(b) + " ", StringComparison.Ordinal));
        if (named is not null) bands = [named, .. bands.Where(b => b != named)];

        var festival = named is not null ? null
            : listed.FirstOrDefault(a => Fest().IsMatch(a) && !Names.Same(a, band)) ?? Parts(name).FirstOrDefault(p => Fest().IsMatch(p));
        var last = Day(dates.Get("end") ?? default, out var end) && end > date ? end : (DateOnly?)null;

        var venue = inside.List("venues").FirstOrDefault();
        var country = venue.Get("country") ?? default;
        var place = venue.Get("location") ?? default;
        return new(id, e.Text("url"), found, date, festival is null ? null : last,
            venue.Text("name"), (venue.Get("address") ?? default).Text("line1"), (venue.Get("city") ?? default).Text("name"), venue.Text("postalCode"),
            CountryName(country), country.Text("countryCode"), Degrees(place, "latitude"), Degrees(place, "longitude"),
            festival is null ? TourIn(name, bands) : null, festival is null ? null : WithoutYear(festival), bands);
    }

    /// <summary>"Judas Priest: Faithkeepers Tour 2027 + Special Guests" was on the "Faithkeepers Tour". Null for a plain "UK Tour".</summary>
    public static string? TourIn(string eventName, IEnumerable<string> bands)
    {
        var names = bands.Select(b => b.Replace('’', '\'')).ToList();
        foreach (var part in Parts(eventName.Replace('’', '\'')))
        {
            var p = part;
            if (names.FirstOrDefault(b => p.StartsWith(b, StringComparison.OrdinalIgnoreCase)) is { } b) p = p[b.Length..].TrimStart(' ', '-', ':', ',');
            if (TourWord().IsMatch(p) && Plain().Replace(p, "").Any(char.IsLetter)) return WithoutYear(p);
        }
        return null;
    }

    private static IEnumerable<string> Parts(string name) => Between().Split(name).Select(p => p.Trim()).Where(p => p.Length > 0);

    private static string WithoutYear(string name) => YearAtTheEnd().Replace(name, "").Trim();

    private static bool Day(JsonElement e, out DateOnly day) =>
        DateOnly.TryParseExact(e.Text("localDate"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day);

    private static bool Yes(JsonElement e, string name) => e.Get(name) is { ValueKind: JsonValueKind.True };

    private static double? Degrees(JsonElement e, string name) =>
        double.TryParse(e.Text(name), CultureInfo.InvariantCulture, out var n) && n is not 0 and >= -180 and <= 180 ? n : null;

    // what the other sites, and so the venues already here, call them
    private static string? CountryName(JsonElement country) => country.Text("countryCode") switch
    {
        "GB" => "United Kingdom",
        "US" => "United States",
        _ => country.Text("name"),
    };

    [GeneratedRegex(@"\b(vip|packages?|platinum|upgrades?|parking|hospitality|meet (and|&) greet|early entry|suites?|premium|add[- ]?on|coach|camping|locker)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Extra();

    [GeneratedRegex(@"\bfest(ival)?\b", RegexOptions.IgnoreCase)]
    private static partial Regex Fest();

    [GeneratedRegex(@"\btour\b", RegexOptions.IgnoreCase)]
    private static partial Regex TourWord();

    [GeneratedRegex(@"\s+[-–—|+•]\s+|\s*[:|]\s+|\s+(?:with|w/|plus|feat\.?|featuring)\s+|\s*[()]\s*", RegexOptions.IgnoreCase)]
    private static partial Regex Between();

    // the words of a tour that has no name of its own
    [GeneratedRegex(@"\b(the|uk|eu|us|usa|and|ireland|europe|european|north|south|america|american|world|global|tour|live|arena|headline|farewell|spring|summer|autumn|fall|winter|dates?|part|leg)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Plain();

    [GeneratedRegex(@"[\s,]+(19|20)\d\d(\s*[/-]\s*(\d\d){1,2})?$")]
    private static partial Regex YearAtTheEnd();
}

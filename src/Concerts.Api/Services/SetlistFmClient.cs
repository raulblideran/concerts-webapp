using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace Concerts.Api.Services;

/// <summary>A show on setlist.fm: what the form is filled in with.</summary>
public record Show(
    string SetlistId, string? Url, string Band, string? MusicBrainzId, DateOnly Date,
    string? VenueId, string? Venue, string? City, string? Country, string? CountryCode, string? Tour, int Songs);

/// <summary>Similar has the names close to the one asked for, when there's nothing under exactly that one.</summary>
public record ShowPage(List<Show> Shows, int Total, int Page, bool More, List<string> Similar);

/// <summary>A set: its songs, in order, with the link setlist.fm asks to be credited with.</summary>
public record SetList(string Url, List<SetListSong> Songs);

/// <summary>Part is the name of its section ("Acoustic Set", "Encore"), null for the main set.</summary>
public record SetListSong(string Name, string? Part, string? CoverOf, string? With, string? Info, bool Tape);

/// <summary>
/// setlist.fm, with your own key: finds a band's shows (date, venue, tour), who else played that night, and set
/// lists. The songs are only ever kept in memory, for a day; the database has the link to them (Act.SetlistFmId).
/// </summary>
public class SetlistFmClient(HttpClient http, IOptions<LookupOptions> options, IMemoryCache cache)
{
    private const string Site = "setlist.fm";
    private static readonly Pace Turn = new(TimeSpan.FromMilliseconds(600)); // it allows two a second
    private static readonly TimeSpan Day = TimeSpan.FromDays(1), Hour = TimeSpan.FromHours(1);

    public bool Enabled => !string.IsNullOrWhiteSpace(options.Value.SetlistFmKey);

    /// <summary>A band's shows, latest first, 20 to a page: in a year, a city or a country (GB), or all of them.</summary>
    public async Task<ShowPage> ShowsAsync(string band, string? musicBrainzId, int? year, string? city, string? country, int page, CancellationToken ct = default)
    {
        var query = Who(band, musicBrainzId)
            + (year is null ? "" : $"&year={year}")
            + (string.IsNullOrWhiteSpace(city) ? "" : $"&cityName={Uri.EscapeDataString(city.Trim())}")
            + (string.IsNullOrWhiteSpace(country) ? "" : $"&countryCode={Uri.EscapeDataString(country.Trim())}");
        var (shows, total, perPage) = await SearchAsync($"{query}&p={page}", ct);
        if (musicBrainzId is not null) return new(shows, total, page, page * perPage < total, []);
        // by name, setlist.fm also answers with tribute bands and the like
        var theirs = shows.Where(s => Names.Same(s.Band, band)).ToList();
        return new(theirs, total, page, page * perPage < total, theirs.Count > 0 ? [] : Names.Longer(band, shows.Select(s => s.Band)));
    }

    /// <summary>
    /// Who setlist.fm has by about that name, for what no band list knows ("Avatar the Last Airbender in Concert"). It
    /// wants every word to match, so they're dropped from the end until some do.
    /// </summary>
    public async Task<List<string>> NamedLikeAsync(string typed, int tries, CancellationToken ct = default)
    {
        foreach (var name in Names.Shorter(typed).Take(tries))
        {
            using var doc = await GetAsync($"rest/1.0/search/artists?artistName={Uri.EscapeDataString(name)}&sort=relevance&p=1", Day, ct);
            var found = doc is null ? [] : doc.RootElement.List("artist").Select(a => a.Text("name")).OfType<string>().Where(n => Names.Suits(name, n)).DistinctBy(Names.Key).Take(5).ToList();
            if (found.Count > 0) return found;
        }
        return [];
    }

    /// <summary>
    /// Those of them with a night to pick: setlist.fm keeps artists nobody has added a show for, often under nearly the same name.
    /// </summary>
    public async Task<List<string>> PlayedLikeAsync(string typed, CancellationToken ct = default)
    {
        var played = new List<string>();
        foreach (var name in (await NamedLikeAsync(typed, 4, ct)).Where(n => !Names.Same(n, typed)).Take(3))
            if ((await ShowsAsync(name, null, null, null, null, 1, ct)).Shows.Count > 0) played.Add(name);
        return played;
    }

    /// <summary>
    /// The tour the band's shows either side of a day were on, for a night nobody has named the tour of. Null unless
    /// both sides agree and are close: a one-off between two dates of a tour isn't part of it, so this is only offered.
    /// </summary>
    public async Task<string?> TourAroundAsync(string band, string? musicBrainzId, DateOnly date, CancellationToken ct = default)
    {
        Show? before = null, after = null;
        for (var page = 1; page <= 4 && before is null; page++)
        {
            var found = await ShowsAsync(band, musicBrainzId, date.Year, null, null, page, ct);
            var named = found.Shows.Where(s => s.Tour is not null).ToList(); // latest first
            after = named.LastOrDefault(s => s.Date > date) ?? after;
            before = named.FirstOrDefault(s => s.Date < date);
            if (!found.More) break;
        }
        return before is not null && after is not null && Names.Same(before.Tour!, after.Tour!)
            && date.DayNumber - before.Date.DayNumber <= 21 && after.Date.DayNumber - date.DayNumber <= 21 ? before.Tour : null;
    }

    private static string Who(string band, string? musicBrainzId) =>
        musicBrainzId is null ? $"artistName={Uri.EscapeDataString(band)}" : $"artistMbid={Uri.EscapeDataString(musicBrainzId)}";

    /// <summary>Everyone with a set at that venue on that day.</summary>
    public async Task<List<Show>> SameNightAsync(string venueId, DateOnly date, CancellationToken ct = default) =>
        (await SearchAsync($"venueId={Uri.EscapeDataString(venueId)}&date={date.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture)}", ct)).Shows;

    /// <summary>A set list by its id.</summary>
    public async Task<SetList?> SetAsync(string id, CancellationToken ct = default)
    {
        using var doc = await GetAsync($"rest/1.0/setlist/{Uri.EscapeDataString(id)}", Day, ct);
        return doc is null ? null : ParseSet(doc.RootElement);
    }

    /// <summary>A band's set list on a day, for acts saved without its id.</summary>
    public async Task<SetList?> SetOnAsync(string band, string? musicBrainzId, DateOnly date, CancellationToken ct = default)
    {
        using var doc = await GetAsync($"rest/1.0/search/setlists?{Who(band, musicBrainzId)}&date={date.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture)}", Day, ct);
        if (doc is null) return null;
        // a band can be there twice in a day, for a DJ set next to the concert, say: the one with the most songs is it
        return doc.RootElement.List("setlist").Where(s => (s.Get("artist") ?? default).Text("name") is { } n && Names.Same(n, band))
            .Select(ParseSet).OfType<SetList>().MaxBy(s => s.Songs.Count);
    }

    private async Task<(List<Show> Shows, int Total, int PerPage)> SearchAsync(string query, CancellationToken ct)
    {
        using var doc = await GetAsync($"rest/1.0/search/setlists?{query}", Hour, ct);
        if (doc is null) return ([], 0, 20);
        static int Number(JsonElement e, string name, int otherwise) => int.TryParse(e.Text(name), out var n) ? n : otherwise;
        return (doc.RootElement.List("setlist").Select(ParseShow).OfType<Show>().ToList(),
            Number(doc.RootElement, "total", 0), Math.Max(1, Number(doc.RootElement, "itemsPerPage", 20)));
    }

    /// <summary>setlist.fm answers 404 for "nothing found", which is remembered too, but not for as long.</summary>
    private async Task<JsonDocument?> GetAsync(string path, TimeSpan keep, CancellationToken ct)
    {
        if (!Enabled) throw new LookupUnavailableException(Site, "no key");
        var key = $"setlistfm:{path}";
        if (cache.TryGetValue(key, out string? json)) return json is null ? null : JsonDocument.Parse(json);
        var doc = await Turn.RunAsync(() => http.GetJsonAsync(Site, path, ct), options.Value.Paced, ct);
        cache.Set(key, doc?.RootElement.GetRawText(), doc is null ? Hour : keep);
        return doc;
    }

    private static Show? ParseShow(JsonElement s)
    {
        if (s.Text("id") is not { } id || (s.Get("artist") ?? default).Text("name") is not { } band
            || !DateOnly.TryParseExact(s.Text("eventDate"), "dd-MM-yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) return null;
        var venue = s.Get("venue") ?? default;
        var city = venue.Get("city") ?? default;
        var country = city.Get("country") ?? default;
        return new(id, s.Text("url"), band, (s.Get("artist") ?? default).Text("mbid"), date,
            venue.Text("id"), venue.Text("name"), city.Text("name"), country.Text("name"), country.Text("code"),
            (s.Get("tour") ?? default).Text("name"), Sets(s).Sum(x => x.List("song").Count()));
    }

    // the documentation has the sets straight on the set list, the examples inside "sets"
    private static IEnumerable<JsonElement> Sets(JsonElement s) =>
        s.Get("sets") is { ValueKind: JsonValueKind.Object } sets ? sets.List("set") : s.List("set");

    private static SetList? ParseSet(JsonElement s)
    {
        if (s.Text("url") is not { } url || !url.StartsWith("https://www.setlist.fm/", StringComparison.Ordinal)) return null;
        var songs = new List<SetListSong>();
        foreach (var set in Sets(s))
        {
            var encore = set.Text("encore");
            var part = set.Text("name") ?? (encore is null ? null : encore == "1" ? "Encore" : $"Encore {encore}");
            foreach (var song in set.List("song"))
                if (song.Text("name") is { } name)
                    songs.Add(new(name, part?.TrimEnd(':'), (song.Get("cover") ?? default).Text("name"), (song.Get("with") ?? default).Text("name"),
                        song.Text("info"), song.Get("tape") is { ValueKind: JsonValueKind.True }));
        }
        return new(url, songs);
    }
}

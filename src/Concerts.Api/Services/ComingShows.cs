using Concerts.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Concerts.Api.Services;

/// <summary>
/// What the Upcoming form's first box makes of what's put in it: a link to the event, or words like "slipknot saturday
/// 3 july wembley stadium". Whatever it can't tell is left empty, to be typed.
/// </summary>
public class ComingShows(ConcertsDbContext db, EventPages pages, DeezerClient deezer, VenueLookup venues, ILogger<ComingShows> logger)
{
    /// <summary>Venue has an id when it's one the site has, and a place on the map when it was found there.</summary>
    public record Found(
        List<string> LineUp, string? ThumbUrl, DateOnly? Date, DateOnly? EndDate, int? Year, int? Month, int? Weekday,
        Contracts.VenueRequest? Venue, string? City, string? Tour, string? Festival, string? Url);

    /// <summary>From: page, address (the link's own words) or words. Note: something to check, said in the form.</summary>
    public record Answer(string From, List<Found> Shows, string? Note);

    public async Task<Answer> ReadAsync(string typed, DateOnly today, CancellationToken ct = default)
    {
        typed = typed.Trim();
        if (!EventPages.IsLink(typed)) return await WordsAsync("words", ShowWords.Read(typed, today), null, null, ct);

        var site = new Uri(typed).Host is var host && host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host;
        var shows = await pages.ReadAsync(typed, today, ct);
        if (shows is { Count: > 0 })
        {
            var found = new List<Found>();
            // one is filled in whole; of several, one is picked first and its venue looked up then (the form asks again)
            foreach (var s in shows) found.Add(await FromPageAsync(s, lookUp: shows.Count == 1, ct));
            return new("page", found, null);
        }
        var why = shows is null ? $"{site} wouldn't let the site read that page" : $"That page on {site} doesn't say what's on in a way the site can read";
        if (EventPages.WordsIn(typed) is not { } said) return new("address", [], $"{why}. Type who and when instead.");
        var answer = await WordsAsync("address", ShowWords.Read(said.Words, today, said.MonthFirst), typed, why, ct);
        return answer.Shows is [{ Date: null, City: null, Venue: null }] ? new("address", [], $"{why}. Type who and when instead.") : answer;
    }

    private async Task<Found> FromPageAsync(ComingShow s, bool lookUp, CancellationToken ct)
    {
        var typed = s.Venue is null ? null : new Contracts.VenueRequest(null, s.Venue, s.Street, s.City, s.Region, s.Postcode?.Length > 20 ? null : s.Postcode, s.Country, s.CountryCode, null, null, null, null, null, null, null);
        return new(s.LineUp, null, s.Date, s.EndDate, s.Date.Year, null, null,
            typed is null ? null : await VenueAsync(typed, lookUp, ct), s.City, s.Tour, s.Festival, s.Url);
    }

    private async Task<Answer> WordsAsync(string from, ShowWords words, string? url, string? why, CancellationToken ct)
    {
        if (words.Words.Count == 0) return new(from, [], "Who are you going to see?");
        var cities = (await db.Venues.AsNoTracking().Where(v => v.City != null).Select(v => v.City!).Distinct().ToListAsync(ct)).Where(c => c.Length > 2).ToList();
        var (split, name, thumb) = await WhoAsync(words, cities, ct);

        Contracts.VenueRequest? venue = null;
        var place = split.Place;
        // a link's words have the tour in them too, with nothing to say where it stops: only its city can be trusted
        if (from == "address" && !split.PlaceIsSure) place = null;
        if (from == "address" && url is not null && !url.Contains("-at-", StringComparison.OrdinalIgnoreCase) && split.City is not null) place = null;
        if (place is not null) venue = await VenueAsync(new(null, Titled(WithoutCity(place, split.City)), null, split.City, null, null, null, null, null, null, null, null, null, null, null), true, ct);

        var notes = new List<string>();
        if (why is not null) notes.Add($"{why}, so this is from the link itself. Check it.");
        if (words.WrongWeekday(split) is { } said) notes.Add($"{words.Date:d MMMM yyyy} is a {words.Date!.Value.DayOfWeek}, not a {said}. Check the date.");
        return new(from, [new([name], thumb, words.Date, null, words.Year, words.Month, split.Weekday is { } d ? (int)d : null, venue, venue?.City ?? split.City, null, null, url)],
            notes.Count == 0 ? null : string.Join(" ", notes));
    }

    /// <summary>
    /// Which of the words are the band. "Alice in Chains" could be Alice, playing in Chains, and there's a singer called
    /// nearly everything, so each way of cutting it is looked up and the best known band that leaves a likely place wins.
    /// </summary>
    private async Task<(ShowWords.Split Split, string Name, string? Thumb)> WhoAsync(ShowWords words, List<string> cities, CancellationToken ct)
    {
        var splits = words.Splits(cities).ToList();
        var ours = (await db.Bands.AsNoTracking().Select(b => b.Name).ToListAsync(ct)).ToLookup(Names.Key);
        var guess = words.Guess(cities)!;
        try
        {
            var asked = await Task.WhenAll(splits.Select(async s =>
                (Split: s, Artist: (await deezer.SearchAsync(s.Band, ct)).Where(a => Names.Same(a.Name, s.Band)).MaxBy(a => a.Fans))));
            var best = asked
                .Select(x => (x.Split, x.Artist, Ours: ours[Names.Key(x.Split.Band)].FirstOrDefault()))
                .Where(x => x.Artist is not null || x.Ours is not null)
                // ten times the fans count for as much as leaving words that are a place, or none
                .Select(x => (x.Split, x.Artist, x.Ours, Score: Math.Log10(1 + (x.Artist?.Fans ?? 0)) + (x.Ours is not null ? 3 : 0) + (x.Split.PlaceIsSure ? 1.5 : 0)))
                .OrderByDescending(x => x.Score).FirstOrDefault();
            if (best.Split is not null) return (best.Split, best.Ours ?? best.Artist!.Name, best.Artist?.ThumbUrl);
        }
        catch (LookupUnavailableException e)
        {
            logger.LogInformation("Who's playing is a guess: {Message}", e.Message);
            if (splits.FirstOrDefault(s => ours[Names.Key(s.Band)].Any()) is { } known) return (known, ours[Names.Key(known.Band)].First(), null);
        }
        return (guess, Titled(guess.Band), null);
    }

    /// <summary>The venue the site already has by that name, or the one on the map, or just what was given.</summary>
    private async Task<Contracts.VenueRequest> VenueAsync(Contracts.VenueRequest given, bool lookUp, CancellationToken ct)
    {
        var ours = await db.Venues.AsNoTracking().ToListAsync(ct);
        if (ours.FirstOrDefault(v => SameVenue(v.Name, given.Name!) && (given.City is null || v.City is null || Names.Same(v.City, given.City))) is { } known)
            return Contracts.VenueRequest.From(known);
        if (!lookUp) return given;
        try
        {
            var found = await venues.SearchAsync(given.City is null || Names.Key(given.Name!).EndsWith(Names.Key(given.City), StringComparison.Ordinal) ? given.Name! : $"{given.Name}, {given.City}", ct);
            if (found.FirstOrDefault(v => SameVenue(v.Name, given.Name!)) is { } v)
                return new(null, v.Name, v.Street ?? given.Street, v.City ?? given.City, v.Region, v.Postcode ?? given.Postcode, v.Country, v.CountryCode, v.Latitude, v.Longitude, v.Website, v.Capacity, v.OsmType, v.OsmId, v.WikidataId);
        }
        catch (LookupUnavailableException e)
        {
            logger.LogInformation("The venue has no address yet: {Message}", e.Message);
        }
        return given;
    }

    // "the O2" and "The O2 Arena" are one place, and so are "O2 Academy" in Birmingham and "O2 Academy Birmingham"
    private static bool SameVenue(string a, string b)
    {
        var (x, y) = ($" {Names.Key(a)} ", $" {Names.Key(b)} ");
        return x == y || (x.Length > 4 && y.Length > 4 && (x.StartsWith(y, StringComparison.Ordinal) || y.StartsWith(x, StringComparison.Ordinal)));
    }

    // "wembley stadium london" is Wembley Stadium; "o2 academy birmingham" keeps its city, which is part of its name
    private static string WithoutCity(string place, string? city)
    {
        if (city is null || !place.EndsWith(" " + city, StringComparison.OrdinalIgnoreCase)) return place;
        var before = place[..^(city.Length + 1)].TrimEnd(' ', ',');
        return before.Split(' ')[^1].ToLowerInvariant() is "academy" or "apollo" or "guildhall" or "institute" ? place : before;
    }

    private static string Titled(string text) =>
        text.Any(char.IsUpper) ? text : string.Join(' ', text.Split(' ').Select(w => w.Length == 0 ? w : char.ToUpperInvariant(w[0]) + w[1..]));
}

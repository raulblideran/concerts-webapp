using Concerts.Api.Auth;
using Concerts.Api.Data;
using Concerts.Api.Services;
using Microsoft.EntityFrameworkCore;

namespace Concerts.Api.Endpoints;

/// <summary>What the form fills itself in from. Editors only, except the set lists, which the popup shows to anyone.</summary>
public static class LookupEndpoints
{
    public static void MapLookupEndpoints(this IEndpointRouteBuilder app)
    {
        // which keys there are, so the pages know what to offer
        app.MapGet("/api/lookup/status", (SetlistFmClient setlists, TicketmasterClient tickets) =>
            Results.Ok(new { setlistFm = setlists.Enabled, ticketmaster = tickets.Enabled }));

        var lookup = app.MapGroup("/api/lookup").RequireAuthorization(Policies.Editor).RequireRateLimiting("lookup");

        // Names as you type. The bands the site already has are the page's own job.
        lookup.MapGet("/bands", async (string? q, DeezerClient deezer, SetlistFmClient setlists, CancellationToken ct) =>
            string.IsNullOrWhiteSpace(q) || q.Length > 100 ? Results.Ok(Array.Empty<object>())
            : await Answer(async () =>
            {
                var found = (await deezer.SearchAsync(q.Trim(), ct)).Where(a => Names.Suits(q, a.Name))
                    .GroupBy(a => Names.Key(a.Name)).Select(g => g.MaxBy(a => a.Fans)!) // of several called that, the one people know
                    .Select(a => new { a.Name, a.ThumbUrl, a.Fans }).ToList();
                // film music and the like isn't a band to Deezer, but setlist.fm has its nights
                if (found.Count == 0 && setlists.Enabled && q.Trim().Length >= 4)
                    found.AddRange((await setlists.NamedLikeAsync(q, 3, ct)).Select(n => new { Name = n, ThumbUrl = (string?)null, Fans = 0 }));
                return found;
            }));

        lookup.MapGet("/venues", async (string? q, VenueLookup venues, CancellationToken ct) =>
            string.IsNullOrWhiteSpace(q) || q.Length > 200 ? Results.Ok(Array.Empty<object>())
            : await Answer(() => venues.SearchAsync(q.Trim(), ct)));

        // A band's shows, latest first ("Who did you see?"): in a year, a city or a country, or all of them
        lookup.MapGet("/shows", async (string? band, int? year, string? city, string? country, int? page, ConcertsDbContext db, SetlistFmClient setlists, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(band) || year is < 1950 or > 2200) return Results.Problem("Which band, and which year?", statusCode: 400);
            if (!setlists.Enabled) return NoKey();
            var mbid = await MusicBrainzIdAsync(db, band, ct);
            return await Answer(async () =>
            {
                var found = await setlists.ShowsAsync(band.Trim(), mbid, year, city, country, Math.Clamp(page ?? 1, 1, 100), ct);
                // the form asks for one country first, and everywhere when that has nothing: who else it could be can wait until then
                var narrowed = page > 1 || year is not null || !string.IsNullOrWhiteSpace(city) || !string.IsNullOrWhiteSpace(country);
                return found.Shows.Count > 0 || found.Similar.Count > 0 || narrowed ? found
                    : found with { Similar = await setlists.PlayedLikeAsync(band, ct) };
            });
        });

        // The shows a band has coming up, the next one first ("Who are you going to see?")
        lookup.MapGet("/upcoming", async (string? band, int? year, string? city, string? country, TicketmasterClient tickets, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(band) || band.Length > 200 || year is < 1950 or > 2200) return Results.Problem("Which band, and which year?", statusCode: 400);
            if (!tickets.Enabled) return Results.Problem("There's no Ticketmaster key yet (TicketmasterKey).", statusCode: 503);
            return await Answer(async () =>
            {
                var (shows, similar) = await tickets.ComingUpAsync(band.Trim(), country, year, city, UkTime.Today(), ct);
                return new { shows, similar, more = false };
            });
        });

        // The tour the shows around a night were on, when setlist.fm doesn't name that night's
        lookup.MapGet("/tour", async (string? band, DateOnly? date, ConcertsDbContext db, SetlistFmClient setlists, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(band) || date is null) return Results.Problem("Which band, and which day?", statusCode: 400);
            if (!setlists.Enabled) return NoKey();
            var mbid = await MusicBrainzIdAsync(db, band, ct);
            return await Answer(async () => new { tour = await setlists.TourAroundAsync(band.Trim(), mbid, date.Value, ct) });
        });

        // Who else played there that day: the openers, or a festival's other bands
        lookup.MapGet("/same-night", async (string? venueId, DateOnly? date, SetlistFmClient setlists, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(venueId) || date is null) return Results.Problem("Which venue, and which day?", statusCode: 400);
            return setlists.Enabled ? await Answer(() => setlists.SameNightAsync(venueId, date.Value, ct)) : NoKey();
        });

        // One act's songs, asked for when someone opens them. Kept in memory for a day, never saved.
        app.MapGet("/api/acts/{id:int}/setlist", async (int id, ConcertsDbContext db, SetlistFmClient setlists, CancellationToken ct) =>
        {
            var act = await db.Acts.AsNoTracking().Include(a => a.Band).Include(a => a.Concert).FirstOrDefaultAsync(a => a.Id == id, ct);
            if (act is null) return Results.NotFound();
            if (!setlists.Enabled) return NoKey();
            return await Answer(async () =>
            {
                if (act.SetlistFmId is { } known) return await setlists.SetAsync(known, ct);
                var day = act.Day ?? act.Concert.Date;
                return day is { } d && !act.Concert.IsUpcoming(UkTime.Today()) ? await setlists.SetOnAsync(act.Band.Name, act.Band.MusicBrainzId, d, ct) : null;
            });
        }).RequireRateLimiting("lookup");
    }

    // with its MusicBrainz id there's no mistaking a band for another of that name
    private static async Task<string?> MusicBrainzIdAsync(ConcertsDbContext db, string band, CancellationToken ct)
    {
        var key = Names.Key(band);
        return (await db.Bands.AsNoTracking().Where(b => b.MusicBrainzId != null).Select(b => new { b.Name, b.MusicBrainzId }).ToListAsync(ct))
            .FirstOrDefault(b => Names.Key(b.Name) == key)?.MusicBrainzId;
    }

    private static IResult NoKey() => Results.Problem("There's no setlist.fm key yet (SetlistFmKey).", statusCode: 503);

    /// <summary>The answer; 204 for "they don't have it"; 502 when the site isn't answering.</summary>
    private static async Task<IResult> Answer<T>(Func<Task<T>> ask)
    {
        try
        {
            return await ask() is { } answer ? Results.Ok(answer) : Results.NoContent();
        }
        catch (LookupUnavailableException e)
        {
            return Results.Problem($"{e.Site} isn't answering. Try again in a moment, or type it in.", statusCode: 502);
        }
    }
}

using Concerts.Api.Contracts;
using Concerts.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Concerts.Api.Services;

/// <summary>
/// Saves a concert from the form (or the seed data), finding its bands, venue, tour and festival among the ones the
/// site has and adding the rest. Ones no concert has any more are removed, so a corrected typo leaves nothing behind.
/// </summary>
public class ConcertWriter(ConcertsDbContext db)
{
    /// <summary>
    /// Copies a valid request onto the concert, whose acts must be loaded, without saving. Returns what's wrong with
    /// it, by field, or null when it applied.
    /// </summary>
    public async Task<Dictionary<string, string[]>?> ApplyAsync(ConcertUpsertRequest req, Concert c, CancellationToken ct = default)
    {
        static Dictionary<string, string[]> Problem(string key, string message) => new() { [key] = [message] };

        var bands = new List<Band>();
        var known = await db.Bands.ToListAsync(ct);
        foreach (var act in req.Acts!)
        {
            var band = act.BandId is { } id ? known.FirstOrDefault(b => b.Id == id) : FindBand(known, act);
            if (band is null && act.BandId is not null) return Problem("Acts", "One of those bands isn't here any more. Reload the page.");
            if (band is null)
            {
                db.Bands.Add(band = new Band { Name = act.Band!.Trim(), AudioDbId = act.AudioDbId, MusicBrainzId = act.MusicBrainzId });
                known.Add(band);
            }
            else
            {
                band.AudioDbId ??= act.AudioDbId;
                band.MusicBrainzId ??= act.MusicBrainzId;
            }
            if (bands.Contains(band)) return Problem("Acts", $"{band.Name} is on it twice.");
            bands.Add(band);
        }

        var (venue, venueProblem) = await VenueAsync(req.Venue, ct);
        if (venueProblem is not null) return Problem("Venue", venueProblem);

        c.Kind = req.Kind;
        c.Name = string.IsNullOrWhiteSpace(req.Name) ? null : req.Name.Trim();
        c.Date = req.Date;
        c.Year = req.Date?.Year ?? req.Year!.Value;
        c.EndDate = req.EndDate == req.Date ? null : req.EndDate;
        c.TicketPrice = req.TicketPrice;
        c.Currency = string.IsNullOrWhiteSpace(req.Currency) ? "GBP" : req.Currency.Trim().ToUpperInvariant();
        c.Rating = req.Rating;
        c.Companions = (req.Companions ?? []).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        c.Notes = string.IsNullOrWhiteSpace(req.Notes) ? null : req.Notes.Trim();
        c.Venue = venue;
        if (venue is null) c.VenueId = null;

        ApplyActs(req.Acts, bands, c);
        if (c.IsUpcoming(UkTime.Today())) foreach (var band in bands) band.WantToSee = false; // you've got a ticket

        var headliner = c.Acts.OrderBy(a => a.Order).FirstOrDefault(a => a.Role == ActRole.Headliner)?.Band;
        c.Tour = req.Kind == ConcertKind.Concert && !string.IsNullOrWhiteSpace(req.Tour) ? await TourAsync(req.Tour.Trim(), headliner, ct) : null;
        if (c.Tour is null) c.TourId = null;
        c.Festival = req.Kind == ConcertKind.Festival ? await FestivalAsync(req.Festival!.Trim(), ct) : null;
        if (c.Festival is null) c.FestivalId = null;
        return null;
    }

    private void ApplyActs(List<ActRequest> requests, List<Band> bands, Concert c)
    {
        var kept = new HashSet<Act>();
        for (var i = 0; i < requests.Count; i++)
        {
            var (req, band) = (requests[i], bands[i]);
            // the act it already has for this band, so changing the order or a rating keeps the record
            var act = c.Acts.FirstOrDefault(a => a.Id != 0 && a.Id == req.Id && !kept.Contains(a) && a.BandId == band.Id)
                      ?? c.Acts.FirstOrDefault(a => a.Id != 0 && band.Id != 0 && a.BandId == band.Id && !kept.Contains(a));
            if (act is null) c.Acts.Add(act = new Act());
            act.Band = band;
            act.Role = req.Role;
            act.Order = i;
            act.Day = req.Day;
            act.Rating = req.Rating;
            act.Notes = string.IsNullOrWhiteSpace(req.Notes) ? null : req.Notes.Trim();
            (act.SetlistFmId, act.SetlistFmUrl) = (req.SetlistFmId, req.SetlistFmUrl);
            kept.Add(act);
        }
        c.Acts.RemoveAll(a => !kept.Contains(a));
    }

    /// <summary>The same band by its ids, or else by its name, unless the ids say they're two bands with one name.</summary>
    public static Band? FindBand(IEnumerable<Band> known, ActRequest act)
    {
        var bands = known.ToList();
        if (act.AudioDbId is not null && bands.FirstOrDefault(b => b.AudioDbId == act.AudioDbId) is { } byAudioDb) return byAudioDb;
        if (act.MusicBrainzId is not null && bands.FirstOrDefault(b => b.MusicBrainzId == act.MusicBrainzId) is { } byMusicBrainz) return byMusicBrainz;
        return bands.FirstOrDefault(b => Names.Same(b.Name, act.Band!)
            && (act.AudioDbId is null || b.AudioDbId is null || b.AudioDbId == act.AudioDbId)
            && (act.MusicBrainzId is null || b.MusicBrainzId is null || b.MusicBrainzId == act.MusicBrainzId));
    }

    private async Task<(Venue? Venue, string? Problem)> VenueAsync(VenueRequest? req, CancellationToken ct)
    {
        if (req is null) return (null, null);
        if (req.Id is { } id)
        {
            var chosen = await db.Venues.FirstOrDefaultAsync(v => v.Id == id, ct);
            return chosen is null ? (null, "That venue isn't here any more. Reload the page.") : (chosen, null);
        }
        var all = await db.Venues.ToListAsync(ct);
        var found = (req.OsmId is { } osm ? all.FirstOrDefault(v => v.OsmId == osm && v.OsmType == req.OsmType) : null)
                    ?? all.FirstOrDefault(v => Names.Same(v.Name, req.Name!) && Names.Same(v.City ?? "", req.City ?? "")
                                               && (req.OsmId is null || v.OsmId is null));
        if (found is null)
        {
            found = new Venue { Name = req.Name!.Trim() };
            req.ApplyTo(found);
            db.Venues.Add(found);
        }
        // known only by name until now: take the address that has just been looked up
        else if (found.OsmId is null && req.OsmId is not null) req.ApplyTo(found);
        return (found, null);
    }

    private async Task<Tour> TourAsync(string name, Band? headliner, CancellationToken ct)
    {
        var tours = await db.Tours.Include(t => t.Band).ToListAsync(ct);
        var tour = tours.FirstOrDefault(t => Names.Same(t.Name, name) && (t.Band == headliner || t.Band is null));
        if (tour is null) db.Tours.Add(tour = new Tour { Name = name, Band = headliner });
        else tour.Name = name; // the latest spelling
        return tour;
    }

    private async Task<Festival> FestivalAsync(string name, CancellationToken ct)
    {
        var festival = (await db.Festivals.ToListAsync(ct)).FirstOrDefault(f => Names.Same(f.Name, name));
        if (festival is null) db.Festivals.Add(festival = new Festival { Name = name });
        else festival.Name = name;
        return festival;
    }

    /// <summary>Removes the tours, festivals, venues and bands no concert has any more, except bands you added yourself. Call it after saving.</summary>
    public async Task RemoveUnusedAsync(CancellationToken ct = default)
    {
        await db.Tours.Where(t => !t.Concerts.Any()).ExecuteDeleteAsync(ct);
        await db.Festivals.Where(f => !f.Concerts.Any()).ExecuteDeleteAsync(ct);
        await db.Venues.Where(v => !v.Concerts.Any()).ExecuteDeleteAsync(ct);
        await db.Bands.Where(b => !b.Acts.Any() && !b.Kept).ExecuteDeleteAsync(ct);
    }
}

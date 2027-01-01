using Concerts.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Concerts.Api.Services;

/// <summary>
/// The places of venues that were saved without one, so they're on the map too. What you called it, its city and
/// whatever you typed of its address stay: only what's empty is filled in.
/// </summary>
public class VenuePlaces(ConcertsDbContext db, VenueLookup lookup, ILogger<VenuePlaces> logger)
{
    /// <summary>The venues with no place that haven't been looked for yet.</summary>
    public async Task<List<Venue>> WaitingAsync(CancellationToken ct = default) =>
        await db.Venues.Where(v => v.Latitude == null && v.LookedUpAt == null).OrderBy(v => v.Id).ToListAsync(ct);

    /// <summary>Looks for it and saves. False when the map didn't answer, to try again.</summary>
    public async Task<bool> LookUpAsync(Venue v, CancellationToken ct = default)
    {
        try
        {
            if (await lookup.FindAsync(v, ct) is { } found)
            {
                (v.Latitude, v.Longitude, v.OsmType, v.OsmId) = (found.Latitude, found.Longitude, found.OsmType, found.OsmId);
                (v.Street, v.City, v.Region) = (v.Street ?? found.Street, v.City ?? found.City, v.Region ?? found.Region);
                (v.Postcode, v.Country, v.CountryCode) = (v.Postcode ?? found.Postcode, v.Country ?? found.Country, v.CountryCode ?? found.CountryCode);
                (v.Website, v.Capacity, v.WikidataId) = (v.Website ?? found.Website, v.Capacity ?? found.Capacity, v.WikidataId ?? found.WikidataId);
            }
        }
        catch (LookupUnavailableException e)
        {
            logger.LogInformation("{Venue}: {Message}", v.Name, e.Message);
            return false;
        }
        v.LookedUpAt = DateTime.UtcNow;
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { db.Entry(v).State = EntityState.Detached; } // its last concert has just gone, and it too
        return true;
    }
}

using Concerts.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Concerts.Api.Services;

/// <summary>
/// The logos of tours and festivals. Wikidata knows some; the rest you add in the concert's form. One you've added or
/// removed yourself is left that way: only a tour or festival that hasn't been looked up yet gets a logo by itself.
/// </summary>
public class EventLogos(ConcertsDbContext db, WikimediaClient wikimedia, PictureClient pictures, ILogger<EventLogos> logger)
{
    /// <summary>Looks its logo up and saves. False when the site didn't answer, to try again.</summary>
    public async Task<bool> LookUpAsync(IHasLogo e, CancellationToken ct = default)
    {
        try
        {
            var link = e.LogoUpdatedAt is not null ? null
                : e is Tour tour ? await wikimedia.TourLogoAsync(tour.Name, tour.Band, ct)
                : await wikimedia.FestivalLogoAsync(e.Name, ct);
            if (link is not null && await pictures.GetAsync(link.Url, ct) is { } data && !Pictures.IsOpaque(data)) await KeepAsync(e, data, link.Url, ct);
        }
        catch (LookupUnavailableException x)
        {
            logger.LogInformation("{Event}: {Message}", e.Name, x.Message);
            return false;
        }
        e.LogoLookedUpAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>Your own logo for it. False when that isn't a picture.</summary>
    public async Task<bool> SetOwnAsync(IHasLogo e, byte[] data, CancellationToken ct = default)
    {
        if (!await KeepAsync(e, data, null, ct)) return false;
        e.LogoLookedUpAt ??= DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task RemoveAsync(IHasLogo e, CancellationToken ct = default)
    {
        await Of(e).ExecuteDeleteAsync(ct);
        e.LogoUpdatedAt = null;
        e.LogoLookedUpAt ??= DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    public IQueryable<EventLogo> Of(IHasLogo e) =>
        e is Tour ? db.EventLogos.Where(l => l.TourId == e.Id) : db.EventLogos.Where(l => l.FestivalId == e.Id);

    /// <summary>The tours and festivals that haven't been looked up yet.</summary>
    public async Task<List<IHasLogo>> WaitingAsync(CancellationToken ct = default) =>
        [.. await db.Tours.Include(t => t.Band).Where(t => t.LogoLookedUpAt == null).OrderBy(t => t.Id).ToListAsync(ct),
         .. await db.Festivals.Where(f => f.LogoLookedUpAt == null).OrderBy(f => f.Id).ToListAsync(ct)];

    private async Task<bool> KeepAsync(IHasLogo e, byte[] data, string? source, CancellationToken ct)
    {
        if (Pictures.Shrink(data, BandImageKind.Logo) is not { } webp) return false;
        var logo = await Of(e).FirstOrDefaultAsync(ct);
        if (logo is null) db.EventLogos.Add(logo = new EventLogo { Tour = e as Tour, Festival = e as Festival, ContentType = "image/webp", Data = webp });
        (logo.ContentType, logo.Data, logo.SourceUrl) = ("image/webp", webp, source);
        e.LogoUpdatedAt = DateTime.UtcNow;
        return true;
    }
}

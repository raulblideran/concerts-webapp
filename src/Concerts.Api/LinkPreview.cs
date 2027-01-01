using System.Globalization;
using System.Net;
using System.Text;
using Concerts.Api.Data;
using Concerts.Api.Endpoints;
using Microsoft.EntityFrameworkCore;

namespace Concerts.Api;

/// <summary>
/// The og: tags a chat app reads to preview a link: the concert's for /?concert=12 and /upcoming?concert=12, a
/// band's for /bands/3, a concert's photos for /gallery?concert=12, otherwise the site's own. They fill {{meta}} in the page's head on every request, since they
/// depend on the link. Never a price, a note or who you went with.
/// </summary>
public static class LinkPreview
{
    public const string Placeholder = "{{meta}}";
    private const string SiteName = "Concert Log";

    public static async Task<string> TagsAsync(HttpContext ctx, ConcertsDbContext db, int? bandId = null)
    {
        var site = $"{ctx.Request.Scheme}://{ctx.Request.Host}";
        var icon = $"{site}/icons/icon-512.png";
        if (bandId is { } id && await db.Bands.AsNoTracking().FirstOrDefaultAsync(b => b.Id == id, ctx.RequestAborted) is { } band)
        {
            var times = await db.Acts.Where(a => a.BandId == id).Select(a => a.Concert).AsNoTracking().ToListAsync(ctx.RequestAborted);
            var seen = times.Count(c => !c.IsUpcoming(UkTime.Today()));
            return Tags(band.Name, seen switch { 0 => times.Count > 0 ? "Seeing them soon" : band.WantToSee ? "On the list of bands to see" : "Not seen live yet", 1 => "Seen live once", 2 => "Seen live twice", _ => $"Seen live {seen} times" },
                $"{site}/bands/{id}", Art(site, band) ?? icon, large: band.ArtUpdatedAt is not null);
        }
        if (int.TryParse(ctx.Request.Query["concert"], NumberStyles.None, CultureInfo.InvariantCulture, out var concertId)
            && await ConcertsEndpoints.Whole(db.Concerts.AsNoTrackingWithIdentityResolution()).FirstOrDefaultAsync(c => c.Id == concertId, ctx.RequestAborted) is { } c)
        {
            if (ctx.Request.Path.StartsWithSegments("/gallery") && c.Photos.InOrder().FirstOrDefault() is { } first)
            {
                // a wide one, if there is one: that's the shape a chat app shows
                var shown = c.Photos.InOrder().FirstOrDefault(p => p.Width > p.Height) ?? first;
                return Tags($"{c.Title()}: {(c.Photos.Count == 1 ? "a photo" : $"{c.Photos.Count} photos")}", Line(c), $"{site}/gallery?concert={c.Id}", $"{site}/api/photos/{shown.Id}/screen?v={shown.Key[..8]}", large: true);
            }
            var upcoming = c.IsUpcoming(UkTime.Today());
            var lead = c.Acts.OrderBy(a => a.Order).Select(a => a.Band).FirstOrDefault();
            return Tags(c.Title(), Line(c), $"{site}{(upcoming ? "/upcoming" : "/")}?concert={c.Id}", (lead is null ? null : Art(site, lead)) ?? icon, large: lead?.ArtUpdatedAt is not null);
        }
        return Tags(SiteName, "Bands, concerts and festivals seen live", site + ctx.Request.Path, icon, large: false);
    }

    /// <summary>"10 December 2025 · Motorpoint Arena Nottingham · with TX2, Creeper · Rated 9/10"</summary>
    private static string Line(Concert c)
    {
        var parts = new List<string> { c.Date?.ToString("d MMMM yyyy", CultureInfo.InvariantCulture) ?? c.Year.ToString(CultureInfo.InvariantCulture) };
        if (c.Venue is not null) parts.Add(c.Venue.Name);
        var openers = c.Acts.Where(a => a.Role == ActRole.Opener).OrderBy(a => a.Order).Select(a => a.Band.Name).ToList();
        if (openers.Count > 0) parts.Add($"with {string.Join(", ", openers.Take(4))}{(openers.Count > 4 ? " and more" : "")}");
        if (c.Rating is { } r) parts.Add($"Rated {r.ToString("0.##", CultureInfo.InvariantCulture)}/10");
        return string.Join(" · ", parts);
    }

    private static string? Art(string site, Band b) =>
        b.ArtUpdatedAt is { } art ? $"{site}/api/bands/{b.Id}/image/art?v={art.Ticks}"
        : b.PhotoUpdatedAt is { } photo ? $"{site}/api/bands/{b.Id}/image/photo?v={photo.Ticks}"
        : null;

    private static string Tags(string title, string description, string url, string image, bool large)
    {
        var html = new StringBuilder();
        void Add(string attribute, string name, string content) =>
            html.Append($"<meta {attribute}=\"{name}\" content=\"{WebUtility.HtmlEncode(content)}\" />\n        ");
        Add("property", "og:type", "website");
        Add("property", "og:site_name", SiteName);
        Add("property", "og:title", title);
        Add("property", "og:description", description);
        Add("property", "og:url", url);
        Add("property", "og:image", image);
        Add("name", "twitter:card", large ? "summary_large_image" : "summary");
        return html.ToString().TrimEnd();
    }
}

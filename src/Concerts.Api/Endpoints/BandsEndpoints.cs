using Concerts.Api.Auth;
using Concerts.Api.Contracts;
using Concerts.Api.Data;
using Concerts.Api.Services;
using Microsoft.EntityFrameworkCore;

namespace Concerts.Api.Endpoints;

/// <summary>Bands and venues: added by saving a concert, and changed here. A band can also be added by itself.</summary>
public static class BandsEndpoints
{
    private const int MaxPictureBytes = 5 * 1024 * 1024;

    public static void MapBandsEndpoints(this IEndpointRouteBuilder app)
    {
        var bands = app.MapGroup("/api/bands");

        bands.MapGet("/", async (ConcertsDbContext db) =>
            (await db.Bands.AsNoTracking().ToListAsync()).OrderBy(b => b.Name, StringComparer.OrdinalIgnoreCase).Select(b => BandDto.From(b)));

        bands.MapGet("/{id:int}", async (int id, ConcertsDbContext db) =>
            await db.Bands.AsNoTracking().FirstOrDefaultAsync(b => b.Id == id) is { } b ? Results.Ok(await WholeAsync(db, b)) : Results.NotFound());

        // Anyone can see it. Its link carries a version (BandSummaryDto.ImageUrl), so it can be cached for good.
        bands.MapGet("/{id:int}/image/{kind}", async (int id, string kind, ConcertsDbContext db, HttpContext ctx) =>
        {
            if (Kind(kind) is not { } which) return Results.NotFound();
            var i = await db.BandImages.AsNoTracking().FirstOrDefaultAsync(x => x.BandId == id && x.Kind == which);
            if (i is null) return Results.NotFound();
            ctx.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
            return Results.File(i.Data, i.ContentType);
        });

        var write = bands.MapGroup("").RequireAuthorization(Policies.Editor);

        // A band with no concert. One that's already here is kept instead of being added twice.
        write.MapPost("/", async (BandAddRequest req, ConcertsDbContext db, BandLookupSignal lookups, CancellationToken ct) =>
        {
            var errors = new BandRequest(req.Name, null, null, null, null, null).Validate();
            if (errors.Count > 0) return Results.ValidationProblem(errors);
            var name = req.Name!.Trim();
            var b = (await db.Bands.ToListAsync(ct)).FirstOrDefault(x => Names.Same(x.Name, name));
            var added = b is null;
            if (b is null) db.Bands.Add(b = new Band { Name = name });
            b.Kept = true;
            if (req.WantToSee) b.WantToSee = true;
            await db.SaveChangesAsync(ct);
            if (b.SyncedAt is null) lookups.Wake();
            return added ? Results.Created($"/api/bands/{b.Id}", BandDto.From(b)) : Results.Ok(await WholeAsync(db, b));
        });

        write.MapPut("/{id:int}/want", async (int id, WantRequest req, ConcertsDbContext db, CancellationToken ct) =>
        {
            if (await db.Bands.FirstOrDefaultAsync(x => x.Id == id, ct) is not { } b) return Results.NotFound();
            b.WantToSee = req.Want;
            if (req.Want) b.Kept = true; // so it's still here if its last concert is deleted
            await db.SaveChangesAsync(ct);
            return Results.Ok(await WholeAsync(db, b));
        });

        write.MapDelete("/{id:int}", async (int id, ConcertsDbContext db, CancellationToken ct) =>
        {
            if (await db.Acts.AnyAsync(a => a.BandId == id, ct)) return Results.Problem("They're on a concert, so they can't be removed.", statusCode: 409);
            return await db.Bands.Where(b => b.Id == id).ExecuteDeleteAsync(ct) == 0 ? Results.NotFound() : Results.NoContent();
        });

        write.MapPut("/{id:int}", async (int id, BandRequest req, ConcertsDbContext db, CancellationToken ct) =>
        {
            var errors = req.Validate();
            if (errors.Count > 0) return Results.ValidationProblem(errors);
            if (await db.Bands.FirstOrDefaultAsync(x => x.Id == id, ct) is not { } b) return Results.NotFound();
            b.Name = req.Name!.Trim();
            b.Genres = (req.Genres ?? []).Where(g => !string.IsNullOrWhiteSpace(g)).Select(g => g.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            (b.Country, b.FormedYear, b.Bio, b.Website) = (req.Country, req.FormedYear, req.Bio, req.Website);
            await db.SaveChangesAsync(ct);
            return Results.Ok(await WholeAsync(db, b));
        });

        // Look it up again: fills in whatever is empty, and fetches pictures that have changed
        write.MapPost("/{id:int}/lookup", async (int id, ConcertsDbContext db, BandMetadataService meta, CancellationToken ct) =>
        {
            if (await db.Bands.FirstOrDefaultAsync(x => x.Id == id, ct) is not { } b) return Results.NotFound();
            return await meta.RefreshAsync(b, ct)
                ? Results.Ok(await WholeAsync(db, b))
                : Results.Problem("The band sites aren't answering. Try again in a minute.", statusCode: 502);
        }).RequireRateLimiting("lookup");

        // The pictures of them on other sites, to choose from, best first
        write.MapGet("/{id:int}/pictures", async (int id, ConcertsDbContext db, BandMetadataService meta, CancellationToken ct) =>
        {
            if (await db.Bands.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) is not { } b) return Results.NotFound();
            var all = await meta.OfferAsync(b, ct);
            static object Offered(List<PictureLink> links) => links.Select(l => new { l.Url, small = l.Small ?? l.Url, l.Site, l.Taken, l.Credit, l.Page });
            return Results.Ok(new { photo = Offered(all.Photo), logo = Offered(all.Logo), art = Offered(all.Art), all.Complete });
        }).RequireRateLimiting("lookup");

        // One of those, chosen
        write.MapPost("/{id:int}/image/{kind}/choose", async (int id, string kind, PictureChoice choice, ConcertsDbContext db, BandMetadataService meta, CancellationToken ct) =>
        {
            if (Kind(kind) is not { } which || await db.Bands.FirstOrDefaultAsync(x => x.Id == id, ct) is not { } b) return Results.NotFound();
            if (choice.Url is not { Length: <= 1000 } url || !PictureClient.IsKnown(url, out _)) return Results.Problem("That picture isn't one of the ones offered.", statusCode: 400);
            if (choice.Credit?.Length > 200 || (choice.Page is { } page && (page.Length > 1000 || !page.StartsWith("https://commons.wikimedia.org/", StringComparison.Ordinal))))
                return Results.Problem("That picture's credit isn't right.", statusCode: 400);
            try
            {
                return await meta.ChooseAsync(b, which, new PictureLink(url, "", Credit: choice.Credit, Page: choice.Page), ct)
                    ? Results.Ok(await WholeAsync(db, b))
                    : Results.Problem("That picture isn't there any more.", statusCode: 400);
            }
            catch (LookupUnavailableException)
            {
                return Results.Problem("The picture's site isn't answering. Try again in a moment.", statusCode: 502);
            }
        });

        // Your own picture of them; the body is the picture itself
        write.MapPut("/{id:int}/image/{kind}", async (int id, string kind, HttpRequest request, ConcertsDbContext db, BandMetadataService meta, CancellationToken ct) =>
        {
            if (Kind(kind) is not { } which || await db.Bands.FirstOrDefaultAsync(x => x.Id == id, ct) is not { } b) return Results.NotFound();
            if (await Bodies.ReadUpToAsync(request.Body, MaxPictureBytes, ct) is not { } data) return Results.Problem("That picture is too big (over 5 MB).", statusCode: 400);
            return await meta.SetOwnAsync(b, which, data, ct: ct)
                ? Results.Ok(await WholeAsync(db, b))
                : Results.Problem("That isn't a JPEG, PNG or WebP picture.", statusCode: 400);
        });

        write.MapDelete("/{id:int}/image/{kind}", async (int id, string kind, ConcertsDbContext db, CancellationToken ct) =>
        {
            if (Kind(kind) is not { } which || await db.Bands.FirstOrDefaultAsync(x => x.Id == id, ct) is not { } b) return Results.NotFound();
            await db.BandImages.Where(i => i.BandId == id && i.Kind == which).ExecuteDeleteAsync(ct);
            BandMetadataService.Stamp(b, which, null);
            await db.SaveChangesAsync(ct);
            return Results.Ok(await WholeAsync(db, b));
        });

        // ---------- venues ----------

        app.MapGet("/api/venues", async (ConcertsDbContext db) =>
            (await db.Venues.AsNoTracking().ToListAsync()).OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase).Select(VenueDto.From));

        app.MapPut("/api/venues/{id:int}", async (int id, VenueRequest req, ConcertsDbContext db, BandLookupSignal lookups, CancellationToken ct) =>
        {
            var error = string.IsNullOrWhiteSpace(req.Name) ? "The venue needs a name." : req.Error();
            if (error is not null) return Results.ValidationProblem(new Dictionary<string, string[]> { ["Venue"] = [error] });
            if (await db.Venues.FirstOrDefaultAsync(x => x.Id == id, ct) is not { } v) return Results.NotFound();
            var was = (v.Name, v.City);
            req.ApplyTo(v);
            if (was != (v.Name, v.City)) v.LookedUpAt = null; // it may be on the map by that name
            await db.SaveChangesAsync(ct);
            if (v is { Latitude: null, LookedUpAt: null }) lookups.Wake();
            return Results.Ok(VenueDto.From(v));
        }).RequireAuthorization(Policies.Editor);
    }

    private static async Task<BandDto> WholeAsync(ConcertsDbContext db, Band b) =>
        BandDto.From(b, await db.BandImages.AsNoTracking().Where(i => i.BandId == b.Id && i.Credit != null)
            .OrderBy(i => i.Kind).Select(i => new PictureCredit(i.Kind, i.Credit!, i.CreditUrl)).ToListAsync());

    private static BandImageKind? Kind(string kind) =>
        kind switch { "photo" => BandImageKind.Photo, "logo" => BandImageKind.Logo, "art" => BandImageKind.Art, _ => null };
}

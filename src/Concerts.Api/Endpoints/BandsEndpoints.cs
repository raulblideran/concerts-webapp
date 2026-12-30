using Concerts.Api.Auth;
using Concerts.Api.Contracts;
using Concerts.Api.Data;
using Concerts.Api.Services;
using Microsoft.EntityFrameworkCore;

namespace Concerts.Api.Endpoints;

/// <summary>Bands and venues: added by saving a concert, and changed here.</summary>
public static class BandsEndpoints
{
    private const int MaxPictureBytes = 5 * 1024 * 1024;

    public static void MapBandsEndpoints(this IEndpointRouteBuilder app)
    {
        var bands = app.MapGroup("/api/bands");

        bands.MapGet("/", async (ConcertsDbContext db) =>
            (await db.Bands.AsNoTracking().ToListAsync()).OrderBy(b => b.Name, StringComparer.OrdinalIgnoreCase).Select(BandDto.From));

        bands.MapGet("/{id:int}", async (int id, ConcertsDbContext db) =>
            await db.Bands.AsNoTracking().FirstOrDefaultAsync(b => b.Id == id) is { } b ? Results.Ok(BandDto.From(b)) : Results.NotFound());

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

        write.MapPut("/{id:int}", async (int id, BandRequest req, ConcertsDbContext db, CancellationToken ct) =>
        {
            var errors = req.Validate();
            if (errors.Count > 0) return Results.ValidationProblem(errors);
            if (await db.Bands.FirstOrDefaultAsync(x => x.Id == id, ct) is not { } b) return Results.NotFound();
            b.Name = req.Name!.Trim();
            b.Genres = (req.Genres ?? []).Where(g => !string.IsNullOrWhiteSpace(g)).Select(g => g.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            (b.Country, b.FormedYear, b.Bio, b.Website) = (req.Country, req.FormedYear, req.Bio, req.Website);
            await db.SaveChangesAsync(ct);
            return Results.Ok(BandDto.From(b));
        });

        // Look it up again: fills in whatever is empty, and fetches pictures that have changed
        write.MapPost("/{id:int}/lookup", async (int id, ConcertsDbContext db, BandMetadataService meta, CancellationToken ct) =>
        {
            if (await db.Bands.FirstOrDefaultAsync(x => x.Id == id, ct) is not { } b) return Results.NotFound();
            return await meta.RefreshAsync(b, ct)
                ? Results.Ok(BandDto.From(b))
                : Results.Problem("The band sites aren't answering. Try again in a minute.", statusCode: 502);
        }).RequireRateLimiting("lookup");

        // The pictures TheAudioDB has of them, to choose from. The page fetches the chosen one through
        // /api/concerts/picture-from and saves it like any other.
        write.MapGet("/{id:int}/pictures", async (int id, ConcertsDbContext db, AudioDbClient audioDb, CancellationToken ct) =>
        {
            if (await db.Bands.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) is not { } b) return Results.NotFound();
            try
            {
                var found = await audioDb.FindAsync(b.Name, b.AudioDbId, b.MusicBrainzId, ct);
                List<string> Safe(List<string>? links) => (links ?? []).Where(l => PictureClient.IsKnown(l, out _)).ToList();
                return Results.Ok(new { photo = Safe(found?.Photos), logo = Safe(found?.Logos), art = Safe(found?.Arts) });
            }
            catch (LookupUnavailableException e)
            {
                return Results.Problem($"{e.Site} isn't answering. Try again in a moment.", statusCode: 502);
            }
        }).RequireRateLimiting("lookup");

        // Your own picture of them; the body is the picture itself
        write.MapPut("/{id:int}/image/{kind}", async (int id, string kind, HttpRequest request, ConcertsDbContext db, BandMetadataService meta, CancellationToken ct) =>
        {
            if (Kind(kind) is not { } which || await db.Bands.FirstOrDefaultAsync(x => x.Id == id, ct) is not { } b) return Results.NotFound();
            if (await Bodies.ReadUpToAsync(request.Body, MaxPictureBytes, ct) is not { } data) return Results.Problem("That picture is too big (over 5 MB).", statusCode: 400);
            return await meta.SetOwnAsync(b, which, data, ct)
                ? Results.Ok(BandDto.From(b))
                : Results.Problem("That isn't a JPEG, PNG or WebP picture.", statusCode: 400);
        });

        write.MapDelete("/{id:int}/image/{kind}", async (int id, string kind, ConcertsDbContext db, CancellationToken ct) =>
        {
            if (Kind(kind) is not { } which || await db.Bands.FirstOrDefaultAsync(x => x.Id == id, ct) is not { } b) return Results.NotFound();
            await db.BandImages.Where(i => i.BandId == id && i.Kind == which).ExecuteDeleteAsync(ct);
            BandMetadataService.Stamp(b, which, null);
            await db.SaveChangesAsync(ct);
            return Results.Ok(BandDto.From(b));
        });

        // ---------- venues ----------

        app.MapGet("/api/venues", async (ConcertsDbContext db) =>
            (await db.Venues.AsNoTracking().ToListAsync()).OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase).Select(VenueDto.From));

        app.MapPut("/api/venues/{id:int}", async (int id, VenueRequest req, ConcertsDbContext db, CancellationToken ct) =>
        {
            var error = string.IsNullOrWhiteSpace(req.Name) ? "The venue needs a name." : req.Error();
            if (error is not null) return Results.ValidationProblem(new Dictionary<string, string[]> { ["Venue"] = [error] });
            if (await db.Venues.FirstOrDefaultAsync(x => x.Id == id, ct) is not { } v) return Results.NotFound();
            req.ApplyTo(v);
            await db.SaveChangesAsync(ct);
            return Results.Ok(VenueDto.From(v));
        }).RequireAuthorization(Policies.Editor);
    }

    private static BandImageKind? Kind(string kind) =>
        kind switch { "photo" => BandImageKind.Photo, "logo" => BandImageKind.Logo, "art" => BandImageKind.Art, _ => null };
}

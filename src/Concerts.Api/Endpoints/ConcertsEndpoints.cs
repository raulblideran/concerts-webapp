using System.Text;
using Concerts.Api.Auth;
using Concerts.Api.Contracts;
using Concerts.Api.Data;
using Concerts.Api.Import;
using Concerts.Api.Services;
using Microsoft.EntityFrameworkCore;

namespace Concerts.Api.Endpoints;

public static class ConcertsEndpoints
{
    private const int MaxPictureBytes = 3 * 1024 * 1024;

    public static void MapConcertsEndpoints(this IEndpointRouteBuilder app)
    {
        var concerts = app.MapGroup("/api/concerts");

        // both the ones you've been to and the ones to come: each says which it is (upcoming)
        concerts.MapGet("/", async (ConcertsDbContext db) =>
        {
            var all = await Whole(db.Concerts.AsNoTrackingWithIdentityResolution()).ToListAsync();
            return all.OrderByDescending(c => c.Date ?? new DateOnly(c.Year, 1, 1)).ThenByDescending(c => c.Id).Select(ConcertDto.From);
        });

        concerts.MapGet("/{id:int}", async (int id, ConcertsDbContext db) =>
            await Whole(db.Concerts.AsNoTrackingWithIdentityResolution()).FirstOrDefaultAsync(c => c.Id == id) is { } c
                ? Results.Ok(ConcertDto.From(c))
                : Results.NotFound());

        var write = concerts.MapGroup("").RequireAuthorization(Policies.Editor);

        write.MapPost("/", async (ConcertUpsertRequest req, ConcertsDbContext db, ConcertWriter writer, BandLookupSignal lookups, CancellationToken ct) =>
        {
            var c = new Concert();
            if (await SaveAsync(req, c, db, writer, lookups, ct) is { } problem) return problem;
            return Results.Created($"/api/concerts/{c.Id}", ConcertDto.From(c));
        });

        write.MapPut("/{id:int}", async (int id, ConcertUpsertRequest req, ConcertsDbContext db, ConcertWriter writer, BandLookupSignal lookups, CancellationToken ct) =>
        {
            if (await Whole(db.Concerts).FirstOrDefaultAsync(x => x.Id == id, ct) is not { } c) return Results.NotFound();
            return await SaveAsync(req, c, db, writer, lookups, ct) ?? Results.Ok(ConcertDto.From(c));
        });

        write.MapDelete("/{id:int}", async (int id, ConcertsDbContext db, ConcertWriter writer, PhotoStore photos, CancellationToken ct) =>
        {
            var keys = await db.Photos.Where(p => p.ConcertId == id).Select(p => p.Key).ToListAsync(ct);
            if (await db.Concerts.Where(c => c.Id == id).ExecuteDeleteAsync(ct) == 0) return Results.NotFound();
            foreach (var key in keys) photos.Delete(key);
            await writer.RemoveUnusedAsync(ct);
            return Results.NoContent();
        });

        // ---------- your own poster (ConcertPoster), shown instead of the headliner's photo ----------

        // Anyone can see it. Its link carries a version (ConcertDto.PosterUrl), so it can be cached for good.
        concerts.MapGet("/{id:int}/poster", async (int id, ConcertsDbContext db, HttpContext ctx) =>
        {
            var p = await db.ConcertPosters.AsNoTracking().FirstOrDefaultAsync(x => x.ConcertId == id);
            if (p is null) return Results.NotFound();
            ctx.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
            return Results.File(p.Data, p.ContentType);
        });

        // The body is the picture itself: the form shrinks it to a JPEG first.
        write.MapPut("/{id:int}/poster", async (int id, HttpRequest request, ConcertsDbContext db, CancellationToken ct) =>
        {
            if (await Whole(db.Concerts).FirstOrDefaultAsync(x => x.Id == id, ct) is not { } c) return Results.NotFound();
            if (await Bodies.ReadUpToAsync(request.Body, MaxPictureBytes, ct) is not { } data) return Problem("Poster", "That picture is too big (over 3 MB).");
            if (Picture.Sniff(data) is not { } type) return Problem("Poster", "That isn't a JPEG, PNG or WebP picture.");
            var now = DateTime.UtcNow;
            var poster = await db.ConcertPosters.FirstOrDefaultAsync(p => p.ConcertId == id, ct);
            if (poster is null) db.ConcertPosters.Add(new ConcertPoster { ConcertId = id, ContentType = type, Data = data, UpdatedAt = now });
            else (poster.ContentType, poster.Data, poster.UpdatedAt) = (type, data, now);
            c.PosterUpdatedAt = now;
            await db.SaveChangesAsync(ct);
            return Results.Ok(ConcertDto.From(c));
        });

        write.MapDelete("/{id:int}/poster", async (int id, ConcertsDbContext db, CancellationToken ct) =>
        {
            if (await Whole(db.Concerts).FirstOrDefaultAsync(x => x.Id == id, ct) is not { } c) return Results.NotFound();
            await db.ConcertPosters.Where(p => p.ConcertId == id).ExecuteDeleteAsync(ct);
            c.PosterUpdatedAt = null;
            await db.SaveChangesAsync(ct);
            return Results.Ok(ConcertDto.From(c));
        });

        // A picture from a link pasted in the form. The browser can't read another site's pictures, so the server
        // fetches it (public internet only: CoverFetcher) and the form shows and shrinks it before saving it.
        write.MapGet("/picture-from", async (string? url, CoverFetcher fetcher, HttpContext ctx, CancellationToken ct) =>
        {
            var got = await fetcher.FetchAsync(url, ct);
            if (got.Data is null) return Problem("Poster", got.Error!);
            ctx.Response.Headers.CacheControl = "no-store";
            return Results.File(got.Data, got.ContentType);
        });

        app.MapGet("/api/export.csv", async (ConcertsDbContext db) =>
        {
            var all = await Whole(db.Concerts.AsNoTrackingWithIdentityResolution()).ToListAsync();
            var csv = ConcertCsv.Write(all.OrderBy(c => c.Date ?? new DateOnly(c.Year, 12, 31)).ThenBy(c => c.Id));
            return Results.File(Encoding.UTF8.GetBytes(csv), "text/csv", $"concerts-{UkTime.Today():yyyy-MM-dd}.csv");
        }).RequireAuthorization(Policies.Editor);
    }

    private static async Task<IResult?> SaveAsync(ConcertUpsertRequest req, Concert c, ConcertsDbContext db, ConcertWriter writer, BandLookupSignal lookups, CancellationToken ct)
    {
        var errors = req.Validate();
        if (errors.Count > 0) return Results.ValidationProblem(errors);
        if (await writer.ApplyAsync(req, c, ct) is { } problems) return Results.ValidationProblem(problems);
        if (c.Id == 0) db.Concerts.Add(c);
        await db.SaveChangesAsync(ct);
        await writer.RemoveUnusedAsync(ct);
        if (c.Acts.Any(a => a.Band.SyncedAt is null) || c.Tour is { LogoLookedUpAt: null } || c.Festival is { LogoLookedUpAt: null }
            || c.Venue is { Latitude: null, LookedUpAt: null }) lookups.Wake();
        return null;
    }

    private static IResult Problem(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    /// <summary>Concerts with everything ConcertDto shows.</summary>
    public static IQueryable<Concert> Whole(IQueryable<Concert> q) =>
        q.Include(c => c.Venue).Include(c => c.Tour).Include(c => c.Festival).Include(c => c.Photos).Include(c => c.Acts).ThenInclude(a => a.Band).AsSplitQuery();
}

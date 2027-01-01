using Concerts.Api.Auth;
using Concerts.Api.Contracts;
using Concerts.Api.Data;
using Concerts.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Concerts.Api.Endpoints;

/// <summary>Your own photos from concerts: the Gallery page, and the ticket's strip of them.</summary>
public static class PhotosEndpoints
{
    public static void MapPhotosEndpoints(this IEndpointRouteBuilder app)
    {
        var photos = app.MapGroup("/api/photos");

        photos.MapGet("/", async (int? concert, ConcertsDbContext db, CancellationToken ct) =>
            (await db.Photos.AsNoTracking().Where(p => concert == null || p.ConcertId == concert).ToListAsync(ct)).InOrder().Select(PhotoDto.From));

        // Anyone can see it. Its link has the photo's key in it, so it can be cached for good.
        photos.MapGet("/{id:int}/{size}", async (int id, string size, bool? download, ConcertsDbContext db, PhotoStore store, HttpContext ctx, CancellationToken ct) =>
        {
            if (Size(size) is not { } which) return Results.NotFound();
            var photo = await db.Photos.AsNoTracking().Where(p => p.Id == id).Select(p => new { p.Key, p.TakenAt, p.Concert }).FirstOrDefaultAsync(ct);
            if (photo is null || store.Find(photo.Key, which) is not { } file) return Results.NotFound();
            ctx.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
            var day = photo.TakenAt is { } at ? DateOnly.FromDateTime(at) : photo.Concert.Date;
            return Results.File(file, "image/webp", download == true ? $"concert-{day?.ToString("yyyy-MM-dd") ?? photo.Concert.Year.ToString()}-{id}.webp" : null);
        });

        // One photo per request: the body is the photo itself, as it is in the camera. taken is what the browser read
        // from it (js/photo-upload.js), which also has to know before it's sent. act is whose set it's from, at a festival.
        app.MapPost("/api/concerts/{id:int}/photos", async (int id, DateTime? taken, int? act, HttpRequest request, ConcertsDbContext db, PhotoStore store, CancellationToken ct) =>
        {
            if (!await db.Concerts.AnyAsync(c => c.Id == id, ct)) return Results.NotFound();
            if (act is not null && !await db.Acts.AnyAsync(a => a.Id == act && a.ConcertId == id, ct)) return Problem(NotOnTheBill);
            if (await Bodies.ReadUpToAsync(request.Body, PhotoStore.MaxBytes, ct) is not { } data)
                return Problem($"That photo is too big (over {PhotoStore.MaxBytes / 1024 / 1024} MB).");

            var hash = PhotoStore.HashOf(data);
            if (await db.Photos.FirstOrDefaultAsync(p => p.Hash == hash, ct) is { } there)
            {
                if (act is not null && there.ConcertId == id) there.ActId = act; // sent again to say whose set it's from
                await db.SaveChangesAsync(ct);
                return Results.Ok(new { photo = PhotoDto.From(there), already = true });
            }

            var (saved, error) = await store.SaveAsync(data, ct);
            if (saved is null) return Problem(error!);
            var photo = new Photo
            {
                ConcertId = id, ActId = act, Key = saved.Key, Hash = hash, Width = saved.Width, Height = saved.Height,
                TakenAt = taken is { Year: >= 1950 } t && t <= DateTime.UtcNow.AddDays(1) ? DateTime.SpecifyKind(t, DateTimeKind.Unspecified) : null,
            };
            db.Photos.Add(photo);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch
            {
                store.Delete(saved.Key); // its concert was deleted meanwhile, or the same photo got here first
                throw;
            }
            return Results.Created($"/api/photos/{photo.Id}/full", new { photo = PhotoDto.From(photo), already = false });
        })
        .RequireAuthorization(Policies.Editor)
        .WithMetadata(new RequestSizeLimitAttribute(PhotoStore.MaxBytes + 1024 * 1024)); // the server's own limit is 28 MB

        var write = photos.MapGroup("").RequireAuthorization(Policies.Editor);

        // To another show
        write.MapPut("/{id:int}", async (int id, PhotoMove move, ConcertsDbContext db, CancellationToken ct) =>
        {
            if (await db.Photos.FirstOrDefaultAsync(p => p.Id == id, ct) is not { } photo) return Results.NotFound();
            if (!await db.Concerts.AnyAsync(c => c.Id == move.ConcertId, ct)) return Problem("That concert isn't here any more. Reload the page.");
            if (photo.ConcertId != move.ConcertId)
            {
                // still the same band, where they played there too
                var band = await db.Acts.Where(a => a.Id == photo.ActId).Select(a => (int?)a.BandId).FirstOrDefaultAsync(ct);
                photo.ActId = await db.Acts.Where(a => a.ConcertId == move.ConcertId && a.BandId == band).Select(a => (int?)a.Id).FirstOrDefaultAsync(ct);
                photo.ConcertId = move.ConcertId;
                await db.SaveChangesAsync(ct);
            }
            return Results.Ok(PhotoDto.From(photo));
        });

        // Whose set they're from, for any number of a concert's photos at once
        write.MapPut("/act", async (PhotosOfAct req, ConcertsDbContext db, CancellationToken ct) =>
        {
            var ids = (req.Ids ?? []).Distinct().ToList();
            var photos = await db.Photos.Where(p => ids.Contains(p.Id)).ToListAsync(ct);
            if (photos.Count == 0 || photos.Count != ids.Count) return Problem("Some of those photos aren't here any more. Reload the page.");
            if (req.ActId is { } act)
            {
                var concert = await db.Acts.Where(a => a.Id == act).Select(a => (int?)a.ConcertId).FirstOrDefaultAsync(ct);
                if (concert is null || photos.Any(p => p.ConcertId != concert)) return Problem(NotOnTheBill);
            }
            foreach (var p in photos) p.ActId = req.ActId;
            await db.SaveChangesAsync(ct);
            return Results.Ok(photos.InOrder().Select(PhotoDto.From));
        });

        write.MapDelete("/{id:int}", async (int id, ConcertsDbContext db, PhotoStore store, CancellationToken ct) =>
        {
            if (await db.Photos.FirstOrDefaultAsync(p => p.Id == id, ct) is not { } photo) return Results.NotFound();
            db.Photos.Remove(photo);
            await db.SaveChangesAsync(ct);
            store.Delete(photo.Key);
            return Results.NoContent();
        });
    }

    /// <summary>As the night went. One that doesn't say when it was taken goes after the ones that do.</summary>
    public static IEnumerable<Photo> InOrder(this IEnumerable<Photo> photos) =>
        photos.OrderBy(p => p.TakenAt is null).ThenBy(p => p.TakenAt).ThenBy(p => p.Id);

    private const string NotOnTheBill = "That band isn't on the line-up any more. Reload the page.";

    private static PhotoSize? Size(string size) =>
        size switch { "full" => PhotoSize.Full, "screen" => PhotoSize.Screen, "small" => PhotoSize.Small, _ => null };

    private static IResult Problem(string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { ["Photo"] = [message] });
}

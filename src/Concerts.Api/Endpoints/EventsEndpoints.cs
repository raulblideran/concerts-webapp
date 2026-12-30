using Concerts.Api.Auth;
using Concerts.Api.Contracts;
using Concerts.Api.Data;
using Concerts.Api.Services;
using Microsoft.EntityFrameworkCore;

namespace Concerts.Api.Endpoints;

/// <summary>The logos of tours (/api/tours) and festivals (/api/festivals). Both are added by saving a concert.</summary>
public static class EventsEndpoints
{
    private const int MaxPictureBytes = 5 * 1024 * 1024;

    public static void MapEventsEndpoints(this IEndpointRouteBuilder app)
    {
        Map(app.MapGroup("/api/tours/{id:int}/logo"), async (db, id, ct) => await db.Tours.FirstOrDefaultAsync(t => t.Id == id, ct));
        Map(app.MapGroup("/api/festivals/{id:int}/logo"), async (db, id, ct) => await db.Festivals.FirstOrDefaultAsync(f => f.Id == id, ct));
    }

    private static void Map(RouteGroupBuilder logo, Func<ConcertsDbContext, int, CancellationToken, Task<IHasLogo?>> find)
    {
        // Anyone can see it. Its link carries a version (EventDto.LogoUrl), so it can be cached for good.
        logo.MapGet("", async (int id, ConcertsDbContext db, EventLogos logos, HttpContext ctx, CancellationToken ct) =>
        {
            if (await find(db, id, ct) is not { } e || await logos.Of(e).AsNoTracking().FirstOrDefaultAsync(ct) is not { } l) return Results.NotFound();
            ctx.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
            return Results.File(l.Data, l.ContentType);
        });

        // Your own logo for it; the body is the picture itself
        logo.MapPut("", async (int id, HttpRequest request, ConcertsDbContext db, EventLogos logos, CancellationToken ct) =>
        {
            if (await find(db, id, ct) is not { } e) return Results.NotFound();
            if (await Bodies.ReadUpToAsync(request.Body, MaxPictureBytes, ct) is not { } data) return Results.Problem("That logo is too big (over 5 MB).", statusCode: 400);
            return await logos.SetOwnAsync(e, data, ct) ? Results.Ok(Dto(e)) : Results.Problem("That isn't a JPEG, PNG or WebP picture.", statusCode: 400);
        }).RequireAuthorization(Policies.Editor);

        logo.MapDelete("", async (int id, ConcertsDbContext db, EventLogos logos, CancellationToken ct) =>
        {
            if (await find(db, id, ct) is not { } e) return Results.NotFound();
            await logos.RemoveAsync(e, ct);
            return Results.Ok(Dto(e));
        }).RequireAuthorization(Policies.Editor);
    }

    private static EventDto Dto(IHasLogo e) => (e is Tour t ? EventDto.From(t) : EventDto.From((Festival)e))!;
}

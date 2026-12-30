using System.Text.Json;
using System.Text.Json.Serialization;
using Concerts.Api.Contracts;
using Concerts.Api.Data;
using Concerts.Api.Endpoints;
using Concerts.Api.Services;
using Microsoft.EntityFrameworkCore;

namespace Concerts.Api.Import;

/// <summary>
/// The first concerts (seed.json), added by the seed command. It never runs by itself, so one you delete stays
/// deleted, and running it again only adds what isn't there.
/// </summary>
public static class SeedData
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    public static List<ConcertUpsertRequest> Read()
    {
        using var stream = typeof(SeedData).Assembly.GetManifestResourceStream("seed.json") ?? throw new InvalidOperationException("seed.json isn't in the build.");
        return JsonSerializer.Deserialize<List<ConcertUpsertRequest>>(stream, Json)!;
    }

    /// <summary>Adds the ones that aren't there: the same day with the same headliner is the same concert.</summary>
    public static async Task<(List<Concert> Added, List<Concert> AlreadyThere)> AddAsync(ConcertsDbContext db, ConcertWriter writer, CancellationToken ct = default)
    {
        var (added, there) = (new List<Concert>(), new List<Concert>());
        foreach (var req in Read())
        {
            var errors = req.Validate();
            if (errors.Count > 0) throw new InvalidOperationException($"seed.json: {string.Join(" ", errors.Values.SelectMany(e => e))}");
            var headliner = req.Acts!.First(a => a.Role == ActRole.Headliner).Band!;
            var sameDay = await ConcertsEndpoints.Whole(db.Concerts).Where(c => c.Date == req.Date).ToListAsync(ct);
            if (sameDay.FirstOrDefault(c => c.Acts.Any(a => Names.Same(a.Band.Name, headliner))) is { } known)
            {
                there.Add(known);
                continue;
            }
            var concert = new Concert();
            if (await writer.ApplyAsync(req, concert, ct) is { } problems) throw new InvalidOperationException($"seed.json: {string.Join(" ", problems.Values.SelectMany(e => e))}");
            db.Concerts.Add(concert);
            await db.SaveChangesAsync(ct);
            added.Add(concert);
        }
        return (added, there);
    }
}

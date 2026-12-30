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

    public static List<ConcertUpsertRequest> Read() => Read<ConcertUpsertRequest>("seed.json");

    private static List<T> Read<T>(string file)
    {
        using var stream = typeof(SeedData).Assembly.GetManifestResourceStream(file) ?? throw new InvalidOperationException($"{file} isn't in the build.");
        return JsonSerializer.Deserialize<List<T>>(stream, Json)!;
    }

    private sealed record ChosenPictures(string Band, PictureChoice? Photo, PictureChoice? Logo, PictureChoice? Art);

    /// <summary>
    /// The pictures picked by hand for the first bands (band-pictures.json), in place of looked-up ones and never of
    /// your own. Returns the bands that got one; a picture that can't be fetched is left to the lookup.
    /// </summary>
    public static async Task<List<string>> AddPicturesAsync(ConcertsDbContext db, BandMetadataService meta, CancellationToken ct = default)
    {
        var got = new List<string>();
        var bands = await db.Bands.ToListAsync(ct);
        foreach (var chosen in Read<ChosenPictures>("band-pictures.json"))
        {
            if (bands.FirstOrDefault(b => Names.Same(b.Name, chosen.Band)) is not { } band) continue;
            foreach (var (kind, picture) in new[] { (BandImageKind.Photo, chosen.Photo), (BandImageKind.Logo, chosen.Logo), (BandImageKind.Art, chosen.Art) })
            {
                if (picture?.Url is not { } url || await db.BandImages.AnyAsync(i => i.BandId == band.Id && i.Kind == kind && i.SourceUrl == null, ct)) continue;
                try
                {
                    if (await meta.ChooseAsync(band, kind, new PictureLink(url, "", Credit: picture.Credit, Page: picture.Page), ct)) got.Add(band.Name);
                }
                catch (LookupUnavailableException) { }
            }
        }
        return got.Distinct().ToList();
    }

    // Neither tour's lettering is on Wikidata, so it's cut from the tour's own poster (Import/logos)
    private static readonly (string Tour, string File)[] TourLogos =
    [
        ("Because What You Want & What You Get Are Two Completely Different Things", "because-what-you-want.webp"),
        ("A Work Of Art", "a-work-of-art.webp"),
    ];

    /// <summary>The first tours' logos, for the ones without. Returns the tours that got one.</summary>
    public static async Task<List<string>> AddLogosAsync(ConcertsDbContext db, EventLogos logos, CancellationToken ct = default)
    {
        var got = new List<string>();
        var tours = await db.Tours.Where(t => t.LogoUpdatedAt == null).ToListAsync(ct);
        foreach (var (name, file) in TourLogos)
        {
            if (tours.FirstOrDefault(t => Names.Same(t.Name, name)) is not { } tour) continue;
            using var stream = typeof(SeedData).Assembly.GetManifestResourceStream($"logos/{file}") ?? throw new InvalidOperationException($"{file} isn't in the build.");
            using var picture = new MemoryStream();
            await stream.CopyToAsync(picture, ct);
            if (await logos.SetOwnAsync(tour, picture.ToArray(), ct)) got.Add(tour.Name);
        }
        return got;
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

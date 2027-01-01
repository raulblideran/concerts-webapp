using System.Threading.Channels;
using Concerts.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SkiaSharp;

namespace Concerts.Api.Services;

/// <summary>
/// Fills in a band's details from TheAudioDB, and its pictures from wherever has the best ones (BandPictureFinder).
/// The pictures are copied into the database, so the site never depends on theirs staying up. What you've typed,
/// added or chosen yourself is kept: only empty fields are filled.
/// </summary>
public class BandMetadataService(ConcertsDbContext db, AudioDbClient audioDb, BandPictureFinder finder, PictureClient pictures, ILogger<BandMetadataService> logger)
{
    /// <summary>Looks the band up and saves. False when a site didn't answer: SyncedAt stays as it was, to try again.</summary>
    public async Task<bool> RefreshAsync(Band b, CancellationToken ct = default)
    {
        var (found, answered) = await AudioDbAsync(b, ct);
        if (found is not null)
        {
            b.AudioDbId ??= found.Id;
            b.MusicBrainzId ??= found.MusicBrainzId;
            b.Country ??= found.Country;
            b.FormedYear ??= found.FormedYear;
            b.Bio ??= found.Bio is { Length: > 8000 } long_ ? long_[..8000] : found.Bio;
            b.Website ??= found.Website;
            if (b.Genres.Count == 0 && found.Genre is not null) b.Genres = [found.Genre];
        }
        var best = await finder.FindAsync(b, found, await NightsAsync(b.Id, ct), ct);
        answered &= best.Complete;
        answered &= await KeepBestAsync(b, BandImageKind.Photo, best.Photo, ct);
        answered &= await KeepBestAsync(b, BandImageKind.Logo, best.Logo, ct);
        answered &= await KeepBestAsync(b, BandImageKind.Art, best.Art, ct);
        if (answered) b.SyncedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return answered;
    }

    /// <summary>Every picture there is to choose from.</summary>
    public async Task<BandPictures> OfferAsync(Band b, CancellationToken ct = default)
    {
        var (found, answered) = await AudioDbAsync(b, ct);
        var all = await finder.FindAsync(b, found, await NightsAsync(b.Id, ct), ct);
        return all with { Complete = all.Complete && answered };
    }

    private async Task<(AudioDbArtist? Found, bool Answered)> AudioDbAsync(Band b, CancellationToken ct)
    {
        try
        {
            return (await audioDb.FindAsync(b.Name, b.AudioDbId, b.MusicBrainzId, ct), true);
        }
        catch (LookupUnavailableException e)
        {
            logger.LogInformation("{Band}: {Message}", b.Name, e.Message);
            return (null, false);
        }
    }

    private async Task<List<Night>> NightsAsync(int bandId, CancellationToken ct) =>
        (await db.Acts.AsNoTracking().Where(a => a.BandId == bandId && a.Concert.Date != null)
            .Select(a => new { a.Day, a.Concert.Date, Venue = a.Concert.Venue == null ? null : a.Concert.Venue.Name }).ToListAsync(ct))
        .Select(x => new Night(x.Day ?? x.Date!.Value, x.Venue)).Distinct().ToList();

    /// <summary>
    /// Keeps a copy of the first picture that will do. A logo has to be see-through, and a photo that's only their logo
    /// on a plain background is used when there's nothing else. False when one couldn't be fetched just now.
    /// </summary>
    private async Task<bool> KeepBestAsync(Band b, BandImageKind kind, List<PictureLink> links, CancellationToken ct)
    {
        var image = await db.BandImages.FirstOrDefaultAsync(i => i.BandId == b.Id && i.Kind == kind, ct);
        if (image is { SourceUrl: null }) return true; // your own picture stays
        var answered = true;
        (PictureLink Link, byte[] Data)? plain = null;
        foreach (var link in links.Where(l => l.Automatic).Take(6))
        {
            var kept = image?.SourceUrl == link.Url; // already copied, so it needn't be again
            byte[]? small;
            try
            {
                small = kept ? image!.Data
                    : await pictures.GetAsync(link.Url, ct) is { } data && !(kind == BandImageKind.Logo && Pictures.IsOpaque(data)) ? Pictures.Shrink(data, kind)
                    : null;
            }
            catch (LookupUnavailableException e)
            {
                logger.LogInformation("{Band}: {Message}", b.Name, e.Message);
                answered = false;
                continue;
            }
            if (small is null) continue;
            if (kind != BandImageKind.Logo && Pictures.IsPlain(small))
            {
                plain ??= (link, small);
                continue;
            }
            if (!kept) Store(b, kind, image, small, link.Url, link);
            return answered;
        }
        if (plain is { } p && image?.SourceUrl != p.Link.Url) Store(b, kind, image, p.Data, p.Link.Url, p.Link);
        return answered;
    }

    /// <summary>One of the pictures offered, chosen: it's yours from then on. False when it can't be fetched or isn't one.</summary>
    public async Task<bool> ChooseAsync(Band b, BandImageKind kind, PictureLink link, CancellationToken ct = default) =>
        await pictures.GetAsync(link.Url, ct) is { } data && await SetOwnAsync(b, kind, data, link, ct);

    /// <summary>Your own picture of a band, instead of the one looked up.</summary>
    public async Task<bool> SetOwnAsync(Band b, BandImageKind kind, byte[] data, PictureLink? from = null, CancellationToken ct = default)
    {
        if (Pictures.Shrink(data, kind) is not { } small) return false;
        Store(b, kind, await db.BandImages.FirstOrDefaultAsync(i => i.BandId == b.Id && i.Kind == kind, ct), small, null, from);
        await db.SaveChangesAsync(ct);
        return true;
    }

    private void Store(Band b, BandImageKind kind, BandImage? image, byte[] webp, string? source, PictureLink? from)
    {
        if (image is null) db.BandImages.Add(image = new BandImage { BandId = b.Id, Band = b, Kind = kind, ContentType = "image/webp", Data = webp });
        (image.ContentType, image.Data, image.SourceUrl, image.Credit, image.CreditUrl) = ("image/webp", webp, source, from?.Credit, from?.Page);
        Stamp(b, kind, DateTime.UtcNow);
    }

    public static void Stamp(Band b, BandImageKind kind, DateTime? at)
    {
        if (kind == BandImageKind.Photo) b.PhotoUpdatedAt = at;
        else if (kind == BandImageKind.Logo) b.LogoUpdatedAt = at;
        else b.ArtUpdatedAt = at;
    }
}

public static class Pictures
{
    /// <summary>
    /// The picture as a WebP no bigger than the site shows it (never enlarged), or null when it isn't one. A logo
    /// also loses the see-through margin around it, so logos line up whatever file they came in.
    /// </summary>
    public static byte[]? Shrink(byte[] data, BandImageKind kind)
    {
        if (Picture.Sniff(data) is null) return null;
        using var original = SKBitmap.Decode(data);
        if (original is null || original.Width < 2 || original.Height < 2) return null;
        using var trimmed = kind == BandImageKind.Logo ? Trim(original) : null;
        var bitmap = trimmed ?? original;
        var (maxW, maxH) = kind switch { BandImageKind.Photo => (1200, 1500), BandImageKind.Logo => (1200, 700), _ => (1920, 1920) };
        var scale = Math.Min(1.0, Math.Min((double)maxW / bitmap.Width, (double)maxH / bitmap.Height));
        using var resized = scale < 1
            ? bitmap.Resize(new SKImageInfo(Math.Max(1, (int)Math.Round(bitmap.Width * scale)), Math.Max(1, (int)Math.Round(bitmap.Height * scale))),
                new SKSamplingOptions(SKCubicResampler.Mitchell))
            : null;
        using var image = SKImage.FromBitmap(resized ?? bitmap);
        using var encoded = image.Encode(SKEncodedImageFormat.Webp, kind switch { BandImageKind.Logo => 90, BandImageKind.Photo => 82, _ => 76 });
        return encoded?.ToArray();
    }

    /// <summary>Whether it's a drawing on a plain background: each of its four edges is one colour all the way along.</summary>
    public static bool IsPlain(byte[] data)
    {
        const int side = 48;
        using var original = SKBitmap.Decode(data);
        using var small = original?.Resize(new SKImageInfo(side, side, SKColorType.Rgba8888, SKAlphaType.Unpremul), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        if (small is null) return false;
        var along = Enumerable.Range(0, side).ToList();
        var edges = new[] { along.Select(i => small.GetPixel(i, 0)), along.Select(i => small.GetPixel(i, side - 1)), along.Select(i => small.GetPixel(0, i)), along.Select(i => small.GetPixel(side - 1, i)) };
        return edges.All(edge =>
        {
            var light = edge.Select(c => (c.Red + c.Green + c.Blue) / 3.0).ToList();
            var mean = light.Average();
            return Math.Sqrt(light.Average(x => (x - mean) * (x - mean))) < 7;
        });
    }

    /// <summary>Whether nothing in it is see-through, so as a logo it would be a box.</summary>
    public static bool IsOpaque(byte[] data)
    {
        using var b = SKBitmap.Decode(data);
        if (b is null) return true;
        for (var y = 0; y < b.Height; y += 4)
            for (var x = 0; x < b.Width; x += 4)
                if (b.GetPixel(x, y).Alpha < 200) return false;
        return true;
    }

    private static SKBitmap? Trim(SKBitmap b)
    {
        int left = b.Width, top = b.Height, right = -1, bottom = -1;
        for (var y = 0; y < b.Height; y++)
            for (var x = 0; x < b.Width; x++)
                if (b.GetPixel(x, y).Alpha > 12)
                    (left, top, right, bottom) = (Math.Min(left, x), Math.Min(top, y), Math.Max(right, x), Math.Max(bottom, y));
        if (right < left || (left == 0 && top == 0 && right == b.Width - 1 && bottom == b.Height - 1)) return null;
        var cropped = new SKBitmap(right - left + 1, bottom - top + 1, b.ColorType, b.AlphaType);
        using var canvas = new SKCanvas(cropped);
        canvas.Clear(SKColors.Transparent);
        canvas.DrawBitmap(b, -left, -top, new SKSamplingOptions(SKFilterMode.Nearest));
        return cropped;
    }
}

/// <summary>Fetches pictures from the picture servers of the sites bands are looked up on, and nowhere else.</summary>
public class PictureClient(HttpClient http)
{
    private const int MaxBytes = 12 * 1024 * 1024;

    public static bool IsKnown(string url, out Uri uri)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out uri!) || uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort) return false;
        var host = uri.Host;
        return Servers.Any(s => IsUnder(host, s));
    }

    // TheAudioDB, Deezer, Apple Music, Wikimedia Commons
    private static readonly string[] Servers = ["theaudiodb.com", "dzcdn.net", "mzstatic.com", "upload.wikimedia.org", "thumb.wikimedia.org"];

    private static bool IsUnder(string host, string domain) =>
        host.Equals(domain, StringComparison.OrdinalIgnoreCase) || host.EndsWith($".{domain}", StringComparison.OrdinalIgnoreCase);

    /// <summary>The picture's bytes; null when it's gone, too big or somewhere else.</summary>
    public async Task<byte[]?> GetAsync(string url, CancellationToken ct)
    {
        if (!IsKnown(url, out var uri)) return null;
        try
        {
            using var resp = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
            if ((int)resp.StatusCode is >= 500 or 429) throw new LookupUnavailableException(uri.Host, $"answered {(int)resp.StatusCode}");
            if (!resp.IsSuccessStatusCode || resp.Content.Headers.ContentLength > MaxBytes) return null;
            return await Bodies.ReadUpToAsync(await resp.Content.ReadAsStreamAsync(ct), MaxBytes, ct);
        }
        catch (Exception e) when (e is HttpRequestException or IOException || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new LookupUnavailableException(uri.Host, e.Message);
        }
    }
}

public static class Bodies
{
    /// <summary>The whole stream, or null once it's over max bytes.</summary>
    public static async Task<byte[]?> ReadUpToAsync(Stream body, int max, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await body.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > max) return null;
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }
}

/// <summary>Wakes BandLookupWorker when a save has added a band, a tour, a festival or a venue with no place.</summary>
public class BandLookupSignal
{
    private readonly Channel<bool> _wake = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    public void Wake() => _wake.Writer.TryWrite(true);
    public async Task WaitAsync(CancellationToken ct) => await _wake.Reader.ReadAsync(ct);
}

/// <summary>
/// Looks up the bands, the logos of tours and festivals, and the places of venues, that haven't been yet: at startup, right
/// after a save adds some, and every hour for the ones whose site wasn't answering.
/// </summary>
public class BandLookupWorker(IServiceScopeFactory scopes, BandLookupSignal signal, IOptions<LookupOptions> options, ILogger<BandLookupWorker> logger) : BackgroundService
{
    private static readonly TimeSpan BetweenBands = TimeSpan.FromSeconds(2.1); // TheAudioDB allows 30 a minute

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        if (!options.Value.Background) return;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await FillAsync(stop);
                using var hour = CancellationTokenSource.CreateLinkedTokenSource(stop);
                hour.CancelAfter(TimeSpan.FromHours(1));
                try { await signal.WaitAsync(hour.Token); }
                catch (OperationCanceledException) when (!stop.IsCancellationRequested) { }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception e)
            {
                logger.LogError(e, "Looking bands up failed");
                await Task.Delay(TimeSpan.FromMinutes(5), stop).ContinueWith(_ => { }, CancellationToken.None);
            }
        }
    }

    private async Task FillAsync(CancellationToken stop)
    {
        using var list = scopes.CreateScope();
        var ids = await list.ServiceProvider.GetRequiredService<ConcertsDbContext>().Bands
            .Where(b => b.SyncedAt == null).OrderBy(b => b.Id).Select(b => b.Id).ToListAsync(stop);
        foreach (var id in ids)
        {
            // a scope each, so one band's trouble doesn't follow the next
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ConcertsDbContext>();
            if (await db.Bands.FirstOrDefaultAsync(b => b.Id == id, stop) is not { } band) continue;
            try { await scope.ServiceProvider.GetRequiredService<BandMetadataService>().RefreshAsync(band, stop); }
            catch (DbUpdateException e) { logger.LogInformation("{Band} changed while it was being looked up ({Message})", band.Name, e.Message); }
            await Task.Delay(BetweenBands, stop);
        }
        using var events = scopes.CreateScope();
        var logos = events.ServiceProvider.GetRequiredService<EventLogos>();
        foreach (var e in await logos.WaitingAsync(stop)) await logos.LookUpAsync(e, stop);
        var places = events.ServiceProvider.GetRequiredService<VenuePlaces>();
        foreach (var v in await places.WaitingAsync(stop)) await places.LookUpAsync(v, stop);
    }
}

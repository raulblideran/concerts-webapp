using System.Threading.Channels;
using Concerts.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SkiaSharp;

namespace Concerts.Api.Services;

/// <summary>
/// Fills in a band's details and pictures: from TheAudioDB, and the photo from Deezer when TheAudioDB has none.
/// The pictures are copied into the database, so the site never depends on theirs staying up. What you've typed
/// or added yourself is kept: only empty fields are filled.
/// </summary>
public class BandMetadataService(ConcertsDbContext db, AudioDbClient audioDb, DeezerClient deezer, PictureClient pictures, ILogger<BandMetadataService> logger)
{
    /// <summary>Looks the band up and saves. False when a site didn't answer: SyncedAt stays as it was, to try again.</summary>
    public async Task<bool> RefreshAsync(Band b, CancellationToken ct = default)
    {
        AudioDbArtist? found = null;
        var answered = true;
        try
        {
            found = await audioDb.FindAsync(b.Name, b.AudioDbId, b.MusicBrainzId, ct);
        }
        catch (LookupUnavailableException e)
        {
            logger.LogInformation("{Band}: {Message}", b.Name, e.Message);
            answered = false;
        }

        if (found is not null)
        {
            b.AudioDbId ??= found.Id;
            b.MusicBrainzId ??= found.MusicBrainzId;
            b.Country ??= found.Country;
            b.FormedYear ??= found.FormedYear;
            b.Bio ??= found.Bio is { Length: > 8000 } long_ ? long_[..8000] : found.Bio;
            b.Website ??= found.Website;
            if (b.Genres.Count == 0 && found.Genre is not null) b.Genres = [found.Genre];
            answered &= await KeepAsync(b, BandImageKind.Photo, found.PhotoUrl, ct);
            answered &= await KeepAsync(b, BandImageKind.Logo, found.LogoUrl, ct);
            answered &= await KeepAsync(b, BandImageKind.Art, found.ArtUrl, ct);
        }
        if (b.PhotoUpdatedAt is null)
        {
            try
            {
                var same = (await deezer.SearchAsync(b.Name, ct)).FirstOrDefault(a => Names.Same(a.Name, b.Name));
                answered &= await KeepAsync(b, BandImageKind.Photo, same?.PictureUrl, ct);
            }
            catch (LookupUnavailableException e)
            {
                logger.LogInformation("{Band}: {Message}", b.Name, e.Message);
                answered = false;
            }
        }
        if (answered) b.SyncedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return answered;
    }

    /// <summary>Keeps a copy of the picture at the link. False when it couldn't be fetched just now.</summary>
    private async Task<bool> KeepAsync(Band b, BandImageKind kind, string? url, CancellationToken ct)
    {
        if (url is null) return true;
        var image = await db.BandImages.FirstOrDefaultAsync(i => i.BandId == b.Id && i.Kind == kind, ct);
        // your own picture stays, and one already copied needn't be again
        if (image is not null && (image.SourceUrl is null || image.SourceUrl == url)) return true;
        byte[]? data;
        try
        {
            data = await pictures.GetAsync(url, ct);
        }
        catch (LookupUnavailableException e)
        {
            logger.LogInformation("{Band}: {Message}", b.Name, e.Message);
            return false;
        }
        if (data is null || Pictures.Shrink(data, kind) is not { } small) return true; // not a picture: nothing to keep
        Store(b, kind, image, small, url);
        return true;
    }

    /// <summary>Your own picture of a band, instead of the one looked up.</summary>
    public async Task<bool> SetOwnAsync(Band b, BandImageKind kind, byte[] data, CancellationToken ct = default)
    {
        if (Pictures.Shrink(data, kind) is not { } small) return false;
        Store(b, kind, await db.BandImages.FirstOrDefaultAsync(i => i.BandId == b.Id && i.Kind == kind, ct), small, null);
        await db.SaveChangesAsync(ct);
        return true;
    }

    private void Store(Band b, BandImageKind kind, BandImage? image, byte[] webp, string? source)
    {
        if (image is null) db.BandImages.Add(new BandImage { BandId = b.Id, Band = b, Kind = kind, ContentType = "image/webp", Data = webp, SourceUrl = source });
        else (image.ContentType, image.Data, image.SourceUrl) = ("image/webp", webp, source);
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
        var (maxW, maxH) = kind switch { BandImageKind.Photo => (800, 1000), BandImageKind.Logo => (800, 400), _ => (1600, 900) };
        var scale = Math.Min(1.0, Math.Min((double)maxW / bitmap.Width, (double)maxH / bitmap.Height));
        using var resized = scale < 1
            ? bitmap.Resize(new SKImageInfo(Math.Max(1, (int)Math.Round(bitmap.Width * scale)), Math.Max(1, (int)Math.Round(bitmap.Height * scale))),
                new SKSamplingOptions(SKCubicResampler.Mitchell))
            : null;
        using var image = SKImage.FromBitmap(resized ?? bitmap);
        using var encoded = image.Encode(SKEncodedImageFormat.Webp, kind == BandImageKind.Logo ? 90 : 82);
        return encoded?.ToArray();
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

/// <summary>Fetches pictures from TheAudioDB's and Deezer's picture servers, and nowhere else.</summary>
public class PictureClient(HttpClient http)
{
    private const int MaxBytes = 12 * 1024 * 1024;

    public static bool IsKnown(string url, out Uri uri) =>
        Uri.TryCreate(url, UriKind.Absolute, out uri!) && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort
        && (IsUnder(uri.Host, "theaudiodb.com") || IsUnder(uri.Host, "dzcdn.net"));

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

/// <summary>Wakes BandLookupWorker when a save has added bands.</summary>
public class BandLookupSignal
{
    private readonly Channel<bool> _wake = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    public void Wake() => _wake.Writer.TryWrite(true);
    public async Task WaitAsync(CancellationToken ct) => await _wake.Reader.ReadAsync(ct);
}

/// <summary>
/// Looks up the bands that haven't been yet: at startup, right after a save adds some, and every hour for the ones
/// whose site wasn't answering.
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
    }
}

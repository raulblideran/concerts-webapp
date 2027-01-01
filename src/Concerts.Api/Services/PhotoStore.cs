using System.Security.Cryptography;
using Concerts.Api.Data;
using Microsoft.Extensions.Options;
using SkiaSharp;

namespace Concerts.Api.Services;

public class PhotoOptions
{
    /// <summary>The folder the photos are kept in. Next to the database on the server, so they share its volume.</summary>
    public string Path { get; set; } = "photos";
}

public enum PhotoSize
{
    /// <summary>As big as it was taken.</summary>
    Full,

    /// <summary>For the viewer.</summary>
    Screen,

    /// <summary>For grids and the offline copy.</summary>
    Small,
}

/// <summary>
/// Your photos' files: each one a WebP in three sizes, the right way up, and with nothing left of what a camera writes
/// into a photo, such as where it was taken.
/// </summary>
public class PhotoStore
{
    public const int MaxBytes = 40 * 1024 * 1024;
    public const int MaxMegapixels = 64;
    private const int MaxWebpSide = 16383; // the format's own limit

    private readonly string _folder;
    private readonly SemaphoreSlim _turn = new(1, 1); // a 64-megapixel photo takes half a gigabyte while it's converted

    public PhotoStore(IOptions<PhotoOptions> options, IHostEnvironment env) => _folder = Path.Combine(env.ContentRootPath, options.Value.Path);

    public record Saved(string Key, int Width, int Height);

    public static string HashOf(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    /// <summary>Converts and keeps a photo. Otherwise says what's wrong with it.</summary>
    public async Task<(Saved? Photo, string? Error)> SaveAsync(byte[] data, CancellationToken ct = default)
    {
        if (Picture.Sniff(data) is null) return (null, "That isn't a JPEG, PNG or WebP photo.");
        await _turn.WaitAsync(ct);
        try
        {
            return await Task.Run(() => Keep(data), ct);
        }
        finally
        {
            _turn.Release();
        }
    }

    private (Saved?, string?) Keep(byte[] data)
    {
        using var source = SKData.CreateCopy(data);
        using var codec = SKCodec.Create(source);
        if (codec is null || codec.Info.Width < 2 || codec.Info.Height < 2) return (null, "That photo can't be read: it may be damaged.");
        if ((long)codec.Info.Width * codec.Info.Height > MaxMegapixels * 1_000_000L) return (null, $"That photo is over {MaxMegapixels} megapixels.");

        // in the photo's own colours (a phone's are wider than sRGB), which the WebP then says it's in
        using var decoded = SKBitmap.Decode(codec, codec.Info.WithColorType(SKImageInfo.PlatformColorType));
        if (decoded is null) return (null, "That photo can't be read: it may be damaged.");
        using var turned = Upright(decoded, codec.EncodedOrigin);
        if (turned != decoded) decoded.Dispose();

        Directory.CreateDirectory(_folder);
        var key = Guid.NewGuid().ToString("N");
        try
        {
            using var full = Fit(turned, MaxWebpSide);
            Write(full, PathOf(key, PhotoSize.Full), 90);
            using var screen = Fit(full, 2560);
            if (screen != full) Write(screen, PathOf(key, PhotoSize.Screen), 86);
            using var small = Fit(screen, 800);
            Write(small, PathOf(key, PhotoSize.Small), 80);
            return (new(key, full.Width, full.Height), null);
        }
        catch
        {
            Delete(key);
            throw;
        }
    }

    public string PathOf(string key, PhotoSize size) => Path.Combine(_folder, $"{key}-{size.ToString().ToLowerInvariant()}.webp");

    /// <summary>The file to show for a size (the full one where the photo was too small to need another), or null when it's gone.</summary>
    public string? Find(string key, PhotoSize size) =>
        new[] { PathOf(key, size), PathOf(key, PhotoSize.Full) }.FirstOrDefault(File.Exists);

    public void Delete(string key)
    {
        foreach (var size in Enum.GetValues<PhotoSize>()) File.Delete(PathOf(key, size)); // no error when it isn't there
    }

    private static void Write(SKBitmap bitmap, string path, int quality)
    {
        using var pixels = bitmap.PeekPixels();
        using var encoded = pixels.Encode(SKEncodedImageFormat.Webp, quality) ?? throw new IOException("The photo couldn't be converted.");
        // under another name until it's whole, so a half-written file is never shown or backed up
        using (var file = File.Create($"{path}.part")) encoded.SaveTo(file);
        File.Move($"{path}.part", path, overwrite: true);
    }

    /// <summary>No longer than max on either side. The same bitmap when it already fits.</summary>
    private static SKBitmap Fit(SKBitmap b, int max)
    {
        var longest = Math.Max(b.Width, b.Height);
        if (longest <= max) return b;
        var (w, h) = (Scaled(b.Width), Scaled(b.Height));
        int Scaled(int side) => Math.Max(1, (int)Math.Round((double)side * max / longest));

        // by halves first: one big step skips pixels, which makes fine detail (strings, a crowd) jagged
        var from = b;
        while (Math.Max(from.Width, from.Height) >= max * 2)
        {
            var half = from.Resize(new SKImageInfo(Math.Max(1, from.Width / 2), Math.Max(1, from.Height / 2), from.ColorType, from.AlphaType, from.ColorSpace), new SKSamplingOptions(SKFilterMode.Linear));
            if (from != b) from.Dispose();
            from = half;
        }
        if (from.Width == w && from.Height == h) return from;
        var result = from.Resize(new SKImageInfo(w, h, from.ColorType, from.AlphaType, from.ColorSpace), new SKSamplingOptions(SKCubicResampler.Mitchell));
        if (from != b) from.Dispose();
        return result;
    }

    /// <summary>A phone saves a photo as the sensor lies, and a note of which way up it goes.</summary>
    private static SKBitmap Upright(SKBitmap b, SKEncodedOrigin origin)
    {
        if (origin is SKEncodedOrigin.TopLeft) return b;
        var sideways = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var (w, h) = sideways ? (b.Height, b.Width) : (b.Width, b.Height);
        var turn = origin switch
        {
            SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
            SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightTop => new SKMatrix(0, -1, w, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, w, -1, 0, h, 0, 0, 1),
            SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, h, 0, 0, 1),
            _ => SKMatrix.Identity,
        };
        var result = new SKBitmap(new SKImageInfo(w, h, b.ColorType, b.AlphaType, b.ColorSpace));
        using var canvas = new SKCanvas(result);
        canvas.SetMatrix(turn);
        canvas.DrawBitmap(b, 0, 0, new SKSamplingOptions(SKFilterMode.Nearest));
        return result;
    }
}

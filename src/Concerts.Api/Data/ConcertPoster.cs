namespace Concerts.Api.Data;

/// <summary>
/// Your own picture for a concert (its poster, or a photo of the ticket), shown instead of the headliner's photo.
/// A table of its own, so listing concerts never loads the pictures, and in the database so the backups have them.
/// </summary>
public class ConcertPoster
{
    public int ConcertId { get; set; }
    public Concert Concert { get; set; } = null!;
    public required string ContentType { get; set; }
    public required byte[] Data { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public static class Picture
{
    /// <summary>The picture formats the site keeps: what the bytes say, not what the request claims. Null otherwise.</summary>
    public static string? Sniff(ReadOnlySpan<byte> b) =>
        b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF ? "image/jpeg"
        : b.Length >= 8 && b[..8].SequenceEqual((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]) ? "image/png"
        : b.Length >= 12 && b[..4].SequenceEqual("RIFF"u8) && b[8..12].SequenceEqual("WEBP"u8) ? "image/webp"
        : null;
}

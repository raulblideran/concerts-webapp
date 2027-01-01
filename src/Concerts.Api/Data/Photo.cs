namespace Concerts.Api.Data;

/// <summary>
/// One of your own photos from a concert. Only its details are here: the pictures are files (PhotoStore), since the
/// nightly backup keeps 30 whole copies of the database.
/// </summary>
public class Photo : ITimestamped
{
    public int Id { get; set; }
    public int ConcertId { get; set; }
    public Concert Concert { get; set; } = null!;

    /// <summary>Whose set it's from, at a festival. Null until you say, or once that band is off the line-up.</summary>
    public int? ActId { get; set; }
    public Act? Act { get; set; }

    /// <summary>What its files are called (PhotoStore.PathOf). Never changes, so its links can be cached for good.</summary>
    public required string Key { get; set; }

    /// <summary>SHA-256 of the file as it was sent, so the same photo isn't added twice.</summary>
    public required string Hash { get; set; }

    /// <summary>By the camera's own clock, so local time where it was. Null when the photo doesn't say.</summary>
    public DateTime? TakenAt { get; set; }

    // of the full-size picture, the right way up
    public int Width { get; set; }
    public int Height { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

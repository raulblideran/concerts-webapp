namespace Concerts.Api.Data;

/// <summary>
/// A band or artist. It's on the site because a concert has it (ConcertWriter finds or creates it, and removes it when
/// no concert is left) or because you added it by itself (<see cref="Kept"/>). Its details are looked up (BandMetadataService) and can be edited.
/// </summary>
public class Band : ITimestamped
{
    public int Id { get; set; }
    public required string Name { get; set; }

    public List<string> Genres { get; set; } = [];
    public string? Country { get; set; }
    public int? FormedYear { get; set; }
    public string? Bio { get; set; }
    public string? Website { get; set; }

    public string? AudioDbId { get; set; }
    public string? MusicBrainzId { get; set; }

    // When each picture (BandImage) was last changed; null without one. They version the pictures' links.
    public DateTime? PhotoUpdatedAt { get; set; }
    public DateTime? LogoUpdatedAt { get; set; }
    public DateTime? ArtUpdatedAt { get; set; }

    /// <summary>When it was last looked up; null means not yet (or nobody answered), so it's tried again.</summary>
    public DateTime? SyncedAt { get; set; }

    /// <summary>Added by itself, or marked Want to see: it stays with no concert, until it's removed by hand.</summary>
    public bool Kept { get; set; }

    /// <summary>On the Want to see list. Adding a concert of theirs that's still to come takes it off again.</summary>
    public bool WantToSee { get; set; }

    public List<Act> Acts { get; set; } = [];

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public enum BandImageKind
{
    /// <summary>A square-ish picture of them: covers, lists.</summary>
    Photo,

    /// <summary>Their name as they draw it, see-through.</summary>
    Logo,

    /// <summary>Wide artwork, behind the stage.</summary>
    Art,
}

/// <summary>
/// Our own copy of a band's picture, shrunk to the size the site shows. A table of its own, so listing bands never
/// loads the pictures, and in the database so the backups have them.
/// </summary>
public class BandImage
{
    public int BandId { get; set; }
    public Band Band { get; set; } = null!;
    public BandImageKind Kind { get; set; }
    public required string ContentType { get; set; }
    public required byte[] Data { get; set; }

    /// <summary>Where it came from, or null for one you added or chose, which a lookup then never replaces.</summary>
    public string? SourceUrl { get; set; }

    /// <summary>The photographer and licence, when the licence asks for them, and the picture's own page.</summary>
    public string? Credit { get; set; }
    public string? CreditUrl { get; set; }
}

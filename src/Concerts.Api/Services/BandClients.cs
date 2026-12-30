using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Concerts.Api.Services;

/// <summary>What TheAudioDB knows about a band. Links to pictures are its own; BandMetadataService keeps copies.</summary>
public record AudioDbArtist(
    string Id, string Name, string? Genre, string? Country, int? FormedYear, string? Bio, string? Website,
    string? MusicBrainzId, List<string> Photos, List<string> Logos, List<string> Arts)
{
    // the first photo and logo are the ones their page leads with; the last wide picture is the newest shoot
    public string? PhotoUrl => Photos.FirstOrDefault();
    public string? LogoUrl => Logos.FirstOrDefault();
    public string? ArtUrl => Arts.LastOrDefault();
}

/// <summary>theaudiodb.com: a band's genre, home, biography, logo and pictures.</summary>
public class AudioDbClient(HttpClient http, IOptions<LookupOptions> options)
{
    private const string Site = "TheAudioDB";

    /// <summary>By its ids when they're known, else by its exact name. Null when TheAudioDB doesn't have it.</summary>
    public async Task<AudioDbArtist?> FindAsync(string name, string? audioDbId, string? musicBrainzId, CancellationToken ct = default)
    {
        if (audioDbId is not null) return await GetAsync($"artist.php?i={Uri.EscapeDataString(audioDbId)}", null, ct);
        if (musicBrainzId is not null && await GetAsync($"artist-mb.php?i={Uri.EscapeDataString(musicBrainzId)}", null, ct) is { } byId) return byId;
        var found = await GetAsync($"search.php?s={Uri.EscapeDataString(name)}", name, ct);
        // a band of the same name that isn't this one
        return found?.MusicBrainzId is { } theirs && musicBrainzId is not null && theirs != musicBrainzId ? null : found;
    }

    private async Task<AudioDbArtist?> GetAsync(string query, string? name, CancellationToken ct)
    {
        using var doc = await http.GetJsonAsync(Site, $"api/v1/json/{Uri.EscapeDataString(options.Value.AudioDbKey)}/{query}", ct);
        if (doc is null) return null;
        return doc.RootElement.List("artists").Select(Parse)
            .FirstOrDefault(a => a is not null && (name is null || Names.Same(a.Name, name)));
    }

    private static AudioDbArtist? Parse(JsonElement a)
    {
        if (a.Text("idArtist") is not { } id || a.Text("strArtist") is not { } name) return null;
        var formed = int.TryParse(a.Text("intFormedYear"), NumberStyles.None, CultureInfo.InvariantCulture, out var y) && y > 1900 ? y : (int?)null;
        var website = a.Text("strWebsite");
        if (website is not null && !website.Contains("://")) website = $"https://{website}";
        var home = a.Text("strCountry");
        return new(
            id, name, a.Text("strGenre"),
            home is null ? null : string.Join(", ", home.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)),
            formed,
            a.Text("strBiographyEN") ?? a.Text("strBiography"),
            Contracts.Links.Error(website, "") is null ? website : null,
            Guid.TryParse(a.Text("strMusicBrainzID"), out var mbid) ? mbid.ToString() : null,
            Links(a, "strArtistThumb"),
            Links(a, "strArtistLogo", "strArtistClearart"),
            Links(a, "strArtistWideThumb", "strArtistFanart", "strArtistFanart2", "strArtistFanart3", "strArtistFanart4"));
    }

    private static List<string> Links(JsonElement a, params string[] fields) => fields.Select(f => a.Text(f)).OfType<string>().Distinct().ToList();
}

/// <summary>A band Deezer has, for the form's suggestions.</summary>
public record DeezerArtist(string Name, string? PictureUrl, string? ThumbUrl, int Fans);

/// <summary>deezer.com: names as you type, and a photo of bands too new or small for TheAudioDB.</summary>
public class DeezerClient(HttpClient http)
{
    public async Task<List<DeezerArtist>> SearchAsync(string query, CancellationToken ct = default)
    {
        using var doc = await http.GetJsonAsync("Deezer", $"search/artist?q={Uri.EscapeDataString(query)}&limit=8", ct);
        if (doc is null) return [];
        // Deezer answers 200 even when it's refusing
        if (doc.RootElement.Get("error") is { } error) throw new LookupUnavailableException("Deezer", error.Text("message") ?? "refused");
        return doc.RootElement.List("data")
            .Where(a => a.Text("name") is not null)
            .Select(a => new DeezerArtist(a.Text("name")!, Picture(a, "picture_xl"), Picture(a, "picture_medium"),
                a.Get("nb_fan") is { ValueKind: JsonValueKind.Number } n && n.TryGetInt32(out var fans) ? fans : 0))
            .ToList();
    }

    // a band with no picture gets a grey silhouette, whose link has no id in it
    private static string? Picture(JsonElement a, string size) =>
        a.Text(size) is { } url && !url.Contains("/artist//") ? url : null;
}

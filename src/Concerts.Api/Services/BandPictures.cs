using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Concerts.Api.Data;
using Microsoft.Extensions.Options;

namespace Concerts.Api.Services;

/// <summary>
/// A picture of a band on another site. Automatic ones may be used without asking; the rest are only offered under
/// "Choose pictures". Credit and Page are for the ones whose licence asks for the photographer's name.
/// </summary>
public record PictureLink(string Url, string Site, string? Small = null, DateOnly? Taken = null, string? Credit = null, string? Page = null, bool Automatic = true);

/// <summary>The pictures of a band there are to choose from, best first. Not Complete when a site didn't answer.</summary>
public record BandPictures(List<PictureLink> Photo, List<PictureLink> Logo, List<PictureLink> Art, bool Complete);

/// <summary>A concert of theirs you were at: its date, and the venue's name.</summary>
public record Night(DateOnly Date, string? Venue);

/// <summary>
/// Finds a band's pictures. Photo: Apple Music, Deezer, TheAudioDB. Logo: Apple Music, Wikimedia, TheAudioDB. Wide
/// picture: Wikimedia Commons from a night you were there, Apple Music, then Commons' newest, then TheAudioDB.
/// Wikidata ties a MusicBrainz id to the band's own page on each, so another band of the same name isn't used.
/// </summary>
public class BandPictureFinder(AppleMusicClient apple, WikimediaClient wikimedia, DeezerClient deezer, ILogger<BandPictureFinder> logger)
{
    private const int MostOffered = 24;

    public async Task<BandPictures> FindAsync(Band b, AudioDbArtist? audioDb, IReadOnlyList<Night> nights, CancellationToken ct = default)
    {
        var complete = true;
        async Task<T?> Ask<T>(Func<Task<T?>> question) where T : class
        {
            try { return await question(); }
            catch (LookupUnavailableException e)
            {
                logger.LogInformation("{Band}: {Message}", b.Name, e.Message);
                complete = false;
                return null;
            }
        }

        var ids = b.MusicBrainzId is { } mbid ? await Ask(() => wikimedia.FindAsync(mbid, ct)) : null;
        var asked = (
            Apple: Ask(() => apple.FindAsync(b.Name, ids?.AppleId, ct)),
            Deezer: Ask(() => deezer.FindAsync(b.Name, ids?.DeezerId, ct)),
            Live: Ask(async () => ids?.Category is { } category ? await wikimedia.LivePhotosAsync(b.Name, category, nights, ct) : null),
            Logo: Ask(async () => ids?.LogoFile is { } file ? await wikimedia.LogoAsync(file, ct) : null));
        var (official, other, live, drawn) = (await asked.Apple, await asked.Deezer, await asked.Live ?? [], await asked.Logo);

        static List<PictureLink> Offer(params IEnumerable<PictureLink?>[] lists) =>
            lists.SelectMany(l => l).OfType<PictureLink>().Where(l => PictureClient.IsKnown(l.Url, out _)).DistinctBy(l => l.Url).Take(MostOffered).ToList();
        static IEnumerable<PictureLink> Audio(IEnumerable<string>? links) => (links ?? []).Select(l => new PictureLink(l, "TheAudioDB", $"{l}/small"));

        var wide = live.Where(p => p.Wide).ToList();
        return new(
            Offer([official?.Photo, other?.PictureUrl is { } d ? new(d, "Deezer", other.ThumbUrl) : null], Audio(audioDb?.Photos), live.Where(p => !p.Wide).Select(p => p.Link with { Automatic = false })),
            Offer([official?.Logo, drawn], Audio(audioDb?.Logos)),
            Offer(wide.Where(p => p.FromNight).Select(p => p.Link), [official?.Wide], wide.Where(p => !p.FromNight).Select(p => p.Link), Audio(audioDb?.Arts.AsEnumerable().Reverse())),
            complete);
    }
}

/// <summary>A band's own pictures on Apple Music.</summary>
public record AppleArtist(PictureLink? Photo, PictureLink? Wide, PictureLink? Logo);

/// <summary>
/// music.apple.com: the pictures a band gave Apple, which are large and kept up to date. The search is Apple's open
/// one; the pictures are read from the band's public page, so if Apple changes it the other sites take over.
/// </summary>
public partial class AppleMusicClient(HttpClient http)
{
    private const string Site = "Apple Music";
    private const int MaxPageBytes = 8 * 1024 * 1024;

    /// <summary>By its Apple id when that's known, else the first of exactly that name with a photo.</summary>
    public async Task<AppleArtist?> FindAsync(string name, string? id, CancellationToken ct = default)
    {
        if (id is not null) return await PageAsync(id, ct);
        using var doc = await http.GetJsonAsync(Site, $"https://itunes.apple.com/search?entity=musicArtist&country=GB&limit=10&term={Uri.EscapeDataString(name)}", ct);
        if (doc is null) return null;
        foreach (var a in doc.RootElement.List("results").Where(a => a.Text("artistName") is { } n && Names.Same(n, name)).Take(3))
            if (a.Text("artistId") is { } found && await PageAsync(found, ct) is { Photo: not null } artist) return artist;
        return null;
    }

    [GeneratedRegex("""<script[^>]+id="serialized-server-data"[^>]*>(.*?)</script>""", RegexOptions.Singleline)]
    private static partial Regex PageData();

    private async Task<AppleArtist?> PageAsync(string id, CancellationToken ct)
    {
        if (!id.All(char.IsAsciiDigit)) return null;
        if (await http.GetTextAsync(Site, $"https://music.apple.com/gb/artist/{id}", MaxPageBytes, ct) is not { } html) return null;
        if (PageData().Match(html) is not { Success: true } data) return null;
        try
        {
            using var doc = JsonDocument.Parse(data.Groups[1].Value);
            var header = doc.RootElement.List("data").Take(1).SelectMany(d => d.Get("data")?.List("sections") ?? []).Take(1).SelectMany(s => s.List("items")).FirstOrDefault();
            return new(Picture(header, "artwork", 1600), Picture(header, "wideArtwork", 1920), Picture(header, "artistLogo", 1400, "png"));
        }
        catch (JsonException)
        {
            return null; // the page has changed
        }
    }

    // "https://…mzstatic.com/image/thumb/…/{w}x{h}{c}.{f}": the size, crop and format are ours to fill in
    private static PictureLink? Picture(JsonElement header, string field, int max, string format = "jpg")
    {
        if (header.Get(field)?.Get("dictionary") is not { } art || art.Text("url") is not { } url) return null;
        if (url.Contains("/thumb/Music")) return null; // an album's cover, standing in for a photo
        if (!int.TryParse(art.Text("width"), out var w) || !int.TryParse(art.Text("height"), out var h) || w < 1 || h < 1) return null;
        string Sized(int most)
        {
            var scale = Math.Min(1.0, (double)most / Math.Max(w, h));
            return url.Replace("{w}", $"{(int)(w * scale)}").Replace("{h}", $"{(int)(h * scale)}").Replace("{c}", "bb").Replace("{f}", format);
        }
        return new(Sized(max), Site, Sized(400));
    }
}

/// <summary>A band's ids and files elsewhere, from its Wikidata page.</summary>
public record WikidataBand(string? AppleId, string? DeezerId, string? Category, string? LogoFile);

public record LivePhoto(PictureLink Link, bool Wide, bool FromNight);

/// <summary>Wikidata, for which band is which, and Wikimedia Commons, for photos people took at concerts.</summary>
public partial class WikimediaClient(HttpClient http, IOptions<LookupOptions> options)
{
    private static readonly Pace Pace = new(TimeSpan.FromMilliseconds(700));
    private static readonly TimeSpan BeforeAskingAgain = TimeSpan.FromSeconds(4);
    private const string Site = "Wikimedia Commons";
    private const string Commons = "https://commons.wikimedia.org/w/api.php?format=json&action=query";
    private const string ImageInfo = "&prop=imageinfo&iiprop=url%7Csize%7Cmime%7Cextmetadata&iiextmetadatafilter=DateTimeOriginal%7CLicenseShortName%7CArtist";
    private const int Width = 1920;

    // one of the widths Commons keeps ready
    private const int SmallWidth = 500;

    /// <summary>A photo this many years old or less can be used without asking.</summary>
    private const int Recent = 3;

    public async Task<WikidataBand?> FindAsync(string musicBrainzId, CancellationToken ct = default)
    {
        using var search = await AskAsync("Wikidata", $"https://www.wikidata.org/w/api.php?format=json&action=query&list=search&srlimit=1&srsearch={Uri.EscapeDataString($"haswbstatement:P434={musicBrainzId}")}", ct);
        if (search?.RootElement.Get("query")?.List("search").FirstOrDefault().Text("title") is not { } id) return null;
        using var doc = await AskAsync("Wikidata", $"https://www.wikidata.org/wiki/Special:EntityData/{Uri.EscapeDataString(id)}.json", ct);
        if (doc?.RootElement.Get("entities")?.Get(id)?.Get("claims") is not { } claims) return null;
        string? Value(string property) => Values(claims, property).Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
        return new(Value("P2850"), Value("P2722"), Value("P373"), Value("P154"));
    }

    /// <summary>Their logo, when it's a drawing, which is sharp at any size.</summary>
    public async Task<PictureLink?> LogoAsync(string file, CancellationToken ct = default)
    {
        if (!file.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)) return null;
        using var doc = await AskAsync(Site, $"{Commons}&titles={Uri.EscapeDataString($"File:{file}")}&iiurlwidth=1280{ImageInfo}", ct);
        return Files(doc).Select(f => f.Link).FirstOrDefault();
    }

    // Wikidata's "concert tour" and "music festival": its "The Eras Tour" is also a film, and "Hellfest" too
    private const string ConcertTour = "Q1573906", MusicFestival = "Q868557";

    public async Task<PictureLink?> FestivalLogoAsync(string name, CancellationToken ct = default) =>
        (await EventsAsync(name, MusicFestival, ct)).Select(e => e.LogoFile).FirstOrDefault() is { } file ? await FreeLogoAsync(file, ct) : null;

    /// <summary>A tour's logo, when Wikidata says it was this band's: tours share names.</summary>
    public async Task<PictureLink?> TourLogoAsync(string name, Band? headliner, CancellationToken ct = default)
    {
        if (headliner is null) return null;
        foreach (var (file, performer) in await EventsAsync(name, ConcertTour, ct))
        {
            if (performer is null) continue;
            using var doc = await AskAsync("Wikidata", $"https://www.wikidata.org/w/api.php?format=json&action=wbgetentities&props=claims%7Clabels&languages=en&ids={performer}", ct);
            var who = doc?.RootElement.Get("entities")?.Get(performer);
            var mbid = who?.Get("claims") is { } claims ? Values(claims, "P434").Select(v => v.GetString()).FirstOrDefault() : null;
            var theirs = mbid is not null && headliner.MusicBrainzId is { } known ? mbid == known
                : who?.Get("labels")?.Get("en")?.Text("value") is { } label && Names.Same(label, headliner.Name);
            if (theirs) return await FreeLogoAsync(file, ct);
        }
        return null;
    }

    /// <summary>The tours or festivals of that name that have a logo: its file, and who a tour was by.</summary>
    private async Task<List<(string LogoFile, string? Performer)>> EventsAsync(string name, string type, CancellationToken ct)
    {
        using var search = await AskAsync("Wikidata", $"https://www.wikidata.org/w/api.php?format=json&action=wbsearchentities&type=item&language=en&uselang=en&limit=10&search={Uri.EscapeDataString(name)}", ct);
        var ids = (search?.RootElement.List("search") ?? []).Where(r => (r.Get("match")?.Text("text") ?? r.Text("label")) is { } found && EventKey(found) == EventKey(name))
            .Select(r => r.Text("id")).OfType<string>().ToList();
        if (ids.Count == 0) return [];
        using var doc = await AskAsync("Wikidata", $"https://www.wikidata.org/w/api.php?format=json&action=wbgetentities&props=claims&ids={string.Join("%7C", ids)}", ct);
        var events = new List<(string, string?)>();
        foreach (var id in ids)
            if (doc?.RootElement.Get("entities")?.Get(id)?.Get("claims") is { } claims && Values(claims, "P31").Any(v => v.Text("id") == type)
                && Values(claims, "P154").Select(v => v.GetString()).FirstOrDefault() is { } file)
                events.Add((file, Values(claims, "P175").Select(v => v.Text("id")).FirstOrDefault()));
        return events;
    }

    /// <summary>"From Zero", "From Zero Tour" and "From Zero World Tour 2024-25" are one tour.</summary>
    private static string EventKey(string name) => TourWords().Replace(Names.Key(name), "") is { Length: > 0 } key ? key : Names.Key(name);

    [GeneratedRegex(@"( (world )?tour)?( (19|20)\d\d( \d{2,4})?)?$")]
    private static partial Regex TourWords();

    // a claim's values, the preferred one first
    private static IEnumerable<JsonElement> Values(JsonElement claims, string property) => claims.List(property)
        .OrderBy(c => c.Text("rank") switch { "preferred" => 0, "normal" => 1, _ => 2 })
        .Select(c => c.Get("mainsnak")?.Get("datavalue")?.Get("value")).OfType<JsonElement>();

    // only one that's nobody's: there's no place on a ticket for a credit
    private async Task<PictureLink?> FreeLogoAsync(string file, CancellationToken ct)
    {
        using var doc = await AskAsync(Site, $"{Commons}&titles={Uri.EscapeDataString($"File:{file}")}&iiurlwidth=1280{ImageInfo}", ct);
        return Files(doc).Where(f => f.Free).Select(f => f.Link).FirstOrDefault();
    }

    /// <summary>
    /// Photos from the band's category: the nights you were there first, then the newest. The category also has
    /// buildings, records and their aeroplane, so a photo has to have the band's name in its own.
    /// </summary>
    public async Task<List<LivePhoto>> LivePhotosAsync(string band, string category, IReadOnlyList<Night> nights, CancellationToken ct = default)
    {
        async Task<List<CommonsFile>> SearchAsync(string words)
        {
            var q = $"deepcat:\"{category.Replace("\"", "")}\" {words}filetype:bitmap filew:>1800";
            using var doc = await AskAsync(Site, $"{Commons}&generator=search&gsrnamespace=6&gsrlimit=50&gsrsort=create_timestamp_desc&gsrsearch={Uri.EscapeDataString(q)}&iiurlwidth={Width}{ImageInfo}", ct);
            var name = $" {Names.Key(band)} ";
            return Files(doc).Where(f => f.IsPhoto && $" {Names.Key(f.Title)} ".Contains(name)).ToList();
        }

        var newest = await SearchAsync("");
        var there = new List<CommonsFile>();
        foreach (var night in nights.OrderByDescending(n => n.Date).Take(3))
        {
            // the venue's own words find it whatever the photos are called; the date then says which night it was
            var venue = night.Venue is { } v ? await SearchAsync($"\"{v.Replace("\"", "")}\" ") : [];
            there.AddRange(venue.Concat(newest).Where(f => f.Link.Taken == night.Date));
        }
        var since = DateOnly.FromDateTime(DateTime.UtcNow).AddYears(-Recent);
        return there.DistinctBy(f => f.Link.Url).Take(12).Select(f => new LivePhoto(f.Link, f.Wide, true))
            .Concat(newest.OrderByDescending(f => f.Link.Taken).Select(f => new LivePhoto(f.Link with { Automatic = f.Link.Taken >= since }, f.Wide, false)))
            .DistinctBy(p => p.Link.Url).ToList();
    }

    private sealed record CommonsFile(string Title, bool IsPhoto, bool Wide, bool Free, PictureLink Link);

    private static List<CommonsFile> Files(JsonDocument? doc)
    {
        if (doc?.RootElement.Get("query")?.Get("pages") is not { ValueKind: JsonValueKind.Object } pages) return [];
        var files = new List<(int Index, CommonsFile File)>();
        foreach (var page in pages.EnumerateObject().Select(p => p.Value))
        {
            var info = page.List("imageinfo").FirstOrDefault();
            if (page.Text("title") is not { } title || info.Text("thumburl")?.Split('?')[0] is not { } url) continue; // without where-from tags
            int.TryParse(info.Text("width"), out var w);
            int.TryParse(info.Text("height"), out var h);
            string? Meta(string field) => info.Get("extmetadata")?.Get(field)?.Text("value") is { } html ? Plain(html) : null;
            var taken = IsoDate().Match(info.Get("extmetadata")?.Get("DateTimeOriginal")?.Text("value") ?? "") is { Success: true } m
                && DateOnly.TryParseExact(m.Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : (DateOnly?)null;
            var credit = string.Join(", ", new[] { Meta("Artist"), Meta("LicenseShortName") }.Where(x => !string.IsNullOrEmpty(x)));
            files.Add((int.TryParse(page.Text("index"), out var i) ? i : 0, new(title, info.Text("mime") == "image/jpeg", w > h * 1.25 && w < h * 2.6,
                Meta("LicenseShortName") is { } licence && (licence.StartsWith("Public domain", StringComparison.OrdinalIgnoreCase) || licence.StartsWith("CC0")),
                new(url, Site, SizeInUrl().Replace(url, $"/{SmallWidth}px-"), taken, credit.Length == 0 ? null : credit.Length > 200 ? credit[..200] : credit, info.Text("descriptionurl")))));
        }
        return files.OrderBy(f => f.Index).Select(f => f.File).ToList();
    }

    [GeneratedRegex(@"\d{4}-\d\d-\d\d")]
    private static partial Regex IsoDate();

    [GeneratedRegex(@"/\d+px-")]
    private static partial Regex SizeInUrl();

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex Tag();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    private static string Plain(string html) => Spaces().Replace(WebUtility.HtmlDecode(Tag().Replace(html, "")), " ").Trim();

    // They turn away quick askers, and are often too busy to search for a moment: so one at a time, and twice.
    private async Task<JsonDocument?> AskAsync(string site, string url, CancellationToken ct)
    {
        var paced = options.Value.Paced;
        try
        {
            return await Pace.RunAsync(() => OnceAsync(site, url, ct), paced, ct);
        }
        catch (LookupUnavailableException) when (paced)
        {
            await Task.Delay(BeforeAskingAgain, ct);
            return await Pace.RunAsync(() => OnceAsync(site, url, ct), paced, ct);
        }
    }

    // both answer 200 even when they're refusing
    private async Task<JsonDocument?> OnceAsync(string site, string url, CancellationToken ct)
    {
        var doc = await http.GetJsonAsync(site, url, ct);
        if (doc?.RootElement.Get("error") is not { } error) return doc;
        var message = error.Text("info") ?? "refused";
        doc.Dispose();
        throw new LookupUnavailableException(site, message);
    }
}

using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Caching.Memory;

namespace Concerts.Api.Services;

/// <summary>A show that's still to come: what the form is filled in with. LineUp starts with the headliner.</summary>
public record ComingShow(
    string? Url, List<string> LineUp, DateOnly Date, DateOnly? EndDate,
    string? Venue, string? Street, string? City, string? Region, string? Postcode, string? Country, string? CountryCode,
    string? Tour, string? Festival);

/// <summary>
/// Reads a show out of the page an editor pasted the link of: a ticket site's or a venue's. Most write their events
/// into the page for search engines (schema.org, as JSON-LD), which is what's read. A page names its events for selling
/// tickets ("Slipknot: (sic)est Stadium Tour"), so the band and the tour are read out of the name. Only the public
/// internet is reachable (CoverFetcher.ConnectPublicOnly).
/// </summary>
public partial class EventPages(HttpClient http, IMemoryCache cache)
{
    private const int MaxBytes = 5 * 1024 * 1024;

    public static bool IsLink(string typed) => Uri.TryCreate(typed, UriKind.Absolute, out var u) && u.Scheme is "http" or "https";

    /// <summary>
    /// The shows on the page, the next one first. Empty when the page has none; null when the site wouldn't open it for
    /// us (ticket sites often don't) or the link isn't one that may be opened.
    /// </summary>
    public async Task<List<ComingShow>?> ReadAsync(string link, DateOnly today, CancellationToken ct = default)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || !uri.IsDefaultPort) return null;
        if (IPAddress.TryParse(uri.IdnHost, out var literal) && !CoverFetcher.IsPublic(literal)) return null;
        var key = $"event-page:{uri.AbsoluteUri}";
        if (cache.TryGetValue(key, out List<ComingShow>? known)) return known;
        try
        {
            using var resp = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!resp.IsSuccessStatusCode) return null;
            if (await Bodies.ReadUpToAsync(await resp.Content.ReadAsStreamAsync(ct), MaxBytes, ct) is not { } page) return null;
            var html = System.Text.Encoding.UTF8.GetString(page);
            var shows = Read(html, today);
            if (shows.Count == 0 && FromTitle(html) is { } one) shows.Add(one);
            cache.Set(key, shows, TimeSpan.FromMinutes(10));
            return shows;
        }
        catch (Exception e) when (e is HttpRequestException or IOException || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return null;
        }
    }

    public static List<ComingShow> Read(string html, DateOnly today)
    {
        var shows = Data().Matches(html).SelectMany(m => Events(m.Groups[1].Value)).Select(Parse).OfType<ComingShow>()
            .GroupBy(s => (s.Date, Names.Key(s.LineUp[0]), Names.Key(s.Venue ?? s.City ?? "")))
            .Select(g => g.MaxBy(s => s.LineUp.Count)!) // the same show twice: the one that says most about it
            .OrderBy(s => s.Date).ToList();
        // a page about an old show still tells us about it; otherwise only what's to come is of use here
        return shows.Any(s => (s.EndDate ?? s.Date) >= today) ? shows.Where(s => (s.EndDate ?? s.Date) >= today).ToList() : shows;
    }

    /// <summary>
    /// The show a page is about when it has no event data, out of the title and the line it gives search engines: "Buy
    /// tickets for Slipknot: (sic)est Stadium Tour at Wembley Stadium on Sat, 03 Jul 2027". Null when they don't say
    /// who, where and when.
    /// </summary>
    public static ComingShow? FromTitle(string html)
    {
        var lines = Meta().Matches(html).Where(m => About().IsMatch(m.Value)).Select(m => Content().Match(m.Value)).Where(m => m.Success).Select(m => m.Groups[2].Value)
            .Concat(Title().Matches(html).Select(m => m.Groups[1].Value))
            .Select(x => WebUtility.HtmlDecode(x).Trim()).Where(x => x.Length is > 0 and < 1000).Distinct().ToList();
        if (lines.Select(x => AtOn().Match(x)).FirstOrDefault(m => m.Success) is not { } said || LongDay(said) is not { } date) return null;
        var name = said.Groups["name"].Value.Trim();
        var inTitle = lines.Select(x => CityOn().Match(x)).FirstOrDefault(m => m.Success && Names.Same(m.Groups["name"].Value, name) && LongDay(m) == date);
        var city = said.Groups["city"] is { Success: true } c ? c.Value.Trim() : inTitle?.Groups["city"].Value.Trim();

        // the line-up, when the page has it among its own data
        var data = html.Replace("\\\"", "\"").Replace(@"\\", @"\");
        var billed = Billed().Matches(data).Select(m => (Name: Unescaped(m.Groups[1].Value), Top: m.Groups[2].Value.StartsWith("head", StringComparison.Ordinal))).ToList();
        var bands = billed.Any(b => b.Top) ? billed.OrderByDescending(b => b.Top).Select(b => b.Name).OfType<string>().DistinctBy(Names.Key).ToList() : BandsIn(name);
        var festival = Fest().IsMatch(name) ? Parts(name).FirstOrDefault(p => Fest().IsMatch(p)) ?? name : null;
        return new(null, bands.Take(40).ToList(), date, null, said.Groups["venue"].Value.Trim(), null, city, null, null, null, null,
            festival is null ? TourIn(name, bands) : null, festival is null ? null : WithoutYear(festival));
    }

    private static DateOnly? LongDay(Match m) =>
        DateOnly.TryParseExact($"{int.Parse(m.Groups["d"].Value, CultureInfo.InvariantCulture)} {m.Groups["m"].Value[..3]} {m.Groups["y"].Value}", "d MMM yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;

    private static string? Unescaped(string json)
    {
        try { return Clean(JsonSerializer.Deserialize<string>($"\"{json}\"")); }
        catch (JsonException) { return Clean(json); }
    }

    private static List<JsonElement> Events(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json.Trim(), new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            var found = new List<JsonElement>();
            Walk(doc.RootElement.Clone(), found, 0);
            return found;
        }
        catch (JsonException)
        {
            return []; // some sites' isn't valid, and the page may have another
        }
    }

    // an event can be on its own, in a list, in a @graph, or inside the page's or the band's own entry
    private static void Walk(JsonElement e, List<JsonElement> found, int depth)
    {
        if (depth > 8 || found.Count >= 200) return;
        if (e.ValueKind == JsonValueKind.Array)
            foreach (var x in e.EnumerateArray()) Walk(x, found, depth + 1);
        else if (e.ValueKind == JsonValueKind.Object)
        {
            if (Types(e).Any(t => t.EndsWith("Event", StringComparison.Ordinal) || t == "Festival")) found.Add(e);
            else foreach (var p in e.EnumerateObject()) Walk(p.Value, found, depth + 1);
        }
    }

    private static IEnumerable<string> Types(JsonElement e) =>
        e.Get("@type") is not { } t ? [] : t.ValueKind == JsonValueKind.Array ? t.EnumerateArray().Select(x => x.ToString()) : [t.ToString()];

    /// <summary>Null for one that was called off, or has no day or no name.</summary>
    private static ComingShow? Parse(JsonElement e)
    {
        if (Clean(e.Text("name")) is not { } name || e.Text("eventStatus") is { } status && (status.Contains("Cancelled") || status.Contains("Postponed"))) return null;
        var place = First(e.Get("location"));
        var address = First(place.Get("address"));
        var country = First(address.Get("addressCountry"));
        var countryName = Clean(country.ValueKind == JsonValueKind.String ? country.GetString() : country.Text("name"));
        var code = CountryCode(countryName);
        if (Day(e.Text("startDate"), code) is not { } date) return null;

        var listed = Each(e.Get("performer") ?? e.Get("performers"))
            .Select(p => Clean(p.ValueKind == JsonValueKind.String ? p.GetString() : p.Text("name"))).OfType<string>().DistinctBy(Names.Key).ToList();
        var fest = Types(e).Contains("Festival") || Fest().IsMatch(name);
        var bands = listed.Where(b => !fest || !Fest().IsMatch(b)).ToList();
        if (bands.Count == 0 && !fest) bands = BandsIn(name);
        // whoever the night is named after is the headliner; otherwise they're in order
        var key = Names.Key(name) + " ";
        if (bands.FirstOrDefault(b => key.StartsWith(Names.Key(b) + " ", StringComparison.Ordinal)) is { } named) bands = [named, .. bands.Where(b => b != named)];
        if (bands.Count == 0) bands.Add(name);

        var festival = fest ? Parts(name).FirstOrDefault(p => Fest().IsMatch(p)) ?? name : null;
        return new(
            Contracts.Links.Error(e.Text("url"), "") is null ? e.Text("url") : null, bands.Take(40).ToList(), date,
            festival is not null && Day(e.Text("endDate"), code) is { } end && end > date && end.DayNumber - date.DayNumber <= 31 ? end : null,
            Clean(place.ValueKind == JsonValueKind.String ? place.GetString() : place.Text("name")),
            Clean(address.Text("streetAddress")), Clean(address.Text("addressLocality")), Clean(address.Text("addressRegion")), Clean(address.Text("postalCode")),
            code is null ? countryName : new RegionInfo(code).EnglishName, code,
            festival is null ? TourIn(name, bands) : null, festival is null ? null : WithoutYear(festival));
    }

    /// <summary>
    /// The day where the show is. Sites write the local day even when the time is made up ("2027-07-03T23:59:00+01:00"),
    /// so it's read as it's written, except when it's in UTC: an evening in America is then the next day.
    /// </summary>
    private static DateOnly? Day(string? text, string? country)
    {
        if (text is null || text.Length < 10) return null;
        if (text.EndsWith('Z') && DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var utc) && utc.TimeOfDay != TimeSpan.Zero)
            return country is "US" or "CA" or "MX" or "BR" or "AR" or "CL" or "CO" or "PE" ? DateOnly.FromDateTime(utc.AddHours(-5)) : UkTime.DayOf(utc);
        return DateOnly.TryParseExact(text[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;
    }

    /// <summary>"Judas Priest: Faithkeepers Tour + Saxon" is Judas Priest, then Saxon.</summary>
    public static List<string> BandsIn(string eventName)
    {
        var sides = With().Split(Tidy(eventName));
        var lead = Parts(sides[0]).FirstOrDefault() ?? eventName;
        // "Slipknot UK Tour 2027": the tour has no name of its own, so its words aren't the band's
        if (AtVenue().Match(lead) is { Success: true } at && ShowWords.VenueWord().IsMatch(at.Value)) lead = lead[..at.Index]; // not Panic! at the Disco
        lead = WithoutYear(GenericTour().Replace(lead, ""));
        return sides.Skip(1).SelectMany(s => s.Split([',', '+'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            .Where(s => !Guests().IsMatch(s)).Prepend(lead.Length == 0 ? eventName : lead).DistinctBy(Names.Key).ToList();
    }

    /// <summary>"Judas Priest: Faithkeepers Tour 2027 + Special Guests" was on the "Faithkeepers Tour". Null for a plain "UK Tour".</summary>
    public static string? TourIn(string eventName, IEnumerable<string> bands)
    {
        var names = bands.Select(b => b.Replace('’', '\'')).ToList();
        foreach (var part in Parts(eventName.Replace('’', '\'')))
        {
            var p = part;
            if (names.FirstOrDefault(b => p.StartsWith(b, StringComparison.OrdinalIgnoreCase)) is { } b) p = p[b.Length..].TrimStart(' ', '-', ':', ',');
            if (TourWord().IsMatch(p) && Plain().Replace(p, "").Any(char.IsLetter)) return WithoutYear(p);
        }
        return null;
    }

    /// <summary>
    /// What a link itself says, for a site that won't open its page: most have the show in the address
    /// (…/slipknot-sicest-stadium-tour-london-03-07-2027/event/…), as words to read like typed ones. Null without any.
    /// </summary>
    public static (string Words, bool MonthFirst)? WordsIn(string link)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri)) return null;
        var american = uri.Host.EndsWith("ticketmaster.com", StringComparison.Ordinal) || uri.Host.EndsWith("ticketmaster.ca", StringComparison.Ordinal);
        var said = uri.Segments.Select(s => Uri.UnescapeDataString(s.Trim('/')))
            .Where(s => s.Any(char.IsLetter) && !Filler().IsMatch(s) && !Code().IsMatch(s))
            .Concat(uri.Segments.Select(s => s.Trim('/')).Where(s => IsoDay().IsMatch(s)))
            .Select(s => IsoDay().IsMatch(s) ? s : DashedDay().Replace(s, " $1/$2/$3 ").Replace('-', ' ').Replace('_', ' ').Replace('+', ' ').Replace(" / ", " "))
            .Select(s => LeadingNumber().Replace(Selling().Replace(s, " "), "").Trim()).Where(s => s.Length > 1).ToList();
        return said.Count == 0 ? null : (string.Join(' ', said), american);
    }

    private static IEnumerable<string> Parts(string name) => Between().Split(name).Select(p => p.Trim()).Where(p => p.Length > 0);
    private static string WithoutYear(string name) => YearAtTheEnd().Replace(name, "").Trim();
    private static string Tidy(string name) => Presents().Replace(name.Replace('’', '\''), "").Trim();

    private static string? Clean(string? text) =>
        WebUtility.HtmlDecode(text ?? "").Trim() is { Length: > 0 and <= 300 } t ? t : null;

    // a field that should be one thing is sometimes a list of one
    private static JsonElement First(JsonElement? e) =>
        e is { ValueKind: JsonValueKind.Array } list ? list.EnumerateArray().FirstOrDefault() : e ?? default;

    private static IEnumerable<JsonElement> Each(JsonElement? e) =>
        e is null ? [] : e.Value.ValueKind == JsonValueKind.Array ? e.Value.EnumerateArray() : [e.Value];

    private static string? CountryCode(string? name)
    {
        if (name is null) return null;
        if (name is "UK" or "England" or "Scotland" or "Wales" or "Northern Ireland") return "GB";
        if (name is "USA") return "US";
        return Regions.Value.GetValueOrDefault(name.ToUpperInvariant());
    }

    private static readonly Lazy<Dictionary<string, string>> Regions = new(() =>
    {
        var all = new Dictionary<string, string>();
        foreach (var culture in CultureInfo.GetCultures(CultureTypes.SpecificCultures))
        {
            RegionInfo r;
            try { r = new RegionInfo(culture.Name); }
            catch (ArgumentException) { continue; }
            if (r.TwoLetterISORegionName is not { Length: 2 } code || !code.All(char.IsAsciiLetterUpper)) continue;
            foreach (var name in new[] { code, r.ThreeLetterISORegionName, r.EnglishName }) all.TryAdd(name.ToUpperInvariant(), code);
        }
        return all;
    });

    [GeneratedRegex(@"<script[^>]*application/ld\+json[^>]*>(.*?)</script>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Data();

    // ---------- the title, for a page without event data ----------

    private const string MonthName = "(?<m>(?:jan|feb|mar|apr|may|jun|jul|aug|sep|oct|nov|dec)[a-z]*)";
    private const string OnDay = @"(?:(?:mon|tue|wed|thu|fri|sat|sun)[a-z]*,?\s+)?(?:(?<d>\d{1,2})(?:st|nd|rd|th)?\s+" + MonthName + "|" + MonthName + @"\.?\s+(?<d>\d{1,2})(?:st|nd|rd|th)?),?\s+(?<y>20\d\d)\b";

    [GeneratedRegex(@"<meta\s[^>]{1,2000}>", RegexOptions.IgnoreCase)]
    private static partial Regex Meta();

    [GeneratedRegex(@"\b(?:name|property)\s*=\s*[""'](?:og:|twitter:)?(?:title|description)[""']", RegexOptions.IgnoreCase)]
    private static partial Regex About();

    [GeneratedRegex(@"\bcontent\s*=\s*([""'])(.*?)\1", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Content();

    [GeneratedRegex(@"<title[^>]*>([^<]{1,1000})</title>", RegexOptions.IgnoreCase)]
    private static partial Regex Title();

    // as far as the last "at" before the day: "Panic! at the Disco at The O2 on Sat, 3 Jul 2027"
    [GeneratedRegex(@"^(?:(?:buy|get|book|find|official)\s+)*(?:tickets?\s+(?:for|to)\s+)?(?<name>.{2,150})\s+at\s+(?<venue>[^,|]{2,80}?)(?:,\s*(?<city>[^,|\d]{2,60}?))?,?\s+(?:on\s+)?" + OnDay, RegexOptions.IgnoreCase)]
    private static partial Regex AtOn();

    [GeneratedRegex(@"^(?<name>.{2,150}?),\s*(?<city>[^,|\d]{2,60}),\s*" + OnDay, RegexOptions.IgnoreCase)]
    private static partial Regex CityOn();

    [GeneratedRegex(@"""name"":""((?:[^""\\]|\\.){1,200})""[^{}]{0,400}?""type"":""(headline[a-z]*|support[a-z]*)""")]
    private static partial Regex Billed();

    [GeneratedRegex(@"\bfest(ival)?\b", RegexOptions.IgnoreCase)]
    private static partial Regex Fest();

    [GeneratedRegex(@"\btour\b", RegexOptions.IgnoreCase)]
    private static partial Regex TourWord();

    // a bracket ends a name only after a space and with more than a word in it: "(sic)est Stadium Tour" is one name
    [GeneratedRegex(@"\s+[-–—|+•]\s+|\s*[:|]\s+|\s+(?:with|w/|plus|feat\.?|featuring)\s+|\s+\((?=[^)]*\)(?:\s|$))|\)(?=\s|$)", RegexOptions.IgnoreCase)]
    private static partial Regex Between();

    [GeneratedRegex(@"\s+\+\s+|\s+(?:with|w/|plus|feat\.?|featuring)\s+", RegexOptions.IgnoreCase)]
    private static partial Regex With();

    [GeneratedRegex(@"\b(?:guests?|support|more|tba|tbc|friends)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Guests();

    [GeneratedRegex(@"^.{0,40}\bpresents?:?\s+|\s+tickets?$", RegexOptions.IgnoreCase)]
    private static partial Regex Presents();

    [GeneratedRegex(@"\s+(?:at|@)\s+.+$", RegexOptions.IgnoreCase)]
    private static partial Regex AtVenue();

    [GeneratedRegex(@"\s+(?:(?:the|uk|eu|us|usa|and|&|ireland|europe|european|north|south|america|american|world|global|live|arena|stadium|headline|farewell|spring|summer|autumn|fall|winter|in concert)\s+)*(?:tour|in concert|live)(?:\s+(?:19|20)\d\d)?$", RegexOptions.IgnoreCase)]
    private static partial Regex GenericTour();

    // the words of a tour that has no name of its own
    [GeneratedRegex(@"\b(the|uk|eu|us|usa|and|ireland|europe|european|north|south|america|american|world|global|tour|live|arena|headline|farewell|spring|summer|autumn|fall|winter|dates?|part|leg)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Plain();

    [GeneratedRegex(@"[\s,]+(19|20)\d\d(\s*[/-]\s*(\d\d){1,2})?$")]
    private static partial Regex YearAtTheEnd();

    // ---------- reading the link itself ----------

    [GeneratedRegex(@"^(?:events?|e|shows?|concerts?|tickets?|gigs?|whats-on|artists?|tours?|music|uk|gb|ie|us|en|en-gb|en-us|de|fr|es|it|index\.\w+)$", RegexOptions.IgnoreCase)]
    private static partial Regex Filler();

    [GeneratedRegex(@"^(?=.*\d)[0-9A-Za-z]{8,}$|^intl_\d+$")]
    private static partial Regex Code();

    [GeneratedRegex(@"^20\d\d-\d\d-\d\d$")]
    private static partial Regex IsoDay();

    [GeneratedRegex(@"-(\d\d)-(\d\d)-(20\d\d)(?=$|-)")]
    private static partial Regex DashedDay();

    [GeneratedRegex(@"^\d{4,}\s+")]
    private static partial Regex LeadingNumber();

    [GeneratedRegex(@"\b(?:tickets?|vip|packages?|platinum|upgrades?|venue hospitality|hospitality|early entry|premium)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Selling();
}

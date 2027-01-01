using System.Globalization;
using System.Text.RegularExpressions;

namespace Concerts.Api.Services;

/// <summary>
/// What was typed about a show still to come ("slipknot saturday 3 july wembley stadium"), cut into words. The date is
/// taken out as it's read; | is left where it was, since a band's name never runs across it. Who the band is can't be
/// told from the words alone ("London Grammar" isn't Grammar in London), so LookupEndpoints asks: see
/// <see cref="Splits"/>.
/// </summary>
public partial record ShowWords(List<string> Words, DateOnly? Date, int? Year, int? Month)
{
    private const string Gap = "|";

    /// <summary>A way to read it: the band, and what's left. Weekday is the one typed, when there's no date it belongs to.</summary>
    public record Split(string Band, string? Place, string? City, DayOfWeek? Weekday, bool PlaceIsSure);

    public static ShowWords Read(string typed, DateOnly today, bool monthFirst = false)
    {
        var text = LeadIn().Replace(Spaces().Replace(typed.Replace('’', '\''), " ").Trim(), "");
        DateOnly? date = null;
        int? year = null, month = null;
        string Cut(Match m) => $"{text[..m.Index]} {Gap} {text[(m.Index + m.Length)..]}";

        foreach (Match m in Numeric().Matches(text))
        {
            var iso = m.Groups["iy"].Success;
            var (a, b) = iso ? (Number(m, "id"), Number(m, "im")) : (Number(m, "a"), Number(m, "b"));
            if (!iso && monthFirst) (a, b) = (b, a);
            var y = iso ? Number(m, "iy") : Number(m, "y");
            if (On(a!.Value, b!.Value, y is < 100 ? 2000 + y : y, today, null) is not { } d) continue;
            (date, text) = (d, Cut(m));
            break;
        }
        if (date is null)
            foreach (Match m in DayAndMonth().Matches(text))
            {
                if (On(Number(m, "d") ?? Number(m, "d2") ?? 0, MonthOf(m.Groups["m"].Success ? m.Groups["m"].Value : m.Groups["m2"].Value), Number(m, "y"), today, WeekdayIn(text)) is not { } d) continue;
                (date, text) = (d, Cut(m));
                break;
            }
        if (date is null && Soon().Match(text) is { Success: true } soon)
            (date, text) = (soon.Value.StartsWith("tom", StringComparison.OrdinalIgnoreCase) ? today.AddDays(1) : today, Cut(soon));
        // a month alone needs its year or "in": April Wine and August Burns Red are bands
        if (date is null && MonthAlone().Matches(text).LastOrDefault() is { } alone)
        {
            month = MonthOf(alone.Groups["m"].Success ? alone.Groups["m"].Value : alone.Groups["m2"].Value);
            year = Number(alone, "y") ?? (month >= today.Month ? today.Year : today.Year + 1);
            text = Cut(alone);
        }
        if (date is null && year is null && YearAlone().Matches(text).LastOrDefault(m => int.Parse(m.Value, CultureInfo.InvariantCulture) is var y && y >= today.Year && y <= today.Year + 5) is { Index: > 0 } only)
            (year, text) = (int.Parse(only.Value, CultureInfo.InvariantCulture), Cut(only));

        var words = text.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries).Where(w => w != "-").ToList();
        // the date first: "on saturday 3 july slipknot wembley"
        if (words.IndexOf(Gap) is >= 0 and var at && at < words.Count - 1 && words.Take(at).All(w => IsLittle(w) || Weekday(w) is not null)) words.RemoveRange(0, at + 1);
        while (words.Count > 0 && words[^1] == Gap) words.RemoveAt(words.Count - 1);
        return new(words, date, date?.Year ?? year, month);
    }

    /// <summary>Every way to cut it into a band and a place, the longest band first.</summary>
    public IEnumerable<Split> Splits(IReadOnlyCollection<string> places)
    {
        var most = Words.IndexOf(Gap) is >= 0 and var gap ? gap : Words.Count;
        for (var n = Math.Min(most, 8); n >= 1; n--) yield return At(n, places);
    }

    /// <summary>The likeliest cut when nobody can say who's a band: the longest name that leaves a venue, a city or a weekday.</summary>
    public Split? Guess(IReadOnlyCollection<string> places)
    {
        var all = Splits(places).ToList();
        var names = all.Where(s => s.Band.Split(' ')[^1] is var last && !IsLittle(last) && !At_().IsMatch(last) && Weekday(last) is null).ToList();
        return names.FirstOrDefault(s => s.PlaceIsSure && s.Place?.Contains(' ') == true && VenueWord().IsMatch(s.Place) && !VenueWord().IsMatch(s.Band))
            ?? names.FirstOrDefault(s => s.PlaceIsSure && s.City is not null)
            ?? names.FirstOrDefault(s => s.Weekday is not null)
            ?? all.FirstOrDefault();
    }

    private Split At(int n, IReadOnlyCollection<string> places)
    {
        var rest = Words.Skip(n).ToList();
        DayOfWeek? weekday = null;
        var sure = rest.Count == 0;
        var cut = rest.FindLastIndex(w => Weekday(w) is not null);
        if (cut >= 0)
        {
            weekday = Weekday(rest[cut]);
            rest.RemoveAt(cut);
        }
        // "some | leeds" with words left over between the band and the date: they're more of the band, unless they're a place too
        var gap = rest.IndexOf(Gap);
        var between = gap <= 0 || gap == rest.Count - 1 ? "" : string.Join(' ', rest.Take(gap).Where(w => !IsLittle(w)));
        var leftOver = between != "" && !At_().IsMatch(rest[0]) && !VenueWord().IsMatch(between) && CityAtTheEnd(between, places) is null;
        rest.RemoveAll(w => w == Gap);
        while (rest.Count > 0 && IsLittle(rest[0])) rest.RemoveAt(0);
        if (rest.Count > 0 && At_().IsMatch(rest[0]))
        {
            rest.RemoveAt(0);
            sure = rest.Count > 0;
        }
        while (rest.Count > 0 && IsLittle(rest[^1])) rest.RemoveAt(rest.Count - 1);
        var place = rest.Count == 0 ? null : string.Join(' ', rest);
        var city = place is null ? null : CityAtTheEnd(place, places);
        if (place is null) sure = true;
        else if (city is not null || VenueWord().IsMatch(place)) sure = true;
        if (leftOver) sure = false;
        return new(string.Join(' ', Words.Take(n)), place is not null && city is not null && Names.Same(place, city) ? null : place, city, Date is null ? weekday : null, sure);
    }

    /// <summary>The city a place ends with: "O2 Academy Birmingham" is in Birmingham.</summary>
    private static string? CityAtTheEnd(string place, IReadOnlyCollection<string> places)
    {
        var key = " " + Names.Key(place);
        return places.Concat(Cities).Where(c => key.EndsWith(" " + Names.Key(c), StringComparison.Ordinal)).MaxBy(c => c.Length);
    }

    /// <summary>The next such day: with a weekday, the next year it falls on one, if that's soon enough to be on sale.</summary>
    private static DateOnly? On(int day, int month, int? year, DateOnly today, DayOfWeek? weekday)
    {
        DateOnly? In(int y) => month is >= 1 and <= 12 && day >= 1 && y is >= 1950 and <= 2200 && day <= DateTime.DaysInMonth(y, month) ? new(y, month, day) : null;
        if (year is { } given) return In(given);
        var next = Enumerable.Range(today.Year, 9).Select(In).OfType<DateOnly>().Where(d => d >= today).Take(3).ToList();
        return next.Count == 0 ? null : next.Where(d => d.DayOfWeek == weekday).Select(d => (DateOnly?)d).FirstOrDefault() ?? next[0];
    }

    /// <summary>The weekday typed next to the date, when that isn't the day the date is on: worth pointing out.</summary>
    public DayOfWeek? WrongWeekday(Split split)
    {
        if (Date is not { } d) return null;
        var said = Words.Skip(split.Band.Split(' ').Length).Select(Weekday).FirstOrDefault(w => w is not null);
        return said is not null && said != d.DayOfWeek ? said : null;
    }

    private static DayOfWeek? WeekdayIn(string text) => text.Split(' ', ',').Select(Weekday).LastOrDefault(w => w is not null);

    private static DayOfWeek? Weekday(string word) => WeekdayWord().Match(word.Trim('.', ',')) is { Success: true } m
        ? m.Value[..2].ToLowerInvariant() switch { "mo" => DayOfWeek.Monday, "tu" => DayOfWeek.Tuesday, "we" => DayOfWeek.Wednesday, "th" => DayOfWeek.Thursday, "fr" => DayOfWeek.Friday, "sa" => DayOfWeek.Saturday, _ => DayOfWeek.Sunday }
        : null;

    private static int MonthOf(string word) => Array.IndexOf(Months, word[..3].ToLowerInvariant()) + 1;
    private static int? Number(Match m, string group) => m.Groups[group] is { Success: true } g ? int.Parse(g.Value, CultureInfo.InvariantCulture) : null;

    private static readonly string[] Months = ["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"];

    // between a band and where they're playing
    private static readonly HashSet<string> Little = ["on", "a", "an", "this", "next", "coming", "concert", "gig", "show", "live", "tickets", "ticket", "tour", "for", "from", "of", "-", "–", "the"];

    private static bool IsLittle(string word) => Little.Contains(word.ToLowerInvariant());

    // where somebody in the UK is likely to go; the cities of the site's own venues come on top (LookupEndpoints)
    private static readonly string[] Cities =
    [
        "London", "Birmingham", "Manchester", "Glasgow", "Nottingham", "Leeds", "Sheffield", "Liverpool", "Newcastle", "Newcastle upon Tyne", "Bristol", "Cardiff", "Edinburgh", "Belfast", "Dublin", "Cork", "Leicester", "Derby", "Coventry",
        "Wolverhampton", "Southampton", "Portsmouth", "Brighton", "Bournemouth", "Plymouth", "Exeter", "Norwich", "Cambridge", "Oxford", "Reading", "Milton Keynes", "Northampton", "Stoke", "Stoke-on-Trent", "Hull", "York", "Bradford",
        "Huddersfield", "Halifax", "Middlesbrough", "Sunderland", "Aberdeen", "Dundee", "Inverness", "Stirling", "Swansea", "Newport", "Bath", "Cheltenham", "Gloucester", "Lincoln", "Ipswich", "Peterborough", "Scarborough", "Blackpool", "Preston", "Bolton", "Wrexham", "Swindon", "Guildford", "Margate", "Folkestone", "Donington", "Castle Donington", "Knebworth",
        "Paris", "Lyon", "Clisson", "Amsterdam", "Rotterdam", "Utrecht", "Eindhoven", "Brussels", "Antwerp", "Dessel", "Berlin", "Hamburg", "Munich", "Cologne", "Frankfurt", "Stuttgart", "Leipzig", "Dortmund", "Düsseldorf", "Oberhausen", "Nuremberg", "Hanover", "Gelsenkirchen", "Wacken",
        "Vienna", "Zurich", "Geneva", "Basel", "Milan", "Rome", "Bologna", "Florence", "Turin", "Verona", "Madrid", "Barcelona", "Bilbao", "Valencia", "Seville", "Lisbon", "Porto", "Copenhagen", "Oslo", "Bergen", "Stockholm", "Gothenburg", "Malmö", "Helsinki", "Tampere", "Tallinn", "Riga", "Vilnius",
        "Warsaw", "Krakow", "Gdansk", "Lodz", "Prague", "Brno", "Bratislava", "Budapest", "Bucharest", "Cluj-Napoca", "Cluj", "Timisoara", "Iasi", "Sofia", "Athens", "Istanbul", "Zagreb", "Ljubljana", "Belgrade", "Luxembourg", "Reykjavik",
        "New York", "Brooklyn", "Los Angeles", "Chicago", "Boston", "Toronto", "Montreal", "Vancouver", "Las Vegas", "San Francisco", "Seattle", "Denver", "Dallas", "Houston", "Austin", "Atlanta", "Miami", "Orlando", "Nashville", "Philadelphia", "Detroit", "Phoenix", "San Diego", "Sydney", "Melbourne", "Brisbane", "Tokyo", "Osaka", "Singapore", "Dubai",
    ];

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    // "I will go to the …", "going to see …", "we've got tickets for …". Not a bare "I see": I See Stars.
    [GeneratedRegex(@"^(?:(?:i|we)(?:'ll| will| want to|'m| am|'re| are)?\s+(?=go|see|hav|got))?(?:(?:going|go)\s+to\s+(?:see\s+|be\s+at\s+)?|seeing\s+|(?:have|having|got)\s+(?:an?\s+)?tickets?\s+(?:for|to)\s+(?:see\s+)?)(?:the\s+|an?\s+)?", RegexOptions.IgnoreCase)]
    private static partial Regex LeadIn();

    // 03/07/2027, 3.7.27, 3/7, and 2027-07-03
    [GeneratedRegex(@"(?<![\w/.-])(?:(?<iy>20\d\d)-(?<im>\d{1,2})-(?<id>\d{1,2})|(?<a>\d{1,2})[/.-](?<b>\d{1,2})[/.-](?<y>20\d\d|\d\d)|(?<a>\d{1,2})/(?<b>\d{1,2}))(?![\w/-])")]
    private static partial Regex Numeric();

    private const string MonthNames = "jan(?:uary)?|feb(?:ruary)?|mar(?:ch)?|apr(?:il)?|may|june?|july?|aug(?:ust)?|sept?(?:ember)?|oct(?:ober)?|nov(?:ember)?|dec(?:ember)?";
    private const string ThenYear = @"(?:,?\s+(?<y>20\d\d))?";

    // 3 july, 3rd of july 2027, july 3rd
    [GeneratedRegex($@"\b(?:(?<d>\d{{1,2}})(?:st|nd|rd|th)?\s+(?:of\s+)?(?<m>{MonthNames})|(?<m2>{MonthNames})\s+(?<d2>\d{{1,2}})(?:st|nd|rd|th)?)\b\.?{ThenYear}", RegexOptions.IgnoreCase)]
    private static partial Regex DayAndMonth();

    [GeneratedRegex($@"\bin\s+(?<m>{MonthNames})\b(?:\s+(?<y>20\d\d))?|\b(?<m2>{MonthNames})\s+(?<y>20\d\d)\b", RegexOptions.IgnoreCase)]
    private static partial Regex MonthAlone();

    [GeneratedRegex(@"\b20\d\d\b")]
    private static partial Regex YearAlone();

    [GeneratedRegex(@"\b(?:tonight|today|tomorrow)$", RegexOptions.IgnoreCase)]
    private static partial Regex Soon();

    [GeneratedRegex(@"^(?:mon(?:day)?|tues?(?:day)?|wed(?:s|nesday)?|thu(?:rs?)?(?:day)?|fri(?:day)?|sat(?:urday)?|sun(?:day)?)$", RegexOptions.IgnoreCase)]
    private static partial Regex WeekdayWord();

    [GeneratedRegex("^(?:at|in|@)$", RegexOptions.IgnoreCase)]
    private static partial Regex At_();

    [GeneratedRegex(@"\b(?:arena|stadium|academy|hall|theatre|theater|park|palace|ballroom|apollo|hippodrome|corn exchange|guildhall|institute|assembly rooms|club|castle|dome|forum|garden|gardens|centre|center|o2|roundhouse|racecourse|showground|festival)\b", RegexOptions.IgnoreCase)]
    public static partial Regex VenueWord();
}

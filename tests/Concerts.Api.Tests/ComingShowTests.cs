using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Concerts.Api.Data;
using Concerts.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Concerts.Api.Tests;

/// <summary>"Who are you going to see?": a link, or words.</summary>
public class ComingShowTests(EditorApp app) : IClassFixture<EditorApp>
{
    private static readonly DateOnly NewYear = new(2027, 1, 1);

    // who there is on Deezer, and how many people know them: there's an artist called nearly everything
    private static readonly (string Name, int Fans)[] Artists =
    [
        ("Slipknot", 7_000_000), ("Alice", 30_000), ("Alice in Chains", 3_000_000), ("Boston", 600_000), ("London Grammar", 1_000_000), ("London", 2_000), ("Taking Back Sunday", 200_000), ("Taking Back", 3),
        ("Thursday", 90_000), ("Of Mice & Men", 400_000), ("Sleep", 90_000), ("Sleep Token", 900_000), ("August Burns Red", 250_000), ("Panic! At the Disco", 5_000_000), ("Panic", 20_000), ("The 1975", 2_000_000),
        ("30 Seconds To Mars", 6_000_000), ("Black Sabbath", 5_000_000), ("Black", 300_000), ("Slipknot London", 2),
    ];

    private async Task<JsonElement> AskAsync(string q)
    {
        // what a search for any run of the words would answer
        var words = q.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
        for (var from = 0; from < words.Length && from < 12; from++)
            for (var n = 1; n <= 8 && from + n <= words.Length; n++)
            {
                var name = string.Join(' ', words.Skip(from).Take(n));
                app.Web.Json($"https://api.deezer.com/search/artist?q={Uri.EscapeDataString(name)}&", JsonSerializer.Serialize(new
                {
                    data = Artists.Where(a => Names.Key(a.Name).StartsWith(Names.Key(name), StringComparison.Ordinal)).Select(a => new { name = a.Name, nb_fan = a.Fans }),
                }));
            }
        var resp = await app.Editor.GetAsync($"/api/lookup/coming?q={Uri.EscapeDataString(q)}");
        Assert.True(resp.IsSuccessStatusCode, await resp.Content.ReadAsStringAsync());
        return await resp.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static string Said(JsonElement show) => string.Join(" / ", new[]
    {
        string.Join(" + ", show.Items("lineUp").Select(b => b.GetString())),
        show.Str("date") ?? (show.GetProperty("weekday").ValueKind == JsonValueKind.Number ? $"a {(DayOfWeek)show.GetProperty("weekday").GetInt32()}" : ""),
        show.GetProperty("venue") is { ValueKind: JsonValueKind.Object } v ? v.Str("name") : "", show.Str("city") ?? "",
    });

    [Theory]
    [InlineData("slipknot", "Slipknot /  /  / ")]
    [InlineData("slipknot london", "Slipknot /  /  / London")]
    [InlineData("slipknot saturday london", "Slipknot / a Saturday /  / London")]
    [InlineData("I will go to the slipknot concert on a saturday in London", "Slipknot / a Saturday /  / London")]
    [InlineData("going to see Slipknot in London on a Saturday", "Slipknot / a Saturday /  / London")]
    [InlineData("slipknot 03/07/2090 wembley stadium london", "Slipknot / 2090-07-03 / Wembley Stadium / London")]
    [InlineData("slipknot at wembley stadium, london on 3 july 2090", "Slipknot / 2090-07-03 / Wembley Stadium / London")]
    [InlineData("Slipknot - Wembley Stadium - 2090-07-03", "Slipknot / 2090-07-03 / Wembley Stadium / ")]
    [InlineData("3rd of July 2090 slipknot wembley stadium", "Slipknot / 2090-07-03 / Wembley Stadium / ")]
    [InlineData("alice in chains", "Alice in Chains /  /  / ")]
    [InlineData("alice in chains in manchester", "Alice in Chains /  /  / Manchester")]
    [InlineData("boston", "Boston /  /  / ")]
    [InlineData("boston boston", "Boston /  /  / Boston")]
    [InlineData("london grammar london", "London Grammar /  /  / London")]
    [InlineData("taking back sunday", "Taking Back Sunday /  /  / ")]
    [InlineData("taking back sunday friday leeds", "Taking Back Sunday / a Friday /  / Leeds")]
    [InlineData("thursday thursday glasgow", "Thursday / a Thursday /  / Glasgow")]
    [InlineData("of mice and men 3 july 2090 nottingham", "Of Mice & Men / 2090-07-03 /  / Nottingham")]
    [InlineData("sleep token o2 academy birmingham", "Sleep Token /  / O2 Academy Birmingham / Birmingham")]
    [InlineData("august burns red leeds", "August Burns Red /  /  / Leeds")]
    [InlineData("panic at the disco glasgow", "Panic! At the Disco /  /  / Glasgow")]
    [InlineData("the 1975 manchester", "The 1975 /  /  / Manchester")]
    [InlineData("30 seconds to mars cardiff", "30 Seconds To Mars /  /  / Cardiff")]
    [InlineData("black sabbath villa park", "Black Sabbath /  / Villa Park / ")]
    [InlineData("some unknown band 3 july 2090 leeds", "Some Unknown Band / 2090-07-03 /  / Leeds")]
    public async Task Words_are_sorted_into_who_when_and_where(string typed, string expected)
    {
        var answer = await AskAsync(typed);
        Assert.Equal(expected, Said(Assert.Single(answer.Items("shows"))));
        Assert.Equal("words", answer.Str("from"));
    }

    [Theory]
    [InlineData("slipknot saturday 3 july wembley stadium", "2027-07-03", null)] // 3 July 2027 is a Saturday
    [InlineData("slipknot sat 3 jul", "2027-07-03", null)]
    [InlineData("slipknot july 3rd", "2027-07-03", null)]
    [InlineData("slipknot monday 3 july", "2028-07-03", null)] // the year it's a Monday
    [InlineData("slipknot friday 3 july", "2027-07-03", DayOfWeek.Friday)] // not on a Friday for years: a slip
    [InlineData("slipknot 3/7", "2027-07-03", null)]
    [InlineData("slipknot 3.7.27", "2027-07-03", null)]
    [InlineData("slipknot 1 january", "2027-01-01", null)]
    [InlineData("slipknot 31 december", "2027-12-31", null)]
    [InlineData("slipknot 29 february", "2028-02-29", null)]
    [InlineData("slipknot tomorrow", "2027-01-02", null)]
    [InlineData("slipknot 31/02/2027", null, null)]
    public void A_date_is_the_next_one_it_could_be(string typed, string? date, DayOfWeek? wrong)
    {
        var words = ShowWords.Read(typed, NewYear);
        Assert.Equal(date is null ? null : DateOnly.Parse(date), words.Date);
        Assert.Equal(wrong, words.WrongWeekday(words.Splits([]).Last()));
    }

    [Theory]
    [InlineData("slipknot july 2027 london", 2027, 7)]
    [InlineData("slipknot in march", 2027, 3)]
    [InlineData("slipknot 2028 london", 2028, null)]
    [InlineData("the 1975 london", null, null)]
    [InlineData("imelda may", null, null)]
    [InlineData("april wine", null, null)]
    public void A_month_or_a_year_is_enough(string typed, int? year, int? month)
    {
        var words = ShowWords.Read(typed, NewYear);
        Assert.Equal((null, year, month), (words.Date, words.Year, words.Month));
    }

    [Fact]
    public async Task With_deezer_down_its_still_sorted_by_the_words()
    {
        app.Web.Status("https://api.deezer.com/search/artist?q=downtime", HttpStatusCode.ServiceUnavailable);
        async Task Is(string typed, string expected) =>
            Assert.Equal(expected, Said((await app.Editor.GetFromJsonAsync<JsonElement>($"/api/lookup/coming?q={Uri.EscapeDataString(typed)}")).Items("shows")[0]));
        await Is("downtime kids 3 july 2090 wembley stadium", "Downtime Kids / 2090-07-03 / Wembley Stadium / ");
        await Is("downtime kids saturday london", "Downtime Kids / a Saturday /  / London");
        await Is("downtime kids", "Downtime Kids /  /  / ");
    }

    [Fact]
    public async Task A_venue_comes_with_its_address_or_is_the_one_already_here()
    {
        app.Web.Json("https://nominatim.openstreetmap.org/search?q=Found%20Arena%2C%20Leeds&", """
            [{"osm_type":"way","osm_id":77,"lat":"53.8","lon":"-1.5","type":"stadium","name":"Found Arena","address":{"road":"Clay Pit Lane","city":"Leeds","postcode":"LS2 8BY","country":"United Kingdom","country_code":"gb"}}]
            """);
        var venue = (await AskAsync("slipknot found arena leeds")).Items("shows")[0].GetProperty("venue");
        Assert.Equal(("Found Arena", "Clay Pit Lane", "LS2 8BY", 77), (venue.Str("name"), venue.Str("street"), venue.Str("postcode"), venue.GetProperty("osmId").GetInt32()));
        Assert.Equal(JsonValueKind.Null, venue.GetProperty("id").ValueKind);

        var here = (await app.AddAsync(new { kind = "Concert", date = "2024-01-01", venue = new { name = "Rescue Rooms", city = "Nottingham" }, acts = new[] { new { band = "Somebody", role = "Headliner" } } })).GetProperty("venue").Id();
        Assert.Equal(here, (await AskAsync("slipknot rescue rooms nottingham")).Items("shows")[0].GetProperty("venue").Id());
    }

    private const string LiveNation = """
        <html><head><title>x</title><script data-x="1" type="application/ld+json">{"@context":"https://schema.org","@type":"MusicEvent","eventStatus":"https://schema.org/EventScheduled",
        "location":{"@type":"Place","address":{"@type":"PostalAddress","addressCountry":{"@type":"Country","name":"United Kingdom"},"addressLocality":"London"},"name":"Wembley Stadium"},
        "name":"Slipknot: (sic)est Stadium Tour","performers":[{"@type":"MusicGroup","name":"Slipknot"},{"@type":"MusicGroup","name":"Marilyn Manson"},{"@type":"MusicGroup","name":"Lorna Shore"},{"@type":"MusicGroup","name":"Hatebreed"}],
        "startDate":"2090-07-03T23:59:00+01:00","url":"https://www.livenation.com/event/intl_1698945/slipknot-sic-est-stadium-tour"}</script></head></html>
        """;

    [Fact]
    public async Task A_link_gives_the_whole_show()
    {
        const string link = "https://www.livenation.com/event/intl_1698945/slipknot-sic-est-stadium-tour";
        app.Web.Json(link, LiveNation);
        var answer = await app.Editor.GetFromJsonAsync<JsonElement>($"/api/lookup/coming?q={Uri.EscapeDataString(link)}");
        var show = Assert.Single(answer.Items("shows"));
        Assert.Equal("Slipknot + Marilyn Manson + Lorna Shore + Hatebreed / 2090-07-03 / Wembley Stadium / London", Said(show));
        Assert.Equal(("page", "(sic)est Stadium Tour", "GB", "United Kingdom"), (answer.Str("from"), show.Str("tour"), show.GetProperty("venue").Str("countryCode"), show.GetProperty("venue").Str("country")));
    }

    [Theory]
    [InlineData("Buy tickets for Slipknot: (sic)est Stadium Tour at Wembley Stadium on Sat, 03 Jul 2027 at www.livenation.co.uk. Search for", "Slipknot: (sic)est Stadium Tour, London, Sat, 03 Jul 2027, 15:30, Tickets", "Slipknot / 2027-07-03 / Wembley Stadium / London / (sic)est Stadium Tour")]
    [InlineData("Panic! at the Disco at The O2, London on 3 July 2027", "Tickets", "Panic! at the Disco / 2027-07-03 / The O2 / London / ")]
    [InlineData("Get tickets to Guns N&#x27; Roses + Rival Sons at Rock City on Saturday, July 3rd, 2027.", "x", "Guns N' Roses + Rival Sons / 2027-07-03 / Rock City /  / ")]
    [InlineData("All the best gigs at Rock City", "What's on, July 2027", null)]
    [InlineData("Slipknot at Wembley Stadium on 31 Feb 2027", "x", null)]
    public void A_page_without_event_data_still_has_a_title(string description, string title, string? expected)
    {
        var s = EventPages.FromTitle($"""<html><head><title>{title}</title><meta name="viewport" content="width=device-width"/><meta name="description" content="{description}"/></head></html>""");
        Assert.Equal(expected, s is null ? null : $"{string.Join(" + ", s.LineUp)} / {s.Date:yyyy-MM-dd} / {s.Venue} / {s.City} / {s.Tour}");
    }

    [Fact]
    public void Its_line_up_comes_out_of_the_page()
    {
        static string Act(string name, string type) => $$"""{\"id\":\"2079\",\"encodedName\":\"x\",\"name\":\"{{name}}\",\"url\":\"/x\",\"type\":\"{{type}}\",\"aka\":[]}""";
        var s = EventPages.FromTitle($"""
            <title>x</title><meta name="description" content="Slipknot: (sic)est Stadium Tour at Wembley Stadium on Sat, 03 Jul 2027"/>
            <script>self.push("\"genres\":[{Genre}],\"lineup\":[{Act("Marilyn Manson", "support")},{Act("Slipknot", "headline")},{Act(@"Bj\\u00f6rk", "support")}]")</script>
            """);
        Assert.Equal(["Slipknot", "Marilyn Manson", "Björk"], s!.LineUp);
    }
    private const string Genre = """{\"key\":\"rock\",\"name\":\"Rock\"}""";

    [Fact]
    public async Task A_page_of_shows_lists_what_is_still_to_come()
    {
        static string Event(string name, string date, string venue, string extra = "") =>
            $$"""{"@type":"Event","name":"{{name}}","startDate":"{{date}}","location":[{"@type":"Place","name":"{{venue}}","address":"Somewhere"}]{{extra}}},""";
        const string link = "https://venue.example/whats-on";
        app.Web.Json(link, $$"""
            <script type='application/ld+json'>{"@type":"WebSite", broken</script>
            <script type="application/ld+json">[{"@context":"https://schema.org","@graph":[{"@type":"WebPage"},
            {{Event("Later Band &amp; Friends - UK Tour 2090", "2090-08-02", "Rock City")}}
            {{Event("Guns N&#039; Roses + Rival Sons", "2090-07-02T19:00", "Rock City")}}
            {{Event("Gone Band", "2020-07-02", "Rock City")}}
            {{Event("Called Off", "2090-07-09", "Rock City", ",\"eventStatus\":\"https://schema.org/EventCancelled\"")}}
            {{Event("No Day", "TBA", "Rock City")}}
            {{Event("Loud Festival 2090", "2090-06-10", "Donington Park", ",\"endDate\":\"2090-06-14\",\"performer\":[{\"name\":\"Loud Festival\"},{\"name\":\"Big Band\"},{\"name\":\"Small Band\"}]")}}
            ]}]</script>
            """);
        var shows = (await app.Editor.GetFromJsonAsync<JsonElement>($"/api/lookup/coming?q={Uri.EscapeDataString(link)}")).Items("shows");
        Assert.Equal(["Big Band + Small Band / 2090-06-10 / Donington Park / ", "Guns N' Roses + Rival Sons / 2090-07-02 / Rock City / ", "Later Band & Friends / 2090-08-02 / Rock City / "], shows.Select(Said));
        Assert.Equal(("Loud Festival", "2090-06-14"), (shows[0].Str("festival"), shows[0].Str("endDate")));
    }

    [Theory]
    [InlineData("https://www.ticketmaster.co.uk/slipknot-sicest-stadium-tour-venue-hospitality-london-03-07-2090/event/2300653CA7110E5B", "Slipknot / 2090-07-03 /  / London")]
    [InlineData("https://www.ticketmaster.ca/slipknot-sicest-stadium-tour-toronto-07-23-2090/event/100065380DD06703?language=en-us", "Slipknot / 2090-07-23 /  / Toronto")]
    [InlineData("https://www.livenation.co.uk/show/1698945/slipknot-sic-est-stadium-tour/london/2090-07-03/en", "Slipknot / 2090-07-03 /  / London")]
    [InlineData("https://www.songkick.com/concerts/42200001-slipknot-at-wembley-stadium", "Slipknot /  / Wembley Stadium / ")]
    public async Task A_site_that_refuses_leaves_what_its_link_says(string link, string expected)
    {
        app.Web.Status(link, HttpStatusCode.Forbidden);
        var words = link.Split('/', '-', '?');
        await AskAsync(string.Join(' ', words.SkipWhile(w => w != "slipknot"))); // so Deezer knows them
        var answer = await app.Editor.GetFromJsonAsync<JsonElement>($"/api/lookup/coming?q={Uri.EscapeDataString(link)}");
        Assert.Equal(expected, Said(Assert.Single(answer.Items("shows"))));
        Assert.Equal("address", answer.Str("from"));
        Assert.Contains("wouldn't let the site read that page", answer.Str("note"));
    }

    [Theory]
    [InlineData("https://www.axs.com/12345", "axs.com wouldn't let")]
    [InlineData("http://127.0.0.1/slipknot", "Type who and when")]
    [InlineData("http://169.254.169.254/latest/meta-data", "Type who and when")]
    [InlineData("https://venue.example:8443/show", "Type who and when")]
    public async Task A_link_with_nothing_in_it_says_so(string link, string note)
    {
        app.Web.Status("https://www.axs.com/", HttpStatusCode.Forbidden);
        var answer = await app.Editor.GetFromJsonAsync<JsonElement>($"/api/lookup/coming?q={Uri.EscapeDataString(link)}");
        Assert.Contains(note, answer.Str("note"));
        Assert.Empty(answer.Items("shows"));
        Assert.DoesNotContain(app.Web.Asked, u => u.Contains("127.0.0.1") || u.Contains("169.254") || u.Contains(":8443"));
    }

    [Theory]
    [InlineData("Judas Priest: Faithkeepers Tour 2027", "Faithkeepers Tour")]
    [InlineData("Judas Priest Faithkeepers Tour", "Faithkeepers Tour")]
    [InlineData("Judas Priest - Faithkeepers World Tour 2027/28 + Special Guests", "Faithkeepers World Tour")]
    [InlineData("Judas Priest (Faithkeepers Tour)", "Faithkeepers Tour")]
    [InlineData("Judas Priest: (sic)est Stadium Tour", "(sic)est Stadium Tour")]
    [InlineData("Judas Priest: UK Tour 2027", null)]
    [InlineData("Judas Priest - World Tour", null)]
    [InlineData("Judas Priest", null)]
    public void The_tour_is_read_out_of_the_name(string name, string? tour) =>
        Assert.Equal(tour, EventPages.TourIn(name, ["Judas Priest", "Guns N' Roses"]));

    [Theory]
    [InlineData("Slipknot: (sic)est Stadium Tour", "Slipknot")]
    [InlineData("Slipknot", "Slipknot")]
    [InlineData("Slipknot Tickets", "Slipknot")]
    [InlineData("Slipknot UK Tour 2027", "Slipknot")]
    [InlineData("Live Nation presents Slipknot + Hatebreed + special guests", "Slipknot|Hatebreed")]
    [InlineData("Judas Priest with support from Saxon", "Judas Priest")]
    [InlineData("Nick Cave & the Bad Seeds", "Nick Cave & the Bad Seeds")]
    [InlineData("Panic! at the Disco", "Panic! at the Disco")]
    [InlineData("Slipknot at Wembley Stadium", "Slipknot")]
    public void The_bands_are_read_out_of_the_name(string name, string bands) =>
        Assert.Equal(bands, string.Join('|', EventPages.BandsIn(name)));

    [Fact]
    public async Task Its_for_editors_and_needs_something_typed()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.CreateClient().GetAsync("/api/lookup/coming?q=x")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await app.Editor.GetAsync("/api/lookup/coming?q=%20")).StatusCode);
    }
}

/// <summary>Bands added by themselves, and the ones to see.</summary>
public class KeptBandTests(EditorApp app) : IClassFixture<EditorApp>
{
    private async Task<JsonElement> AddBandAsync(string name, bool wantToSee = false)
    {
        var resp = await app.Editor.PostAsJsonAsync("/api/bands", new { name, wantToSee });
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<JsonElement?> FindAsync(string name) =>
        (await app.Editor.GetFromJsonAsync<List<JsonElement>>("/api/bands"))!.Where(b => b.Str("name") == name).Select(b => (JsonElement?)b).SingleOrDefault();

    private Task<JsonElement> NightAsync(string band, string date) => app.AddAsync(new { kind = "Concert", date, acts = new[] { new { band, role = "Headliner" } } });

    [Fact]
    public async Task A_band_with_no_concert_stays_when_concerts_come_and_go()
    {
        await AddBandAsync("  Kept Band ");
        var c = await NightAsync("Other Band", "2024-02-02");
        (await app.Editor.DeleteAsync($"/api/concerts/{c.Id()}")).EnsureSuccessStatusCode();
        Assert.Null(await FindAsync("Other Band"));
        Assert.NotNull(await FindAsync("Kept Band"));
    }

    [Fact]
    public async Task A_band_already_here_is_kept_and_not_added_twice()
    {
        var c = await NightAsync("Motörhead", "2015-02-02");
        var band = await AddBandAsync("motorhead", wantToSee: true);
        Assert.Equal((c.Items("acts")[0].GetProperty("band").Id(), "Motörhead", true), (band.Id(), band.Str("name"), band.GetProperty("wantToSee").GetBoolean()));
        (await app.Editor.DeleteAsync($"/api/concerts/{c.Id()}")).EnsureSuccessStatusCode();
        Assert.NotNull(await FindAsync("Motörhead"));
    }

    [Fact]
    public async Task A_ticket_takes_them_off_the_list_and_an_old_show_doesnt()
    {
        await AddBandAsync("Wanted", wantToSee: true);
        await NightAsync("Wanted", "2015-02-02");
        Assert.True((await FindAsync("Wanted"))!.Value.GetProperty("wantToSee").GetBoolean());
        await NightAsync("Wanted", "2027-12-31");
        Assert.False((await FindAsync("Wanted"))!.Value.GetProperty("wantToSee").GetBoolean());
    }

    [Fact]
    public async Task Wanting_to_see_a_band_can_change_and_only_one_with_no_concert_can_go()
    {
        var c = await NightAsync("On A Concert", "2024-03-03");
        var id = c.Items("acts")[0].GetProperty("band").Id();
        var wanted = await app.Editor.PutAsJsonAsync($"/api/bands/{id}/want", new { want = true });
        Assert.True((await wanted.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("wantToSee").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict, (await app.Editor.DeleteAsync($"/api/bands/{id}")).StatusCode);
        (await app.Editor.DeleteAsync($"/api/concerts/{c.Id()}")).EnsureSuccessStatusCode();
        (await app.Editor.PutAsJsonAsync($"/api/bands/{id}/want", new { want = false })).EnsureSuccessStatusCode();
        Assert.NotNull(await FindAsync("On A Concert"));
        Assert.Equal(HttpStatusCode.NoContent, (await app.Editor.DeleteAsync($"/api/bands/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await app.Editor.DeleteAsync($"/api/bands/{id}")).StatusCode);
    }

    [Fact]
    public async Task It_needs_a_name_and_an_editor()
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await app.Editor.PostAsJsonAsync("/api/bands", new { name = " " })).StatusCode);
        var visitor = app.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.PostAsJsonAsync("/api/bands", new { name = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.PutAsJsonAsync("/api/bands/1/want", new { want = true })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.DeleteAsync("/api/bands/1")).StatusCode);
    }

    [Fact]
    public async Task Its_link_says_whether_theyve_been_seen()
    {
        var band = await AddBandAsync("Never Seen");
        Assert.Contains("Not seen live yet", await app.CreateClient().GetStringAsync($"/bands/{band.Id()}"));
        await AddBandAsync("Never Seen", wantToSee: true);
        Assert.Contains("On the list of bands to see", await app.CreateClient().GetStringAsync($"/bands/{band.Id()}"));
    }
}

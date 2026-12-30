using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Concerts.Api.Data;
using Concerts.Api.Import;
using Concerts.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Concerts.Api.Tests;

/// <summary>The other sites, as they answer, from FakeWeb.</summary>
public class LookupTests(EditorApp app) : IClassFixture<EditorApp>
{
    private const string AudioDb = "https://www.theaudiodb.com/api/v1/json/123/";
    private const string Setlist = "https://api.setlist.fm/rest/1.0/";

    private async Task<Band> LookUpAsync(string name)
    {
        await app.AddAsync(new { kind = "Concert", year = 2020, acts = new[] { new { band = name, role = "Headliner" } } });
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ConcertsDbContext>();
        var band = await db.Bands.FirstAsync(b => b.Name == name);
        await scope.ServiceProvider.GetRequiredService<BandMetadataService>().RefreshAsync(band);
        return band;
    }

    [Fact]
    public async Task A_band_gets_its_details_and_our_own_copies_of_its_pictures()
    {
        app.Web.Json($"{AudioDb}search.php?s=Full%20Band", """
            {"artists":[{"idArtist":"140892","strArtist":"Full Band","strGenre":"Metalcore","strCountry":"Boston,USA","intFormedYear":"2006",
             "strBiography":"From Boston.","strWebsite":"www.example.com","strMusicBrainzID":"d8f0f6ac-a0a7-47bd-9786-f9106d7bdd11",
             "strArtistThumb":"https://r2.theaudiodb.com/t.jpg","strArtistLogo":"https://r2.theaudiodb.com/l.png","strArtistFanart":"https://evil.example/a.jpg"}]}
            """);
        app.Web.Picture("https://r2.theaudiodb.com/t.jpg", TestPictures.Png(1600, 1600));
        app.Web.Picture("https://r2.theaudiodb.com/l.png", TestPictures.Png(100, 60, margin: 20));
        app.Web.Picture("https://evil.example/a.jpg", TestPictures.Png(10, 10));

        var b = await LookUpAsync("Full Band");
        Assert.Equal(("Boston, USA", 2006, "From Boston.", "https://www.example.com"), (b.Country, b.FormedYear, b.Bio, b.Website));
        Assert.Equal(["Metalcore"], b.Genres);
        Assert.NotNull(b.SyncedAt);
        Assert.Null(b.ArtUpdatedAt); // not one of the picture servers it may ask
        Assert.DoesNotContain(app.Web.Asked, u => u.Contains("evil.example"));

        var summary = (await app.CreateClient().GetFromJsonAsync<List<JsonElement>>("/api/bands"))!.Single(x => x.Str("name") == "Full Band");
        using var photo = SkiaSharp.SKBitmap.Decode(await app.CreateClient().GetByteArrayAsync(summary.Str("photoUrl")));
        Assert.Equal((800, 800), (photo.Width, photo.Height)); // shrunk
        using var logo = SkiaSharp.SKBitmap.Decode(await app.CreateClient().GetByteArrayAsync(summary.Str("logoUrl")));
        Assert.Equal((60, 20), (logo.Width, logo.Height)); // its margin gone
    }

    [Fact]
    public async Task Every_picture_of_a_band_is_offered_and_the_newest_wide_one_is_used()
    {
        app.Web.Json($"{AudioDb}search.php?s=Many%20Shoots", """
            {"artists":[{"idArtist":"77","strArtist":"Many Shoots","strArtistThumb":"https://r2.theaudiodb.com/m.jpg",
             "strArtistFanart":"https://r2.theaudiodb.com/old.jpg","strArtistFanart2":"https://evil.example/x.jpg","strArtistFanart3":"https://r2.theaudiodb.com/new.jpg"}]}
            """);
        app.Web.Json($"{AudioDb}artist.php?i=77", """
            {"artists":[{"idArtist":"77","strArtist":"Many Shoots","strArtistThumb":"https://r2.theaudiodb.com/m.jpg",
             "strArtistFanart":"https://r2.theaudiodb.com/old.jpg","strArtistFanart2":"https://evil.example/x.jpg","strArtistFanart3":"https://r2.theaudiodb.com/new.jpg"}]}
            """);
        app.Web.Picture("https://r2.theaudiodb.com/", TestPictures.Png(40, 20));
        var b = await LookUpAsync("Many Shoots");
        Assert.NotNull(b.ArtUpdatedAt);
        Assert.Contains(app.Web.Asked, u => u.EndsWith("/new.jpg"));
        Assert.DoesNotContain(app.Web.Asked, u => u.EndsWith("/old.jpg"));

        Assert.Equal(HttpStatusCode.Unauthorized, (await app.CreateClient().GetAsync($"/api/bands/{b.Id}/pictures")).StatusCode);
        var offered = await app.Editor.GetFromJsonAsync<JsonElement>($"/api/bands/{b.Id}/pictures");
        Assert.Equal(["https://r2.theaudiodb.com/old.jpg", "https://r2.theaudiodb.com/new.jpg"], offered.GetProperty("art").EnumerateArray().Select(x => x.GetString()!));
        Assert.Single(offered.GetProperty("photo").EnumerateArray());
    }

    [Fact]
    public async Task A_band_the_audio_db_lacks_gets_its_photo_from_deezer_by_exact_name()
    {
        app.Web.Json($"{AudioDb}search.php?s=Small%20Act", """{"artists":null}""");
        app.Web.Json("https://api.deezer.com/search/artist?q=Small%20Act", """
            {"data":[{"name":"Small Actors","picture_xl":"https://cdn-images.dzcdn.net/images/artist/no/1000x1000.jpg","nb_fan":9},
                     {"name":"small act","picture_xl":"https://cdn-images.dzcdn.net/images/artist/yes/1000x1000.jpg","nb_fan":5}]}
            """);
        app.Web.Picture("https://cdn-images.dzcdn.net/images/artist/yes/", TestPictures.Png(20, 20));
        var b = await LookUpAsync("Small Act");
        Assert.NotNull(b.PhotoUpdatedAt);
        Assert.Null(b.AudioDbId);
        Assert.NotNull(b.SyncedAt);
        Assert.DoesNotContain(app.Web.Asked, u => u.Contains("/artist/no/"));
    }

    [Fact]
    public async Task A_site_that_is_down_is_tried_again_later()
    {
        app.Web.Status($"{AudioDb}search.php?s=Later%20Band", HttpStatusCode.TooManyRequests);
        Assert.Null((await LookUpAsync("Later Band")).SyncedAt);
    }

    [Fact]
    public async Task What_you_typed_and_added_yourself_is_kept()
    {
        app.Web.Json($"{AudioDb}search.php?s=Kept%20Band", """{"artists":null}""");
        var b = await LookUpAsync("Kept Band");
        (await app.Editor.PutAsJsonAsync($"/api/bands/{b.Id}", new { name = "Kept Band", genres = new[] { "Mine" }, country = "Cluj, Romania" })).EnsureSuccessStatusCode();
        (await app.Editor.PutAsync($"/api/bands/{b.Id}/image/photo", new ByteArrayContent(TestPictures.Png(30, 30)))).EnsureSuccessStatusCode();
        app.Web.Json($"{AudioDb}search.php?s=Kept%20Band", """{"artists":[{"idArtist":"7","strArtist":"Kept Band","strGenre":"Theirs","strCountry":"X","strArtistThumb":"https://r2.theaudiodb.com/theirs.jpg"}]}""");
        app.Web.Picture("https://r2.theaudiodb.com/theirs.jpg", TestPictures.Png(50, 50));

        var after = await (await app.Editor.PostAsync($"/api/bands/{b.Id}/lookup", null)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Mine", after.Items("genres").Single().GetString());
        Assert.Equal("Cluj, Romania", after.Str("country"));
        using var photo = SkiaSharp.SKBitmap.Decode(await app.CreateClient().GetByteArrayAsync(after.Str("photoUrl")));
        Assert.Equal(30, photo.Width);
    }

    [Fact]
    public async Task Venues_come_with_an_address_and_a_capacity()
    {
        app.Web.Json("https://nominatim.openstreetmap.org/search?q=Rock%20City", """
            [{"osm_type":"node","osm_id":1,"lat":"1.5","lon":"2.5","type":"bus_stop","name":"Rock City","address":{"road":"Elsewhere"}},
             {"osm_type":"way","osm_id":100083900,"lat":"52.9560623","lon":"-1.1540253","type":"nightclub","name":"Rock City",
              "address":{"house_number":"8","road":"Talbot Street","city":"City of Nottingham","state":"England","postcode":"NG1 5GG","country":"United Kingdom","country_code":"gb"},
              "extratags":{"wikidata":"Q7354324","contact:website":"http://www.rock-city.co.uk/"}}]
            """);
        app.Web.Json("https://www.wikidata.org/w/api.php", """
            {"entities":{"Q7354324":{"claims":{"P1083":[{"rank":"normal","mainsnak":{"datavalue":{"value":{"amount":"+2450","unit":"1"}}}}]}}}}
            """);
        var venues = await app.Editor.GetFromJsonAsync<List<JsonElement>>("/api/lookup/venues?q=Rock%20City");
        var v = venues![0]; // the club, not the bus stop
        Assert.Equal(("8 Talbot Street", "Nottingham", "NG1 5GG", "GB"), (v.Str("street"), v.Str("city"), v.Str("postcode"), v.Str("countryCode")));
        Assert.Equal(2450, v.GetProperty("capacity").GetInt32());
        Assert.Equal("http://www.rock-city.co.uk/", v.Str("website"));

        // asked again, it's remembered
        var before = app.Web.Asked.Count(u => u.Contains("nominatim"));
        await app.Editor.GetAsync("/api/lookup/venues?q=rock%20city");
        Assert.Equal(before, app.Web.Asked.Count(u => u.Contains("nominatim")));
    }

    private static string SetJson(string id, string band, string songs = "") => $$$$"""
        {"id":"{{{{id}}}}","eventDate":"10-12-2025","artist":{"mbid":"","name":"{{{{band}}}}"},"url":"https://www.setlist.fm/setlist/x/2025/{{{{id}}}}.html",
         "venue":{"id":"6bd6ca6e","name":"Motorpoint Arena","city":{"name":"Nottingham","country":{"code":"GB","name":"United Kingdom"}}},
         "tour":{"name":"A Work Of Art"},"sets":{"set":[{{{{songs}}}}]}}
        """;

    [Fact]
    public async Task Finding_the_show_gives_its_date_venue_tour_and_openers()
    {
        app.Web.Json($"{Setlist}search/setlists?artistName=Show%20Band&year=2025&p=1",
            $$"""{"itemsPerPage":20,"page":1,"total":21,"setlist":[{{SetJson("aa1", "Show Band")}},{{SetJson("aa2", "Show Band Tribute")}}]}""");
        app.Web.Json($"{Setlist}search/setlists?venueId=6bd6ca6e&date=10-12-2025",
            $$"""{"itemsPerPage":20,"page":1,"total":4,"setlist":[{{SetJson("aa1", "Show Band")}},{{SetJson("b1", "TX2")}},{{SetJson("b2", "Creeper")}}]}""");

        var page = await app.Editor.GetFromJsonAsync<JsonElement>("/api/lookup/shows?band=Show%20Band&year=2025");
        var show = Assert.Single(page.Items("shows"));
        Assert.Equal(("2025-12-10", "Motorpoint Arena", "Nottingham", "A Work Of Art"), (show.Str("date"), show.Str("venue"), show.Str("city"), show.Str("tour")));
        Assert.True(page.GetProperty("more").GetBoolean());

        var night = await app.Editor.GetFromJsonAsync<List<JsonElement>>($"/api/lookup/same-night?venueId={show.Str("venueId")}&date={show.Str("date")}");
        Assert.Equal(["Show Band", "TX2", "Creeper"], night!.Select(s => s.Str("band")));
    }

    [Fact]
    public async Task Nothing_found_is_an_empty_page_and_down_is_said_so()
    {
        var none = await app.Editor.GetFromJsonAsync<JsonElement>("/api/lookup/shows?band=Nobody&year=2025"); // setlist.fm answers 404
        Assert.Empty(none.Items("shows"));
        app.Web.Status($"{Setlist}search/setlists?artistName=Down", HttpStatusCode.ServiceUnavailable);
        var down = await app.Editor.GetAsync("/api/lookup/shows?band=Down&year=2025");
        Assert.Equal(HttpStatusCode.BadGateway, down.StatusCode);
        Assert.Contains("setlist.fm isn", await down.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Songs_are_shown_to_anyone_and_never_saved()
    {
        const string songs = """{"song":[{"name":"Secret Song Title"},{"name":"Tape Intro","tape":true}]},{"encore":1,"song":[{"name":"Borrowed Tune","cover":{"name":"Somebody Else"}}]}""";
        app.Web.Json($"{Setlist}setlist/cc1", SetJson("cc1", "Songs Band", songs));
        var c = await app.AddAsync(new
        {
            kind = "Concert", date = "2025-12-10",
            acts = new[] { new { band = "Songs Band", role = "Headliner", setlistFmId = "cc1", setlistFmUrl = "https://www.setlist.fm/setlist/x/2025/cc1.html" } },
        });
        var set = await app.CreateClient().GetFromJsonAsync<JsonElement>($"/api/acts/{c.Items("acts")[0].Id()}/setlist");
        Assert.Equal("https://www.setlist.fm/setlist/x/2025/cc1.html", set.Str("url")); // the credit its terms ask for
        var list = set.Items("songs");
        Assert.Equal(["Secret Song Title", "Tape Intro", "Borrowed Tune"], list.Select(s => s.Str("name")));
        Assert.True(list[1].GetProperty("tape").GetBoolean());
        Assert.Equal(("Encore", "Somebody Else"), (list[2].Str("part"), list[2].Str("coverOf")));

        // look through every text column of every table for the song
        using var scope = app.Services.CreateScope();
        var conn = scope.ServiceProvider.GetRequiredService<ConcertsDbContext>().Database.GetDbConnection();
        await conn.OpenAsync();
        async Task<List<string>> Column(string sql)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            using var r = await cmd.ExecuteReaderAsync();
            var values = new List<string>();
            while (await r.ReadAsync()) values.Add(r.GetString(0));
            return values;
        }
        foreach (var table in await Column("SELECT name FROM sqlite_master WHERE type='table'"))
            foreach (var column in await Column($"SELECT name FROM pragma_table_info('{table}')"))
                Assert.Empty(await Column($"SELECT '{table}.{column}' FROM \"{table}\" WHERE CAST(\"{column}\" AS TEXT) LIKE '%Secret Song Title%'"));
    }

    [Fact]
    public async Task An_act_without_a_set_list_link_is_found_by_its_day()
    {
        app.Web.Json($"{Setlist}search/setlists?artistName=Day%20Band&date=10-12-2025", $$"""{"total":1,"setlist":[{{SetJson("dd1", "Day Band", """{"song":[{"name":"One"}]}""")}}]}""");
        var c = await app.AddAsync(new { kind = "Concert", date = "2025-12-10", acts = new[] { new { band = "Day Band", role = "Headliner" }, new { band = "Unlisted", role = "Opener" } } });
        var ids = c.Items("acts").Select(a => a.Id()).ToList();
        Assert.Single((await app.Editor.GetFromJsonAsync<JsonElement>($"/api/acts/{ids[0]}/setlist")).Items("songs"));
        Assert.Equal(HttpStatusCode.NoContent, (await app.Editor.GetAsync($"/api/acts/{ids[1]}/setlist")).StatusCode);
    }
}

public class NoKeyApp : EditorApp
{
    public override string SetlistFmKey => "";
}

public class NoSetlistKeyTests(NoKeyApp app) : IClassFixture<NoKeyApp>
{
    [Fact]
    public async Task Without_a_key_set_lists_are_off_and_nobody_is_asked()
    {
        Assert.False((await app.CreateClient().GetFromJsonAsync<JsonElement>("/api/lookup/status")).GetProperty("setlistFm").GetBoolean());
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await app.Editor.GetAsync("/api/lookup/shows?band=x&year=2025")).StatusCode);
        Assert.DoesNotContain(app.Web.Asked, u => u.Contains("setlist.fm"));
    }
}

public class SeedTests(TestApp app) : IClassFixture<TestApp>
{
    [Fact]
    public async Task Seeding_twice_adds_each_concert_once()
    {
        for (var run = 1; run <= 2; run++)
        {
            using var scope = app.Services.CreateScope();
            var (added, there) = await SeedData.AddAsync(scope.ServiceProvider.GetRequiredService<ConcertsDbContext>(), scope.ServiceProvider.GetRequiredService<ConcertWriter>());
            Assert.Equal(run == 1 ? (2, 0) : (0, 2), (added.Count, there.Count));
        }
        var all = await app.CreateClient().GetFromJsonAsync<List<JsonElement>>("/api/concerts");
        var ink = all!.Single(c => c.Str("title") == "Ice Nine Kills");
        Assert.Equal(["Ice Nine Kills", "TX2", "The Devil Wears Prada", "Creeper"], ink.BandNames());
        Assert.Equal(("2025-12-10", "NG1 1LA"), (ink.Str("date"), ink.GetProperty("venue").Str("postcode")));
        var gnr = all!.Single(c => c.Str("title") == "Guns N' Roses");
        Assert.Equal(["Guns N' Roses", "Rival Sons"], gnr.BandNames());
        Assert.Equal(("2025-06-23", "Villa Park"), (gnr.Str("date"), gnr.GetProperty("venue").Str("name")));
        // his to fill in: nobody made up a price or a rating
        Assert.All(all!, c => Assert.Equal((JsonValueKind.Null, JsonValueKind.Null), (c.GetProperty("ticketPrice").ValueKind, c.GetProperty("rating").ValueKind)));
    }
}

public class CoverFetcherTests
{
    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("10.0.0.5")]
    [InlineData("192.168.1.1")]
    [InlineData("169.254.169.254")]
    [InlineData("::1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("fd00::1")]
    [InlineData("64:ff9b::7f00:1")]
    public void Private_addresses_are_never_fetched(string ip) => Assert.False(CoverFetcher.IsPublic(IPAddress.Parse(ip)));

    [Theory]
    [InlineData("1.1.1.1")]
    [InlineData("2606:4700::1111")]
    public void Public_ones_are(string ip) => Assert.True(CoverFetcher.IsPublic(IPAddress.Parse(ip)));
}

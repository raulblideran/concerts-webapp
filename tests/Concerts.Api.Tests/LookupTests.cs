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
        app.Web.Picture("https://r2.theaudiodb.com/t.jpg", TestPictures.Photo(1600, 1600));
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
        Assert.Equal((1200, 1200), (photo.Width, photo.Height)); // shrunk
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
        app.Web.Picture("https://r2.theaudiodb.com/", TestPictures.Photo(40, 20));
        var b = await LookUpAsync("Many Shoots");
        Assert.NotNull(b.ArtUpdatedAt);
        Assert.Contains(app.Web.Asked, u => u.EndsWith("/new.jpg"));
        Assert.DoesNotContain(app.Web.Asked, u => u.EndsWith("/old.jpg"));

        Assert.Equal(HttpStatusCode.Unauthorized, (await app.CreateClient().GetAsync($"/api/bands/{b.Id}/pictures")).StatusCode);
        var offered = await app.Editor.GetFromJsonAsync<JsonElement>($"/api/bands/{b.Id}/pictures");
        Assert.Equal(["https://r2.theaudiodb.com/new.jpg", "https://r2.theaudiodb.com/old.jpg"], offered.Items("art").Select(x => x.Str("url")!));
        Assert.Equal("TheAudioDB", Assert.Single(offered.Items("photo")).Str("site"));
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

    [Theory]
    [InlineData("\"road\":\"Zig-a-Zag Allée Steps\"", null)] // Wembley Stadium's nearest "road"
    [InlineData("\"road\":\"Zig-a-Zag Allée Footpath\"", null)]
    [InlineData("\"road\":\"Burniston Road\"", "Burniston Road")]
    [InlineData("\"house_number\":\"3\",\"road\":\"Castle Steps\"", "3 Castle Steps")] // a real address
    public async Task A_path_isnt_a_venues_street(string address, string? street)
    {
        var name = $"Path Arena {Guid.NewGuid():N}";
        app.Web.Json($"https://nominatim.openstreetmap.org/search?q={Uri.EscapeDataString(name)}", $$"""
            [{"osm_type":"way","osm_id":5,"lat":"51.5","lon":"-0.2","type":"stadium","name":"{{name}}","address":{ {{address}},"city":"London","country_code":"gb"} }]
            """);
        var venues = await app.Editor.GetFromJsonAsync<List<JsonElement>>($"/api/lookup/venues?q={Uri.EscapeDataString(name)}");
        Assert.Equal(street, venues!.Single().GetProperty("street").GetString());
    }

    private const string Map = "https://nominatim.openstreetmap.org/search?q=";

    private static string OnMap(string name, string category, string type, string city, long id, string? road = null, string country = "gb") => $$"""
        {"osm_type":"way","osm_id":{{id}},"lat":"53.{{id}}","lon":"-2.{{id}}","category":"{{category}}","type":"{{type}}","name":"{{name}}",
         "address":{"city":"{{city}}","state":"England","country":"United Kingdom","country_code":"{{country}}"{{(road is null ? "" : $",\"road\":\"{road}\",\"postcode\":\"M1 1AA\"")}} },"extratags":{"website":"https://venue.example/{{id}}"} }
        """;

    /// <summary>Saves a concert there, and looks for the venue as the site does in the background.</summary>
    private async Task<JsonElement> PlaceAsync(string name, string? city = "Manchester", string? street = null, string? countryCode = "GB")
    {
        var c = await app.AddAsync(new { kind = "Concert", year = 2024, venue = new { name, city, street, country = "United Kingdom", countryCode }, acts = new[] { new { band = "Somebody", role = "Headliner" } } });
        return await LookForPlacesAsync(c.GetProperty("venue").Id());
    }

    private async Task<JsonElement> LookForPlacesAsync(int id)
    {
        using var scope = app.Services.CreateScope();
        var places = scope.ServiceProvider.GetRequiredService<VenuePlaces>();
        foreach (var v in await places.WaitingAsync()) await places.LookUpAsync(v);
        return (await app.CreateClient().GetFromJsonAsync<List<JsonElement>>("/api/venues"))!.Single(v => v.Id() == id);
    }

    private static long? PlaceOf(JsonElement venue) => venue.GetProperty("osmId").ValueKind == JsonValueKind.Null ? null : venue.GetProperty("osmId").GetInt64();

    [Fact]
    public async Task A_venue_saved_without_a_place_gets_one_by_itself()
    {
        // as OpenStreetMap had them on 1 January 2027: a new sponsor, no sponsor and the next town, and only the first part of the name
        app.Web.Json($"{Map}First%20Direct%20Arena%2C%20Leeds%2C%20United%20Kingdom", $"[{OnMap("First Direct Arena", "highway", "bus_stop", "Leeds", 100)},{OnMap("First Direct Bank Arena", "amenity", "theatre", "Leeds", 101, "Jacob Street")}]");
        app.Web.Json($"{Map}O2%20Victoria%20Warehouse%2C%20Manchester%2C%20United%20Kingdom", $"[{OnMap("Victoria Warehouse", "landuse", "retail", "Trafford", 102)}]");
        app.Web.Json($"{Map}Victoria%20Warehouse%2C%20Manchester%2C%20United%20Kingdom", $"[{OnMap("Victoria Warehouse", "landuse", "retail", "Trafford", 102)},{OnMap("Victoria Warehouse", "building", "yes", "Trafford", 103, "Trafford Wharf Road")}]");
        app.Web.Json($"{Map}Club%20Academy%2C%20University%20of%20Manchester%20Students%27%20Union%2C%20United%20Kingdom", "[]");
        app.Web.Json($"{Map}Club%20Academy%2C%20Manchester%2C%20United%20Kingdom", $"[{OnMap("Club Academy", "amenity", "events_venue", "Manchester", 104, "Oxford Road")}]");

        var arena = await PlaceAsync("First Direct Arena", "Leeds");
        Assert.Equal((101, "First Direct Arena", "Jacob Street", 53.101), (PlaceOf(arena), arena.Str("name"), arena.Str("street"), arena.GetProperty("latitude").GetDouble()));
        var warehouse = await PlaceAsync("O2 Victoria Warehouse");
        Assert.Equal((103, "O2 Victoria Warehouse", "Manchester", "Trafford Wharf Road"), (PlaceOf(warehouse), warehouse.Str("name"), warehouse.Str("city"), warehouse.Str("street")));
        var club = await PlaceAsync("Club Academy, University of Manchester Students' Union");
        Assert.Equal((104, "Club Academy, University of Manchester Students' Union", "https://venue.example/104"), (PlaceOf(club), club.Str("name"), club.Str("website")));
    }

    [Fact]
    public async Task Only_a_place_that_is_surely_the_venue_is_taken()
    {
        app.Web.Json($"{Map}Apollo%20Rooms%2C%20Manchester", $"[{OnMap("Apollo Rooms", "highway", "residential", "Manchester", 110)},{OnMap("Apollo Rooms", "amenity", "parking", "Manchester", 111)},{OnMap("Apollo", "amenity", "theatre", "Manchester", 112)},{OnMap("Apollo Rooms Dental Practice", "amenity", "dentist", "Manchester", 113)}]");
        Assert.Null(PlaceOf(await PlaceAsync("Apollo Rooms")));
        app.Web.Json($"{Map}Apollo%20Hall%2C%20Manchester", $"[{OnMap("Apollo Hall", "amenity", "theatre", "Manchester", 114, country: "us")}]");
        Assert.Null(PlaceOf(await PlaceAsync("Apollo Hall")));

        // no city, or only the city: there's nothing to be sure by, so nobody is asked
        var asked = app.Web.Asked.Count;
        Assert.Null(PlaceOf(await PlaceAsync("Village Hall", city: null)));
        Assert.Null(PlaceOf(await PlaceAsync("London", "London")));
        Assert.Equal(asked, app.Web.Asked.Count);
    }

    [Fact]
    public async Task A_venue_that_isnt_on_the_map_is_looked_for_once_until_its_name_changes()
    {
        app.Web.Json($"{Map}Secret%20Cellar%2C%20Manchester", "[]");
        app.Web.Json($"{Map}Known%20Cellar%2C%20Manchester", $"[{OnMap("Known Cellar", "amenity", "nightclub", "Manchester", 120, "Cellar Street")}]");
        var v = await PlaceAsync("Secret Cellar", street: "1 My Street");
        Assert.Null(PlaceOf(v));
        int Asked() => app.Web.Asked.Count(u => u.Contains("Cellar"));
        var before = Asked();
        await LookForPlacesAsync(v.Id());
        Assert.Equal(before, Asked());

        (await app.Editor.PutAsJsonAsync($"/api/venues/{v.Id()}", new { name = "Known Cellar", street = "1 My Street", city = "Manchester", country = "United Kingdom", countryCode = "GB" })).EnsureSuccessStatusCode();
        v = await LookForPlacesAsync(v.Id());
        Assert.Equal((120, "1 My Street", "M1 1AA"), (PlaceOf(v), v.Str("street"), v.Str("postcode"))); // what was typed stays

        // a map that isn't answering is asked again
        app.Web.Status($"{Map}Busy%20Cellar%2C%20Manchester", HttpStatusCode.TooManyRequests);
        var busy = await PlaceAsync("Busy Cellar");
        app.Web.Json($"{Map}Busy%20Cellar%2C%20Manchester", $"[{OnMap("Busy Cellar", "amenity", "nightclub", "Manchester", 121)}]");
        Assert.Equal((null, 121), (PlaceOf(busy), PlaceOf(await LookForPlacesAsync(busy.Id()))));
    }

    [Fact]
    public async Task A_name_with_a_comma_is_searched_by_its_first_part_too()
    {
        app.Web.Json($"{Map}Small%20Room%2C%20Big%20Union%2C%20Leeds", "[]");
        app.Web.Json($"{Map}Small%20Room%2C%20Leeds", $"[{OnMap("Small Room", "amenity", "events_venue", "Leeds", 130)}]");
        var found = await app.Editor.GetFromJsonAsync<List<JsonElement>>($"/api/lookup/venues?q={Uri.EscapeDataString("Small Room, Big Union, Leeds")}");
        Assert.Equal("Small Room", Assert.Single(found!).Str("name"));
        Assert.False(found![0].TryGetProperty("holdsPeople", out _)); // only for the site itself
    }

    private static string SetJson(string id, string band, string songs = "", string date = "10-12-2025", string tour = "A Work Of Art") => $$$$"""
        {"id":"{{{{id}}}}","eventDate":"{{{{date}}}}","artist":{"mbid":"","name":"{{{{band}}}}"},"url":"https://www.setlist.fm/setlist/x/2025/{{{{id}}}}.html",
         "venue":{"id":"6bd6ca6e","name":"Motorpoint Arena","city":{"name":"Nottingham","country":{"code":"GB","name":"United Kingdom"}}},
         "tour":{"name":"{{{{tour}}}}"},"sets":{"set":[{{{{songs}}}}]}}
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
    public async Task A_bands_shows_can_be_asked_for_by_country_with_no_year()
    {
        app.Web.Json($"{Setlist}search/setlists?artistName=Home%20Band&countryCode=GB&p=1",
            $$"""{"itemsPerPage":20,"page":1,"total":2,"setlist":[{{SetJson("hb1", "Home Band")}},{{SetJson("hb2", "Home Band", date: "05-07-2023", tour: "")}}]}""");
        var page = await app.Editor.GetFromJsonAsync<JsonElement>("/api/lookup/shows?band=Home%20Band&country=GB");
        Assert.Equal(["2025-12-10", "2023-07-05"], page.Items("shows").Select(s => s.Str("date")));
        Assert.False(page.GetProperty("more").GetBoolean());
        Assert.Equal(HttpStatusCode.BadRequest, (await app.Editor.GetAsync("/api/lookup/shows?band=Home%20Band&year=12")).StatusCode);
    }

    [Theory]
    [InlineData("Agree Band", "01-07-2023", "Loud", "09-07-2023", "Loud", "Loud")]
    [InlineData("Differ Band", "01-07-2023", "Loud", "09-07-2023", "Louder", null)]
    [InlineData("Far Band", "01-03-2023", "Loud", "09-07-2023", "Loud", null)]
    [InlineData("Last Band", "30-06-2023", "Loud", "01-07-2023", "Loud", null)] // the tour was over
    [InlineData("Unnamed Band", "01-07-2023", "", "09-07-2023", "", null)]
    public async Task A_night_with_no_tour_is_offered_the_one_the_shows_around_it_were_on(string band, string before, string tourBefore, string after, string tourAfter, string? offered)
    {
        app.Web.Json($"{Setlist}search/setlists?artistName={Uri.EscapeDataString(band)}&year=2023&p=1",
            $$"""{"itemsPerPage":20,"page":1,"total":3,"setlist":[{{SetJson("ar1", band, date: after, tour: tourAfter)}},{{SetJson("ar2", band, date: "05-07-2023", tour: "")}},{{SetJson("ar3", band, date: before, tour: tourBefore)}}]}""");
        var answer = await app.Editor.GetFromJsonAsync<JsonElement>($"/api/lookup/tour?band={Uri.EscapeDataString(band)}&date=2023-07-05");
        Assert.Equal(offered, answer.GetProperty("tour").GetString());
    }

    [Fact]
    public async Task The_shows_around_a_night_can_be_on_the_next_page()
    {
        app.Web.Json($"{Setlist}search/setlists?artistName=Busy%20Band&year=2023&p=1",
            $$"""{"itemsPerPage":20,"page":1,"total":22,"setlist":[{{SetJson("bb1", "Busy Band", date: "20-07-2023", tour: "Other")}},{{SetJson("bb2", "Busy Band", date: "07-07-2023", tour: "Loud")}}]}""");
        app.Web.Json($"{Setlist}search/setlists?artistName=Busy%20Band&year=2023&p=2",
            $$"""{"itemsPerPage":20,"page":2,"total":22,"setlist":[{{SetJson("bb3", "Busy Band", date: "03-07-2023", tour: "Loud")}},{{SetJson("bb4", "Busy Band", date: "01-05-2023", tour: "Older")}}]}""");
        var answer = await app.Editor.GetFromJsonAsync<JsonElement>("/api/lookup/tour?band=Busy%20Band&date=2023-07-05");
        Assert.Equal("Loud", answer.GetProperty("tour").GetString());
    }

    [Fact]
    public async Task Words_too_many_are_dropped_until_somebody_has_that_name()
    {
        app.Web.Json($"{Setlist}search/artists?artistName=puppet%20saga&", """{"total":3,"artist":[{"name":"Puppet Saga"},{"name":"Puppet Saga in Concert"},{"name":"Somebody Else"}]}""");
        // of the two that fit, only one ever played
        app.Web.Json($"{Setlist}search/setlists?artistName=Puppet%20Saga%20in%20Concert", $$"""{"total":1,"itemsPerPage":20,"setlist":[{{SetJson("p1", "Puppet Saga in Concert")}}]}""");
        var shows = await app.Editor.GetFromJsonAsync<JsonElement>("/api/lookup/shows?band=Puppet%20Saga%20Orchestra");
        Assert.Equal(["Puppet Saga in Concert"], shows.Items("similar").Select(n => n.GetString()));
        // the form tries one country first: nobody else is suggested for that
        var here = await app.Editor.GetFromJsonAsync<JsonElement>("/api/lookup/shows?band=Puppet%20Saga%20Orchestra&country=GB");
        Assert.Empty(here.Items("similar"));
        // and while it's being typed, when Deezer has nobody like it
        app.Web.Json("https://api.deezer.com/search/artist", """{"data":[{"id":1,"name":"Somebody Popular","nb_fan":9999}]}""");
        var bands = await app.Editor.GetFromJsonAsync<List<JsonElement>>("/api/lookup/bands?q=puppet%20saga%20orch");
        Assert.Equal(["Puppet Saga", "Puppet Saga in Concert"], bands!.Select(b => b.Str("name")));
    }

    [Theory]
    [InlineData("Avatar: The Last Airbender Orchestra", "avatar the last airbender orchestra|avatar the last airbender|avatar the last")]
    [InlineData("Lord of the Rings in Concert", "lord of the rings in concert|lord of the rings")]
    [InlineData("Avatar: The Last Airbender In Concert - The 20th Anniversary Tour", "avatar the last airbender in concert the 20th anniversary tour|avatar the last airbender the 20th|avatar the last airbender|avatar the last")]
    [InlineData("Creeper", "creeper")]
    [InlineData("Live", "live")]
    public void A_name_is_shortened_word_by_word(string typed, string tries) => Assert.Equal(tries, string.Join('|', Names.Shorter(typed)));

    [Fact]
    public async Task Of_several_with_one_name_the_best_known_is_suggested()
    {
        app.Web.Json("https://api.deezer.com/search/artist?q=samename", """{"data":[{"id":1,"name":"Samename","nb_fan":3},{"id":2,"name":"SameName","nb_fan":900},{"id":3,"name":"Samename Two","nb_fan":5}]}""");
        var bands = await app.Editor.GetFromJsonAsync<List<JsonElement>>("/api/lookup/bands?q=samename");
        Assert.Equal(["SameName", "Samename Two"], bands!.Select(b => b.Str("name")));
    }

    [Theory]
    [InlineData("holly", "Hollywood Vampires", true)]
    [InlineData("vampires holly", "Hollywood Vampires", true)]
    [InlineData("metalica", "Metallica", true)]
    [InlineData("guns n ros", "Guns N' Roses", true)]
    [InlineData("motorh", "Motörhead", true)]
    [InlineData("black sabath", "Black Sabbath", true)]
    [InlineData("avatar the last", "Avatar The Last Airbender", true)]
    [InlineData("avatar the last", "Dirty Shirt", false)]
    [InlineData("avatar the last", "The Last Dinner Party", false)]
    [InlineData("tx2", "TX", false)]
    public void Suggested_bands_look_like_what_was_typed(string typed, string name, bool suits) => Assert.Equal(suits, Names.Suits(typed, name));

    [Fact]
    public async Task Close_names_are_offered_when_nobody_has_exactly_that_one()
    {
        app.Web.Json($"{Setlist}search/setlists?artistName=Cartoon%3A%20The%20Show&p=1",
            $$"""{"itemsPerPage":20,"page":1,"total":3,"setlist":[{{SetJson("cl1", "Cartoon the Show in Concert")}},{{SetJson("cl2", "Cartoon the Show in Concert")}},{{SetJson("cl3", "Showtime")}}]}""");
        var page = await app.Editor.GetFromJsonAsync<JsonElement>("/api/lookup/shows?band=Cartoon%3A%20The%20Show");
        Assert.Empty(page.Items("shows"));
        Assert.Equal(["Cartoon the Show in Concert"], page.Items("similar").Select(n => n.GetString()));

        app.Web.Json($"{Setlist}search/setlists?artistName=Real%20Band&p=1",
            $$"""{"itemsPerPage":20,"page":1,"total":2,"setlist":[{{SetJson("cl4", "Real Band")}},{{SetJson("cl5", "Real Band Tribute")}}]}""");
        Assert.Empty((await app.Editor.GetFromJsonAsync<JsonElement>("/api/lookup/shows?band=Real%20Band")).Items("similar")); // it's there: no tribute bands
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

    [Fact]
    public async Task A_band_listed_twice_in_a_day_shows_the_set_with_the_songs()
    {
        // Creeper at Download 2026: a DJ set with no songs listed came first
        app.Web.Json($"{Setlist}search/setlists?artistName=Twice%20Band&date=10-12-2025",
            $$"""{"total":2,"setlist":[{{SetJson("tw1", "Twice Band")}},{{SetJson("tw2", "Twice Band", """{"song":[{"name":"One"},{"name":"Two"}]}""")}}]}""");
        var c = await app.AddAsync(new { kind = "Concert", date = "2025-12-10", acts = new[] { new { band = "Twice Band", role = "Headliner" } } });
        var set = await app.Editor.GetFromJsonAsync<JsonElement>($"/api/acts/{c.Items("acts")[0].Id()}/setlist");
        Assert.Equal(2, set.Items("songs").Count());
        Assert.EndsWith("tw2.html", set.Str("url"));
    }
}

/// <summary>Which of a band's pictures is used, and choosing another.</summary>
public class BandPictureTests(EditorApp app) : IClassFixture<EditorApp>
{
    private const string Wikidata = "https://www.wikidata.org/w";
    private const string Commons = "https://commons.wikimedia.org/w/api.php?format=json&action=query";
    private const string Thumbs = "https://thumb.wikimedia.org/wikipedia/commons/thumb/1/1a";

    private static string AppleArt(string name, int w, int h) =>
        JsonSerializer.Serialize(new { dictionary = new { width = w, height = h, url = $"https://is1-ssl.mzstatic.com/image/thumb/{name}/{{w}}x{{h}}{{c}}.{{f}}" } });

    private void Apple(string id, string header) => app.Web.Json($"https://music.apple.com/gb/artist/{id}",
        """<html><script type="application/json" id="serialized-server-data">{"data":[{"data":{"sections":[{"items":[HEADER]}]}}]}</script></html>""".Replace("HEADER", header));

    private static string CommonsFiles(params (string Title, string Taken)[] files) => JsonSerializer.Serialize(new
    {
        query = new
        {
            pages = files.Select((f, i) => new
            {
                index = i + 1, title = $"File:{f.Title}.jpg",
                imageinfo = new[]
                {
                    new
                    {
                        width = 4000, height = 2600, mime = "image/jpeg",
                        thumburl = $"{Thumbs}/{i + 1}.jpg/1920px-{i + 1}.jpg?utm_source=x", descriptionurl = $"https://commons.wikimedia.org/wiki/File:{i + 1}.jpg",
                        extmetadata = new { DateTimeOriginal = new { value = $"{f.Taken} 21:10:33" }, Artist = new { value = "<a href='x'>Pat O&#39;Lens</a>" }, LicenseShortName = new { value = "CC BY-SA 4.0" } },
                    },
                },
            }).ToDictionary(p => p.index.ToString()),
        },
    });

    private void WikidataHas(string mbid, string id, params (string Property, string Value)[] claims)
    {
        app.Web.Json($"{Wikidata}/api.php?format=json&action=query&list=search&srlimit=1&srsearch=haswbstatement%3AP434%3D{mbid}", JsonSerializer.Serialize(new { query = new { search = new[] { new { title = id } } } }));
        var each = claims.ToDictionary(c => c.Property, c => new[] { new { rank = "normal", mainsnak = new { datavalue = new { value = c.Value } } } });
        app.Web.Json($"{Wikidata}iki/Special:EntityData/{id}.json", JsonSerializer.Serialize(new { entities = new Dictionary<string, object> { [id] = new { claims = each } } }));
    }

    private async Task<Band> LookUpAsync(string name, string? mbid = null, string? date = null, string? venue = null)
    {
        await app.AddAsync(new { kind = "Concert", year = date is null ? 2020 : (int?)null, date, venue = venue is null ? null : new { name = venue }, acts = new[] { new { band = name, role = "Headliner", musicBrainzId = mbid } } });
        using var scope = app.Services.CreateScope();
        var band = await scope.ServiceProvider.GetRequiredService<ConcertsDbContext>().Bands.FirstAsync(b => b.Name == name);
        await scope.ServiceProvider.GetRequiredService<BandMetadataService>().RefreshAsync(band);
        return band;
    }

    private async Task<Dictionary<BandImageKind, BandImage>> KeptAsync(int id)
    {
        using var scope = app.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ConcertsDbContext>().BandImages.AsNoTracking().Where(i => i.BandId == id).ToDictionaryAsync(i => i.Kind);
    }

    [Fact]
    public async Task The_wide_picture_is_from_the_night_you_were_there_and_credits_its_photographer()
    {
        const string mbid = "11111111-aaaa-4bbb-8ccc-000000000001";
        WikidataHas(mbid, "Q501", ("P2850", "501"), ("P2722", "601"), ("P373", "Night Band"), ("P154", "Night Band.svg"));
        Apple("501", $$"""{"artwork":{{AppleArt("AMC/night", 3000, 3000)}},"wideArtwork":{{AppleArt("AMC/wide", 4320, 2160)}},"artistLogo":{{AppleArt("AMC/logo", 1000, 500)}}}""");
        app.Web.Picture("https://is1-ssl.mzstatic.com/", TestPictures.Photo(900, 900));
        app.Web.Picture("https://is1-ssl.mzstatic.com/image/thumb/AMC/logo/", TestPictures.Png(100, 60, margin: 20));
        // newest first: their aeroplane, a newer night elsewhere, then the night itself
        app.Web.Json(Commons, CommonsFiles(("Boeing 767", "2025-06-23"), ("Night Band in Oslo", DateTime.UtcNow.ToString("yyyy-MM-dd")), ("DSC1 Night Band - Villa Park", "2025-06-23")));
        app.Web.Picture(Thumbs, TestPictures.Photo(1920, 1280));

        var b = await LookUpAsync("Night Band", mbid, "2025-06-23", "Villa Park");
        Assert.NotNull(b.SyncedAt);
        var kept = await KeptAsync(b.Id);
        Assert.Equal("https://is1-ssl.mzstatic.com/image/thumb/AMC/night/1600x1600bb.jpg", kept[BandImageKind.Photo].SourceUrl);
        Assert.Equal("https://is1-ssl.mzstatic.com/image/thumb/AMC/logo/1000x500bb.png", kept[BandImageKind.Logo].SourceUrl);
        Assert.Equal($"{Thumbs}/3.jpg/1920px-3.jpg", kept[BandImageKind.Art].SourceUrl);
        Assert.DoesNotContain(app.Web.Asked, u => u.Contains("itunes.apple.com/search") && u.Contains("Night%20Band")); // its id was known

        var page = await app.CreateClient().GetFromJsonAsync<JsonElement>($"/api/bands/{b.Id}");
        var credit = Assert.Single(page.Items("credits"));
        Assert.Equal(("Art", "Pat O'Lens, CC BY-SA 4.0", "https://commons.wikimedia.org/wiki/File:3.jpg"), (credit.Str("kind"), credit.Str("text"), credit.Str("url")));

        var offered = await app.Editor.GetFromJsonAsync<JsonElement>($"/api/bands/{b.Id}/pictures");
        Assert.Equal(["Wikimedia Commons", "Apple Music", "Wikimedia Commons"], offered.Items("art").Select(x => x.Str("site")));
        Assert.EndsWith("/500px-3.jpg", offered.Items("art")[0].Str("small"));
    }

    [Fact]
    public async Task A_logo_on_a_plain_background_is_no_photo_when_there_is_another()
    {
        app.Web.Json("https://itunes.apple.com/search?entity=musicArtist&country=GB&limit=10&term=Plain%20Band", """{"results":[{"artistName":"Plain Bandits","artistId":700},{"artistName":"Plain Band","artistId":701},{"artistName":"PLAIN BAND","artistId":702}]}""");
        Apple("701", $$"""{"artwork":{{AppleArt("Music112/album", 3000, 3000)}}}"""); // another band of that name, with only a record's cover
        Apple("702", $$"""{"artwork":{{AppleArt("AMC/plain", 2400, 2400)}}}""");
        app.Web.Picture("https://is1-ssl.mzstatic.com/image/thumb/AMC/plain/", TestPictures.Png(300, 300));
        var alone = await LookUpAsync("Plain Band");
        Assert.Contains("/AMC/plain/", (await KeptAsync(alone.Id))[BandImageKind.Photo].SourceUrl);
        Assert.DoesNotContain(app.Web.Asked, u => u.Contains("/artist/700") || u.Contains("Music112"));

        app.Web.Json("https://api.deezer.com/search/artist?q=Plain%20Band", """{"data":[{"name":"Plain Band","picture_xl":"https://cdn-images.dzcdn.net/images/artist/pb/1000x1000-000000-80-0-0.jpg"}]}""");
        app.Web.Picture("https://cdn-images.dzcdn.net/images/artist/pb/1400x1400-", TestPictures.Photo(300, 300));
        (await app.Editor.PostAsync($"/api/bands/{alone.Id}/lookup", null)).EnsureSuccessStatusCode();
        Assert.Contains("dzcdn.net", (await KeptAsync(alone.Id))[BandImageKind.Photo].SourceUrl);
    }

    [Fact]
    public async Task A_busy_site_leaves_the_rest_and_is_asked_again_later()
    {
        const string mbid = "11111111-aaaa-4bbb-8ccc-000000000002";
        app.Web.Json($"{Wikidata}/api.php?format=json&action=query&list=search&srlimit=1&srsearch=haswbstatement%3AP434%3D{mbid}", """{"error":{"code":"search-too-busy","info":"Search is currently too busy."}}""");
        app.Web.Json("https://api.deezer.com/search/artist?q=Busy%20Band", """{"data":[{"name":"Busy Band","picture_xl":"https://cdn-images.dzcdn.net/images/artist/busy/1000x1000-x.jpg"}]}""");
        app.Web.Picture("https://cdn-images.dzcdn.net/images/artist/busy/", TestPictures.Photo(50, 50));
        var b = await LookUpAsync("Busy Band", mbid);
        Assert.NotNull(b.PhotoUpdatedAt);
        Assert.Null(b.SyncedAt);
    }

    [Fact]
    public async Task A_chosen_picture_is_kept_and_only_comes_from_the_sites_offered()
    {
        var b = await LookUpAsync("Chosen Band");
        var url = $"/api/bands/{b.Id}/image/logo/choose";
        app.Web.Picture("https://is1-ssl.mzstatic.com/image/thumb/chosen/", TestPictures.Png(80, 50, margin: 10));
        var choice = new { url = "https://is1-ssl.mzstatic.com/image/thumb/chosen/1.png", credit = "Pat", page = "https://commons.wikimedia.org/wiki/File:1.png" };
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.CreateClient().PostAsJsonAsync(url, choice)).StatusCode);
        foreach (var bad in new object[]
        {
            new { url = "https://evil.example/1.png" }, new { url = "http://is1-ssl.mzstatic.com/1.png" }, new { url = "https://mzstatic.com.evil.example/1.png" }, new { },
            choice with { page = "javascript:alert(1)" }, choice with { credit = new string('x', 201) }, new { url = "https://r2.theaudiodb.com/gone.png" },
        })
            Assert.Equal(HttpStatusCode.BadRequest, (await app.Editor.PostAsJsonAsync(url, bad)).StatusCode);
        Assert.DoesNotContain(app.Web.Asked, u => u.Contains("evil.example"));

        var after = await (await app.Editor.PostAsJsonAsync(url, choice)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Pat", Assert.Single(after.Items("credits")).Str("text"));
        Assert.Null((await KeptAsync(b.Id))[BandImageKind.Logo].SourceUrl); // yours: a lookup leaves it
        // your own file in its place has no credit
        after = await (await app.Editor.PutAsync($"/api/bands/{b.Id}/image/logo", new ByteArrayContent(TestPictures.Png(30, 30)))).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Empty(after.Items("credits"));
        after = await (await app.Editor.DeleteAsync($"/api/bands/{b.Id}/image/logo")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(JsonValueKind.Null, after.GetProperty("logoUrl").ValueKind);
    }
}

/// <summary>The logos of tours and festivals.</summary>
public class EventLogoTests(EditorApp app) : IClassFixture<EditorApp>
{
    private const string Wikidata = "https://www.wikidata.org/w/api.php?format=json&action=";
    private const string Commons = "https://commons.wikimedia.org/w/api.php?format=json&action=query&titles=File%3A";
    private const string Tour = "Q1573906", Festival = "Q868557", Film = "Q11424";

    private void WikidataFinds(string name, params (string Id, string Label, string Type, string? Logo, string? By)[] found)
    {
        app.Web.Json($"{Wikidata}wbsearchentities&type=item&language=en&uselang=en&limit=10&search={Uri.EscapeDataString(name)}",
            JsonSerializer.Serialize(new { search = found.Select(f => new { id = f.Id, label = f.Label, match = new { type = "label", text = f.Label } }) }));
        static object[] Claim(object? value) => value is null ? [] : [new { rank = "normal", mainsnak = new { datavalue = new { value } } }];
        app.Web.Json($"{Wikidata}wbgetentities&props=claims&ids={found[0].Id}", JsonSerializer.Serialize(new
        {
            entities = found.ToDictionary(f => f.Id, f => new { claims = new { P31 = Claim(new { id = f.Type }), P154 = Claim(f.Logo), P175 = Claim(f.By is null ? null : new { id = f.By }) } }),
        }));
    }

    private void CommonsHas(string file, string licence = "Public domain")
    {
        var url = $"https://thumb.wikimedia.org/wikipedia/commons/thumb/9/99/{file}/1280px-{file}.png";
        app.Web.Json($"{Commons}{file}", JsonSerializer.Serialize(new
        {
            query = new { pages = new Dictionary<string, object> { ["1"] = new { title = $"File:{file}", imageinfo = new[] { new { width = 400, height = 100, mime = "image/svg+xml", thumburl = url, extmetadata = new { LicenseShortName = new { value = licence } } } } } } },
        }));
        app.Web.Picture(url, TestPictures.Png(100, 60, margin: 10));
    }

    private async Task<JsonElement> LookUpAsync(JsonElement concert)
    {
        using var scope = app.Services.CreateScope();
        var logos = scope.ServiceProvider.GetRequiredService<EventLogos>();
        foreach (var e in await logos.WaitingAsync()) await logos.LookUpAsync(e);
        return await app.CreateClient().GetFromJsonAsync<JsonElement>($"/api/concerts/{concert.Id()}");
    }

    private Task<JsonElement> AddFestivalAsync(string name, int year = 2024) =>
        app.AddAsync(new { kind = "Festival", festival = name, year, acts = new[] { new { band = "Somebody", role = "Headliner" } } });

    private Task<JsonElement> AddTourAsync(string name, string band) =>
        app.AddAsync(new { kind = "Concert", tour = name, year = 2024, acts = new[] { new { band, role = "Headliner" } } });

    [Fact]
    public async Task A_festival_gets_its_logo_and_not_a_films_of_the_same_name()
    {
        WikidataFinds("Loud Field", ("Q900", "Loud Field", Film, "Film.svg", null), ("Q901", "Loud Field", Festival, "LoudField.svg", null), ("Q902", "Loud Field Bridge", Festival, "Bridge.svg", null));
        CommonsHas("Film.svg");
        CommonsHas("LoudField.svg");
        var c = await LookUpAsync(await AddFestivalAsync("Loud Field"));
        var link = c.GetProperty("festival").Str("logoUrl")!;
        var resp = await app.CreateClient().GetAsync(link);
        Assert.Equal((HttpStatusCode.OK, "image/webp"), (resp.StatusCode, resp.Content.Headers.ContentType?.MediaType));
        Assert.Contains("immutable", resp.Headers.CacheControl?.ToString());
        Assert.DoesNotContain(app.Web.Asked, u => u.Contains("Film.svg"));
        // the next year has it at once
        Assert.Equal(link, (await AddFestivalAsync("Loud Field", 2025)).GetProperty("festival").Str("logoUrl"));
    }

    [Fact]
    public async Task A_tours_logo_has_to_be_that_bands_and_free_to_use()
    {
        app.Web.Json($"{Wikidata}wbgetentities&props=claims%7Clabels&languages=en&ids=Q910", """{"entities":{"Q910":{"labels":{"en":{"value":"The Right Band"}},"claims":{}}}}""");
        foreach (var (name, file, licence) in new[] { ("Round Again", "Round.svg", "Public domain"), ("Once More", "More.svg", "CC BY-SA 4.0") })
        {
            WikidataFinds(name, ("Q92" + name.Length, $"{name} World Tour", Tour, file, "Q910"));
            CommonsHas(file, licence);
        }
        Assert.NotNull((await LookUpAsync(await AddTourAsync("Round Again", "The Right Band"))).GetProperty("tour").Str("logoUrl"));
        Assert.Null((await LookUpAsync(await AddTourAsync("Round Again", "Another Band"))).GetProperty("tour").Str("logoUrl"));
        Assert.Null((await LookUpAsync(await AddTourAsync("Once More", "The Right Band"))).GetProperty("tour").Str("logoUrl"));
    }

    [Fact]
    public async Task Your_own_logo_stays_and_so_does_having_none()
    {
        WikidataFinds("Quiet Field", ("Q930", "Quiet Field", Festival, "Quiet.svg", null));
        CommonsHas("Quiet.svg");
        var c = await AddFestivalAsync("Quiet Field");
        var address = $"/api/festivals/{c.GetProperty("festival").Id()}/logo";
        Assert.Equal(HttpStatusCode.NotFound, (await app.CreateClient().GetAsync(address)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.CreateClient().PutAsync(address, new ByteArrayContent(TestPictures.Png(9, 9)))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.CreateClient().DeleteAsync(address)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await app.Editor.PutAsync(address, new StringContent("<svg/>"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await app.Editor.PutAsync("/api/tours/99999/logo", new ByteArrayContent(TestPictures.Png(9, 9)))).StatusCode);

        var put = await app.Editor.PutAsync(address, new ByteArrayContent(TestPictures.Png(80, 40, margin: 5)));
        var mine = (await put.Content.ReadFromJsonAsync<JsonElement>()).Str("logoUrl");
        Assert.Equal(mine, (await LookUpAsync(c)).GetProperty("festival").Str("logoUrl"));

        Assert.Null((await (await app.Editor.DeleteAsync(address)).Content.ReadFromJsonAsync<JsonElement>()).Str("logoUrl"));
        Assert.Null((await LookUpAsync(c)).GetProperty("festival").Str("logoUrl"));
        Assert.DoesNotContain(app.Web.Asked, u => u.Contains("Quiet"));
    }

    [Fact]
    public async Task A_logo_goes_with_the_last_concert_of_its_festival()
    {
        var c = await AddFestivalAsync("Last Field");
        var id = c.GetProperty("festival").Id();
        await app.Editor.PutAsync($"/api/festivals/{id}/logo", new ByteArrayContent(TestPictures.Png(80, 40, margin: 5)));
        await app.Editor.DeleteAsync($"/api/concerts/{c.Id()}");
        using var scope = app.Services.CreateScope();
        Assert.False(await scope.ServiceProvider.GetRequiredService<ConcertsDbContext>().EventLogos.AnyAsync(l => l.FestivalId == id));
    }

    [Fact]
    public async Task A_site_that_is_down_is_asked_again_later()
    {
        app.Web.Status($"{Wikidata}wbsearchentities&type=item&language=en&uselang=en&limit=10&search=Busy%20Field", HttpStatusCode.TooManyRequests);
        await LookUpAsync(await AddFestivalAsync("Busy Field"));
        using var scope = app.Services.CreateScope();
        Assert.Null((await scope.ServiceProvider.GetRequiredService<ConcertsDbContext>().Festivals.SingleAsync(f => f.Name == "Busy Field")).LogoLookedUpAt);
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
    public async Task Picked_pictures_are_added_and_never_replace_your_own()
    {
        await using var own = new TestApp();
        own.CreateClient();
        using var scope = own.Services.CreateScope();
        var (db, meta) = (scope.ServiceProvider.GetRequiredService<ConcertsDbContext>(), scope.ServiceProvider.GetRequiredService<BandMetadataService>());
        await SeedData.AddAsync(db, scope.ServiceProvider.GetRequiredService<ConcertWriter>());
        Assert.Empty(await SeedData.AddPicturesAsync(db, meta)); // nothing answers: left to the lookup

        own.Web.Picture("https://thumb.wikimedia.org/", TestPictures.Photo(60, 40));
        await meta.SetOwnAsync(await db.Bands.FirstAsync(b => b.Name == "Creeper"), BandImageKind.Art, TestPictures.Png(20, 20));
        Assert.Equal(["Guns N' Roses", "Ice Nine Kills", "Rival Sons", "Linkin Park"], await SeedData.AddPicturesAsync(db, meta));
        Assert.Empty(await SeedData.AddPicturesAsync(db, meta)); // they're yours now
        Assert.All(await db.BandImages.Where(i => i.Band.Name != "Creeper").ToListAsync(), i => Assert.Contains("CC BY", i.Credit));
    }

    [Fact]
    public async Task The_first_tours_get_their_lettering_and_keep_yours()
    {
        await using var own = new TestApp();
        own.CreateClient();
        using var scope = own.Services.CreateScope();
        var (db, logos) = (scope.ServiceProvider.GetRequiredService<ConcertsDbContext>(), scope.ServiceProvider.GetRequiredService<EventLogos>());
        await SeedData.AddAsync(db, scope.ServiceProvider.GetRequiredService<ConcertWriter>());
        await logos.SetOwnAsync(await db.Tours.FirstAsync(t => t.Name == "A Work Of Art"), TestPictures.Png(20, 20, margin: 2));
        Assert.StartsWith("Because What You Want", Assert.Single(await SeedData.AddLogosAsync(db, logos)));
        Assert.Empty(await SeedData.AddLogosAsync(db, logos));
    }

    [Fact]
    public async Task Seeding_twice_adds_each_concert_once()
    {
        for (var run = 1; run <= 2; run++)
        {
            using var scope = app.Services.CreateScope();
            var (added, there) = await SeedData.AddAsync(scope.ServiceProvider.GetRequiredService<ConcertsDbContext>(), scope.ServiceProvider.GetRequiredService<ConcertWriter>());
            Assert.Equal(run == 1 ? (3, 0) : (0, 3), (added.Count, there.Count));
        }
        var all = await app.CreateClient().GetFromJsonAsync<List<JsonElement>>("/api/concerts");
        var ink = all!.Single(c => c.Str("title") == "Ice Nine Kills");
        Assert.Equal(["Ice Nine Kills", "TX2", "The Devil Wears Prada", "Creeper"], ink.BandNames());
        Assert.Equal(("2025-12-10", "NG1 1LA"), (ink.Str("date"), ink.GetProperty("venue").Str("postcode")));
        var gnr = all!.Single(c => c.Str("title") == "Guns N' Roses");
        Assert.Equal(["Guns N' Roses", "Rival Sons"], gnr.BandNames());
        Assert.Equal(("2025-06-23", "Villa Park"), (gnr.Str("date"), gnr.GetProperty("venue").Str("name")));
        var download = all!.Single(c => c.Str("kind") == "Festival");
        Assert.Equal(("Download Festival 2026", 13), (download.Str("title"), download.BandNames().Count()));
        Assert.All(download.GetProperty("acts").EnumerateArray(), a => Assert.StartsWith("2026-06-1", a.Str("day")));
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

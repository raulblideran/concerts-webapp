using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Concerts.Api.Data;
using Concerts.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Concerts.Api.Tests;

public class ConcertTests(EditorApp app) : IClassFixture<EditorApp>
{
    private static object Act(string band, string role = "Opener", decimal? rating = null) => new { band, role, rating };

    private static object Night(string headliner, string date, params string[] openers) => new
    {
        kind = "Concert", date,
        acts = openers.Select(o => Act(o)).Prepend(Act(headliner, "Headliner")),
    };

    private T Db<T>(Func<ConcertsDbContext, T> read)
    {
        using var scope = app.Services.CreateScope();
        return read(scope.ServiceProvider.GetRequiredService<ConcertsDbContext>());
    }

    [Fact]
    public async Task A_concert_has_any_number_of_openers_in_order_each_with_its_own_rating()
    {
        var c = await app.AddAsync(new
        {
            kind = "Concert", date = "2025-12-10", tour = "A Work Of Art", ticketPrice = 53.60, rating = 9.5, companions = new[] { "Ana", " ana ", "Mihai" }, notes = "  Loud  ",
            venue = new { name = "Motorpoint Arena", city = "Nottingham", countryCode = "gb" },
            acts = new[] { Act("Order Headliner", "Headliner", 11), Act("Order One", rating: 6), Act("Order Two", rating: 7.5m), Act("Order Three"), Act("Order Four", rating: 0) },
        });
        Assert.Equal("Order Headliner", c.Str("title"));
        Assert.Equal(["Order Headliner", "Order One", "Order Two", "Order Three", "Order Four"], c.BandNames());
        Assert.Equal([11m, 6m, 7.5m, null, 0m], c.Items("acts").Select(a => a.GetProperty("rating") is { ValueKind: JsonValueKind.Number } r ? r.GetDecimal() : (decimal?)null));
        Assert.Equal(2025, c.GetProperty("year").GetInt32());
        Assert.Equal(53.60m, c.GetProperty("ticketPrice").GetDecimal());
        Assert.Equal("GBP", c.Str("currency"));
        Assert.Equal("GB", c.GetProperty("venue").Str("countryCode"));
        Assert.Equal("A Work Of Art", c.GetProperty("tour").Str("name"));
        Assert.Equal(["Ana", "Mihai"], c.Items("companions").Select(x => x.GetString()));
        Assert.Equal("Loud", c.Str("notes"));

        // the same from the list, for anyone
        var listed = (await app.CreateClient().GetFromJsonAsync<List<JsonElement>>("/api/concerts"))!.Single(x => x.Id() == c.Id());
        Assert.Equal(c.BandNames(), listed.BandNames());
    }

    [Fact]
    public async Task Openers_can_be_reordered_rated_added_and_removed()
    {
        var c = await app.AddAsync(Night("Edit Head", "2024-03-01", "Edit A", "Edit B", "Edit C"));
        var acts = c.Items("acts");
        var saved = await app.Editor.PutAsJsonAsync($"/api/concerts/{c.Id()}", new
        {
            kind = "Concert", date = "2024-03-02",
            acts = new object[]
            {
                new { id = acts[0].Id(), band = "Edit Head", role = "Headliner" },
                new { id = acts[3].Id(), band = "Edit C", role = "Opener", rating = 8 },
                new { band = "Edit New", role = "Opener" },
                new { id = acts[1].Id(), band = "Edit A", role = "Opener" },
            },
        });
        saved.EnsureSuccessStatusCode();
        var after = await app.Editor.GetFromJsonAsync<JsonElement>($"/api/concerts/{c.Id()}");
        Assert.Equal(["Edit Head", "Edit C", "Edit New", "Edit A"], after.BandNames());
        Assert.Equal(acts[3].Id(), after.Items("acts")[1].Id()); // the same record, moved
        Assert.Equal(8m, after.Items("acts")[1].GetProperty("rating").GetDecimal());
        Assert.Equal("2024-03-02", after.Str("date"));
        // nobody else has Edit B, so it's gone
        Assert.False(Db(db => db.Bands.Any(b => b.Name == "Edit B")));
    }

    [Fact]
    public async Task A_band_is_one_band_however_often_and_however_it_is_spelt()
    {
        var first = await app.AddAsync(Night("Guns N' Roses", "2018-06-01", "The Same Openers"));
        var second = await app.AddAsync(Night("guns n’ roses", "2019-06-01", "Same Openers"));
        Assert.Equal(first.Items("acts").Select(a => a.GetProperty("band").Id()), second.Items("acts").Select(a => a.GetProperty("band").Id()));
        Assert.Equal("Guns N' Roses", second.Str("title"));
    }

    [Fact]
    public async Task Two_bands_can_share_a_name_when_their_ids_differ()
    {
        object With(string mbid, string date) => new { kind = "Concert", date, acts = new[] { new { band = "Nirvana Twice", role = "Headliner", musicBrainzId = mbid } } };
        var one = await app.AddAsync(With("5b11f4ce-a62d-471e-81fc-a69a8278c7da", "2001-01-01"));
        var other = await app.AddAsync(With("9282c8b4-ca0b-4c6b-b7e3-4f7762dfc4d6", "2002-01-01"));
        Assert.NotEqual(one.Items("acts")[0].GetProperty("band").Id(), other.Items("acts")[0].GetProperty("band").Id());
    }

    [Fact]
    public async Task Venues_and_tours_are_shared_and_go_when_nothing_uses_them()
    {
        object At(string date, string tour) => new
        {
            kind = "Concert", date, tour, venue = new { name = "Rock City Test", city = "Nottingham" }, acts = new[] { Act("Venue Band", "Headliner") },
        };
        var a = await app.AddAsync(At("2023-01-01", "The Shared Tour"));
        var b = await app.AddAsync(At("2023-01-02", "the shared tour"));
        Assert.Equal(a.GetProperty("venue").Id(), b.GetProperty("venue").Id());
        Assert.Equal(a.GetProperty("tour").Id(), b.GetProperty("tour").Id());

        Assert.Equal(HttpStatusCode.NoContent, (await app.Editor.DeleteAsync($"/api/concerts/{a.Id()}")).StatusCode);
        Assert.True(Db(db => db.Venues.Any(v => v.Name == "Rock City Test")));
        Assert.Equal(HttpStatusCode.NoContent, (await app.Editor.DeleteAsync($"/api/concerts/{b.Id()}")).StatusCode);
        Assert.False(Db(db => db.Venues.Any(v => v.Name == "Rock City Test") || db.Tours.Any(t => t.Name == "the shared tour") || db.Bands.Any(x => x.Name == "Venue Band")));
        Assert.Equal(HttpStatusCode.NotFound, (await app.Editor.DeleteAsync($"/api/concerts/{b.Id()}")).StatusCode);
    }

    [Fact]
    public async Task A_festival_has_days_and_no_need_for_a_headliner()
    {
        var c = await app.AddAsync(new
        {
            kind = "Festival", festival = "Download Test", date = "2025-06-13", endDate = "2025-06-15",
            acts = new object[] { new { band = "Fest One", role = "Opener", day = "2025-06-14" }, new { band = "Fest Two", role = "Opener", day = "2025-06-15" } },
        });
        Assert.Equal("Download Test 2025", c.Str("title"));
        Assert.Equal("2025-06-15", c.Str("endDate"));
        Assert.Equal("2025-06-14", c.Items("acts")[0].Str("day"));
    }

    [Fact]
    public async Task The_year_is_enough()
    {
        var c = await app.AddAsync(new { kind = "Concert", year = 2011, acts = new[] { Act("Year Only", "Headliner") } });
        Assert.Equal(2011, c.GetProperty("year").GetInt32());
        Assert.Equal(JsonValueKind.Null, c.GetProperty("date").ValueKind);
        Assert.False(c.GetProperty("upcoming").GetBoolean());
    }

    [Fact]
    public async Task Mistakes_are_explained()
    {
        Assert.Contains("Who played?", await app.ProblemAsync(new { kind = "Concert", year = 2020 }));
        Assert.Contains("headliner", await app.ProblemAsync(new { kind = "Concert", year = 2020, acts = new[] { Act("x") } }));
        Assert.Contains("year is enough", await app.ProblemAsync(new { kind = "Concert", acts = new[] { Act("x", "Headliner") } }));
        Assert.Contains("on it twice", await app.ProblemAsync(Night("Twice", "2020-01-01", "twice")));
        Assert.Contains("0 to 11", await app.ProblemAsync(new { kind = "Concert", year = 2020, acts = new[] { Act("x", "Headliner", 12) } }));
        Assert.Contains("Which festival", await app.ProblemAsync(new { kind = "Festival", year = 2020, acts = new[] { Act("x") } }));
        Assert.Contains("before its first", await app.ProblemAsync(new { kind = "Festival", festival = "F", date = "2020-06-02", endDate = "2020-06-01", acts = new[] { Act("x") } }));
        Assert.Contains("web link", await app.ProblemAsync(new { kind = "Concert", year = 2020, venue = new { name = "V", website = "javascript:alert(1)" }, acts = new[] { Act("x", "Headliner") } }));
        // a refused concert leaves nothing behind
        Assert.False(Db(db => db.Bands.Any(b => b.Name == "Twice" || b.Name == "x")));
    }

    [Theory]
    [InlineData("2026-07-01", null, "2026-06-30", true)]
    [InlineData("2026-07-01", null, "2026-07-01", true)] // the day itself: you're going tonight
    [InlineData("2026-07-01", null, "2026-07-02", false)]
    [InlineData("2026-07-01", "2026-07-03", "2026-07-03", true)] // a festival, until its last day
    [InlineData("2026-07-01", "2026-07-03", "2026-07-04", false)]
    public void Upcoming_ends_the_day_after(string date, string? end, string today, bool upcoming)
    {
        var c = new Concert { Year = 2026, Date = DateOnly.Parse(date), EndDate = end is null ? null : DateOnly.Parse(end) };
        Assert.Equal(upcoming, c.IsUpcoming(DateOnly.Parse(today)));
    }

    [Fact]
    public void Upcoming_with_only_a_year_waits_for_that_year()
    {
        var c = new Concert { Year = 2027 };
        Assert.True(c.IsUpcoming(new(2026, 12, 31)));
        Assert.False(c.IsUpcoming(new(2027, 1, 1)));
    }

    [Theory]
    [InlineData("2026-06-30T22:59:00Z", "2026-06-30")]
    [InlineData("2026-06-30T23:00:00Z", "2026-07-01")] // midnight in Britain's summer
    [InlineData("2026-12-31T23:59:00Z", "2026-12-31")]
    public void The_day_changes_at_midnight_uk_time(string utc, string day) =>
        Assert.Equal(DateOnly.Parse(day), UkTime.DayOf(DateTimeOffset.Parse(utc).UtcDateTime));

    [Fact]
    public async Task A_poster_is_kept_and_removed()
    {
        var c = await app.AddAsync(Night("Poster Band", "2022-02-02"));
        var url = $"/api/concerts/{c.Id()}/poster";
        Assert.Equal(HttpStatusCode.BadRequest, (await app.Editor.PutAsync(url, new ByteArrayContent("<svg onload=x>"u8.ToArray()))).StatusCode);
        var set = await app.Editor.PutAsync(url, new ByteArrayContent(TestPictures.Png(4, 6)));
        set.EnsureSuccessStatusCode();
        var posterUrl = (await set.Content.ReadFromJsonAsync<JsonElement>()).Str("posterUrl")!;
        var got = await app.CreateClient().GetAsync(posterUrl);
        Assert.Equal("image/png", got.Content.Headers.ContentType?.MediaType);
        Assert.Contains("immutable", got.Headers.CacheControl!.ToString());
        (await app.Editor.DeleteAsync(url)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await app.CreateClient().GetAsync(url)).StatusCode);
    }

    [Fact]
    public async Task The_export_has_every_opener_and_no_formulas()
    {
        await app.AddAsync(new { kind = "Concert", date = "2021-05-05", notes = "=1+1", acts = new[] { Act("Export Head", "Headliner", 9), Act("Export A", rating: 7), Act("Export B") } });
        var csv = await app.Editor.GetStringAsync("/api/export.csv");
        var row = csv.Split('\n').Single(l => l.Contains("Export Head"));
        Assert.Contains("Export A; Export B", row);
        Assert.Contains("Export Head 9; Export A 7", row);
        Assert.DoesNotContain(",=1+1", row);
    }

    [Theory]
    [InlineData("Guns N' Roses", "Guns N’ Roses")]
    [InlineData("Motörhead", "motorhead")]
    [InlineData("The Devil Wears Prada", "Devil Wears Prada")]
    [InlineData("Florence + the Machine", "Florence the Machine")]
    [InlineData("Simon & Garfunkel", "Simon and Garfunkel")]
    public void Names_compare_the_same(string a, string b) => Assert.True(Names.Same(a, b));

    [Theory]
    [InlineData("TX2", "TX")]
    [InlineData("!!!", "???")]
    [InlineData("The The", "The")]
    public void Names_that_differ(string a, string b) => Assert.False(Names.Same(a, b));
}

public static class TestPictures
{
    /// <summary>A real PNG of stripes, which is as busy at its edges as a photo.</summary>
    public static byte[] Photo(int width, int height)
    {
        using var bitmap = new SkiaSharp.SKBitmap(width, height, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Premul);
        using (var canvas = new SkiaSharp.SKCanvas(bitmap))
        {
            canvas.Clear(SkiaSharp.SKColors.Black);
            using var white = new SkiaSharp.SKPaint { Color = SkiaSharp.SKColors.White };
            canvas.DrawRect(0, 0, width / 2f, height, white);
        }
        using var image = SkiaSharp.SKImage.FromBitmap(bitmap);
        return image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100).ToArray();
    }

    /// <summary>A real PNG: red, with a see-through margin when asked.</summary>
    public static byte[] Png(int width, int height, int margin = 0)
    {
        using var bitmap = new SkiaSharp.SKBitmap(width, height, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Premul);
        for (var x = 0; x < width; x++)
            for (var y = 0; y < height; y++)
                bitmap.SetPixel(x, y, x < margin || y < margin || x >= width - margin || y >= height - margin ? SkiaSharp.SKColors.Transparent : SkiaSharp.SKColors.Red);
        using var image = SkiaSharp.SKImage.FromBitmap(bitmap);
        return image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100).ToArray();
    }
}

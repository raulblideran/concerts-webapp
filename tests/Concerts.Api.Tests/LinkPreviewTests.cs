using System.Net;
using System.Text.RegularExpressions;
using Concerts.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Concerts.Api.Tests;

/// <summary>The og: tags chat apps read: the concert's or band's own on its link, the site's anywhere else.</summary>
public class LinkPreviewTests(EditorApp app) : IClassFixture<EditorApp>
{
    private async Task<string> PageAsync(string url)
    {
        var html = await app.CreateClient().GetStringAsync(url);
        Assert.DoesNotContain("{{meta}}", html);
        return html;
    }

    private static string Tag(string html, string name) =>
        WebUtility.HtmlDecode(Regex.Match(html, $"<meta (?:property|name)=\"{Regex.Escape(name)}\" content=\"([^\"]*)\"").Groups[1].Value);

    [Fact]
    public async Task A_concerts_link_previews_it_and_keeps_the_private_parts_out()
    {
        var c = await app.AddAsync(new
        {
            kind = "Concert", date = "2024-12-10", rating = 9, ticketPrice = 47.35, notes = "A private thought", companions = new[] { "Secret Friend" },
            venue = new { name = "Rock City", city = "Nottingham" },
            acts = new[] { new { band = "Preview Head", role = "Headliner" }, new { band = "Preview One", role = "Opener" }, new { band = "Preview Two", role = "Opener" } },
        });
        var html = await PageAsync($"/?concert={c.Id()}");
        Assert.Equal("Preview Head", Tag(html, "og:title"));
        Assert.Equal("10 December 2024 · Rock City · with Preview One, Preview Two · Rated 9/10", Tag(html, "og:description"));
        Assert.Equal($"http://localhost/?concert={c.Id()}", Tag(html, "og:url"));
        Assert.Equal("http://localhost/icons/icon-512.png", Tag(html, "og:image"));
        foreach (var secret in new[] { "A private thought", "Secret Friend", "47.35" }) Assert.DoesNotContain(secret, html);
    }

    [Fact]
    public async Task An_upcoming_concerts_link_opens_upcoming()
    {
        var day = DateTime.UtcNow.AddDays(40).ToString("yyyy-MM-dd");
        var c = await app.AddAsync(new { kind = "Concert", date = day, acts = new[] { new { band = "Preview Soon", role = "Headliner" } } });
        var html = await PageAsync($"/upcoming?concert={c.Id()}");
        Assert.Equal("Preview Soon", Tag(html, "og:title"));
        Assert.Equal($"http://localhost/upcoming?concert={c.Id()}", Tag(html, "og:url"));

        var band = c.Items("acts")[0].GetProperty("band").Id();
        Assert.Equal("Seeing them soon", Tag(await PageAsync($"/bands/{band}"), "og:description"));
    }

    [Fact]
    public async Task A_bands_link_previews_the_band_with_its_own_picture()
    {
        var band = 0;
        foreach (var date in new[] { "2022-05-01", "2023-05-01" })
            band = (await app.AddAsync(new { kind = "Concert", date, acts = new[] { new { band = "Preview Twice", role = "Headliner" } } })).Items("acts")[0].GetProperty("band").Id();
        using (var scope = app.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<ConcertsDbContext>().Bands.Where(b => b.Id == band)
                .ExecuteUpdateAsync(s => s.SetProperty(b => b.ArtUpdatedAt, new DateTime(2025, 1, 2, 0, 0, 0, DateTimeKind.Utc)));

        var html = await PageAsync($"/bands/{band}");
        Assert.Equal("Preview Twice", Tag(html, "og:title"));
        Assert.Equal("Seen live twice", Tag(html, "og:description"));
        Assert.StartsWith($"http://localhost/api/bands/{band}/image/art?v=", Tag(html, "og:image"));
        Assert.Equal("summary_large_image", Tag(html, "twitter:card"));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/upcoming")]
    [InlineData("/?concert=999999")]
    [InlineData("/?concert=nonsense")]
    [InlineData("/bands/999999")]
    public async Task Any_other_link_previews_the_site(string url) =>
        Assert.Equal("Concert Log", Tag(await PageAsync(url), "og:title"));

    [Fact]
    public async Task Names_are_encoded_and_one_concerts_tags_never_stick_to_the_next()
    {
        const string name = "\"><script>alert(1)</script>";
        var c = await app.AddAsync(new { kind = "Concert", date = "2021-01-01", acts = new[] { new { band = name, role = "Headliner" } } });
        var html = await PageAsync($"/?concert={c.Id()}");
        Assert.DoesNotContain("<script>alert(1)", html);
        Assert.Equal(name, Tag(html, "og:title"));

        Assert.Equal("Concert Log", Tag(await PageAsync("/"), "og:title"));
    }
}

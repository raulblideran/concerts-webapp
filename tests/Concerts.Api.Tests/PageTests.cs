using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Concerts.Api.Tests;

/// <summary>The pages as they're served, and what makes the site installable.</summary>
public class PageTests(TestApp app) : IClassFixture<TestApp>
{
    public static TheoryData<string> Pages => ["/", "/upcoming", "/bands", "/bands/3", "/venues", "/gallery", "/stats", "/concerts/new", "/concerts/12/edit"];

    [Theory]
    [MemberData(nameof(Pages))]
    public async Task A_page_is_whole_stamped_and_never_kept_by_the_browser(string path)
    {
        var resp = await app.CreateClient().GetAsync(path);
        var html = await resp.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Equal("no-cache", resp.Headers.CacheControl?.ToString());
        Assert.DoesNotContain("{{", html);
        Assert.DoesNotContain("<!-- include", html);
        Assert.DoesNotMatch(@"(?:src|href)=""(?!/|https:|#|data:)[^""]+""", html); // /bands/3 would look for it under /bands
        Assert.Contains("<link rel=\"manifest\" href=\"/manifest.webmanifest\"", html);
        Assert.Matches(@"v\d{6}\.\d{4}</span", html);
        Assert.Matches(@"js/pwa\.js\?v=\d{12}", html);
    }

    [Theory]
    [MemberData(nameof(Pages))]
    public async Task Every_script_and_style_a_page_asks_for_is_there(string path)
    {
        var client = app.CreateClient();
        var html = await client.GetStringAsync(path);
        var files = Regex.Matches(html, @"(?:src|href)=""(/[^""']+\.(?:js|css|png|svg|webp|webmanifest)(?:\?[^""']*)?)""").Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert.NotEmpty(files);
        foreach (var file in files) Assert.True((await client.GetAsync(file)).StatusCode == HttpStatusCode.OK, $"{path} asks for {file}, which isn't there");
    }

    [Theory]
    [InlineData("/upcoming", "/upcoming")]
    [InlineData("/bands", "/bands")]
    [InlineData("/bands/3", "/bands")]
    [InlineData("/venues", "/venues")]
    [InlineData("/gallery", "/gallery")]
    [InlineData("/stats", "/stats")]
    public async Task The_menu_marks_the_page_you_are_on(string path, string marked)
    {
        var html = await app.CreateClient().GetStringAsync(path);
        Assert.Equal(marked, Assert.Single(Regex.Matches(html, @"href=""([^""]+)"" aria-current=""page""")).Groups[1].Value);
    }

    [Fact]
    public async Task Version_is_the_build_date_and_time()
    {
        var v = await app.CreateClient().GetFromJsonAsync<JsonElement>("/api/version");
        Assert.Matches(@"^\d{6}\.\d{4}$", v.Str("version"));
    }

    [Fact]
    public async Task Manifest_is_installable()
    {
        var client = app.CreateClient();
        var resp = await client.GetAsync("/manifest.webmanifest");
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Equal("application/manifest+json", resp.Content.Headers.ContentType?.MediaType);
        var manifest = JsonDocument.Parse(await resp.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("standalone", manifest.Str("display"));
        Assert.Equal("/", manifest.Str("start_url"));

        var icons = manifest.Items("icons");
        Assert.Contains(icons, i => i.Str("sizes") == "192x192");
        Assert.Contains(icons, i => i.Str("sizes") == "512x512" && i.Str("purpose") == "any");
        Assert.Contains(icons, i => i.Str("purpose") == "maskable");
        foreach (var icon in icons) Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(icon.Str("src"))).StatusCode);
    }

    [Fact]
    public async Task Service_worker_is_stamped_and_not_cached()
    {
        var client = app.CreateClient();
        var resp = await client.GetAsync("/sw.js");
        var js = await resp.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Equal("text/javascript", resp.Content.Headers.ContentType?.MediaType);
        Assert.Equal("no-cache", resp.Headers.CacheControl?.ToString());
        Assert.DoesNotContain("{{", js);
        Assert.Matches(@"const VERSION = ""\d{12}""", js);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/offline.html")).StatusCode);
    }

    [Fact]
    public async Task Service_worker_lists_files_that_are_all_there()
    {
        var client = app.CreateClient();
        var js = await client.GetStringAsync("/sw.js");
        var files = JsonSerializer.Deserialize<List<string>>(Regex.Match(js, @"const SHELL_FILES = (\[.*?\]);").Groups[1].Value)!;
        Assert.Contains(files, f => f.StartsWith("/js/vendor/leaflet/leaflet.js?v="));
        foreach (var theme in new[] { "80s-rock", "gta-vi", "ice-nine-kills", "download", "from-zero", "photo-pit" })
            Assert.Contains(files, f => f.StartsWith($"/css/themes/{theme}.css?v="));
        foreach (var file in files) Assert.True((await client.GetAsync(file)).StatusCode == HttpStatusCode.OK, $"{file} isn't there");
    }

    [Fact]
    public async Task Pictures_the_styles_and_themes_name_are_all_there()
    {
        var client = app.CreateClient();
        var files = JsonSerializer.Deserialize<List<string>>(Regex.Match(await client.GetStringAsync("/sw.js"), @"const SHELL_FILES = (\[.*?\]);").Groups[1].Value)!;
        var named = new HashSet<string>();
        foreach (var css in files.Where(f => f.StartsWith("/css/")))
            foreach (Match m in Regex.Matches(await client.GetStringAsync(css), @"url\(""((?:\.\./)+[^""]+)""\)"))
                named.Add(new Uri(new Uri($"http://localhost{css}"), m.Groups[1].Value).AbsolutePath);
        foreach (Match m in Regex.Matches(await client.GetStringAsync("/js/theme.js"), @"/img/[\w./-]+\.(?:webp|jpg|png|svg)")) named.Add(m.Value);
        Assert.NotEmpty(named);
        Assert.Empty(named.Except(files));
    }
}

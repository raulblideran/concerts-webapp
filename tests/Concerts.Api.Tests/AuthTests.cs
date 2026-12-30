using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Concerts.Api.Tests;

public class AuthTests : IClassFixture<TestApp>
{
    private readonly TestApp _app;
    public AuthTests(TestApp app) => _app = app;

    private static object NewConcert(string band) => new { kind = "Concert", year = 2024, acts = new[] { new { band, role = "Headliner" } } };

    [Fact]
    public async Task Anonymous_can_read_but_not_write()
    {
        var client = _app.CreateClient();
        foreach (var path in new[] { "/api/concerts", "/api/bands", "/api/venues", "/api/lookup/status" })
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/concerts", NewConcert("x"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PutAsJsonAsync("/api/concerts/1", NewConcert("x"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.DeleteAsync("/api/concerts/1")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PutAsync("/api/concerts/1/poster", new ByteArrayContent([1]))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PutAsJsonAsync("/api/bands/1", new { name = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync("/api/bands/1/lookup", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PutAsync("/api/bands/1/image/photo", new ByteArrayContent([1]))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PutAsJsonAsync("/api/venues/1", new { name = "x" })).StatusCode);
    }

    [Theory]
    [InlineData("/api/users")]
    [InlineData("/api/export.csv")]
    [InlineData("/api/account/mfa")]
    [InlineData("/api/concerts/picture-from?url=https://example.com/a.jpg")]
    // looking things up spends other sites' goodwill, so it's not for visitors
    [InlineData("/api/lookup/bands?q=x")]
    [InlineData("/api/lookup/venues?q=x")]
    [InlineData("/api/lookup/shows?band=x&year=2025")]
    [InlineData("/api/lookup/same-night?venueId=x&date=2025-01-01")]
    public async Task Anonymous_cannot_read_these(string path) =>
        Assert.Equal(HttpStatusCode.Unauthorized, (await _app.CreateClient().GetAsync(path)).StatusCode);

    [Fact]
    public async Task Wrong_password_is_rejected()
    {
        await _app.CreateUserAsync("wrongpw", "correct-horse-battery", "Editor");
        var resp = await _app.CreateClient().PostAsJsonAsync("/api/auth/login", new { userName = "wrongpw", password = "nope-nope-nope" });
        Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
    }

    [Fact]
    public async Task Editing_requires_mfa_enrolment()
    {
        await _app.CreateUserAsync("nomfa", "correct-horse-battery", "Editor");
        var client = _app.CreateClient();
        (await client.PostAsJsonAsync("/api/auth/login", new { userName = "nomfa", password = "correct-horse-battery" })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/concerts", NewConcert("Blocked"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/lookup/bands?q=x")).StatusCode);
        Assert.False((await client.GetFromJsonAsync<JsonElement>("/api/auth/me")).GetProperty("canEdit").GetBoolean());
    }

    [Fact]
    public async Task Second_sign_in_requires_the_authenticator_code_and_only_admins_manage_users()
    {
        await _app.CreateUserAsync("twostep", "correct-horse-battery", "Admin");
        var first = _app.CreateClient();
        (await first.PostAsJsonAsync("/api/auth/login", new { userName = "twostep", password = "correct-horse-battery" })).EnsureSuccessStatusCode();
        var setup = await (await first.PostAsync("/api/account/mfa/setup", null)).Content.ReadFromJsonAsync<TestApp.SetupDto>();
        Assert.Contains("issuer=Concerts", setup!.OtpauthUri);
        (await first.PostAsJsonAsync("/api/account/mfa/enable", new { code = Totp.Code(setup.SharedKey) })).EnsureSuccessStatusCode();

        var second = _app.CreateClient();
        var login = await second.PostAsJsonAsync("/api/auth/login", new { userName = "twostep", password = "correct-horse-battery" });
        Assert.True((await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("requiresMfa").GetBoolean());
        // Password alone isn't a session.
        Assert.Equal(HttpStatusCode.Unauthorized, (await second.PostAsJsonAsync("/api/concerts", NewConcert("x"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await second.PostAsJsonAsync("/api/auth/login/mfa", new { code = "000000" })).StatusCode);
        var signedIn = await second.PostAsJsonAsync("/api/auth/login/mfa", new { code = Totp.Code(setup.SharedKey) });
        signedIn.EnsureSuccessStatusCode();
        // its own cookie name: the movies site can be open on the same localhost
        var cookie = Assert.Single(signedIn.Headers.GetValues("Set-Cookie"), c => c.StartsWith("concerts.auth="));
        Assert.Contains("httponly", cookie);
        Assert.Contains("samesite=strict", cookie);
        Assert.Equal(HttpStatusCode.OK, (await second.GetAsync("/api/users")).StatusCode);
    }
}

public class RolesTests(EditorApp app) : IClassFixture<EditorApp>
{
    [Fact]
    public async Task An_editor_cannot_manage_users() =>
        Assert.Equal(HttpStatusCode.Forbidden, (await app.Editor.GetAsync("/api/users")).StatusCode);
}

public class RateLimitTests(TestApp app) : IClassFixture<TestApp>
{
    [Fact]
    public async Task Login_attempts_are_rate_limited()
    {
        var client = app.CreateClient();
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 12; i++)
            statuses.Add((await client.PostAsJsonAsync("/api/auth/login", new { userName = "nobody", password = "whatever-whatever" })).StatusCode);
        Assert.Contains(HttpStatusCode.TooManyRequests, statuses);
    }
}

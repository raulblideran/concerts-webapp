using System.Net.Http.Json;
using System.Text.Json;

namespace Concerts.Api.Tests;

/// <summary>The app with one signed-in editor, shared by a test class (sign-ins are limited to 10 a minute).</summary>
public class EditorApp : TestApp, IAsyncLifetime
{
    public HttpClient Editor { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        await CreateUserAsync("editor", "correct-horse-battery", "Editor");
        Editor = await SignedInWithMfaAsync("editor", "correct-horse-battery");
    }

    Task IAsyncLifetime.DisposeAsync() => Task.CompletedTask;

    /// <summary>Adds a concert and returns it as the API answers.</summary>
    public async Task<JsonElement> AddAsync(object concert)
    {
        var resp = await Editor.PostAsJsonAsync("/api/concerts", concert);
        Assert.True(resp.StatusCode == System.Net.HttpStatusCode.Created, $"{resp.StatusCode}: {await resp.Content.ReadAsStringAsync()}");
        return await resp.Content.ReadFromJsonAsync<JsonElement>();
    }

    public async Task<string> ProblemAsync(object concert)
    {
        var resp = await Editor.PostAsJsonAsync("/api/concerts", concert);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, resp.StatusCode);
        return await resp.Content.ReadAsStringAsync();
    }
}

public static class JsonShortcuts
{
    public static string? Str(this JsonElement e, string name) => e.GetProperty(name).GetString();
    public static int Id(this JsonElement e) => e.GetProperty("id").GetInt32();
    public static List<JsonElement> Items(this JsonElement e, string name) => e.GetProperty(name).EnumerateArray().ToList();
    public static List<string?> BandNames(this JsonElement concert) => concert.Items("acts").Select(a => a.GetProperty("band").Str("name")).ToList();
}

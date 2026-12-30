using System.Text.Json;

namespace Concerts.Api.Services;

/// <summary>Settings for the sites details are looked up on. Each works without the others.</summary>
public class LookupOptions
{
    /// <summary>TheAudioDB's key. "123" is its public one: free, 30 requests a minute.</summary>
    public string AudioDbKey { get; set; } = "123";

    /// <summary>Your setlist.fm key (setlist.fm/settings/api). Without it, set lists and a band's past shows are off.</summary>
    public string SetlistFmKey { get; set; } = "";

    /// <summary>Your Ticketmaster key (developer.ticketmaster.com). Without it, the Upcoming form can't list a band's shows.</summary>
    public string TicketmasterKey { get; set; } = "";

    /// <summary>Look new bands up in the background after a save. Off in tests.</summary>
    public bool Background { get; set; } = true;

    /// <summary>Keep to the other sites' limits on how often they're asked. Off in tests, which never ask them.</summary>
    public bool Paced { get; set; } = true;
}

/// <summary>The other site didn't answer, or said to slow down: worth trying again later, unlike "not found".</summary>
public class LookupUnavailableException(string site, string message) : Exception($"{site}: {message}")
{
    public string Site { get; } = site;
}

public static class LookupHttp
{
    /// <summary>What every request says it comes from: the app's name and nothing about whose it is.</summary>
    public const string UserAgent = "concerts-webapp/1.0";

    /// <summary>GETs JSON. Null on 404; anything else that isn't an answer is LookupUnavailableException.</summary>
    public static async Task<JsonDocument?> GetJsonAsync(this HttpClient http, string site, string url, CancellationToken ct)
    {
        try
        {
            using var resp = await http.GetAsync(url, ct);
            if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
            if (!resp.IsSuccessStatusCode) throw new LookupUnavailableException(site, $"answered {(int)resp.StatusCode}");
            return await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or IOException
                                  || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new LookupUnavailableException(site, e.Message);
        }
    }

    /// <summary>GETs a page as text. Null when it isn't there or is over max bytes.</summary>
    public static async Task<string?> GetTextAsync(this HttpClient http, string site, string url, int max, CancellationToken ct)
    {
        try
        {
            using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
            if (!resp.IsSuccessStatusCode) throw new LookupUnavailableException(site, $"answered {(int)resp.StatusCode}");
            return await Bodies.ReadUpToAsync(await resp.Content.ReadAsStreamAsync(ct), max, ct) is { } page ? System.Text.Encoding.UTF8.GetString(page) : null;
        }
        catch (Exception e) when (e is HttpRequestException or IOException || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new LookupUnavailableException(site, e.Message);
        }
    }

    // ---------- reading answers that leave things out ----------

    public static JsonElement? Get(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) ? v : null;

    /// <summary>Text (or a number, as text); null when it's missing or blank.</summary>
    public static string? Text(this JsonElement e, string name) =>
        e.Get(name) is { } v
            ? v.ValueKind switch
            {
                JsonValueKind.String => string.IsNullOrWhiteSpace(v.GetString()) ? null : v.GetString()!.Trim(),
                JsonValueKind.Number => v.GetRawText(),
                _ => null,
            }
            : null;

    public static IEnumerable<JsonElement> List(this JsonElement e, string name) =>
        e.Get(name) is { ValueKind: JsonValueKind.Array } v ? v.EnumerateArray() : [];
}

/// <summary>Lets one request through at a time, with a gap between them, for sites that ask for that.</summary>
public class Pace(TimeSpan gap)
{
    private readonly SemaphoreSlim _turn = new(1, 1);
    private DateTime _next = DateTime.MinValue;

    public async Task<T> RunAsync<T>(Func<Task<T>> request, bool paced, CancellationToken ct)
    {
        if (!paced) return await request();
        await _turn.WaitAsync(ct);
        try
        {
            var wait = _next - DateTime.UtcNow;
            if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
            return await request();
        }
        finally
        {
            _next = DateTime.UtcNow + gap;
            _turn.Release();
        }
    }
}

using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Concerts.Api;
using Concerts.Api.Auth;
using Concerts.Api.Data;
using Concerts.Api.Endpoints;
using Concerts.Api.Services;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

builder.Services.AddDbContext<ConcertsDbContext>(o =>
    o.UseSqlite(config.GetConnectionString("Concerts") ?? "Data Source=concerts.db"));

// Keys that protect auth cookies and MFA tokens. Must survive restarts, so keep them next to the DB.
var keysPath = config["DataProtection:KeysPath"] ?? Path.Combine(builder.Environment.ContentRootPath, "keys");
builder.Services.AddDataProtection()
    .SetApplicationName("concerts-webapp")
    .PersistKeysToFileSystem(new DirectoryInfo(keysPath));

// ---- Identity: users, roles, lockout, TOTP MFA ----
builder.Services.Configure<AuthOptions>(config.GetSection("Auth"));
var requireMfa = config.GetValue("Auth:RequireMfa", true);

builder.Services
    .AddIdentity<AppUser, IdentityRole>(o =>
    {
        o.Password.RequiredLength = 12;
        o.Password.RequireNonAlphanumeric = false;
        o.Password.RequireUppercase = false;
        o.Password.RequireLowercase = false;
        o.Password.RequireDigit = false;
        o.Lockout.MaxFailedAccessAttempts = 5;
        o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
        o.Lockout.AllowedForNewUsers = true;
        o.User.RequireUniqueEmail = false;
        o.SignIn.RequireConfirmedAccount = false;
    })
    .AddEntityFrameworkStores<ConcertsDbContext>()
    .AddDefaultTokenProviders()
    .AddClaimsPrincipalFactory<AppClaimsPrincipalFactory>();

// Re-validate cookies against the DB every minute so locks/role changes/resets apply quickly.
builder.Services.Configure<SecurityStampValidatorOptions>(o => o.ValidationInterval = TimeSpan.FromMinutes(1));

void HardenCookie(CookieAuthenticationOptions o)
{
    o.Cookie.HttpOnly = true;
    o.Cookie.SameSite = SameSiteMode.Strict;
    o.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
        ? CookieSecurePolicy.SameAsRequest
        : CookieSecurePolicy.Always;
}

builder.Services.ConfigureApplicationCookie(o =>
{
    HardenCookie(o);
    o.Cookie.Name = "concerts.auth";
    o.ExpireTimeSpan = TimeSpan.FromDays(14);
    o.SlidingExpiration = true;
    // This is an API: answer with status codes instead of redirecting to a login page.
    o.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = 401; return Task.CompletedTask; };
    o.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = 403; return Task.CompletedTask; };
});
builder.Services.Configure<CookieAuthenticationOptions>(IdentityConstants.TwoFactorUserIdScheme, o =>
{
    HardenCookie(o);
    o.Cookie.Name = "concerts.2fa";
});
builder.Services.Configure<CookieAuthenticationOptions>(IdentityConstants.TwoFactorRememberMeScheme, o =>
{
    HardenCookie(o);
    o.Cookie.Name = "concerts.2fa.remember";
    o.ExpireTimeSpan = TimeSpan.FromDays(30);
});

builder.Services.AddAuthorizationBuilder()
    .AddPolicy(Policies.SignedIn, p => p.RequireAuthenticatedUser())
    .AddPolicy(Policies.Editor, p =>
    {
        p.RequireAuthenticatedUser().RequireRole(Roles.Admin, Roles.Editor);
        if (requireMfa) p.RequireClaim(AppClaims.MfaEnrolled, "true");
    })
    .AddPolicy(Policies.Admin, p =>
    {
        p.RequireAuthenticatedUser().RequireRole(Roles.Admin);
        if (requireMfa) p.RequireClaim(AppClaims.MfaEnrolled, "true");
    });

// ---- rate limiting ----
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    static string Ip(HttpContext ctx) => ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    o.AddPolicy("login", ctx => RateLimitPartition.GetFixedWindowLimiter(Ip(ctx),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) }));
    // looking things up for the form, and set lists: enough for typing a name, not for hammering the other sites
    o.AddPolicy("lookup", ctx => RateLimitPartition.GetFixedWindowLimiter(Ip(ctx),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 120, Window = TimeSpan.FromMinutes(1) }));
});

// ---- external services ----
builder.Services.AddMemoryCache();
builder.Services.Configure<LookupOptions>(config.GetSection("Lookup"));
builder.Services.Configure<PhotoOptions>(config.GetSection("Photos"));
builder.Services.AddSingleton<PhotoStore>();
builder.Services.AddScoped<ConcertWriter>();
builder.Services.AddScoped<ComingShows>();
builder.Services.AddScoped<BandPictureFinder>();
builder.Services.AddScoped<BandMetadataService>();
builder.Services.AddScoped<EventLogos>();
builder.Services.AddScoped<VenuePlaces>();
builder.Services.AddSingleton<BandLookupSignal>();
builder.Services.AddHostedService<BandLookupWorker>();

void Site(HttpClient c, string? address = null)
{
    if (address is not null) c.BaseAddress = new Uri(address);
    c.Timeout = TimeSpan.FromSeconds(12);
    c.DefaultRequestHeaders.UserAgent.ParseAdd(LookupHttp.UserAgent);
}
builder.Services.AddHttpClient<AudioDbClient>(c => Site(c, "https://www.theaudiodb.com/"));
builder.Services.AddHttpClient<DeezerClient>(c => Site(c, "https://api.deezer.com/"));
builder.Services.AddHttpClient<AppleMusicClient>(c => Site(c));
builder.Services.AddHttpClient<WikimediaClient>(c => Site(c));
builder.Services.AddHttpClient<VenueLookup>(c => Site(c));
builder.Services.AddHttpClient<SetlistFmClient>((sp, c) =>
{
    Site(c, "https://api.setlist.fm/");
    c.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    var key = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<LookupOptions>>().Value.SetlistFmKey;
    if (!string.IsNullOrWhiteSpace(key)) c.DefaultRequestHeaders.Add("x-api-key", key.Trim());
});

// Band pictures, from the known picture servers only (PictureClient). No redirects: they could lead elsewhere.
builder.Services.AddHttpClient<PictureClient>(c => Site(c)).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
{
    AllowAutoRedirect = false,
    UseCookies = false,
});

// Pictures and event pages from any site (a link pasted in the form): public internet only, see CoverFetcher.
static void AnySite(HttpClient c)
{
    c.Timeout = TimeSpan.FromSeconds(15);
    c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (compatible; concerts-webapp)");
}
static SocketsHttpHandler PublicInternetOnly() => new()
{
    ConnectCallback = CoverFetcher.ConnectPublicOnly,
    AllowAutoRedirect = true,
    MaxAutomaticRedirections = 3,
    UseCookies = false,
    AutomaticDecompression = System.Net.DecompressionMethods.All,
};
builder.Services.AddHttpClient<CoverFetcher>(AnySite).ConfigurePrimaryHttpMessageHandler(PublicInternetOnly);
builder.Services.AddHttpClient<EventPages>(AnySite).ConfigurePrimaryHttpMessageHandler(PublicInternetOnly);

builder.Services.ConfigureHttpJsonOptions(o =>
    o.SerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));

// CLI runs: logs go to stderr, so a command's own answer is all there is on stdout.
if (args.Length > 0 && Cli.IsCommand(args[0]))
    builder.Services.Configure<Microsoft.Extensions.Logging.Console.ConsoleLoggerOptions>(o =>
        o.LogToStandardErrorThreshold = LogLevel.Trace);

var app = builder.Build();

await Startup.MigrateAndSeedAsync(app.Services);

// CLI commands (create-user, seed) run against the same DB and exit.
if (args.Length > 0 && Cli.IsCommand(args[0]))
    return await Cli.RunAsync(app.Services, args);

// Behind the Cloudflare Tunnel every request arrives from cloudflared, so take the visitor's IP
// (used by the login rate limiter) and scheme from Cloudflare's headers. Only enable this when
// the app's port is reachable solely through the tunnel.
if (config.GetValue("Proxy:TrustCloudflare", false))
{
    app.Use((ctx, next) =>
    {
        if (ctx.Request.Headers.TryGetValue("CF-Connecting-IP", out var ip)
            && System.Net.IPAddress.TryParse(ip, out var address))
            ctx.Connection.RemoteIpAddress = address;
        if (ctx.Request.Headers["X-Forwarded-Proto"] == "https")
            ctx.Request.Scheme = "https";
        return next();
    });
}

// Routing first so the "/" endpoint below (which renders index.html) wins over the static file.
app.UseRouting();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx =>
    {
        // Versioned script URLs (?v=<build>) never change, so they can be cached forever;
        // anything else is revalidated so a deploy shows up immediately.
        var versioned = ctx.Context.Request.Query.ContainsKey("v") && !app.Environment.IsDevelopment();
        ctx.Context.Response.Headers.CacheControl = versioned ? "public, max-age=31536000, immutable" : "no-cache";
    },
});
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

app.MapGet("/healthz", () => Results.Ok("ok"));
var buildInfo = typeof(Program).Assembly
    .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
    .OfType<System.Reflection.AssemblyMetadataAttribute>()
    .ToDictionary(a => a.Key, a => a.Value);
// BuildVersion is stamped in UTC; the footer shows it in UK time (BST in summer).
var buildVersion = DateTime.TryParseExact(buildInfo.GetValueOrDefault("BuildVersion"), "yyMMdd.HHmm",
        System.Globalization.CultureInfo.InvariantCulture,
        System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var builtUtc)
    ? TimeZoneInfo.ConvertTimeFromUtc(builtUtc, UkTime.Zone).ToString("yyMMdd.HHmm", System.Globalization.CultureInfo.InvariantCulture)
    : "dev";
var buildStamp = buildInfo.GetValueOrDefault("BuildStamp") ?? buildVersion;
app.MapGet("/api/version", () => Results.Ok(new { version = buildVersion }));

// Pages are rendered from wwwroot with their shared parts, the version and cache-busting script/stylesheet URLs filled
// in. "<!-- include topbar /bands -->" is partials/topbar.html, with {{arg}} and the link to /bands marked as this page's.
// {{stamp}} is for URLs built at runtime (the theme stylesheets).
string ReadPage(string file) => File.ReadAllText(Path.Combine(app.Environment.WebRootPath, file));
string RenderPage(string file)
{
    var html = System.Text.RegularExpressions.Regex.Replace(ReadPage(file), @"<!-- include (\w+)(?: (\S+))? -->", m =>
    {
        var arg = m.Groups[2].Value;
        var part = ReadPage($"partials/{m.Groups[1].Value}.html").TrimEnd().Replace("{{arg}}", arg);
        return arg == "" ? part : part.Replace($"href=\"{arg}\"", $"href=\"{arg}\" aria-current=\"page\"");
    });
    return System.Text.RegularExpressions.Regex.Replace(html, @"(src|href)=""/((?:js|css)/[\w./-]+\.(?:js|css))""",
            m => $"{m.Groups[1].Value}=\"/{m.Groups[2].Value}?v={buildStamp}\"")
        .Replace("{{version}}", buildVersion)
        .Replace("{{stamp}}", buildStamp);
}
var renderedPages = new System.Collections.Concurrent.ConcurrentDictionary<string, string>();
string Rendered(string file) => app.Environment.IsDevelopment() ? RenderPage(file) : renderedPages.GetOrAdd(file, RenderPage);
IResult Page(HttpContext ctx, string file)
{
    ctx.Response.Headers.CacheControl = "no-cache";
    return Results.Content(Rendered(file), "text/html; charset=utf-8");
}
// The pages a concert's or band's link opens: their link preview is filled in after the cached render, as it's the link's own.
async Task<IResult> LinkedPage(HttpContext ctx, ConcertsDbContext db, string file, int? bandId = null)
{
    ctx.Response.Headers.CacheControl = "no-cache";
    return Results.Content(Rendered(file).Replace(LinkPreview.Placeholder, await LinkPreview.TagsAsync(ctx, db, bandId)), "text/html; charset=utf-8");
}
foreach (var path in (string[])["/", "/index.html"]) app.MapGet(path, (HttpContext ctx, ConcertsDbContext db) => LinkedPage(ctx, db, "index.html"));
foreach (var path in (string[])["/upcoming", "/upcoming.html"]) app.MapGet(path, (HttpContext ctx, ConcertsDbContext db) => LinkedPage(ctx, db, "upcoming.html"));
app.MapGet("/bands/{id:int}", (int id, HttpContext ctx, ConcertsDbContext db) => LinkedPage(ctx, db, "band.html", id));
foreach (var path in (string[])["/gallery", "/gallery.html"]) app.MapGet(path, (HttpContext ctx, ConcertsDbContext db) => LinkedPage(ctx, db, "gallery.html"));
foreach (var page in (string[])["bands", "venues", "stats"])
{
    app.MapGet($"/{page}", (HttpContext ctx) => Page(ctx, $"{page}.html"));
    app.MapGet($"/{page}.html", (HttpContext ctx) => Page(ctx, $"{page}.html"));
}
app.MapGet("/concerts/new", (HttpContext ctx) => Page(ctx, "edit.html"));
app.MapGet("/concerts/{id:int}/edit", (HttpContext ctx) => Page(ctx, "edit.html"));

// The service worker carries the build stamp, so each deploy installs a new worker with a fresh cache.
// It must never be cached for long, or browsers would keep running an old one.
// {{shell}}: every script, style and picture the pages use, for the installed app's offline copy. Scripts and styles
// carry the same ?v= as in the pages.
string ShellFiles()
{
    var root = app.Environment.WebRootPath;
    var files = new[] { "css", "js", "img", "icons" }
        .SelectMany(dir => Directory.EnumerateFiles(Path.Combine(root, dir), "*", SearchOption.AllDirectories))
        .Where(f => Path.GetExtension(f) is ".css" or ".js" or ".webp" or ".jpg" or ".png" or ".svg")
        .Select(f => "/" + Path.GetRelativePath(root, f).Replace('\\', '/'))
        .Select(f => f.StartsWith("/css/") || f.StartsWith("/js/") ? $"{f}?v={buildStamp}" : f)
        .Order(StringComparer.Ordinal);
    return System.Text.Json.JsonSerializer.Serialize(files);
}
string RenderServiceWorker() =>
    File.ReadAllText(Path.Combine(app.Environment.WebRootPath, "sw.js"))
        .Replace("\"{{shell}}\"", ShellFiles())
        .Replace("{{stamp}}", buildStamp)
        .Replace("{{environment}}", app.Environment.EnvironmentName);
var serviceWorker = new Lazy<string>(RenderServiceWorker);
app.MapGet("/sw.js", (HttpContext ctx) =>
{
    ctx.Response.Headers.CacheControl = "no-cache";
    var js = app.Environment.IsDevelopment() ? RenderServiceWorker() : serviceWorker.Value;
    return Results.Content(js, "text/javascript; charset=utf-8");
});
app.MapConcertsEndpoints();
app.MapBandsEndpoints();
app.MapEventsEndpoints();
app.MapPhotosEndpoints();
app.MapLookupEndpoints();
app.MapAuthEndpoints();
app.MapUsersEndpoints();

await app.RunAsync();
return 0;

public partial class Program;

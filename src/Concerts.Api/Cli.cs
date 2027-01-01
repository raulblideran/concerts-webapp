using Concerts.Api.Auth;
using Concerts.Api.Data;
using Concerts.Api.Import;
using Concerts.Api.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Concerts.Api;

/// <summary>
///   create-user &lt;username&gt; [--role Admin|Editor]     (password read from stdin / prompt)
///   seed                         add the first concerts (Import/seed.json) that aren't there, and look their bands up
///   lookup-bands [--all]         look up the bands (and tours' and festivals' logos) that haven't been yet, or every
///                                band again for newer pictures
/// </summary>
public static class Cli
{
    public static bool IsCommand(string arg) => arg is "create-user" or "seed" or "lookup-bands";

    public static async Task<int> RunAsync(IServiceProvider services, string[] args)
    {
        using var scope = services.CreateScope();
        var sp = scope.ServiceProvider;
        try
        {
            return args[0] switch
            {
                "create-user" => await CreateUserAsync(sp, args[1..]),
                "seed" => await SeedAsync(sp),
                "lookup-bands" => await LookUpBandsAsync(sp, args.Contains("--all")),
                _ => 1,
            };
        }
        catch (CliException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static async Task<int> SeedAsync(IServiceProvider sp)
    {
        var (added, there) = await SeedData.AddAsync(sp.GetRequiredService<ConcertsDbContext>(), sp.GetRequiredService<ConcertWriter>());
        foreach (var c in added) Console.WriteLine($"  + {c.Title()}, {c.Date:dd/MM/yyyy}, {c.Venue?.Name}");
        foreach (var c in there) Console.WriteLine($"  = already there: {c.Title()}, {c.Date:dd/MM/yyyy}");
        var pictured = await SeedData.AddPicturesAsync(sp.GetRequiredService<ConcertsDbContext>(), sp.GetRequiredService<BandMetadataService>());
        if (pictured.Count > 0) Console.WriteLine($"  Pictures picked by hand: {string.Join(", ", pictured)}");
        var logos = await SeedData.AddLogosAsync(sp.GetRequiredService<ConcertsDbContext>(), sp.GetRequiredService<EventLogos>());
        if (logos.Count > 0) Console.WriteLine($"  Logos: {string.Join(", ", logos)}");
        return await LookUpBandsAsync(sp);
    }

    /// <summary>What the site does by itself in the background, now and with its answers on screen.</summary>
    private static async Task<int> LookUpBandsAsync(IServiceProvider sp, bool all = false)
    {
        var ids = await sp.GetRequiredService<ConcertsDbContext>().Bands.Where(b => all || b.SyncedAt == null).OrderBy(b => b.Name).Select(b => b.Id).ToListAsync();
        var failed = 0;
        foreach (var id in ids)
        {
            // each read afresh, in a scope of its own: the running site looks new bands up too, and may get there first
            using var scope = sp.GetRequiredService<IServiceScopeFactory>().CreateScope();
            if (await scope.ServiceProvider.GetRequiredService<ConcertsDbContext>().Bands.FirstOrDefaultAsync(b => b.Id == id) is not { } band) continue;
            var bySite = !all && band.SyncedAt is not null;
            var answered = false;
            if (!bySite)
            {
                band.SyncedAt = null; // so the app tries again if a site doesn't answer now
                try { answered = await scope.ServiceProvider.GetRequiredService<BandMetadataService>().RefreshAsync(band); }
                catch (DbUpdateException) { bySite = true; }
            }
            if (bySite) Console.WriteLine($"  {band.Name}: the running site is looking it up");
            else if (answered)
            {
                var got = new[] { (band.PhotoUpdatedAt, "photo"), (band.LogoUpdatedAt, "logo"), (band.ArtUpdatedAt, "artwork") }.Where(x => x.Item1 is not null).Select(x => x.Item2).ToList();
                Console.WriteLine($"  {band.Name}: {(got.Count > 0 ? string.Join(", ", got) : "no pictures found")}{(band.AudioDbId is null ? " (not on TheAudioDB)" : "")}");
            }
            else
            {
                failed++;
                Console.WriteLine($"  {band.Name}: a site isn't answering; the app tries again every hour");
            }
        }
        var logos = sp.GetRequiredService<EventLogos>();
        foreach (var e in await logos.WaitingAsync())
        {
            if (!await logos.LookUpAsync(e)) failed++;
            Console.WriteLine($"  {e.Name}: {(e.LogoLookedUpAt is null ? "a site isn't answering; the app tries again every hour" : e.LogoUpdatedAt is null ? "no logo found; add one in the concert's form" : "logo")}");
        }
        var places = sp.GetRequiredService<VenuePlaces>();
        foreach (var v in await places.WaitingAsync())
        {
            if (!await places.LookUpAsync(v)) failed++;
            Console.WriteLine($"  {v.Name}: {(v.LookedUpAt is null ? "the map isn't answering; the app tries again every hour" : v.Latitude is null ? "not found on the map; you can look for it on the Venues page" : "on the map")}");
        }
        return failed == 0 ? 0 : 1;
    }

    private static async Task<int> CreateUserAsync(IServiceProvider sp, string[] args)
    {
        if (args.Length == 0 || args[0].StartsWith("--")) throw new CliException("Usage: create-user <username> [--role Admin|Editor]");
        var userName = args[0];
        var role = Option(args, "--role") ?? Roles.Admin;
        if (!Roles.All.Contains(role)) throw new CliException("Role must be Admin or Editor.");

        var users = sp.GetRequiredService<UserManager<AppUser>>();
        if (await users.FindByNameAsync(userName) is not null) throw new CliException($"User '{userName}' already exists.");

        var password = ReadPassword("Password: ");
        if (!Console.IsInputRedirected && ReadPassword("Confirm:  ") != password) throw new CliException("Passwords don't match.");

        var user = new AppUser { UserName = userName, LockoutEnabled = true };
        var result = await users.CreateAsync(user, password);
        if (!result.Succeeded) throw new CliException(string.Join(Environment.NewLine, result.Errors.Select(e => e.Description)));
        await users.AddToRoleAsync(user, role);
        Console.WriteLine($"Created {role} '{userName}'. Sign in on the site and you'll be asked to set up MFA.");
        return 0;
    }

    private static string? Option(string[] args, string name)
    {
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    private static string ReadPassword(string prompt)
    {
        if (Console.IsInputRedirected) return Console.ReadLine() ?? "";
        Console.Write(prompt);
        var chars = new System.Text.StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter) break;
            if (key.Key == ConsoleKey.Backspace) { if (chars.Length > 0) chars.Length--; }
            else if (!char.IsControl(key.KeyChar)) chars.Append(key.KeyChar);
        }
        Console.WriteLine();
        return chars.ToString();
    }

    private class CliException(string message) : Exception(message);
}

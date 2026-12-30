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
///   lookup-bands                 look up the bands that haven't been yet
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
                "lookup-bands" => await LookUpBandsAsync(sp),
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
        return await LookUpBandsAsync(sp);
    }

    /// <summary>What the site does by itself in the background, now and with its answers on screen.</summary>
    private static async Task<int> LookUpBandsAsync(IServiceProvider sp)
    {
        var db = sp.GetRequiredService<ConcertsDbContext>();
        var meta = sp.GetRequiredService<BandMetadataService>();
        var failed = 0;
        foreach (var band in await db.Bands.Where(b => b.SyncedAt == null).OrderBy(b => b.Name).ToListAsync())
        {
            if (await meta.RefreshAsync(band))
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

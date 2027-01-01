using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Concerts.Api.Data;

public class ConcertsDbContext(DbContextOptions<ConcertsDbContext> options)
    : IdentityDbContext<AppUser>(options)
{
    public DbSet<Concert> Concerts => Set<Concert>();
    public DbSet<Act> Acts => Set<Act>();
    public DbSet<Band> Bands => Set<Band>();
    public DbSet<BandImage> BandImages => Set<BandImage>();
    public DbSet<Venue> Venues => Set<Venue>();
    public DbSet<Tour> Tours => Set<Tour>();
    public DbSet<Festival> Festivals => Set<Festival>();
    public DbSet<EventLogo> EventLogos => Set<EventLogo>();
    public DbSet<ConcertPoster> ConcertPosters => Set<ConcertPoster>();
    public DbSet<Photo> Photos => Set<Photo>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<Concert>(e =>
        {
            e.Property(c => c.Kind).HasConversion<string>().HasMaxLength(20);
            e.Property(c => c.Name).HasMaxLength(300);
            e.Property(c => c.TicketPrice).HasPrecision(10, 2);
            e.Property(c => c.Currency).HasMaxLength(3);
            e.Property(c => c.Rating).HasPrecision(4, 1);
            e.Property(c => c.Notes).HasMaxLength(4000);
            // deleting a venue, tour or festival never takes a concert with it
            e.HasOne(c => c.Venue).WithMany(v => v.Concerts).HasForeignKey(c => c.VenueId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(c => c.Tour).WithMany(t => t.Concerts).HasForeignKey(c => c.TourId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(c => c.Festival).WithMany(f => f.Concerts).HasForeignKey(c => c.FestivalId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(c => new { c.Year, c.Date });
        });

        builder.Entity<Act>(e =>
        {
            e.Property(a => a.Role).HasConversion<string>().HasMaxLength(20);
            e.Property(a => a.Rating).HasPrecision(4, 1);
            e.Property(a => a.Notes).HasMaxLength(2000);
            e.Property(a => a.SetlistFmId).HasMaxLength(20);
            e.Property(a => a.SetlistFmUrl).HasMaxLength(500);
            e.HasOne(a => a.Concert).WithMany(c => c.Acts).HasForeignKey(a => a.ConcertId).OnDelete(DeleteBehavior.Cascade);
            // a band with concerts can't be deleted from under them
            e.HasOne(a => a.Band).WithMany(b => b.Acts).HasForeignKey(a => a.BandId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(a => new { a.ConcertId, a.BandId }).IsUnique();
        });

        builder.Entity<Band>(e =>
        {
            e.Property(b => b.Name).HasMaxLength(200);
            e.Property(b => b.Country).HasMaxLength(200);
            e.Property(b => b.Bio).HasMaxLength(8000);
            e.Property(b => b.Website).HasMaxLength(500);
            e.Property(b => b.AudioDbId).HasMaxLength(20);
            e.Property(b => b.MusicBrainzId).HasMaxLength(36);
            e.HasIndex(b => b.Name);
        });

        builder.Entity<BandImage>(e =>
        {
            e.HasKey(i => new { i.BandId, i.Kind });
            e.Property(i => i.Kind).HasConversion<string>().HasMaxLength(20);
            e.Property(i => i.ContentType).HasMaxLength(40);
            e.Property(i => i.SourceUrl).HasMaxLength(1000);
            e.Property(i => i.Credit).HasMaxLength(200);
            e.Property(i => i.CreditUrl).HasMaxLength(1000);
            e.HasOne(i => i.Band).WithMany().HasForeignKey(i => i.BandId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<Venue>(e =>
        {
            e.Property(v => v.Name).HasMaxLength(200);
            e.Property(v => v.Street).HasMaxLength(300);
            e.Property(v => v.City).HasMaxLength(200);
            e.Property(v => v.Region).HasMaxLength(200);
            e.Property(v => v.Postcode).HasMaxLength(20);
            e.Property(v => v.Country).HasMaxLength(100);
            e.Property(v => v.CountryCode).HasMaxLength(2);
            e.Property(v => v.Website).HasMaxLength(500);
            e.Property(v => v.OsmType).HasMaxLength(10);
            e.Property(v => v.WikidataId).HasMaxLength(20);
            e.HasIndex(v => v.Name);
        });

        builder.Entity<Tour>(e =>
        {
            e.Property(t => t.Name).HasMaxLength(300);
            e.HasOne(t => t.Band).WithMany().HasForeignKey(t => t.BandId).OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<Festival>(e => e.Property(f => f.Name).HasMaxLength(300));

        builder.Entity<EventLogo>(e =>
        {
            e.Property(l => l.ContentType).HasMaxLength(40);
            e.Property(l => l.SourceUrl).HasMaxLength(1000);
            e.HasOne(l => l.Tour).WithOne().HasForeignKey<EventLogo>(l => l.TourId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(l => l.Festival).WithOne().HasForeignKey<EventLogo>(l => l.FestivalId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<ConcertPoster>(e =>
        {
            e.HasKey(p => p.ConcertId);
            e.HasOne(p => p.Concert).WithOne().HasForeignKey<ConcertPoster>(p => p.ConcertId).OnDelete(DeleteBehavior.Cascade);
            e.Property(p => p.ContentType).HasMaxLength(40);
        });

        builder.Entity<Photo>(e =>
        {
            e.Property(p => p.Key).HasMaxLength(32);
            e.Property(p => p.Hash).HasMaxLength(64);
            // its files are deleted by whoever deletes the concert (ConcertsEndpoints)
            e.HasOne(p => p.Concert).WithMany(c => c.Photos).HasForeignKey(p => p.ConcertId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(p => p.Act).WithMany().HasForeignKey(p => p.ActId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(p => p.Hash).IsUnique();
        });
    }

    // Both overloads: SaveChanges() and SaveChangesAsync(ct) end up here, so every save path is covered.
    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        BeforeSave();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        BeforeSave();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void BeforeSave()
    {
        TrimText();
        var now = DateTime.UtcNow;
        foreach (var entry in ChangeTracker.Entries<ITimestamped>())
        {
            var entity = entry.Entity;
            if (entry.State == EntityState.Added)
            {
                entity.CreatedAt = now;
                entity.UpdatedAt = now;
            }
            else if (entry.State == EntityState.Modified)
            {
                entity.UpdatedAt = now;
            }
        }
    }

    /// <summary>
    /// Trims every text field of the app's own records before they're written, whichever endpoint or background
    /// job wrote them. Optional fields left blank become null; lists of text (genres, companions) lose blank
    /// entries. Identity's tables (users, roles, keys) are left alone.
    /// </summary>
    private void TrimText()
    {
        foreach (var entry in ChangeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified)) continue;
            if (entry.Metadata.ClrType.Namespace != typeof(Concert).Namespace || entry.Entity is AppUser) continue;
            // keys are left alone: EF won't let a tracked record's key change
            foreach (var prop in entry.Properties.Where(p => !p.Metadata.IsPrimaryKey()))
            {
                switch (prop.CurrentValue)
                {
                    case string text:
                        var trimmed = text.Trim();
                        var value = trimmed.Length == 0 && prop.Metadata.IsNullable ? null : trimmed;
                        if (!Equals(value, text)) prop.CurrentValue = value;
                        break;
                    case List<string> list when list.Any(x => x.Length == 0 || x.Trim().Length != x.Length):
                        prop.CurrentValue = list.Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
                        break;
                }
            }
        }
    }
}

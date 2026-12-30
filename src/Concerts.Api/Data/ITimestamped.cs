namespace Concerts.Api.Data;

/// <summary>Records whose dates ConcertsDbContext fills in whenever they're saved.</summary>
public interface ITimestamped
{
    DateTime CreatedAt { get; set; }
    DateTime UpdatedAt { get; set; }
}

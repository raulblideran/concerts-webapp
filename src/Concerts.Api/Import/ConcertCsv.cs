using System.Globalization;
using Concerts.Api.Data;
using CsvHelper;
using CsvHelper.Configuration;

namespace Concerts.Api.Import;

/// <summary>The export: a row per concert, with its openers and their ratings in one column each.</summary>
public static class ConcertCsv
{
    public static string Write(IEnumerable<Concert> concerts)
    {
        using var text = new StringWriter();
        // a cell starting with = + - @ would run as a formula in a spreadsheet
        using var csv = new CsvWriter(text, new CsvConfiguration(CultureInfo.InvariantCulture) { InjectionOptions = InjectionOptions.Escape });
        foreach (var name in (string[])["Date", "Last day", "Year", "Concert", "Kind", "Headliners", "Openers", "Tour", "Festival", "Venue", "City", "Country", "Ticket price", "Currency", "Rating", "Band ratings", "With", "Notes"])
            csv.WriteField(name);
        csv.NextRecord();
        foreach (var c in concerts)
        {
            var acts = c.Acts.OrderBy(a => a.Order).ToList();
            string Names(ActRole role) => string.Join("; ", acts.Where(a => a.Role == role).Select(a => a.Band.Name));
            static string Number(decimal? n) => n?.ToString("0.##", CultureInfo.InvariantCulture) ?? "";
            csv.WriteField(c.Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "");
            csv.WriteField(c.EndDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "");
            csv.WriteField(c.Year);
            csv.WriteField(c.Title());
            csv.WriteField(c.Kind.ToString());
            csv.WriteField(Names(ActRole.Headliner));
            csv.WriteField(Names(ActRole.Opener));
            csv.WriteField(c.Tour?.Name ?? "");
            csv.WriteField(c.Festival?.Name ?? "");
            csv.WriteField(c.Venue?.Name ?? "");
            csv.WriteField(c.Venue?.City ?? "");
            csv.WriteField(c.Venue?.Country ?? "");
            csv.WriteField(c.TicketPrice?.ToString("0.00", CultureInfo.InvariantCulture) ?? "");
            csv.WriteField(c.TicketPrice is null ? "" : c.Currency);
            csv.WriteField(Number(c.Rating));
            csv.WriteField(string.Join("; ", acts.Where(a => a.Rating is not null).Select(a => $"{a.Band.Name} {Number(a.Rating)}")));
            csv.WriteField(string.Join("; ", c.Companions));
            csv.WriteField(c.Notes ?? "");
            csv.NextRecord();
        }
        return text.ToString();
    }
}

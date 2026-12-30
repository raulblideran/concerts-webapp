using System.Globalization;
using System.Text;

namespace Concerts.Api.Services;

public static class Names
{
    /// <summary>
    /// A name to compare by: "Guns N’ Roses", "Guns N' Roses" and "guns n roses" are the same band, "Motörhead" is
    /// "motorhead" and "The Devil Wears Prada" is "devil wears prada". A name with nothing left (all symbols) stays as it is.
    /// </summary>
    public static string Key(string name)
    {
        var sb = new StringBuilder();
        foreach (var c in name.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
            else if (c == '&') sb.Append(" and ");
            else if (c is not ('\'' or '’' or '‘' or '.')) sb.Append(' ');
        }
        var words = sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length > 1 && words[0] == "the" && words[1] != "the") words = words[1..];
        return words.Length == 0 ? name.Trim().ToLowerInvariant() : string.Join(' ', words);
    }

    public static bool Same(string a, string b) => Key(a) == Key(b);

    /// <summary>
    /// Whether a name could be what's being typed: each word starts one of its words, or it's a slip or two away. A
    /// search that has nothing better answers with whoever is popular.
    /// </summary>
    public static bool Suits(string typed, string name)
    {
        string t = Key(typed), n = Key(name);
        var words = n.Split(' ');
        if (t.Split(' ').All(w => words.Any(x => x.StartsWith(w, StringComparison.Ordinal))) || n.StartsWith(t, StringComparison.Ordinal)) return true;
        var slips = t.Length < 4 ? 0 : t.Length < 8 ? 1 : 2;
        return Slips(t, n) <= slips || (n.Length > t.Length && Slips(t, n[..t.Length]) <= slips);
    }

    // how many letters have to change to get from one to the other
    private static int Slips(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var corner = row[0];
            row[0] = i;
            for (var j = 1; j <= b.Length; j++)
                (corner, row[j]) = (row[j], Math.Min(Math.Min(row[j], row[j - 1]) + 1, corner + (a[i - 1] == b[j - 1] ? 0 : 1)));
        }
        return row[b.Length];
    }

    /// <summary>
    /// The names that say more than what was typed ("Avatar the Last Airbender in Concert" for "Avatar: The Last
    /// Airbender"), to be offered when nobody has exactly that name.
    /// </summary>
    public static List<string> Longer(string typed, IEnumerable<string> names)
    {
        var key = Key(typed);
        return names.Where(n => Key(n) is var k && k != key && $" {k} ".Contains($" {key} ", StringComparison.Ordinal)).DistinctBy(Key).Take(5).ToList();
    }
}

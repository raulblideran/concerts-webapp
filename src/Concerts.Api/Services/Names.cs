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

    /// <summary>Whether every word of one name is in the other, and at least two of them say something: "City Hall" and "Sheffield City Hall".</summary>
    public static bool Within(string shorter, string longer)
    {
        var words = Key(shorter).Split(' ').Where(w => !Little.Contains(w)).ToHashSet();
        return words.Count >= 2 && words.IsSubsetOf(Key(longer).Split(' '));
    }

    private static readonly HashSet<string> Little = ["the", "a", "an", "of", "and", "in", "on", "at", "to", "for", "with"];
    private static readonly HashSet<string> Extra = ["in", "concert", "live", "orchestra", "symphony", "philharmonic", "show", "tour", "anniversary", "experience"];

    /// <summary>
    /// What to search for in turn when a search wants every word to match: what was typed, that without the words a show
    /// is sold with ("orchestra", "in concert"), and then without its last word, and the one before. Two words that say
    /// something have to be left: "lord of the" would find anybody.
    /// </summary>
    public static IEnumerable<string> Shorter(string typed)
    {
        var words = Key(typed).Split(' ');
        var tries = new List<string[]> { words, words.Where(w => !Extra.Contains(w)).ToArray() };
        for (var n = tries[1].Length - 1; n >= 2; n--) tries.Add(tries[1][..n]);
        return tries.Where((t, i) => i == 0 || (t.Count(w => !Little.Contains(w)) >= 2 && !Little.Contains(t[^1]))).Select(t => string.Join(' ', t)).Distinct();
    }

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

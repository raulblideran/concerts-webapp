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
}

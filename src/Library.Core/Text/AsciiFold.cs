namespace Library.Core.Text;

/// <summary>
/// Folds accented Latin letters to ASCII. The build runs in globalization-invariant mode, where <c>string.Normalize</c>
/// leaves non-ASCII letters alone, so slugs and title matching need their own table; it covers the Latin scripts of
/// the languages the shelf may hold. Anything else is returned unchanged.
/// </summary>
public static class AsciiFold
{
    private static readonly Dictionary<char, string> Table = Build();

    public static string Fold(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.All(char.IsAscii))
        {
            return text;
        }

        var sb = new System.Text.StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (Table.TryGetValue(c, out var replacement))
            {
                sb.Append(replacement);
            }
            else
            {
                sb.Append(c);
            }
        }

        return sb.ToString();
    }

    private static Dictionary<char, string> Build()
    {
        var table = new Dictionary<char, string>();
        void Add(string from, string to)
        {
            foreach (var c in from)
            {
                table[c] = to;
            }
        }

        Add("àáâãäåāăą", "a");
        Add("ÀÁÂÃÄÅĀĂĄ", "A");
        Add("çćčĉċ", "c");
        Add("ÇĆČĈĊ", "C");
        Add("ďđ", "d");
        Add("ĎĐ", "D");
        Add("èéêëēĕėęě", "e");
        Add("ÈÉÊËĒĔĖĘĚ", "E");
        Add("ğĝġģ", "g");
        Add("ĞĜĠĢ", "G");
        Add("ĥħ", "h");
        Add("ĤĦ", "H");
        Add("ìíîïĩīĭįı", "i");
        Add("ÌÍÎÏĨĪĬĮİ", "I");
        Add("ĵ", "j");
        Add("Ĵ", "J");
        Add("ķ", "k");
        Add("Ķ", "K");
        Add("ĺļľŀł", "l");
        Add("ĹĻĽĿŁ", "L");
        Add("ñńņňŉ", "n");
        Add("ÑŃŅŇ", "N");
        Add("òóôõöøōŏő", "o");
        Add("ÒÓÔÕÖØŌŎŐ", "O");
        Add("ŕŗř", "r");
        Add("ŔŖŘ", "R");
        Add("śŝşšș", "s");
        Add("ŚŜŞŠȘ", "S");
        Add("ţťŧț", "t");
        Add("ŢŤŦȚ", "T");
        Add("ùúûüũūŭůűų", "u");
        Add("ÙÚÛÜŨŪŬŮŰŲ", "U");
        Add("ŵ", "w");
        Add("Ŵ", "W");
        Add("ýÿŷ", "y");
        Add("ÝŸŶ", "Y");
        Add("źżž", "z");
        Add("ŹŻŽ", "Z");
        table['ß'] = "ss";
        table['æ'] = "ae";
        table['Æ'] = "AE";
        table['œ'] = "oe";
        table['Œ'] = "OE";
        table['þ'] = "th";
        table['Þ'] = "Th";
        table['ð'] = "d";
        table['Ð'] = "D";
        return table;
    }
}

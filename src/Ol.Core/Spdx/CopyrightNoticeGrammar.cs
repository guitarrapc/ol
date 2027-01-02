namespace Ol.Core.Spdx;

/// <summary>Tests whether a whole line is a copyright notice of a closed grammar.</summary>
/// <remarks>
/// The grammar stands in <c>spdx.md</c>. A line that it does not read to the last character is no notice, so a word, a
/// mark or a second sentence that no rule names refuses the line. A rule that accepts a free word does so only at its
/// place in a form, never because the word could belong to a name.
/// </remarks>
internal ref struct CopyrightNoticeGrammar
{
    /// <summary>The most words in front of the word that shows an organization or a group.</summary>
    private const int MaximumNameWords = 4;

    /// <summary>The most words of a holder that nothing else shows to be one. Three words are enough for a condition.</summary>
    private const int MaximumPlainNameWords = 2;

    private static readonly string[] OrganizationWords = ["Inc", "Ltd", "Limited", "LLC", "Corp", "Corporation", "Co", "Company", "GmbH", "AG", "S.A", "B.V", "Foundation"];

    private static readonly string[] RoleWords = ["Authors", "Contributors", "Developers", "Team"];

    private static readonly string[] FurtherHolders = ["Authors", "Contributors", "Affiliates", "Subsidiaries", "Others"];

    private readonly ReadOnlySpan<char> line;
    private int position;

    private CopyrightNoticeGrammar(ReadOnlySpan<char> line) => this.line = line;

    /// <summary>Tests whether the line, without its line break and without marks around it, is one notice.</summary>
    public static bool IsNotice(ReadOnlySpan<char> line)
    {
        var reader = new CopyrightNoticeGrammar(line);
        if (!reader.ReadMark(out var isItemNumber)) return false;
        if (reader.ReadYears())
        {
            reader.ReadHolder();
        }
        else if (isItemNumber || !reader.ReadProject())
        {
            return false;
        }

        reader.ReadReserved();
        return reader.AtEnd;
    }

    private bool AtEnd
    {
        get
        {
            SkipSpaces();
            return position == line.Length;
        }
    }

    /// <summary>Mark = "Copyright" [ Sign ] | Sign [ "Copyright" ]. "(c)" alone can also number an item of a list.</summary>
    private bool ReadMark(out bool isItemNumber)
    {
        var hasWord = ReadKeyword("Copyright");
        var hasSign = ReadSymbol("©");
        var hasLetter = !hasSign && ReadSymbol("(c)");
        hasWord = hasWord || ((hasSign || hasLetter) && ReadKeyword("Copyright"));
        isItemNumber = hasLetter && !hasWord;
        return hasWord || hasSign || hasLetter;
    }

    /// <summary>Years = YearRange { "," YearRange } [ "," ] and YearRange = Year [ "-" [ Year | "present" ] ].</summary>
    private bool ReadYears()
    {
        if (!ReadYear()) return false;
        while (true)
        {
            if (ReadSymbol("-") || ReadSymbol("–"))
            {
                if (!ReadYear()) ReadKeyword("present");
            }

            if (!ReadSymbol(",") || !ReadYear()) return true;
        }
    }

    private bool ReadYear()
    {
        SkipSpaces();
        var rest = line[position..];
        if (rest.Length < 4 || !(rest.StartsWith("19") || rest.StartsWith("20")) || !char.IsAsciiDigit(rest[2]) || !char.IsAsciiDigit(rest[3])) return false;
        if (rest.Length > 4 && SpdxLicenseTemplateProgram.IsWordPart(rest[4])) return false;
        position += 4;
        return true;
    }

    /// <summary>Holder = Project | Group | Organization | PlainName, each with [ Further ]. Leaves the position when none is complete.</summary>
    private void ReadHolder()
    {
        if (ReadProject()) return;
        var start = position;
        ReadKeyword("The");
        var words = 0;
        while (true)
        {
            var before = position;
            var followsComma = words != 0 && ReadSymbol(",");
            var word = ReadWord();
            if (words != 0 && IsOneOf(word, OrganizationWords, StringComparison.Ordinal))
            {
                ReadSymbol(".");
                ReadFurther();
                return;
            }

            if (words != 0 && !followsComma && IsOneOf(word, RoleWords, StringComparison.OrdinalIgnoreCase)) return;
            if (followsComma || !IsNameWord(word) || words == MaximumNameWords)
            {
                position = before;
                break;
            }

            words++;
        }

        if (words is 0 or > MaximumPlainNameWords) position = start;
        else ReadFurther();
    }

    /// <summary>Project = "The" Identifier Role. Only here can a name be written without a capital, as in "The fast_float authors".</summary>
    private bool ReadProject()
    {
        var start = position;
        if (ReadKeyword("The") && ReadWord().Length != 0 && IsOneOf(ReadWord(), RoleWords, StringComparison.OrdinalIgnoreCase)) return true;
        position = start;
        return false;
    }

    /// <summary>Further = "and" [ "its" | "the" | "other" ] FurtherHolder.</summary>
    private void ReadFurther()
    {
        var start = position;
        if (ReadKeyword("and"))
        {
            if (!ReadKeyword("its") && !ReadKeyword("the")) ReadKeyword("other");
            if (IsOneOf(ReadWord(), FurtherHolders, StringComparison.OrdinalIgnoreCase)) return;
        }

        position = start;
    }

    /// <summary>Reserved = [ "." | "," ] [ "All rights reserved" [ "." ] ].</summary>
    private void ReadReserved()
    {
        if (!ReadSymbol(".")) ReadSymbol(",");
        if (ReadKeyword("All") && ReadKeyword("rights") && ReadKeyword("reserved")) ReadSymbol(".");
    }

    /// <summary>A word with a capital. One that names a license names no holder.</summary>
    private static bool IsNameWord(ReadOnlySpan<char> word)
        => word.Length != 0 && char.IsUpper(word[0]) && !word.StartsWith("licen", StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads letters and digits, and the marks that join them inside one word, as in "fast_float", "O'Brien" and "Determined.ai".</summary>
    private ReadOnlySpan<char> ReadWord()
    {
        SkipSpaces();
        var start = position;
        while (position < line.Length)
        {
            if (!SpdxLicenseTemplateProgram.IsWordPart(line[position])
                && !(position > start && line[position] is '.' or '-' or '_' or '\'' or '’' && position + 1 < line.Length && SpdxLicenseTemplateProgram.IsWordPart(line[position + 1]))) break;
            position++;
        }

        return line[start..position];
    }

    private bool ReadKeyword(string keyword)
    {
        var start = position;
        if (ReadWord().Equals(keyword, StringComparison.OrdinalIgnoreCase)) return true;
        position = start;
        return false;
    }

    private bool ReadSymbol(string symbol)
    {
        SkipSpaces();
        if (!line[position..].StartsWith(symbol, StringComparison.OrdinalIgnoreCase)) return false;
        position += symbol.Length;
        return true;
    }

    private void SkipSpaces()
    {
        while (position < line.Length && line[position] is ' ' or '\t' or '\r') position++;
    }

    private static bool IsOneOf(ReadOnlySpan<char> word, string[] words, StringComparison comparison)
    {
        foreach (var candidate in words)
        {
            if (word.Equals(candidate, comparison)) return true;
        }

        return false;
    }
}

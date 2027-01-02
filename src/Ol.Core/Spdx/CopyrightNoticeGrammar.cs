using System.Numerics;

namespace Ol.Core.Spdx;

/// <summary>Tests whether a whole line is a copyright notice of the closed grammar in <c>spdx.md</c>.</summary>
/// <remarks>
/// No rule commits to a position. A rule receives every position at which it may begin, and returns every position at
/// which it can end, so a rule that fails leaves nothing behind and a longer reading never hides a shorter one. The line
/// is a notice when its last position is among the ends. The methods have the names of the rules, and a test compares
/// them with the grammar as the document states it.
/// </remarks>
internal readonly ref struct CopyrightNoticeGrammar
{
    /// <summary>The most words and marks of a line. Each position is one bit, and the position after the last one needs a bit too.</summary>
    private const int MaximumTokens = 63;

    private static readonly string[] OrganizationWords = ["Inc", "Ltd", "Limited", "LLC", "Corp", "Corporation", "Co", "Company", "GmbH", "AG", "S.A", "B.V", "Foundation"];

    private static readonly string[] RoleWords = ["Authors", "Contributors", "Developers", "Team"];

    private static readonly string[] FurtherWords = ["Authors", "Contributors", "Affiliates", "Subsidiaries", "Others"];

    private static readonly string[] OtherWords = ["Copyright", "All", "rights", "reserved", "present", "The", "and", "its", "other"];

    private readonly ReadOnlySpan<char> line;
    private readonly ReadOnlySpan<Range> tokens;

    private CopyrightNoticeGrammar(ReadOnlySpan<char> line, ReadOnlySpan<Range> tokens)
    {
        this.line = line;
        this.tokens = tokens;
    }

    /// <summary>Tests whether the line, without its line break, is one notice.</summary>
    public static bool IsNotice(ReadOnlySpan<char> line)
    {
        Span<Range> tokens = stackalloc Range[MaximumTokens];
        if (!TryReadTokens(line, tokens, out var count)) return false;
        var ends = new CopyrightNoticeGrammar(line, tokens[..count]).CopyrightLine(1);
        return (ends >> count & 1) != 0;
    }

    private ulong CopyrightLine(ulong from)
    {
        var years = Years(Mark(from));
        var ends = years | Holder(years) | Project(WordMark(from));
        ends |= Word(ends, ".") | Word(ends, ",");
        var reserved = Word(Word(Word(ends, "All"), "rights"), "reserved");
        return ends | reserved | Word(reserved, ".");
    }

    private ulong Mark(ulong from) => WordMark(from) | Word(from, "(c)");

    private ulong WordMark(ulong from)
    {
        var word = Word(from, "Copyright");
        var sign = Word(from, "©");
        return word | Word(word, "©") | Word(word, "(c)") | sign | Word(sign | Word(from, "(c)"), "Copyright");
    }

    private ulong Years(ulong from)
    {
        var ends = YearRange(from);
        for (var added = ends; added != 0;)
        {
            added = YearRange(Word(added, ",")) & ~ends;
            ends |= added;
        }

        return ends | Word(ends, ",");
    }

    private ulong YearRange(ulong from)
    {
        var year = Year(from);
        var dash = Word(year, "-") | Word(year, "–");
        return year | dash | Year(dash) | Word(dash, "present");
    }

    private ulong Holder(ulong from)
    {
        var start = from | Word(from, "The");
        var one = NameWord(start);
        var two = NameWord(one);
        var three = NameWord(two);
        var any = one | two | three | NameWord(three);
        var organization = OneOf(any | Word(any, ","), OrganizationWords, StringComparison.Ordinal);
        var named = one | two | organization | Word(organization, ".");
        return Project(from) | OneOf(any, RoleWords) | named | Further(named);
    }

    private ulong Project(ulong from) => OneOf(Identifier(Word(from, "The")), RoleWords);

    private ulong Further(ulong from)
    {
        var and = Word(from, "and");
        return OneOf(and | Word(and, "its") | Word(and, "the") | Word(and, "other"), FurtherWords);
    }

    private ulong Year(ulong from)
    {
        var ends = 0UL;
        for (; TryTake(ref from, out var token, out var end);)
        {
            if (StartsWithYear(token) && token.Length == 4) ends |= end;
        }

        return ends;
    }

    private ulong Identifier(ulong from)
    {
        var ends = 0UL;
        for (; TryTake(ref from, out var token, out var end);)
        {
            if (IsIdentifier(token)) ends |= end;
        }

        return ends;
    }

    private ulong NameWord(ulong from)
    {
        var ends = 0UL;
        for (; TryTake(ref from, out var token, out var end);)
        {
            if (char.IsUpper(token[0]) && IsIdentifier(token)) ends |= end;
        }

        return ends;
    }

    private ulong Word(ulong from, string word)
    {
        var ends = 0UL;
        for (; TryTake(ref from, out var token, out var end);)
        {
            if (token.Equals(word, StringComparison.OrdinalIgnoreCase)) ends |= end;
        }

        return ends;
    }

    private ulong OneOf(ulong from, string[] words, StringComparison comparison = StringComparison.OrdinalIgnoreCase)
    {
        var ends = 0UL;
        for (; TryTake(ref from, out var token, out var end);)
        {
            if (IsOneOf(token, words, comparison)) ends |= end;
        }

        return ends;
    }

    /// <summary>Takes the first position out of a set, with the token that begins there and the position after it.</summary>
    private bool TryTake(ref ulong positions, out ReadOnlySpan<char> token, out ulong end)
    {
        var position = BitOperations.TrailingZeroCount(positions);
        positions &= positions - 1;
        token = default;
        end = 0;
        if (position >= tokens.Length) return false;
        token = line[tokens[position]];
        end = 1UL << (position + 1);
        return true;
    }

    /// <summary>Tests for a word, and not a number, that no rule names and that does not name a license. Otherwise a part of another rule could pass for a name.</summary>
    private static bool IsIdentifier(ReadOnlySpan<char> token)
        => char.IsLetter(token[0]) && !token.StartsWith("licen", StringComparison.OrdinalIgnoreCase)
        && !IsOneOf(token, OrganizationWords, StringComparison.Ordinal) && !IsOneOf(token, RoleWords) && !IsOneOf(token, FurtherWords) && !IsOneOf(token, OtherWords);

    private static bool IsOneOf(ReadOnlySpan<char> token, string[] words, StringComparison comparison = StringComparison.OrdinalIgnoreCase)
    {
        foreach (var word in words)
        {
            if (token.Equals(word, comparison)) return true;
        }

        return false;
    }

    /// <summary>Divides a line into years, words, the sign <c>(c)</c>, and single marks. Only whitespace is left out.</summary>
    private static bool TryReadTokens(ReadOnlySpan<char> line, Span<Range> tokens, out int count)
    {
        count = 0;
        for (var start = 0; start < line.Length;)
        {
            if (line[start] is ' ' or '\t')
            {
                start++;
                continue;
            }

            if (count == tokens.Length) return false;
            var length = TokenLength(line[start..]);
            tokens[count++] = start..(start + length);
            start += length;
        }

        return true;
    }

    private static int TokenLength(ReadOnlySpan<char> rest)
    {
        if (rest.StartsWith("(c)", StringComparison.OrdinalIgnoreCase)) return 3;
        // "2013-2017" is two years, while the marks inside "fast_float", "O'Brien" and "Determined.ai" join one word.
        if (StartsWithYear(rest) && (rest.Length == 4 || !SpdxLicenseTemplateProgram.IsWordPart(rest[4]))) return 4;
        var length = 0;
        while (length < rest.Length && (SpdxLicenseTemplateProgram.IsWordPart(rest[length])
            || (length != 0 && rest[length] is '.' or '-' or '_' or '\'' or '’' && length + 1 < rest.Length && SpdxLicenseTemplateProgram.IsWordPart(rest[length + 1])))) length++;
        return Math.Max(length, 1);
    }

    private static bool StartsWithYear(ReadOnlySpan<char> value)
        => value.Length >= 4 && (value.StartsWith("19") || value.StartsWith("20")) && char.IsAsciiDigit(value[2]) && char.IsAsciiDigit(value[3]);
}

using System.Buffers;
using System.Globalization;
using System.Text;

namespace Ol.Core.Spdx;

/// <summary>Finds the words of an identified document that neither the license text nor a stated rule explains.</summary>
/// <remarks>
/// A word is license text when it belongs to a run of <see cref="SpdxLicenseTextPassages.OwnLength"/> words that the
/// template has. The other words are explained line by line: a title of the license, a copyright notice, an address,
/// or a name between two parts of the license text. Everything else is unexplained, wherever it stands. Nothing here
/// decides what the document resolves.
/// </remarks>
internal static class SpdxLicenseTextRemainder
{
    /// <summary>The most words between two parts of the license text on the same lines that are read as a name.</summary>
    private const int MaximumNameWords = 12;

    private const int MaximumExcerptLength = 80;

    /// <summary>The characters that end a sentence without a space after them, as in Japanese and Chinese.</summary>
    private const string UnspacedSentenceEnds = "。｡．！？";

    /// <summary>The characters that end a line. A carriage return and the line feed after it end one line.</summary>
    private const string LineEnds = "\n\r\u0085\u2028\u2029";

    /// <summary>The words that can stand around the name of a license without adding anything to it.</summary>
    private static readonly string[] TitleWords =
    [
        "a", "the", "this", "is", "software", "released", "distributed", "licensed", "available", "under", "terms", "of",
        "license", "licence", "version", "text", "expat", "new", "revised", "modified", "simplified", "clause", "osi", "open", "source", "initiative",
        "spdx", "identifier",
    ];

    /// <summary>The words that end in a period inside a name.</summary>
    private static readonly string[] Abbreviations = ["inc", "ltd", "co", "coop", "corp", "llc", "jr", "sr", "dr", "st", "pty", "pte", "gmbh", "kg", "plc", "al"];

    /// <summary>Creates the words that a line of a title may hold, for one license.</summary>
    public static HashSet<string> CreateTitle(string licenseId, string licenseName)
    {
        var title = new HashSet<string>(TitleWords, StringComparer.OrdinalIgnoreCase);
        Add(title, licenseId);
        Add(title, licenseName);
        return title;

        static void Add(HashSet<string> title, string value)
        {
            var start = 0;
            for (var index = 0; index <= value.Length; index++)
            {
                if (index < value.Length && SpdxLicenseTemplateProgram.IsWordPart(value[index])) continue;
                if (index > start) title.Add(value[start..index]);
                start = index + 1;
            }
        }
    }

    /// <summary>Measures the unexplained words of a document.</summary>
    /// <param name="text">The document.</param>
    /// <param name="foldedText">The folded document, which has the length of <paramref name="text"/>.</param>
    /// <param name="wordBounds">The start and the end of every word of the document, in order.</param>
    /// <param name="own">The runs of words of the license text.</param>
    /// <param name="title">The words of a title, as <see cref="CreateTitle"/> creates them.</param>
    public static UnexplainedLicenseText Measure(ReadOnlySpan<char> text, ReadOnlySpan<char> foldedText, ReadOnlySpan<int> wordBounds, ulong[] own, HashSet<string> title)
    {
        var count = wordBounds.Length / 2;
        var rented = ArrayPool<bool>.Shared.Rent(count);
        try
        {
            var isOwn = rented.AsSpan(0, count);
            SpdxLicenseTextPassages.MarkRuns(foldedText, wordBounds, own, isOwn);
            var document = new Document(text, wordBounds, title);
            var total = 0;
            var firstWord = -1;
            for (var start = 0; start < count;)
            {
                if (isOwn[start])
                {
                    start++;
                    continue;
                }

                var length = isOwn[start..].IndexOf(true);
                var end = length < 0 ? count : start + length;
                var words = MeasureGap(ref document, start, end, out var first);
                if (words != 0 && firstWord < 0) firstWord = first;
                total += words;
                start = end;
            }

            return total == 0 ? UnexplainedLicenseText.None : new UnexplainedLicenseText(total, document.Line(firstWord), document.Excerpt(firstWord));
        }
        finally
        {
            ArrayPool<bool>.Shared.Return(rented);
        }
    }

    /// <summary>Counts the unexplained words in a gap between two parts of the license text, or before or after all of it.</summary>
    private static int MeasureGap(ref Document document, int start, int end, out int first)
    {
        first = -1;
        var unexplained = 0;
        // A line of its own is not where a template leaves a name open, such as the one after "Neither the name of".
        var isName = start != 0 && end != document.Count && !document.HoldsSentenceEnd(start, end);
        for (var lineStart = start; lineStart < end;)
        {
            var lineEnd = lineStart + 1;
            while (lineEnd < end && !document.BreaksLine(lineEnd)) lineEnd++;
            if (!document.IsTitle(lineStart, lineEnd) && !document.IsNotice(lineStart, lineEnd))
            {
                if (first < 0) first = lineStart;
                unexplained += lineEnd - lineStart;
                isName = isName && ((lineStart == start && !document.BreaksLine(start)) || (lineEnd == end && !document.BreaksLine(end)));
            }

            lineStart = lineEnd;
        }

        return isName && unexplained <= MaximumNameWords ? 0 : unexplained;
    }

    private ref struct Document(ReadOnlySpan<char> text, ReadOnlySpan<int> bounds, HashSet<string> title)
    {
        private readonly ReadOnlySpan<char> text = text;
        private readonly ReadOnlySpan<int> bounds = bounds;
        private readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> title = title.GetAlternateLookup<ReadOnlySpan<char>>();

        // The address that was read last. License text inside an address splits its words into many gaps, and reading
        // it again for each of them would take a time that grows with the square of its length.
        private int tokenStart;
        private int tokenEnd;
        private bool isAddress;

        public readonly int Count => bounds.Length / 2;

        public readonly int Start(int word) => bounds[word * 2];

        private readonly ReadOnlySpan<char> Word(int word) => text[bounds[word * 2]..bounds[(word * 2) + 1]];

        private readonly bool Is(int word, string value) => Word(word).Equals(value, StringComparison.OrdinalIgnoreCase);

        /// <summary>Gets the characters between a word and the one before it.</summary>
        private readonly ReadOnlySpan<char> Before(int word) => text[(word == 0 ? 0 : bounds[(word * 2) - 1])..bounds[word * 2]];

        public readonly bool BreaksLine(int word) => Before(word).IndexOfAny(LineEnds) >= 0;

        /// <summary>Gets the line of a word, counted from one.</summary>
        public readonly int Line(int word)
        {
            var line = 1;
            var rest = text[..Start(word)];
            while (rest.IndexOfAny(LineEnds) is >= 0 and var index)
            {
                line++;
                rest = rest[(index + (rest[index..].StartsWith("\r\n") ? 2 : 1))..];
            }

            return line;
        }

        /// <summary>Tests whether the words only name the license.</summary>
        public bool IsTitle(int start, int end)
        {
            for (var word = start; word < end; word++)
            {
                if (!title.Contains(Word(word)) && !IsAddress(word)) return false;
            }

            return true;
        }

        /// <summary>Tests whether the words are a copyright notice: what it covers, a mark, and names and years without a second sentence.</summary>
        public bool IsNotice(int start, int end)
        {
            // The template's own "Copyright" can stand before the words, as in the Apache-2.0 appendix.
            var mark = start;
            if (start != 0 && !BreaksLine(start) && IsMark(start - 1)) return !HoldsSentenceEnd(start, end);
            while (mark < end && !IsMark(mark) && !IsReserved(mark, end)) mark++;
            if (mark == end || !IsReserved(mark, end) && !NamesAHolder(mark, end)) return false;
            for (var word = start; word < mark; word++)
            {
                if (!title.Contains(Word(word)) && !Is(word, "portions") && !Is(word, "all")) return false;
            }

            return !HoldsSentenceEnd(mark, end);
        }

        /// <summary>Tells a notice from a sentence about copyright and from the third item of a list, which begin with the same words.</summary>
        private readonly bool NamesAHolder(int mark, int end)
        {
            // The sign is not a word, so the name after it is the marked word itself.
            var name = Is(mark, "copyright") || Is(mark, "copr") || Is(mark, "c") ? mark + 1 : mark;
            if (!Is(mark, "c") && name < end && (Is(name, "by") || Is(name, "the") || IsMark(name) && name != mark || !char.IsLower(Word(name)[0]))) return true;
            for (var word = mark; word < end; word++)
            {
                if (char.IsAsciiDigit(Word(word)[0])) return true;
            }

            return false;
        }

        /// <summary>Tests whether a sentence ends between the words and another one that is not part of a notice follows.</summary>
        public bool HoldsSentenceEnd(int start, int end)
        {
            for (var word = start + 1; word < end; word++)
            {
                var gap = Before(word);
                var endsWithoutSpace = gap.IndexOfAny(UnspacedSentenceEnds) >= 0;
                if ((!endsWithoutSpace && !EndsSentence(gap)) || IsMark(word) || IsAddress(word) || IsReserved(word, end)) continue;
                if (endsWithoutSpace) return true;
                var previous = Word(word - 1);
                if (previous.Length == 1 && char.IsLetter(previous[0])) continue;
                // A name goes on after an abbreviation, as in "Inc. or its affiliates".
                if (IsAbbreviation(previous) && (char.IsLower(Word(word)[0]) || char.IsDigit(Word(word)[0]) || Word(word).Length == 1 || gap.Contains('&'))) continue;
                if (IsAbbreviation(Word(word))) continue;
                return true;
            }

            return false;
        }

        private static bool EndsSentence(ReadOnlySpan<char> gap)
        {
            var end = gap.IndexOfAny('.', '!', '?');
            if (end < 0 || gap[end..].Contains(',')) return false;
            foreach (var character in gap[end..])
            {
                if (char.IsWhiteSpace(character)) return true;
            }

            return false;
        }

        private static bool IsAbbreviation(ReadOnlySpan<char> word)
        {
            foreach (var abbreviation in Abbreviations)
            {
                if (word.Equals(abbreviation, StringComparison.OrdinalIgnoreCase)) return true;
            }

            return false;
        }

        private readonly bool IsMark(int word)
            => Is(word, "copyright") || Is(word, "copr") || Before(word).Contains('©')
            || (Is(word, "c") && Before(word).EndsWith("(") && text[bounds[(word * 2) + 1]..].StartsWith(")"));

        private readonly bool IsReserved(int word, int end)
            => word + 2 < end && Is(word, "all") && Is(word + 1, "rights") && Is(word + 2, "reserved");

        /// <summary>Tests whether the word belongs to a web or mail address.</summary>
        private bool IsAddress(int word)
        {
            var start = Start(word);
            if (start >= tokenStart && start < tokenEnd) return isAddress;
            while (start != 0 && !IsAddressEnd(text[start - 1])) start--;
            var end = bounds[(word * 2) + 1];
            while (end != text.Length && !IsAddressEnd(text[end])) end++;
            var token = text[start..end];
            var at = token.IndexOf('@');
            tokenStart = start;
            tokenEnd = end;
            isAddress = token.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || token.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                || (at > 0 && token[at..].Contains('.'));
            return isAddress;
        }

        private static bool IsAddressEnd(char value) => char.IsWhiteSpace(value) || value is '<' or '>' or '(' or ')' or '[' or ']' or '"' || UnspacedSentenceEnds.Contains(value);

        /// <summary>Copies a word and the rest of its line without characters that could change how a terminal or a table shows it.</summary>
        public readonly string Excerpt(int word)
        {
            var start = Start(word);
            while (start != 0 && !char.IsWhiteSpace(text[start - 1])) start--;
            var line = text[start..];
            var length = line.IndexOfAny(LineEnds);
            if (length >= 0) line = line[..length];
            var excerpt = new StringBuilder(MaximumExcerptLength + 3);
            foreach (var rune in line.EnumerateRunes())
            {
                var category = Rune.GetUnicodeCategory(rune);
                var isSpace = Rune.IsWhiteSpace(rune) || category is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned;
                if (isSpace && (excerpt.Length == 0 || excerpt[^1] == ' ')) continue;
                if (excerpt.Length >= MaximumExcerptLength) return excerpt.Append("...").ToString();
                if (isSpace) excerpt.Append(' ');
                else excerpt.Append(rune.ToString());
            }

            return excerpt.ToString().TrimEnd();
        }
    }
}

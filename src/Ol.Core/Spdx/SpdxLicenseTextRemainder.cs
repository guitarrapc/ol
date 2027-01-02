using System.Buffers;
using System.Globalization;
using System.Text;

namespace Ol.Core.Spdx;

/// <summary>Finds the words of an identified document that neither the license text nor a stated rule explains.</summary>
/// <remarks>
/// A word is license text when it belongs to a run of <see cref="SpdxLicenseTextPassages.OwnLength"/> words that the
/// template has. The other words are explained line by line: a title of the license, a copyright notice, an address,
/// or a name between two parts of the license text. Everything else is unexplained, wherever it stands.
/// <see cref="Measure"/> only reports these words. <see cref="HoldsOnlyNotices"/> decides whether a document resolves.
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

    /// <summary>The words without capitals that stand inside a name, join two of them, or stand for holders, as in "and its affiliates".</summary>
    private static readonly string[] NameWords =
    [
        "and", "or", "et", "de", "del", "der", "van", "von", "du", "da", "di", "dos", "la", "le", "el", "al", "bin", "ten", "dba", "aka", "the", "of", "to", "for", "project", "present",
        "by", "team", "authors", "contributors", "others", "other", "its", "affiliates", "licensors", "subsidiaries", "individual",
    ];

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

    /// <summary>Tests whether a document that holds the whole license text adds only the license's own notice, copyright notices, titles and addresses.</summary>
    /// <remarks>
    /// <see cref="Measure"/> tells a reader where to look, and may miss a condition. This result lets the document resolve its
    /// license, so it is stricter: words of the template count only in a passage of <see cref="SpdxLicenseTextPassages.PassageLength"/>,
    /// because "You may not use this file" is also part of a longer sentence of Apache-2.0. Every word of a copyright notice has to be
    /// one that can belong to a name, and nothing between two parts of the license text is taken for a name.
    /// </remarks>
    public static bool HoldsOnlyNotices(ReadOnlySpan<char> text, ReadOnlySpan<char> foldedText, ReadOnlySpan<int> wordBounds, ulong[] own, HashSet<string> title)
    {
        var count = wordBounds.Length / 2;
        var rented = ArrayPool<bool>.Shared.Rent(count);
        try
        {
            var isOwn = rented.AsSpan(0, count);
            SpdxLicenseTextPassages.MarkRuns(foldedText, wordBounds, own, isOwn, SpdxLicenseTextPassages.PassageLength);
            var document = new Document(text, wordBounds, title, readsWholeNotice: true);
            for (var start = 0; start < count;)
            {
                if (isOwn[start])
                {
                    start++;
                    continue;
                }

                var end = start + 1;
                while (end < count && !isOwn[end] && !document.BreaksLine(end)) end++;
                if (!document.IsTitle(start, end) && !document.IsNotice(start, end)) return false;
                start = end;
            }

            return true;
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
        // The marker of a list item does not end a sentence, as in "c. Neither the name of".
        var nameStart = end - start > 1 && document.IsListMarker(start) ? start + 1 : start;
        var isName = start != 0 && end != document.Count && document.FindSentenceEnd(nameStart, end) == end;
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

    private ref struct Document(ReadOnlySpan<char> text, ReadOnlySpan<int> bounds, HashSet<string> title, bool readsWholeNotice = false)
    {
        private readonly ReadOnlySpan<char> text = text;
        private readonly ReadOnlySpan<int> bounds = bounds;
        private readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> title = title.GetAlternateLookup<ReadOnlySpan<char>>();
        private readonly bool readsWholeNotice = readsWholeNotice;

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

        /// <summary>Tests whether the words are copyright notices. Each sentence has to be one on its own, or a title.</summary>
        public bool IsNotice(int start, int end)
        {
            // The template's own "Copyright" can stand before the words, as in the Apache-2.0 appendix.
            var continuesNotice = start != 0 && !BreaksLine(start) && IsMark(start - 1);
            while (start < end)
            {
                var sentenceEnd = FindSentenceEnd(start, end);
                if (!(continuesNotice && (!readsWholeNotice || HoldsOnlyNames(start, sentenceEnd)) || IsTitle(start, sentenceEnd) || IsNoticeSentence(start, sentenceEnd))) return false;
                continuesNotice = false;
                start = sentenceEnd;
            }

            return true;
        }

        /// <summary>Tests whether a sentence states what a notice covers, a mark, and a holder or a year.</summary>
        private bool IsNoticeSentence(int start, int end)
        {
            var mark = start;
            while (mark < end && !IsMark(mark) && !IsReserved(mark, end))
            {
                if (!title.Contains(Word(mark)) && !Is(mark, "portions")) return false;
                mark++;
            }

            return mark < end && (IsReserved(mark, end) || NamesAHolder(mark, end));
        }

        /// <summary>Tells a notice from a sentence about copyright and from the third item of a list, which begin with the same words.</summary>
        private bool NamesAHolder(int mark, int end)
        {
            // The sign is not a word, so the name after it is the marked word itself.
            var isListItem = Is(mark, "c");
            var name = mark;
            while (name < end && (Is(name, "copyright") || Is(name, "copr") || Is(name, "c"))) name++;
            if (readsWholeNotice) return name != end && HoldsOnlyNames(name, end - name >= 3 && IsReserved(end - 3, end) ? end - 3 : end);
            // "Copyright (c)" and "Copyright ©" begin no sentence, so any name can follow.
            if (!isListItem && (name - mark > 1 || (name != mark && name < end && IsMark(name)))) return true;
            if (name == end) return false;
            if (IsYear(Word(name))) return true;
            var year = name;
            while (year < end && !IsYear(Word(year))) year++;
            var hasYear = year < end;
            if (isListItem && !hasYear) return false;
            // An account or a name without capitals cannot be told from other words, so it is only read when it is short: "jane doe 2024".
            var first = hasYear && year - name <= 2 && !char.IsAsciiDigit(Word(name)[0]) && !char.IsAsciiDigit(Word(year - 1)[0]) ? year : name;
            // A script without capitals does not show which words are names.
            while (first < end && char.IsLetter(Word(first)[0]) && !char.IsUpper(Word(first)[0]) && !char.IsLower(Word(first)[0])) first++;
            // "Jane Doe, all rights reserved": a sentence ends after these words, and they are not part of the name.
            if (end - first >= 3 && IsReserved(end - 3, end)) end -= 3;
            return HoldsOnlyNames(first, end);
        }

        /// <summary>Gets the word after the sentence that begins at a word, or the end when no other sentence follows. "All rights reserved" ends one without a period.</summary>
        public int FindSentenceEnd(int start, int end)
        {
            for (var word = start; word < end; word++)
            {
                if (word != start && EndsSentence(Before(word)) && !ContinuesName(word, end)) return word;
                if (IsReserved(word, end)) return word + 3;
            }

            return end;
        }

        /// <summary>
        /// Tests whether a word goes on with a name although a period stands before it, as in "J. Doe", "Example Inc. and its
        /// affiliates" and "Yahoo! Inc.". All words up to the next end of a sentence have to belong to names, as they do not
        /// in "X. Commercial use is prohibited". It reads no further, because the next part is read from its own start.
        /// </summary>
        private bool ContinuesName(int word, int end)
        {
            var gap = Before(word);
            if (gap.IndexOfAny(UnspacedSentenceEnds) >= 0) return false;
            if (!IsOneOf(Word(word), Abbreviations))
            {
                var previous = Word(word - 1);
                if (gap.IndexOfAny('!', '?') >= 0 || !(IsOneOf(previous, Abbreviations) || (previous.Length == 1 && (char.IsUpper(previous[0]) || char.IsLower(previous[0]))))) return false;
            }

            var next = word + 1;
            while (next < end && !EndsSentence(Before(next))) next++;
            return HoldsOnlyNames(word, next);
        }

        private bool HoldsOnlyNames(int start, int end)
        {
            for (var word = start; word < end; word++)
            {
                if (!IsNameWord(word, end) && !IsAddress(word)) return false;
            }

            return true;
        }

        private readonly bool IsNameWord(int word, int end)
        {
            var value = Word(word);
            // "z. s. p. o."
            if (value.Length == 1 && text[bounds[(word * 2) + 1]..].StartsWith(".")) return true;
            // "Amazon.com", whose period stands between two words without a space.
            if (Before(word) is ".") return true;
            // "The containerd Authors" and "The fast_float authors"
            var authors = word + 1 < end && Before(word + 1) is "_" ? word + 2 : word + 1;
            if (authors < end && Before(authors) is " " && (Is(authors, "authors") || Is(authors, "contributors"))) return true;
            // A number alone is no name, as in "30 days", but "37signals" is one.
            if (char.IsAsciiDigit(value[0])) return IsYear(value) || value.IndexOfAnyExceptInRange('0', '9') >= 0;
            // The capital can stand later, as in "jQuery".
            return char.IsUpper(value[0]) || value.IndexOfAnyInRange('A', 'Z') >= 0 || IsMark(word) || IsOneOf(value, NameWords);
        }

        private static bool IsYear(ReadOnlySpan<char> word)
            => word.Length == 4 && (word.StartsWith("19") || word.StartsWith("20")) && char.IsAsciiDigit(word[2]) && char.IsAsciiDigit(word[3]);

        /// <summary>Tests whether a word is a letter or a digit that begins a line and numbers an item, as in "c." and "3)".</summary>
        public readonly bool IsListMarker(int word)
            => Word(word).Length == 1 && BreaksLine(word) && bounds[(word * 2) + 1] < text.Length && text[bounds[(word * 2) + 1]] is ('.' or ')');

        private static bool EndsSentence(ReadOnlySpan<char> gap)
        {
            if (gap.IndexOfAny(UnspacedSentenceEnds) >= 0) return true;
            var end = gap.IndexOfAny('.', '!', '?');
            // In "Example Inc., Jane Doe" the period belongs to the name.
            if (end < 0 || gap[(end + 1)..].StartsWith(",")) return false;
            foreach (var character in gap[end..])
            {
                if (char.IsWhiteSpace(character)) return true;
            }

            return false;
        }

        private static bool IsOneOf(ReadOnlySpan<char> word, string[] words)
        {
            foreach (var candidate in words)
            {
                if (word.Equals(candidate, StringComparison.OrdinalIgnoreCase)) return true;
            }

            return false;
        }

        private readonly bool IsMark(int word)
            => Is(word, "copyright") || Is(word, "copr") || HoldsSign(Before(word))
            || (Is(word, "c") && Before(word).EndsWith("(") && text[bounds[(word * 2) + 1]..].StartsWith(")"));

        /// <summary>Tests whether a copyright sign stands directly before a word, and not at the end of the line or the sentence before it.</summary>
        private static bool HoldsSign(ReadOnlySpan<char> gap)
        {
            var sign = gap.LastIndexOf('©');
            return sign >= 0 && gap[sign..].IndexOfAny(LineEnds) < 0 && !EndsSentence(gap[sign..]);
        }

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
            isAddress = token.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || token.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || token.StartsWith("www.", StringComparison.OrdinalIgnoreCase)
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

using System.Runtime.InteropServices;

namespace Ol.Core.Spdx;

/// <summary>Removes notices from both ends of a document, so that the rest can be matched like any other document.</summary>
/// <remarks>
/// This type never decides what a document resolves. It removes only whole blocks of two forms, and whatever it does
/// not know stays in the document, where the template refuses it. It shares no rule with
/// <see cref="SpdxLicenseTextRemainder"/>, which shows words to a reader and may therefore explain too much.
/// </remarks>
internal static class SpdxLicenseTextNotices
{
    /// <summary>The words without capitals that can stand between or after the names of holders.</summary>
    private static readonly string[] JoiningWords = ["and", "or", "the", "of", "de", "van", "von", "by", "its", "team", "authors", "contributors", "affiliates", "others", "present"];

    /// <summary>The words that end in a period inside a name.</summary>
    private static readonly string[] Abbreviations = ["inc", "ltd", "co", "corp", "llc", "jr", "sr", "gmbh"];

    /// <summary>The characters that can stand between the words of a name.</summary>
    private const string NameSeparators = " \t.,-–&'’()/+_©";

    /// <summary>The text blocks that a template marks as optional, each up to the end of its sentence or paragraph.</summary>
    /// <param name="Blocks">The hash of the words of each block.</param>
    /// <param name="MaximumWords">The number of words of the longest block.</param>
    public sealed record OptionalText(HashSet<ulong> Blocks, int MaximumWords);

    /// <summary>Divides the optional text of a template into sentences. A blank line ends one as well, as it does below a heading, unless the document writes both parts in one line.</summary>
    public static OptionalText CreateOptionalText(List<string> parts)
    {
        var blocks = new HashSet<ulong>();
        var maximum = 0;
        var words = new List<ulong>();
        foreach (var part in parts)
        {
            Add(part, endsAtBlankLine: true);
            Add(part, endsAtBlankLine: false);
        }

        return new OptionalText(blocks, maximum);

        void Add(string part, bool endsAtBlankLine)
        {
            var start = 0;
            for (var index = 0; index <= part.Length; index++)
            {
                if (index < part.Length && !EndsSentenceAt(part, index) && !(endsAtBlankLine && EndsParagraphAt(part, index))) continue;
                words.Clear();
                SpdxLicenseTextPassages.AddWords(part.AsSpan(start, index - start), words);
                start = index;
                if (words.Count == 0) continue;
                blocks.Add(SpdxLicenseTextPassages.Hash(CollectionsMarshal.AsSpan(words)));
                maximum = Math.Max(maximum, words.Count);
            }
        }

        static bool EndsSentenceAt(string text, int index) => index > 0 && char.IsWhiteSpace(text[index]) && EndsSentence(text.AsSpan(index - 1, 2));

        static bool EndsParagraphAt(string text, int index) => index > 0 && text[index] == '\n' && text[index - 1] == '\n';
    }

    /// <summary>Finds the part of a document that is left without the notices at its start and its end.</summary>
    /// <param name="text">The document.</param>
    /// <param name="foldedText">The folded document, which has the length of <paramref name="text"/>.</param>
    /// <param name="wordBounds">The start and the end of every word of the document, in order.</param>
    /// <param name="optional">The optional text of the license.</param>
    /// <param name="rest">The part that is left.</param>
    /// <returns><see langword="false" /> when the document begins and ends with no notice, or holds nothing else.</returns>
    public static bool TryRemove(ReadOnlySpan<char> text, ReadOnlySpan<char> foldedText, ReadOnlySpan<int> wordBounds, OptionalText optional, out Range rest)
    {
        var document = new Document(text, foldedText, wordBounds);
        var count = wordBounds.Length / 2;
        var first = 0;
        while (first < count && document.FindNoticeEnd(first, count, optional) is > 0 and var end) first = end;
        var last = count;
        while (last > first && document.FindNoticeStart(first, last, optional) is >= 0 and var start) last = start;
        rest = default;
        if (first == last || (first == 0 && last == count)) return false;

        // Marks around the first and the last word, such as a quotation mark or a period, belong to them.
        var from = first == 0 ? 0 : wordBounds[(first * 2) - 1];
        var to = last == count ? text.Length : wordBounds[last * 2];
        var head = text[from..wordBounds[first * 2]];
        if (first != 0) from += SkipNoticeEnd(head);
        var tail = text[wordBounds[(last * 2) - 1]..to];
        if (last != count && tail.IndexOf('\n') is >= 0 and var newLine) to = wordBounds[(last * 2) - 1] + newLine;
        rest = from..to;
        return true;

        static int SkipNoticeEnd(ReadOnlySpan<char> gap)
        {
            var line = gap.LastIndexOf('\n');
            if (line >= 0) return line + 1;
            var space = gap.IndexOfAny(" \t");
            return space < 0 ? 0 : space;
        }
    }

    private static bool EndsSentence(ReadOnlySpan<char> gap)
    {
        for (var index = 0; index + 1 < gap.Length; index++)
        {
            if (gap[index] is '.' or '!' or '?' && (char.IsWhiteSpace(gap[index + 1]) || gap[index + 1] == ')')) return true;
        }

        return false;
    }

    private readonly ref struct Document(ReadOnlySpan<char> text, ReadOnlySpan<char> foldedText, ReadOnlySpan<int> bounds)
    {
        private readonly ReadOnlySpan<char> text = text;
        private readonly ReadOnlySpan<char> foldedText = foldedText;
        private readonly ReadOnlySpan<int> bounds = bounds;

        private ReadOnlySpan<char> Word(int word) => text[bounds[word * 2]..bounds[(word * 2) + 1]];

        private bool Is(int word, string value) => Word(word).Equals(value, StringComparison.OrdinalIgnoreCase);

        /// <summary>Gets the characters between a word and the one before it.</summary>
        private ReadOnlySpan<char> Before(int word) => text[(word == 0 ? 0 : bounds[(word * 2) - 1])..bounds[word * 2]];

        private ulong HashWord(int word) => SpdxLicenseTextPassages.HashWord(foldedText[bounds[word * 2]..bounds[(word * 2) + 1]]);

        private bool BreaksLine(int word) => word * 2 == bounds.Length || word == 0 || Before(word).IndexOfAny('\n', '\r') >= 0;

        /// <summary>Tests whether a block can begin at a word, and the one before it can end there.</summary>
        private bool IsBoundary(int word) => BreaksLine(word) || EndsSentence(Before(word));

        /// <summary>Gets the word after the notice that begins at a word, or a negative number when none does.</summary>
        public int FindNoticeEnd(int start, int count, OptionalText optional)
        {
            var hash = 0UL;
            for (var end = start + 1; end <= count && end - start <= optional.MaximumWords; end++)
            {
                hash = (hash * SpdxLicenseTextPassages.Multiplier) + HashWord(end - 1);
                if (IsBoundary(end) && optional.Blocks.Contains(hash)) return end;
            }

            var lineEnd = start + 1;
            while (!BreaksLine(lineEnd)) lineEnd++;
            return lineEnd <= count && BreaksLine(start) && IsCopyrightNotice(start, lineEnd) ? lineEnd : -1;
        }

        /// <summary>Gets the first word of the notice that ends before a word, or a negative number when none does.</summary>
        public int FindNoticeStart(int first, int end, OptionalText optional)
        {
            var hash = 0UL;
            var power = 1UL;
            for (var start = end - 1; start >= first && end - start <= optional.MaximumWords; start--)
            {
                hash += HashWord(start) * power;
                power *= SpdxLicenseTextPassages.Multiplier;
                if (IsBoundary(start) && optional.Blocks.Contains(hash)) return start;
            }

            var lineStart = end - 1;
            while (!BreaksLine(lineStart)) lineStart--;
            return lineStart >= first && BreaksLine(end) && IsCopyrightNotice(lineStart, end) ? lineStart : -1;
        }

        /// <summary>
        /// Tests whether a line is one copyright notice: a mark, then only names and years. It needs a year or has to name
        /// authors or contributors, because "(c)" also numbers a list item and "Copyright" also begins a sentence.
        /// </summary>
        private bool IsCopyrightNotice(int start, int end)
        {
            var name = start;
            while (name < end && IsMark(name)) name++;
            // The sign is not a word, so the name after it is the marked word itself.
            if (name == start && !HoldsSign(Before(start))) return false;
            if (end - name >= 3 && Is(end - 3, "all") && Is(end - 2, "rights") && Is(end - 1, "reserved")) end -= 3;
            if (name == end) return false;
            var hasYear = false;
            for (var word = name; word < end; word++)
            {
                if (word > start && Before(word).IndexOfAnyExcept(NameSeparators) >= 0) return false;
                if (word > name && EndsSentence(Before(word)) && !EndsInAbbreviation(word - 1)) return false;
                if (IsYear(Word(word))) hasYear = true;
                else if (!IsName(word, end)) return false;
            }

            return hasYear || Is(end - 1, "authors") || Is(end - 1, "contributors");
        }

        private bool IsMark(int word)
            => Is(word, "copyright") || (Is(word, "c") && Before(word).EndsWith("(") && text[bounds[(word * 2) + 1]..].StartsWith(")"));

        private static bool HoldsSign(ReadOnlySpan<char> gap) => gap[(gap.LastIndexOfAny('\n', '\r') + 1)..].Contains('©');

        private bool EndsInAbbreviation(int word)
        {
            var value = Word(word);
            return (value.Length == 1 && char.IsUpper(value[0])) || IsOneOf(value, Abbreviations);
        }

        private bool IsName(int word, int end)
        {
            var value = Word(word);
            // A name that holds this word is the name of a license.
            if (value.StartsWith("licen", StringComparison.OrdinalIgnoreCase)) return false;
            if (char.IsUpper(value[0]) || value.IndexOfAnyInRange('A', 'Z') >= 0 || IsOneOf(value, JoiningWords)) return true;
            // "Determined.ai"
            if (Before(word) is ".") return true;
            // "The containerd Authors" and "The fast_float authors"
            var next = word + 1 < end && Before(word + 1) is "_" ? word + 2 : word + 1;
            return next == end - 1 && (Is(next, "authors") || Is(next, "contributors"));
        }

        private static bool IsYear(ReadOnlySpan<char> word)
            => word.Length == 4 && (word.StartsWith("19") || word.StartsWith("20")) && char.IsAsciiDigit(word[2]) && char.IsAsciiDigit(word[3]);

        private static bool IsOneOf(ReadOnlySpan<char> word, string[] words)
        {
            foreach (var candidate in words)
            {
                if (word.Equals(candidate, StringComparison.OrdinalIgnoreCase)) return true;
            }

            return false;
        }
    }
}

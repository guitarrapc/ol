namespace Ol.Core.Spdx;

/// <summary>Removes notices from both ends of a document, so that the rest can be matched like any other document.</summary>
/// <remarks>
/// This type never decides what a document resolves. It removes a whole line that <see cref="CopyrightNoticeGrammar"/>
/// reads, or a whole block of the license's own optional text, and passes over blank lines and rules. Everything else
/// stays in the document, where the template refuses it. It shares no rule with <see cref="SpdxLicenseTextRemainder"/>,
/// which shows words to a reader and may therefore explain too much.
/// </remarks>
internal static class SpdxLicenseTextNotices
{
    /// <summary>The characters that only decorate a text: a rule, a code fence, or the start of a comment line.</summary>
    private const string Decoration = "-=*_#~`/;|>";

    /// <summary>The characters that a document can write in another way, or leave out, inside the license's own text.</summary>
    private const string Enclosing = "()[]{}<>\"'`“”‘’*";

    /// <summary>The blocks of text that a template marks as optional, each a sentence or a paragraph.</summary>
    /// <param name="Blocks">The hash of the words and the punctuation of each block, without the punctuation that ends it.</param>
    /// <param name="MaximumWords">The number of words of the longest block.</param>
    public sealed record OptionalText(HashSet<ulong> Blocks, int MaximumWords);

    /// <summary>Divides the optional text of a template into blocks.</summary>
    /// <remarks>
    /// A blank line ends a block as the end of a sentence does, because a heading has no period. A document that writes
    /// both parts in one line shows no such end, so the blocks that only sentences divide are added as well.
    /// </remarks>
    public static OptionalText CreateOptionalText(List<string> parts)
    {
        var blocks = new HashSet<ulong>();
        var maximum = 0;
        var bounds = new List<int>();
        foreach (var part in parts)
        {
            var folded = new char[part.Length];
            SpdxLicenseTemplateProgram.Fold(part, folded);
            bounds.Clear();
            for (var index = 0; index < folded.Length; index++)
            {
                if (!SpdxLicenseTemplateProgram.IsWordPart(folded[index])) continue;
                bounds.Add(index);
                while (index < folded.Length && SpdxLicenseTemplateProgram.IsWordPart(folded[index])) index++;
                bounds.Add(index);
            }

            var document = new Document(part, folded, bounds.ToArray());
            Add(document, endsAtBlankLine: true);
            Add(document, endsAtBlankLine: false);
        }

        return new OptionalText(blocks, maximum);

        void Add(Document document, bool endsAtBlankLine)
        {
            for (var start = 0; start < document.Count;)
            {
                var hash = document.HashWord(start);
                var end = start + 1;
                for (; end < document.Count && !document.EndsSentence(end) && !(endsAtBlankLine && document.BreaksParagraph(end)); end++) hash = document.Append(hash, end);
                blocks.Add(hash);
                maximum = Math.Max(maximum, end - start);
                start = end;
            }
        }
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
        var first = 0;
        while (first < document.Count && document.FindNoticeEnd(first, optional) is > 0 and var end) first = end;
        var last = document.Count;
        while (last > first && document.FindNoticeStart(first, last, optional) is >= 0 and var start) last = start;
        rest = default;
        if (first == last || (first == 0 && last == document.Count)) return false;
        rest = (first == 0 ? 0 : document.StartOf(first))..(last == document.Count ? text.Length : document.EndOf(last - 1));
        return true;
    }

    private readonly ref struct Document(ReadOnlySpan<char> text, ReadOnlySpan<char> foldedText, ReadOnlySpan<int> bounds)
    {
        private readonly ReadOnlySpan<char> text = text;
        private readonly ReadOnlySpan<char> foldedText = foldedText;
        private readonly ReadOnlySpan<int> bounds = bounds;

        public int Count => bounds.Length / 2;

        /// <summary>Gets the characters between a word and the one before it, or up to the end of the text.</summary>
        private ReadOnlySpan<char> Before(int word) => text[(word == 0 ? 0 : bounds[(word * 2) - 1])..(word == Count ? text.Length : bounds[word * 2])];

        public ulong HashWord(int word) => SpdxLicenseTextPassages.HashWord(foldedText[bounds[word * 2]..bounds[(word * 2) + 1]]);

        /// <summary>Adds the punctuation in front of a word, and the word, to the hash of the words before it.</summary>
        public ulong Append(ulong hash, int word) => (((hash * SpdxLicenseTextPassages.Multiplier) + HashPunctuation(Before(word))) * SpdxLicenseTextPassages.Multiplier) + HashWord(word);

        private bool BreaksLine(int word) => word == 0 || word == Count || Before(word).IndexOfAny('\n', '\r') >= 0;

        public bool BreaksParagraph(int word)
        {
            var gap = Before(word);
            var line = gap.IndexOf('\n');
            return line >= 0 && gap[(line + 1)..].IndexOf('\n') is >= 0 and var next && gap.Slice(line + 1, next).IsWhiteSpace();
        }

        /// <summary>Tests whether a sentence ends in front of a word: a mark, and whitespace or a closing mark after it.</summary>
        public bool EndsSentence(int word)
        {
            var gap = Before(word);
            for (var index = 0; index + 1 < gap.Length; index++)
            {
                if (gap[index] is '.' or '!' or '?' && (char.IsWhiteSpace(gap[index + 1]) || Enclosing.Contains(gap[index + 1]))) return true;
            }

            return false;
        }

        /// <summary>Gets the word after the notice that begins at a word, or a negative number when none does.</summary>
        public int FindNoticeEnd(int start, OptionalText optional)
        {
            if (!BreaksLine(start) && !EndsSentence(start)) return -1;
            var hash = 0UL;
            for (var end = start + 1; end <= Count && end - start <= optional.MaximumWords; end++)
            {
                hash = end == start + 1 ? HashWord(start) : Append(hash, end - 1);
                if ((BreaksLine(end) || EndsSentence(end)) && Begins(start) && Ends(end) && optional.Blocks.Contains(hash)) return end;
                if (EndsSentence(end)) break;
            }

            var lineEnd = start + 1;
            while (!BreaksLine(lineEnd)) lineEnd++;
            return BreaksLine(start) && IsCopyrightNotice(start, lineEnd) ? lineEnd : -1;
        }

        /// <summary>Gets the first word of the notice that ends before a word, or a negative number when none does.</summary>
        public int FindNoticeStart(int first, int end, OptionalText optional)
        {
            if (!BreaksLine(end) && !EndsSentence(end)) return -1;
            var hash = 0UL;
            var power = 1UL;
            for (var start = end - 1; start >= first && end - start <= optional.MaximumWords; start--)
            {
                hash += HashWord(start) * power;
                power *= SpdxLicenseTextPassages.Multiplier;
                if ((BreaksLine(start) || EndsSentence(start)) && Begins(start) && Ends(end) && optional.Blocks.Contains(hash)) return start;
                if (EndsSentence(start)) break;
                hash += HashPunctuation(Before(start)) * power;
                power *= SpdxLicenseTextPassages.Multiplier;
            }

            var lineStart = end - 1;
            while (!BreaksLine(lineStart)) lineStart--;
            return lineStart >= first && BreaksLine(end) && IsCopyrightNotice(lineStart, end) ? lineStart : -1;
        }

        /// <summary>Divides the characters in front of a word, so that each belongs to one part of the document.</summary>
        /// <param name="word">The word, or the number of words for the characters after the last one.</param>
        /// <param name="tail">The characters that belong to the word before: the rest of its line, or on the same line the marks that touch it.</param>
        /// <param name="between">The lines without a word between the two, with the line breaks.</param>
        /// <param name="head">The characters that belong to this word, on its line.</param>
        private void Divide(int word, out ReadOnlySpan<char> tail, out ReadOnlySpan<char> between, out ReadOnlySpan<char> head)
        {
            var gap = Before(word);
            var first = gap.IndexOfAny('\n', '\r');
            var last = gap.LastIndexOfAny('\n', '\r') + 1;
            if (first < 0) first = last = word == 0 ? 0 : word == Count ? gap.Length : TailLength(gap);
            // No word stands before the first line, and none after the last one.
            if (word == 0) first = 0;
            if (word == Count) last = gap.Length;
            tail = gap[..first];
            between = gap[first..last];
            head = gap[last..];
        }

        /// <summary>Gets where the rest of a document begins after notices that end in front of a word.</summary>
        public int StartOf(int word)
        {
            Divide(word, out _, out _, out var head);
            return bounds[word * 2] - head.Length;
        }

        /// <summary>Gets where the rest of a document ends before notices that begin after a word.</summary>
        public int EndOf(int word)
        {
            Divide(word + 1, out var tail, out _, out _);
            return bounds[(word * 2) + 1] + tail.Length;
        }

        /// <summary>Tests whether a line, from its first character to its last one, is a copyright notice.</summary>
        private bool IsCopyrightNotice(int start, int end)
        {
            Divide(start, out _, out var above, out var head);
            Divide(end, out var tail, out var below, out _);
            return IsDecoration(above) && IsDecoration(below)
                && CopyrightNoticeGrammar.IsNotice(text[(bounds[start * 2] - head.Length)..(bounds[(end * 2) - 1] + tail.Length)].TrimStart(" \t" + Decoration));
        }

        /// <summary>Tests whether a block can begin at a word: only marks that enclose or decorate it stand in front.</summary>
        private bool Begins(int word)
        {
            Divide(word, out _, out var between, out var head);
            return IsDecoration(between) && head.IndexOfAnyExcept(" \t" + Decoration + Enclosing) < 0;
        }

        /// <summary>Tests whether a block can end in front of a word: only marks that end, enclose or decorate it follow.</summary>
        private bool Ends(int word)
        {
            Divide(word, out var tail, out var between, out _);
            var marks = tail[..TailLength(tail)];
            foreach (var character in marks)
            {
                if (!(character is '.' or '/' || Enclosing.Contains(character) || (character == '!' && marks.EndsWith("!)")))) return false;
            }

            return IsDecoration(between) && IsDecoration(tail[marks.Length..]);
        }

        private static bool IsDecoration(ReadOnlySpan<char> characters) => characters.IndexOfAnyExcept(" \t\r\n" + Decoration) < 0;

        /// <summary>Gets the length of the marks that directly follow a word.</summary>
        private static int TailLength(ReadOnlySpan<char> gap)
        {
            var length = 0;
            while (length < gap.Length && !char.IsWhiteSpace(gap[length])) length++;
            return length;
        }

        /// <summary>Hashes the punctuation between two words, without whitespace, enclosing marks and the start of a comment line.</summary>
        private static ulong HashPunctuation(ReadOnlySpan<char> gap)
        {
            var hash = 0UL;
            var startsLine = false;
            foreach (var character in gap)
            {
                startsLine |= character is '\n' or '\r';
                if (char.IsWhiteSpace(character) || Enclosing.Contains(character) || (startsLine && Decoration.Contains(character))) continue;
                hash = (hash * SpdxLicenseTextPassages.Multiplier) + character;
            }

            return hash;
        }
    }
}

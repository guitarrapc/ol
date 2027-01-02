using System.Buffers;

namespace Ol.Core.Spdx;

/// <summary>Erases the marks that present a license text without being part of it.</summary>
/// <remarks>
/// A mark is replaced by spaces, so positions do not move, and whitespace beside other whitespace or a
/// punctuation character is already insignificant. The marks between words are erased from templates and
/// documents by the same rule, and that rule never looks at lines, because a template and a document may
/// wrap the same text differently.
/// </remarks>
internal static class SpdxLicenseTextPresentation
{
    // The dashes are the ones SpdxLicenseTemplateProgram.Fold makes equal to a hyphen.
    private static readonly SearchValues<char> MarkCharacters = SearchValues.Create("-=_~*#\u2010\u2011\u2012\u2013\u2014\u2015\u2212");

    /// <summary>Erases the marks of a complete folded document.</summary>
    public static void EraseDocumentMarks(Span<char> foldedText, bool strict)
    {
        EraseCommentIndicators(foldedText);
        for (var position = 0; TryFindMark(foldedText, strict, ref position, out var length); position += length)
        {
            foldedText.Slice(position, length).Fill(' ');
        }
    }

    /// <summary>Erases the marks of every block comment that holds the start or the end of a part, which alone would show only half of them.</summary>
    /// <param name="text">The document. Its length does not change.</param>
    /// <param name="part">The part that is read alone. A comment that it holds completely stays as it is.</param>
    public static void EraseDividedComments(Span<char> text, Range part)
    {
        var (partStart, partLength) = part.GetOffsetAndLength(text.Length);
        var partEnd = partStart + partLength;
        for (var start = 0; text[start..].IndexOf("/*") is >= 0 and var open;)
        {
            start += open;
            var close = text[(start + 2)..].IndexOf("*/");
            if (close < 0) return;
            var end = start + close + 4;
            var isOutside = end <= partStart || start >= partEnd;
            var isInside = start >= partStart && end <= partEnd;
            if (!isOutside && !isInside) EraseCommentIndicators(text[start..end]);
            start = end;
        }
    }

    /// <summary>Erases the marks of one literal part of a template.</summary>
    /// <returns>The literal itself when it holds no mark, and otherwise a copy of the same length.</returns>
    public static ReadOnlySpan<char> EraseTemplateMarks(ReadOnlySpan<char> literal, bool strict)
    {
        var position = 0;
        if (!TryFindMark(literal, strict, ref position, out var length)) return literal;
        var erased = literal.ToArray();
        do
        {
            erased.AsSpan(position, length).Fill(' ');
            position += length;
        }
        while (TryFindMark(literal, strict, ref position, out length));
        return erased;
    }

    /// <summary>Finds the next run of one repeated character that is a mark.</summary>
    private static bool TryFindMark(ReadOnlySpan<char> text, bool strict, ref int position, out int length)
    {
        while (position < text.Length)
        {
            var offset = text[position..].IndexOfAny(MarkCharacters);
            if (offset < 0) break;
            position += offset;
            var value = SpdxLicenseTemplateProgram.Fold(text[position]);
            var end = position + 1;
            while (end < text.Length && SpdxLicenseTemplateProgram.Fold(text[end]) == value) end++;
            length = end - position;
            if (length >= 3 || (!strict && IsMarkdownMark(text, position, end))) return true;
            position = end;
        }

        length = 0;
        return false;
    }

    /// <summary>Tests whether a run of one or two characters is a Markdown heading mark or bold mark.</summary>
    /// <remarks>
    /// The SPDX matching guidelines tell a matcher to ignore a character repeated three or more times, and
    /// do not mention these two. Ignoring them is this project's decision, which strict matching does not apply.
    /// SPDX's own tools-java also skips <c>#</c>, <c>##</c> and <c>**</c> when they stand alone as a token.
    /// </remarks>
    private static bool IsMarkdownMark(ReadOnlySpan<char> text, int start, int end) => text[start] switch
    {
        // A single one inside a word, as in a URL fragment, is text.
        '#' => end - start == 2 || start == 0 || char.IsWhiteSpace(text[start - 1]),
        '*' => end - start == 2,
        _ => false,
    };

    /// <summary>Erases the comment indicator that begins every line of a document.</summary>
    /// <remarks>An indicator that any line with text lacks is left alone, because it may be part of the text.</remarks>
    private static void EraseCommentIndicators(Span<char> text)
    {
        var first = text.IndexOfAnyExcept(" \t\r\n");
        if (first < 0) return;
        var block = text[first..].StartsWith("/*");
        var indicator = block ? "*" : text[first] switch
        {
            '#' => "#",
            ';' => ";",
            '*' => "*",
            '/' => "//",
            '-' => "--",
            _ => "",
        };
        if (indicator.Length == 0) return;

        var bodyStart = first;
        var bodyEnd = text.Length;
        if (block)
        {
            bodyEnd = text.TrimEnd(" \t\r\n").Length - 1;
            if (bodyEnd < first + 3 || !text[(bodyEnd - 1)..].StartsWith("*/")) return;
            // Every "*" next to the delimiters belongs to them, as in "/**" and in a frame.
            bodyStart++;
            while (bodyStart < bodyEnd && text[bodyStart] == '*') bodyStart++;
            while (bodyEnd > bodyStart && text[bodyEnd - 1] == '*') bodyEnd--;
        }

        // The first pass only tests, so a document that is not one comment stays as it was written.
        var body = text[bodyStart..bodyEnd];
        if (!VisitIndicators(body, indicator, skipFirstLine: block, erase: false)) return;
        VisitIndicators(body, indicator, skipFirstLine: block, erase: true);
        if (!block) return;
        text[first..bodyStart].Fill(' ');
        text[bodyEnd..].TrimEnd(" \t\r\n").Fill(' ');
    }

    private static bool VisitIndicators(Span<char> text, string indicator, bool skipFirstLine, bool erase)
    {
        while (true)
        {
            var lineLength = text.IndexOfAny('\r', '\n');
            var line = lineLength < 0 ? text : text[..lineLength];
            var start = line.IndexOfAnyExcept(' ', '\t');
            if (start >= 0 && !skipFirstLine)
            {
                if (!line[start..].StartsWith(indicator)) return false;
                if (erase)
                {
                    // More of the same character, as in "///" and in a frame, belongs to the indicator.
                    var length = indicator.Length;
                    while (start + length < line.Length && line[start + length] == indicator[0]) length++;
                    line.Slice(start, length).Fill(' ');
                }
            }

            if (lineLength < 0) return true;
            skipFirstLine = false;
            text = text[(lineLength + 1)..];
        }
    }
}

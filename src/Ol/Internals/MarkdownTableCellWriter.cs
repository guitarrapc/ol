using System.Buffers;
using System.Text;
using Ol.Core;

namespace Ol.Internals;

/// <summary>Writes values into GitHub-flavored Markdown cells without allowing table, HTML, link or code structure.</summary>
/// <remarks>
/// A link or an image needs <c>](</c>, so only that parenthesis is escaped and a bracketed path stays readable
/// inside a code span, where an escape would be printed as written.
/// </remarks>
internal static class MarkdownTableCellWriter
{
    private static readonly SearchValues<byte> Utf8Escapes = SearchValues.Create([.. "|&<>`]"u8, .. Enumerable.Range(0, 0x20).Select(static value => (byte)value), 0x7F, 0xC2]);
    private static readonly SearchValues<char> TextEscapes = SearchValues.Create(
        [.. "|&<>`]", .. Enumerable.Range(0, 0xA0).Select(static value => (char)value).Where(char.IsControl)]);

    /// <summary>Writes source-backed UTF-8 without decoding it.</summary>
    public static void Write(IBufferWriter<byte> writer, Utf8Slice value)
        => Write(writer, value.Span);

    /// <summary>Writes UTF-8 without allocating an escaped copy.</summary>
    public static void Write(IBufferWriter<byte> writer, ReadOnlySpan<byte> value)
    {
        if (value.IsEmpty)
        {
            WriteUtf8(writer, "-"u8);
            return;
        }

        var remaining = value;
        while (true)
        {
            var index = remaining.IndexOfAny(Utf8Escapes);
            if (index < 0)
            {
                WriteUtf8(writer, remaining);
                return;
            }

            var current = remaining[index];
            var next = index + 1 < remaining.Length ? remaining[index + 1] : (byte)0;
            WriteUtf8(writer, remaining[..index]);
            remaining = remaining[(index + 1)..];
            if (current == 0xC2)
            {
                // The lead byte of U+0080 to U+00BF, of which the first half are control characters.
                if (next is < 0x80 or > 0x9F)
                {
                    WriteUtf8(writer, [current]);
                    continue;
                }

                WriteUtf8(writer, " "u8);
                remaining = remaining[1..];
                continue;
            }

            if (current == (byte)']')
            {
                WriteUtf8(writer, next == (byte)'(' ? "]&#40;"u8 : "]"u8);
                if (next == (byte)'(') remaining = remaining[1..];
                continue;
            }

            WriteUtf8(writer, current switch
            {
                (byte)'`' => "&#96;"u8,
                (byte)'|' => "\\|"u8,
                (byte)'&' => "&amp;"u8,
                (byte)'<' => "&lt;"u8,
                (byte)'>' => "&gt;"u8,
                _ => " "u8,
            });
        }
    }

    /// <summary>Writes owned text without allocating an escaped copy.</summary>
    public static void Write(IBufferWriter<byte> writer, string? value)
        => Write(writer, value.AsSpan());

    /// <summary>Writes UTF-16 text without allocating an escaped copy.</summary>
    public static void Write(IBufferWriter<byte> writer, ReadOnlySpan<char> value)
    {
        if (value.IsEmpty)
        {
            WriteUtf8(writer, "-"u8);
            return;
        }

        var remaining = value;
        while (true)
        {
            var index = remaining.IndexOfAny(TextEscapes);
            if (index < 0)
            {
                WriteUtf8(writer, remaining);
                return;
            }

            var current = remaining[index];
            var next = index + 1 < remaining.Length ? remaining[index + 1] : '\0';
            WriteUtf8(writer, remaining[..index]);
            remaining = remaining[(index + 1)..];
            if (current == ']')
            {
                WriteUtf8(writer, next == '(' ? "]&#40;"u8 : "]"u8);
                if (next == '(') remaining = remaining[1..];
                continue;
            }

            WriteUtf8(writer, current switch
            {
                '`' => "&#96;"u8,
                '|' => "\\|"u8,
                '&' => "&amp;"u8,
                '<' => "&lt;"u8,
                '>' => "&gt;"u8,
                _ => " "u8,
            });
        }
    }

    private static void WriteUtf8(IBufferWriter<byte> writer, ReadOnlySpan<byte> value)
    {
        value.CopyTo(writer.GetSpan(value.Length));
        writer.Advance(value.Length);
    }

    private static void WriteUtf8(IBufferWriter<byte> writer, ReadOnlySpan<char> value)
    {
        var byteCount = Encoding.UTF8.GetByteCount(value);
        var destination = writer.GetSpan(byteCount);
        writer.Advance(Encoding.UTF8.GetBytes(value, destination));
    }
}

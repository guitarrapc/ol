using System.Buffers;
using System.Text;
using Ol.Internals;

namespace Ol.Tests;

public sealed class MarkdownTableCellWriterTests
{
    [Test]
    [Arguments("", "-")]
    [Arguments("a|b", "a\\|b")]
    [Arguments("<b>&", "&lt;b&gt;&amp;")]
    [Arguments("a`b", "a&#96;b")]
    [Arguments("![x](https://example.com)", "![x]&#40;https://example.com)")]
    [Arguments("app/[slug]/package.json", "app/[slug]/package.json")]
    [Arguments("a]", "a]")]
    [Arguments("a\r\n\tb", "a   b")]
    [Arguments("a\u001b\u007f\u009bb", "a   b")]
    [Arguments("\u00a9 caf\u00e9 \u65e5", "\u00a9 caf\u00e9 \u65e5")]
    public async Task Write_EncodesTextAndUtf8Alike(string value, string expected)
    {
        var text = new ArrayBufferWriter<byte>();
        MarkdownTableCellWriter.Write(text, value);
        var utf8 = new ArrayBufferWriter<byte>();
        MarkdownTableCellWriter.Write(utf8, Encoding.UTF8.GetBytes(value));

        await Assert.That(Encoding.UTF8.GetString(text.WrittenSpan)).IsEqualTo(expected);
        await Assert.That(Encoding.UTF8.GetString(utf8.WrittenSpan)).IsEqualTo(expected);
    }
}

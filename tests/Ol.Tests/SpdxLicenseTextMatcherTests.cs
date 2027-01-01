using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using Ol.Core.Generated;
using Ol.Core.Spdx;

namespace Ol.Tests;

public sealed class SpdxLicenseTextMatcherTests
{
    private const string MitTemplate = """
        <<beginOptional>>MIT License

        <<endOptional>><<var;name="copyright";original="Copyright (c) <year> <copyright holders>";match=".{0,5000}">>
        Permission is hereby granted, free of charge, to any person obtaining a copy of <<var;name="files";original="this software and associated documentation files";match="this\s+software\s+and\s+associated\s+documentation\s+files|this\s+source\s+file">> (the "<<var;name="Software1";original="Software";match="Software|Materials">>"), to deal in the <<var;name="Software2";original="Software";match="Software|Materials">> without restriction, including without limitation<<beginOptional>> on<<endOptional>> the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the <<var;name="Software3";original="Software";match="Software|Materials">>, and to permit persons to whom the <<var;name="Software4";original="Software";match="Software|Materials">> is furnished to do so, subject to the following conditions:

        The above copyright notice and this permission notice<<beginOptional>> (including the next paragraph)<<endOptional>> shall be included in all copies or substantial portions of the <<var;name="Software5";original="Software";match="Software|Materials">>.

        THE <<var;name="Software-verb";original="SOFTWARE IS";match="SOFTWARE IS|MATERIALS ARE">> PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL <<var;name="copyrightHolder";original="THE AUTHORS OR COPYRIGHT HOLDERS";match=".+">> BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE <<var;name="Software7";original="SOFTWARE";match="SOFTWARE|MATERIALS">> OR THE USE OR OTHER DEALINGS IN THE <<var;name="Software8";original="SOFTWARE";match="SOFTWARE|MATERIALS">>.
        """;

    private const string CoreFxMit = """
        The MIT License (MIT)

        Copyright (c) .NET Foundation and Contributors

        Permission is hereby granted, free of charge, to any person obtaining a copy
        of this software and associated documentation files (the "Software"), to deal
        in the Software without restriction, including without limitation the rights
        to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
        copies of the Software, and to permit persons to whom the Software is
        furnished to do so, subject to the following conditions:

        The above copyright notice and this permission notice shall be included in all
        copies or substantial portions of the Software.

        THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
        IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
        FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
        AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
        LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
        OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
        SOFTWARE.
        """;

    [Test]
    public async Task CorpusCreate_DuplicateLicenseIdentifier_RejectsAmbiguousCorpus()
    {
        await Assert.That(() => SpdxLicenseTextCorpus.Create(
            "test",
            [new("MIT", "first"), new("MIT", "second")]))
            .Throws<InvalidDataException>();
    }

    [Test]
    public async Task CorpusLoadMatcher_UnicodeTemplate_PreservesMatcherBehavior()
    {
        var bytes = SpdxLicenseTextCorpus.Create("test", [new("Unicode", "許可条件 <<var;name=\"owner\";original=\"著作権者\";match=\".+\">>")]);
        using var stream = new MemoryStream(bytes, writable: false);
        var matcher = SpdxLicenseTextCorpus.LoadMatcher(stream, new SpdxLicenseIndex(["Unicode"], []));

        await Assert.That(matcher.TryMatch("許可条件 開発者"u8, out var licenseId)).IsTrue();
        await Assert.That(licenseId).IsEqualTo("Unicode");
    }

    [Test]
    public async Task CorpusLoadMatcher_LegacyVersionOneCorpus_PreservesMatcherBehavior()
    {
        var bytes = Convert.FromBase64String("Gy0A+IfAdr/JaOCBJt5dUKCBlouwYlEG0AVF8561A4k/A4Vd1HiMAA==");
        using var stream = new MemoryStream(bytes, writable: false);

        var matcher = SpdxLicenseTextCorpus.LoadMatcher(stream, new SpdxLicenseIndex(["Example"], []));

        await Assert.That(matcher.CorpusVersion).IsEqualTo("v1");
        await Assert.That(matcher.TryMatch("example terms"u8, out var licenseId)).IsTrue();
        await Assert.That(licenseId).IsEqualTo("Example");
    }

    [Test]
    public async Task CorpusLoadMatcher_TrailingDecompressedData_RejectsCorpus()
    {
        var bytes = AppendDecompressedByte(SpdxLicenseTextCorpus.Create("test", [new("Example", "example terms")]));
        using var stream = new MemoryStream(bytes, writable: false);

        await Assert.That(() => SpdxLicenseTextCorpus.LoadMatcher(stream, new SpdxLicenseIndex(["Example"], [])))
            .Throws<InvalidDataException>();
    }

    [Test]
    public async Task CorpusLoadMatcher_TruncatedCompressedData_RejectsCorpus()
    {
        var bytes = SpdxLicenseTextCorpus.Create("test", [new("Example", "example terms")]);
        using var stream = new MemoryStream(bytes[..^1], writable: false);

        await Assert.That(() => SpdxLicenseTextCorpus.LoadMatcher(stream, new SpdxLicenseIndex(["Example"], [])))
            .Throws<InvalidDataException>();
    }

    [Test]
    public async Task CorpusLoadMatcher_DeclaredTemplateLengthMismatch_RejectsCorpus()
    {
        var bytes = RewriteDecompressed(
            SpdxLicenseTextCorpus.Create("test", [new("Example", "example terms")]),
            static value => BinaryPrimitives.WriteInt32LittleEndian(value.AsSpan(8), 1));
        using var stream = new MemoryStream(bytes, writable: false);

        await Assert.That(() => SpdxLicenseTextCorpus.LoadMatcher(stream, new SpdxLicenseIndex(["Example"], [])))
            .Throws<InvalidDataException>();
    }

    [Test]
    public async Task CorpusLoadMatcher_WhitespaceOnlyTemplate_RejectsCorpus()
    {
        var bytes = RewriteDecompressed(
            SpdxLicenseTextCorpus.Create("test", [new("Example", "terms")]),
            static value => value.AsSpan(value.Length - 5).Fill((byte)' '));
        using var stream = new MemoryStream(bytes, writable: false);

        await Assert.That(() => SpdxLicenseTextCorpus.LoadMatcher(stream, new SpdxLicenseIndex(["Example"], [])))
            .Throws<ArgumentException>();
    }

    [Test]
    public async Task CorpusLoadMatcher_UnicodeWhitespaceOnlyTemplate_RejectsCorpus()
    {
        var bytes = RewriteDecompressed(
            SpdxLicenseTextCorpus.Create("test", [new("Example", "abc")]),
            static value => "　"u8.CopyTo(value.AsSpan(value.Length - 3)));
        using var stream = new MemoryStream(bytes, writable: false);

        await Assert.That(() => SpdxLicenseTextCorpus.LoadMatcher(stream, new SpdxLicenseIndex(["Example"], [])))
            .Throws<ArgumentException>();
    }

    [Test]
    public async Task CorpusLoadMatcher_NonSeekableStream_PreservesMatcherBehavior()
    {
        var bytes = SpdxLicenseTextCorpus.Create("test", [new("Example", "example terms")]);
        using var stream = new NonSeekableReadStream(bytes);

        var matcher = SpdxLicenseTextCorpus.LoadMatcher(stream, new SpdxLicenseIndex(["Example"], []));

        await Assert.That(matcher.TryMatch("example terms"u8, out var licenseId)).IsTrue();
        await Assert.That(licenseId).IsEqualTo("Example");
    }

    [Test]
    public async Task Constructor_DuplicateLicenseIdentifier_RejectsBroadenedMatcher()
    {
        await Assert.That(() => new SpdxLicenseTextMatcher(
            "test",
            [new("MIT", "MIT License"), new("MIT", "unrelated terms")]))
            .Throws<ArgumentException>();
    }

    [Test]
    public async Task Match_CoreFxMitText_ResolvesMitFromSpdxTemplate()
    {
        var matcher = new SpdxLicenseTextMatcher("3.28.0", [new("MIT", MitTemplate)]);

        var matched = matcher.TryMatch(Encoding.UTF8.GetBytes(CoreFxMit), out var licenseId);

        await Assert.That(matched).IsTrue();
        await Assert.That(licenseId).IsEqualTo("MIT");
        await Assert.That(matcher.CorpusVersion).IsEqualTo("3.28.0");
    }

    [Test]
    public async Task Match_TextWithChangedGrant_ResolvesNothing()
    {
        var matcher = new SpdxLicenseTextMatcher("3.28.0", [new("MIT", MitTemplate)]);
        var changed = CoreFxMit.Replace("Permission is hereby granted", "Permission is not granted", StringComparison.Ordinal);

        await Assert.That(matcher.TryMatch(Encoding.UTF8.GetBytes(changed), out _)).IsFalse();
    }

    [Test]
    public async Task Match_TextOverConfiguredLimit_ResolvesNothingWithoutParsing()
    {
        var matcher = new SpdxLicenseTextMatcher("3.28.0", [new("MIT", MitTemplate)], maximumTextBytes: 32);

        await Assert.That(matcher.TryMatch(Encoding.UTF8.GetBytes(CoreFxMit), out _)).IsFalse();
    }

    [Test]
    public async Task Match_TwoTemplatesResolvingSameText_ReportsAmbiguous()
    {
        var matcher = new SpdxLicenseTextMatcher("test", [new("First", "same text"), new("Second", "same text")]);

        await Assert.That(matcher.TryMatch("same text"u8, out _)).IsFalse();
    }

    [Test]
    public async Task Match_InvalidUtf8_ResolvesNothing()
    {
        var matcher = new SpdxLicenseTextMatcher("test", [new("MIT", MitTemplate)]);

        await Assert.That(matcher.TryMatch([0xff, 0xfe], out _)).IsFalse();
    }

    [Test]
    public async Task Match_MissingWordBoundary_ResolvesNothing()
    {
        var matcher = new SpdxLicenseTextMatcher("test", [new("Example", "same text")]);

        await Assert.That(matcher.TryMatch("sametext"u8, out _)).IsFalse();
    }

    [Test]
    public async Task Match_LiteralLessThanBeforeOptionalEnd_ParsesNextRule()
    {
        var matcher = new SpdxLicenseTextMatcher("test", [new("Example", "a<<beginOptional>>b<<<endOptional>>c")]);

        await Assert.That(matcher.TryMatch("ab<c"u8, out var id)).IsTrue();
        await Assert.That(id).IsEqualTo("Example");
    }

    [Test]
    public async Task Match_LiteralWordAdjacentToVariable_DoesNotUseUnsafeWordAnchor()
    {
        var matcher = new SpdxLicenseTextMatcher("test", [new("Example", "license<<var;name=\"holder\";original=\"holder\";match=\"holder\">>")]);

        await Assert.That(matcher.TryMatch("licenseholder"u8, out var id)).IsTrue();
        await Assert.That(id).IsEqualTo("Example");
    }

    [Test]
    [Arguments("<<beginOptionalExtra>>terms<<endOptionalExtra>>")]
    [Arguments("<<var;name=\"holder\";original=\"holder\">>")]
    public async Task Constructor_MalformedRuleThatOnlySharesAValidPrefix_RejectsTemplate(string template)
    {
        await Assert.That(() => new SpdxLicenseTextMatcher("test", [new("Example", template)]))
            .Throws<ArgumentException>();
    }

    private const string QuotedMit = """
        (The MIT License)

        Copyright (c) 2012-2013 Example Author

        Permission is hereby granted, free of charge, to any person obtaining
        a copy of this software and associated documentation files (the
        'Software'), to deal in the Software without restriction, including
        without limitation the rights to use, copy, modify, merge, publish,
        distribute, sublicense, and/or sell copies of the Software, and to
        permit persons to whom the Software is furnished to do so, subject to
        the following conditions:

        The above copyright notice and this permission notice shall be
        included in all copies or substantial portions of the Software.

        THE SOFTWARE IS PROVIDED 'AS IS', WITHOUT WARRANTY OF ANY KIND,
        EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF
        MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT.
        IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY
        CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT,
        TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE
        SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
        """;

    /// <summary>A template whose five unbounded variables make a near match costly to reject.</summary>
    private const string BacktrackingTemplate = """
        shared <<var;name="a";original="";match=".+">> mark <<var;name="b";original="";match=".+">> mark <<var;name="c";original="";match=".+">> mark <<var;name="d";original="";match=".+">> mark <<var;name="e";original="";match=".+">> closing
        """;

    private static byte[] BacktrackingText(string word, string ending)
        => Encoding.UTF8.GetBytes("shared " + string.Concat(Enumerable.Repeat(word + " mark ", 400)) + ending);

    private static SpdxLicenseTextMatcher CreateBundledMatcher(bool strict = false)
    {
        using var stream = typeof(SpdxLicenseTextCorpus).Assembly.GetManifestResourceStream(SpdxLicenseTextCorpus.EmbeddedResourceName)!;
        return SpdxLicenseTextCorpus.LoadMatcher(stream, new SpdxLicenseIndex(["MIT"], []), strict: strict);
    }

    [Test]
    public async Task Match_CostlyCandidateThatDoesNotMatch_StillResolvesTheMatchingTemplate()
    {
        var matcher = new SpdxLicenseTextMatcher(
            "test",
            [new("Costly", BacktrackingTemplate), new("Example", "shared <<var;name=\"rest\";original=\"\";match=\".+\">>")]);

        // The text never spells the word Costly ends with, so Costly neither matches it nor is held by it.
        await Assert.That(matcher.TryMatch(BacktrackingText("opening", "end"), out var licenseId)).IsTrue();
        await Assert.That(licenseId).IsEqualTo("Example");
    }

    [Test]
    public async Task Match_CostlyCandidateThatAlsoMatches_ResolvesNothing()
    {
        var matcher = new SpdxLicenseTextMatcher(
            "test",
            [new("Costly", BacktrackingTemplate), new("Example", "shared <<var;name=\"rest\";original=\"\";match=\".+\">>")]);

        // Costly requires more text and matches, and the text also holds everything Example requires.
        await Assert.That(matcher.TryMatch(BacktrackingText("closing", "closing"), out _)).IsFalse();
    }

    [Test]
    public async Task Match_InputExceedingTheWorkLimit_ResolvesNothingEveryTime()
    {
        var template = "shared" + string.Concat(Enumerable.Repeat(" <<var;name=\"a\";original=\"\";match=\".+\">> x", 400)) + " !";
        var matcher = new SpdxLicenseTextMatcher("test", [new("Costly", template), new("Example", "shared <<var;name=\"rest\";original=\"\";match=\".+\">>")]);
        var text = Encoding.UTF8.GetBytes("shared " + string.Concat(Enumerable.Repeat("x ", 500_000)));

        // Costly requires a final "!" that neither document has, so only a spent limit keeps Example from resolving the long one.
        await Assert.That(matcher.TryMatch("shared x x x x "u8, out var licenseId)).IsTrue();
        await Assert.That(licenseId).IsEqualTo("Example");
        await Assert.That(matcher.TryMatch(text, out _)).IsFalse();
        await Assert.That(matcher.TryMatch(text, out _)).IsFalse();
    }

    [Test]
    [Arguments("'", "'")]
    [Arguments("\"", "\"")]
    [Arguments("\u201c", "\u201d")]
    [Arguments("\u2018", "\u2019")]
    [Arguments("``", "''")]
    [Arguments("`", "'")]
    [Arguments("\u00ab", "\u00bb")]
    [Arguments("\u2039", "\u203a")]
    [Arguments("\u201e", "\u201f")]
    [Arguments("\u201a", "\u201b")]
    [Arguments("\u00b4", "\u00b4")]
    public async Task Match_QuotationVariant_ResolvesMit(string open, string close)
    {
        var text = QuotedMit
            .Replace("'Software'", $"{open}Software{close}", StringComparison.Ordinal)
            .Replace("'AS IS'", $"{open}AS IS{close}", StringComparison.Ordinal);

        await Assert.That(CreateBundledMatcher().TryMatch(Encoding.UTF8.GetBytes(text), out var licenseId)).IsTrue();
        await Assert.That(licenseId).IsEqualTo("MIT");
    }

    [Test]
    [Arguments("Permission is hereby granted", "Permission is not granted")]
    [Arguments("without restriction", "without commercial restriction")]
    [Arguments("'AS IS'", "'AS WAS'")]
    [Arguments("'AS IS'", "AS IS")]
    [Arguments("'AS IS'", "_AS IS_")]
    [Arguments("DEALINGS IN THE SOFTWARE.", "DEALINGS IN THE SOFTWARE. The Software shall be used for Good, not Evil.")]
    public async Task Match_QuotationVariantWithChangedTerms_ResolvesNothing(string original, string changed)
    {
        var text = QuotedMit.Replace(original, changed, StringComparison.Ordinal);

        await Assert.That(text).IsNotEqualTo(QuotedMit);
        await Assert.That(CreateBundledMatcher().TryMatch(Encoding.UTF8.GetBytes(text), out _)).IsFalse();
    }

    [Test]
    [Arguments("(MD5|MD4)", "md4", true)]
    [Arguments("(MD5|MD4)", "MD6", false)]
    [Arguments("name(\\(s\\))?", "Name(s)", true)]
    [Arguments("name(\\(s\\))?", "name(s", false)]
    [Arguments("([0-9]{4},\\s)*[0-9]{4}", "2001, 2002, 2003", true)]
    [Arguments("([0-9]{4},\\s)*[0-9]{4}", "2001, 202, 2003", false)]
    [Arguments("[^.]+\\.", "one sentence.", true)]
    [Arguments("[^.]+\\.", "two. sentences.", false)]
    [Arguments(".{2,4}", "abcd", true)]
    [Arguments(".{6,8}", "abc", false)]
    [Arguments(".{2,4}", "abcde", false)]
    [Arguments("-{1,2}", "--", true)]
    [Arguments("-{1,2}", "---", false)]
    [Arguments("(?:bb*|){2,}aa", "aa", true)]
    [Arguments("(?:(?:a?)+?..)?a", "babaa", false)]
    [Arguments("(The name of.+may not)|(Neither the name of.+nor the names of (its|their) contributors may)", "Neither the name of X nor the names of their contributors may", true)]
    [Arguments("(The name of.+may not)|(Neither the name of.+nor the names of (its|their) contributors may)", "Neither the name of X nor the names of our contributors may", false)]
    public async Task Match_VariableExpression_AppliesTheExpression(string expression, string value, bool expected)
    {
        var matcher = new SpdxLicenseTextMatcher("test", [new("Example", $"begin <<var;name=\"v\";original=\"\";match=\"{expression}\">> finish")]);

        await Assert.That(matcher.TryMatch(Encoding.UTF8.GetBytes($"begin {value} finish"), out _)).IsEqualTo(expected);
    }

    [Test]
    [Arguments("(.{2}){2}", "ab", false)]
    [Arguments("(.{2}){2}", "abcd", true)]
    [Arguments("(.{2}){2}", "abcde", false)]
    [Arguments("(.{2})?", "a", false)]
    [Arguments("(?:.{2,3})+", "a", false)]
    [Arguments("([ab]){2}", "ab", true)]
    [Arguments("([ab]){2}", "a", false)]
    [Arguments("(a){2}b", "aab", true)]
    [Arguments("(ab)c{2}", "abcc", true)]
    [Arguments("(ab)c{2}", "abcabc", false)]
    [Arguments("[']", "'", true)]
    [Arguments("['-']", "'", true)]
    [Arguments("[#-/]", "'", true)]
    [Arguments("[^']", "'", false)]
    [Arguments("[^'-']", "'", false)]
    [Arguments("[^#-/]", "'", false)]
    [Arguments("[a-z]", "'", false)]
    [Arguments("[^a-z]", "'", true)]
    [Arguments("a{", "a{", true)]
    [Arguments("a{,2}", "a{,2}", true)]
    [Arguments("a{x}", "a{x}", true)]
    [Arguments("a\\{2}", "a{2}", true)]
    [Arguments("[-[]", "[", true)]
    [Arguments("[a\\-[]", "-", true)]
    [Arguments("[]a]", "]", true)]
    [Arguments("[\\--z]", "a", false)]
    [Arguments("[\\--z]", "z", true)]
    [Arguments("[+-\\-]", ",", true)]
    [Arguments("\\w+", "e\u0301", true)]
    [Arguments("\\W", "\u0301", false)]
    [Arguments("\\w", "\u203f", true)]
    [Arguments("a\\nb", "a\nb", true)]
    [Arguments("a\\nb", "a\rb", false)]
    [Arguments("a\\rb", "a\rb", true)]
    [Arguments("a\\tb", "a\tb", true)]
    [Arguments("a\\tb", "a b", false)]
    [Arguments("a\\fb", "a\fb", true)]
    [Arguments("a\\vb", "a\vb", true)]
    [Arguments("a\\vb", "a\fb", false)]
    [Arguments("\\(\\<", "(<", true)]
    [Arguments("\\<a", "<a", true)]
    [Arguments("\\<a", "a", false)]
    [Arguments("Women\\'s", "women's", true)]
    [Arguments("[\\<a>]", "a", true)]
    [Arguments("[\\<1>]", "<", true)]
    [Arguments("[\\<1>]", "2", false)]
    [Arguments("\\<1a>", "<1a>", true)]
    [Arguments("\\<1a>", "1a", false)]
    public async Task Match_DelimitedVariableExpression_AgreesWithRegex(string expression, string value, bool expected)
    {
        await Assert.That(MatchesRegex(expression, value)).IsEqualTo(expected);
        await Assert.That(MatchesVariable(CreateDelimitedMatcher(expression), value)).IsEqualTo(expected);
    }

    [Test]
    [Arguments("'", "\u201c", true)]
    [Arguments("'", "a", false)]
    [Arguments("[^']", "\"", false)]
    [Arguments("[^']", "a", true)]
    [Arguments("[#-/]", "`", true)]
    [Arguments("[#-&]", "`", false)]
    public async Task Match_QuotationMarkInVariableExpression_StandsForEveryQuotationMark(string expression, string value, bool expected)
    {
        await Assert.That(MatchesVariable(CreateDelimitedMatcher(expression), value)).IsEqualTo(expected);
    }

    [Test]
    [Arguments("\u2010")]
    [Arguments("\u2011")]
    [Arguments("\u2012")]
    [Arguments("\u2013")]
    [Arguments("\u2014")]
    [Arguments("\u2015")]
    [Arguments("\u2212")]
    public async Task Match_DashVariant_IsEquivalentToAHyphen(string dash)
    {
        var matcher = new SpdxLicenseTextMatcher(
            "test",
            [new("Example", "a non-exclusive, royalty-free license <<var;name=\"v\";original=\"-\";match=\"-{1,2}\">> granted"), new("Other", $"another royalty{dash}free license")]);

        await Assert.That(matcher.TryMatch(Encoding.UTF8.GetBytes($"a non{dash}exclusive, royalty-free license {dash}{dash} granted"), out var licenseId)).IsTrue();
        await Assert.That(licenseId).IsEqualTo("Example");
        await Assert.That(matcher.TryMatch("another royalty-free license"u8, out licenseId)).IsTrue();
        await Assert.That(licenseId).IsEqualTo("Other");
    }

    [Test]
    [Arguments("a non exclusive, royalty-free license - granted")]
    [Arguments("a non/exclusive, royalty-free license - granted")]
    [Arguments("a non\u2013\u2013exclusive, royalty-free license - granted")]
    [Arguments("a non-exclusive, royalty-free license \u2013\u2013\u2013 granted")]
    [Arguments("a non\u00adexclusive, royalty-free license - granted")]
    public async Task Match_OtherCharacterInPlaceOfADash_ResolvesNothing(string document)
    {
        var matcher = new SpdxLicenseTextMatcher("test", [new("Example", "a non-exclusive, royalty-free license <<var;name=\"v\";original=\"-\";match=\"-{1,2}\">> granted")]);

        await Assert.That(matcher.TryMatch("a non-exclusive, royalty-free license - granted"u8, out _)).IsTrue();
        await Assert.That(matcher.TryMatch(Encoding.UTF8.GetBytes(document), out _)).IsFalse();
    }

    [Test]
    public async Task Match_BundledSleepycatWrittenWithEnDashes_ResolvesSleepycat()
    {
        var template = ReadBundledTemplates().Single(template => template.LicenseId == "Sleepycat");
        var text = Encoding.UTF8.GetBytes(RenderTemplate(template.Template, keepOptional: true, static () => false).Replace('-', '\u2013'));

        // Without the dashes folded the text fails its own template, and the shorter template that accepts it resolves it.
        await Assert.That(CreateBundledMatcher().TryMatch(text, out var licenseId)).IsTrue();
        await Assert.That(licenseId).IsEqualTo("Sleepycat");
    }

    [Test]
    [Arguments("[ab]{0,6000}", 6000, "", true)]
    [Arguments("[ab]{0,6000}", 6001, "", false)]
    [Arguments("(?:a|b){0,9000}", 4200, "", true)]
    [Arguments("\\w{2,8000}", 6000, "", true)]
    [Arguments("\\w{2,8000}", 8001, "", false)]
    [Arguments("(ab|a){0,5000}b", 5000, "b", true)]
    [Arguments("(ab|a){0,5000}b", 5001, "b", false)]
    [Arguments("(aa)*", 8000, "", true)]
    [Arguments("(aa)*", 8001, "", false)]
    [Arguments("(aa|aaaa)*", 12000, "", true)]
    [Arguments("(aa|aaaa)*", 12001, "", false)]
    [Arguments("(?:aa|)*", 12000, "", true)]
    public async Task Match_LargeBoundedQuantifierOverAPlainRun_IsDecidedWithinTheWorkLimit(string expression, int length, string ending, bool expected)
    {
        // A spent limit reports no match, so the accepted rows show the limit was not reached and the others pin the bound.
        await Assert.That(MatchesVariable(CreateDelimitedMatcher(expression), new string('a', length) + ending)).IsEqualTo(expected);
    }

    [Test]
    [Arguments("\\w")]
    [Arguments("\\W")]
    [Arguments("\\d")]
    [Arguments("\\D")]
    [Arguments("\\s")]
    [Arguments("\\S")]
    [Arguments("[\\w-]")]
    [Arguments("[^\\w-]")]
    [Arguments("[A-Z]")]
    [Arguments("[a-z]")]
    [Arguments("[^A-Z]")]
    [Arguments("[^a-z]")]
    [Arguments("[K-K]")]
    [Arguments("[K]")]
    [Arguments("K")]
    [Arguments("[\u212a-\u212b]")]
    [Arguments("[\u00c0-\u024f]")]
    [Arguments("[\u0370-\u03ff]")]
    [Arguments("[m-za-nc-ecc]")]
    [Arguments("[^m-za-nc-ecc]")]
    [Arguments("[\\da-f0-5\\d]")]
    public async Task Match_SingleCharacterExpression_AgreesWithRegexForEveryCharacter(string expression)
    {
        var matcher = CreateDelimitedMatcher(expression);
        var reference = CreateReference(expression);
        var differences = new List<string>();
        for (var value = 0; value <= char.MaxValue; value++)
        {
            // Quotation marks, and dashes, are equivalent to each other here by design, unlike in .NET.
            if (char.IsSurrogate((char)value) || "'`\"\u00b4\u00ab\u00bb\u2018\u2019\u201a\u201b\u201c\u201d\u201e\u201f\u2039\u203a-\u2010\u2011\u2012\u2013\u2014\u2015\u2212".Contains((char)value)) continue;
            var text = ((char)value).ToString();
            if (MatchesVariable(matcher, text) != reference.IsMatch(text)) differences.Add($"U+{value:X4}");
        }

        await Assert.That(string.Join(' ', differences)).IsEqualTo("");
    }

    [Test]
    public async Task Match_GeneratedVariableExpressions_AgreeWithRegex()
    {
        var random = new Random(20261223);
        var differences = new List<string>();
        for (var iteration = 0; iteration < 1000; iteration++)
        {
            var expression = GenerateExpression(random, 3);
            var matcher = CreateDelimitedMatcher(expression);
            var reference = CreateReference(expression);
            for (var sample = 0; sample < 12; sample++)
            {
                var value = string.Concat(Enumerable.Range(0, random.Next(7)).Select(_ => "abAB1 ."[random.Next(7)]));
                if (MatchesVariable(matcher, value) != reference.IsMatch(value)) differences.Add($"{expression} on '{value}'");
            }
        }

        await Assert.That(string.Join('\n', differences.Take(10))).IsEqualTo("");
    }

    [Test]
    public async Task Constructor_ArbitrarySyntax_NeverAcceptsAnExpressionRegexReadsDifferently()
    {
        const string alphabet = "aabB1-[]^{}2,()|*+?.\\wds: _<>'$";
        var random = new Random(20261224);
        var differences = new List<string>();
        var compared = 0;
        for (var iteration = 0; iteration < 20_000; iteration++)
        {
            var expression = string.Concat(Enumerable.Range(0, random.Next(1, 10)).Select(_ => alphabet[random.Next(alphabet.Length)]));
            SpdxLicenseTextMatcher matcher;
            try
            {
                matcher = CreateDelimitedMatcher(expression);
            }
            catch (ArgumentException)
            {
                continue;
            }

            Regex reference;
            try
            {
                reference = CreateReference(expression);
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
            {
                differences.Add($"{expression} is accepted");
                continue;
            }

            compared++;
            // The expression itself is a likely match when syntax is mistaken for literals.
            string[] values = ["", "a", "b", "-", "[", "a]", "a1b", expression, .. Enumerable.Range(0, 4).Select(_ => string.Concat(Enumerable.Range(0, random.Next(5)).Select(_ => alphabet[random.Next(alphabet.Length)])))];
            foreach (var value in values)
            {
                // Presentation marks are not text here by design, unlike in .NET.
                if (value.Contains("**") || value.Contains("---") || value.Contains("___")) continue;
                if (MatchesVariable(matcher, value) != reference.IsMatch(value)) differences.Add($"{expression} on '{value}'");
            }
        }

        await Assert.That(string.Join('\n', differences.Take(10))).IsEqualTo("");
        await Assert.That(compared).IsGreaterThan(1000);
    }

    [Test]
    public async Task Constructor_EscapedCharacter_IsReadAsRegexReadsItOrRejected()
    {
        var differences = new List<string>();
        for (var value = 0; value <= char.MaxValue; value++)
        {
            // Quotation marks, and dashes, are equivalent to each other here by design, unlike in .NET.
            if (char.IsSurrogate((char)value) || "'`\"\u00b4\u00ab\u00bb\u2018\u2019\u201a\u201b\u201c\u201d\u201e\u201f\u2039\u203a-\u2010\u2011\u2012\u2013\u2014\u2015\u2212".Contains((char)value)) continue;
            var text = ((char)value).ToString();
            foreach (var expression in (string[])[$"\\{text}", $"[\\{text}]"])
            {
                SpdxLicenseTextMatcher matcher;
                try
                {
                    matcher = CreateDelimitedMatcher(expression);
                }
                catch (ArgumentException)
                {
                    continue;
                }

                try
                {
                    if (MatchesVariable(matcher, text) != CreateReference(expression).IsMatch(text)) differences.Add($"U+{value:X4} differs");
                }
                catch (ArgumentException)
                {
                    differences.Add($"U+{value:X4} is accepted");
                }
            }
        }

        await Assert.That(string.Join(' ', differences.Take(20))).IsEqualTo("");
    }

    [Test]
    public async Task Constructor_ExpressionNestedBeyondTheDepthLimit_RejectsTemplate()
    {
        const int limit = SpdxLicenseTemplateProgram.MaximumNestingDepth;

        await Assert.That(MatchesVariable(CreateDelimitedMatcher(new string('(', limit) + "a" + new string(')', limit)), "a")).IsTrue();
        await Assert.That(() => CreateDelimitedMatcher(new string('(', limit + 1) + "a" + new string(')', limit + 1))).Throws<ArgumentException>();
    }

    [Test]
    public async Task Constructor_OptionalRulesNestedBeyondTheDepthLimit_RejectsTemplate()
    {
        const int limit = SpdxLicenseTemplateProgram.MaximumNestingDepth;
        static string Nested(int depth) => "begin " + string.Concat(Enumerable.Repeat("<<beginOptional>>a ", depth)) + string.Concat(Enumerable.Repeat("<<endOptional>>", depth));

        await Assert.That(new SpdxLicenseTextMatcher("test", [new("Example", Nested(limit))]).TryMatch("begin a a"u8, out _)).IsTrue();
        await Assert.That(() => new SpdxLicenseTextMatcher("test", [new("Example", Nested(limit + 1))])).Throws<ArgumentException>();
    }

    [Test]
    public async Task Match_DocumentSpellingAnAnchorWithAnotherCase_KeepsEveryMatchingCandidate()
    {
        // The Kelvin sign lowers to "k", so both templates match. They require the same amount of text, so neither is preferred.
        SpdxLicenseTextTemplate[] templates = [new("A", "Kite <<var;name=\"v\";original=\"\";match=\"'\">>foo'"), new("B", "<<var;name=\"v\";original=\"\";match=\"K\">>ite 'foo'")];
        var matcher = new SpdxLicenseTextMatcher("test", templates);

        foreach (var document in (string[])["Kite 'foo'", "\u212aite \u201cfoo\u201d"])
        {
            var text = Encoding.UTF8.GetBytes(document);
            // Each template alone resolves the document, so resolving nothing means both were selected.
            foreach (var template in templates) await Assert.That(new SpdxLicenseTextMatcher("test", [template]).TryMatch(text, out _)).IsTrue();
            await Assert.That(matcher.TryMatch(text, out _)).IsFalse();
        }
    }

    [Test]
    public async Task Match_WordThatMayJoinAVariable_KeepsEveryMatchingCandidate()
    {
        // "Kitex" satisfies both templates, because the whitespace between "Kite" and the variable is optional.
        // They require the same amount of text, so neither is preferred.
        SpdxLicenseTextTemplate[] templates = [new("A", "Kite <<var;name=\"v\";original=\"\";match=\"x\">> 'foo'"), new("B", "Kitex 'fo<<var;name=\"v\";original=\"\";match=\"o\">>'")];
        var text = "Kitex \u201cfoo\u201d"u8.ToArray();

        // Each template alone resolves the document, so resolving nothing means both were selected.
        foreach (var template in templates) await Assert.That(new SpdxLicenseTextMatcher("test", [template]).TryMatch(text, out _)).IsTrue();
        await Assert.That(new SpdxLicenseTextMatcher("test", templates).TryMatch(text, out _)).IsFalse();
    }

    [Test]
    [Arguments("   1. Redistributions")]
    [Arguments("   1.Redistributions")]
    [Arguments("   1Redistributions")]
    public async Task Match_BundledBsd1ClauseWithBulletJoinedToTheNextWord_ResolvesBsd1Clause(string bullet)
    {
        var text = $"""
            Copyright (c) 2026 Example All rights reserved.
            Redistribution and use in source and binary forms, with or without modification, are permitted provided that the following conditions are met:

            {bullet} of source code must retain the above copyright notice, this list of conditions and the following disclaimer.
            THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS “AS IS” AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDERS AND CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
            """;

        await Assert.That(CreateBundledMatcher().TryMatch(Encoding.UTF8.GetBytes(text), out var licenseId)).IsTrue();
        await Assert.That(licenseId).IsEqualTo("BSD-1-Clause");
    }

    [Test]
    public async Task Match_EveryBundledTemplate_IsSelectedWheneverItMatches()
    {
        var differences = new System.Collections.Concurrent.ConcurrentBag<string>();
        var unmatched = new System.Collections.Concurrent.ConcurrentBag<string>();
        var templates = ReadBundledTemplates();
        Parallel.ForEach(templates, template =>
        {
            var matcher = new SpdxLicenseTextMatcher("test", [template]);
            var program = SpdxLicenseTemplateProgram.Compile(template.Template);
            var random = new Random(template.LicenseId.Length);
            for (var variant = 0; variant < 8; variant++)
            {
                // Variants keep or drop optional text, and keep, drop, or randomly drop the whitespace beside rules.
                var document = RenderTemplate(template.Template, keepOptional: (variant & 1) == 0, (variant >> 1) switch
                {
                    0 => static () => false,
                    1 => static () => true,
                    _ => () => random.Next(2) == 0,
                });
                if (variant >= 4) document = document.Replace('"', '\u201c').Replace('\'', '\u2019');
                var folded = new char[document.Length];
                SpdxLicenseTemplateProgram.Fold(document, folded);
                var expected = program.IsMatch(folded, long.MaxValue, out _, out _);
                // Every rendering must match, or the comparison below would hold for a document no template accepts.
                if (!expected) unmatched.Add($"{template.LicenseId}#{variant}");
                if (matcher.TryMatch(Encoding.UTF8.GetBytes(document), out _) != expected) differences.Add($"{template.LicenseId}#{variant}");
            }
        });

        await Assert.That(string.Join(' ', differences.Order().Take(20))).IsEqualTo("");
        await Assert.That(string.Join(' ', unmatched.Order().Take(20))).IsEqualTo("");
        await Assert.That(templates).IsNotEmpty();
    }

    [Test]
    [Arguments("Sleepycat", "BSD-3-Clause")]
    [Arguments("FSL-1.1-MIT", "MIT")]
    [Arguments("Net-SNMP", "BSD-3-Clause")]
    [Arguments("OpenSSL", "SSLeay-standalone")]
    [Arguments("BSD-2-Clause-FreeBSD", "BSD-2-Clause-Views")]
    [Arguments("BSD-2-Clause-NetBSD", "BSD-2-Clause")]
    [Arguments("bzip2-1.0.5", "bzip2-1.0.6")]
    public async Task Match_BundledTextAlsoAcceptedByATemplateWithLessRequiredText_ResolvesItsOwnLicense(string licenseId, string otherLicenseId)
    {
        var templates = ReadBundledTemplates();
        var template = templates.Single(template => template.LicenseId == licenseId);
        var other = templates.Single(template => template.LicenseId == otherLicenseId);
        var text = Encoding.UTF8.GetBytes(RenderTemplate(template.Template, keepOptional: true, static () => false));

        // The other template alone resolves the text, so the answer comes from preferring the one that requires more of it.
        await Assert.That(new SpdxLicenseTextMatcher("test", [other]).TryMatch(text, out _)).IsTrue();
        await Assert.That(CreateBundledMatcher().TryMatch(text, out var resolved)).IsTrue();
        await Assert.That(resolved).IsEqualTo(licenseId);
    }

    [Test]
    [Arguments("MIT", "BSD-3-Clause")]
    [Arguments("BSD-3-Clause", "MIT")]
    [Arguments("MIT", "ISC")]
    [Arguments("Apache-2.0", "MIT")]
    public async Task Match_DocumentHoldingTheCompleteTextsOfTwoLicenses_ResolvesNothing(string firstLicenseId, string secondLicenseId)
    {
        var templates = ReadBundledTemplates();
        var first = RenderTemplate(templates.Single(template => template.LicenseId == firstLicenseId).Template, keepOptional: true, static () => false);
        var second = RenderTemplate(templates.Single(template => template.LicenseId == secondLicenseId).Template, keepOptional: true, static () => false);
        var matcher = CreateBundledMatcher();

        // Each text alone resolves its license, so resolving nothing comes from the document holding both.
        await Assert.That(matcher.TryMatch(Encoding.UTF8.GetBytes(first), out var resolved)).IsTrue();
        await Assert.That(resolved).IsEqualTo(firstLicenseId);
        await Assert.That(matcher.TryMatch(Encoding.UTF8.GetBytes(second), out resolved)).IsTrue();
        await Assert.That(resolved).IsEqualTo(secondLicenseId);
        await Assert.That(matcher.TryMatch(Encoding.UTF8.GetBytes(first + "\n\n" + second), out _)).IsFalse();
    }

    private const string PassageTemplate = """
        <<var;name="copyright";original="Copyright (c) <year> <owner>";match=".{0,5000}">>

        Anyone may use this work for any purpose provided that this notice stays on every copy of the work.
        """;

    private const string PassageOtherTemplate = """
        You must not sell the program, and you must give every recipient the complete corresponding source code
        together with a written offer that stays valid for three full years after the day of the last delivery.
        """;

    [Test]
    // Sixteen words another license has as its text, in front of the complete text of the license that matched.
    [Arguments("you must give every recipient the complete corresponding source code together with a written offer that", false)]
    // The words may be wrapped and punctuated differently.
    [Arguments("You must give every recipient\nthe complete corresponding source code; together with a written offer -- that stays", false)]
    // Fifteen words are not a passage.
    [Arguments("you must give every recipient the complete corresponding source code together with a written offer", true)]
    // The same words in another order are text of no license.
    [Arguments("every recipient you must give the complete corresponding source code together with a written offer that stays", true)]
    // A long notice that is text of no license is still a notice.
    [Arguments("Copyright 2020 Example. This package holds the reference implementation and was written by many people over many years of careful work.", true)]
    // The matched license's own words are never a passage of another license.
    [Arguments("this notice stays on every copy of the work", true)]
    public async Task Match_PassageOfAnotherLicenseInFrontOfTheMatchedText_ResolvesNothing(string preface, bool expected)
    {
        var matcher = new SpdxLicenseTextMatcher("test", [new("Example", PassageTemplate), new("Other", PassageOtherTemplate)]);
        const string text = "Anyone may use this work for any purpose provided that this notice stays on every copy of the work.";

        await Assert.That(matcher.TryMatch(Encoding.UTF8.GetBytes("Copyright (c) 2020 Example\n\n" + text), out _)).IsTrue();
        await Assert.That(matcher.TryMatch(Encoding.UTF8.GetBytes(preface + "\n\n" + text), out _)).IsEqualTo(expected);
    }

    [Test]
    public async Task Match_PassageOfAnotherLicenseAtAnyWordOffset_ResolvesNothing()
    {
        // Only some runs of words are tested for every document, so the passage is moved across all of them.
        var matcher = new SpdxLicenseTextMatcher("test", [new("Example", PassageTemplate), new("Other", PassageOtherTemplate)]);
        const string text = "Anyone may use this work for any purpose provided that this notice stays on every copy of the work.";
        const string passage = "you must give every recipient the complete corresponding source code together with a written offer that";
        var shortened = passage[..passage.LastIndexOf(' ')];
        var wrong = new List<string>();
        for (var explained = 0; explained <= 2; explained++)
        {
            for (var unexplained = 0; unexplained <= 26; unexplained++)
            {
                var front = string.Concat(Enumerable.Repeat("anyone may use this work ", explained)) + string.Concat(Enumerable.Range(0, unexplained).Select(static index => $"filler{index} "));
                if (matcher.TryMatch(Encoding.UTF8.GetBytes(front + passage + "\n\n" + text), out _)) wrong.Add($"resolved {explained}/{unexplained}");
                if (!matcher.TryMatch(Encoding.UTF8.GetBytes(front + shortened + "\n\n" + text), out _)) wrong.Add($"unresolved {explained}/{unexplained}");
            }
        }

        await Assert.That(wrong).IsEmpty();
    }

    [Test]
    public async Task Match_PassageSharedWithTheMatchedLicense_ResolvesThatLicense()
    {
        // Both licenses state the same sentence, so the sentence does not say that the other one applies.
        const string shared = "the work is provided as it is and without any warranty of any kind whether express or implied at all";
        var matcher = new SpdxLicenseTextMatcher(
            "test",
            [
                new("Example", "<<var;name=\"notice\";original=\"notice\";match=\".{0,5000}\">> Anyone may use this work. " + shared),
                new("Other", "Nobody may sell this work without a written permission of the author. " + shared),
            ]);

        var matched = matcher.TryMatch(Encoding.UTF8.GetBytes(shared + "\n\nAnyone may use this work. " + shared), out var resolved);

        await Assert.That(matched).IsTrue();
        await Assert.That(resolved).IsEqualTo("Example");
    }

    [Test]
    [Arguments("FSL-1.1-MIT")]
    [Arguments("Sleepycat")]
    [Arguments("Caldera")]
    public async Task Match_BundledTextThatItsOwnTemplateRejects_DoesNotResolveAShorterLicense(string licenseId)
    {
        // A sentence in front makes the text fail its own template, while a shorter template still accepts
        // the document through its leading variable. What that variable accepted is text of the longer license.
        var text = RenderTemplate(ReadBundledTemplates().Single(template => template.LicenseId == licenseId).Template, keepOptional: true, static () => false);
        var matcher = CreateBundledMatcher();

        await Assert.That(matcher.TryMatch(Encoding.UTF8.GetBytes(text), out var resolved)).IsTrue();
        await Assert.That(resolved).IsEqualTo(licenseId);
        await Assert.That(matcher.TryMatch(Encoding.UTF8.GetBytes("This file states the terms for the whole package.\n\n" + text), out _)).IsFalse();
    }

    [Test]
    [Arguments("MIT")]
    [Arguments("ISC")]
    [Arguments("BSD-3-Clause")]
    public async Task Match_DocumentRepeatingOneLicenseText_ResolvesThatLicense(string licenseId)
    {
        var text = RenderTemplate(ReadBundledTemplates().Single(template => template.LicenseId == licenseId).Template, keepOptional: true, static () => false);

        await Assert.That(CreateBundledMatcher().TryMatch(Encoding.UTF8.GetBytes(text + "\n\n" + text + "\n\n" + text), out var resolved)).IsTrue();
        await Assert.That(resolved).IsEqualTo(licenseId);
    }

    [Test]
    public async Task Match_EveryBundledText_ResolvesItsOwnLicenseOrNothing()
    {
        var wrong = new System.Collections.Concurrent.ConcurrentBag<string>();
        var resolved = 0;
        var matcher = CreateBundledMatcher();
        Parallel.ForEach(ReadBundledTemplates(), template =>
        {
            foreach (var keepOptional in (bool[])[true, false])
            {
                var text = Encoding.UTF8.GetBytes(RenderTemplate(template.Template, keepOptional, static () => false));
                if (!matcher.TryMatch(text, out var licenseId)) continue;
                Interlocked.Increment(ref resolved);
                if (licenseId != template.LicenseId) wrong.Add($"{template.LicenseId}->{licenseId}");
            }
        });

        // StandardML-NJ is the deprecated identifier of the same license, and its template requires more of the same text.
        await Assert.That(string.Join(' ', wrong.Distinct().Order())).IsEqualTo("SMLNJ->StandardML-NJ");
        await Assert.That(resolved).IsGreaterThan(0);
    }

    [Test]
    [Arguments("heading")]
    [Arguments("deeper headings")]
    [Arguments("underline")]
    [Arguments("bold")]
    [Arguments("bold heading")]
    [Arguments("// ")]
    [Arguments("# ")]
    [Arguments("; ")]
    [Arguments("-- ")]
    [Arguments("block comment")]
    public async Task Match_EveryBundledTextInAnotherPresentation_ResolvesWhatThePlainTextResolves(string presentation)
    {
        var differences = new System.Collections.Concurrent.ConcurrentBag<string>();
        var resolved = 0;
        var matcher = CreateBundledMatcher();
        Parallel.ForEach(ReadBundledTemplates(), template =>
        {
            var text = RenderTemplate(template.Template, keepOptional: true, static () => false);
            matcher.TryMatch(Encoding.UTF8.GetBytes(text), out var expected);
            matcher.TryMatch(Encoding.UTF8.GetBytes(Present(text, presentation)), out var actual);
            if (actual.Length != 0) Interlocked.Increment(ref resolved);
            if (actual != expected) differences.Add($"{template.LicenseId}:{expected}->{actual}");
        });

        await Assert.That(string.Join(' ', differences.Order())).IsEqualTo("");
        await Assert.That(resolved).IsGreaterThan(600);
    }

    /// <summary>Writes a license text in another presentation that leaves its words alone.</summary>
    private static string Present(string text, string presentation)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Trim('\n').Split('\n');
        var title = Array.FindIndex(lines, static line => line.Any(char.IsLetter));
        switch (presentation)
        {
            case "heading":
                lines[title] = "# " + lines[title].Trim();
                break;
            case "deeper headings":
                lines = [.. lines.Select(static line => Regex.Replace(line, @"^(\s*#+)(?=\s)", "$1#"))];
                break;
            case "underline":
                lines[title] += "\n=====";
                break;
            case "bold":
                lines[title] = $"**{lines[title].Trim()}**";
                break;
            case "bold heading":
                lines[title] = $"## **{lines[title].Trim()}**";
                break;
            case "block comment":
                return "/*\n * " + string.Join("\n * ", lines) + "\n */\n";
            default:
                return presentation + string.Join("\n" + presentation, lines) + "\n";
        }

        return string.Join('\n', lines);
    }

    /// <summary>The spellings the SPDX matching guidelines declare equivalent, one group per line.</summary>
    private static readonly string[][] EquivalentSpellings =
    [
        ["acknowledgement", "acknowledgment"], ["analog", "analogue"], ["and", "&"], ["analyze", "analyse"], ["artifact", "artefact"],
        ["authorization", "authorisation"], ["authorized", "authorised"], ["caliber", "calibre"], ["canceled", "cancelled"],
        ["capitalizations", "capitalisations"], ["catalog", "catalogue"], ["categorize", "categorise"], ["center", "centre"],
        ["copyright holder", "copyright owner"], ["emphasized", "emphasised"], ["favor", "favour"], ["favorite", "favourite"],
        ["fulfill", "fulfil"], ["fulfillment", "fulfilment"], ["initialize", "initialise"], ["judgement", "judgment"],
        ["labeling", "labelling"], ["labor", "labour"], ["license", "licence"], ["maximize", "maximise"],
        ["merchantability", "merchantibility"], ["modeled", "modelled"], ["modeling", "modelling"], ["noncommercial", "non-commercial"],
        ["offense", "offence"], ["optimize", "optimise"], ["organization", "organisation"], ["organize", "organise"],
        ["percent", "per cent"], ["practice", "practise"], ["program", "programme"], ["realize", "realise"], ["recognize", "recognise"],
        ["signaling", "signalling"], ["sublicense", "sub-license", "sub license"], ["utilization", "utilisation"], ["while", "whilst"],
        ["wilfull", "wilful"], ["http://", "https://"], ["(c)", "\u00a9"],
    ];

    [Test]
    [Arguments(1)]
    [Arguments(2)]
    public async Task Match_EveryBundledTextInAnEquivalentSpelling_ResolvesWhatThePlainTextResolves(int shift)
    {
        var differences = new System.Collections.Concurrent.ConcurrentBag<string>();
        var resolved = 0;
        var rewritten = 0;
        var matcher = CreateBundledMatcher();
        Parallel.ForEach(ReadBundledTemplates(), template =>
        {
            var plain = RenderTemplate(template.Template, keepOptional: true, static () => false);
            var respelled = RenderTemplate(template.Template, keepOptional: true, static () => false, literal => Respell(literal, shift));
            if (respelled != plain) Interlocked.Increment(ref rewritten);
            matcher.TryMatch(Encoding.UTF8.GetBytes(plain), out var expected);
            matcher.TryMatch(Encoding.UTF8.GetBytes(respelled), out var actual);
            if (actual.Length != 0) Interlocked.Increment(ref resolved);
            if (actual != expected) differences.Add($"{template.LicenseId}:{expected}->{actual}");
        });

        await Assert.That(string.Join(' ', differences.Order())).IsEqualTo("");
        await Assert.That(resolved).IsGreaterThan(600);
        await Assert.That(rewritten).IsGreaterThan(500);
    }

    /// <summary>Replaces every spelling in literal template text with another one of its group.</summary>
    private static string Respell(string literal, int shift)
    {
        return EquivalentSpellingPattern.Replace(literal, match =>
        {
            var written = Regex.Replace(match.Value, @"\s+", " ");
            var group = EquivalentSpellings.Single(group => group.Contains(written, StringComparer.OrdinalIgnoreCase));
            return group[(Array.FindIndex(group, form => form.Equals(written, StringComparison.OrdinalIgnoreCase)) + shift) % group.Length];
        });
    }

    private static readonly Regex EquivalentSpellingPattern = new(
        string.Join('|', EquivalentSpellings.SelectMany(static group => group).OrderByDescending(static form => form.Length).Select(static form =>
            (char.IsLetter(form[0]) ? @"(?<![\p{L}\p{Nd}])" : "") + Regex.Escape(form).Replace(@"\ ", @"\s+") + (char.IsLetter(form[^1]) ? @"(?![\p{L}\p{Nd}])" : ""))),
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    [Test]
    [Arguments("the licence terms", "the license terms", true)]
    [Arguments("the license terms", "The Licence\nterms", true)]
    [Arguments("the license terms", "the licences terms", false)]
    [Arguments("the license terms", "thelicence terms", false)]
    [Arguments("the license terms", "the licenceterms", false)]
    [Arguments("the licenses terms", "the licences terms", false)]
    [Arguments("merchantibility is disclaimed", "MERCHANTABILITY is disclaimed", true)]
    [Arguments("see http://example.org/a", "see https://example.org/a", true)]
    [Arguments("see <https://example.org/a>", "see <http://example.org/a>", true)]
    [Arguments("see http://example.org/a", "see ftp://example.org/a", false)]
    [Arguments("see http://example.org/a", "see http://example.com/a", false)]
    [Arguments("notice (c) holder", "notice \u00a9 holder", true)]
    [Arguments("notice \u00a9 holder", "notice (C) holder", true)]
    [Arguments("notice (c) 2020", "notice Copyright 2020", false)]
    [Arguments("notice (c) holder", "notice (d) holder", false)]
    [Arguments("five percent of it", "five per cent of it", true)]
    [Arguments("five per cent of it", "five percent of it", true)]
    [Arguments("five per cent of it", "five per\n  cent of it", true)]
    [Arguments("five percent of it", "five per of it", false)]
    [Arguments("you may sublicense it", "you may sub-license it", true)]
    [Arguments("you may sub license it", "you may sublicense it", true)]
    [Arguments("you may sub-license it", "you may sub license it", true)]
    [Arguments("you may sublicense it", "you may sub-licence it", false)]
    [Arguments("for noncommercial use", "for non-commercial use", true)]
    [Arguments("the copyright holder may", "the copyright owner may", true)]
    [Arguments("the copyright owner may", "the copyright\nholder may", true)]
    [Arguments("the stake holder may", "the stake owner may", false)]
    [Arguments("the copyright holders may", "the copyright owners may", false)]
    [Arguments("this and that", "this & that", true)]
    [Arguments("this & that", "this and that", true)]
    [Arguments("this and that", "this or that", false)]
    [Arguments("this and that", "this&that", false)]
    [Arguments("while it lasts", "whilst it lasts", true)]
    public async Task Match_EquivalentSpelling_IsTheSameTextOnlyAsAWholeWord(string template, string text, bool expected)
    {
        var matcher = new SpdxLicenseTextMatcher("test", [new("Example", template), new("Other", "unrelated words here")]);

        await Assert.That(matcher.TryMatch(Encoding.UTF8.GetBytes(template), out _)).IsTrue();
        await Assert.That(matcher.TryMatch(Encoding.UTF8.GetBytes(text), out _)).IsEqualTo(expected);
    }

    [Test]
    [Arguments("## Terms\n\ngranted to you", true)]
    [Arguments("Terms\n-----\ngranted to you", true)]
    [Arguments("Terms\n--\ngranted to you", false)]
    [Arguments("Terms\n111\ngranted to you", false)]
    [Arguments("Terms\n...\ngranted to you", false)]
    [Arguments("##Terms granted to you", true)]
    [Arguments("Terms# granted to you", false)]
    [Arguments("(#Terms granted to you", false)]
    [Arguments("Terms *granted* to you", false)]
    [Arguments("Terms **granted** to you", true)]
    [Arguments("Terms **not** granted to you", false)]
    [Arguments("Terms gran**ted** to you", false)]
    [Arguments("//Terms\n//granted to you", true)]
    [Arguments("// Terms\n//\n\n  // granted to you", true)]
    [Arguments("// Terms\r\n// granted to you\r\n", true)]
    [Arguments("// Terms\ngranted to you", false)]
    [Arguments("Terms\n// granted to you", false)]
    [Arguments("// Terms\n; granted to you", false)]
    [Arguments("////////////\n// Terms\n// granted to you\n////////////", true)]
    [Arguments("// # Terms\n// granted to you", true)]
    [Arguments("/* Terms granted to you */", true)]
    [Arguments("/**\n * Terms\n * granted to you\n **/", true)]
    [Arguments("/*\n * Terms\n * granted to you\n */\n", true)]
    [Arguments("/*\n * Terms\n granted to you\n */", false)]
    [Arguments("/* Terms\n * granted to you", false)]
    [Arguments("/*/ Terms granted to you", false)]
    [Arguments("**Terms granted to you**", true)]
    [Arguments(" * Terms\n * granted to you", true)]
    [Arguments("Terms\ngranted to you */", false)]
    public async Task Match_PresentationMark_IsIgnoredOnlyWhereItCannotBeText(string text, bool expected)
    {
        var matcher = new SpdxLicenseTextMatcher("test", [new("Example", "Terms granted to you")]);

        await Assert.That(matcher.TryMatch(Encoding.UTF8.GetBytes(text), out _)).IsEqualTo(expected);
    }

    [Test]
    [Arguments("## Terms **granted** to you ----")]
    [Arguments("<<beginOptional>>#<<endOptional>> Terms granted to you <<beginOptional>>====<<endOptional>>")]
    public async Task Match_PresentationMarkInTheTemplate_IsNotRequiredOfTheDocument(string template)
    {
        var matcher = new SpdxLicenseTextMatcher("test", [new("Example", template)]);

        await Assert.That(matcher.TryMatch("Terms granted to you"u8, out _)).IsTrue();
        await Assert.That(matcher.TryMatch("### Terms **granted** to you\n===="u8, out _)).IsTrue();
        await Assert.That(matcher.TryMatch("### Terms **refused** to you\n===="u8, out _)).IsFalse();
    }

    [Test]
    [Arguments("opening inner words closing words", false)]
    [Arguments("opening (inner words) closing words", false)]
    [Arguments("openinginner words closing words", true)]
    [Arguments("opening inner wordsclosing words", true)]
    public async Task Match_AnotherLicenseTextInsideTheDocument_CountsOnlyWhenItStandsApartFromOtherWords(string text, bool resolves)
    {
        SpdxLicenseTextTemplate[] templates =
        [
            new("Outer", "<<var;name=\"v\";original=\"\";match=\".+\">>closing words"),
            new("Inner", "inner words"),
        ];
        var matcher = new SpdxLicenseTextMatcher("test", templates);

        await Assert.That(matcher.TryMatch(Encoding.UTF8.GetBytes(text), out var licenseId)).IsEqualTo(resolves);
        await Assert.That(licenseId).IsEqualTo(resolves ? "Outer" : "");
    }

    [Test]
    public async Task Match_AttributeWhoseNameEndsInMatch_IsNotReadAsTheExpression()
    {
        var matcher = new SpdxLicenseTextMatcher("test", [new("Example", "begin <<var; name=\"v\"; original=\"\"; nomatch=\"^bad\"; match=\"a\">> finish")]);

        // The other attribute holds an unsupported anchor, so construction succeeds only if it is not read.
        await Assert.That(matcher.TryMatch("begin a finish"u8, out _)).IsTrue();
        await Assert.That(matcher.TryMatch("begin b finish"u8, out _)).IsFalse();
        await Assert.That(() => new SpdxLicenseTextMatcher("test", [new("Example", "begin <<var;name=\"v\";original=\"\";nomatch=\".*\";match=\"^bad\">> finish")])).Throws<ArgumentException>();
    }

    [Test]
    public async Task Match_RequiredWordsLongerThanTheSearchedAnchor_StillSelectTheTemplate()
    {
        var first = new string('q', 300);
        var second = new string('z', 200);
        var matcher = new SpdxLicenseTextMatcher("test", [new("Example", $"{first} {second} end"), new("Other", "unrelated words here")]);

        await Assert.That(matcher.TryMatch(Encoding.UTF8.GetBytes($"{first} {second} end"), out var licenseId)).IsTrue();
        await Assert.That(licenseId).IsEqualTo("Example");
        await Assert.That(matcher.TryMatch(Encoding.UTF8.GetBytes($"{first} {second[..^1]} end"), out _)).IsFalse();
    }

    [Test]
    [Arguments("<<var;name=\"v\";original=\"\";nomatch=\".*\">>")]
    [Arguments("<<var;name=\"v\";original=\"\";match=\"a\";match=\"b\">>")]
    public async Task Constructor_VariableWithoutExactlyOneMatchAttribute_RejectsTemplate(string rule)
    {
        await Assert.That(() => new SpdxLicenseTextMatcher("test", [new("Example", $"begin {rule} finish")])).Throws<ArgumentException>();
    }

    [Test]
    [Arguments("granted to you", true)]
    [Arguments("granted to you \n", true)]
    [Arguments("granted to you. Commercial use is prohibited", false)]
    [Arguments("granted to you Commercial use is prohibited", false)]
    [Arguments("granted to you\n\nCommercial use is prohibited.", false)]
    [Arguments("granted to you,", false)]
    [Arguments("granted to", false)]
    [Arguments("granted to you..", false)]
    public async Task Match_FinalPeriod_MayBeMissingOnlyWhereTheDocumentEnds(string ending, bool expected)
    {
        await AssertToleratedAsync("Terms. All rights are granted to you.", "Terms. All rights are " + ending, expected);
        // A period inside the text separates sentences, so it is required wherever it stands.
        await AssertToleratedAsync("Terms. All rights are granted to you.", "Terms All rights are " + ending, false);
    }

    [Test]
    [Arguments("provided *AS IS* to you", true)]
    [Arguments("provided *as\nis* to you", true)]
    [Arguments("provided AS IS to you", false)]
    [Arguments("provided *AS IS, except for commercial use* to you", false)]
    [Arguments("provided *AS* IS to you", false)]
    [Arguments("*provided* \"AS IS\" to you", false)]
    [Arguments("provided * \"AS IS\" to you", false)]
    [Arguments("provided _AS IS_ to you", false)]
    public async Task Match_Emphasis_StandsOnlyForAQuotationMarkOfTheTemplate(string text, bool expected)
        => await AssertToleratedAsync("provided \"AS IS\" to you", text, expected);

    [Test]
    [Arguments("the licensor's terms")]
    [Arguments("the <<var;name=\"owner\";original=\"licensor\";match=\"licensor\">>'s terms")]
    [Arguments("the licensor'<<var;name=\"owner\";original=\"s\";match=\"s\">> terms")]
    [Arguments("the <<var;name=\"a\";original=\"licensor\";match=\"licensor\">>'<<var;name=\"b\";original=\"s\";match=\"s\">> terms")]
    [Arguments("the licensor<<beginOptional>>'s<<endOptional>> terms")]
    [Arguments("the <<beginOptional>>licensor<<endOptional>>'s terms")]
    [Arguments("the licensor<<beginOptional>>'<<endOptional>>s terms")]
    [Arguments("the licensor' <<var;name=\"owner\";original=\"s\";match=\"s\">> terms")]
    [Arguments("the <<var;name=\"owner\";original=\"licensor\";match=\"licensor\">> 's terms")]
    [Arguments("the licensor<<beginOptional>> '<<endOptional>>s terms")]
    public async Task Match_EmphasisInPlaceOfAnApostrophe_ResolvesNothing(string template)
    {
        foreach (var strict in (bool[])[false, true])
        {
            var matcher = new SpdxLicenseTextMatcher("test", [new("Example", template)], strict: strict);

            await Assert.That(matcher.TryMatch("the licensor's terms"u8, out _)).IsTrue();
            await Assert.That(matcher.TryMatch("the licensor*s terms"u8, out _)).IsFalse();
        }
    }

    [Test]
    [Arguments("Here \"<<var;name=\"a\";original=\"\";match=\"[a-z ]+\">>\" is provided")]
    [Arguments("Here \"<<beginOptional>>the software<<endOptional>>\" is provided")]
    [Arguments("Here <<beginOptional>>is \"the software\" that<<endOptional>> is provided")]
    public async Task Match_EmphasisAroundARule_StandsForTheQuotationMarks(string template)
    {
        var matcher = new SpdxLicenseTextMatcher("test", [new("Example", template)]);

        var text = template.Contains("that", StringComparison.Ordinal) ? "Here is *the software* that is provided" : "Here *the software* is provided";
        await Assert.That(matcher.TryMatch(Encoding.UTF8.GetBytes(text), out _)).IsTrue();
    }

    /// <summary>A spelling that begins in one part of a document and ends in another belongs to neither license.</summary>
    [Test]
    [Arguments("Commercial use forbidden by copyright", "Holder may redistribute freely", "Commercial use forbidden by copyright\nHolder may redistribute freely")]
    [Arguments("Commercial use forbidden", "Copyright <<beginOptional>>registered <<endOptional>>holder grants permission", "Commercial use forbidden\nCopyright holder grants permission")]
    [Arguments("Commercial use forbidden", "Acknowledge<<beginOptional>>s<<endOptional>>ment is required", "Commercial use forbidden\nAcknowledgement is required")]
    [Arguments("Commercial use is non", "infringement of nothing at all", "Commercial use is non\ninfringement of nothing at all")]
    [Arguments("Commercial use forbidden\"", "\"Everyone\" may redistribute freely", "Commercial use forbidden\"\"Everyone\" may redistribute freely")]
    public async Task Match_SpellingAcrossABoundary_NeverHidesAnotherLicense(string inner, string outer, string text)
    {
        foreach (var strict in (bool[])[false, true])
        {
            var matcher = new SpdxLicenseTextMatcher("test",
                [new("Outer", "<<var;name=\"v\";original=\"\";match=\".+\">>" + outer), new("Inner", inner)], strict: strict);

            await Assert.That(matcher.TryMatch(Encoding.UTF8.GetBytes(text), out var licenseId)).IsFalse().Because(licenseId);
        }
    }

    [Test]
    public async Task Match_TemplateDividedIntoLiteralsAndRules_AnswersLikeTheUndividedOne()
    {
        string[] words = ["and", "&", "copyright", "holder", "owner", "sub-license", "sublicense", "non", "infringement", "non-infringement", "noninfringement", "acknowledgement", "(c)", "\u00a9", "\"as is\"", "licensor's", "terms", "use"];
        var random = new Random(20261228);
        var wrong = new List<string>();
        for (var iteration = 0; iteration < 3000; iteration++)
        {
            var inner = Write("inner");
            var outer = Write("outer");
            // Beside the variable in front of it, this word has one spelling only.
            if (outer.StartsWith("non", StringComparison.Ordinal)) outer = "use " + outer;
            // The document holds both texts apart from each other, so the outer license never resolves alone.
            var outerTemplate = new SpdxLicenseTextTemplate("Outer", "<<var;name=\"v\";original=\"\";match=\".+\">>" + Divide(outer, out var outerDivided));
            var innerTemplate = new SpdxLicenseTextTemplate("Inner", Divide(inner, out var innerDivided));
            var matcher = new SpdxLicenseTextMatcher("test", [outerTemplate, innerTemplate]);
            var innerText = Respell(inner, innerDivided);
            var outerText = Respell(outer, outerDivided);
            var document = innerText + " " + outerText;
            // Without these the document could stay unresolved because it matches neither license.
            if (!new SpdxLicenseTextMatcher("test", [outerTemplate]).TryMatch(Encoding.UTF8.GetBytes(document), out _)) wrong.Add($"outer does not match: {document}");
            if (!new SpdxLicenseTextMatcher("test", [innerTemplate]).TryMatch(Encoding.UTF8.GetBytes(innerText), out _)) wrong.Add($"inner does not match: {innerText}");
            if (matcher.TryMatch(Encoding.UTF8.GetBytes(document), out var licenseId)) wrong.Add($"{licenseId}: {document}");
            // The same emphasis is refused in every division of the apostrophe.
            var alone = new SpdxLicenseTextMatcher("test", [new("Example", Divide("the licensor's " + outer, out _))]);
            if (!alone.TryMatch(Encoding.UTF8.GetBytes("the licensor's " + outer), out _)) wrong.Add($"not matched: {outer}");
            if (alone.TryMatch(Encoding.UTF8.GetBytes("the licensor*s " + outer), out _)) wrong.Add($"apostrophe: {outer}");
            // So is another spelling of a part of a longer word.
            var longer = new SpdxLicenseTextMatcher("test", [new("Example", Divide("noninfringements " + outer, out _))]);
            if (longer.TryMatch(Encoding.UTF8.GetBytes("non-infringements " + outer), out _)) wrong.Add($"longer word: {outer}");
        }

        await Assert.That(string.Join('\n', wrong.Take(5))).IsEqualTo("");

        string Write(string name)
        {
            var text = new StringBuilder(words[random.Next(words.Length)]);
            for (var count = random.Next(2, 6); count > 0; count--) text.Append(' ').Append(words[random.Next(words.Length)]);
            return text.Append(' ').Append(name).Append("text ").Append(words[random.Next(words.Length)]).ToString();
        }

        // Puts a part of the text into a rule that accepts exactly that part.
        string Divide(string text, out bool divided)
        {
            var start = random.Next(text.Length);
            var length = random.Next(1, text.Length - start + 1);
            var part = text.Substring(start, length);
            var kind = random.Next(3);
            divided = kind != 0;
            return kind switch
            {
                0 => text,
                1 => $"{text[..start]}<<beginOptional>>{part}<<endOptional>>{text[(start + length)..]}",
                _ => $"{text[..start]}<<var;name=\"d\";original=\"\";match=\"{Regex.Escape(part).Replace("\"", "['`]", StringComparison.Ordinal)}\">>{text[(start + length)..]}",
            };
        }

        // A rule accepts a divided spelling only as written, so only an undivided text takes other spellings.
        string Respell(string text, bool divided)
        {
            if (divided) return text;
            foreach (var (one, other) in ((string, string)[])[("sub-license", "sublicense"), ("non-infringement", "noninfringement"), ("\"", "``")])
            {
                text = random.Next(2) == 0 ? text.Replace(one, other, StringComparison.Ordinal) : text.Replace(other, one, StringComparison.Ordinal);
            }

            return text;
        }
    }

    [Test]
    [Arguments("NON-INFRINGEMENT", true)]
    [Arguments("NON INFRINGEMENT", true)]
    [Arguments("INFRINGEMENT", false)]
    [Arguments("NON-INFRINGEMENTS", false)]
    [Arguments("NONINFRINGEMENTS", false)]
    [Arguments("NON-INFRINGEMENTX", false)]
    [Arguments("XNONINFRINGEMENT", false)]
    public async Task Match_NoninfringementSpelling_IsTheSameWord(string spelling, bool expected)
    {
        await AssertToleratedAsync("fitness and noninfringement are disclaimed", $"fitness and {spelling} are disclaimed", expected);
        if (expected) await AssertToleratedAsync($"fitness and {spelling} are disclaimed", "fitness and noninfringement are disclaimed", expected);
    }

    [Test]
    [Arguments("no noninfringement<<var;name=\"plural\";original=\"s\";match=\"s\">> given")]
    [Arguments("no noninfringement<<beginOptional>>s<<endOptional>> given")]
    [Arguments("no <<beginOptional>>noninfringement<<endOptional>>s given")]
    [Arguments("no <<var;name=\"a\";original=\"\";match=\".*\">>noninfringements given")]
    [Arguments("no noninfringement <<var;name=\"plural\";original=\"s\";match=\"s\">> given")]
    [Arguments("no noninfringement\n\u00a0<<var;name=\"plural\";original=\"s\";match=\"s\">> given")]
    [Arguments("no noninfringement <<beginOptional>>s<<endOptional>> given")]
    public async Task Match_NoninfringementBesideARule_IsNotReadAsAWholeWord(string template)
    {
        var matcher = new SpdxLicenseTextMatcher("test", [new("Example", template)]);

        await Assert.That(matcher.TryMatch("no noninfringements given"u8, out _)).IsTrue();
        await Assert.That(matcher.TryMatch("no non-infringements given"u8, out _)).IsFalse();
    }

    /// <summary>Asserts whether a document matches a template by default, and that it never does under strict matching.</summary>
    private static async Task AssertToleratedAsync(string template, string text, bool expected)
    {
        SpdxLicenseTextTemplate[] templates = [new("Example", template)];
        var tolerant = new SpdxLicenseTextMatcher("test", templates);
        var strict = new SpdxLicenseTextMatcher("test", templates, strict: true);

        await Assert.That(tolerant.TryMatch(Encoding.UTF8.GetBytes(template), out _)).IsTrue();
        await Assert.That(strict.TryMatch(Encoding.UTF8.GetBytes(template), out _)).IsTrue();
        await Assert.That(tolerant.TryMatch(Encoding.UTF8.GetBytes(text), out _)).IsEqualTo(expected);
        await Assert.That(strict.TryMatch(Encoding.UTF8.GetBytes(text), out _)).IsFalse();
    }

    [Test]
    public async Task CountMarks_EveryCharacter_AgreesWithTheCharactersMatchingMakesEqual()
    {
        var wrong = new List<string>();
        for (var value = 0; value <= char.MaxValue; value++)
        {
            var character = (char)value;
            var expected = SpdxLicenseTemplateProgram.Fold(character) is '"' or '-' or '*' || (char.IsWhiteSpace(character) && character is not (' ' or '\n' or '\r' or '\t'));
            if (SpdxLicenseTemplateProgram.CountMarks([character]) != (expected ? 1 : 0)) wrong.Add($"U+{value:X4}");
        }

        await Assert.That(string.Join(' ', wrong)).IsEqualTo("");
    }

    /// <summary>A spelling or a mark that the document may choose says nothing about how much room another license has.</summary>
    [Test]
    [Arguments("non-infringement", "noninfringement")]
    [Arguments("noninfringement", "non infringement")]
    [Arguments("sub-license", "sublicense")]
    [Arguments("non\u00a0infringement", "noninfringement")]
    [Arguments("non\u2009infringement", "noninfringement")]
    [Arguments("non\u000binfringement", "noninfringement")]
    [Arguments("``quoted''", "'quoted'")]
    [Arguments("``quoted''", "*quoted*")]
    [Arguments("\u201cquoted\u201d", "``quoted''")]
    public async Task Match_EquivalentSpelling_NeverHidesAnotherLicense(string one, string other)
    {
        foreach (var (written, used) in ((string, string)[])[(one, one), (one, other), (other, one), (other, other)])
        {
            // A template states a quotation with marks, and only a document emphasizes it instead.
            if (written.StartsWith('*')) continue;
            foreach (var strict in (bool[])[false, true])
            {
                // Once the matching template has the spelling, and once the license that it would hide.
                var outer = new SpdxLicenseTextMatcher("test",
                    [new("Outer", $"<<var;name=\"v\";original=\"\";match=\".+\">>No warranty of {written} is given"), new("Inner", "Commercial use forbidden")], strict: strict);
                var inner = new SpdxLicenseTextMatcher("test",
                    [new("Outer", "<<var;name=\"v\";original=\"\";match=\".+\">>No warranty is given whatsoever"), new("Inner", $"Commercial {written} forbidden")], strict: strict);

                await Assert.That(outer.TryMatch(Encoding.UTF8.GetBytes($"Commercial use forbidden\nNo warranty of {used} is given"), out _)).IsFalse();
                await Assert.That(inner.TryMatch(Encoding.UTF8.GetBytes($"Commercial {used} forbidden\nNo warranty is given whatsoever"), out _)).IsFalse();
            }
        }
    }

    /// <summary>
    /// A document that writes "&amp;" for the "and" of a template is two characters too short for the other license.
    /// Two characters between the licenses make up for it, also when they are marks. Fewer do not, and a run of
    /// three is erased as a separator line, so those documents show the limit of comparing lengths.
    /// </summary>
    [Test]
    [Arguments(" -- ", "")]
    [Arguments(" \"\" ", "")]
    [Arguments(" * * ", "")]
    [Arguments(" \u2013\u2013 ", "")]
    [Arguments(" :: ", "")]
    [Arguments(" - ", "Outer")]
    [Arguments(" --- ", "Outer")]
    public async Task Match_ShorterEquivalentWordAfterASeparator_HidesAnotherLicenseOnlyWithoutRoom(string separator, string expected)
    {
        SpdxLicenseTextTemplate[] templates = [new("Outer", "<<var;name=\"v\";original=\"\";match=\".+\">>No warranty of this and more"), new("Inner", "Commercial use forbidden")];
        foreach (var strict in (bool[])[false, true])
        {
            var matcher = new SpdxLicenseTextMatcher("test", templates, strict: strict);

            matcher.TryMatch(Encoding.UTF8.GetBytes($"Commercial use forbidden{separator}No warranty of this & more"), out var licenseId);
            await Assert.That(licenseId).IsEqualTo(expected);
        }
    }

    /// <summary>
    /// The text of X11 includes the text of MIT, and only the lengths tell that from an X11 text beside an MIT text.
    /// Copyright notices long enough to be an MIT text therefore leave X11 unresolved, which is a known limit of
    /// comparing lengths. The answer is then missing and not wrong.
    /// </summary>
    [Test]
    [Arguments(0, "X11")]
    [Arguments(593, "X11")]
    [Arguments(594, "")]
    [Arguments(2000, "")]
    public async Task Match_X11WithALongCopyrightNotice_ResolvesUntilTheNoticeCouldBeMit(int noticeLength, string expected)
    {
        var notices = string.Concat(new string('x', noticeLength).Chunk(20).Select(static line => new string(line) + "\n"));
        var text = RenderTemplate(ReadBundledTemplates().Single(static template => template.LicenseId == "X11").Template, keepOptional: true, static () => false);
        var document = text.Insert(text.IndexOf("Copyright", StringComparison.Ordinal), notices);

        foreach (var strict in (bool[])[false, true])
        {
            CreateBundledMatcher(strict).TryMatch(Encoding.UTF8.GetBytes(document), out var licenseId);
            await Assert.That(licenseId).IsEqualTo(expected);
        }
    }

    /// <summary>However many occurrences are respelled, a license that includes a shorter one is itself, and with the shorter one added it is two.</summary>
    [Test]
    [Arguments("and", "&", false)]
    [Arguments("noninfringement", "non-infringement", true)]
    [Arguments("noninfringement", "non infringement", true)]
    [Arguments("non-infringement", "noninfringement", true)]
    [Arguments("``and''", "\"and\"", true)]
    [Arguments("``and''", "*and*", true)]
    [Arguments("``and''", "\u201cand\u201d", true)]
    public async Task Match_LicenseThatIncludesAShorterOne_ResolvesWhateverPartIsRespelled(string written, string used, bool detectsTheOther)
    {
        string[] verbs = ["copy", "sell", "lend", "rent", "give", "use", "modify", "share", "distribute", "publish"];
        const string shorter = "You may copy";
        SpdxLicenseTextTemplate[] templates = [new("Long", "<<var;name=\"v\";original=\"\";match=\".*\">>You may " + string.Join($" {written} ", verbs)), new("Short", shorter)];
        var tolerant = new SpdxLicenseTextMatcher("test", templates);
        var strict = new SpdxLicenseTextMatcher("test", templates, strict: true);
        for (var count = 0; count < verbs.Length; count++)
        {
            foreach (var fromTheEnd in (bool[])[false, true])
            {
                var text = new StringBuilder("You may copy");
                for (var index = 1; index < verbs.Length; index++)
                {
                    var respelled = fromTheEnd ? index >= verbs.Length - count : index <= count;
                    text.Append(' ').Append(respelled ? used : written).Append(' ').Append(verbs[index]);
                }

                tolerant.TryMatch(Encoding.UTF8.GetBytes(text.ToString()), out var licenseId);
                strict.TryMatch(Encoding.UTF8.GetBytes(text.ToString()), out var strictId);
                await Assert.That(licenseId).IsEqualTo("Long").Because(text.ToString());
                await Assert.That(strictId is "Long" or "").IsTrue().Because(text.ToString());
                if (detectsTheOther) await Assert.That(tolerant.TryMatch(Encoding.UTF8.GetBytes($"{shorter}\n{text}"), out _)).IsFalse().Because(text.ToString());
            }
        }
    }

    [Test]
    public async Task Match_EveryCombinationOfToleratedDifferences_ResolvesMitAndNoChangedTerms()
    {
        var mit = QuotedMit.Replace('\'', '"');
        var tolerant = CreateBundledMatcher();
        var strict = CreateBundledMatcher(strict: true);
        var wrong = new List<string>();
        foreach (var period in (bool[])[true, false])
        foreach (var quote in (string[])["\"", "*"])
        foreach (var spelling in (string[])["NONINFRINGEMENT", "NON-INFRINGEMENT", "NON INFRINGEMENT"])
        foreach (var bold in (bool[])[false, true])
        {
            var text = mit.Replace("\"", quote, StringComparison.Ordinal).Replace("NONINFRINGEMENT", spelling, StringComparison.Ordinal).TrimEnd();
            if (!period) text = text.TrimEnd('.');
            if (bold) text = text.Replace("Permission is", "**Permission** is", StringComparison.Ordinal);
            var name = $"{period} {quote} {spelling} {bold}";
            if (Resolve(tolerant, text) != "MIT") wrong.Add($"{name}: not MIT");
            var plain = period && quote == "\"" && spelling == "NONINFRINGEMENT" && !bold;
            if (Resolve(strict, text) != (plain ? "MIT" : "")) wrong.Add($"{name}: strict");
            string[] changed =
            [
                text + " Commercial use is prohibited.",
                text + "\n\nYou must pay a licensing fee.",
                text.Replace("free of charge, ", "", StringComparison.Ordinal),
                text.Replace("to deal", "Redistribution is not permitted. to deal", StringComparison.Ordinal),
                text.Replace("persons to whom", "persons * to whom", StringComparison.Ordinal),
                text.Replace("following conditions:", "following conditions", StringComparison.Ordinal),
                text.Replace("OF ANY KIND", "OF SOME KIND", StringComparison.Ordinal),
            ];
            for (var index = 0; index < changed.Length; index++)
            {
                if (changed[index] == text) wrong.Add($"{name}: change {index} did nothing");
                if (Resolve(tolerant, changed[index]) != "" || Resolve(strict, changed[index]) != "") wrong.Add($"{name}: change {index} resolved");
            }
        }

        await Assert.That(string.Join('\n', wrong)).IsEqualTo("");

        static string Resolve(SpdxLicenseTextMatcher matcher, string text)
        {
            matcher.TryMatch(Encoding.UTF8.GetBytes(text), out var licenseId);
            return licenseId;
        }
    }

    [Test]
    [Arguments("BSD-2-Clause-FreeBSD", "final period")]
    [Arguments("BSD-4-Clause-UC", "bold")]
    public async Task Match_StrictMatchingOfAToleratedText_NeverAnswersWithANeighbor(string licenseId, string difference)
    {
        var text = Differ(RenderTemplate(ReadBundledTemplates().Single(template => template.LicenseId == licenseId).Template, keepOptional: true, static () => false), difference);

        await Assert.That(CreateBundledMatcher().TryMatch(Encoding.UTF8.GetBytes(text), out var resolved)).IsTrue();
        await Assert.That(resolved).IsEqualTo(licenseId);
        await Assert.That(CreateBundledMatcher(strict: true).TryMatch(Encoding.UTF8.GetBytes(text), out _)).IsFalse();
    }

    [Test]
    public async Task Match_NoninfringementAfterARuleThatContinuesTheWord_IsNotReadAsAWholeWord()
    {
        foreach (var gap in (string[])["", " "])
        {
            var matcher = new SpdxLicenseTextMatcher("test", [new("Example", $"no <<var;name=\"a\";original=\"x\";match=\"x\">>{gap}noninfringement given")]);

            await Assert.That(matcher.TryMatch("no xnoninfringement given"u8, out _)).IsTrue();
            await Assert.That(matcher.TryMatch("no xnon-infringement given"u8, out _)).IsFalse();
        }
    }

    [Test]
    [Arguments("## Terms\n\ngranted to you", false)]
    [Arguments("Terms **granted** to you", false)]
    [Arguments("Terms\n-----\ngranted to you", true)]
    [Arguments("# Terms\n# granted to you", true)]
    [Arguments("Terms granted to you", true)]
    public async Task Match_PresentationMarkUnderStrictMatching_IsIgnoredOnlyWhereTheGuidelinesSaySo(string text, bool expected)
    {
        var matcher = new SpdxLicenseTextMatcher("test", [new("Example", "Terms granted to you")], strict: true);

        await Assert.That(matcher.TryMatch(Encoding.UTF8.GetBytes(text), out _)).IsEqualTo(expected);
    }

    [Test]
    public async Task Match_EveryBundledTextWithAToleratedDifference_NeverResolvesAnotherLicense()
    {
        string[] kinds = ["final period", "emphasis", "noninfringement", "deeper headings", "bold", "brackets"];
        var tolerant = CreateBundledMatcher();
        var strict = CreateBundledMatcher(strict: true);
        var differences = new System.Collections.Concurrent.ConcurrentDictionary<string, bool>();
        var strictDifferences = new System.Collections.Concurrent.ConcurrentDictionary<string, bool>();
        var tolerated = new int[kinds.Length];
        // The texts share one pair of matchers and one reading of the unchanged text, which are most of the cost.
        Parallel.ForEach(ReadBundledTemplates(), template =>
        {
            foreach (var keepOptional in (bool[])[true, false])
            {
                var text = RenderTemplate(template.Template, keepOptional, static () => false);
                var expected = Resolve(tolerant, text);
                var expectedStrict = Resolve(strict, text);
                if (expected != expectedStrict) strictDifferences.TryAdd($"unchanged: {template.LicenseId} {expected}->{expectedStrict}", true);
                for (var i = 0; i < kinds.Length; i++)
                {
                    var changed = Differ(text, kinds[i]);
                    if (changed == text) continue;
                    var actual = Resolve(tolerant, changed);
                    if (actual.Length != 0) Interlocked.Increment(ref tolerated[i]);
                    if (actual.Length != 0 && actual != expected) differences.TryAdd($"{kinds[i]}: {template.LicenseId} {expected}->{actual}", true);
                    var actualStrict = Resolve(strict, changed);
                    if (actualStrict.Length != 0 && actualStrict != actual) strictDifferences.TryAdd($"{kinds[i]}: {template.LicenseId} {actual}->{actualStrict}", true);
                }
            }
        });

        await Assert.That(string.Join('\n', differences.Keys.Order(StringComparer.Ordinal))).IsEqualTo("");
        // Strict matching gives the answer of the default or none, although a neighboring template may match strictly.
        await Assert.That(string.Join('\n', strictDifferences.Keys.Order(StringComparer.Ordinal))).IsEqualTo("");
        for (var i = 0; i < kinds.Length; i++)
        {
            await Assert.That(tolerated[i]).IsGreaterThan(kinds[i] switch { "brackets" => 0, "deeper headings" => 5, _ => 300 }).Because(kinds[i]);
        }

        static string Resolve(SpdxLicenseTextMatcher matcher, string text)
        {
            matcher.TryIdentify(Encoding.UTF8.GetBytes(text), out var licenseIds, out _);
            return licenseIds;
        }
    }

    private static string Differ(string text, string difference) => difference switch
    {
        "final period" => Regex.Replace(text, @"\s*\.\s*\z", ""),
        "emphasis" => Regex.Replace(text, "[\"\u201c\u201d]([^\"\u201c\u201d\n]+)[\"\u201c\u201d]", "*$1*"),
        "noninfringement" => Regex.Replace(text, "non-?infringement", static match => match.Value.Contains('-') ? "noninfringement" : "NON-INFRINGEMENT", RegexOptions.IgnoreCase),
        "brackets" => text.Replace("[]", "{}", StringComparison.Ordinal),
        _ => Present(text, difference),
    };

    internal static List<SpdxLicenseTextTemplate> ReadBundledTemplates()
    {
        using var stream = typeof(SpdxLicenseTextCorpus).Assembly.GetManifestResourceStream(SpdxLicenseTextCorpus.EmbeddedResourceName)!;
        using var brotli = new BrotliStream(stream, CompressionMode.Decompress);
        using var reader = new BinaryReader(brotli, Encoding.UTF8);
        reader.ReadInt32();
        if (reader.ReadInt32() == 2) reader.ReadInt32();
        ReadText();
        var templates = new List<SpdxLicenseTextTemplate>();
        for (var count = reader.ReadInt32(); count > 0; count--)
        {
            var licenseId = ReadText();
            templates.Add(new SpdxLicenseTextTemplate(licenseId, ReadText()));
        }

        return templates;

        string ReadText() => Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadInt32()));
    }

    /// <summary>Writes a document from a template, using a text each variable accepts.</summary>
    internal static string RenderTemplate(string template, bool keepOptional, Func<bool> dropWhitespaceBesideRule, Func<string, string>? rewriteLiteral = null)
    {
        var document = new StringBuilder();
        var depth = 0;
        var position = 0;
        // A rule starts at the last two of consecutive "<" characters, and the ones before them are literal text.
        foreach (Match rule in Regex.Matches(template, "<<(?!<)(.*?)>>", RegexOptions.Singleline))
        {
            AppendLiteral(rule.Index, followsRule: position != 0, precedesRule: true);
            position = rule.Index + rule.Length;
            var body = rule.Groups[1].Value.Trim();
            if (body == "beginOptional") depth++;
            else if (body == "endOptional") depth--;
            else if (depth == 0 || keepOptional) document.Append(VariableValue(body));
        }

        AppendLiteral(template.Length, followsRule: position != 0, precedesRule: false);
        return document.ToString();

        void AppendLiteral(int end, bool followsRule, bool precedesRule)
        {
            if (depth != 0 && !keepOptional) return;
            var literal = template.AsSpan(position, end - position);
            if (followsRule && dropWhitespaceBesideRule()) literal = literal.TrimStart();
            if (precedesRule && dropWhitespaceBesideRule()) literal = literal.TrimEnd();
            if (rewriteLiteral is null) document.Append(literal);
            else document.Append(rewriteLiteral(literal.ToString()));
        }

        // The original text need not satisfy the expression, so texts the expression spells out are tried after it.
        static string VariableValue(string rule)
        {
            var fields = Regex.Match(rule, "original=\"(.*)\";match=\"(.*)\"\\z", RegexOptions.Singleline);
            var expression = new Regex($@"\A(?:{fields.Groups[2].Value})\z", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Singleline);
            var spelled = Regex.Replace(Regex.Replace(fields.Groups[2].Value, @"\[[^\]]*\]\{0,\d+\}", ""), @"\\(.)", "$1");
            string[] seeds = [fields.Groups[1].Value, .. spelled.Split('|')];
            return seeds.SelectMany(seed => Enumerable.Range(0, seed.Length + 1).Select(cut => seed[..^cut])).First(expression.IsMatch);
        }
    }

    [Test]
    public async Task Match_AnchorSelectedCandidates_AgreeWithMatchingEveryTemplate()
    {
        string[] words = ["kite", "\u212aelvin", "\u00e5ngstr\u00f6m", "software", "license", "'quoted'", "notice", "terms", "(c)", "licensor's"];
        var random = new Random(20261225);
        var differences = new List<string>();
        var resolved = 0;
        for (var iteration = 0; iteration < 400; iteration++)
        {
            var templates = new SpdxLicenseTextTemplate[5];
            var documents = new string[templates.Length];
            for (var index = 0; index < templates.Length; index++)
            {
                var template = new StringBuilder();
                var document = new StringBuilder();
                for (var part = random.Next(2, 5); part > 0; part--)
                {
                    var word = words[random.Next(words.Length)];
                    // Whitespace next to a rule is optional, so templates and documents both vary it.
                    var gap = random.Next(4) == 0 ? "" : " ";
                    switch (random.Next(6))
                    {
                        case 0:
                            template.Append("<<var;name=\"v\";original=\"\";match=\".+\">>").Append(gap);
                            document.Append(word).Append(' ');
                            break;
                        case 1:
                            template.Append("<<beginOptional>>").Append(word).Append(gap).Append("<<endOptional>>");
                            if (random.Next(2) == 0) document.Append(word).Append(' ');
                            break;
                        default:
                            template.Append(word).Append(gap);
                            document.Append(word).Append(' ');
                            break;
                    }
                }

                templates[index] = new SpdxLicenseTextTemplate($"T{index}", template.Append("end").ToString());
                documents[index] = document.Append("end").ToString();
            }

            var matcher = new SpdxLicenseTextMatcher("test", templates);
            var programs = templates.Select(static template => SpdxLicenseTemplateProgram.Compile(template.Template)).ToArray();
            var contained = templates.Select(static template => SpdxLicenseTemplateProgram.Compile(template.Template, contained: true)).ToArray();
            var measures = templates.Select(static template =>
            {
                SpdxLicenseTemplateProgram.FindRequiredWords(template.Template, out _, out _, out var length, out var marks);
                return (Length: length, Unmarked: length - marks);
            }).ToArray();
            foreach (var original in documents)
            {
                var document = string.Concat(original.Select(value => value switch
                {
                    ' ' => random.Next(4) == 0 ? "" : " ",
                    'k' or '\u212a' => "kK\u212a"[random.Next(3)].ToString(),
                    '\u00e5' => "\u00e5\u00c5\u212b"[random.Next(3)].ToString(),
                    '\'' => "'\"`\u2019\u201c"[random.Next(5)].ToString(),
                    _ => (random.Next(2) == 0 ? char.ToUpperInvariant(value) : value).ToString(),
                }));
                var folded = new char[document.Length];
                SpdxLicenseTemplateProgram.Fold(document, folded);
                // The rule is applied to every template here, and by the matcher only to the ones its anchors select.
                var matching = Enumerable.Range(0, programs.Length).Where(index => programs[index].IsMatch(folded, long.MaxValue, out _, out _)).ToArray();
                var expected = "";
                if (matching.Length != 0)
                {
                    var most = matching.Max(index => measures[index].Length);
                    var best = matching.Where(index => measures[index].Length == most).ToArray();
                    var remainingLength = SpdxLicenseTemplateProgram.CountText(folded) - measures[best[0]].Length;
                    var remainingUnmarked = SpdxLicenseTemplateProgram.CountText(folded) - SpdxLicenseTemplateProgram.CountMarks(folded) - measures[best[0]].Unmarked;
                    if (best.Length == 1 && !Enumerable.Range(0, programs.Length).Any(index => index != best[0] && (measures[index].Length <= remainingLength || measures[index].Unmarked <= remainingUnmarked) && contained[index].IsMatch(folded, long.MaxValue, out _, out _)))
                    {
                        expected = templates[best[0]].LicenseId;
                    }
                }

                matcher.TryMatch(Encoding.UTF8.GetBytes(document), out var actual);
                if (actual.Length != 0) resolved++;
                if (actual != expected) differences.Add($"'{document}' resolved '{actual}', expected '{expected}'");
            }
        }

        await Assert.That(string.Join('\n', differences.Take(5))).IsEqualTo("");
        await Assert.That(resolved).IsGreaterThan(100);
    }

    [Test]
    [Arguments("(aa)*")]
    [Arguments("(aa|aaaa)*")]
    [Arguments("(?:aa|)*")]
    [Arguments("(aa|aaaa){0,100000}")]
    [Arguments("(ab|a)*")]
    [Arguments("[ab]{0,100000}")]
    [Arguments("(a|aa)+")]
    public async Task IsMatch_RepeatOverALongerRun_SpendsWorkInProportion(string expression)
    {
        var program = SpdxLicenseTemplateProgram.Compile($"<<var;name=\"v\";original=\"\";match=\"{expression}\">>");

        var matched = program.IsMatch(new string('a', 8_000), long.MaxValue, out _, out var work);
        var matchedTwice = program.IsMatch(new string('a', 16_000), long.MaxValue, out _, out var workTwice);

        // Quadratic work would quadruple, so a factor of three separates it from proportional work.
        await Assert.That(matched && matchedTwice).IsTrue();
        await Assert.That(workTwice).IsLessThan(3 * work);
    }

    [Test]
    public async Task IsMatch_OverlappingLiteralMatches_CountsEveryComparison()
    {
        var program = SpdxLicenseTemplateProgram.Compile($"<<var;name=\"v\";original=\"\";match=\".*\">>{new string('a', 1000)}");
        var text = new string('a', 10_000);

        program.IsMatch(text, long.MaxValue, out _, out var work);
        program.IsMatch(text, 1_000_000, out var exhausted, out var limitedWork);

        await Assert.That(work).IsGreaterThan(9_000_000);
        await Assert.That(exhausted).IsTrue();
        await Assert.That(limitedWork).IsLessThan(1_000_000 + text.Length);
    }

    [Test]
    [Arguments(32)]
    [Arguments(1024)]
    public async Task IsMatch_AlternationExceedingTheWorkLimit_StopsNearTheLimit(int branches)
    {
        const long limit = 1_000_000;
        var program = SpdxLicenseTemplateProgram.Compile($"<<var;name=\"v\";original=\"\";match=\".*x(?:{string.Join('|', Enumerable.Repeat("a", branches))})\">>");
        var text = string.Concat(Enumerable.Repeat("xy", 50_000));

        program.IsMatch(text, limit, out var exhausted, out var work);

        await Assert.That(exhausted).IsTrue();
        await Assert.That(work).IsLessThan(limit + 5 * text.Length);
    }

    private static string GenerateExpression(Random random, int depth)
    {
        string[] atoms = ["a", "b", "B", "1", "\\.", ".", "[ab]", "[^a]", "[a-b1]", "\\w", "\\s", "\\d", "ab"];
        string[] quantifiers = ["", "", "", "*", "+", "?", "{2}", "{1,2}", "{0,3}", "{2,}", "+?"];
        var parts = Enumerable.Range(0, random.Next(1, 4)).Select(_ =>
        {
            var atom = depth > 0 && random.Next(3) == 0
                ? $"{(random.Next(2) == 0 ? "(" : "(?:")}{GenerateExpression(random, depth - 1)})"
                : atoms[random.Next(atoms.Length)];
            return atom + quantifiers[random.Next(quantifiers.Length)];
        });
        return string.Join(random.Next(4) == 0 ? "|" : "", parts);
    }

    /// <summary>Delimits the variable so that adjacent template whitespace cannot absorb part of its value.</summary>
    private static SpdxLicenseTextMatcher CreateDelimitedMatcher(string expression)
        => new("test", [new("Example", $"begin:<<var;name=\"v\";original=\"\";match=\"{expression}\">>:finish")]);

    private static bool MatchesVariable(SpdxLicenseTextMatcher matcher, string value)
        => matcher.TryMatch(Encoding.UTF8.GetBytes($"begin:{value}:finish"), out _);

    /// <summary>Asks .NET whether the whole value matches.</summary>
    /// <remarks>The non-backtracking engine is the reference because the default one overflows on some generated nested quantifiers.</remarks>
    private static bool MatchesRegex(string expression, string value) => CreateReference(expression).IsMatch(value);

    private static Regex CreateReference(string expression)
        => new($@"\A(?:{expression})\z", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.NonBacktracking);

    [Test]
    [Arguments("(?=lookahead)")]
    [Arguments("\\bword\\b")]
    [Arguments("(unclosed")]
    [Arguments("[unclosed")]
    [Arguments("(a)\\1")]
    [Arguments("a**")]
    [Arguments("a{3,1}")]
    [Arguments("a{2}{2}")]
    [Arguments("a{2}?{2}")]
    [Arguments("{2}")]
    [Arguments("(a|{2,})")]
    [Arguments("a{2147483648}")]
    [Arguments("a{1,2147483648}")]
    [Arguments("[a-z-[aeiou]]")]
    [Arguments("[a-[b]]")]
    [Arguments("[\\w-[b]]")]
    [Arguments("[[:alpha:]]")]
    [Arguments("\\_")]
    [Arguments("[\\_]")]
    [Arguments("[a-\\_]")]
    [Arguments("^start")]
    [Arguments("end$")]
    [Arguments("\\x41")]
    [Arguments("\\u0041")]
    [Arguments("\\p{L}")]
    [Arguments("\\cA")]
    [Arguments("\\0")]
    [Arguments("\\a")]
    [Arguments("\\e")]
    [Arguments("(?<n>a)")]
    [Arguments("(?i)a")]
    [Arguments("(?>a)")]
    [Arguments("(?<=a)b")]
    [Arguments("(a)\\<1>")]
    [Arguments("\\<1>")]
    [Arguments("\\'1'")]
    [Arguments("(a)\\'a'")]
    [Arguments("\\<a>")]
    public async Task Constructor_UnsupportedVariableExpression_RejectsTemplate(string expression)
    {
        await Assert.That(() => new SpdxLicenseTextMatcher("test", [new("Example", $"begin <<var;name=\"v\";original=\"\";match=\"{expression}\">> finish")]))
            .Throws<ArgumentException>();
    }

    private const string ApacheNotice = """
        Copyright (c) .NET Foundation and Contributors

        All rights reserved.

        Licensed under the Apache License, Version 2.0 (the "License"); you may not use
        this file except in compliance with the License. You may obtain a copy of the
        License at

            http://www.apache.org/licenses/LICENSE-2.0

        Unless required by applicable law or agreed to in writing, software distributed
        under the License is distributed on an "AS IS" BASIS, WITHOUT WARRANTIES OR
        CONDITIONS OF ANY KIND, either express or implied. See the License for the
        specific language governing permissions and limitations under the License.
        """;

    private static SpdxLicenseIndex CreateUrlIndex() => new(
        ["MIT", "Apache-2.0", "LGPL-2.1-only", "LGPL-2.1-or-later"],
        [],
        seeAlsoUrls:
        [
            "https://opensource.org/license/mit/",
            "https://www.apache.org/licenses/LICENSE-2.0",
            "https://opensource.org/licenses/LGPL-2.1",
            "https://opensource.org/licenses/LGPL-2.1",
        ],
        seeAlsoLicenseIds: ["MIT", "Apache-2.0", "LGPL-2.1-only", "LGPL-2.1-or-later"]);

    private static SpdxLicenseTextMatcher CreateUrlAwareMatcher()
        => new("test", [new("MIT", MitTemplate)], licenseIndex: CreateUrlIndex());

    [Test]
    public async Task Match_DeclaredLicenseUrlWithoutTemplateText_ResolvesLicenseFromUrl()
    {
        var matcher = CreateUrlAwareMatcher();

        var matched = matcher.TryMatch(Encoding.UTF8.GetBytes(ApacheNotice), out var licenseId);

        await Assert.That(matched).IsTrue();
        await Assert.That(licenseId).IsEqualTo("Apache-2.0");
    }

    [Test]
    public async Task Match_TemplateTextAndDeclaredUrlNamingAnotherLicense_ResolvesNothing()
    {
        var matcher = CreateUrlAwareMatcher();
        var mixed = $"""
            Unless otherwise noted, the source code here is covered by the following license:

            {ApacheNotice}

            -----------------------

            The imported code is covered by the following license:

            {CoreFxMit}
            """;

        await Assert.That(matcher.TryMatch(Encoding.UTF8.GetBytes(mixed), out _)).IsFalse();
    }

    [Test]
    public async Task Match_TemplateTextAndDeclaredUrlNamingTheSameLicense_ResolvesLicense()
    {
        var matcher = CreateUrlAwareMatcher();
        const string url = "See https://opensource.org/license/mit/ for the full text.";
        var corroborated = $"{url}\n\n{CoreFxMit}";

        await Assert.That(matcher.TryMatch(Encoding.UTF8.GetBytes(corroborated), out var licenseId, out var kind)).IsTrue();
        await Assert.That(licenseId).IsEqualTo("MIT");
        await Assert.That(kind).IsEqualTo(SpdxLicenseTextMatchKind.Template);
        // The template accepts nothing after its text, and the URL does not make up for that.
        await Assert.That(matcher.TryMatch(Encoding.UTF8.GetBytes($"{CoreFxMit}\n\n{url}"), out _)).IsFalse();
    }

    [Test]
    // The other license is not reproduced completely enough for its template, so only the URL names a license.
    [Arguments("the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the", false)]
    // Fifteen words of it are not a passage.
    [Arguments("the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of", true)]
    // Text of no license leaves the declaration alone.
    [Arguments("The names of the authors are listed in the file that is part of every source distribution of this product", true)]
    public async Task Match_DeclaredUrlAndPassageOfAnotherLicense_ResolvesNothing(string other, bool expected)
    {
        var matcher = CreateUrlAwareMatcher();

        await Assert.That(matcher.TryMatch(Encoding.UTF8.GetBytes(ApacheNotice + "\n\n" + other), out var after)).IsEqualTo(expected);
        await Assert.That(matcher.TryMatch(Encoding.UTF8.GetBytes(other + "\n\n" + ApacheNotice), out var before)).IsEqualTo(expected);
        await Assert.That(after).IsEqualTo(expected ? "Apache-2.0" : string.Empty);
        await Assert.That(before).IsEqualTo(after);
    }

    [Test]
    public async Task Match_DeclaredUrlAndPassageOfTheSameLicense_ResolvesThatLicense()
    {
        // The document stops before the end of the text, so the template does not match and the URL decides.
        var matcher = CreateUrlAwareMatcher();
        var text = "See https://opensource.org/license/mit/ for the full text.\n\n" + CoreFxMit[..(CoreFxMit.Length / 2)];

        await Assert.That(matcher.TryMatch(Encoding.UTF8.GetBytes(text), out var licenseId, out var kind)).IsTrue();
        await Assert.That(licenseId).IsEqualTo("MIT");
        await Assert.That(kind).IsEqualTo(SpdxLicenseTextMatchKind.DeclaredUrl);
    }

    [Test]
    [Arguments("Apache-2.0", "MIT")]
    [Arguments("Apache-2.0", "BSD-3-Clause")]
    [Arguments("Unlicense", "MIT")]
    [Arguments("Unlicense", "GPL-3.0-only")]
    public async Task Match_BundledTextNamingItsOwnUrlWithAnotherBundledText_ResolvesNothing(string firstLicenseId, string secondLicenseId)
    {
        // The first text contains the URL SPDX publishes for it, which is no statement that the second one does not apply.
        var templates = ReadBundledTemplates();
        var first = RenderTemplate(templates.Single(template => template.LicenseId == firstLicenseId).Template, keepOptional: true, static () => false);
        var second = RenderTemplate(templates.Single(template => template.LicenseId == secondLicenseId).Template, keepOptional: true, static () => false);
        var matcher = SpdxData.Load(null).Matcher;

        await Assert.That(matcher.TryMatch(Encoding.UTF8.GetBytes(first), out var alone)).IsTrue();
        await Assert.That(alone).IsEqualTo(firstLicenseId);
        await Assert.That(matcher.TryMatch(Encoding.UTF8.GetBytes(first + "\n\n" + second), out _)).IsFalse();
        await Assert.That(matcher.TryMatch(Encoding.UTF8.GetBytes(second + "\n\n" + first), out _)).IsFalse();
    }

    private const string CommonsClause = """
        "Commons Clause" License Condition v1.0

        The Software is provided to you by the Licensor under the License, as defined below, subject to the following condition.

        Without limiting other conditions in the License, the grant of rights under the License will not include, and the License does not grant to you, the right to Sell the Software.
        """;

    private static string ReadApacheText()
        => RenderTemplate(ReadBundledTemplates().Single(template => template.LicenseId == "Apache-2.0").Template, keepOptional: true, static () => false);

    [Test]
    [Arguments("\"{}\"")]
    [Arguments("'{}'")]
    [Arguments("\u201c{}\u201d")]
    [Arguments("`{}`")]
    [Arguments("\n\"{}\"\n")]
    public async Task Match_ApacheAppendixWithCurlyBrackets_ResolvesApacheFromTheTemplate(string brackets)
    {
        var text = ReadApacheText();
        var curly = text.Replace("\"[]\"", brackets, StringComparison.Ordinal);
        await Assert.That(curly).IsNotEqualTo(text);

        foreach (var written in (string[])[curly, curly.Replace("[yyyy] [name of copyright owner]", "{yyyy} {name of copyright owner}", StringComparison.Ordinal)])
        {
            await Assert.That(SpdxData.Load(null).Matcher.TryMatch(Encoding.UTF8.GetBytes(written), out var licenseId, out var kind)).IsTrue();
            await Assert.That(licenseId).IsEqualTo("Apache-2.0");
            await Assert.That(kind).IsEqualTo(SpdxLicenseTextMatchKind.Template);
            // The SPDX matching guidelines do not name this difference.
            await Assert.That(SpdxData.Load(null, strict: true).Matcher.TryMatch(Encoding.UTF8.GetBytes(written), out _)).IsFalse();
        }
    }

    [Test]
    [Arguments("()")]
    [Arguments("<>")]
    [Arguments("{]")]
    [Arguments("[}")]
    [Arguments("{ }")]
    [Arguments("{x}")]
    [Arguments("{}{}")]
    [Arguments("")]
    public async Task Match_ApacheAppendixWithOtherBrackets_DoesNotMatchTheTemplate(string brackets)
    {
        // This matcher reads no URL, so only a template can answer.
        var text = ReadApacheText().Replace("\"[]\"", $"\"{brackets}\"", StringComparison.Ordinal);

        await Assert.That(CreateBundledMatcher().TryMatch(Encoding.UTF8.GetBytes(text), out _)).IsFalse();
    }

    [Test]
    [Arguments("ECL-2.0")]
    [Arguments("ImageMagick")]
    [Arguments("SHL-0.5")]
    [Arguments("SHL-0.51")]
    public async Task Match_CurlyBracketsInTheAppendixOfAnotherLicense_DoNotMatchTheTemplate(string licenseId)
    {
        var text = RenderTemplate(ReadBundledTemplates().Single(template => template.LicenseId == licenseId).Template, keepOptional: true, static () => false);
        var curly = text.Replace("\"[]\"", "\"{}\"", StringComparison.Ordinal);
        var matcher = CreateBundledMatcher();

        await Assert.That(curly).IsNotEqualTo(text);
        await Assert.That(matcher.TryMatch(Encoding.UTF8.GetBytes(text), out _)).IsTrue();
        await Assert.That(matcher.TryMatch(Encoding.UTF8.GetBytes(curly), out _)).IsFalse();
    }

    private const string AppendixSentence = "To apply the Apache License to your work, attach the following boilerplate notice, with the fields enclosed by brackets \"[]\" replaced with your own identifying information.";

    [Test]
    [Arguments(AppendixSentence, true)]
    [Arguments("Terms. " + AppendixSentence + " More terms.", true)]
    [Arguments("the fields enclosed by brackets \"[]\" replaced with your own identifying information.", false)]
    [Arguments("To apply the Apache License to your work, use \"[]\" replaced with your own identifying information.", false)]
    [Arguments("To apply the Apache License to your work, attach the following boilerplate notice, with the fields enclosed by brackets \"[]\" removed.", false)]
    [Arguments("You may use an array \"[]\" here.", false)]
    public async Task Match_CurlyBracketsInATemplate_StandOnlyInTheApacheAppendixSentence(string template, bool expected)
        => await AssertToleratedAsync(template, template.Replace("[]", "{}", StringComparison.Ordinal), expected);

    [Test]
    public async Task Match_ApacheAppendixWithCurlyBracketsAndChangedTerms_DoesNotMatchTheTemplate()
    {
        var text = ReadApacheText().Replace("\"[]\"", "\"{}\"", StringComparison.Ordinal);
        // This matcher reads no URL, so only a template can answer.
        var matcher = CreateBundledMatcher();
        await Assert.That(matcher.TryMatch(Encoding.UTF8.GetBytes(text), out _)).IsTrue();
        (string Original, string Changed)[] changes =
        [
            ("perpetual, worldwide, non-exclusive, no-charge, royalty-free, irrevocable", "revocable, non-commercial, royalty-bearing"),
            ("no-charge, ", ""),
            ("royalty-free", "royalty-bearing"),
            ("4. Redistribution.", "4. Redistribution. Commercial use is prohibited."),
            ("You may reproduce and distribute", "You may not reproduce and distribute"),
            ("END OF TERMS AND CONDITIONS", "10. Commercial use is prohibited. END OF TERMS AND CONDITIONS"),
            ("identifying information.", "identifying information and a paid license."),
            ("limitations under the License.", "limitations under the License. Commercial use is prohibited."),
        ];
        var wrong = new List<string>();
        foreach (var (original, changed) in changes)
        {
            var altered = text.Replace(original, changed, StringComparison.Ordinal);
            if (altered == text) wrong.Add($"{original}: change did nothing");
            if (matcher.TryMatch(Encoding.UTF8.GetBytes(altered), out _)) wrong.Add($"{original}: resolved");
        }

        await Assert.That(string.Join('\n', wrong)).IsEqualTo("");
    }

    [Test]
    [Arguments("before")]
    [Arguments("between")]
    [Arguments("after")]
    public async Task Match_TextNamingItsOwnUrlWithTermsOfNoTemplate_ResolvesNothing(string place)
    {
        // No SPDX template states these terms, so the passage rule does not see them, and the text contains its own URL.
        var apache = ReadApacheText();
        var middle = apache.IndexOf("4. Redistribution", StringComparison.Ordinal);
        await Assert.That(middle).IsGreaterThan(0);
        var text = place switch
        {
            "before" => $"{CommonsClause}\n\n{apache}",
            "between" => $"{apache[..middle]}{CommonsClause}\n\n{apache[middle..]}",
            _ => $"{apache}\n\n{CommonsClause}",
        };

        await Assert.That(SpdxData.Load(null).Matcher.TryMatch(Encoding.UTF8.GetBytes(text), out _)).IsFalse();
        await Assert.That(SpdxData.Load(null, strict: true).Matcher.TryMatch(Encoding.UTF8.GetBytes(text), out _)).IsFalse();
    }

    [Test]
    [Arguments("", "Copyright 2016 Example, Inc.\n\n")]
    [Arguments("", "\n\nCommercial use is prohibited.")]
    [Arguments("no-charge, royalty-free", "non-commercial, royalty-bearing")]
    [Arguments("You may reproduce and distribute", "You may not reproduce and distribute")]
    // Changes of this kind stand in published files. They restrict nothing, and the text still is not the one the template states.
    [Arguments("accepting any such warranty or additional liability", "accepting any such warranty or additional support")]
    [Arguments("To apply the Apache License to your work, attach the following boilerplate notice, with the fields enclosed by brackets \"[]\" replaced with your own identifying information.", "")]
    public async Task Match_TextThatFailsItsTemplate_IsNotResolvedByTheUrlInside(string original, string changed)
    {
        var apache = ReadApacheText();
        var text = original.Length != 0 ? apache.Replace(original, changed, StringComparison.Ordinal)
            : changed.StartsWith('\n') ? apache + changed
            : changed + apache;
        await Assert.That(text).IsNotEqualTo(apache);

        foreach (var strict in (bool[])[false, true])
        {
            var matcher = SpdxData.Load(null, strict: strict).Matcher;
            await Assert.That(matcher.TryMatch(Encoding.UTF8.GetBytes(apache), out var licenseId, out var kind)).IsTrue();
            await Assert.That(licenseId).IsEqualTo("Apache-2.0");
            await Assert.That(kind).IsEqualTo(SpdxLicenseTextMatchKind.Template);
            await Assert.That(matcher.TryMatch(Encoding.UTF8.GetBytes(text), out _, out kind)).IsFalse();
            await Assert.That(kind).IsEqualTo(SpdxLicenseTextMatchKind.None);
        }
    }

    [Test]
    public async Task Match_EveryBundledTextWithAWordDropped_IsNotResolvedByItsUrl()
    {
        var spdx = SpdxData.Load(null);
        var urls = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < SpdxGeneratedLicenseData.SeeAlsoUrls.Length; i++)
        {
            if (spdx.Index.TryResolveLicenseUrl(SpdxGeneratedLicenseData.SeeAlsoUrls[i], out var licenseId)) urls.TryAdd(licenseId, SpdxGeneratedLicenseData.SeeAlsoUrls[i]);
        }

        var resolved = new System.Collections.Concurrent.ConcurrentBag<string>();
        var examined = 0;
        Parallel.ForEach(ReadBundledTemplates(), template =>
        {
            if (!urls.TryGetValue(template.LicenseId, out var url)) return;
            var words = RenderTemplate(template.Template, keepOptional: true, static () => false).Split(' ');
            var middle = words.Length / 2;
            var text = string.Join(' ', words[..middle]) + " " + string.Join(' ', words[(middle + 1)..]) + "\n\n" + url;
            Interlocked.Increment(ref examined);
            if (spdx.Matcher.TryMatch(Encoding.UTF8.GetBytes(text), out var licenseId, out var kind) && kind == SpdxLicenseTextMatchKind.DeclaredUrl) resolved.Add(template.LicenseId + " as " + licenseId);
        });

        await Assert.That(string.Join('\n', resolved.Order(StringComparer.Ordinal))).IsEqualTo("");
        await Assert.That(examined).IsGreaterThan(300);
    }

    [Test]
    // The Unlicense template has 196 different runs of 5 words, and a text of N words in its order holds N - 4 of them.
    [Arguments(101, true)]
    [Arguments(102, false)]
    public async Task Match_PartOfATextWithItsUrl_ResolvesOnlyBelowHalfOfTheText(int count, bool expected)
    {
        const string text = "In jurisdictions that recognize copyright laws, the author or authors of this software dedicate any and all copyright interest in the software to the public domain. We make this dedication for the benefit of the public at large and to the detriment of our heirs and successors. We intend this dedication to be an overt act of relinquishment in perpetuity of all present and future rights to this software under copyright law. THE SOFTWARE IS PROVIDED \"AS IS\", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY";
        var part = string.Join(' ', text.Split(' ')[..count]);
        var matcher = SpdxData.Load(null).Matcher;

        for (var words = 0; words < 12; words++)
        {
            // Words of no license before the text move where it starts, and a repeated text holds no more of it.
            var document = string.Concat(Enumerable.Repeat("Terms ", words)) + part + "\n\n" + part + "\n\nhttps://unlicense.org/";
            await Assert.That(matcher.TryMatch(Encoding.UTF8.GetBytes(document), out var licenseId)).IsEqualTo(expected);
            await Assert.That(licenseId).IsEqualTo(expected ? "Unlicense" : string.Empty);
        }
    }

    [Test]
    [Arguments(1)]
    [Arguments(10)]
    [Arguments(100)]
    public async Task Match_NoticeNamingAUrlWithOtherWords_ResolvesThatLicense(int repetitions)
    {
        // A notice does not reproduce the license, however often it is repeated, so the words around it are not measured against the license's text.
        var text = string.Join("\n\n", Enumerable.Repeat(ApacheNotice, repetitions)) + "\n\nThis product includes software that was written by the authors who are listed in the file that is part of every source distribution.";

        await Assert.That(SpdxData.Load(null).Matcher.TryMatch(Encoding.UTF8.GetBytes(text), out var licenseId)).IsTrue();
        await Assert.That(licenseId).IsEqualTo("Apache-2.0");
    }

    [Test]
    public async Task Match_TwoDeclaredUrlsNamingDifferentLicenses_ResolvesNothing()
    {
        var matcher = CreateUrlAwareMatcher();
        var listing = "This product is licensed under https://opensource.org/license/mit/ and https://www.apache.org/licenses/LICENSE-2.0 terms.";

        await Assert.That(matcher.TryMatch(Encoding.UTF8.GetBytes(listing), out _)).IsFalse();
    }

    [Test]
    public async Task Match_DeclaredUrlSpdxPublishesForSeveralLicenses_ResolvesNothing()
    {
        var matcher = CreateUrlAwareMatcher();
        var shared = "Licensed under the terms published at https://opensource.org/licenses/LGPL-2.1 only.";

        await Assert.That(matcher.TryMatch(Encoding.UTF8.GetBytes(shared), out _)).IsFalse();
    }

    [Test]
    [Arguments("HTTP://WWW.APACHE.ORG/licenses/LICENSE-2.0")]
    [Arguments("https://apache.org/licenses/LICENSE-2.0/")]
    [Arguments("(https://www.apache.org/licenses/LICENSE-2.0).")]
    [Arguments("<https://www.apache.org/licenses/LICENSE-2.0>,")]
    public async Task Match_DeclaredUrlSpelling_ResolvesTheSameLicense(string spelling)
    {
        var matcher = CreateUrlAwareMatcher();
        var text = $"This component is licensed under the license published at {spelling}";

        await Assert.That(matcher.TryMatch(Encoding.UTF8.GetBytes(text), out var licenseId)).IsTrue();
        await Assert.That(licenseId).IsEqualTo("Apache-2.0");
    }

    [Test]
    public async Task Match_UrlSpdxDoesNotPublish_ResolvesNothing()
    {
        var matcher = CreateUrlAwareMatcher();
        var text = "See https://example.com/legal/terms for the license that governs this product.";

        await Assert.That(matcher.TryMatch(Encoding.UTF8.GetBytes(text), out _)).IsFalse();
    }

    [Test]
    public async Task Match_WithoutLicenseIndex_IgnoresDeclaredUrl()
    {
        var matcher = new SpdxLicenseTextMatcher("test", [new("MIT", MitTemplate)]);

        await Assert.That(matcher.TryMatch(Encoding.UTF8.GetBytes(ApacheNotice), out _)).IsFalse();
    }

    [Test]
    public async Task Match_TemplateText_ReportsTemplateAsTheMatcher()
    {
        var matcher = CreateUrlAwareMatcher();

        await Assert.That(matcher.TryMatch(Encoding.UTF8.GetBytes(CoreFxMit), out _, out var kind)).IsTrue();
        await Assert.That(kind).IsEqualTo(SpdxLicenseTextMatchKind.Template);
        await Assert.That(kind.ToMatcherId()).IsEqualTo("spdx-template");
    }

    [Test]
    public async Task Match_DeclaredLicenseUrlOnly_ReportsTheUrlAsTheMatcher()
    {
        var matcher = CreateUrlAwareMatcher();

        await Assert.That(matcher.TryMatch(Encoding.UTF8.GetBytes(ApacheNotice), out _, out var kind)).IsTrue();
        await Assert.That(kind).IsEqualTo(SpdxLicenseTextMatchKind.DeclaredUrl);
        await Assert.That(kind.ToMatcherId()).IsEqualTo("spdx-license-url");
    }

    [Test]
    public async Task Match_ResolvingNothing_ReportsNoMatcher()
    {
        var matcher = CreateUrlAwareMatcher();

        await Assert.That(matcher.TryMatch("nothing here"u8, out _, out var kind)).IsFalse();
        await Assert.That(kind).IsEqualTo(SpdxLicenseTextMatchKind.None);
    }

    private static byte[] AppendDecompressedByte(byte[] corpus)
        => RewriteDecompressed(corpus, static value => value[^1] = 0xff, appendByte: true);

    private static byte[] RewriteDecompressed(byte[] corpus, Action<byte[]> rewrite, bool appendByte = false)
    {
        using var input = new MemoryStream(corpus, writable: false);
        using var decompressed = new MemoryStream();
        using (var brotli = new BrotliStream(input, CompressionMode.Decompress, leaveOpen: true)) brotli.CopyTo(decompressed);
        var bytes = decompressed.ToArray();
        if (appendByte) Array.Resize(ref bytes, bytes.Length + 1);
        rewrite(bytes);

        using var output = new MemoryStream();
        using (var brotli = new BrotliStream(output, CompressionLevel.SmallestSize, leaveOpen: true)) brotli.Write(bytes);
        return output.ToArray();
    }

    private sealed class NonSeekableReadStream(byte[] bytes) : Stream
    {
        private readonly MemoryStream inner = new(bytes, writable: false);

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override int Read(Span<byte> buffer) => inner.Read(buffer);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }
}

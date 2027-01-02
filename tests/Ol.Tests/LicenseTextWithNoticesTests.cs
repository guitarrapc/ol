using System.Diagnostics;
using System.Text;
using Ol.Core.Spdx;

namespace Ol.Tests;

/// <summary>Covers a document that holds the whole Apache-2.0 text and has something else in front of it or after it.</summary>
/// <remarks>
/// The template accepts neither, and the URL inside the text does not say what was added. Notices add no terms, so the
/// document still resolves. These tests name the texts that leave it unresolved. <see cref="CopyrightNoticeGrammarTests"/> covers the lines read as notices.
/// </remarks>
public sealed class LicenseTextWithNoticesTests
{
    private const string End = "END OF TERMS AND CONDITIONS";

    private const string License = """
        Licensed under the Apache License, Version 2.0 (the "License");
        you may not use this file except in compliance with the License.
        You may obtain a copy of the License at

            https://www.apache.org/licenses/LICENSE-2.0

        Unless required by applicable law or agreed to in writing, software
        distributed under the License is distributed on an "AS IS" BASIS,
        WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
        See the License for the specific language governing permissions and
        limitations under the License.
        """;

    private static readonly string Apache = SpdxLicenseTextMatcherTests.RenderTemplate(
        SpdxLicenseTextMatcherTests.ReadBundledTemplates().Single(template => template.LicenseId == "Apache-2.0").Template, keepOptional: true, static () => false);

    private static readonly string Terms = Apache[..(Apache.IndexOf(End, StringComparison.Ordinal) + End.Length)];

    private static readonly SpdxLicenseTextMatcher Matcher = SpdxData.Load(null).Matcher;

    [Test]
    [Arguments("Copyright 2013-2017 Docker, Inc.")]
    [Arguments("Copyright The containerd Authors")]
    [Arguments("Copyright 2021 The fast_float authors")]
    [Arguments("Copyright 2018- The Hugging Face team. All rights reserved.")]
    [Arguments("Copyright 2019, 2020 OCI Contributors\nCopyright 2016 Docker, Inc.")]
    [Arguments("Copyright (c) 2017-present PyO3 Project and Contributors.")]
    [Arguments("© 2024 Example Inc. and its affiliates")]
    public async Task Identify_NoticesAroundTheWholeText_ResolveTheLicense(string notice)
    {
        string[] documents =
        [
            $"{notice}\n\n{Apache}", $"{Apache}\n\n{notice}", $"{Terms}\n\n{notice}\n\n{License}", $"{notice}\n\n{License}\n\n{Apache}", $"{Terms}\n\n{notice}\n\n{License.ReplaceLineEndings(" ")}", $"{notice}\n\n{Terms.Replace("http://", "https://", StringComparison.Ordinal)}\n\n{License}",
        ];
        foreach (var document in documents)
        {
            await Assert.That(Identify(document)).IsEqualTo("Apache-2.0 Template 0").Because(document[..40]);
        }
    }

    [Test]
    public async Task Identify_WholeTextWithPartOfTheAppendix_ResolvesTheLicense()
    {
        var appendix = Apache.IndexOf("To apply the Apache License", StringComparison.Ordinal);
        var document = Apache.Remove(appendix, Apache.IndexOf("(Don't include", StringComparison.Ordinal) - appendix);

        await Assert.That(Identify(document)).IsEqualTo("Apache-2.0 Template 0");
    }

    [Test]
    [Arguments("Commercial use is prohibited.")]
    [Arguments("You may not use this file.")]
    [Arguments("You may not use this file except in compliance with the License and a paid agreement.")]
    [Arguments("Copyright 2024 Example, non-commercial use only")]
    [Arguments("Copyright 2024 Example. Commercial use is prohibited.")]
    [Arguments("Copyright (c) Commercial use is prohibited")]
    [Arguments("Copyright 2024 commercial use prohibited")]
    [Arguments("All rights reserved for commercial use")]
    [Arguments("This software is not released under the Apache License")]
    [Arguments("arrow-array/src/delta.rs: MIT")]
    [Arguments("商用利用は禁止です。")]
    [Arguments("Copyright 2024 Example。商用利用は禁止です")]
    [Arguments("Additional terms: https://example.com/terms")]
    [Arguments("https://example.com/terms")]
    [Arguments("Licensed under the Apache License, Version 2.0 (the \"License\");\nyou may not use this file.")]
    [Arguments("Licensed under the Apache License, Version 2.0 (the \"License\");\nyou may not use this file except in compliance with the License. Commercial use is prohibited.")]
    [Arguments("Unless required by applicable law or agreed to in writing, software\ndistributed under the License is distributed on an \"AS IS\" BASIS.")]
    [Arguments("This software is licensed under the Expat License.")]
    [Arguments("This is a modified version of the license")]
    [Arguments("Copyright 2024 Example, MIT License")]
    [Arguments("(c) No Commercial Use")]
    [Arguments("© COMMERCIAL USE PROHIBITED")]
    [Arguments("Copyright (c) No Commercial Use")]
    [Arguments("Copyright 2024 Example. COMMERCIAL USE PROHIBITED")]
    [Arguments("Copyright 2024 Example. All rights reserved. No Commercial Use")]
    [Arguments("Copyright 2024 Example: No Commercial Use")]
    [Arguments("Copyright 2024 Example COMMERCIAL USE PROHIBITED")]
    [Arguments("(c) pay authors")]
    [Arguments("(c) compensate contributors")]
    [Arguments("Copyright 2024 Example - pay authors")]
    [Arguments("Copyright 2024 Example Inc. pay contributors")]
    [Arguments("Copyright 2024 Example Inc. No Commercial Use.")]
    [Arguments("Copyright. 2024 No Commercial Use.")]
    [Arguments("Licensed under the Apache License, Version 2.0 (the \"License\");\nyou may not use this file!\nExcept in compliance with the License?")]
    [Arguments("Licensed under the Apache License, Version 2.0 (the \"License\");\nyou may not use this file. Except in compliance with the License.")]
    [Arguments("Copyright 2024 Example\n✗✗✗")]
    public async Task Identify_TermsAroundTheWholeText_ResolveNothing(string terms)
    {
        string[] documents =
        [
            $"{terms}\n\n{Apache}", $"{Apache}\n\n{terms}", $"{Apache} {terms}", $"{Terms}\n\n{terms}\n\n{License}", $"{Terms}\n\nCopyright 2024 Example\n\n{License}\n{terms}",
            $"{Terms}\n\n{License} {terms} {License}", $"{Terms}\n\n{terms} {License}",
        ];
        foreach (var document in documents)
        {
            await Assert.That(Identify(document)).IsEqualTo("Apache-2.0 FailedText ").Because(document[..40]);
        }
    }

    [Test]
    public async Task Identify_NoticeCutAfterAnyWord_ResolvesOnlyAtTheEndOfASentenceOrParagraph()
    {
        var ends = new HashSet<int>();
        var end = 0;
        foreach (var last in new[] { "with the License.", "License at", "LICENSE-2.0", "implied.", "under the License." })
        {
            end = License.IndexOf(last, end, StringComparison.Ordinal) + last.Length;
            ends.Add(end);
        }

        await Assert.That(ends.Max()).IsEqualTo(License.Length);
        for (var length = 1; length <= License.Length; length++)
        {
            if (length != License.Length && !char.IsWhiteSpace(License[length])) continue;
            if (char.IsWhiteSpace(License[length - 1])) continue;
            // The whole notice in front lets the document name its license by URL wherever the second one is cut.
            var identified = Identify($"{License}\n\n{Terms}\n\n{License[..length]}");
            await Assert.That(identified).IsEqualTo(ends.Contains(length) ? "Apache-2.0 Template 0" : "Apache-2.0 FailedText ").Because(License[..length]);
        }
    }

    [Test]
    [Arguments(". ")]
    [Arguments("! ")]
    [Arguments("?\n")]
    [Arguments(": ")]
    [Arguments(" not ")]
    public async Task Identify_NoticeWithAMarkOrWordInsertedAnywhere_ResolvesNothing(string inserted)
    {
        var examined = 0;
        for (var index = 1; index < License.Length; index++)
        {
            // Between two words on one line, where the notice itself has no mark.
            if (License[index] != ' ' || !char.IsAsciiLetter(License[index - 1]) || !char.IsAsciiLetter(License[index + 1])) continue;
            examined++;
            await Assert.That(Identify($"{Terms}\n\n{License[..index]}{inserted}{License[(index + 1)..]}\n\n{License}")).IsEqualTo("Apache-2.0 FailedText ").Because(License[..index]);
        }

        await Assert.That(examined).IsGreaterThan(40);
    }

    [Test]
    public async Task Identify_ManyNotices_DoNotDependOnTheirNumberOrSide()
    {
        var notices = string.Concat(Enumerable.Repeat($"Copyright 2013-2017 Docker, Inc.\n----\n{License}\n\n", 20));

        await Assert.That(Identify(notices + Terms)).IsEqualTo("Apache-2.0 Template 0");
        await Assert.That(Identify($"{Terms}\n\n{notices}")).IsEqualTo("Apache-2.0 Template 0");
        await Assert.That(Identify($"{notices}{Terms}\n\n{notices}")).IsEqualTo("Apache-2.0 Template 0");
        await Assert.That(Identify($"{notices}No Commercial Use\n{notices}{Terms}")).IsEqualTo("Apache-2.0 FailedText ");
    }

    [Test]
    public async Task Identify_EveryPairOfNotices_ResolvesInEitherOrderAndOnEitherSide()
    {
        string[] notices = [.. CopyrightNoticeGrammarTests.Notices, License];
        var failed = new System.Collections.Concurrent.ConcurrentBag<string>();
        Parallel.ForEach(notices, first =>
        {
            foreach (var second in notices)
            {
                if (Identify($"{first}\n{second}\n\n{Apache}") != "Apache-2.0 Template 0") failed.Add($"before: {first} + {second}");
                if (Identify($"{Apache}\n\n{first}\n{second}") != "Apache-2.0 Template 0") failed.Add($"after: {first} + {second}");
            }
        });

        await Assert.That(string.Join('\n', failed.Take(10))).IsEqualTo("");
    }

    [Test]
    [Arguments("✗\nCopyright 2024 Example\n\n{0}")]
    [Arguments("Copyright 2024 Example ✗\n\n{0}")]
    [Arguments("Copyright 2024 Example\n✗\n{0}")]
    [Arguments("Copyright 2024 Example\n✗ {0}")]
    [Arguments("{0} ✗\nCopyright 2024 Example")]
    [Arguments("{0}\n✗\nCopyright 2024 Example")]
    [Arguments("{0}\n✗ Copyright 2024 Example")]
    [Arguments("{0}\nCopyright 2024 Example ✗")]
    [Arguments("{0}\nCopyright 2024 Example\n✗")]
    public async Task Identify_UnknownMarkAtABoundary_IsNotPassedOver(string document)
    {
        await Assert.That(Identify(string.Format(null, document.Replace(" ✗", "", StringComparison.Ordinal).Replace("✗ ", "", StringComparison.Ordinal).Replace("✗", "", StringComparison.Ordinal), Apache))).IsEqualTo("Apache-2.0 Template 0");
        await Assert.That(Identify(string.Format(null, document, Apache))).IsEqualTo("Apache-2.0 FailedText ");
    }

    /// <summary>Combines each way to write a comment with each place of a notice, inside and outside the comment.</summary>
    [Test]
    [Arguments("Apache-2.0")]
    [Arguments("Unlicense")]
    public async Task Identify_NoticesAndCommentMarks_ResolveInEveryCombination(string licenseId)
    {
        const string Notice = "Copyright 2024 Example";
        const string Terms = "Commercial use is prohibited.";
        var body = licenseId == "Apache-2.0" ? Apache : SpdxLicenseTextMatcherTests.RenderTemplate(
            SpdxLicenseTextMatcherTests.ReadBundledTemplates().Single(template => template.LicenseId == licenseId).Template, keepOptional: true, static () => false);
        (string Open, string Line, string Close)[] comments = [("", "", ""), ("/*", " * ", " */"), ("/**", " * ", " **/"), ("/*****", " * ", " *****/"), ("", "// ", ""), ("", "# ", ""), ("", "; ", ""), ("", "-- ", ""), ("", "* ", "")];
        var failed = new List<string>();
        foreach (var comment in comments)
        {
            Check("nothing", Comment(body));
            Check("inside, before", Comment($"{Notice}\n\n{body}"));
            Check("inside, after", Comment($"{body}\n\n{Notice}"));
            Check("inside, both", Comment($"{Notice}\n\n{body}\n\n{Notice}"));
            Check("outside, before", $"{Notice}\n\n{Comment(body)}");
            Check("outside, after", $"{Comment(body)}\n\n{Notice}");
            Check("outside, both", $"{Notice}\n\n{Comment(body)}\n\n{Notice}");
            Check("own comment, before", $"{Comment(Notice)}\n\n{body}");
            Check("own comment, after", $"{body}\n\n{Comment(Notice)}");
            Check("two comments, before", $"{Comment(Notice)}\n\n{Comment(body)}");
            Check("two comments, after", $"{Comment(body)}\n\n{Comment(Notice)}");
            Check("inside before, outside after", $"{Comment($"{Notice}\n\n{body}")}\n\n{Notice}");
            Check("outside before, inside after", $"{Notice}\n\n{Comment($"{body}\n\n{Notice}")}");

            void Check(string place, string document)
            {
                if (Identify(document) != $"{licenseId} Template 0") failed.Add($"{comment} {place}: {Identify(document)}");
                var changed = document.Replace(Notice, Terms, StringComparison.Ordinal);
                if (changed != document && Identify(changed).Contains("Template", StringComparison.Ordinal)) failed.Add($"{comment} {place}, with terms: {Identify(changed)}");
            }

            string Comment(string value)
            {
                var lines = string.Join('\n', value.ReplaceLineEndings("\n").Split('\n').Select(line => (comment.Line + line).TrimEnd()));
                return $"{comment.Open}\n{lines}\n{comment.Close}".Trim('\n');
            }
        }

        await Assert.That(string.Join('\n', failed)).IsEqualTo("");
    }

    [Test]
    public async Task Identify_NoticeInsideTheText_ResolvesNothing()
    {
        var middle = Terms.IndexOf("4. Redistribution", StringComparison.Ordinal);

        await Assert.That(Identify($"{Terms[..middle]}\nCopyright 2024 Example\n\n{Terms[middle..]}\n\n{License}")).IsEqualTo("Apache-2.0 FailedText ");
    }

    [Test]
    public async Task Identify_ChangedTextWithNotices_ResolvesNothing()
    {
        var notices = $"\n\nCopyright 2024 Example\n\n{License}";
        await Assert.That(Identify(Terms + notices)).IsEqualTo("Apache-2.0 Template 0");
        foreach (var (original, changed) in new[] { ("no-charge, ", ""), ("You may reproduce", "You may not reproduce"), ("4. Redistribution.", "4. Redistribution. Commercial use is prohibited."), ("royalty-free", "royalty-bearing") })
        {
            var text = Terms.Replace(original, changed, StringComparison.Ordinal);
            await Assert.That(text).IsNotEqualTo(Terms);
            await Assert.That(Identify(text + notices)).IsEqualTo("Apache-2.0 FailedText ").Because(changed);
        }

        // A section that is missing leaves only words of the license.
        var start = Terms.IndexOf("3. Grant of Patent License.", StringComparison.Ordinal);
        await Assert.That(Identify(Terms.Remove(start, Terms.IndexOf("4. Redistribution.", StringComparison.Ordinal) - start) + notices)).IsEqualTo("Apache-2.0 FailedText ");
    }

    [Test]
    public async Task Identify_NoticesAroundTheWholeText_ResolveNothingInStrictMatching()
    {
        SpdxData.Load(null, strict: true).Matcher.TryIdentify(Encoding.UTF8.GetBytes($"{Terms}\n\nCopyright 2013-2017 Docker, Inc.\n\n{License}"), out var id, out var kind);

        await Assert.That($"{id} {kind}").IsEqualTo("Apache-2.0 FailedText");
    }

    [Test]
    [Arguments("a_")]
    [Arguments("Copyright 2024 Example. ")]
    [Arguments("Copyright 2024 Example\n")]
    [Arguments("See the License for the specific language governing permissions and limitations under the License.\n")]
    [Arguments("You may not use this file except in compliance with the License. ")]
    public async Task Identify_LongDocument_IsReadInLinearTime(string repeated)
    {
        var watch = Stopwatch.StartNew();
        Identify($"{Terms}\n\nCopyright 2024 {string.Concat(Enumerable.Repeat(repeated, 800_000 / repeated.Length))}");

        await Assert.That(watch.Elapsed).IsLessThan(TimeSpan.FromSeconds(10));
    }

    [Test]
    [Arguments("")]
    [Arguments("Copyright 2024 Example\n\n")]
    public async Task Identify_NoticesAroundASharedText_KeepEveryLicense(string notice)
    {
        var text = string.Join(' ', Enumerable.Range(0, 40).Select(static number => $"word{number}")) + " https://example.com/a";
        var index = new SpdxLicenseIndex(["A", "B"], [], [], ["First", "Second"], ["https://example.com/a"], ["A"]);
        var matcher = new SpdxLicenseTextMatcher("test", [new SpdxLicenseTextTemplate("A", text), new SpdxLicenseTextTemplate("B", text)], licenseIndex: index);

        await Assert.That(matcher.TryIdentify(Encoding.UTF8.GetBytes(notice + text), out var ids, out var kind)).IsTrue();
        await Assert.That($"{ids} {kind}").IsEqualTo("A; B SharedTemplate");
    }

    private static string Identify(string document)
    {
        var found = Matcher.TryIdentify(Encoding.UTF8.GetBytes(document), out var id, out var kind, out var unexplained);
        return found ? $"{id} {kind} {unexplained?.WordCount}" : "nothing";
    }
}

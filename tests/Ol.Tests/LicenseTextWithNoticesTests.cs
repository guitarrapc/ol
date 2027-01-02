using System.Diagnostics;
using System.Text;
using Ol.Core.Spdx;

namespace Ol.Tests;

/// <summary>Covers a document that holds the whole Apache-2.0 text and has something else in front of it or after it.</summary>
/// <remarks>
/// The template accepts neither, and the URL inside the text does not say what was added. Notices add no terms, so the
/// document still resolves. Anything that can be a term leaves it unresolved.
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
    [Arguments("Copyright (c) 2017-present PyO3 Project and Contributors. https://github.com/PyO3")]
    [Arguments("Apache License 2.0")]
    public async Task Identify_NoticesAroundTheWholeText_ResolveTheLicense(string notice)
    {
        string[] documents =
        [
            $"{notice}\n\n{Apache}", $"{Apache}\n\n{notice}", $"{Terms}\n\n{notice}\n\n{License}", $"{notice}\n\n{License}\n\n{Apache}", $"{notice}\n\n{Terms.Replace("http://", "https://", StringComparison.Ordinal)}\n\n{License}",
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
    [Arguments("You may not use this file except in compliance with the License. ")]
    public async Task Identify_LongDocument_IsReadInLinearTime(string repeated)
    {
        var watch = Stopwatch.StartNew();
        Identify($"{Terms}\n\nCopyright 2024 {string.Concat(Enumerable.Repeat(repeated, 800_000 / repeated.Length))}");

        await Assert.That(watch.Elapsed).IsLessThan(TimeSpan.FromSeconds(10));
    }

    private static string Identify(string document)
    {
        var found = Matcher.TryIdentify(Encoding.UTF8.GetBytes(document), out var id, out var kind, out var unexplained);
        return found ? $"{id} {kind} {unexplained?.WordCount}" : "nothing";
    }
}

using System.Buffers;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ol.Core;
using Ol.Core.Licensing;
using Ol.Core.PackageManagers;
using Ol.Core.Reporting;
using Ol.Core.Spdx;

namespace Ol.Tests;

/// <summary>Covers the text of an identified license document that neither the license nor a stated rule explains.</summary>
/// <remarks>
/// The MIT template accepts any text before the license, so a document that prohibits commercial use there resolves
/// MIT. Ol cannot tell such a sentence from a harmless one. It records that the sentence is there and shows it,
/// and the license, the status and the result of a policy stay as they are.
/// </remarks>
public sealed class UnexplainedLicenseTextTests
{
    private const string Heading = "License documents with unexplained text";
    private const string Restriction = "Commercial use is prohibited.";
    private const string Notice = "Copyright (c) 2024 Jane Doe";

    private const string Grant = """
        Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:

        The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.

        THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
        """;

    private static readonly SpdxData Spdx = SpdxData.Load(null);

    [Test]
    // Where a template accepts any text, a sentence is found before the notice, after it and in the same line.
    [Arguments($"{Restriction}\n\nMIT License\n\n{Notice}", 4, 1, Restriction)]
    [Arguments($"MIT License\n\n{Notice}\n\n{Restriction}", 4, 5, Restriction)]
    [Arguments($"MIT License\n\n{Notice}. {Restriction}", 9, 3, $"{Notice}. {Restriction}")]
    [Arguments($"MIT License\r\n\r\n{Notice}\r\n\r\n{Restriction}", 4, 5, Restriction)]
    // A remark that only looks like a title or a notice.
    [Arguments("This software is not released under the MIT License", 9, 1, "This software is not released under the MIT License")]
    [Arguments("Example Library\n\nMIT License", 2, 1, "Example Library")]
    [Arguments($"Except for the logo, {Notice}", 9, 1, $"Except for the logo, {Notice}")]
    // A line ends the same way in every document, and a sentence can end without a space or before another kind of space.
    [Arguments($"MIT License\r\r{Notice}\r\r{Restriction}", 4, 5, Restriction)]
    [Arguments($"MIT License\r\n\r{Notice}\u2028{Restriction}", 4, 4, Restriction)]
    [Arguments($"{Notice}.\u00a0{Restriction}", 9, 1, $"{Notice}. {Restriction}")]
    [Arguments($"{Notice}.\u3000{Restriction}", 9, 1, $"{Notice}. {Restriction}")]
    [Arguments($"{Notice}。商用利用は禁止です。", 6, 1, $"{Notice}。商用利用は禁止です。")]
    [Arguments("Copyright 2024 https://example.com。商用利用は禁止です。", 6, 1, "Copyright 2024 https://example.com。商用利用は禁止です。")]
    [Arguments("Copyright 2024 李。商用利用は禁止です！", 4, 1, "Copyright 2024 李。商用利用は禁止です！")]
    [Arguments("Copyright 2024 Example Inc. 商用利用は禁止です", 5, 1, "Copyright 2024 Example Inc. 商用利用は禁止です")]
    // Neither a sentence about copyright nor the third item of a list is a notice.
    [Arguments("Copyright notices must be shown in every advertisement", 8, 1, "Copyright notices must be shown in every advertisement")]
    [Arguments("(c) Commercial use is prohibited", 5, 1, "(c) Commercial use is prohibited")]
    // The first place is shown, and every word is counted.
    [Arguments($"Example Library\n\n{Notice}\n\n{Restriction}", 6, 1, "Example Library")]
    public async Task TryIdentify_TextThatNoRuleExplains_IsMeasured(string head, int words, int line, string text)
    {
        await Assert.That(Identify($"{head}\n\n{Grant}")).IsEqualTo(new UnexplainedLicenseText(words, line, text));
    }

    [Test]
    [Arguments("")]
    [Arguments($"MIT License\n\n{Notice}")]
    [Arguments($"The MIT License (MIT)\n=====================\n\n{Notice}")]
    [Arguments($"Released under the terms of the MIT license.\nhttps://opensource.org/licenses/MIT\n\n{Notice}")]
    [Arguments($"{Notice} <jane@example.com> (https://example.com/?a=b)")]
    [Arguments("Copyright (c) 2015-2024 Example, Inc. and its affiliates. All rights reserved.")]
    [Arguments("Copyright (c) 2015 J. R. Doe, Example Inc., Example GmbH & Co. KG")]
    [Arguments("Copyright 2024 J. Doe and contributors. Copyright (c) 2020 John Doe. Portions Copyright 2019 X. All rights reserved. MIT License.\nCopyright 2024 J. van Doe\nCopyright 2024 Jane D. Doe, J. Doe <j@example.com>\nCopyright 2024 Yahoo! Inc. or its affiliates\nCopyright 2024 Example, Inc. dba Sentry\nCopyright 2024 Example, Inc. (aka Expo)\nCopyright 2024 Example Corp. <foo@example.com> (https://example.com) and contributors\nCopyright 2024 Example, z. s. p. o. and Institute of Science\nCopyright 2024 Example Inc. and the Example contributors\nCopyright Yahoo! Inc 2024\n(c) Example Corp 2024\nCopyright jane doe 2024\n(c) octocat 2024\n© alice 2024\nCopyright 2024 jane doe\nCopyright 37signals\nCopyright by the Example authors\nCopyright Example.com, Inc.\nCopyright Example Foundation and other contributors, <www.example.org>\nCopyright Contributors to the Example project\nCopyright jQuery Foundation\nCopyright 山田太郎")]
    [Arguments("Copyright Jane Doe All rights reserved.")]
    [Arguments("© Jane Doe, all rights reserved.")]
    [Arguments("Copyright Jane Doe, 2024 All rights reserved.")]
    [Arguments("(c) Jane Doe, 2024 All rights reserved.")]
    [Arguments("Copyright all rights reserved")]
    [Arguments("Copyright The Example Authors\nCopyright by Jane Doe\nCopyright 2020 jane doe\n(c) 2024 Jane Doe\n© Jane Doe\n© Microsoft\n©Microsoft\nCopyright © Microsoft")]
    [Arguments($"{Notice}\nCopyright © 2020 John Doe\nPortions Copyright 2019 Example Ltd.\nAll rights reserved.")]
    public async Task TryIdentify_TitleNoticeAndAddress_AreExplained(string head)
    {
        await Assert.That(Identify($"{head}\n\n{Grant}")).IsEqualTo(UnexplainedLicenseText.None);
    }

    [Test]
    [Arguments("Neither the name of Example Research Institute nor the names of its", 0)]
    // More words than a name has, or a second sentence, are not read as one.
    [Arguments("Neither the name of Example, whose products and services nobody may use, sell or offer for any commercial purpose, nor the names of its", 15)]
    public async Task TryIdentify_WordsInsideTheLicenseText_AreExplainedOnlyAsAName(string clause, int words)
    {
        var template = SpdxLicenseTextMatcherTests.ReadBundledTemplates().Single(template => template.LicenseId == "BSD-3-Clause").Template;
        var text = SpdxLicenseTextMatcherTests.RenderTemplate(template, keepOptional: true, static () => false);
        const string Original = "Neither the name of the copyright holder nor the names of its";
        await Assert.That(text).Contains(Original);

        await Assert.That(Identify(text.Replace(Original, clause))!.Value.WordCount).IsEqualTo(words);
    }

    [Test]
    // The excerpt is shown in a terminal and in a table, so it is one line without control or format characters.
    [Arguments("Do\u001b[31m not\t\t use\u202e  this", "Do [31m not use this")]
    [Arguments("é 0123456789 0123456789 0123456789 0123456789 0123456789 0123456789 0123456789 é 😀 tail", "é 0123456789 0123456789 0123456789 0123456789 0123456789 0123456789 0123456789 é...")]
    public async Task TryIdentify_Excerpt_IsOneShortPrintableLine(string head, string text)
    {
        await Assert.That(Identify($"{head}\n\n{Grant}")!.Value.Text).IsEqualTo(text);
    }

    [Test]
    public async Task TryIdentify_ReferenceAlone_MeasuresTheWholeNotice()
    {
        await Assert.That(Identify("Licensed under the Apache License, Version 2.0\nhttp://www.apache.org/licenses/LICENSE-2.0")).IsEqualTo(UnexplainedLicenseText.None);
        await Assert.That(Identify($"{Restriction}\nhttp://www.apache.org/licenses/LICENSE-2.0")).IsEqualTo(new UnexplainedLicenseText(4, 1, Restriction));
    }

    [Test]
    public async Task TryIdentify_AddressOfAlmostTheLargestDocument_IsReadOnce()
    {
        var address = "https://example.com/" + string.Concat(Enumerable.Repeat("a-", 500_000));

        await Assert.That(Identify($"http://www.apache.org/licenses/LICENSE-2.0\n{address}\n{Restriction}")).IsEqualTo(new UnexplainedLicenseText(4, 3, Restriction));
    }

    /// <summary>A sentence that is found on its own is also found after a notice, whatever the notice ends with.</summary>
    [Test]
    [Arguments(Restriction, 4)]
    [Arguments("commercial use is prohibited", 4)]
    [Arguments("Copyright notices must be shown in every advertisement", 8)]
    [Arguments("(c) Commercial use is prohibited", 5)]
    [Arguments("All rights reserved for commercial use", 6)]
    [Arguments("https://example.com/terms forbids commercial use", 7)]
    [Arguments("商用利用は禁止です", 1)]
    [Arguments("A commercial use is prohibited", 5)]
    [Arguments("Copying and distribution are prohibited", 5)]
    [Arguments("La licence interdit toute utilisation commerciale", 6)]
    [Arguments("10 users may use this", 5)]
    [Arguments("Co-branding is prohibited", 4)]
    [Arguments("Al distribuir este software debe pagar", 6)]
    [Arguments("Non-commercial use only", 4)]
    [Arguments("Non-Commercial use only", 4)]
    [Arguments("LLC, LLP and corporate users must pay", 7)]
    [Arguments("LLC and other businesses must pay", 6)]
    [Arguments("And its users must pay", 5)]
    [Arguments("Copyright notices must be displayed for 30 days", 8)]
    [Arguments("(c) Commercial use is prohibited after 30 days", 8)]
    [Arguments("(c) Commercial use is prohibited until 2030", 7)]
    [Arguments("Copyright: 30 days notice is required before redistribution", 8)]
    [Arguments("Copyright 2100", 2)]
    [Arguments("(c) Commercial and private use is prohibited until 2030", 9)]
    [Arguments("(c) Commercial Use is prohibited until 2030", 7)]
    [Arguments("(c) Use of this software is prohibited until 2030", 9)]
    [Arguments("(c) Commercial\u00a0use is prohibited until 2030", 7)]
    [Arguments("(c) Commercial\u3000use is prohibited until 2030", 7)]
    [Arguments("(c) Use after 2030 is prohibited", 6)]
    [Arguments("© Commercial use is prohibited", 4)]
    [Arguments("Copyright Commercial use is prohibited", 5)]
    [Arguments("Copyright Jane Doe, all rights reserved. Commercial use is prohibited", 10)]
    [Arguments("© Commercial use is prohibited, all rights reserved", 7)]
    [Arguments("St. Louis offices must pay", 5)]
    [Arguments("LLC members must pay", 4)]
    public async Task TryIdentify_SentenceAfterANotice_IsMeasuredLikeTheSentenceAlone(string sentence, int words)
    {
        string[] notices =
        [
            Notice, $"{Notice} ©", $"{Notice} (c)", "Copyright 2024 X", "Copyright 2024 J. R. Doe", "Copyright 2024 李", "Copyright 2024 Example Inc", "Copyright 2024 Example Co",
            "© Microsoft", "(c) 2024", $"{Notice} <jane@example.com>", $"{Notice} https://example.com", $"{Notice}. All rights reserved", $"{Notice}. Copyright 2020 John Doe", "All rights reserved", "MIT License",
        ];
        string[] ends = ["\n", "\r", "\r\n", "\u2028", ".\n", ". ", ".  ", ".\t", ".\u00a0", ".\u3000", "! ", "? ", ".) ", ".\" ", "。", "！", "？"];
        await Assert.That(Identify($"{sentence}\n\n{Grant}")!.Value.WordCount).IsEqualTo(words);
        var failures = new List<string>();
        foreach (var notice in notices)
        {
            foreach (var end in ends)
            {
                if (Identify($"{notice}{end}{sentence}\n\n{Grant}")!.Value.WordCount < words) failures.Add(notice + end + sentence);
            }
        }

        await Assert.That(failures).IsEmpty();
    }

    /// <summary>Notices that fill one long line are read once each, and not again for every notice before them.</summary>
    [Test]
    [Arguments("All rights reserved ")]
    [Arguments("Copyright 2024 Jane Doe. ")]
    [Arguments("J. and the ")]
    [Arguments("al. and ")]
    [Arguments("Inc. a@b.co Foo ")]
    [Arguments("x. (c) Foo and ")]
    public async Task TryIdentify_NoticesRepeatedInOneLine_AreReadInLinearTime(string repeated)
    {
        var watch = Stopwatch.StartNew();

        await Assert.That(Identify($"http://www.apache.org/licenses/LICENSE-2.0\n{Notice}. {string.Concat(Enumerable.Repeat(repeated, 40_000))}")).IsNotNull();
        await Assert.That(watch.Elapsed).IsLessThan(TimeSpan.FromSeconds(10));
    }

    /// <summary>License text inside an address splits its words into many parts, and each of them belongs to the same address.</summary>
    [Test]
    public async Task TryIdentify_LicenseTextRepeatedInsideAnAddress_ReadsTheAddressOnce()
    {
        var address = "https://example.com/" + string.Concat(Enumerable.Repeat("terms-and-conditions-for-use-xyz-", 30_000));
        var watch = Stopwatch.StartNew();

        await Assert.That(Identify($"http://www.apache.org/licenses/LICENSE-2.0\n{address}\n{Restriction}")).IsEqualTo(new UnexplainedLicenseText(4, 3, Restriction));
        // Reading the address again for each part takes more than 30 seconds.
        await Assert.That(watch.Elapsed).IsLessThan(TimeSpan.FromSeconds(10));
    }

    [Test]
    public async Task TryIdentify_DocumentWithoutAnIdentifiedLicense_IsNotMeasured()
    {
        await Assert.That(Identify("All terms are in the agreement.")).IsNull();
        // The text of the license failed to match, so no part of it is confirmed.
        await Assert.That(Identify($"{Grant}\n\n{Restriction}")).IsNull();
    }

    [Test]
    [Arguments("", LicenseStatus.Matched)]
    [Arguments("MIT", LicenseStatus.Matched)]
    [Arguments("ISC", LicenseStatus.Conflict)]
    public async Task Collect_UnexplainedText_ChangesNoStatus(string declared, LicenseStatus status)
    {
        var plain = Collect(declared, $"{Notice}\n\n{Grant}");
        var added = Collect(declared, $"{Notice}\n\n{Restriction}\n\n{Grant}");

        await Assert.That(added.Status).IsEqualTo(status);
        await Assert.That(plain.Status).IsEqualTo(status);
        await Assert.That(added.License.ToString()).IsEqualTo(plain.License.ToString());
        await Assert.That(Document(plain).Unexplained).IsEqualTo(UnexplainedLicenseText.None);
        await Assert.That(Document(added).Unexplained).IsEqualTo(new UnexplainedLicenseText(4, 3, Restriction));
    }

    [Test]
    public async Task ScanAndCheck_UnexplainedText_IsRecordedAndShownWithoutChangingTheResult()
    {
        var directory = Directory.CreateTempSubdirectory("ol-unexplained-").FullName;
        try
        {
            var packages = new JsonObject { [""] = new JsonObject { ["name"] = "app", ["version"] = "1.0.0", ["dependencies"] = new JsonObject { ["ol-test-added"] = "1.0.0", ["ol-test-plain"] = "1.0.0", ["ol-test-none"] = "1.0.0" } } };
            Install("ol-test-added", $"<b>|No use</b>\n\n{Notice}\n\n{Restriction}\n\n{Grant}");
            Install("ol-test-plain", $"{Notice}\n\n{Grant}");
            Install("ol-test-none", "All terms are in the agreement.");
            var input = Path.Combine(directory, "package-lock.json");
            File.WriteAllText(input, new JsonObject { ["name"] = "app", ["version"] = "1.0.0", ["lockfileVersion"] = 3, ["packages"] = packages }.ToJsonString());

            var text = await ScanAsync("text");
            var markdown = await ScanAsync("markdown");
            var json = await ScanAsync("json");
            var report = Path.Combine(directory, "report.json");
            File.WriteAllText(report, json.Stdout);
            var check = await RunOlAsync("check", "--report", report, "--allow-licenses", "MIT");
            var verbose = await RunOlAsync("check", "--report", report, "--allow-licenses", "MIT", "--verbose");
            var review = await RunOlAsync("check", "--report", report, "--allow-licenses", "MIT", "--format", "markdown");
            var excluded = await RunOlAsync("check", "--report", report, "--allow-licenses", "MIT", "--verbose", "--exclude-packages", "pkg:npm/ol-test-added");

            await Assert.That(text.ExitCode).IsEqualTo(0).Because(text.Stderr);
            const string Row = "ol-test-added|1.0.0|MIT|LICENSE:1|8|<b>|No use</b>|-";
            await Assert.That(Rows(text.Stdout)).IsEquivalentTo(["NAME|VERSION|LICENSE|DOCUMENT|WORDS|TEXT|PATH", Row]);
            await Assert.That(Section(markdown.Stdout)).Contains("| ol-test-added | 1.0.0 | MIT | LICENSE:1 | 8 | &lt;b&gt;\\|No use&lt;/b&gt; | - |");

            var unexplained = JsonNode.Parse(json.Stdout)!["components"]!.AsArray().ToDictionary(
                component => component!["name"]!.GetValue<string>(),
                component => component!["licenseCandidates"]!.AsArray().Select(candidate => candidate!["evidence"]!["unexplained"]).FirstOrDefault(value => value is not null)?.ToJsonString());
            await Assert.That(JsonNode.DeepEquals(JsonNode.Parse(unexplained["ol-test-added"]!), new JsonObject { ["wordCount"] = 8, ["line"] = 1, ["text"] = "<b>|No use</b>" })).IsTrue();
            // Looking and finding nothing is recorded, and differs from a document that was not measured.
            await Assert.That(unexplained["ol-test-plain"]).IsEqualTo("""{"wordCount":0}""");
            await Assert.That(unexplained["ol-test-none"]).IsNull();

            await Assert.That(check.ExitCode).IsEqualTo(0).Because(check.Stdout + check.Stderr);
            await Assert.That(check.Stdout).Contains("With unexplained text in a license document: 1 component. List with --verbose.");
            await Assert.That(check.Stdout).DoesNotContain(Heading);
            await Assert.That(verbose.ExitCode).IsEqualTo(0);
            await Assert.That(Rows(verbose.Stdout)).Contains(Row);
            await Assert.That(review.ExitCode).IsEqualTo(0);
            await Assert.That(review.Stdout).Contains("| With unexplained text in a license document | 1 |");
            await Assert.That(Section(review.Stdout)).Contains("<summary>Show components (1)</summary>");
            // A line that cannot be read is left out, because no document has a line zero.
            File.WriteAllText(report, json.Stdout.Replace("\"line\": 1", "\"line\": \"?\"", StringComparison.Ordinal).Replace("\"line\":1", "\"line\":\"?\"", StringComparison.Ordinal));
            await Assert.That(Rows((await RunOlAsync("check", "--report", report, "--allow-licenses", "MIT", "--verbose")).Stdout)).Contains(Row.Replace("LICENSE:1", "LICENSE", StringComparison.Ordinal));
            await Assert.That(excluded.Stdout).DoesNotContain("unexplained text");

            void Install(string name, string document)
            {
                packages["node_modules/" + name] = new JsonObject { ["version"] = "1.0.0", ["resolved"] = $"https://registry.npmjs.org/{name}/-/{name}-1.0.0.tgz", ["license"] = "MIT" };
                File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(directory, "node_modules", name)).FullName, "LICENSE"), document);
            }

            Task<(int ExitCode, string Stdout, string Stderr)> ScanAsync(string format)
                => RunOlAsync("scan", "--input", input, "--skip-evidence-packages", "pkg:npm/", "--cache-dir", Path.Combine(directory, "cache"), "--format", format, "--quiet");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    // A count that cannot be read is not a count of zero.
    [Arguments("""{"wordCount":4,"line":3,"text":"No use."}""", 4)]
    [Arguments("""{"wordCount":0}""", 0)]
    [Arguments("""{"wordCount":-1,"line":3}""", null)]
    [Arguments("""{"wordCount":"4","later":[1]}""", null)]
    [Arguments("""{"line":3}""", null)]
    [Arguments("""{"wordCount":4,"text":{},"line":3}""", 4)]
    [Arguments("""{"wordCount":4,"line":3,"text":[]}""", 4)]
    [Arguments("null", null)]
    [Arguments("[4]", null)]
    public async Task ReadReport_UnexplainedText_KeepsAnUnreadableValueApartFromNone(string value, int? words)
    {
        var report = CreateReport(Collect("MIT", $"{Notice}\n\n{Restriction}\n\n{Grant}"), Collect("ISC", string.Empty));
        DocumentEvidence(report)["unexplained"] = JsonNode.Parse(value);

        await Assert.That(ScanReportReader.TryRead(Encoding.UTF8.GetBytes(report.ToJsonString()), out var read, out var error)).IsTrue().Because(error);
        var document = Document(read.Components[0]);
        await Assert.That(document.Path).IsEqualTo("LICENSE");
        await Assert.That(document.Unexplained?.WordCount).IsEqualTo(words);
        await Assert.That(read.Components.Length).IsEqualTo(2);
    }

    /// <summary>A value of an unexpected kind must not end the list of components early, because the ones after it would pass unseen.</summary>
    [Test]
    [Arguments("{}")]
    [Arguments("[]")]
    [Arguments("""{"a":{"b":[1]}}""")]
    [Arguments("""["a",{"b":1}]""")]
    [Arguments("null")]
    [Arguments("1")]
    [Arguments("true")]
    public async Task ReadReport_ValueOfAnotherKind_NeverHidesTheComponentsAfterIt(string value)
    {
        var source = CreateReport(Collect("MIT", $"{Notice}\n\n{Restriction}\n\n{Grant}"), Collect("ISC", string.Empty)).ToJsonString();
        LicenseAllowPolicy.TryCreate(["MIT"], Spdx.Index, out var policy, out _);
        var count = Values(JsonNode.Parse(source)!).Count;
        await Assert.That(count).IsGreaterThan(20);
        var failures = new List<string>();
        for (var i = 0; i < count; i++)
        {
            var report = JsonNode.Parse(source)!;
            var changed = Values(report)[i];
            var path = changed.GetPath();
            // The component that has to fail, and the list that holds it, state the violation themselves.
            if (path == "$.components" || path.StartsWith("$.components[1]", StringComparison.Ordinal)) continue;
            changed.ReplaceWith(JsonNode.Parse(value));
            // Refusing the report is safe as well.
            if (!ScanReportReader.TryRead(Encoding.UTF8.GetBytes(report.ToJsonString()), out var read, out _)) continue;
            if (read.Components.Length != 2 || !policy.Evaluate(read.Components).Any(violation => violation.ComponentIndex == 1)) failures.Add(path);
        }

        await Assert.That(failures).IsEmpty();

        static List<JsonNode> Values(JsonNode node)
        {
            var values = new List<JsonNode>();
            foreach (var child in node is JsonObject value ? value.Select(pair => pair.Value) : node is JsonArray array ? array : [])
            {
                if (child is null) continue;
                values.Add(child);
                values.AddRange(Values(child));
            }

            return values;
        }
    }

    private static JsonNode CreateReport(params ScanComponent[] components)
    {
        var inventory = new DependencyInventory(new ScanInputDescriptor(ScanInputKind.PackageManager, ScanInputFormat.NpmPackageLock, "test", string.Empty, default), [], components, [], []);
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            ReportRenderer.WriteJson(writer, inventory, components, Spdx, default, default, default, default, default);
        }

        return JsonNode.Parse(buffer.WrittenSpan)!;
    }

    private static JsonNode DocumentEvidence(JsonNode report)
        => report["components"]![0]!["licenseCandidates"]!.AsArray().Select(candidate => candidate!["evidence"]!).Single(evidence => evidence["path"] is not null);

    private static UnexplainedLicenseText? Identify(string document)
    {
        var bytes = Encoding.UTF8.GetBytes(document);
        var identified = Spdx.Matcher.TryIdentify(bytes, out var id, out var kind, out var unexplained);
        // Measuring does not change the answer.
        if (Spdx.Matcher.TryIdentify(bytes, out var plainId, out var plainKind) != identified || plainId != id || plainKind != kind)
        {
            throw new InvalidOperationException($"'{id}' ({kind}) was identified as '{plainId}' ({plainKind}) without measuring.");
        }

        return unexplained;
    }

    private static ScanComponent Collect(string declared, string document)
    {
        var directory = Directory.CreateTempSubdirectory("ol-unexplained-");
        try
        {
            File.WriteAllText(Path.Combine(directory.FullName, "LICENSE"), document);
            var component = new ScanComponent(Utf8Slice.FromString("example"), Utf8Slice.FromString("1.0.0"), default, "npm", DependencyType.Direct, LicenseStatus.Unknown, Utf8Slice.FromString("pkg:npm/example@1.0.0"), default, default, [], LicenseCandidateWarnings.None);
            if (declared.Length != 0)
            {
                component = LicenseReconciler.AddCandidate(component, LicenseCandidateFactory.Create(
                    LicenseCandidateSource.PackageRegistry, LicenseCandidateKind.License, Utf8Slice.FromString(declared), Spdx.Index, new LicenseEvidence(LicenseEvidenceKind.PackageRegistry)));
            }

            ScanComponent[] components = [component];
            PackageArtifactDocumentCollector.CollectConventional(directory.FullName, components, 0, Spdx.Matcher, Spdx.Index);
            return components[0];
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static PackageArtifactEvidence Document(ScanComponent component)
        => Enumerable.Range(0, component.CandidateCount).Select(component.GetCandidate).Single(candidate => candidate.Evidence.PackageArtifact is not null).Evidence.PackageArtifact!;

    private static string Section(string output) => output[output.IndexOf(Heading, StringComparison.Ordinal)..];

    private static string[] Rows(string output)
        => [.. Section(output).Split('\n').Skip(2).Where(line => line.Length != 0 && !line.StartsWith('-')).Select(line => string.Join('|', line.Split("  ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)))];

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunOlAsync(params string[] args)
    {
        var startInfo = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        startInfo.ArgumentList.Add(CliTestAssembly.ResolveOlDllPath(AppContext.BaseDirectory));
        foreach (var arg in args) startInfo.ArgumentList.Add(arg);
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start ol CLI.");
        var stderr = process.StandardError.ReadToEndAsync();
        var stdout = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, stdout, await stderr);
    }
}

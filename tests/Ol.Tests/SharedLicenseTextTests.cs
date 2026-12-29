using System.Text;
using Ol.Core;
using Ol.Core.Licensing;
using Ol.Core.PackageManagers;
using Ol.Core.Sbom;
using Ol.Core.Spdx;

namespace Ol.Tests;

/// <summary>
/// Covers a license document whose text SPDX publishes for several identifiers.
/// </summary>
/// <remarks>
/// The GPL-3.0 text does not say whether the author grants <c>GPL-3.0-only</c> or <c>GPL-3.0-or-later</c>, so
/// it resolves no single identifier. It still shows which text the package ships. Dropping that let an
/// npm package that declares ISC and ships the GPL resolve to ISC with nothing to contradict it.
/// </remarks>
public sealed class SharedLicenseTextTests
{
    private const string Gpl2 = "GPL-2.0-only; GPL-2.0-or-later";
    private const string Gpl3 = "GPL-3.0-only; GPL-3.0-or-later";
    private const string Lgpl3 = "LGPL-3.0-only; LGPL-3.0-or-later";
    private const string Mpl2 = "MPL-2.0; MPL-2.0-no-copyleft-exception";

    private static readonly SpdxLicenseIndex Spdx = SpdxData.Load(null).Index;

    // The matcher.

    [Test]
    // Several templates accept the text.
    [Arguments("the shared text", "text; text-other", "text;text-other")]
    // Only one of the two does, because GNU templates differ in the optional appendix, but the grants stay both.
    [Arguments("the shared text appendix", "text-only; text-or-later", "text-only+;text-or-later")]
    [Arguments("the shared text appendix", "text-only; text-or-later", "text+;text-only;text-or-later")]
    [Arguments("the shared text", "text-only; text-or-later", "text;text+;text-only;text-or-later")]
    public async Task Identify_TextOfSeveralLicenses_NamesThemAll(string document, string expected, string templates)
    {
        // A trailing plus marks the templates that accept the appendix.
        var matcher = new SpdxLicenseTextMatcher("test", [.. templates.Split(';').Select(id =>
            new SpdxLicenseTextTemplate(id == "text+" || !id.EndsWith('+') ? id : id[..^1], id.EndsWith('+') ? "the shared text<<beginOptional>> appendix<<endOptional>>" : "the shared text"))]);

        await Assert.That(matcher.TryIdentify(Encoding.UTF8.GetBytes(document), out var licenseIds, out var kind)).IsTrue();
        await Assert.That(licenseIds).IsEqualTo(expected);
        await Assert.That(kind).IsEqualTo(SpdxLicenseTextMatchKind.SharedTemplate);
        await Assert.That(kind.ToMatcherId()).IsEqualTo("spdx-template");
        // The single-answer method keeps its promise.
        await Assert.That(matcher.TryMatch(Encoding.UTF8.GetBytes(document), out var licenseId, out var single)).IsFalse();
        await Assert.That(licenseId).IsEmpty();
        await Assert.That(single).IsEqualTo(SpdxLicenseTextMatchKind.None);
    }

    [Test]
    public async Task Identify_TextOfOneLicense_NamesIt()
    {
        var matcher = new SpdxLicenseTextMatcher("test", [new("One", "the text"), new("Two-only", "other words"), new("Three", "more words here")]);

        await Assert.That(matcher.TryIdentify("the text"u8, out var licenseIds, out var kind)).IsTrue();
        await Assert.That(licenseIds).IsEqualTo("One");
        await Assert.That(kind).IsEqualTo(SpdxLicenseTextMatchKind.Template);
        // Without its counterpart, an identifier that ends in -only shares its text with nothing.
        await Assert.That(matcher.TryIdentify("other words"u8, out licenseIds, out _)).IsTrue();
        await Assert.That(licenseIds).IsEqualTo("Two-only");
    }

    [Test]
    public async Task Identify_SharedTextBesideTheUrlOfAnotherLicense_NamesNothing()
    {
        var matcher = new SpdxLicenseTextMatcher("test", [new("A", "the text <<var;name=\"rest\";original=\"\";match=\".*\">>"), new("B", "the text <<var;name=\"rest\";original=\"\";match=\".*\">>")],
            licenseIndex: new SpdxLicenseIndex(["A", "B", "C"], [], [], seeAlsoUrls: ["https://example.com/a", "https://example.com/c"], seeAlsoLicenseIds: ["A", "C"]));

        await Assert.That(matcher.TryIdentify("the text https://example.com/c"u8, out _, out _)).IsFalse();
        // The text itself can hold the URL of one of its licenses, so the URL does not select that license.
        await Assert.That(matcher.TryIdentify("the text https://example.com/a"u8, out var licenseIds, out _)).IsTrue();
        await Assert.That(licenseIds).IsEqualTo("A; B");
    }

    [Test]
    // The guidelines allow the text as written, or no template of it does.
    [Arguments("A", "B", "intro shared text", true)]
    [Arguments("A", "B", "intro shared **text**", false)]
    // One of the two templates refuses the bold word, so strict matching cannot tell the whole list and names no part of it.
    [Arguments("A", "B", "**intro** shared text", false)]
    // For a text with an -only and an -or-later identifier one template is enough, because it stands for both grants.
    [Arguments("text-only", "text-or-later", "**intro** shared text", true)]
    [Arguments("text-only", "text-or-later", "intro shared **text**", false)]
    public async Task Identify_SharedTextUnderStrictMatching_NamesTheSameLicensesOrNothing(string first, string second, string document, bool expected)
    {
        SpdxLicenseTextTemplate[] templates = [new(first, "<<var;name=\"front\";original=\"\";match=\".*\">>shared text"), new(second, "<<beginOptional>>intro <<endOptional>>shared text")];
        var text = Encoding.UTF8.GetBytes(document);

        await Assert.That(new SpdxLicenseTextMatcher("test", templates).TryIdentify(text, out var licenseIds, out _)).IsTrue();
        await Assert.That(licenseIds).IsEqualTo($"{first}; {second}");
        await Assert.That(new SpdxLicenseTextMatcher("test", templates, strict: true).TryIdentify(text, out var strictIds, out _)).IsEqualTo(expected);
        await Assert.That(strictIds).IsEqualTo(expected ? licenseIds : "");
    }

    // The declaration and the text.

    [Test]
    // The declaration names a license of the text, in any form SPDX has for it.
    [Arguments("GPL-3.0-only", Gpl3, LicenseStatus.Matched)]
    [Arguments("GPL-3.0-or-later", Gpl3, LicenseStatus.Matched)]
    [Arguments("GPL-3.0", Gpl3, LicenseStatus.Matched)]
    [Arguments("GPL-3.0+", Gpl3, LicenseStatus.Matched)]
    [Arguments("GPL-2.0-only WITH Classpath-exception-2.0", Gpl2, LicenseStatus.Matched)]
    [Arguments("GPL-2.0-with-classpath-exception", Gpl2, LicenseStatus.Matched)]
    [Arguments("MPL-2.0", Mpl2, LicenseStatus.Matched)]
    // A choice or a conjunction that names it.
    [Arguments("MIT OR GPL-3.0-only", Gpl3, LicenseStatus.Matched)]
    [Arguments("MIT AND (Apache-2.0 OR GPL-3.0-or-later)", Gpl3, LicenseStatus.Matched)]
    // The LGPL-3.0 text is written on top of the GPL-3.0 text, but not the other way around.
    [Arguments("LGPL-3.0-or-later", Gpl3, LicenseStatus.Matched)]
    [Arguments("GPL-3.0-or-later", Lgpl3, LicenseStatus.Conflict)]
    // The declaration names something else.
    [Arguments("ISC", Gpl3, LicenseStatus.Conflict)]
    [Arguments("MIT", Lgpl3, LicenseStatus.Conflict)]
    [Arguments("MIT OR Apache-2.0", Gpl3, LicenseStatus.Conflict)]
    [Arguments("GPL-2.0-only", Gpl3, LicenseStatus.Conflict)]
    [Arguments("AGPL-3.0-only", Gpl3, LicenseStatus.Conflict)]
    [Arguments("MPL-1.1", Mpl2, LicenseStatus.Conflict)]
    public async Task Reconcile_DeclarationAndSharedText_ConflictsOnlyWhenItNamesNoneOfThem(string declared, string text, LicenseStatus expected)
    {
        foreach (var component in (ScanComponent[])[Reconcile(Declared(declared), Text(text)), Reconcile(Text(text), Declared(declared))])
        {
            await Assert.That(component.Status).IsEqualTo(expected);
            await Assert.That(component.License.ToString()).IsEqualTo(expected == LicenseStatus.Matched ? declared : $"{declared}, {text} (?)");
        }
    }

    [Test]
    [Arguments("", 0)]
    // Free text may name another license, so only a reviewed baseline entry admits it.
    [Arguments("GPL version 3", 1)]
    [Arguments("GNU General Public License (GPL)", 1)]
    public async Task Reconcile_SharedTextWithoutAUsableDeclaration_ReportsTheText(string declared, int violations)
    {
        var component = Reconcile(Declared(declared), Text(Gpl3));

        await Assert.That(component.Status).IsEqualTo(LicenseStatus.Ambiguous);
        await Assert.That(component.License.ToString()).IsEqualTo(Gpl3 + " (?)");
        await Assert.That(Violations(component, "GPL-3.0-only", "GPL-3.0-or-later")).IsEqualTo(violations);
        // Which of the two applies is unknown, so allowing one of them is not enough.
        await Assert.That(Violations(component, "GPL-3.0-only")).IsEqualTo(1);
        await Assert.That(Violations(component, "MIT")).IsEqualTo(1);
    }

    [Test]
    public async Task Evaluate_SharedTextBesideAListingWithAForbiddenLicense_IsAViolation()
    {
        var listing = LicenseCandidateFactory.CreateLicenseSet(LicenseCandidateSource.DepsDev, Utf8Slice.FromString("GPL-3.0-only; SSPL-1.0"), Spdx);

        await Assert.That(Violations(Reconcile(listing, Text(Gpl3)), "GPL-3.0-only", "GPL-3.0-or-later")).IsEqualTo(1);
    }

    // A shared text is one more fact about the component. The claims beside it are still evaluated.
    [Test]
    // An SBOM that lists licenses keeps each one, although none of them resolves the component.
    [Arguments("id:GPL-3.0-only|id:SSPL-1.0", 1)]
    [Arguments("id:GPL-3.0-only|id:GPL-3.0-or-later", 0)]
    [Arguments("name:GPL|name:Example Commercial License", 1)]
    // A value Ol cannot read as a whole can still name a license.
    [Arguments("name:SSPL-1.0 AND Example", 1)]
    [Arguments("name:GPL-3.0-only; SSPL-1.0; non-standard", 1)]
    [Arguments("name:GPL-3.0-only; non-standard", 1)]
    [Arguments("name:LicenseRef-Commercial", 1)]
    [Arguments("name:AGPL-3.0-only OR LicenseRef-Commercial", 1)]
    [Arguments("name:MIT+SSPL-1.0", 1)]
    [Arguments("name:SSPL-1.0+", 1)]
    [Arguments("name:GPL-3.0-only+LicenseRef-Commercial", 1)]
    // Ol cannot read free text, so it cannot say that the text names no other license.
    [Arguments("name:Server Side Public License", 1)]
    [Arguments("name:GPL", 1)]
    public async Task Evaluate_ClaimsBesideASharedText_AreNotDropped(string claims, int expected)
    {
        var licenses = string.Join(", ", claims.Split('|').Select(static claim => $$"""{ "license": { "{{claim[..claim.IndexOf(':')]}}": "{{claim[(claim.IndexOf(':') + 1)..]}}" } }"""));
        var sbom = Encoding.UTF8.GetBytes($$"""
            { "bomFormat": "CycloneDX", "specVersion": "1.6",
              "components": [ { "bom-ref": "example", "type": "library", "name": "example", "version": "1.0.0", "purl": "pkg:npm/example@1.0.0", "licenses": [ {{licenses}} ] } ] }
            """);
        var listed = SbomInputParser.ParseCycloneDxInventory(sbom, 0, Spdx, retainGraph: false).Components.Single();
        var component = LicenseReconciler.AddCandidate(listed, Text(Gpl3));

        await Assert.That(component.Status).IsEqualTo(LicenseStatus.Ambiguous);
        await Assert.That(Violations(component, "GPL-3.0-only", "GPL-3.0-or-later")).IsEqualTo(expected);
        await Assert.That(Violations(component, "MIT")).IsEqualTo(1);
    }

    // The way out for a package that declares only "GPL" is a reviewed baseline entry, and only where the text is allowed.
    [Test]
    [Arguments("GPL-3.0-only,GPL-3.0-or-later", true)]
    [Arguments("MIT", false)]
    public async Task CanAcknowledge_FreeTextBesideASharedText_FollowsTheAllowList(string allowed, bool expected)
    {
        LicenseAllowPolicy.TryCreate(allowed.Split(','), Spdx, out var policy, out _);

        await Assert.That(policy.CanAcknowledge(Reconcile(Declared("GPL"), Text(Gpl3)))).IsEqualTo(expected);
    }

    // The bundled SPDX texts. Every expected value is written here, so a corpus or matcher that stops recognizing a text fails.

    [Test]
    [Arguments("GPL-2.0", "", Gpl2, LicenseStatus.Ambiguous)]
    [Arguments("GPL-3.0", "", Gpl3, LicenseStatus.Ambiguous)]
    [Arguments("LGPL-2.1", "", "LGPL-2.1-only; LGPL-2.1-or-later", LicenseStatus.Ambiguous)]
    [Arguments("LGPL-3.0", "", Lgpl3, LicenseStatus.Ambiguous)]
    [Arguments("AGPL-3.0", "", "AGPL-3.0-only; AGPL-3.0-or-later", LicenseStatus.Ambiguous)]
    [Arguments("GPL-3.0", "ISC", Gpl3, LicenseStatus.Conflict)]
    [Arguments("GPL-3.0", "GPL-3.0-only", Gpl3, LicenseStatus.Matched)]
    [Arguments("GPL-3.0", "GPL-3.0-or-later", Gpl3, LicenseStatus.Matched)]
    [Arguments("GPL-2.0", "GPL-2.0-or-later", Gpl2, LicenseStatus.Matched)]
    public async Task Identify_BundledGnuText_IsComparedWithTheDeclaration(string text, string declared, string expectedIds, LicenseStatus expected)
    {
        var matcher = SpdxData.Load(null).Matcher;
        foreach (var licenseId in (string[])[$"{text}-only", $"{text}-or-later"])
        {
            // The LGPL-3.0 template can also hold the whole GPL-3.0 text, and a document that holds both texts names neither.
            foreach (var appendix in text == "LGPL-3.0" ? (bool[])[false] : [true, false])
            {
                var document = BundledText(licenseId, appendix);
                await Assert.That(matcher.TryIdentify(document, out var licenseIds, out var kind)).IsTrue().Because($"{licenseId} {appendix}");
                await Assert.That(licenseIds).IsEqualTo(expectedIds);
                await Assert.That(Reconcile(Declared(declared), LicenseCandidateFactory.CreateFromDocument(licenseIds, kind, Spdx, default)).Status).IsEqualTo(expected);
            }
        }
    }

    // A baseline does not acknowledge a shared text when the allow-list rejects every license of it.
    [Test]
    [Arguments("ISC", false)]
    [Arguments("ISC,GPL-3.0-only", true)]
    public async Task CanAcknowledge_ConflictWithASharedText_FollowsTheAllowList(string allowed, bool expected)
    {
        LicenseAllowPolicy.TryCreate(allowed.Split(','), Spdx, out var policy, out _);

        await Assert.That(policy.CanAcknowledge(Reconcile(Declared("ISC"), Text(Gpl3)))).IsEqualTo(expected);
    }

    [Test]
    public async Task Kind_SharedText_RoundTripsThroughItsPersistedToken()
    {
        await Assert.That(Encoding.UTF8.GetString(LicenseCandidateKind.SharedText.ToUtf8())).IsEqualTo("shared-text");
        await Assert.That(LicenseCandidateIdentifiers.ParseKind("shared-text"u8)).IsEqualTo(LicenseCandidateKind.SharedText);
    }

    // The installed package, with the bundled SPDX data.

    [Test]
    [Arguments("ISC", LicenseStatus.Conflict)]
    [Arguments("GPL-3.0-or-later", LicenseStatus.Matched)]
    public async Task Collect_NpmPackageShippingTheGpl_ComparesItWithTheDeclaration(string declared, LicenseStatus expected)
    {
        var root = Path.Combine(Path.GetTempPath(), $"ol-shared-text-{Guid.NewGuid():N}");
        var package = Directory.CreateDirectory(Path.Combine(root, "node_modules", "example")).FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(package, "LICENSE"), "the text");
            var input = Path.Combine(root, "package-lock.json");
            await File.WriteAllTextAsync(input, """{"lockfileVersion":3,"packages":{"node_modules/example":{"version":"1.0.0"}}}""");
            var matcher = new SpdxLicenseTextMatcher("test", [new("GPL-3.0-only", "the text"), new("GPL-3.0-or-later", "the text")]);
            var component = Reconcile(Declared(declared)) with { SourceId = Utf8Slice.FromString("node_modules/example") };
            await Assert.That(PackageArtifactCollectorRegistry.Default.TryGet(ScanInputFormat.NpmPackageLock, out var handler)).IsTrue();

            var result = handler.Collector(input, [component], matcher, Spdx);

            await Assert.That(result.Components[0].Status).IsEqualTo(expected);
            await Assert.That(result.Components[0].GetCandidate(1).Evidence.PackageArtifact!.Path).IsEqualTo("LICENSE");
            // The document was read, and it named no single license.
            await Assert.That(result.Summary.DocumentCount).IsEqualTo(1);
            await Assert.That(result.Summary.MatchedCount).IsEqualTo(0);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    internal static byte[] BundledText(string licenseId, bool appendix)
        => Encoding.UTF8.GetBytes(SpdxLicenseTextMatcherTests.RenderTemplate(
            SpdxLicenseTextMatcherTests.ReadBundledTemplates().Single(template => template.LicenseId == licenseId).Template, appendix, static () => false));

    private static LicenseCandidate Declared(string expression)
        => LicenseCandidateFactory.Create(LicenseCandidateSource.DependencyInput, LicenseCandidateKind.License, Utf8Slice.FromString(expression), Spdx);

    private static LicenseCandidate Text(string licenseIds)
        => LicenseCandidateFactory.CreateFromDocument(licenseIds, SpdxLicenseTextMatchKind.SharedTemplate, Spdx, default);

    private static ScanComponent Reconcile(params LicenseCandidate[] candidates)
    {
        var component = new ScanComponent("example", "1.0.0", default, "npm", DependencyType.Direct, LicenseStatus.Unknown, "pkg:npm/example@1.0.0", default, default, []);
        foreach (var candidate in candidates) component = LicenseReconciler.AddCandidate(component, candidate);
        return component;
    }

    private static int Violations(ScanComponent component, params string[] allowed)
    {
        LicenseAllowPolicy.TryCreate(allowed, Spdx, out var policy, out _);
        return policy.Evaluate([component]).Length;
    }
}

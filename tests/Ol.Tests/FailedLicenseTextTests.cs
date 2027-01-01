using System.Text;
using Ol.Core;
using Ol.Core.Licensing;
using Ol.Core.PackageManagers;
using Ol.Core.Spdx;
using Ol.Internals;

namespace Ol.Tests;

/// <summary>Covers a document that reproduces most of a license text, fails to match it, and holds the URL of that license.</summary>
/// <remarks>
/// The URL does not say how the text differs, so it resolves nothing. It still shows that the document is about
/// that license, and dropping that would let a package that declares MIT and ships a changed Apache-2.0 text pass as MIT.
/// </remarks>
public sealed class FailedLicenseTextTests
{
    private static readonly string Apache = SpdxLicenseTextMatcherTests.RenderTemplate(
        SpdxLicenseTextMatcherTests.ReadBundledTemplates().Single(template => template.LicenseId == "Apache-2.0").Template, keepOptional: true, static () => false);

    private static readonly string Changed = Apache + "\n\nCommercial use is prohibited.";

    private static readonly string Mit = SpdxLicenseTextMatcherTests.RenderTemplate(
        SpdxLicenseTextMatcherTests.ReadBundledTemplates().Single(template => template.LicenseId == "MIT").Template, keepOptional: true, static () => false);

    private static readonly string Gpl = SpdxLicenseTextMatcherTests.RenderTemplate(
        SpdxLicenseTextMatcherTests.ReadBundledTemplates().Single(template => template.LicenseId == "GPL-3.0-only").Template, keepOptional: true, static () => false);

    [Test]
    [Arguments("", "", LicenseStatus.Unknown)]
    [Arguments("Apache-2.0", "Apache-2.0", LicenseStatus.Matched)]
    [Arguments("MIT OR Apache-2.0", "MIT OR Apache-2.0", LicenseStatus.Matched)]
    [Arguments("Apache-2.0 WITH LLVM-exception", "Apache-2.0 WITH LLVM-exception", LicenseStatus.Matched)]
    [Arguments("MIT", "MIT, Apache-2.0 (?)", LicenseStatus.Conflict)]
    public async Task Collect_FailedText_ResolvesNothingAndContradictsAnotherLicense(string declared, string license, LicenseStatus status)
    {
        var component = Collect(declared, ("LICENSE", Changed));

        await Assert.That(component.License.ToString()).IsEqualTo(license);
        await Assert.That(component.Status).IsEqualTo(status);
        var document = component.GetCandidate(component.CandidateCount - 1);
        await Assert.That(document.Raw.ToString()).IsEqualTo("Apache-2.0");
        await Assert.That(document.Normalized.IsEmpty).IsTrue();
        // The document stays listed whatever the component resolves.
        await Assert.That(UnidentifiedLicenseDocuments.GetPath(document)).IsEqualTo("LICENSE");
    }

    [Test]
    // The files are read in the order of their names.
    [Arguments("COPYING", "LICENSE")]
    [Arguments("LICENSE", "COPYING")]
    public async Task Collect_FailedTextBesideTheTextOfAnotherLicense_IsAConflict(string failed, string matched)
    {
        var component = Collect("", (failed, Changed), (matched, Mit));

        await Assert.That(component.Status).IsEqualTo(LicenseStatus.Conflict);
        await Assert.That(component.License.ToString()).IsEqualTo("MIT, Apache-2.0 (?)");
    }

    [Test]
    // None of these is an expression, and the text that failed does not make up for that.
    [Arguments("SEE LICENSE IN LICENSE")]
    [Arguments("Apache 2")]
    [Arguments("License :: OSI Approved :: Apache Software License")]
    public async Task Check_FailedTextBesideAValueOlCannotRead_IsNotAllowed(string declared)
    {
        var component = Collect(declared, ("LICENSE", Changed));
        var spdx = SpdxData.Load(null);

        await Assert.That(component.Status).IsEqualTo(LicenseStatus.Ambiguous);
        await Assert.That(LicenseAllowPolicy.TryCreate(["Apache-2.0"], spdx.Index, out var policy, out _)).IsTrue();
        await Assert.That(policy.Evaluate([component]).Length).IsEqualTo(1);
    }

    [Test]
    [Arguments("COPYING", "LICENSE")]
    [Arguments("LICENSE", "COPYING")]
    public async Task Check_FailedTextBesideASharedText_IsAConflict(string failed, string shared)
    {
        var component = Collect("", (failed, Changed), (shared, Gpl));

        await Assert.That(component.Status).IsEqualTo(LicenseStatus.Conflict);
        await Assert.That(component.License.ToString()).IsEqualTo("GPL-3.0-only; GPL-3.0-or-later, Apache-2.0 (?)");
        await Assert.That(Policy("GPL-3.0-only", "GPL-3.0-or-later").Evaluate([component]).Length).IsEqualTo(1);
        // Which license the other text states does not decide whether the two agree.
        await Assert.That(Policy("Apache-2.0", "GPL-3.0-only", "GPL-3.0-or-later").Evaluate([component]).Length).IsEqualTo(1);
    }

    [Test]
    [Arguments("MIT; BSD-3-Clause", LicenseStatus.Conflict)]
    [Arguments("MIT; Apache-2.0", LicenseStatus.Ambiguous)]
    public async Task Reconcile_FailedTextBesideALicenseSet_IsAConflictUnlessAMemberNamesIt(string members, LicenseStatus status)
    {
        var index = SpdxData.Load(null).Index;
        var component = Reconcile([Set(members, index), Document(index, failed: true)]);

        await Assert.That(component.Status).IsEqualTo(status);
    }

    [Test]
    [Arguments("MIT|BSD-3-Clause", "", LicenseStatus.Conflict)]
    [Arguments("MIT|BSD-3-Clause", "Apache-2.0", LicenseStatus.Conflict)]
    [Arguments("MIT|BSD-3-Clause", "Apache-2.0|MIT", LicenseStatus.Conflict)]
    [Arguments("MIT|BSD-3-Clause", "MIT|Apache-2.0", LicenseStatus.Conflict)]
    [Arguments("MIT|BSD-3-Clause", "MIT|BSD-3-Clause", LicenseStatus.Conflict)]
    [Arguments("", "MIT|BSD-3-Clause", LicenseStatus.Conflict)]
    [Arguments("MIT|Apache-2.0", "", LicenseStatus.Ambiguous)]
    [Arguments("", "MIT|Apache-2.0", LicenseStatus.Ambiguous)]
    [Arguments("MIT|Apache-2.0", "MIT|Apache-2.0", LicenseStatus.Ambiguous)]
    public async Task Check_FailedTextBesideCycloneDxListings_EachHasToNameIt(string declared, string detected, LicenseStatus status)
    {
        var json = $$"""{"bomFormat":"CycloneDX","specVersion":"1.6","components":[{"type":"library","name":"example","version":"1.0.0","purl":"pkg:npm/example@1.0.0","licenses":{{List(declared)}},"evidence":{"licenses":{{List(detected)}} } } ] }""";
        var component = Collect(DependencyInputScanner.Scan(Encoding.UTF8.GetBytes(json), Index).Components[0], ("LICENSE", Changed));

        await Assert.That(component.Status).IsEqualTo(status);
        await Assert.That(Policy("MIT", "BSD-3-Clause", "Apache-2.0").Evaluate([component]).Length).IsEqualTo(status == LicenseStatus.Conflict ? 1 : 0);

        static string List(string ids) => $"[{string.Join(',', ids.Split('|', StringSplitOptions.RemoveEmptyEntries).Select(id => $$$"""{"license":{"id":"{{{id}}}"} }"""))}]";
    }

    [Test]
    public async Task Check_FailedTextBesideAnyOtherEvidence_IsNeverMorePermissiveThanTheEvidenceWithoutIt()
    {
        var index = SpdxData.Load(null).Index;
        LicenseCandidate[][] claims =
        [
            .. new[] { "MIT", "Apache-2.0", "MIT OR Apache-2.0", "MIT AND Apache-2.0", "Apache-2.0 WITH LLVM-exception", "GPL-3.0-only", "Apache 2", "License :: OSI Approved :: MIT License" }
                .Select(value => new[] { Claim(value, index, SbomLicenseField.None, SbomListingEntry.None) }),
            .. new[] { "MIT", "Apache-2.0", "MIT OR Apache-2.0" }
                .Select(value => new[] { Claim(value, index, SbomLicenseField.CycloneDxEvidenceLicenses, SbomListingEntry.None) }),
            .. new[] { SbomLicenseField.CycloneDxLicenses, SbomLicenseField.CycloneDxEvidenceLicenses }
                .SelectMany(field => new[] { Listing(field, "MIT", "BSD-3-Clause"), Listing(field, "MIT", "Apache-2.0"), Listing(field, "Apache-2.0", "BSD-3-Clause") }),
            [Set("MIT; BSD-3-Clause", index)],
            [Set("MIT; Apache-2.0", index)],
            [LicenseCandidateFactory.CreateFromDocument("GPL-3.0-only; GPL-3.0-or-later", SpdxLicenseTextMatchKind.SharedTemplate, index, DocumentEvidence)],
        ];
        string[] ids = ["MIT", "Apache-2.0", "BSD-3-Clause", "GPL-3.0-only", "GPL-3.0-or-later"];
        var policies = Enumerable.Range(1, (1 << ids.Length) - 1)
            .Select(bits => Policy([.. ids.Where((_, i) => (bits >> i & 1) != 0)])).ToArray();
        var apache = Reconcile([Claim("Apache-2.0", index, SbomLicenseField.None, SbomListingEntry.None)]);
        var failures = new List<string>();

        for (var a = 0; a < claims.Length; a++)
        {
            for (var b = a; b < claims.Length; b++)
            {
                for (var c = b; c < claims.Length; c++)
                {
                    LicenseCandidate[] others = [.. new[] { a, b, c }.Distinct().SelectMany(i => claims[i])];
                    // The same claims without the last one, which the failed text stands beside before it is added.
                    LicenseCandidate[] fewer = [.. new[] { a, b }.Distinct().SelectMany(i => claims[i])];
                    var failedBefore = Reconcile([.. fewer, Document(index, failed: true)]);
                    // A single expression can settle a question, a detected one included. A listing, a set and a shared text cannot.
                    var resolves = claims[c] is [{ Status: LicenseStatus.Matched }];
                    var without = Reconcile(others);
                    var failed = Reconcile([.. others, Document(index, failed: true)]);
                    var failedFirst = Reconcile([Document(index, failed: true), .. others]);
                    var namesIt = others.Any(candidate => candidate.Raw.ToString().Contains("Apache", StringComparison.Ordinal));
                    foreach (var policy in policies)
                    {
                        var passes = Passes(policy, failed);
                        var allowsIt = Passes(policy, apache);
                        if (passes && !resolves && failedBefore.Status == LicenseStatus.Conflict) failures.Add($"passes after a claim that resolves nothing: {Show(others)}");
                        if (passes && !Passes(policy, without)) failures.Add($"passes only with the failed text: {Show(others)}");
                        if (passes && !namesIt) failures.Add($"passes beside claims that do not name it: {Show(others)}");
                        if (passes != Passes(policy, failedFirst)) failures.Add($"depends on the order: {Show(others)}");
                        if (policy.CanAcknowledge(failed) && !allowsIt) failures.Add($"acknowledged without allowing it: {Show(others)}");
                    }
                }
            }
        }

        await Assert.That(string.Join('\n', failures.Distinct().Take(20))).IsEmpty();

        static bool Passes(LicenseAllowPolicy policy, ScanComponent component) => policy.Evaluate([component]).Length == 0;
        static string Show(LicenseCandidate[] candidates) => string.Join(" | ", candidates.Select(candidate => $"{candidate.Raw} ({candidate.Kind}, {candidate.Evidence.SbomField}, {candidate.Evidence.ListingEntry})"));
    }

    private static LicenseEvidence DocumentEvidence => new(LicenseEvidenceKind.PackageArtifact, PackageArtifact: PackageArtifactEvidence.Create("example", "LICENSE", [], "test", "spdx-license-url"));

    private static LicenseCandidate Document(SpdxLicenseIndex index, bool failed)
        => LicenseCandidateFactory.CreateFromDocument("Apache-2.0", failed ? SpdxLicenseTextMatchKind.FailedText : SpdxLicenseTextMatchKind.DeclaredUrl, index, DocumentEvidence);

    private static LicenseCandidate Claim(string value, SpdxLicenseIndex index, SbomLicenseField field, SbomListingEntry entry)
        => LicenseCandidateFactory.Create(LicenseCandidateSource.DependencyInput, LicenseCandidateKind.License, Utf8Slice.FromString(value), index, new LicenseEvidence(LicenseEvidenceKind.DependencyInput, field, ListingEntry: entry));

    private static LicenseCandidate[] Listing(SbomLicenseField field, params string[] ids)
        => [.. ids.Select((id, i) =>
        {
            var entry = Claim(id, Index, field, SbomListingEntry.Read);
            return entry with { Status = LicenseStatus.Ambiguous, Evidence = entry.Evidence with { StartsListing = i == 0 } };
        })];

    private static LicenseCandidate Set(string members, SpdxLicenseIndex index)
        => LicenseCandidateFactory.CreateLicenseSet(LicenseCandidateSource.DependencyInput, Utf8Slice.FromString(members), index, new LicenseEvidence(LicenseEvidenceKind.DependencyInput));

    private static ScanComponent Reconcile(LicenseCandidate[] candidates)
        => LicenseReconciler.Reconcile(new("example", "1.0.0", default, "npm", DependencyType.Direct, LicenseStatus.Unknown, "pkg:npm/example@1.0.0", default, candidates[0], candidates[1..]));

    private static readonly SpdxLicenseIndex Index = SpdxData.Load(null).Index;

    private static LicenseAllowPolicy Policy(params string[] allowed)
        => LicenseAllowPolicy.TryCreate(allowed, Index, out var policy, out var error) ? policy : throw new InvalidOperationException(error);

    private static ScanComponent Collect(string declared, params (string Name, string Text)[] documents)
    {
        var component = new ScanComponent("example", "1.0.0", default, "npm", DependencyType.Direct, LicenseStatus.Unknown, "pkg:npm/example@1.0.0", default, default, []);
        return Collect(declared.Length == 0 ? component : LicenseReconciler.AddCandidate(component, Claim(declared, Index, SbomLicenseField.None, SbomListingEntry.None)), documents);
    }

    private static ScanComponent Collect(ScanComponent component, params (string Name, string Text)[] documents)
    {
        var directory = Directory.CreateTempSubdirectory("ol-failed-");
        try
        {
            foreach (var (name, text) in documents) File.WriteAllText(Path.Combine(directory.FullName, name), text);
            var spdx = SpdxData.Load(null);
            ScanComponent[] components = [component];
            PackageArtifactDocumentCollector.CollectConventional(directory.FullName, components, 0, spdx.Matcher, spdx.Index);
            return components[0];
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}

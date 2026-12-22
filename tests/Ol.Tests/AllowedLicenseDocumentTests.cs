using System.Text;
using Ol.Core;
using Ol.Core.Licensing;
using Ol.Core.Spdx;

namespace Ol.Tests;

public sealed class AllowedLicenseDocumentTests
{
    private const string Reference = "https://example.com/license";
    private static readonly string HashA = new('a', 64);
    private static readonly string HashB = new('b', 64);
    private static readonly SpdxLicenseIndex Spdx = new(["MIT", "GPL-3.0-only"], []);

    // Matching: hash x reference x claims x other documents x acknowledgeability.

    [Test]
    public async Task Evaluate_WithAnotherVersionCarryingTheAllowedDocument_Passes()
    {
        var baseline = Allow(Component("1.0.0", Document(HashA), Declared(Reference)), HashA);

        await Assert.That(IsAllowed(baseline, Component("2.0.0", Document(HashA), Declared(Reference)))).IsTrue();
    }

    [Test]
    public async Task Evaluate_WithChangedDocument_Fails()
    {
        var baseline = Allow(Component("1.0.0", Document(HashA), Declared(Reference)), HashA);

        await Assert.That(IsAllowed(baseline, Component("2.0.0", Document(HashB), Declared(Reference)))).IsFalse();
    }

    [Test]
    [Arguments("https://example.com/other")]
    [Arguments(null)]
    public async Task Evaluate_WithChangedReference_Fails(string? reference)
    {
        var baseline = Allow(Component("1.0.0", Document(HashA), Declared(Reference)), HashA);
        var component = reference is null
            ? Component("2.0.0", Document(HashA))
            : Component("2.0.0", Document(HashA), Declared(reference));

        await Assert.That(IsAllowed(baseline, component)).IsFalse();
    }

    [Test]
    public async Task Evaluate_WithNewClaim_Fails()
    {
        var baseline = Allow(Component("1.0.0", Document(HashA)), HashA);

        await Assert.That(IsAllowed(baseline, Component("2.0.0", Document(HashA), Claim("Custom")))).IsFalse();
    }

    [Test]
    public async Task Evaluate_WithTheRecordedClaimInAnotherOrder_Passes()
    {
        var baseline = Allow(Component("1.0.0", Document(HashA), Claim("One"), Claim("Two")), HashA);

        await Assert.That(IsAllowed(baseline, Component("2.0.0", Claim("Two"), Claim("One"), Document(HashA), Document(HashA)))).IsTrue();
    }

    [Test]
    public async Task Evaluate_WithClaimsDifferingBeyondTheRetainedLength_Fails()
    {
        var shared = new string('x', LicenseBaseline.MaxRawLength);
        var baseline = Allow(Component("1.0.0", Document(HashA), Claim(shared + "1")), HashA);

        await Assert.That(IsAllowed(baseline, Component("2.0.0", Document(HashA), Claim(shared + "1")))).IsTrue();
        await Assert.That(IsAllowed(baseline, Component("2.0.0", Document(HashA), Claim(shared + "2")))).IsFalse();
    }

    // More bytes than the retained length but fewer characters, so it is recorded as text and has to match as text.
    [Test]
    public async Task Evaluate_WithMultibyteClaimWithinTheRetainedLength_Passes()
    {
        var claim = new string('例', LicenseBaseline.MaxRawLength);
        var baseline = Allow(Component("1.0.0", Document(HashA), Claim(claim)), HashA);

        await Assert.That(baseline.AllowedDocuments[0].Claims[0]).IsEqualTo(claim);
        await Assert.That(IsAllowed(baseline, Component("2.0.0", Document(HashA), Claim(claim)))).IsTrue();
    }

    [Test]
    public async Task Evaluate_WithOneOfTwoDocumentsAllowed_Fails()
    {
        var component = Component("1.0.0", Document(HashA), Document(HashB));

        await Assert.That(IsAllowed(Allow(component, HashA), component)).IsFalse();
        await Assert.That(IsAllowed(Allow(component, HashA, HashB), component)).IsTrue();
    }

    [Test]
    public async Task Evaluate_WithDocumentMatchedToSpdx_DoesNotTreatItAsAllowable()
    {
        var component = Component("1.0.0", Document(HashA, "MIT"), Claim("Custom"));

        await Assert.That(IsAllowed(LicenseBaseline.FromDocumentHashes([HashA]), component)).IsFalse();
    }

    [Test]
    public async Task Evaluate_WithForbiddenLicenseBesideTheAllowedDocument_Fails()
    {
        var component = Component("1.0.0", Document(HashA), Normalized("GPL-3.0-only"));

        await Assert.That(IsAllowed(LicenseBaseline.FromDocumentHashes([HashA]), component)).IsFalse();
    }

    [Test]
    public async Task Evaluate_WithCollectionError_Fails()
    {
        var component = Component("1.0.0", Document(HashA)) with { Status = LicenseStatus.Error };

        await Assert.That(IsAllowed(LicenseBaseline.FromDocumentHashes([HashA]), component)).IsFalse();
    }

    [Test]
    public async Task Evaluate_WithHashAllowedForThisRun_ComparesOnlyTheHash()
    {
        var baseline = LicenseBaseline.FromDocumentHashes([HashA]);

        await Assert.That(IsAllowed(baseline, Component("1.0.0", Document(HashA), Declared(Reference), Claim("Custom")))).IsTrue();
        await Assert.That(IsAllowed(baseline, Component("1.0.0", Document(HashB)))).IsFalse();
        await Assert.That(IsAllowed(baseline, Component("1.0.0", Claim("Custom")))).IsFalse();
    }

    [Test]
    public async Task Evaluate_WithAllowedDocument_IsNotCountedAsAcknowledged()
    {
        var component = Component("1.0.0", Document(HashA));
        var acknowledged = LicenseBaseline.FromEntries(LicenseBaseline.CreateEntries([component], Policy()));
        var baseline = LicenseBaseline.Compose([acknowledged, LicenseBaseline.FromDocumentHashes([HashA])]);

        var violations = Policy().Evaluate([component], baseline, out var acknowledgedCount);

        await Assert.That(violations).IsEmpty();
        await Assert.That(acknowledgedCount).IsEqualTo(0);
    }

    // Composition.

    [Test]
    public async Task Compose_UnionsDocumentsAndKeepsTheTitle_InAnyOrder()
    {
        var titled = new AllowedLicenseDocument(HashA, [], []) { Title = "Example License" };
        var untitled = new AllowedLicenseDocument(HashA, [], []);
        var other = new AllowedLicenseDocument(HashB, [], []);
        var left = LicenseBaseline.FromEntries([], [untitled, other]);
        var right = LicenseBaseline.FromEntries([], [titled]);

        foreach (var composed in new[] { LicenseBaseline.Compose([left, right]), LicenseBaseline.Compose([right, left]) })
        {
            await Assert.That(composed.AllowedDocuments.Length).IsEqualTo(2);
            await Assert.That(composed.AllowedDocuments[0].Title).IsEqualTo("Example License");
            await Assert.That(composed.AllowedDocuments[1].ContentSha256).IsEqualTo(HashB);
        }
    }

    // Recording.

    [Test]
    public async Task TryCreateDocuments_RecordsOneEntryPerDocumentReferenceAndClaims()
    {
        ScanComponent[] components =
        [
            Component("2.0.0", Document(HashA), Declared(Reference)),
            Component("1.0.0", Document(HashA), Declared(Reference)),
            Component("3.0.0", Document(HashA)),
            Component("4.0.0", Document(HashB)),
        ];

        var created = LicenseBaseline.TryCreateDocuments(components, Policy(), [HashA], [], out var documents, out _);

        await Assert.That(created).IsTrue();
        await Assert.That(documents.Length).IsEqualTo(2);
        await Assert.That(documents[0].DeclaredLicenseReferences).IsEmpty();
        await Assert.That(documents[1].DeclaredLicenseReferences).IsEquivalentTo([Reference]);
        await Assert.That(documents[1].Example).IsEqualTo("pkg:nuget/example@1.0.0");
        await Assert.That(documents[1].Path).IsEqualTo("example_license.txt");
    }

    [Test]
    public async Task TryCreateDocuments_KeepsRecordedEntriesAndTheirText()
    {
        var recorded = new AllowedLicenseDocument(HashA, [], []) { Title = "Example License", Reason = "reviewed", Example = "pkg:nuget/old@1.0.0" };

        var created = LicenseBaseline.TryCreateDocuments([Component("1.0.0", Document(HashA))], Policy(), [HashA], [recorded], out var documents, out _);

        await Assert.That(created).IsTrue();
        await Assert.That(documents).Count().IsEqualTo(1);
        await Assert.That(documents[0]).IsEqualTo(recorded);
    }

    [Test]
    public async Task TryCreateDocuments_WithHashAbsentFromTheReport_Fails()
    {
        var created = LicenseBaseline.TryCreateDocuments([Component("1.0.0", Document(HashA))], Policy(), [HashB], [], out _, out var missing);

        await Assert.That(created).IsFalse();
        await Assert.That(missing).IsEqualTo(HashB);
    }

    [Test]
    public async Task TryCreateDocuments_WithRecordedHashAbsentFromTheReport_KeepsIt()
    {
        var recorded = new AllowedLicenseDocument(HashB, [], []);

        var created = LicenseBaseline.TryCreateDocuments([Component("1.0.0", Document(HashA))], Policy(), [HashB], [recorded], out var documents, out _);

        await Assert.That(created).IsTrue();
        await Assert.That(documents).Count().IsEqualTo(1);
    }

    // Persistence.

    [Test]
    public async Task Serialize_RoundTripsDocumentsAndIsByteStable()
    {
        AllowedLicenseDocument[] documents =
        [
            new(HashB, [], []),
            new(HashA, ["https://example.com/?a=1&b=2"], ["Custom \"quoted\""]) { Title = "例示ライセンス", Reason = "確認済み", Example = "pkg:nuget/example@1.0.0", Path = "license.txt" },
        ];

        var first = LicenseBaseline.Serialize([], "1.0.0", "test", documents);
        var parsed = LicenseBaseline.TryParse(first, out var baseline, out var error);
        var second = LicenseBaseline.Serialize([], "1.0.0", "test", baseline.AllowedDocuments);

        await Assert.That(parsed).IsTrue().Because(error);
        await Assert.That(second).IsEquivalentTo(first);
        await Assert.That(Encoding.UTF8.GetString(first)).Contains("\"title\": \"例示ライセンス\"");
        await Assert.That(Encoding.UTF8.GetString(first)).Contains("https://example.com/?a=1&b=2");
        await Assert.That(baseline.AllowedDocuments[0].Title).IsEqualTo("例示ライセンス");
        await Assert.That(baseline.AllowedDocuments[0].Claims).IsEquivalentTo(["Custom \"quoted\""]);
    }

    [Test]
    public async Task Serialize_WithoutDocuments_OmitsTheProperty()
        => await Assert.That(Encoding.UTF8.GetString(LicenseBaseline.Serialize([], "1.0.0", "test"))).DoesNotContain("allowedLicenseDocuments");

    [Test]
    [Arguments("{}")]
    [Arguments("[{}]")]
    [Arguments("[1]")]
    [Arguments("[{ \"contentSha256\": \"abc\" }]")]
    [Arguments("[{ \"contentSha256\": \"HASH\", \"claims\": \"MIT\" }]")]
    [Arguments("[{ \"contentSha256\": \"HASH\", \"claims\": [1] }]")]
    [Arguments("[{ \"contentSha256\": \"HASH\", \"declaredLicenseReferences\": null }]")]
    public async Task TryParse_WithUnusableDocuments_Fails(string documents)
    {
        var json = $"{{ \"schemaVersion\": 1, \"acknowledged\": [], \"allowedLicenseDocuments\": {documents.Replace("HASH", HashA, StringComparison.Ordinal)} }}";

        var parsed = LicenseBaseline.TryParse(Encoding.UTF8.GetBytes(json), out _, out var error);

        await Assert.That(parsed).IsFalse();
        await Assert.That(error).Contains("allowedLicenseDocuments");
    }

    [Test]
    [Arguments("", false)]
    [Arguments("abc", false)]
    [Arguments("gaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", false)]
    [Arguments("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", true)]
    [Arguments(" AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA ", true)]
    public async Task TryNormalizeHash_AcceptsOnlySha256Hex(string value, bool expected)
    {
        var normalized = AllowedLicenseDocument.TryNormalizeHash(value, out var hash);

        await Assert.That(normalized).IsEqualTo(expected);
        if (expected) await Assert.That(hash).IsEqualTo(HashA);
    }

    private static LicenseAllowPolicy Policy()
    {
        LicenseAllowPolicy.TryCreate(["MIT"], Spdx, out var policy, out _);
        return policy;
    }

    private static bool IsAllowed(LicenseBaseline baseline, ScanComponent component)
        => Policy().Evaluate([component], baseline, out _).Length == 0;

    /// <summary>Records the documents and re-reads the file, so every match is made against what was persisted.</summary>
    private static LicenseBaseline Allow(ScanComponent component, params string[] hashes)
    {
        if (!LicenseBaseline.TryCreateDocuments([component], Policy(), hashes, [], out var documents, out var missing)) throw new InvalidOperationException(missing);
        if (!LicenseBaseline.TryParse(LicenseBaseline.Serialize([], "1.0.0", "test", documents), out var baseline, out var error)) throw new InvalidOperationException(error);
        return baseline;
    }

    private static LicenseCandidate Document(string hash, string normalized = "")
        => new(
            LicenseCandidateSource.PackageArtifact,
            LicenseCandidateKind.License,
            normalized,
            normalized,
            LicenseStatus.Unknown,
            false,
            LicenseCandidateWarnings.None,
            new LicenseEvidence(LicenseEvidenceKind.PackageArtifact, PackageArtifact: new PackageArtifactEvidence("pkg:nuget/example@1.0.0", "example_license.txt", hash, PackageArtifactEvidence.UnclassifiedMatcherId, "test")));

    private static LicenseCandidate Declared(string reference)
        => new(
            LicenseCandidateSource.NuGetRegistry,
            LicenseCandidateKind.Location,
            string.Empty,
            string.Empty,
            LicenseStatus.Unknown,
            false,
            LicenseCandidateWarnings.None,
            new LicenseEvidence(LicenseEvidenceKind.PackageRegistry, DeclaredReference: new DeclaredLicenseReference(DeclaredLicenseReferenceKind.Location, Utf8Slice.FromString(reference))));

    private static LicenseCandidate Claim(string raw)
        => new(LicenseCandidateSource.NuGetRegistry, LicenseCandidateKind.License, raw, string.Empty, LicenseStatus.Unknown, false, LicenseCandidateWarnings.None);

    private static LicenseCandidate Normalized(string license)
        => new(LicenseCandidateSource.NuGetRegistry, LicenseCandidateKind.License, license, license, LicenseStatus.Matched, false, LicenseCandidateWarnings.None);

    private static ScanComponent Component(string version, params LicenseCandidate[] candidates)
        => new(
            "example",
            version,
            default,
            "nuget",
            DependencyType.Direct,
            LicenseStatus.Unknown,
            (Utf8Slice)$"pkg:nuget/example@{version}",
            "example",
            candidates[0],
            candidates[1..]);
}

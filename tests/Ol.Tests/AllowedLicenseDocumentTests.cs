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
    [Arguments(true)]
    [Arguments(false)]
    public async Task Evaluate_WithAddedReference_Fails(bool hadReference)
    {
        var recorded = hadReference ? Component("1.0.0", Document(HashA), Declared(Reference)) : Component("1.0.0", Document(HashA));
        var component = hadReference
            ? Component("2.0.0", Document(HashA), Declared(Reference), Declared("https://example.com/other"))
            : Component("2.0.0", Document(HashA), Declared(Reference));

        await Assert.That(IsAllowed(Allow(recorded, HashA), component)).IsFalse();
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

    // The reconciler reports a failed collection only when no other candidate decides the status, so the component stays ambiguous here.
    [Test]
    public async Task Evaluate_WithCollectionErrorHiddenByAnotherClaim_Fails()
    {
        var failed = Claim(string.Empty) with { Kind = LicenseCandidateKind.Fetch, Status = LicenseStatus.Error };
        var component = Component("1.0.0", Document(HashA), Claim("Custom"), failed) with { Status = LicenseStatus.Ambiguous };

        await Assert.That(IsAllowed(LicenseBaseline.FromDocumentHashes([HashA]), component)).IsFalse();
    }

    [Test]
    [Arguments("GPL-3.0-only; MIT")]
    [Arguments("GPL-3.0-only; Apache-2.0")]
    public async Task Evaluate_WithListingNamingAForbiddenLicense_Fails(string listing)
    {
        var spdx = new SpdxLicenseIndex(["MIT", "GPL-3.0-only", "Apache-2.0"], []);
        var component = Component("1.0.0", Document(HashA), LicenseCandidateFactory.CreateLicenseSet(LicenseCandidateSource.DepsDev, Utf8Slice.FromString(listing), spdx)) with { Status = LicenseStatus.Ambiguous };
        LicenseAllowPolicy.TryCreate(["MIT"], spdx, out var policy, out _);

        await Assert.That(policy.CanAcknowledge(component)).IsTrue();
        await Assert.That(policy.Evaluate([component], LicenseBaseline.FromDocumentHashes([HashA]), out _)).Count().IsEqualTo(1);
    }

    // One member that resolves to nothing leaves the listing an ordinary claim.
    [Test]
    [Arguments("GPL-3.0-only; non-standard", false)]
    [Arguments("non-standard; gpl-3.0-only", false)]
    [Arguments("GPL-3.0-only; Custom OR Other", false)]
    [Arguments("MIT; non-standard", true)]
    public async Task Evaluate_WithListingHoldingAnUnresolvedMember_FailsWhenAnotherIsForbidden(string listing, bool allowed)
    {
        var candidate = LicenseCandidateFactory.CreateLicenseSet(LicenseCandidateSource.DepsDev, Utf8Slice.FromString(listing), Spdx);
        var component = Component("1.0.0", Document(HashA), candidate) with { Status = LicenseStatus.Ambiguous };

        await Assert.That(candidate.Kind).IsEqualTo(LicenseCandidateKind.License);
        await Assert.That(IsAllowed(LicenseBaseline.FromDocumentHashes([HashA]), component)).IsEqualTo(allowed);
    }

    [Test]
    public async Task Evaluate_WithAnotherDocumentThatCouldNotBeRead_Fails()
    {
        await Assert.That(IsAllowed(LicenseBaseline.FromDocumentHashes([HashA]), Component("1.0.0", Document(HashA), Document(string.Empty)))).IsFalse();
    }

    [Test]
    public async Task Evaluate_WithRecordedClaimMissing_Fails()
    {
        var baseline = Allow(Component("1.0.0", Document(HashA), Claim("Custom")), HashA);

        await Assert.That(IsAllowed(baseline, Component("2.0.0", Document(HashA)))).IsFalse();
    }

    [Test]
    [Arguments(LicenseCandidateKind.License, false)]
    [Arguments(LicenseCandidateKind.Id, false)]
    [Arguments(LicenseCandidateKind.Name, false)]
    [Arguments(LicenseCandidateKind.Expression, false)]
    [Arguments(LicenseCandidateKind.Declared, false)]
    [Arguments(LicenseCandidateKind.Concluded, false)]
    [Arguments(LicenseCandidateKind.Unavailable, true)]
    [Arguments(LicenseCandidateKind.Unsupported, true)]
    [Arguments(LicenseCandidateKind.Location, true)]
    public async Task Evaluate_WithNewCandidate_FailsOnlyWhenItsKindStatesALicense(LicenseCandidateKind kind, bool allowed)
    {
        var baseline = Allow(Component("1.0.0", Document(HashA)), HashA);

        await Assert.That(IsAllowed(baseline, Component("2.0.0", Document(HashA), Claim("Custom") with { Kind = kind }))).IsEqualTo(allowed);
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

    // Presentation.

    [Test]
    public async Task Review_GroupsPackagesPerDocumentAndSeparatesWhatIsNotAllowed()
    {
        ScanComponent[] components =
        [
            Component("1.0.0", Document(HashB)),
            Component("2.0.0", Document(HashA), Document(HashA)),
            Component("3.0.0", Document(HashA)),
            Component("4.0.0", Document(HashA), Document(HashB)),
            Component("5.0.0", Document(HashA), Normalized("GPL-3.0-only")),
        ];
        var baseline = LicenseBaseline.FromDocumentHashes([HashA]);

        var review = LicenseDocumentReview.Create(components, Policy().Evaluate(components, baseline, out _), Policy(), baseline);

        await Assert.That(review.AllowedComponentCount).IsEqualTo(2);
        await Assert.That(review.Allowed).Count().IsEqualTo(1);
        await Assert.That(review.Allowed[0].ComponentIndices).IsEquivalentTo([1, 2]);
        await Assert.That(review.NotAllowed).Count().IsEqualTo(1);
        await Assert.That(review.NotAllowed[0].Document.ContentSha256).IsEqualTo(HashB);
        await Assert.That(review.NotAllowed[0].ComponentIndices).IsEquivalentTo([0, 3]);
    }

    [Test]
    public async Task Review_OrdersDocumentsByPackageCount()
    {
        ScanComponent[] components = [Component("1.0.0", Document(HashA)), Component("2.0.0", Document(HashB)), Component("3.0.0", Document(HashB))];

        var review = LicenseDocumentReview.Create(components, Policy().Evaluate(components), Policy(), null);

        await Assert.That(review.NotAllowed[0].Document.ContentSha256).IsEqualTo(HashB);
        await Assert.That(review.NotAllowed[1].Document.ContentSha256).IsEqualTo(HashA);
    }

    [Test]
    public async Task Review_WithForbiddenLicenseBesideTheDocument_DoesNotSuggestAllowingIt()
    {
        ScanComponent[] components = [Component("1.0.0", Document(HashA), Normalized("GPL-3.0-only"))];

        var review = LicenseDocumentReview.Create(components, Policy().Evaluate(components), Policy(), null);

        await Assert.That(review.NotAllowed).IsEmpty();
    }

    [Test]
    public async Task Review_WithOneDocumentUnderDifferentReferencesAndClaims_ListsEach()
    {
        ScanComponent[] components =
        [
            Component("1.0.0", Document(HashA)),
            Component("2.0.0", Document(HashA), Declared(Reference)),
            Component("3.0.0", Document(HashA), Claim("Custom")),
        ];

        var review = LicenseDocumentReview.Create(components, Policy().Evaluate(components), Policy(), null);

        await Assert.That(review.NotAllowed).Count().IsEqualTo(3);
    }

    [Test]
    public async Task Review_WithUnreadDocument_ListsTheComponentApartFromDocumentsToAllow()
    {
        ScanComponent[] components = [Component("1.0.0", Document(HashA), Document(string.Empty), Document(string.Empty)), Component("2.0.0", Document(HashA))];

        var review = LicenseDocumentReview.Create(components, Policy().Evaluate(components), Policy(), null);

        await Assert.That(review.UnreadComponents).IsEquivalentTo([0]);
        await Assert.That(review.NotAllowed).Count().IsEqualTo(1);
        await Assert.That(review.NotAllowed[0].Document.ContentSha256).IsEqualTo(HashA);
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
    [Arguments(true)]
    [Arguments(false)]
    public async Task TryCreateDocuments_WithHashOnlyOnAComponentItCannotAllow_Fails(bool forbidden)
    {
        var blocking = forbidden ? Normalized("GPL-3.0-only") : Claim(string.Empty) with { Kind = LicenseCandidateKind.Fetch, Status = LicenseStatus.Error };

        var created = LicenseBaseline.TryCreateDocuments([Component("1.0.0", Document(HashA), blocking)], Policy(), [HashA], [], out _, out var missing);

        await Assert.That(created).IsFalse();
        await Assert.That(missing).IsEqualTo(HashA);
    }

    [Test]
    public async Task TryCreateDocuments_WithRecordedHashUnderAnotherReference_AddsAnEntry()
    {
        var recorded = new AllowedLicenseDocument(HashA, [], []) { Title = "Kept" };

        LicenseBaseline.TryCreateDocuments([Component("1.0.0", Document(HashA), Declared(Reference))], Policy(), [HashA], [recorded], out var documents, out _);

        await Assert.That(documents).Count().IsEqualTo(2);
        await Assert.That(documents[0].Title).IsEqualTo("Kept");
        await Assert.That(documents[1].DeclaredLicenseReferences).IsEquivalentTo([Reference]);
    }

    [Test]
    public async Task TryCreateDocuments_WithHashOnlyInAnEarlierBaseline_Succeeds()
    {
        var earlier = LicenseBaseline.FromEntries([], [new AllowedLicenseDocument(HashA, [], [])]);

        var created = LicenseBaseline.TryCreateDocuments([], Policy(), [HashA], [], out var documents, out _, earlier);

        await Assert.That(created).IsTrue();
        await Assert.That(documents).IsEmpty();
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
    public async Task TryParse_KeepsEntriesOfOneDocumentWithDifferentReferencesOrClaims()
    {
        AllowedLicenseDocument[] documents = [new(HashA, [], []), new(HashA, [Reference], []), new(HashA, [], ["Custom"]), new(HashA, ["a", "b"], []), new(HashA, ["a\u001fb"], []), new(HashA, ["a"], ["b"])];

        LicenseBaseline.TryParse(LicenseBaseline.Serialize([], "1.0.0", "test", documents), out var baseline, out _);

        await Assert.That(baseline.AllowedDocuments.Length).IsEqualTo(documents.Length);
    }

    [Test]
    [Arguments(new byte[] { 0xE9 })]
    [Arguments(new byte[] { (byte)'\\', (byte)'u', (byte)'d', (byte)'8', (byte)'0', (byte)'0' })]
    public async Task TryParse_WithTextThatIsNotUnicode_Fails(byte[] title)
    {
        byte[] json = [.. Encoding.UTF8.GetBytes($"{{ \"schemaVersion\": 1, \"allowedLicenseDocuments\": [{{ \"contentSha256\": \"{HashA}\", \"title\": \""), .. title, .. "\" }] }"u8];

        await Assert.That(LicenseBaseline.TryParse(json, out _, out var error)).IsFalse();
        await Assert.That(error).IsNotEmpty();
    }

    // Every document here is complete JSON whose later entry would be lost if reading stopped early.
    [Test]
    [Arguments("\"acknowledged\": [\"x\"], \"allowedLicenseDocuments\": [{ \"contentSha256\": \"HASH\" }]")]
    [Arguments("\"acknowledged\": [null], \"allowedLicenseDocuments\": [{ \"contentSha256\": \"HASH\" }]")]
    [Arguments("\"acknowledged\": [{ \"name\": { \"a\": 1 } }], \"allowedLicenseDocuments\": [{ \"contentSha256\": \"HASH\" }]")]
    [Arguments("\"allowedLicenseDocuments\": [{ \"contentSha256\": \"HASH\", \"reason\": [\"x\"] }, { \"contentSha256\": \"HASH\", \"claims\": [\"Custom\"] }]")]
    [Arguments("\"allowedLicenseDocuments\": [{ \"contentSha256\": \"HASH\", \"title\": 1 }]")]
    [Arguments("\"allowedLicenseDocuments\": [{ \"contentSha256\": \"HASH\" }] } trailing {")]
    public async Task TryParse_WithMisplacedValue_FailsInsteadOfDroppingEntries(string properties)
    {
        var json = $"{{ \"schemaVersion\": 1, {properties.Replace("HASH", HashA, StringComparison.Ordinal)} }}";

        await Assert.That(LicenseBaseline.TryParse(Encoding.UTF8.GetBytes(json), out _, out var error)).IsFalse();
        await Assert.That(error).IsNotEmpty();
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

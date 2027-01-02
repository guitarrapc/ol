using System.Buffers;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ol.Core;
using Ol.Core.Licensing;
using Ol.Core.Reporting;

namespace Ol.Tests;

/// <summary>Covers <c>check --fail-on-unconfirmed</c>, which fails a component whose license is acceptable and whose license document is not confirmed.</summary>
/// <remarks>Every rule is paired: what has to fail, and the nearest shape that has to pass.</remarks>
public sealed class UnconfirmedLicenseDocumentTests
{
    private const string Hash = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string OtherHash = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    private static readonly Words Explained = new(0);
    private static readonly SpdxData Spdx = SpdxData.Load(null);

    private readonly record struct Words(int Count);

    // What counts as unconfirmed.

    [Test]
    public async Task Evaluate_EachKindOfDocument_FailsOnlyWhenItIsUnconfirmed()
    {
        await Assert.That(Kind(Component(Declared("MIT"), Document("MIT", Explained)))).IsNull();
        await Assert.That(Kind(Component(Declared("MIT"), Document("MIT", new(4))))).IsEqualTo(LicensePolicyViolationKind.UnconfirmedDocument);
        await Assert.That(Kind(Component(Declared("MIT"), Unidentified()))).IsEqualTo(LicensePolicyViolationKind.UnconfirmedDocument);
        // Another document that is confirmed does not answer for this one.
        await Assert.That(Kind(Component(Declared("MIT"), Document("MIT", Explained), Unidentified("COPYING")))).IsEqualTo(LicensePolicyViolationKind.UnconfirmedDocument);
        // Not measured is neither a finding nor a count of zero.
        await Assert.That(Kind(Component(Declared("MIT"), Document("MIT", null)))).IsEqualTo(LicensePolicyViolationKind.UnmeasuredDocument);
        await Assert.That(Kind(Component(Declared("MIT"), Document("MIT", null), Unidentified("COPYING")))).IsEqualTo(LicensePolicyViolationKind.UnconfirmedDocument);
        // A package without a document has nothing to confirm, and a license resolved from nothing lost its evidence.
        await Assert.That(Kind(Component(Declared("MIT")))).IsNull();
        await Assert.That(Kind(Component() with { License = Utf8Slice.FromString("MIT"), Status = LicenseStatus.Matched })).IsEqualTo(LicensePolicyViolationKind.UnmeasuredDocument);
    }

    [Test]
    [Arguments(DeclaredLicenseReferenceKind.ArtifactPath, "MIT", "docs/LICENSE", true)]
    [Arguments(DeclaredLicenseReferenceKind.ArtifactPath, "MIT", "./LICENSE", false)]
    [Arguments(DeclaredLicenseReferenceKind.InlineText, "MIT", "", true)]
    // An embedded text is not a file, whatever value a report gives it.
    [Arguments(DeclaredLicenseReferenceKind.InlineText, "MIT", "LICENSE", true)]
    // A URL alone names a document. Beside a license in the same claim, or as a URL that SPDX lists, it does not.
    [Arguments(DeclaredLicenseReferenceKind.Location, "", "https://example.com/terms", true)]
    [Arguments(DeclaredLicenseReferenceKind.Location, "MIT", "https://example.com/terms", false)]
    // Words beside the URL that state no license Ol recognizes leave the URL as the only place that says what applies.
    [Arguments(DeclaredLicenseReferenceKind.Location, "Custom Terms", "https://example.com/terms", true)]
    [Arguments(DeclaredLicenseReferenceKind.Location, "MIT AND", "https://example.com/terms", true)]
    [Arguments(DeclaredLicenseReferenceKind.Location, "MIT; Apache-2.0", "https://example.com/terms", true)]
    public async Task Evaluate_DeclaredDocument_FailsOnlyWhenItWasNotRead(DeclaredLicenseReferenceKind kind, string license, string value, bool fails)
    {
        var declared = Declared(license) with { Evidence = new LicenseEvidence(LicenseEvidenceKind.PackageRegistry, DeclaredReference: new DeclaredLicenseReference(kind, Utf8Slice.FromString(value))) };

        var component = Component(Declared("MIT"), declared, Document("MIT", Explained)) with { License = Utf8Slice.FromString("MIT"), Status = LicenseStatus.Matched };

        await Assert.That(Kind(component)).IsEqualTo(fails ? LicensePolicyViolationKind.UnconfirmedDocument : null);
    }

    /// <summary>A document that lost what says it was read, where it is or what was found in it was not measured.</summary>
    [Test]
    public async Task Evaluate_ConfirmedDocumentThatLostAField_IsNotMeasured()
    {
        var document = Document("MIT", Explained);
        LicenseCandidate[] damaged =
        [
            document with { Source = LicenseCandidateSource.None },
            document with { Evidence = document.Evidence with { PackageArtifact = document.Evidence.PackageArtifact! with { Path = string.Empty } } },
            document with { Evidence = document.Evidence with { PackageArtifact = document.Evidence.PackageArtifact! with { Unexplained = null } } },
            document with { Evidence = document.Evidence with { PackageArtifact = null } },
        ];

        await Assert.That(Kind(Component(Declared("MIT"), document))).IsNull();
        foreach (var candidate in damaged)
        {
            var changed = Component(Declared("MIT"), candidate) with { License = Utf8Slice.FromString("MIT"), Status = LicenseStatus.Matched };
            await Assert.That(Kind(changed)).IsEqualTo(LicensePolicyViolationKind.UnmeasuredDocument);
        }
    }

    /// <summary>The same loss in a report file: a confirmed document must not stay confirmed without its source.</summary>
    [Test]
    [Arguments("source")]
    [Arguments("evidence")]
    public async Task ReadReport_ConfirmedDocumentWithoutAField_DoesNotPass(string field)
    {
        var report = CreateReport(Component(Declared("MIT"), Document("MIT", Explained)));
        var candidates = report["components"]![0]!["licenseCandidates"]!.AsArray();
        var document = candidates.Single(candidate => candidate!["evidence"]?["type"]?.GetValue<string>() == "package-artifact")!.AsObject();
        await Assert.That(ScanReportReader.TryRead(Encoding.UTF8.GetBytes(report.ToJsonString()), out var whole, out _)).IsTrue();
        await Assert.That(Policy().Evaluate(whole.Components)).IsEmpty();

        document.Remove(field);

        if (!ScanReportReader.TryRead(Encoding.UTF8.GetBytes(report.ToJsonString()), out var read, out _)) return;
        await Assert.That(Policy().Evaluate(read.Components).Single().Kind).IsEqualTo(LicensePolicyViolationKind.UnmeasuredDocument);
    }

    [Test]
    public async Task Evaluate_WithoutTheOption_IgnoresDocuments()
    {
        ScanComponent[] components = [Component(Declared("MIT"), Unidentified()), Component(Declared("MIT"), Document("MIT", null))];

        await Assert.That(Policy(required: false).Evaluate(components)).IsEmpty();
    }

    [Test]
    public async Task Evaluate_UnacceptableLicense_IsReportedOnceAsTheLicense()
    {
        await Assert.That(Kind(Component(Declared("GPL-3.0-only"), Unidentified()))).IsEqualTo(LicensePolicyViolationKind.NotAllowed);
        await Assert.That(Kind(Component(Unidentified()))).IsEqualTo(LicensePolicyViolationKind.Unknown);
    }

    [Test]
    public async Task Evaluate_OutOfScopeComponent_IsNotAsked()
    {
        var component = Component(Declared("MIT"), Unidentified());

        await Assert.That(Kind(component with { DependencyType = DependencyType.Root })).IsNull();
        await Assert.That(Policy(excluded: "pkg:npm/example").Evaluate([component])).IsEmpty();
    }

    [Test]
    public async Task Evaluate_DevelopmentAllowance_IsCountedOnlyWhenTheComponentPasses()
    {
        ScanComponent[] components = [Component(Declared("GPL-3.0-only"), Unidentified())];
        LicenseAllowPolicy.TryCreate(["MIT"], ["GPL-3.0-only"], [], requiresConfirmedDocuments: true, Spdx.Index, out var policy, out _);

        var violations = policy.Evaluate(components, [DependencyUsage.Development], null, out _, out _, out var allowed);
        // The document is reviewed where the license passes, which for this one is the development allow-list.
        await Assert.That(LicenseBaseline.CreateEntries(components, policy)).IsEmpty();
        await Assert.That(LicenseBaseline.CreateEntries(components, policy, null, [DependencyUsage.Runtime])).IsEmpty();
        var baseline = LicenseBaseline.FromEntries(LicenseBaseline.CreateEntries(components, policy, null, [DependencyUsage.Development]));
        var accepted = policy.Evaluate(components, [DependencyUsage.Development], baseline, out var acknowledged, out _, out var allowedAfter);
        // The same entry does not let the license through where the development allow-list does not apply.
        var runtime = policy.Evaluate(components, [DependencyUsage.Runtime], baseline, out _, out _, out _);

        await Assert.That(violations.Single().Kind).IsEqualTo(LicensePolicyViolationKind.UnconfirmedDocument);
        await Assert.That(allowed).IsEmpty();
        await Assert.That(accepted).IsEmpty();
        await Assert.That(acknowledged).IsEqualTo(1);
        await Assert.That(allowedAfter.Length).IsEqualTo(1);
        await Assert.That(runtime.Single().Kind).IsEqualTo(LicensePolicyViolationKind.NotAllowed);
    }

    /// <summary>A document is accepted only where it is reported, so a rejected license cannot take its documents through in advance.</summary>
    [Test]
    public async Task Baseline_LicenseRejectedForThisUsage_DoesNotRecordItsDocuments()
    {
        ScanComponent[] components = [Component(Declared("MIT"), Document("MIT", new(4)))];
        LicenseAllowPolicy.TryCreate(["Apache-2.0"], ["MIT"], [], requiresConfirmedDocuments: true, Spdx.Index, out var narrow, out _);

        foreach (var usage in new[] { DependencyUsage.Runtime, DependencyUsage.Unknown })
        {
            await Assert.That(narrow.Evaluate(components, [usage], null, out _, out _, out _).Single().Kind).IsEqualTo(LicensePolicyViolationKind.NotAllowed);
            var baseline = LicenseBaseline.FromEntries(LicenseBaseline.CreateEntries(components, narrow, null, [usage]));
            await Assert.That(baseline.Count).IsEqualTo(0);
            // Once the license is allowed, the document is reported for the first time.
            await Assert.That(Policy().Evaluate(components, [usage], baseline, out _, out _, out _).Single().Kind).IsEqualTo(LicensePolicyViolationKind.UnconfirmedDocument);
        }

        await Assert.That(LicenseBaseline.CreateEntries(components, narrow, null, [DependencyUsage.Development]).Length).IsEqualTo(1);
    }

    /// <summary>Nobody read a document the scan did not read, and without its hash a change to it would go unnoticed.</summary>
    [Test]
    [Arguments(DeclaredLicenseReferenceKind.ArtifactPath, "MIT", "docs/LICENSE", "ba05e0fd50d06aeac122de8d1bda7eae53883703246f9969e6736bd25473191b")]
    [Arguments(DeclaredLicenseReferenceKind.InlineText, "MIT", "", "c7052ca17bcb0361cb77d5b50def95113e4ec425c6c26e99623b9617ff35bb0b")]
    [Arguments(DeclaredLicenseReferenceKind.Location, "", "https://example.com/terms", "866409a33f7d774de4394b9c430cdbb9314dc6b80020f744a5aabb83fc14f304")]
    public async Task Baseline_DocumentThatWasNotRead_IsNeitherRecordedNorAccepted(DeclaredLicenseReferenceKind kind, string license, string value, string fingerprint)
    {
        var declared = Declared(license) with { Evidence = new LicenseEvidence(LicenseEvidenceKind.PackageRegistry, DeclaredReference: new DeclaredLicenseReference(kind, Utf8Slice.FromString(value))) };
        var component = Component(Declared("MIT"), declared, Document("MIT", Explained)) with { License = Utf8Slice.FromString("MIT"), Status = LicenseStatus.Matched };
        // Beside a document that can be reviewed, the unread one still keeps the component out.
        var mixed = Component(Declared("MIT"), declared, Unidentified()) with { License = Utf8Slice.FromString("MIT"), Status = LicenseStatus.Matched };

        await Assert.That(Kind(component)).IsEqualTo(LicensePolicyViolationKind.UnconfirmedDocument);
        // A file that states such an entry, as an earlier build wrote it, is not applied.
        await Assert.That(LicenseBaseline.CreateEntries([component], Policy())).IsEmpty();
        await Assert.That(LicenseBaseline.CreateEntries([mixed], Policy())).IsEmpty();
        // The entry that an earlier build of this change wrote for the component is not applied.
        var written = Accept(Component(Declared("MIT"), Unidentified())).Count;
        var entry = LicenseBaseline.CreateEntries([Component(Declared("MIT"), Unidentified())], Policy()).Single() with { Fingerprint = fingerprint };
        await Assert.That(written).IsEqualTo(1);
        await Assert.That(Kind(component, LicenseBaseline.FromEntries([entry]))).IsEqualTo(LicensePolicyViolationKind.UnconfirmedDocument);
    }

    // What a baseline accepts, and when that ends.

    [Test]
    public async Task Baseline_ReviewedDocument_PassesUntilItOrTheLicenseChanges()
    {
        var reviewed = Component(Declared("MIT"), Document("MIT", new(4)), Unidentified("COPYING"));
        var baseline = Accept(reviewed);

        await Assert.That(Kind(reviewed, baseline)).IsNull();
        // The order and repetition of evidence change nothing, and another source of the same license changes nothing either.
        await Assert.That(Kind(Component(Unidentified("COPYING"), Document("MIT", new(4)), Declared("MIT"), Unidentified("COPYING")), baseline)).IsNull();
        // The same bytes are the same document, also when they are measured differently.
        await Assert.That(Kind(Component(Declared("MIT"), Document("MIT", new(9)), Unidentified("COPYING")), baseline)).IsNull();

        ScanComponent[] changed =
        [
            Component(Declared("MIT"), Document("MIT", new(4), hash: OtherHash), Unidentified("COPYING")),
            Component(Declared("MIT"), Document("MIT", new(4)), Unidentified("NOTICE")),
            Component(Declared("MIT"), Document("MIT", new(4)), Unidentified("COPYING", PackageArtifactOrigin.RepositoryFile)),
            Component(Declared("MIT"), Document("MIT", new(4)), Unidentified("COPYING"), Unidentified("LICENSE.txt")),
            Component(Declared("Apache-2.0"), Document("Apache-2.0", new(4)), Unidentified("COPYING")),
            reviewed with { Purl = Utf8Slice.FromString("pkg:npm/example@1.0.1") },
        ];
        foreach (var component in changed) await Assert.That(Kind(component, baseline)).IsEqualTo(LicensePolicyViolationKind.UnconfirmedDocument);
    }

    [Test]
    public async Task Baseline_LicenseAndDocuments_AreAcceptedSeparately()
    {
        var unresolved = Component(Unidentified());
        var listing = Component(SharedText(), Unidentified());

        // An entry from before the option states a status and says nothing about the document.
        var license = LicenseBaseline.FromEntries(LicenseBaseline.CreateEntries([unresolved], Policy(required: false)));
        await Assert.That(Policy(required: false).Evaluate([unresolved], license, out _)).IsEmpty();
        await Assert.That(Kind(unresolved, license)).IsEqualTo(LicensePolicyViolationKind.UnconfirmedDocument);
        await Assert.That(LicenseBaseline.CreateEntries([unresolved], Policy()).Length).IsEqualTo(2);
        await Assert.That(Kind(unresolved, Accept(unresolved))).IsNull();

        // An entry for the document of an allowed component does not accept its license once the allow-list is narrower.
        var documents = LicenseBaseline.FromEntries(LicenseBaseline.CreateEntries([listing], Policy(allowed: ["GPL-3.0-only", "GPL-3.0-or-later"])));
        await Assert.That(Policy(allowed: ["GPL-3.0-only", "GPL-3.0-or-later"]).Evaluate([listing], documents, out _)).IsEmpty();
        await Assert.That(Policy(allowed: ["GPL-3.0-only"]).Evaluate([listing], documents, out _).Single().Kind).IsEqualTo(LicensePolicyViolationKind.Ambiguous);
    }

    [Test]
    public async Task Baseline_WhatCannotBeReviewed_IsNotRecorded()
    {
        ScanComponent[] components =
        [
            Component(Declared("MIT"), Document("MIT", null)),
            Component(Declared("MIT"), Document("MIT", null), Unidentified("COPYING")),
            Component(Declared("MIT"), Unidentified("LICENSE", hash: string.Empty)),
            Component(Declared("GPL-3.0-only"), Unidentified()),
            Component(Declared("MIT"), Document("MIT", Explained)),
            Component(Declared("MIT"), Unidentified()) with { DependencyType = DependencyType.Root },
        ];

        foreach (var component in components) await Assert.That(LicenseBaseline.CreateEntries([component], Policy())).IsEmpty();
    }

    [Test]
    public async Task Baseline_ComposedFiles_RecordOnlyWhatTheEarlierOnesDoNot()
    {
        var unresolved = Component(Unidentified());
        var license = LicenseBaseline.FromEntries(LicenseBaseline.CreateEntries([unresolved], Policy(required: false)));

        var entry = LicenseBaseline.CreateEntries([unresolved], Policy(), license).Single();

        await Assert.That(entry.Documents!.Single()).IsEqualTo(new LicenseBaselineDocument("license_not_recognized", "package", "LICENSE", Hash));
        await Assert.That(LicenseBaseline.CreateEntries([unresolved], Policy(), Accept(unresolved))).IsEmpty();
        var json = LicenseBaseline.Serialize([entry], "0.0.0", "test");
        await Assert.That(LicenseBaseline.TryParse(json, out var parsed, out var error)).IsTrue().Because(error);
        await Assert.That(Kind(unresolved, LicenseBaseline.Compose([license, parsed]))).IsNull();
        // The entry for the document alone leaves the license unresolved.
        await Assert.That(Kind(unresolved, parsed)).IsEqualTo(LicensePolicyViolationKind.Unknown);
    }

    /// <summary>A report that lost or damaged what it says about a document must not pass as one without a finding.</summary>
    [Test]
    [Arguments("{}")]
    [Arguments("[]")]
    [Arguments("""["a",{"b":1}]""")]
    [Arguments("null")]
    [Arguments("0")]
    [Arguments("true")]
    [Arguments("\"\"")]
    public async Task ReadReport_DamagedValue_NeverHidesAnUnconfirmedDocument(string value)
    {
        foreach (var component in new[] { Component(Declared("MIT"), Document("MIT", new(4))), Component(Declared("MIT"), Unidentified()) })
        {
            var source = CreateReport(component).ToJsonString();
            var count = Values(JsonNode.Parse(source)!["components"]![0]!).Count;
            await Assert.That(count).IsGreaterThan(20);
            var failures = new List<string>();
            for (var i = 0; i < count; i++)
            {
                var report = JsonNode.Parse(source)!;
                var changed = Values(report["components"]![0]!)[i];
                var path = changed.GetPath();
                // Zero words is the one value that states there is nothing.
                if (value == "0" && path.EndsWith(".wordCount", StringComparison.Ordinal)) continue;
                changed.ReplaceWith(JsonNode.Parse(value));
                if (!ScanReportReader.TryRead(Encoding.UTF8.GetBytes(report.ToJsonString()), out var read, out _)) continue;
                if (Policy().Evaluate(read.Components).Length == 0) failures.Add(path);
            }

            await Assert.That(failures).IsEmpty();
        }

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

    /// <summary>A report that lost one field must not pass, not even after the baseline is updated from it.</summary>
    /// <remarks>A claim or a list of claims that is absent as a whole looks like a report that never held it, so only fields inside a claim are removed, and not its evidence as a whole.</remarks>
    [Test]
    public async Task ReadReport_MissingField_NeverHidesADocumentThatCannotBeAccepted()
    {
        var unread = Declared("Custom Terms") with { Evidence = new LicenseEvidence(LicenseEvidenceKind.PackageRegistry, DeclaredReference: new DeclaredLicenseReference(DeclaredLicenseReferenceKind.Location, Utf8Slice.FromString("https://example.com/terms"))) };
        ScanComponent[] components =
        [
            Component(unread, Declared("MIT"), Document("MIT", Explained)) with { License = Utf8Slice.FromString("MIT"), Status = LicenseStatus.Matched },
            Component(Declared("MIT"), unread, Document("MIT", Explained)) with { License = Utf8Slice.FromString("MIT"), Status = LicenseStatus.Matched },
            Component(unread) with { Status = LicenseStatus.Unknown },
            Component(unread, Unidentified()) with { Status = LicenseStatus.Unknown },
            // A single document that cannot be accepted, so that nothing beside it keeps the component out.
            Component(Declared("MIT"), Document("MIT", null)),
            Component(Document("MIT", null)),
            Component(Declared("MIT"), Unidentified(hash: "x")),
            Component(Declared("MIT"), Document("MIT", new(4), hash: "x")),
        ];
        var failures = new List<string>();
        foreach (var component in components)
        {
            var source = CreateReport(component).ToJsonString();
            await Assert.That(PassesAfterUpdate(source)).IsFalse();
            var paths = Fields(JsonNode.Parse(source)!["components"]![0]!["licenseCandidates"]!).ToArray();
            await Assert.That(paths.Length).IsGreaterThan(8);
            foreach (var (parent, name) in paths)
            {
                var report = JsonNode.Parse(source)!;
                var owner = Fields(report["components"]![0]!["licenseCandidates"]!).First(field => field.Parent.GetPath() == parent.GetPath() && field.Name == name).Parent;
                owner.Remove(name);
                if (PassesAfterUpdate(report.ToJsonString())) failures.Add($"{parent.GetPath()}.{name}");
            }
        }

        await Assert.That(failures).IsEmpty();

        static bool PassesAfterUpdate(string report)
        {
            if (!ScanReportReader.TryRead(Encoding.UTF8.GetBytes(report), out var read, out _)) return false;
            var baseline = LicenseBaseline.FromEntries(LicenseBaseline.CreateEntries(read.Components, Policy()));
            return Policy().Evaluate(read.Components, baseline, out _).Length == 0;
        }

        static IEnumerable<(JsonObject Parent, string Name)> Fields(JsonNode node)
        {
            if (node is JsonArray array)
            {
                foreach (var item in array) if (item is not null) foreach (var field in Fields(item)) yield return field;
            }
            else if (node is JsonObject value)
            {
                foreach (var pair in value.ToArray())
                {
                    // A claim can have no evidence, so one that lost it looks like one that never had any.
                    if (pair.Key != "evidence") yield return (value, pair.Key);
                    if (pair.Value is not null) foreach (var field in Fields(pair.Value)) yield return field;
                }
            }
        }
    }

    /// <summary>A kind of reference this version does not know is not read as a file of the package.</summary>
    [Test]
    [Arguments("artifact-path", true)]
    [Arguments("bogus", false)]
    [Arguments("", false)]
    public async Task ReadReport_DeclaredReferenceOfAnUnknownKind_IsRejected(string kind, bool reads)
    {
        var declared = Declared("MIT") with { Evidence = new LicenseEvidence(LicenseEvidenceKind.PackageRegistry, DeclaredReference: new DeclaredLicenseReference(DeclaredLicenseReferenceKind.ArtifactPath, Utf8Slice.FromString("LICENSE"))) };
        var report = CreateReport(Component(declared, Document("MIT", Explained)));
        report["components"]![0]!["licenseCandidates"]!.AsArray().Single(candidate => candidate!["evidence"]?["declaredLicenseReferenceKind"] is not null)!["evidence"]!["declaredLicenseReferenceKind"] = kind;

        await Assert.That(ScanReportReader.TryRead(Encoding.UTF8.GetBytes(report.ToJsonString()), out var read, out _)).IsEqualTo(reads);
        if (reads) await Assert.That(Policy().Evaluate(read.Components)).IsEmpty();
    }

    /// <summary>A claim without a status Ol writes is not read as a document Ol could not identify, which a baseline accepts.</summary>
    [Test]
    [Arguments(null)]
    [Arguments("\"matchd\"")]
    [Arguments("7")]
    public async Task ReadReport_DocumentWithoutItsStatus_IsRejected(string? status)
    {
        foreach (var component in new[] { Component(Declared("MIT"), Document("MIT", null)), Component(Declared("MIT"), Unidentified()) })
        {
            var report = CreateReport(component);
            var document = report["components"]![0]!["licenseCandidates"]!.AsArray().Single(candidate => candidate!["source"]!.GetValue<string>() == "package-artifact")!.AsObject();
            // As written, the document Ol could not identify is accepted and the one that was not measured is not.
            await Assert.That(ScanReportReader.TryRead(Encoding.UTF8.GetBytes(report.ToJsonString()), out var whole, out _)).IsTrue();
            await Assert.That(LicenseBaseline.CreateEntries(whole.Components, Policy()).Length).IsEqualTo(component.GetCandidate(1).Status == LicenseStatus.Unknown ? 1 : 0);

            if (status is null) document.Remove("status");
            else document["status"] = JsonNode.Parse(status);

            await Assert.That(ScanReportReader.TryRead(Encoding.UTF8.GetBytes(report.ToJsonString()), out _, out var error)).IsFalse();
            await Assert.That(error).Contains("status");
        }
    }

    /// <summary>Documents that other claims lie between are still the ones a declaration is compared with.</summary>
    [Test]
    public async Task Find_DocumentsApartFromEachOther_AnswerTheDeclarationsBetweenThem()
    {
        LicenseCandidate File(string path) => Declared("MIT") with { Evidence = new LicenseEvidence(LicenseEvidenceKind.PackageRegistry, DeclaredReference: new DeclaredLicenseReference(DeclaredLicenseReferenceKind.ArtifactPath, Utf8Slice.FromString(path))) };
        var component = Component(Document("MIT", Explained, "COPYING"), File("LICENSE"), File("docs/LICENSE"), File("COPYING"), Document("MIT", Explained, "LICENSE"));

        await Assert.That(UnconfirmedLicenseDocuments.Find(component)).IsEquivalentTo([new UnconfirmedLicenseDocument(2, UnconfirmedDocumentKind.FileNotCollected)]);
    }

    [Test]
    [Arguments("x")]
    [Arguments("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [Arguments("gaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public async Task Baseline_DocumentWithoutAUsableHash_IsNotRecorded(string hash)
    {
        await Assert.That(LicenseBaseline.CreateEntries([Component(Declared("MIT"), Unidentified(hash: hash))], Policy())).IsEmpty();
        await Assert.That(LicenseBaseline.CreateEntries([Component(Declared("MIT"), Unidentified(hash: Hash.ToUpperInvariant()))], Policy()).Length).IsEqualTo(1);
    }

    [Test]
    public async Task Check_FailOnUnconfirmed_StopsUntilTheDocumentsAreAccepted()
    {
        var directory = Directory.CreateTempSubdirectory("ol-unconfirmed-").FullName;
        try
        {
            var mit = File.ReadAllText(FindLicense());
            var packages = new JsonObject { [""] = new JsonObject { ["name"] = "app", ["version"] = "1.0.0", ["dependencies"] = new JsonObject { ["plain"] = "1.0.0", ["added"] = "1.0.0", ["other"] = "1.0.0", ["none"] = "1.0.0" } } };
            Install("plain", mit);
            Install("added", "Commercial use is prohibited.\n\n" + mit);
            Install("other", "All terms are in the agreement.");
            Install("none", null);
            var input = Path.Combine(directory, "package-lock.json");
            File.WriteAllText(input, new JsonObject { ["name"] = "app", ["version"] = "1.0.0", ["lockfileVersion"] = 3, ["packages"] = packages }.ToJsonString());
            var report = Path.Combine(directory, "report.json");
            var baseline = Path.Combine(directory, "baseline.json");
            var sarif = Path.Combine(directory, "result.sarif");
            await ScanAsync("--skip-evidence-packages", "pkg:npm/");

            var permissive = await CheckAsync(report);
            var strict = await CheckAsync(report, "--fail-on-unconfirmed", "--sarif", sarif);
            var markdown = await CheckAsync(report, "--fail-on-unconfirmed", "--format", "markdown");
            var updated = await CheckAsync(report, "--fail-on-unconfirmed", "--baseline", baseline, "--update-baseline");
            var accepted = await CheckAsync(report, "--fail-on-unconfirmed", "--baseline", baseline);

            await Assert.That(permissive.ExitCode).IsEqualTo(0).Because(permissive.Stdout + permissive.Stderr);
            await Assert.That(permissive.Stdout).DoesNotContain("Without a license document");
            await Assert.That(strict.ExitCode).IsEqualTo(2).Because(strict.Stdout + strict.Stderr);
            await Assert.That(strict.Stdout).Contains("Without a license document that Ol read: 1 component.");
            await Assert.That(Rows(strict.Stdout)).Contains("added|1.0.0|npm|pkg:npm/added@1.0.0|MIT|license document is not confirmed|license_text_not_explained|LICENSE:1|-");
            await Assert.That(Rows(strict.Stdout)).Contains("other|1.0.0|npm|pkg:npm/other@1.0.0|MIT|license document is not confirmed|license_not_recognized|LICENSE|-");
            await Assert.That(strict.Stdout).Contains("License check failed: 2 violations.");
            var results = JsonNode.Parse(File.ReadAllText(sarif))!["runs"]![0]!["results"]!.AsArray();
            await Assert.That(results.Select(result => result!["ruleId"]!.GetValue<string>())).IsEquivalentTo(["OL0007", "OL0007"]);
            await Assert.That(results[0]!["message"]!["text"]!.GetValue<string>()).IsEqualTo("pkg:npm/added@1.0.0: license document is not confirmed (LICENSE:1)");
            await Assert.That(markdown.ExitCode).IsEqualTo(2);
            await Assert.That(markdown.Stdout).Contains("| Without a license document that Ol read | 1 |");
            await Assert.That(markdown.Stdout).Contains("| license document is not confirmed | license_text_not_explained | LICENSE:1 |");
            await Assert.That(updated.ExitCode).IsEqualTo(0).Because(updated.Stdout + updated.Stderr);
            await Assert.That(accepted.ExitCode).IsEqualTo(0);
            await Assert.That(accepted.Stdout).Contains("Acknowledged by baseline: 2 components.");

            // A report that did not look for unexplained text, as an older version writes it, is inconclusive.
            var older = JsonNode.Parse(File.ReadAllText(report))!;
            foreach (var candidate in older["components"]!.AsArray().SelectMany(component => component!["licenseCandidates"]!.AsArray())) candidate!["evidence"]!.AsObject().Remove("unexplained");
            var olderReport = Path.Combine(directory, "older.json");
            File.WriteAllText(olderReport, older.ToJsonString());
            var unmeasured = await CheckAsync(olderReport, "--fail-on-unconfirmed", "--exclude-packages", "pkg:npm/other");
            await Assert.That(unmeasured.ExitCode).IsEqualTo(3).Because(unmeasured.Stdout);
            await Assert.That(Rows(unmeasured.Stdout)).Contains("plain|1.0.0|npm|pkg:npm/plain@1.0.0|MIT|license document was not measured|license_text_not_measured|LICENSE|-");

            // With the only components that have a document excluded, the report still holds documents, and the result says which is missing.
            var scoped = await CheckAsync(report, "--fail-on-unconfirmed", "--exclude-packages", "pkg:npm/plain,pkg:npm/added,pkg:npm/other");
            await Assert.That(scoped.ExitCode).IsEqualTo(3).Because(scoped.Stdout);
            await Assert.That(scoped.Stdout).Contains("no component in policy scope has a license document that Ol read");
            // Excluding everything is a statement of scope by the caller and passes, as it does without the option.
            var nothing = await CheckAsync(report, "--fail-on-unconfirmed", "--exclude-packages", "pkg:npm/");
            await Assert.That(nothing.ExitCode).IsEqualTo(0).Because(nothing.Stdout);
            await Assert.That(nothing.Stdout).Contains("License check passed: 0 components satisfy the allow-list.");

            // A claim without its source, or a declared reference without its kind, is not a report Ol wrote.
            foreach (var field in new[] { "source", "declaredLicenseReferenceKind" })
            {
                var damaged = JsonNode.Parse(File.ReadAllText(report))!;
                var first = damaged["components"]!.AsArray().First(component => component!["name"]!.GetValue<string>() == "other")!["licenseCandidates"]![0]!.AsObject();
                first["evidence"]!["declaredLicenseReferenceKind"] = "location";
                first["evidence"]!["declaredLicenseReference"] = "https://example.com/terms";
                (field == "source" ? first : first["evidence"]!.AsObject()).Remove(field);
                var damagedReport = Path.Combine(directory, "damaged.json");
                File.WriteAllText(damagedReport, damaged.ToJsonString());
                var rejected = await CheckAsync(damagedReport, "--fail-on-unconfirmed", "--baseline", Path.Combine(directory, "damaged-baseline.json"), "--update-baseline");
                await Assert.That(rejected.ExitCode).IsEqualTo(1).Because(rejected.Stdout);
                await Assert.That(rejected.Stderr).Contains("license candidate");
                await Assert.That(File.Exists(Path.Combine(directory, "damaged-baseline.json"))).IsFalse();
            }

            // So is one for which ol read no document at all.
            await ScanAsync("--no-external-evidence");
            var unread = await CheckAsync(report, "--fail-on-unconfirmed", "--sarif", sarif);
            var unreadMarkdown = await CheckAsync(report, "--fail-on-unconfirmed", "--format", "markdown");
            await Assert.That(unread.ExitCode).IsEqualTo(3).Because(unread.Stdout);
            await Assert.That(unread.Stdout).Contains("Without a license document that Ol read: 4 components.");
            await Assert.That(unread.Stdout).Contains("License check incomplete: no component in policy scope has a license document that Ol read");
            await Assert.That(unread.Stdout).DoesNotContain("License check passed");
            await Assert.That(JsonNode.Parse(File.ReadAllText(sarif))!["runs"]![0]!["properties"]!["inconclusive"]!["reason"]!.GetValue<string>()).IsEqualTo("no_license_document_read");
            await Assert.That(unreadMarkdown.ExitCode).IsEqualTo(3);
            await Assert.That(unreadMarkdown.Stdout).Contains("| Result | inconclusive |");
            await Assert.That((await CheckAsync(report)).ExitCode).IsEqualTo(0);

            void Install(string name, string? document)
            {
                packages["node_modules/" + name] = new JsonObject { ["version"] = "1.0.0", ["resolved"] = $"https://registry.npmjs.org/{name}/-/{name}-1.0.0.tgz", ["license"] = "MIT" };
                var installed = Directory.CreateDirectory(Path.Combine(directory, "node_modules", name)).FullName;
                if (document is not null) File.WriteAllText(Path.Combine(installed, "LICENSE"), document);
            }

            async Task ScanAsync(params string[] evidence)
            {
                var scan = await RunOlAsync(["scan", "--input", input, "--cache-dir", Path.Combine(directory, "cache"), "--format", "json", "--quiet", .. evidence]);
                await Assert.That(scan.ExitCode).IsEqualTo(0).Because(scan.Stderr);
                File.WriteAllText(report, scan.Stdout);
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }

        static Task<(int ExitCode, string Stdout, string Stderr)> CheckAsync(string report, params string[] arguments)
            => RunOlAsync(["check", "--report", report, "--allow-licenses", "MIT", .. arguments]);
    }

    private static string FindLicense([System.Runtime.CompilerServices.CallerFilePath] string source = "")
        => Path.Combine(Path.GetDirectoryName(source)!, "..", "..", "LICENSE.md");

    private static LicensePolicyViolationKind? Kind(ScanComponent component, LicenseBaseline? baseline = null)
    {
        var violations = Policy().Evaluate([component], baseline, out _);
        return violations.Length == 0 ? null : violations.Single().Kind;
    }

    private static LicenseBaseline Accept(ScanComponent component) => LicenseBaseline.FromEntries(LicenseBaseline.CreateEntries([component], Policy()));

    private static LicenseAllowPolicy Policy(bool required = true, string[]? allowed = null, string? excluded = null)
    {
        if (!LicenseAllowPolicy.TryCreate(allowed ?? ["MIT", "Apache-2.0"], [], excluded is null ? [] : [excluded], required, Spdx.Index, out var policy, out var error)) throw new InvalidOperationException(error);
        return policy;
    }

    private static ScanComponent Component(params LicenseCandidate[] candidates)
    {
        var component = new ScanComponent(Utf8Slice.FromString("example"), Utf8Slice.FromString("1.0.0"), default, "npm", DependencyType.Direct, LicenseStatus.Unknown, Utf8Slice.FromString("pkg:npm/example@1.0.0"), default, default, [], LicenseCandidateWarnings.None);
        foreach (var candidate in candidates) component = LicenseReconciler.AddCandidate(component, candidate);
        return component;
    }

    private static LicenseCandidate Declared(string license)
        => LicenseCandidateFactory.Create(LicenseCandidateSource.PackageRegistry, LicenseCandidateKind.License, Utf8Slice.FromString(license), Spdx.Index, new LicenseEvidence(LicenseEvidenceKind.PackageRegistry));

    private static LicenseCandidate Document(string license, Words? unexplained, string path = "LICENSE", string hash = Hash)
        => LicenseCandidateFactory.CreateFromDocument(license, Ol.Core.Spdx.SpdxLicenseTextMatchKind.Template, Spdx.Index, Evidence(path, hash, PackageArtifactOrigin.Package, unexplained));

    private static LicenseCandidate SharedText()
        => LicenseCandidateFactory.CreateFromDocument("GPL-3.0-only; GPL-3.0-or-later", Ol.Core.Spdx.SpdxLicenseTextMatchKind.SharedTemplate, Spdx.Index, Evidence("COPYING", Hash, PackageArtifactOrigin.Package, Explained));

    private static LicenseCandidate Unidentified(string path = "LICENSE", PackageArtifactOrigin origin = PackageArtifactOrigin.Package, string hash = Hash)
        => new(LicenseCandidateSource.PackageArtifact, LicenseCandidateKind.License, default, default, LicenseStatus.Unknown, false, LicenseCandidateWarnings.SourceLicenseNotRecognized, Evidence(path, hash, origin, null));

    private static LicenseEvidence Evidence(string path, string hash, PackageArtifactOrigin origin, Words? unexplained)
        => new(LicenseEvidenceKind.PackageArtifact, PackageArtifact: new PackageArtifactEvidence("pkg:npm/example@1.0.0", path, hash, "spdx-template", "test", Origin: origin,
            Unexplained: unexplained is { } value ? new Ol.Core.Spdx.UnexplainedLicenseText(value.Count, value.Count == 0 ? 0 : 1, value.Count == 0 ? string.Empty : "No use.") : null));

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

    private static string[] Rows(string output)
        => [.. output.Split('\n').Select(line => string.Join('|', line.Split("  ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)))];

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

using System.Buffers;
using System.Text.Json;
using Ol.Core;
using Ol.Core.GitHub;
using Ol.Core.Licensing;
using Ol.Core.PackageManagers;
using Ol.Internals;

namespace Ol.Tests;

public sealed class PackageArtifactEvidenceTests
{
    [Test]
    public async Task Create_LicenseDocument_RetainsLogicalProvenanceAndContentHash()
    {
        var evidence = PackageArtifactEvidence.Create(
            "pkg:nuget/System.Buffers@4.5.1",
            "LICENSE.TXT",
            "license body"u8,
            "3.28.0");

        await Assert.That(evidence.Artifact).IsEqualTo("pkg:nuget/System.Buffers@4.5.1");
        await Assert.That(evidence.Path).IsEqualTo("LICENSE.TXT");
        await Assert.That(evidence.ContentSha256).IsEqualTo("debcd294116433fd2825a64970bf1ea069ebad9fcc77fd36b6ccc7d3f6148b49");
        await Assert.That(evidence.Matcher).IsEqualTo("spdx-template");
        await Assert.That(evidence.CorpusVersion).IsEqualTo("3.28.0");
        await Assert.That(LicenseCandidateSource.PackageArtifact.ToUtf8().ToArray()).IsEquivalentTo("package-artifact"u8.ToArray());
        await Assert.That(LicenseCandidateIdentifiers.ParseSource("package-artifact"u8)).IsEqualTo(LicenseCandidateSource.PackageArtifact);
    }

    [Test]
    public async Task RenderJson_PackageArtifactEvidence_WritesAuditableFieldsWithoutLocalPath()
    {
        var artifact = PackageArtifactEvidence.Create("pkg:nuget/System.Buffers@4.5.1", "LICENSE.TXT", "license body"u8, "3.28.0");
        var candidate = new LicenseCandidate(
            LicenseCandidateSource.PackageArtifact,
            LicenseCandidateKind.License,
            default,
            Utf8Slice.FromOwnedBytes("MIT"u8.ToArray()),
            LicenseStatus.Matched,
            false,
            LicenseCandidateWarnings.None,
            new LicenseEvidence(LicenseEvidenceKind.PackageArtifact, PackageArtifact: artifact));
        var component = new ScanComponent(
            Utf8Slice.FromOwnedBytes("System.Buffers"u8.ToArray()),
            Utf8Slice.FromOwnedBytes("4.5.1"u8.ToArray()),
            Utf8Slice.FromOwnedBytes("MIT"u8.ToArray()),
            "nuget",
            DependencyType.Transitive,
            LicenseStatus.Matched,
            Utf8Slice.FromOwnedBytes("pkg:nuget/System.Buffers@4.5.1"u8.ToArray()),
            default,
            candidate,
            []);
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            ReportRenderer.WriteJson(
                writer,
                new DependencyInventory(default, [], [component], [], []),
                [component],
                SpdxData.Load(null),
                new PackageArtifactCollectionSummary(2, 3, 1),
                new DeclaredGitHubFileArtifactCollectionSummary(4, 5, 6, 7, 8, 9, 10),
                new PackageMetadataSummary(0, 0, 0, 0, 0, 0, 0, 0, 1, 0),
                new SourceRepositorySummary(0, 0, 0, 0, 0, 0, "none", 1, 0),
                new ScanReportScope(true, null, 0, 0));
        }

        using var report = JsonDocument.Parse(buffer.WrittenMemory);
        var evidence = report.RootElement.GetProperty("components")[0].GetProperty("licenseCandidates")[0].GetProperty("evidence");
        var metadata = report.RootElement.GetProperty("metadata");
        var packageArtifacts = metadata.GetProperty("packageArtifacts");
        await Assert.That(packageArtifacts.GetProperty("targetCount").GetInt32()).IsEqualTo(2);
        await Assert.That(packageArtifacts.GetProperty("documentCount").GetInt32()).IsEqualTo(3);
        await Assert.That(packageArtifacts.GetProperty("matchedCount").GetInt32()).IsEqualTo(1);
        var declaredGitHubFiles = metadata.GetProperty("declaredGitHubFiles");
        await Assert.That(declaredGitHubFiles.GetProperty("targetCount").GetInt32()).IsEqualTo(4);
        await Assert.That(declaredGitHubFiles.GetProperty("githubRequestCount").GetInt32()).IsEqualTo(5);
        await Assert.That(declaredGitHubFiles.GetProperty("cacheHitCount").GetInt32()).IsEqualTo(6);
        await Assert.That(declaredGitHubFiles.GetProperty("cacheMissCount").GetInt32()).IsEqualTo(7);
        await Assert.That(declaredGitHubFiles.GetProperty("documentCount").GetInt32()).IsEqualTo(8);
        await Assert.That(declaredGitHubFiles.GetProperty("matchedCount").GetInt32()).IsEqualTo(9);
        await Assert.That(declaredGitHubFiles.GetProperty("fetchErrorCount").GetInt32()).IsEqualTo(10);
        await Assert.That(evidence.GetProperty("type").GetString()).IsEqualTo("package-artifact");
        await Assert.That(evidence.GetProperty("artifact").GetString()).IsEqualTo("pkg:nuget/System.Buffers@4.5.1");
        await Assert.That(evidence.GetProperty("path").GetString()).IsEqualTo("LICENSE.TXT");
        await Assert.That(evidence.GetProperty("contentSha256").GetString()).IsEqualTo(artifact.ContentSha256);
        await Assert.That(evidence.GetProperty("matcher").GetString()).IsEqualTo("spdx-template");
        await Assert.That(evidence.GetProperty("corpusVersion").GetString()).IsEqualTo("3.28.0");
        await Assert.That(buffer.WrittenSpan.IndexOf("C:\\"u8)).IsEqualTo(-1);
    }

    /// <summary>
    /// <c>check</c> explains a report without the package on disk, so the declaration a collector followed
    /// has to survive the report for a read file not to be reported as not collected.
    /// </summary>
    [Test]
    [Arguments("LICENSE.txt", PackageArtifactOrigin.Package)]
    [Arguments("", PackageArtifactOrigin.Package)]
    [Arguments("", PackageArtifactOrigin.RepositoryFile)]
    public async Task RenderJson_DeclaredPath_SurvivesTheReport(string declaredPath, PackageArtifactOrigin origin)
    {
        var candidate = new LicenseCandidate(
            LicenseCandidateSource.PackageArtifact,
            LicenseCandidateKind.License,
            default,
            default,
            LicenseStatus.Unknown,
            false,
            LicenseCandidateWarnings.SourceLicenseNotRecognized,
            new LicenseEvidence(LicenseEvidenceKind.PackageArtifact, PackageArtifact: PackageArtifactEvidence.Create("pkg:pypi/example@1.0.0", "licenses/LICENSE.txt", "text"u8, "3.28.0", declaredPath: declaredPath) with { Origin = origin }));
        var component = new ScanComponent(
            Utf8Slice.FromString("example"),
            Utf8Slice.FromString("1.0.0"),
            default,
            "pypi",
            DependencyType.Direct,
            LicenseStatus.Unknown,
            Utf8Slice.FromString("pkg:pypi/example@1.0.0"),
            default,
            candidate,
            []);
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            ReportRenderer.WriteJson(
                writer,
                new DependencyInventory(default, [], [component], [], []),
                [component],
                SpdxData.Load(null),
                default,
                default,
                new PackageMetadataSummary(0, 0, 0, 0, 0, 0, 0, 0, 1, 0),
                new SourceRepositorySummary(0, 0, 0, 0, 0, 0, "none", 1, 0),
                new ScanReportScope(true, null, 0, 0));
        }

        using var json = JsonDocument.Parse(buffer.WrittenMemory);
        var evidence = json.RootElement.GetProperty("components")[0].GetProperty("licenseCandidates")[0].GetProperty("evidence");
        await Assert.That(evidence.TryGetProperty("declaredPath", out var written)).IsEqualTo(declaredPath.Length != 0);
        if (declaredPath.Length != 0) await Assert.That(written.GetString()).IsEqualTo(declaredPath);

        await Assert.That(Ol.Core.Reporting.ScanReportReader.TryRead(buffer.WrittenSpan.ToArray(), out var report, out _)).IsTrue();
        var restored = report.Components[0].GetCandidate(0).Evidence.PackageArtifact!;
        await Assert.That(restored.Path).IsEqualTo("licenses/LICENSE.txt");
        await Assert.That(restored.DeclaredPath).IsEqualTo(declaredPath);
        // The origin is written only when the document did not come from the package, so earlier reports read the same.
        await Assert.That(evidence.TryGetProperty("origin", out var writtenOrigin)).IsEqualTo(origin == PackageArtifactOrigin.RepositoryFile);
        if (origin == PackageArtifactOrigin.RepositoryFile) await Assert.That(writtenOrigin.GetString()).IsEqualTo("repository-file");
        await Assert.That(restored.Origin).IsEqualTo(origin);
    }
}

using System.Text;
using Ol.Core;
using Ol.Core.Licensing;
using Ol.Core.PackageManagers;
using Ol.Core.Spdx;

namespace Ol.Tests;

public sealed class NuGetRestoreArtifactCollectorTests
{
    [Test]
    public async Task Collect_RestoredPackageLicenseText_AddsMatchedArtifactEvidence()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ol-nuget-artifact-{Guid.NewGuid():N}");
        try
        {
            var packageRoot = Path.Combine(root, "packages");
            var packageDirectory = Path.Combine(packageRoot, "system.buffers", "4.5.1");
            Directory.CreateDirectory(packageDirectory);
            await File.WriteAllTextAsync(Path.Combine(packageDirectory, "LICENSE.TXT"), "MIT License", Encoding.UTF8);
            var assetsPath = Path.Combine(root, "project.assets.json");
            await File.WriteAllTextAsync(assetsPath, CreateAssets(packageRoot, "System.Buffers/4.5.1", "system.buffers/4.5.1"), Encoding.UTF8);
            var spdx = new SpdxLicenseIndex(["MIT"], []);
            var matcher = new SpdxLicenseTextMatcher("test-corpus", [new("MIT", "MIT License")]);
            var components = new[] { CreateComponent(spdx, "System.Buffers", "4.5.1") };

            var result = NuGetRestoreArtifactCollector.Collect(assetsPath, components, matcher, spdx);

            await Assert.That(result.Summary.TargetCount).IsEqualTo(1);
            await Assert.That(result.Summary.DocumentCount).IsEqualTo(1);
            await Assert.That(result.Summary.MatchedCount).IsEqualTo(1);
            await Assert.That(result.Components[0].Status).IsEqualTo(LicenseStatus.Matched);
            await Assert.That(result.Components[0].License.ToString()).IsEqualTo("MIT");
            var candidate = result.Components[0].GetCandidate(result.Components[0].CandidateCount - 1);
            await Assert.That(candidate.Source).IsEqualTo(LicenseCandidateSource.PackageArtifact);
            await Assert.That(candidate.Evidence.PackageArtifact!.Artifact).IsEqualTo("pkg:nuget/System.Buffers@4.5.1");
            await Assert.That(candidate.Evidence.PackageArtifact.Path).IsEqualTo("LICENSE.TXT");
            await Assert.That(candidate.Evidence.PackageArtifact.CorpusVersion).IsEqualTo("test-corpus");
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task Collect_NuspecLicenseFile_UsesDeclaredNestedPath()
    {
        var root = CreateTemporaryRoot();
        try
        {
            var (assetsPath, packageDirectory) = await CreateRestoredPackageAsync(root);
            Directory.CreateDirectory(Path.Combine(packageDirectory, "legal"));
            await File.WriteAllTextAsync(Path.Combine(packageDirectory, "legal", "terms.md"), "MIT License", Encoding.UTF8);
            await File.WriteAllTextAsync(
                Path.Combine(packageDirectory, "system.buffers.nuspec"),
                """<package><metadata><license type="file">legal/terms.md</license></metadata></package>""",
                Encoding.UTF8);
            var (spdx, matcher, components) = CreateCollectionInputs();

            var result = NuGetRestoreArtifactCollector.Collect(assetsPath, components, matcher, spdx);

            var evidence = result.Components[0].GetCandidate(result.Components[0].CandidateCount - 1).Evidence.PackageArtifact!;
            await Assert.That(evidence.Path).IsEqualTo("legal/terms.md");
            await Assert.That(result.Summary.DocumentCount).IsEqualTo(1);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task Collect_UnrecognizedLicenseText_RetainsUnknownHashedEvidence()
    {
        var root = CreateTemporaryRoot();
        try
        {
            var (assetsPath, packageDirectory) = await CreateRestoredPackageAsync(root);
            await File.WriteAllTextAsync(Path.Combine(packageDirectory, "LICENSE"), "custom terms", Encoding.UTF8);
            var (spdx, matcher, components) = CreateCollectionInputs();

            var result = NuGetRestoreArtifactCollector.Collect(assetsPath, components, matcher, spdx);

            var candidate = result.Components[0].GetCandidate(result.Components[0].CandidateCount - 1);
            await Assert.That(candidate.Status).IsEqualTo(LicenseStatus.Unknown);
            await Assert.That(candidate.Warnings).IsEqualTo(LicenseCandidateWarnings.SourceLicenseNotDetected);
            await Assert.That(candidate.Evidence.PackageArtifact!.ContentSha256).Length().IsEqualTo(64);
            await Assert.That(result.Summary.MatchedCount).IsEqualTo(0);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task Collect_LibraryPathOutsidePackageRoot_DoesNotReadDocument()
    {
        var root = CreateTemporaryRoot();
        try
        {
            var packageRoot = Path.Combine(root, "packages");
            Directory.CreateDirectory(packageRoot);
            await File.WriteAllTextAsync(Path.Combine(root, "LICENSE"), "MIT License", Encoding.UTF8);
            var assetsPath = Path.Combine(root, "project.assets.json");
            await File.WriteAllTextAsync(assetsPath, CreateAssets(packageRoot, "System.Buffers/4.5.1", "../"), Encoding.UTF8);
            var (spdx, matcher, components) = CreateCollectionInputs();

            var result = NuGetRestoreArtifactCollector.Collect(assetsPath, components, matcher, spdx);

            await Assert.That(result.Summary).IsEqualTo(default(NuGetArtifactCollectionSummary));
            await Assert.That(result.Components[0].CandidateCount).IsEqualTo(1);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task Collect_LicenseDocumentOverMatcherLimit_DoesNotReadDocument()
    {
        var root = CreateTemporaryRoot();
        try
        {
            var (assetsPath, packageDirectory) = await CreateRestoredPackageAsync(root);
            await File.WriteAllTextAsync(Path.Combine(packageDirectory, "LICENSE"), "MIT License", Encoding.UTF8);
            var spdx = new SpdxLicenseIndex(["MIT"], []);
            var matcher = new SpdxLicenseTextMatcher("test-corpus", [new("MIT", "MIT License")], maximumTextBytes: 4);
            var components = new[] { CreateComponent(spdx, "System.Buffers", "4.5.1") };

            var result = NuGetRestoreArtifactCollector.Collect(assetsPath, components, matcher, spdx);

            await Assert.That(result.Summary.TargetCount).IsEqualTo(1);
            await Assert.That(result.Summary.DocumentCount).IsEqualTo(0);
            await Assert.That(result.Components[0].GetCandidate(1).Evidence.PackageArtifact!.ContentSha256).IsEmpty();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    [Arguments("dotnet_library_license.txt")]
    [Arguments("License-Stable.rtf")]
    [Arguments("vendor-licence.md")]
    public async Task Collect_NonStandardLicenseName_RecordsHashWithoutClassifying(string fileName)
    {
        var root = CreateTemporaryRoot();
        try
        {
            var (assetsPath, packageDirectory) = await CreateRestoredPackageAsync(root);
            // A bundled third-party license is exactly what such a name may hold, so a text SPDX knows must not resolve it.
            await File.WriteAllTextAsync(Path.Combine(packageDirectory, fileName), "MIT License", Encoding.UTF8);
            var (spdx, matcher, components) = CreateCollectionInputs();

            var result = NuGetRestoreArtifactCollector.Collect(assetsPath, components, matcher, spdx);

            var candidate = result.Components[0].GetCandidate(result.Components[0].CandidateCount - 1);
            await Assert.That(result.Summary).IsEqualTo(new NuGetArtifactCollectionSummary(1, 1, 0));
            await Assert.That(result.Components[0].Status).IsEqualTo(LicenseStatus.Unknown);
            await Assert.That(candidate.Evidence.PackageArtifact!.Path).IsEqualTo(fileName);
            await Assert.That(candidate.Evidence.PackageArtifact.ContentSha256).Length().IsEqualTo(64);
            await Assert.That(candidate.Evidence.PackageArtifact.IsUnclassified).IsTrue();
            await Assert.That(candidate.Warnings).IsEqualTo(LicenseCandidateWarnings.None);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    [Arguments("license.js", "module.exports = 1", 3)]
    [Arguments("LICENSE.MIT", "MIT License", 2)]
    public async Task Collect_ConventionalNameWithoutDocumentExtension_ReadsTheNamedDocumentUnlessItMatched(string fileName, string content, int candidateCount)
    {
        var root = CreateTemporaryRoot();
        try
        {
            var (assetsPath, packageDirectory) = await CreateRestoredPackageAsync(root);
            await File.WriteAllTextAsync(Path.Combine(packageDirectory, fileName), content, Encoding.UTF8);
            await File.WriteAllTextAsync(Path.Combine(packageDirectory, "a-vendor-license.txt"), "terms", Encoding.UTF8);
            var (spdx, matcher, components) = CreateCollectionInputs();

            var result = NuGetRestoreArtifactCollector.Collect(assetsPath, components, matcher, spdx);

            await Assert.That(result.Components[0].CandidateCount).IsEqualTo(candidateCount);
            await Assert.That(result.Components[0].GetCandidate(1).Evidence.PackageArtifact!.Path).IsEqualTo(fileName);
            if (candidateCount == 3) await Assert.That(result.Components[0].GetCandidate(2).Evidence.PackageArtifact!.IsUnclassified).IsTrue();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    [Arguments("LICENSE")]
    [Arguments("vendor-license.pdf")]
    public async Task Collect_DocumentThatCannotBeRead_RecordsItWithoutAHash(string fileName)
    {
        var root = CreateTemporaryRoot();
        try
        {
            var (assetsPath, packageDirectory) = await CreateRestoredPackageAsync(root);
            await File.WriteAllBytesAsync(Path.Combine(packageDirectory, fileName), []);
            var (spdx, matcher, components) = CreateCollectionInputs();

            var result = NuGetRestoreArtifactCollector.Collect(assetsPath, components, matcher, spdx);

            var evidence = result.Components[0].GetCandidate(result.Components[0].CandidateCount - 1).Evidence.PackageArtifact!;
            await Assert.That(result.Summary).IsEqualTo(new NuGetArtifactCollectionSummary(1, 0, 0));
            await Assert.That(evidence.Path).IsEqualTo(fileName);
            await Assert.That(evidence.ContentSha256).IsEmpty();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task Collect_StandardNameBesideNonStandardName_ReadsOnlyTheStandardName()
    {
        var root = CreateTemporaryRoot();
        try
        {
            var (assetsPath, packageDirectory) = await CreateRestoredPackageAsync(root);
            await File.WriteAllTextAsync(Path.Combine(packageDirectory, "LICENSE"), "custom terms", Encoding.UTF8);
            await File.WriteAllTextAsync(Path.Combine(packageDirectory, "license_net.txt"), "other terms", Encoding.UTF8);
            var (spdx, matcher, components) = CreateCollectionInputs();

            var result = NuGetRestoreArtifactCollector.Collect(assetsPath, components, matcher, spdx);

            await Assert.That(result.Summary.DocumentCount).IsEqualTo(1);
            await Assert.That(result.Components[0].GetCandidate(1).Evidence.PackageArtifact!.Path).IsEqualTo("LICENSE");
            await Assert.That(result.Components[0].GetCandidate(1).Evidence.PackageArtifact!.IsUnclassified).IsFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    [Arguments("license.schema.json")]
    [Arguments("licenses.dll")]
    [Arguments("license-check.js")]
    public async Task Collect_LicenseNamedNonDocument_IsNotRead(string fileName)
    {
        var root = CreateTemporaryRoot();
        try
        {
            var (assetsPath, packageDirectory) = await CreateRestoredPackageAsync(root);
            await File.WriteAllTextAsync(Path.Combine(packageDirectory, fileName), "custom terms", Encoding.UTF8);
            var (spdx, matcher, components) = CreateCollectionInputs();

            var result = NuGetRestoreArtifactCollector.Collect(assetsPath, components, matcher, spdx);

            await Assert.That(result.Summary.DocumentCount).IsEqualTo(0);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task Collect_NonStandardLicenseNameAcrossTwoInputs_RecordsOneDocument()
    {
        var root = CreateTemporaryRoot();
        try
        {
            var (assetsPath, packageDirectory) = await CreateRestoredPackageAsync(root);
            await File.WriteAllTextAsync(Path.Combine(packageDirectory, "dotnet_library_license.txt"), "custom terms", Encoding.UTF8);
            var (spdx, matcher, components) = CreateCollectionInputs();

            // Every project restoring the package contributes one assets file, and the component is shared between them.
            var first = NuGetRestoreArtifactCollector.Collect(assetsPath, components, matcher, spdx);
            var second = NuGetRestoreArtifactCollector.Collect(assetsPath, first.Components, matcher, spdx);

            await Assert.That(second.Components[0].CandidateCount).IsEqualTo(2);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task Collect_NonStandardLicenseNameOfResolvedComponent_IsNotRead()
    {
        var root = CreateTemporaryRoot();
        try
        {
            var (assetsPath, packageDirectory) = await CreateRestoredPackageAsync(root);
            await File.WriteAllTextAsync(Path.Combine(packageDirectory, "license_net.txt"), "custom terms", Encoding.UTF8);
            var (spdx, matcher, components) = CreateCollectionInputs();
            components[0] = components[0] with { Status = LicenseStatus.Matched };

            var result = NuGetRestoreArtifactCollector.Collect(assetsPath, components, matcher, spdx);

            await Assert.That(result.Summary.DocumentCount).IsEqualTo(0);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static ScanComponent CreateComponent(SpdxLicenseIndex spdx, string name, string version)
        => new(
            name,
            version,
            default,
            "nuget",
            DependencyType.Transitive,
            LicenseStatus.Unknown,
            $"pkg:nuget/{name}@{version}",
            default,
            LicenseCandidateFactory.Create(LicenseCandidateSource.DependencyInput, LicenseCandidateKind.Id, "NOASSERTION"u8, spdx),
            []);

    private static string CreateTemporaryRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ol-nuget-artifact-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        return root;
    }

    private static async Task<(string AssetsPath, string PackageDirectory)> CreateRestoredPackageAsync(string root)
    {
        var packageRoot = Path.Combine(root, "packages");
        var packageDirectory = Path.Combine(packageRoot, "system.buffers", "4.5.1");
        Directory.CreateDirectory(packageDirectory);
        var assetsPath = Path.Combine(root, "project.assets.json");
        await File.WriteAllTextAsync(assetsPath, CreateAssets(packageRoot, "System.Buffers/4.5.1", "system.buffers/4.5.1"), Encoding.UTF8);
        return (assetsPath, packageDirectory);
    }

    private static (SpdxLicenseIndex Spdx, SpdxLicenseTextMatcher Matcher, ScanComponent[] Components) CreateCollectionInputs()
    {
        var spdx = new SpdxLicenseIndex(["MIT"], []);
        var matcher = new SpdxLicenseTextMatcher("test-corpus", [new("MIT", "MIT License")]);
        return (spdx, matcher, [CreateComponent(spdx, "System.Buffers", "4.5.1")]);
    }

    private static string CreateAssets(string packageRoot, string identity, string path)
        => $$"""
            {
              "version": 3,
              "packageFolders": { {{System.Text.Json.JsonSerializer.Serialize(Path.EndsInDirectorySeparator(packageRoot) ? packageRoot : packageRoot + Path.DirectorySeparatorChar)}}: {} },
              "libraries": { {{System.Text.Json.JsonSerializer.Serialize(identity)}}: { "type": "package", "path": {{System.Text.Json.JsonSerializer.Serialize(path)}} } }
            }
            """;
}

using System.Text;
using Ol.Core;
using Ol.Core.Licensing;
using Ol.Core.PackageManagers;
using Ol.Core.Spdx;

namespace Ol.Tests;

public sealed class PackageArtifactCollectorRegistryTests
{
    [Test]
    [Arguments("npm-package-lock", "npm", "node_modules/example", "package-lock.json")]
    [Arguments("cargo-metadata", "cargo", "registry+https://github.com/rust-lang/crates.io-index#example@1.0.0", "cargo-metadata.json")]
    [Arguments("pip-inspect", "pypi", "example@1.0.0", "pip-inspect.json")]
    [Arguments("go-module-graph", "golang", "example.com/module@v1.0.0", "go-list-modules.json")]
    public async Task Collect_RecordedArtifactRoot_AddsMatchedEvidence(
        string formatName,
        string ecosystem,
        string sourceId,
        string inputFileName)
    {
        var root = CreateTemporaryRoot();
        try
        {
            var artifactDirectory = formatName == "npm-package-lock"
                ? Path.Combine(root, "node_modules", "example")
                : Path.Combine(root, "artifact");
            Directory.CreateDirectory(artifactDirectory);
            var logicalPath = formatName switch
            {
                "cargo-metadata" => "legal/terms.md",
                "pip-inspect" => "licenses/LICENSE.txt",
                _ => "LICENSE",
            };
            var licensePath = Path.Combine(artifactDirectory, logicalPath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(licensePath)!);
            await File.WriteAllTextAsync(licensePath, "MIT License", Encoding.UTF8);
            var inputPath = Path.Combine(root, inputFileName);
            await File.WriteAllTextAsync(inputPath, CreateInput(formatName, artifactDirectory), Encoding.UTF8);
            var spdx = new SpdxLicenseIndex(["MIT"], []);
            var matcher = new SpdxLicenseTextMatcher("test-corpus", [new("MIT", "MIT License")]);
            var components = new[] { CreateComponent(spdx, ecosystem, sourceId) };
            await Assert.That(PackageArtifactCollectorRegistry.Default.TryGet(new ScanInputFormat(formatName, "test", "test"), out var handler)).IsTrue();

            var result = handler.Collector(inputPath, components, matcher, spdx);

            await Assert.That(result.Summary.TargetCount).IsEqualTo(1);
            await Assert.That(result.Summary.DocumentCount).IsEqualTo(1);
            await Assert.That(result.Summary.MatchedCount).IsEqualTo(1);
            var candidate = result.Components[0].GetCandidate(result.Components[0].CandidateCount - 1);
            await Assert.That(candidate.Source).IsEqualTo(LicenseCandidateSource.PackageArtifact);
            await Assert.That(candidate.Evidence.PackageArtifact!.Path).IsEqualTo(logicalPath);
            await Assert.That(candidate.Evidence.PackageArtifact.ContentSha256).Length().IsEqualTo(64);
            await Assert.That(candidate.Evidence.PackageArtifact.CorpusVersion).IsEqualTo("test-corpus");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task Default_RegistersOnlyInputsWithRecordedArtifactRoots()
    {
        await Assert.That(PackageArtifactCollectorRegistry.Default.TryGet(ScanInputFormat.NuGetAssets, out _)).IsTrue();
        await Assert.That(PackageArtifactCollectorRegistry.Default.TryGet(ScanInputFormat.NpmPackageLock, out _)).IsTrue();
        await Assert.That(PackageArtifactCollectorRegistry.Default.TryGet(ScanInputFormat.CargoMetadata, out _)).IsTrue();
        await Assert.That(PackageArtifactCollectorRegistry.Default.TryGet(ScanInputFormat.PipInspect, out _)).IsTrue();
        await Assert.That(PackageArtifactCollectorRegistry.Default.TryGet(ScanInputFormat.GoModuleGraph, out _)).IsTrue();
        await Assert.That(PackageArtifactCollectorRegistry.Default.TryGet(ScanInputFormat.ComposerLock, out _)).IsFalse();
        await Assert.That(PackageArtifactCollectorRegistry.Default.TryGet(ScanInputFormat.MavenDependencyTree, out _)).IsFalse();
    }

    [Test]
    public async Task GoCollector_JsonObjectSequence_CollectsEveryRecordedModule()
    {
        var root = CreateTemporaryRoot();
        try
        {
            var firstDirectory = Path.Combine(root, "first");
            var secondDirectory = Path.Combine(root, "second");
            Directory.CreateDirectory(firstDirectory);
            Directory.CreateDirectory(secondDirectory);
            await File.WriteAllTextAsync(Path.Combine(firstDirectory, "LICENSE"), "MIT License", Encoding.UTF8);
            await File.WriteAllTextAsync(Path.Combine(secondDirectory, "LICENSE"), "MIT License", Encoding.UTF8);
            var inputPath = Path.Combine(root, "go-list-modules.json");
            await File.WriteAllTextAsync(inputPath, $$"""
                { "Path": "example.com/first", "Version": "v1.0.0", "Dir": {{Json(firstDirectory)}} }
                { "Path": "example.com/second", "Version": "v1.0.0", "Dir": {{Json(secondDirectory)}} }
                """, Encoding.UTF8);
            var spdx = new SpdxLicenseIndex(["MIT"], []);
            var matcher = new SpdxLicenseTextMatcher("test-corpus", [new("MIT", "MIT License")]);
            var components = new[]
            {
                CreateGoComponent(spdx, "first"),
                CreateGoComponent(spdx, "second"),
            };

            var result = GoRestoreArtifactCollector.Collect(inputPath, components, matcher, spdx);

            await Assert.That(result.Summary.TargetCount).IsEqualTo(2);
            await Assert.That(result.Summary.MatchedCount).IsEqualTo(2);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    [Arguments("npm-package-lock", "npm", "node_modules/example")]
    [Arguments("cargo-metadata", "cargo", "registry+https://github.com/rust-lang/crates.io-index#example@1.0.0")]
    [Arguments("pip-inspect", "pypi", "example@1.0.0")]
    [Arguments("go-module-graph", "golang", "example.com/module@v1.0.0")]
    public async Task Collect_NonStandardLicenseName_RecordsUnclassifiedDocument(string formatName, string ecosystem, string sourceId)
    {
        var root = CreateTemporaryRoot();
        try
        {
            var artifactDirectory = formatName == "npm-package-lock"
                ? Path.Combine(root, "node_modules", "example")
                : Path.Combine(root, "artifact");
            Directory.CreateDirectory(artifactDirectory);
            await File.WriteAllTextAsync(Path.Combine(artifactDirectory, "VENDOR-LICENSE.txt"), "MIT License", Encoding.UTF8);
            await File.WriteAllTextAsync(Path.Combine(artifactDirectory, "license_check.go"), "package example", Encoding.UTF8);
            var inputPath = Path.Combine(root, "input.json");
            var input = CreateInput(formatName, artifactDirectory)
                .Replace(", \"license_file\": \"legal/terms.md\"", string.Empty, StringComparison.Ordinal)
                .Replace(", \"license_file\": [\"LICENSE.txt\"]", string.Empty, StringComparison.Ordinal);
            await File.WriteAllTextAsync(inputPath, input, Encoding.UTF8);
            var spdx = new SpdxLicenseIndex(["MIT"], []);
            var matcher = new SpdxLicenseTextMatcher("test-corpus", [new("MIT", "MIT License")]);
            var components = new[] { CreateComponent(spdx, ecosystem, sourceId) };
            await Assert.That(PackageArtifactCollectorRegistry.Default.TryGet(new ScanInputFormat(formatName, "test", "test"), out var handler)).IsTrue();

            var result = handler.Collector(inputPath, components, matcher, spdx);

            await Assert.That(result.Summary).IsEqualTo(new PackageArtifactCollectionSummary(1, 1, 0));
            await Assert.That(result.Components[0].Status).IsEqualTo(LicenseStatus.Unknown);
            var evidence = result.Components[0].GetCandidate(result.Components[0].CandidateCount - 1).Evidence.PackageArtifact!;
            await Assert.That(evidence.Path).IsEqualTo("VENDOR-LICENSE.txt");
            await Assert.That(evidence.IsUnclassified).IsTrue();
            await Assert.That(result.Components[0].GetCandidate(result.Components[0].CandidateCount - 1).Warnings).IsEqualTo(LicenseCandidateWarnings.None);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    [Arguments("LICENSE", 0)]
    [Arguments("LICENSE", 5)]
    [Arguments("vendor-license.pdf", 5)]
    public async Task Collect_DocumentThatCannotBeRead_RecordsItWithoutAHash(string fileName, int length)
    {
        var root = CreateTemporaryRoot();
        try
        {
            var directory = Directory.CreateDirectory(Path.Combine(root, "node_modules", "example")).FullName;
            await File.WriteAllBytesAsync(Path.Combine(directory, fileName), new byte[length]);
            var inputPath = await WriteNpmLockAsync(root);
            var spdx = new SpdxLicenseIndex(["MIT"], []);
            var matcher = new SpdxLicenseTextMatcher("test-corpus", [new("MIT", "MIT License")], maximumTextBytes: 4);

            var result = NpmRestoreArtifactCollector.Collect(inputPath, [CreateComponent(spdx, "npm", "node_modules/example")], matcher, spdx);

            await Assert.That(result.Summary).IsEqualTo(new PackageArtifactCollectionSummary(1, 0, 0));
            await Assert.That(result.Components[0].Status).IsEqualTo(LicenseStatus.Unknown);
            var evidence = result.Components[0].GetCandidate(result.Components[0].CandidateCount - 1).Evidence.PackageArtifact!;
            await Assert.That(evidence.Path).IsEqualTo(fileName);
            await Assert.That(evidence.ContentSha256).IsEmpty();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    [Arguments("SEE LICENSE IN EULA.txt", "EULA.txt")]
    [Arguments("SEE LICENSE IN ./EULA.txt", "EULA.txt")]
    [Arguments("SEE LICENSE IN missing.txt", "third-party-license.txt")]
    [Arguments("SEE LICENSE IN ../outside.txt", "third-party-license.txt")]
    [Arguments("SEE LICENSE IN a\0b", "third-party-license.txt")]
    public async Task Collect_NpmLicenseNamingAFile_ReadsThatFile(string license, string expectedPath)
    {
        var root = CreateTemporaryRoot();
        try
        {
            var directory = Directory.CreateDirectory(Path.Combine(root, "node_modules", "example")).FullName;
            await File.WriteAllTextAsync(Path.Combine(directory, "EULA.txt"), "terms", Encoding.UTF8);
            await File.WriteAllTextAsync(Path.Combine(directory, "third-party-license.txt"), "other terms", Encoding.UTF8);
            await File.WriteAllTextAsync(Path.Combine(root, "node_modules", "outside.txt"), "outside", Encoding.UTF8);
            var spdx = new SpdxLicenseIndex(["MIT"], []);
            var matcher = new SpdxLicenseTextMatcher("test-corpus", [new("MIT", "MIT License")]);
            var component = CreateComponent(spdx, "npm", "node_modules/example");
            component = LicenseReconciler.AddCandidate(component, LicenseCandidateFactory.Create(LicenseCandidateSource.DependencyInput, LicenseCandidateKind.License, Encoding.UTF8.GetBytes(license), spdx));

            var result = NpmRestoreArtifactCollector.Collect(await WriteNpmLockAsync(root), [component], matcher, spdx);

            await Assert.That(result.Summary.DocumentCount).IsEqualTo(1);
            await Assert.That(result.Components[0].GetCandidate(result.Components[0].CandidateCount - 1).Evidence.PackageArtifact!.Path).IsEqualTo(expectedPath);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    [Arguments("README.md", 2)]
    [Arguments("LICENSE", 1)]
    public async Task Collect_NpmDeclaredFileBesideConventionalLicense_ReadsBothOnce(string declared, int documentCount)
    {
        var root = CreateTemporaryRoot();
        try
        {
            var directory = Directory.CreateDirectory(Path.Combine(root, "node_modules", "example")).FullName;
            await File.WriteAllTextAsync(Path.Combine(directory, "README.md"), "terms", Encoding.UTF8);
            await File.WriteAllTextAsync(Path.Combine(directory, "LICENSE"), "MIT License", Encoding.UTF8);
            var spdx = new SpdxLicenseIndex(["MIT"], []);
            var matcher = new SpdxLicenseTextMatcher("test-corpus", [new("MIT", "MIT License")]);
            var component = LicenseReconciler.AddCandidate(
                CreateComponent(spdx, "npm", "node_modules/example"),
                LicenseCandidateFactory.Create(LicenseCandidateSource.DependencyInput, LicenseCandidateKind.License, Encoding.UTF8.GetBytes($"SEE LICENSE IN {declared}"), spdx));

            var result = NpmRestoreArtifactCollector.Collect(await WriteNpmLockAsync(root), [component], matcher, spdx);

            await Assert.That(result.Summary).IsEqualTo(new PackageArtifactCollectionSummary(1, documentCount, 1));
            await Assert.That(result.Components[0].GetCandidate(result.Components[0].CandidateCount - 1).Normalized.ToString()).IsEqualTo("MIT");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // Both versions are installed at the same path of their own project, so the path alone names two components.
    [Test]
    public async Task Collect_NpmProjectsWithDifferentVersions_ReadsTheDocumentOfEachVersion()
    {
        var root = CreateTemporaryRoot();
        try
        {
            var spdx = new SpdxLicenseIndex(["MIT"], []);
            var matcher = new SpdxLicenseTextMatcher("test-corpus", [new("MIT", "MIT License")]);
            ScanComponent[] components =
            [
                CreateComponent(spdx, "npm", "node_modules/example"),
                CreateComponent(spdx, "npm", "node_modules/example") with { Version = Utf8Slice.FromString("2.0.0") },
            ];
            foreach (var version in new[] { "1.0.0", "2.0.0" })
            {
                var project = Path.Combine(root, version);
                var directory = Directory.CreateDirectory(Path.Combine(project, "node_modules", "example")).FullName;
                await File.WriteAllTextAsync(Path.Combine(directory, $"license-{version}.txt"), version, Encoding.UTF8);

                components = NpmRestoreArtifactCollector.Collect(await WriteNpmLockAsync(project, version), components, matcher, spdx).Components;
            }

            await Assert.That(components[0].CandidateCount).IsEqualTo(2);
            await Assert.That(components[0].GetCandidate(1).Evidence.PackageArtifact!.Path).IsEqualTo("license-1.0.0.txt");
            await Assert.That(components[1].CandidateCount).IsEqualTo(2);
            await Assert.That(components[1].GetCandidate(1).Evidence.PackageArtifact!.Path).IsEqualTo("license-2.0.0.txt");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task Collect_CodeFileWithConventionalName_StillReadsTheNamedDocument()
    {
        var root = CreateTemporaryRoot();
        try
        {
            var directory = Directory.CreateDirectory(Path.Combine(root, "node_modules", "example")).FullName;
            await File.WriteAllTextAsync(Path.Combine(directory, "license.js"), "module.exports = 1", Encoding.UTF8);
            await File.WriteAllTextAsync(Path.Combine(directory, "vendor-license.txt"), "terms", Encoding.UTF8);
            var spdx = new SpdxLicenseIndex(["MIT"], []);
            var matcher = new SpdxLicenseTextMatcher("test-corpus", [new("MIT", "MIT License")]);

            var result = NpmRestoreArtifactCollector.Collect(await WriteNpmLockAsync(root), [CreateComponent(spdx, "npm", "node_modules/example")], matcher, spdx);

            await Assert.That(result.Components[0].CandidateCount).IsEqualTo(3);
            await Assert.That(result.Components[0].GetCandidate(2).Evidence.PackageArtifact!.Path).IsEqualTo("vendor-license.txt");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    [Arguments("LICENSE.commercial", "LICENSE.commercial")]
    [Arguments("../outside.txt", "(outside the package)")]
    [Arguments("a\\u0000b", "(outside the package)")]
    public async Task Collect_PipDeclaredFileThatIsMissing_RecordsItWithoutAHash(string missing, string expectedPath)
    {
        var root = CreateTemporaryRoot();
        try
        {
            // The first file sits where older installers put it, which must not count as missing.
            await File.WriteAllTextAsync(Path.Combine(root, "LICENSE.txt"), "terms", Encoding.UTF8);
            var inputPath = Path.Combine(root, "pip-inspect.json");
            await File.WriteAllTextAsync(inputPath, CreateInput("pip-inspect", root).Replace("[\"LICENSE.txt\"]", $"[\"LICENSE.txt\", \"{missing}\"]", StringComparison.Ordinal), Encoding.UTF8);
            var spdx = new SpdxLicenseIndex(["MIT"], []);
            var matcher = new SpdxLicenseTextMatcher("test-corpus", [new("MIT", "MIT License")]);

            var result = PipRestoreArtifactCollector.Collect(inputPath, [CreateComponent(spdx, "pypi", "example@1.0.0")], matcher, spdx);

            await Assert.That(result.Summary).IsEqualTo(new PackageArtifactCollectionSummary(1, 1, 0));
            await Assert.That(result.Components[0].CandidateCount).IsEqualTo(3);
            await Assert.That(result.Components[0].GetCandidate(1).Evidence.PackageArtifact!.ContentSha256).IsNotEmpty();
            var evidence = result.Components[0].GetCandidate(2).Evidence.PackageArtifact!;
            await Assert.That(evidence.Path).IsEqualTo(expectedPath);
            await Assert.That(evidence.ContentSha256).IsEmpty();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Collect_NonStandardLicenseNameOfSettledComponent_IsNotRead(bool matched)
    {
        var root = CreateTemporaryRoot();
        try
        {
            var directory = Directory.CreateDirectory(Path.Combine(root, "node_modules", "example")).FullName;
            await File.WriteAllTextAsync(Path.Combine(directory, "vendor-license.txt"), "terms", Encoding.UTF8);
            var spdx = new SpdxLicenseIndex(["MIT"], []);
            var matcher = new SpdxLicenseTextMatcher("test-corpus", [new("MIT", "MIT License")]);
            var component = CreateComponent(spdx, "npm", "node_modules/example");
            var inputPath = await WriteNpmLockAsync(root);
            component = matched
                ? component with { Status = LicenseStatus.Matched }
                : NpmRestoreArtifactCollector.Collect(inputPath, [component], matcher, spdx).Components[0];
            var before = component.CandidateCount;

            var result = NpmRestoreArtifactCollector.Collect(inputPath, [component], matcher, spdx);

            await Assert.That(result.Components[0].CandidateCount).IsEqualTo(before);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    [Arguments("LICENSE-VENDOR", true)]
    [Arguments("LICENSE-VENDOR-2.0", true)]
    [Arguments("LICENSE.MPL-2.0", true)]
    [Arguments("libLicense.so.1", false)]
    [Arguments("license.1", false)]
    [Arguments("vendor_licence.txt", true)]
    [Arguments("vendor-license.md", true)]
    [Arguments("vendor-license.rst", true)]
    [Arguments("vendor-license.rtf", true)]
    [Arguments("vendor-license.htm", true)]
    [Arguments("vendor-license.html", true)]
    [Arguments("vendor-license.pdf", true)]
    [Arguments("license.go", false)]
    [Arguments("License.dll", false)]
    [Arguments("license.json", false)]
    [Arguments("license-check.js", false)]
    [Arguments("NOTICE.txt", false)]
    [Arguments("lic.txt", false)]
    public async Task IsLicenseNamedDocument_AcceptsOnlyDocumentsNamedAfterALicense(string fileName, bool expected)
        => await Assert.That(PackageArtifactDocumentCollector.IsLicenseNamedDocument(fileName)).IsEqualTo(expected);

    private static ScanComponent CreateComponent(SpdxLicenseIndex spdx, string ecosystem, string sourceId)
        => new(
            "example",
            ecosystem == "golang" ? "v1.0.0" : "1.0.0",
            default,
            ecosystem,
            DependencyType.Transitive,
            LicenseStatus.Unknown,
            $"pkg:{ecosystem}/example@1.0.0",
            sourceId,
            LicenseCandidateFactory.Create(LicenseCandidateSource.DependencyInput, LicenseCandidateKind.Id, "NOASSERTION"u8, spdx),
            []);

    private static async Task<string> WriteNpmLockAsync(string root, string version = "1.0.0")
    {
        var path = Path.Combine(root, "package-lock.json");
        await File.WriteAllTextAsync(path, CreateInput("npm-package-lock", root).Replace("1.0.0", version, StringComparison.Ordinal), Encoding.UTF8);
        return path;
    }

    private static ScanComponent CreateGoComponent(SpdxLicenseIndex spdx, string name)
        => new(
            name,
            "v1.0.0",
            default,
            "golang",
            DependencyType.Transitive,
            LicenseStatus.Unknown,
            $"pkg:golang/example.com/{name}@v1.0.0",
            $"example.com/{name}@v1.0.0",
            LicenseCandidateFactory.Create(LicenseCandidateSource.DependencyInput, LicenseCandidateKind.Id, "NOASSERTION"u8, spdx),
            []);

    private static string CreateInput(string formatName, string artifactDirectory)
        => formatName switch
        {
            "npm-package-lock" => $$"""
                { "lockfileVersion": 3, "packages": { "": {}, "node_modules/example": { "name": "example", "version": "1.0.0" } } }
                """,
            "cargo-metadata" => $$"""
                { "packages": [{ "id": "registry+https://github.com/rust-lang/crates.io-index#example@1.0.0", "name": "example", "version": "1.0.0", "manifest_path": {{Json(artifactDirectory + Path.DirectorySeparatorChar + "Cargo.toml")}}, "license_file": "legal/terms.md" }], "workspace_members": [], "resolve": {}, "target_directory": "", "version": 1, "workspace_root": "" }
                """,
            "pip-inspect" => $$"""
                { "version": "1", "pip_version": "1", "installed": [{ "metadata": { "name": "example", "version": "1.0.0", "license_file": ["LICENSE.txt"] }, "metadata_location": {{Json(artifactDirectory)}} }], "environment": {} }
                """,
            "go-module-graph" => $$"""
                { "Path": "example.com/module", "Version": "v1.0.0", "Dir": {{Json(artifactDirectory)}} }
                """,
            _ => throw new ArgumentOutOfRangeException(nameof(formatName)),
        };

    private static string Json(string value) => System.Text.Json.JsonSerializer.Serialize(value);

    private static string CreateTemporaryRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ol-package-artifact-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        return root;
    }
}

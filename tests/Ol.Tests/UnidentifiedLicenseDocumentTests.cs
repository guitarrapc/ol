using System.Buffers;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ol.Core;
using Ol.Core.Licensing;

namespace Ol.Tests;

/// <summary>
/// Covers the statement that Ol read a package's license document and could not identify a license in it.
/// </summary>
/// <remarks>
/// A package that declares MIT and ships the text of another license resolves to MIT when Ol cannot
/// identify that text, and the row reads exactly like one whose document agreed. The scan keeps the
/// status, because an unidentified document yields no identifier to compare, but has to say the document exists.
/// </remarks>
public sealed class UnidentifiedLicenseDocumentTests
{
    private const string Heading = "Unidentified license documents";
    private const string CountPrefix = "With an unidentified license document: ";
    private const string UnidentifiedText = "Custom terms. Commercial use needs written permission from the author.";

    private static readonly SemaphoreSlim CliGate = new(1, 1);

    [Test]
    public async Task Scan_ResolvedWithUnidentifiedDocument_ListsTheDocument()
    {
        using var project = Project.Create();

        var text = await ScanAsync(project, "text");
        var markdown = await ScanAsync(project, "markdown");

        await Assert.That(text.ExitCode).IsEqualTo(0).Because(text.Stderr);
        var section = Section(text.Stdout);
        await Assert.That(Row(section, "NAME")).IsEqualTo("NAME|VERSION|LICENSE|DOCUMENT|PATH");
        await Assert.That(Row(section, "hidden")).IsEqualTo("hidden|1.0.0|MIT|COPYING, LICENSE|pkg:npm/parent@1.0.0 > pkg:npm/hidden@1.0.0");
        await Assert.That(Section(markdown.Stdout)).Contains("| hidden | 1.0.0 | MIT | COPYING, LICENSE | pkg:npm/parent@1.0.0 &gt; pkg:npm/hidden@1.0.0 |");
        // The document yields no identifier, so the resolved status stands.
        await Assert.That(Row(text.Stdout, "hidden")).Contains("|matched|");
    }

    /// <summary>
    /// <c>LICENSE</c> is <c>-</c> only when the component has no license value. A conflict has one, and
    /// hiding it would make the row say less than the component table above it.
    /// </summary>
    [Test]
    public async Task Scan_ConflictWithUnidentifiedDocument_ShowsTheUncertainLicense()
    {
        using var project = Project.Create(includeConflict: true);

        var text = await ScanAsync(project, "text");

        await Assert.That(Row(text.Stdout, "disputed")).Contains("|conflict|");
        await Assert.That(Row(Section(text.Stdout), "disputed")).IsEqualTo("disputed|1.0.0|ISC, MIT (?)|COPYING|-");
        await Assert.That(Row(Section(text.Stdout), "unresolved")).IsEqualTo("unresolved|1.0.0|-|LICENSE|-");
    }

    [Test]
    [Arguments("parent")]
    [Arguments("agrees")]
    public async Task Scan_WithoutAResolvedUnidentifiedDocument_IsNotListed(string name)
    {
        using var project = Project.Create();

        var result = await ScanAsync(project, "text");

        await Assert.That(TryRow(Section(result.Stdout), name)).IsNull();
    }

    /// <summary>
    /// The mechanism that explains an unresolved component can be about something else entirely, such as
    /// collection that was skipped, and then it names no document. The document is listed regardless.
    /// </summary>
    [Test]
    public async Task Scan_UnresolvedWithUnidentifiedDocument_ListsTheDocument()
    {
        using var project = Project.Create();

        var result = await ScanAsync(project, "text");

        await Assert.That(Row(result.Stdout[result.Stdout.IndexOf("Unresolved components", StringComparison.Ordinal)..], "unresolved"))
            .StartsWith("unresolved|1.0.0|external_evidence_not_collected|");
        await Assert.That(Row(Section(result.Stdout), "unresolved")).IsEqualTo("unresolved|1.0.0|-|LICENSE|-");
    }

    /// <summary>
    /// A publisher can declare the very file Ol then read. Reporting that file as not collected would send
    /// the reader to fetch what the scan already has, so only a declared file Ol did not read keeps that reason.
    /// </summary>
    /// <remarks>
    /// The declaration and the read file are compared as the publisher wrote them. A collector can find a
    /// declared file somewhere else in the installed package — pip keeps <c>LICENSE.txt</c> under
    /// <c>licenses/</c> — so it records the declaration it followed, and that is what is compared. The
    /// installed path is never trimmed to fit, because that would merge two different files.
    /// </remarks>
    [Test]
    [Arguments("LICENSE", "LICENSE", "", "license_not_recognized")]
    [Arguments("legal/TERMS.txt", "LICENSE", "", "declared_license_file_not_collected")]
    [Arguments("法務/LICENSE", "法務/LICENSE", "", "license_not_recognized")]
    [Arguments("法務/LICENSE", "総務/LICENSE", "", "declared_license_file_not_collected")]
    [Arguments("./LICENSE", "LICENSE", "", "license_not_recognized")]
    [Arguments("./LICENSE", "LICENSE", "./LICENSE", "license_not_recognized")]
    [Arguments("LICENSE.txt", "licenses/LICENSE.txt", "LICENSE.txt", "license_not_recognized")]
    [Arguments("LICENSE.txt", "licenses/LICENSE.txt", "", "declared_license_file_not_collected")]
    [Arguments("LICENSE.txt", "licenses/LICENSE.txt", "NOTICE.txt", "declared_license_file_not_collected")]
    // The collector followed LICENSE.txt to licenses/LICENSE.txt. A declaration of licenses/LICENSE.txt names
    // the file one directory deeper, which was not read, although it is spelled like the installed path.
    [Arguments("licenses/LICENSE.txt", "licenses/LICENSE.txt", "LICENSE.txt", "declared_license_file_not_collected")]
    [Arguments("legal/terms.md", "legal/terms.md", "./legal/terms.md", "license_not_recognized")]
    // A repository file with the same relative path is another document: the package was never opened.
    [Arguments("LICENSE", "LICENSE", "", "declared_license_file_not_collected", PackageArtifactOrigin.RepositoryFile)]
    [Arguments("./LICENSE", "LICENSE", "", "declared_license_file_not_collected", PackageArtifactOrigin.RepositoryFile)]
    public async Task WriteText_DeclaredLicenseFile_IsNotCollectedOnlyWhenItWasNotRead(string declaredPath, string readPath, string followedDeclaration, string expected, PackageArtifactOrigin origin = PackageArtifactOrigin.Package)
    {
        var declared = new LicenseCandidate(LicenseCandidateSource.NuGetRegistry, LicenseCandidateKind.License, default, default, LicenseStatus.Unknown, false, LicenseCandidateWarnings.None,
            new LicenseEvidence(LicenseEvidenceKind.PackageRegistry, DeclaredReference: new DeclaredLicenseReference(DeclaredLicenseReferenceKind.ArtifactPath, Utf8Slice.FromString(declaredPath))));
        var read = new LicenseCandidate(LicenseCandidateSource.PackageArtifact, LicenseCandidateKind.License, default, default, LicenseStatus.Unknown, false, LicenseCandidateWarnings.SourceLicenseNotRecognized,
            new LicenseEvidence(LicenseEvidenceKind.PackageArtifact, PackageArtifact: PackageArtifactEvidence.Create("pkg:nuget/Example@1.0.0", readPath, "text"u8, "test", declaredPath: followedDeclaration) with { Origin = origin }));
        var component = LicenseReconciler.AddCandidate(LicenseReconciler.AddCandidate(
            new ScanComponent(Utf8Slice.FromString("Example"), Utf8Slice.FromString("1.0.0"), default, "nuget", DependencyType.Direct, LicenseStatus.Unknown, Utf8Slice.FromString("pkg:nuget/Example@1.0.0"), default, default, [], LicenseCandidateWarnings.None),
            declared), read);

        var buffer = new ArrayBufferWriter<byte>();
        var inventory = new DependencyInventory(new ScanInputDescriptor(ScanInputKind.PackageManager, ScanInputFormat.NuGetAssets, "test", string.Empty, default), [], [component], [], []);
        ReportRenderer.WriteText(buffer, inventory, new[] { component }, verbose: false);
        var output = Encoding.UTF8.GetString(buffer.WrittenSpan);

        await Assert.That(Row(output[output.IndexOf("Unresolved components", StringComparison.Ordinal)..], "Example"))
            // The reference is the evidence the reason rests on: the document that was read, where it was
            // read, or the declared file that was not.
            .IsEqualTo($"Example|1.0.0|{expected}|{(expected == "license_not_recognized" ? readPath : declaredPath)}|-");
    }

    /// <summary>
    /// The reference has to be the evidence that made the reason true. Here the repository file a URL named
    /// was read, and the file the registry named inside the package was not: sending the reader to the
    /// URL would point at the document Ol already has. The order sources spoke in must not change that.
    /// </summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task WriteText_DeclaredFileNotCollected_NamesThatFileWhateverTheCandidateOrder(bool registryFirst)
    {
        var url = new LicenseCandidate(LicenseCandidateSource.Sbom, LicenseCandidateKind.License, default, default, LicenseStatus.Unknown, false, LicenseCandidateWarnings.None,
            new LicenseEvidence(LicenseEvidenceKind.PackageRegistry, DeclaredReference: new DeclaredLicenseReference(DeclaredLicenseReferenceKind.Location, Utf8Slice.FromString("https://github.com/example/project/blob/main/LICENSE"))));
        var file = new LicenseCandidate(LicenseCandidateSource.PackageRegistry, LicenseCandidateKind.License, default, default, LicenseStatus.Unknown, false, LicenseCandidateWarnings.None,
            new LicenseEvidence(LicenseEvidenceKind.PackageRegistry, DeclaredReference: new DeclaredLicenseReference(DeclaredLicenseReferenceKind.ArtifactPath, Utf8Slice.FromString("legal/TERMS.txt"))));
        var read = new LicenseCandidate(LicenseCandidateSource.PackageArtifact, LicenseCandidateKind.License, default, default, LicenseStatus.Unknown, false, LicenseCandidateWarnings.SourceLicenseNotRecognized,
            new LicenseEvidence(LicenseEvidenceKind.PackageArtifact, PackageArtifact: PackageArtifactEvidence.Create("pkg:pypi/example@1.0.0", "LICENSE", "text"u8, "test") with { Origin = PackageArtifactOrigin.RepositoryFile }));
        var component = new ScanComponent(Utf8Slice.FromString("example"), Utf8Slice.FromString("1.0.0"), default, "pypi", DependencyType.Direct, LicenseStatus.Unknown, Utf8Slice.FromString("pkg:pypi/example@1.0.0"), default, default, [], LicenseCandidateWarnings.None);
        component = LicenseReconciler.AddCandidate(component, registryFirst ? file : url);
        component = LicenseReconciler.AddCandidate(component, registryFirst ? url : file);
        component = LicenseReconciler.AddCandidate(component, read);

        var buffer = new ArrayBufferWriter<byte>();
        var inventory = new DependencyInventory(new ScanInputDescriptor(ScanInputKind.PackageManager, ScanInputFormat.PipInspect, "test", string.Empty, default), [], [component], [], []);
        ReportRenderer.WriteText(buffer, inventory, new[] { component }, verbose: false);
        var output = Encoding.UTF8.GetString(buffer.WrittenSpan);

        await Assert.That(Row(output[output.IndexOf("Unresolved components", StringComparison.Ordinal)..], "example"))
            .IsEqualTo("example|1.0.0|declared_license_file_not_collected|legal/TERMS.txt|-");
        // The repository's file and the package's file can differ, so the list says which one was read.
        await Assert.That(Row(Section(output), "example")).IsEqualTo("example|1.0.0|-|repository: LICENSE|-");
    }

    /// <summary>
    /// A reason about a document Ol read has to name that document, not another place a publisher
    /// declared and Ol never opened. Neither the kind of the other declaration nor the order the sources
    /// spoke in may change it.
    /// </summary>
    [Test]
    [Arguments("repository", false)]
    [Arguments("repository", true)]
    [Arguments("package", false)]
    [Arguments("package", true)]
    public async Task WriteText_LicenseNotRecognized_NamesTheDocumentThatWasRead(string readFrom, bool reversed)
    {
        const string GitHubUrl = "https://github.com/example/project/blob/main/LICENSE";
        static LicenseCandidate Declares(LicenseCandidateSource source, DeclaredLicenseReferenceKind kind, string value)
            => new(source, LicenseCandidateKind.License, default, default, LicenseStatus.Unknown, false, LicenseCandidateWarnings.None,
                new LicenseEvidence(LicenseEvidenceKind.PackageRegistry, DeclaredReference: new DeclaredLicenseReference(kind, Utf8Slice.FromString(value))));

        // repository: two URLs were declared and only the GitHub one can be, and was, read.
        // package: the installed file was read, so the declared URL was never fetched.
        var first = readFrom == "repository"
            ? Declares(LicenseCandidateSource.Sbom, DeclaredLicenseReferenceKind.Location, "https://example.org/unread")
            : Declares(LicenseCandidateSource.PackageRegistry, DeclaredLicenseReferenceKind.ArtifactPath, "LICENSE.txt");
        var second = Declares(LicenseCandidateSource.Sbom, DeclaredLicenseReferenceKind.Location, GitHubUrl);
        var document = readFrom == "repository"
            ? PackageArtifactEvidence.Create("pkg:pypi/example@1.0.0", "LICENSE", "text"u8, "test", declaredPath: GitHubUrl) with { Origin = PackageArtifactOrigin.RepositoryFile }
            : PackageArtifactEvidence.Create("pkg:pypi/example@1.0.0", "licenses/LICENSE.txt", "text"u8, "test", declaredPath: "LICENSE.txt");
        var read = new LicenseCandidate(LicenseCandidateSource.PackageArtifact, LicenseCandidateKind.License, default, default, LicenseStatus.Unknown, false, LicenseCandidateWarnings.SourceLicenseNotRecognized,
            new LicenseEvidence(LicenseEvidenceKind.PackageArtifact, PackageArtifact: document));
        var component = new ScanComponent(Utf8Slice.FromString("example"), Utf8Slice.FromString("1.0.0"), default, "pypi", DependencyType.Direct, LicenseStatus.Unknown, Utf8Slice.FromString("pkg:pypi/example@1.0.0"), default, default, [], LicenseCandidateWarnings.None);
        component = LicenseReconciler.AddCandidate(component, reversed ? second : first);
        component = LicenseReconciler.AddCandidate(component, reversed ? first : second);
        component = LicenseReconciler.AddCandidate(component, read);

        var buffer = new ArrayBufferWriter<byte>();
        var inventory = new DependencyInventory(new ScanInputDescriptor(ScanInputKind.PackageManager, ScanInputFormat.PipInspect, "test", string.Empty, default), [], [component], [], []);
        ReportRenderer.WriteText(buffer, inventory, new[] { component }, verbose: false);
        var output = Encoding.UTF8.GetString(buffer.WrittenSpan);

        await Assert.That(Row(output[output.IndexOf("Unresolved components", StringComparison.Ordinal)..], "example"))
            .IsEqualTo($"example|1.0.0|license_not_recognized|{(readFrom == "repository" ? GitHubUrl : "licenses/LICENSE.txt")}|-");
    }

    /// <summary>
    /// A declared URL the scan followed is not an unread location, exactly as a declared file it read is not
    /// an unread file. With one of two URLs read and identified, the reason is about the other.
    /// </summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task WriteText_DeclaredLocationNotCollected_NamesTheUrlThatWasNotFollowed(bool reversed)
    {
        const string GitHubUrl = "https://github.com/example/project/blob/main/LICENSE";
        static LicenseCandidate Declares(string value)
            => new(LicenseCandidateSource.Sbom, LicenseCandidateKind.License, default, default, LicenseStatus.Unknown, false, LicenseCandidateWarnings.None,
                new LicenseEvidence(LicenseEvidenceKind.PackageRegistry, DeclaredReference: new DeclaredLicenseReference(DeclaredLicenseReferenceKind.Location, Utf8Slice.FromString(value))));
        // Read, with no warning: what the document said is not what leaves the component unresolved.
        var read = new LicenseCandidate(LicenseCandidateSource.PackageArtifact, LicenseCandidateKind.License, default, default, LicenseStatus.Unknown, false, LicenseCandidateWarnings.None,
            new LicenseEvidence(LicenseEvidenceKind.PackageArtifact, PackageArtifact: PackageArtifactEvidence.Create("pkg:pypi/example@1.0.0", "LICENSE", "text"u8, "test", declaredPath: GitHubUrl) with { Origin = PackageArtifactOrigin.RepositoryFile }));
        var component = new ScanComponent(Utf8Slice.FromString("example"), Utf8Slice.FromString("1.0.0"), default, "pypi", DependencyType.Direct, LicenseStatus.Unknown, Utf8Slice.FromString("pkg:pypi/example@1.0.0"), default, default, [], LicenseCandidateWarnings.None);
        component = LicenseReconciler.AddCandidate(component, Declares(reversed ? GitHubUrl : "https://example.org/unread"));
        component = LicenseReconciler.AddCandidate(component, Declares(reversed ? "https://example.org/unread" : GitHubUrl));
        component = LicenseReconciler.AddCandidate(component, read);

        var buffer = new ArrayBufferWriter<byte>();
        var inventory = new DependencyInventory(new ScanInputDescriptor(ScanInputKind.PackageManager, ScanInputFormat.PipInspect, "test", string.Empty, default), [], [component], [], []);
        ReportRenderer.WriteText(buffer, inventory, new[] { component }, verbose: false);
        var output = Encoding.UTF8.GetString(buffer.WrittenSpan);

        await Assert.That(Row(output[output.IndexOf("Unresolved components", StringComparison.Ordinal)..], "example"))
            .IsEqualTo("example|1.0.0|declared_license_location_not_collected|https://example.org/unread|-");
    }

    /// <summary>
    /// An unresolved component is already explained by its mechanism, which has to name the document that
    /// was read. A repository URL is preferred because it can be opened as it stands.
    /// </summary>
    [Test]
    [Arguments("", "LICENSE")]
    [Arguments("https://github.com/example/project/blob/main/LICENSE", "https://github.com/example/project/blob/main/LICENSE")]
    public async Task WriteText_UnresolvedWithUnidentifiedDocument_NamesTheDocument(string repositoryLicenseUrl, string expected)
    {
        var component = LicenseReconciler.AddCandidate(
            new ScanComponent(Utf8Slice.FromString("unresolved"), Utf8Slice.FromString("1.0.0"), default, "npm", DependencyType.Direct, LicenseStatus.Unknown, Utf8Slice.FromString("pkg:npm/unresolved@1.0.0"), default, default, [], LicenseCandidateWarnings.None),
            Unidentified(LicenseCandidateSource.PackageArtifact, new LicenseEvidence(LicenseEvidenceKind.PackageArtifact, PackageArtifact: PackageArtifactEvidence.Create("pkg:npm/unresolved@1.0.0", "LICENSE", "text"u8, "test"))));
        if (repositoryLicenseUrl.Length != 0)
        {
            component = LicenseReconciler.AddCandidate(component, Unidentified(LicenseCandidateSource.GitHubLicenseApi, new LicenseEvidence(
                LicenseEvidenceKind.SourceRepository,
                SourceRepository: new SourceRepositoryEvidence("github.com/example/project", "main", 200, "key", "LICENSE", "sha", "other", "Other", repositoryLicenseUrl))));
        }

        var buffer = new ArrayBufferWriter<byte>();
        var inventory = new DependencyInventory(new ScanInputDescriptor(ScanInputKind.PackageManager, ScanInputFormat.NpmPackageLock, "test", string.Empty, default), [], [component], [], []);
        ReportRenderer.WriteText(buffer, inventory, new[] { component }, verbose: false);
        var output = Encoding.UTF8.GetString(buffer.WrittenSpan);

        await Assert.That(Row(output[output.IndexOf("Unresolved components", StringComparison.Ordinal)..], "unresolved"))
            .IsEqualTo($"unresolved|1.0.0|license_not_recognized|{expected}|-");
        await Assert.That(Row(Section(output), "unresolved")).IsEqualTo("unresolved|1.0.0|-|LICENSE|-");

        static LicenseCandidate Unidentified(LicenseCandidateSource source, LicenseEvidence evidence)
            => new(source, LicenseCandidateKind.License, default, default, LicenseStatus.Unknown, false, LicenseCandidateWarnings.SourceLicenseNotRecognized, evidence);
    }

    /// <summary>
    /// GitHub can report a license file it could not identify without giving its URL. The reason is then
    /// about a document no evidence locates, and an unread URL some other source declared is not that
    /// document, so the reference is left empty rather than filled with it.
    /// </summary>
    [Test]
    public async Task WriteText_LicenseNotRecognizedWithoutALocatedDocument_LeavesTheReferenceEmpty()
    {
        const LicenseCandidateWarnings warning = LicenseCandidateWarnings.SourceLicenseNotRecognized;
        const string reason = "license_not_recognized";
        var declared = new LicenseCandidate(LicenseCandidateSource.Sbom, LicenseCandidateKind.License, default, default, LicenseStatus.Unknown, false, LicenseCandidateWarnings.None,
            new LicenseEvidence(LicenseEvidenceKind.PackageRegistry, DeclaredReference: new DeclaredLicenseReference(DeclaredLicenseReferenceKind.Location, Utf8Slice.FromString("https://example.org/unread"))));
        // Neither a license URL nor a raw repository value: nothing the reason is about can be pointed at.
        var repository = new LicenseCandidate(LicenseCandidateSource.GitHubLicenseApi, LicenseCandidateKind.License, default, default, LicenseStatus.Unknown, false, warning,
            new LicenseEvidence(LicenseEvidenceKind.SourceRepository, SourceRepository: new SourceRepositoryEvidence("github.com/example/project", "main", 200, "key", "COPYING", "sha", "other", "Other", string.Empty)));
        var component = new ScanComponent(Utf8Slice.FromString("example"), Utf8Slice.FromString("1.0.0"), default, "npm", DependencyType.Direct, LicenseStatus.Unknown, Utf8Slice.FromString("pkg:npm/example@1.0.0"), default, default, [], LicenseCandidateWarnings.None);
        component = LicenseReconciler.AddCandidate(LicenseReconciler.AddCandidate(component, declared), repository);

        var buffer = new ArrayBufferWriter<byte>();
        var inventory = new DependencyInventory(new ScanInputDescriptor(ScanInputKind.PackageManager, ScanInputFormat.NpmPackageLock, "test", string.Empty, default), [], [component], [], []);
        ReportRenderer.WriteText(buffer, inventory, new[] { component }, verbose: false);
        var output = Encoding.UTF8.GetString(buffer.WrittenSpan);

        await Assert.That(Row(output[output.IndexOf("Unresolved components", StringComparison.Ordinal)..], "example")).IsEqualTo($"example|1.0.0|{reason}|-|-");
    }

    [Test]
    public async Task Scan_WithEveryDocumentIdentified_OmitsTheSection()
    {
        using var project = Project.Create(includeUnidentified: false);

        await Assert.That((await ScanAsync(project, "text")).Stdout).DoesNotContain(Heading);
        await Assert.That((await ScanAsync(project, "markdown")).Stdout).DoesNotContain(Heading);
    }

    [Test]
    public async Task Check_ResolvedWithUnidentifiedDocument_PassesAndCountsIt()
    {
        using var project = Project.Create(includeUnresolved: false);

        var result = await CheckAsync(project);
        var verbose = await CheckAsync(project, "--verbose");
        var markdown = await CheckAsync(project, "--format", "markdown");

        await Assert.That(result.ExitCode).IsEqualTo(0).Because(result.Stdout + result.Stderr);
        await Assert.That(result.Stdout).Contains(CountPrefix + "1 component. List with --verbose.");
        await Assert.That(result.Stdout).DoesNotContain(Heading);
        await Assert.That(verbose.ExitCode).IsEqualTo(0);
        await Assert.That(Row(Section(verbose.Stdout), "hidden")).IsEqualTo("hidden|1.0.0|MIT|COPYING, LICENSE|pkg:npm/parent@1.0.0 > pkg:npm/hidden@1.0.0");
        await Assert.That(markdown.ExitCode).IsEqualTo(0);
        await Assert.That(markdown.Stdout).Contains("| With an unidentified license document | 1 |");
        await Assert.That(Section(markdown.Stdout)).Contains("| hidden | 1.0.0 | MIT | COPYING, LICENSE |");
    }

    [Test]
    public async Task Check_WithViolations_KeepsExitCodeAndStillListsTheDocument()
    {
        using var project = Project.Create();

        var result = await CheckAsync(project, "--verbose");

        await Assert.That(result.ExitCode).IsEqualTo(2).Because(result.Stderr);
        await Assert.That(result.Stdout).Contains(CountPrefix + "2 components.");
        await Assert.That(TryRow(Section(result.Stdout), "hidden")).IsNotNull();
        await Assert.That(Row(Section(result.Stdout), "unresolved")).IsEqualTo("unresolved|1.0.0|-|LICENSE|-");
    }

    [Test]
    public async Task Check_WithTheComponentExcluded_DoesNotCountIt()
    {
        using var project = Project.Create(includeUnresolved: false);

        var result = await CheckAsync(project, "--exclude-packages", "pkg:npm/hidden", "--verbose");
        var markdown = await CheckAsync(project, "--exclude-packages", "pkg:npm/hidden", "--format", "markdown");

        await Assert.That(result.ExitCode).IsEqualTo(0).Because(result.Stderr);
        await Assert.That(result.Stdout).DoesNotContain(CountPrefix);
        await Assert.That(result.Stdout).DoesNotContain(Heading);
        await Assert.That(markdown.Stdout).DoesNotContain("unidentified license document");
        await Assert.That(markdown.Stdout).DoesNotContain(Heading);
    }

    private static string Section(string output)
    {
        var start = output.IndexOf(Heading, StringComparison.Ordinal);
        if (start < 0) throw new InvalidOperationException($"No '{Heading}' section was found in:{Environment.NewLine}{output}");
        return output[start..];
    }

    private static string Row(string output, string name)
        => TryRow(output, name) ?? throw new InvalidOperationException($"No row named '{name}' was found in:{Environment.NewLine}{output}");

    private static string? TryRow(string output, string name)
    {
        foreach (var line in output.Split('\n'))
        {
            var cells = line.Split("  ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (cells.Length > 1 && cells[0] == name) return string.Join('|', cells);
        }

        return null;
    }

    /// <summary>Reads the installed packages while asking no registry or repository about them.</summary>
    private static Task<(int ExitCode, string Stdout, string Stderr)> ScanAsync(Project project, string format)
        => RunOlAsync(FindRepositoryRoot(), "scan", "--input", Path.Combine(project.Directory, "package-lock.json"),
            "--skip-evidence-packages", "pkg:npm/", "--cache-dir", Path.Combine(project.Directory, "cache"), "--format", format, "--quiet");

    private static async Task<(int ExitCode, string Stdout, string Stderr)> CheckAsync(Project project, params string[] arguments)
    {
        var scan = await ScanAsync(project, "json");
        if (scan.ExitCode != 0) return scan;
        var report = Path.Combine(project.Directory, "report.json");
        await File.WriteAllTextAsync(report, scan.Stdout);
        return await RunOlAsync(FindRepositoryRoot(), ["check", "--report", report, "--allow-licenses", "MIT", .. arguments]);
    }

    /// <summary>An installed npm project holding one package for each combination of status and document.</summary>
    private sealed class Project : IDisposable
    {
        public required string Directory { get; init; }

        public static Project Create(bool includeUnidentified = true, bool includeUnresolved = true, bool includeConflict = false)
        {
            var directory = Path.Combine(Path.GetTempPath(), $"ol-unidentified-{Guid.NewGuid():N}");
            var mit = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "LICENSE.md"));
            var packages = new JsonObject { [""] = new JsonObject { ["name"] = "app", ["version"] = "1.0.0", ["dependencies"] = new JsonObject { ["parent"] = "1.0.0", ["agrees"] = "1.0.0" } } };

            // Resolved, and no document to read.
            Add(directory, packages, "parent", "MIT", includeUnidentified ? "hidden" : null);
            // Resolved, and the document was identified as the same license.
            Add(directory, packages, "agrees", "MIT", null, ("LICENSE", mit));
            if (includeUnidentified)
            {
                Add(directory, packages, "hidden", "MIT", null, ("LICENSE", UnidentifiedText), ("COPYING", UnidentifiedText));
                if (includeUnresolved)
                {
                    packages[""]!["dependencies"]!["unresolved"] = "1.0.0";
                    Add(directory, packages, "unresolved", null, null, ("LICENSE", UnidentifiedText));
                }
            }

            if (includeConflict)
            {
                packages[""]!["dependencies"]!["disputed"] = "1.0.0";
                // The declaration and one identified document disagree, and a second document identified nothing.
                Add(directory, packages, "disputed", "ISC", null, ("LICENSE", mit), ("COPYING", UnidentifiedText));
            }

            var document = new JsonObject { ["name"] = "app", ["version"] = "1.0.0", ["lockfileVersion"] = 3, ["packages"] = packages };
            File.WriteAllText(Path.Combine(directory, "package-lock.json"), document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            return new Project { Directory = directory };
        }

        public void Dispose() => System.IO.Directory.Delete(Directory, recursive: true);

        private static void Add(string directory, JsonObject packages, string name, string? license, string? dependency, params (string Name, string Text)[] documents)
        {
            var package = new JsonObject { ["version"] = "1.0.0", ["resolved"] = $"https://registry.npmjs.org/{name}/-/{name}-1.0.0.tgz" };
            if (license is not null) package["license"] = license;
            if (dependency is not null) package["dependencies"] = new JsonObject { [dependency] = "1.0.0" };
            packages["node_modules/" + name] = package;
            var installed = System.IO.Directory.CreateDirectory(Path.Combine(directory, "node_modules", name)).FullName;
            foreach (var document in documents) File.WriteAllText(Path.Combine(installed, document.Name), document.Text);
        }
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunOlAsync(string root, params string[] args)
    {
        await CliGate.WaitAsync();
        try
        {
            var startInfo = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = root,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            startInfo.ArgumentList.Add(CliTestAssembly.ResolveOlDllPath(AppContext.BaseDirectory));
            for (var i = 0; i < args.Length; i++) startInfo.ArgumentList.Add(args[i]);
            using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start ol CLI.");
            var stdout = await process.StandardOutput.ReadToEndAsync();
            var stderr = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            return (process.ExitCode, stdout, stderr);
        }
        finally
        {
            CliGate.Release();
        }
    }

    private static string FindRepositoryRoot(
        [System.Runtime.CompilerServices.CallerFilePath] string sourceFilePath = "")
    {
        foreach (var startDirectory in new[] { AppContext.BaseDirectory, Path.GetDirectoryName(sourceFilePath)! })
        {
            var directory = new DirectoryInfo(startDirectory);
            while (directory is not null)
            {
                if (File.Exists(Path.Combine(directory.FullName, "Ol.slnx"))) return directory.FullName;
                directory = directory.Parent;
            }
        }

        throw new InvalidOperationException("Repository root was not found.");
    }
}

using System.Buffers;
using Ol.Core.Licensing;
using Ol.Core.Spdx;

namespace Ol.Core.PackageManagers;

/// <summary>Summarizes local license-document collection from restored package artifacts.</summary>
public readonly record struct PackageArtifactCollectionSummary(int TargetCount, int DocumentCount, int MatchedCount);

/// <summary>Contains components enriched from restored package artifacts.</summary>
public readonly record struct PackageArtifactCollection(ScanComponent[] Components, PackageArtifactCollectionSummary Summary);

/// <summary>Collects license documents using physical artifact roots recorded by a resolved input.</summary>
public delegate PackageArtifactCollection PackageArtifactCollector(
    string inputPath,
    ScanComponent[] components,
    SpdxLicenseTextMatcher matcher,
    SpdxLicenseIndex spdxLicenseIndex);

/// <summary>Associates one resolved input format with its restored-artifact collector.</summary>
public readonly record struct PackageArtifactCollectorHandler(ScanInputFormat Format, PackageArtifactCollector Collector);

/// <summary>Immutable registry of collectors whose inputs record exact restored-artifact roots.</summary>
public sealed class PackageArtifactCollectorRegistry
{
    private readonly PackageArtifactCollectorHandler[] handlers;

    /// <summary>Gets collectors backed by resolver-recorded physical paths.</summary>
    public static PackageArtifactCollectorRegistry Default { get; } = new([
        new(ScanInputFormat.NuGetAssets, CollectNuGet),
        new(ScanInputFormat.NpmPackageLock, NpmRestoreArtifactCollector.Collect),
        new(ScanInputFormat.CargoMetadata, CargoRestoreArtifactCollector.Collect),
        new(ScanInputFormat.PipInspect, PipRestoreArtifactCollector.Collect),
        new(ScanInputFormat.GoModuleGraph, GoRestoreArtifactCollector.Collect),
    ]);

    /// <summary>Creates a registry from distinct format handlers.</summary>
    public PackageArtifactCollectorRegistry(PackageArtifactCollectorHandler[] handlers)
    {
        ArgumentNullException.ThrowIfNull(handlers);
        this.handlers = handlers.ToArray();
        for (var index = 0; index < this.handlers.Length; index++)
        {
            if (string.IsNullOrWhiteSpace(this.handlers[index].Format.Name) || this.handlers[index].Collector is null)
            {
                throw new ArgumentException("Package artifact handlers require a format and collector.", nameof(handlers));
            }

            for (var prior = 0; prior < index; prior++)
            {
                if (string.Equals(this.handlers[prior].Format.Name, this.handlers[index].Format.Name, StringComparison.OrdinalIgnoreCase))
                {
                    throw new ArgumentException($"Duplicate package artifact format: {this.handlers[index].Format.Name}", nameof(handlers));
                }
            }
        }
    }

    /// <summary>Finds a collector by stable input-format name.</summary>
    public bool TryGet(ScanInputFormat format, out PackageArtifactCollectorHandler handler)
    {
        for (var index = 0; index < handlers.Length; index++)
        {
            if (!string.Equals(handlers[index].Format.Name, format.Name, StringComparison.OrdinalIgnoreCase)) continue;
            handler = handlers[index];
            return true;
        }

        handler = default;
        return false;
    }

    private static PackageArtifactCollection CollectNuGet(
        string inputPath,
        ScanComponent[] components,
        SpdxLicenseTextMatcher matcher,
        SpdxLicenseIndex spdxLicenseIndex)
    {
        var result = NuGetRestoreArtifactCollector.Collect(inputPath, components, matcher, spdxLicenseIndex);
        return new PackageArtifactCollection(
            result.Components,
            new PackageArtifactCollectionSummary(result.Summary.TargetCount, result.Summary.DocumentCount, result.Summary.MatchedCount));
    }
}

internal static class PackageArtifactDocumentCollector
{
    private static readonly string[] ConventionalLicenseNames = ["COPYING", "LICENCE", "LICENSE", "UNLICENSE"];

    /// <summary>
    /// Determines whether a component may take a document whose name merely contains <c>license</c>.
    /// </summary>
    /// <remarks>
    /// Such a document is only a last resort, so a component that already resolved, or already holds a
    /// document, takes none. The second half also keeps one document from being recorded once per input:
    /// every project restoring a package collects into the same component.
    /// </remarks>
    internal static bool AcceptsUnclassifiedDocument(in ScanComponent component)
    {
        if (component.Status == LicenseStatus.Matched) return false;
        for (var i = 0; i < component.CandidateCount; i++)
        {
            if (component.GetCandidate(i).Evidence.PackageArtifact is not null) return false;
        }

        return true;
    }

    /// <summary>Determines whether a file name contains <c>license</c> or <c>licence</c> and names a document rather than code.</summary>
    internal static bool IsLicenseNamedDocument(string path)
    {
        var name = Path.GetFileName(path.AsSpan());
        var extension = Path.GetExtension(name);
        var stem = Path.GetFileNameWithoutExtension(name);
        return (stem.Contains("license", StringComparison.OrdinalIgnoreCase) || stem.Contains("licence", StringComparison.OrdinalIgnoreCase))
            && (IsDocumentExtension(extension) || EndsWithVersion(stem, extension));
    }

    /// <summary>Determines whether a file has a conventional license name, whatever its extension.</summary>
    internal static bool HasConventionalName(string path)
        => Array.BinarySearch(ConventionalLicenseNames, Path.GetFileNameWithoutExtension(path), StringComparer.OrdinalIgnoreCase) >= 0;

    /// <summary>Determines whether a conventionally named file is a document, so that <c>license.js</c> does not hide the license beside it.</summary>
    internal static bool IsConventionalDocument(string path)
        => HasConventionalName(path) && IsDocumentExtension(Path.GetExtension(path.AsSpan()));

    private static bool IsDocumentExtension(ReadOnlySpan<char> extension)
        => extension.IsEmpty
            || extension.Equals(".txt", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".md", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".rst", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".rtf", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".htm", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".html", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase);

    /// <summary>Recognizes the end of <c>LICENSE-2.0</c>. A digit is required on both sides, because <c>license.so.1</c> is not a version of a license.</summary>
    private static bool EndsWithVersion(ReadOnlySpan<char> stem, ReadOnlySpan<char> extension)
        => extension.Length > 1 && !extension[1..].ContainsAnyExceptInRange('0', '9') && !stem.IsEmpty && char.IsAsciiDigit(stem[^1]);

    internal static PackageArtifactCollectionSummary CollectConventional(
        string packageDirectory,
        ScanComponent[] components,
        int componentIndex,
        SpdxLicenseTextMatcher matcher,
        SpdxLicenseIndex spdxLicenseIndex,
        string? collectedPath = null)
    {
        string[] files;
        try
        {
            files = Directory.GetFiles(packageDirectory, "*", SearchOption.TopDirectoryOnly);
        }
        catch (IOException)
        {
            return default;
        }
        catch (UnauthorizedAccessException)
        {
            return default;
        }

        Array.Sort(files, StringComparer.OrdinalIgnoreCase);
        var documentCount = 0;
        var matchedCount = 0;
        var hasConventionalDocument = false;
        // Asked before the loop, because a document of this package recorded there must not count as one recorded by an earlier input.
        var acceptsUnclassified = AcceptsUnclassifiedDocument(components[componentIndex]);
        for (var index = 0; index < files.Length; index++)
        {
            if (!HasConventionalName(files[index])) continue;
            hasConventionalDocument |= IsConventionalDocument(files[index]);
            if (collectedPath is not null && PathEquals(GetLogicalPath(packageDirectory, files[index]), collectedPath)) continue;
            if (!TryCollectFile(packageDirectory, files[index], components, componentIndex, matcher, spdxLicenseIndex, out var matched)) continue;
            documentCount++;
            if (matched) matchedCount++;
        }

        if (!hasConventionalDocument && acceptsUnclassified && components[componentIndex].Status != LicenseStatus.Matched)
        {
            for (var index = 0; index < files.Length; index++)
            {
                if (!IsLicenseNamedDocument(files[index]) || HasConventionalName(files[index])) continue;
                if (TryCollectFile(packageDirectory, files[index], components, componentIndex, matcher, spdxLicenseIndex, out _, classify: false)) documentCount++;
            }
        }

        return new PackageArtifactCollectionSummary(1, documentCount, matchedCount);
    }

    internal static PackageArtifactCollectionSummary CollectDeclared(
        string packageDirectory,
        ReadOnlySpan<byte> relativePathUtf8,
        string? pathPrefix,
        ScanComponent[] components,
        int componentIndex,
        SpdxLicenseTextMatcher matcher,
        SpdxLicenseIndex spdxLicenseIndex)
    {
        if (relativePathUtf8.IsEmpty) return default;
        var relativePath = System.Text.Encoding.UTF8.GetString(relativePathUtf8);
        if (!string.IsNullOrEmpty(pathPrefix)) relativePath = Path.Combine(pathPrefix, relativePath);
        var path = TryResolveContainedFile(packageDirectory, relativePath);
        if (path is null) return new PackageArtifactCollectionSummary(1, 0, 0);
        return TryCollectFile(packageDirectory, path, components, componentIndex, matcher, spdxLicenseIndex, out var matched)
            ? new PackageArtifactCollectionSummary(1, 1, matched ? 1 : 0)
            : new PackageArtifactCollectionSummary(1, 0, 0);
    }

    /// <summary>Records a declared file that is not where the package says. A path leaving the package is not repeated in the evidence.</summary>
    internal static void AddMissing(string packageDirectory, ReadOnlySpan<byte> relativePathUtf8, ScanComponent[] components, int componentIndex, string corpusVersion)
    {
        var path = TryResolveContainedPath(packageDirectory, System.Text.Encoding.UTF8.GetString(relativePathUtf8));
        AddUnread(components, componentIndex, path is null ? "(outside the package)" : GetLogicalPath(packageDirectory, path), corpusVersion);
    }

    internal static PackageArtifactCollectionSummary Add(PackageArtifactCollectionSummary left, PackageArtifactCollectionSummary right)
        => new(left.TargetCount + right.TargetCount, left.DocumentCount + right.DocumentCount, left.MatchedCount + right.MatchedCount);

    internal static string? TryResolveContainedDirectory(string rootDirectory, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathFullyQualified(relativePath)) return null;
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDirectory));
        var candidate = Path.GetFullPath(relativePath.Replace('/', Path.DirectorySeparatorChar), root);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return candidate.Length > root.Length
            && candidate.StartsWith(root, comparison)
            && Path.EndsInDirectorySeparator(candidate.AsSpan(0, root.Length + 1))
            && Directory.Exists(candidate)
            ? candidate
            : null;
    }

    private static bool TryCollectFile(
        string packageDirectory,
        string licensePath,
        ScanComponent[] components,
        int componentIndex,
        SpdxLicenseTextMatcher matcher,
        SpdxLicenseIndex spdxLicenseIndex,
        out bool matched,
        bool classify = true)
    {
        matched = false;
        if (!TryReadBounded(licensePath, matcher.MaximumTextBytes, out var content, out var length))
        {
            AddUnread(packageDirectory, licensePath, components, componentIndex, matcher.CorpusVersion);
            return false;
        }

        try
        {
            var bytes = content.AsSpan(0, length);
            var logicalPath = GetLogicalPath(packageDirectory, licensePath);
            var artifact = GetArtifact(components[componentIndex]);
            var licenseId = string.Empty;
            var matcherId = PackageArtifactEvidence.UnclassifiedMatcherId;
            if (classify)
            {
                matched = matcher.TryMatch(SkipUtf8Bom(bytes), out licenseId, out var matchKind);
                matcherId = matched ? matchKind.ToMatcherId() : "spdx-template";
            }

            var evidence = new LicenseEvidence(
                LicenseEvidenceKind.PackageArtifact,
                PackageArtifact: PackageArtifactEvidence.Create(artifact, logicalPath, bytes, matcher.CorpusVersion, matcherId));
            LicenseCandidate candidate;
            if (matched)
            {
                candidate = LicenseCandidateFactory.Create(
                    LicenseCandidateSource.PackageArtifact,
                    LicenseCandidateKind.License,
                    Utf8Slice.FromString(licenseId),
                    spdxLicenseIndex,
                    evidence);
            }
            else
            {
                candidate = new LicenseCandidate(
                    LicenseCandidateSource.PackageArtifact,
                    LicenseCandidateKind.License,
                    default,
                    default,
                    LicenseStatus.Unknown,
                    false,
                    classify ? LicenseCandidateWarnings.SourceLicenseNotDetected : LicenseCandidateWarnings.None,
                    evidence);
            }

            components[componentIndex] = LicenseReconciler.AddCandidate(components[componentIndex], candidate);
            return true;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(content);
        }
    }

    /// <summary>Records a selected document that could not be read, so its absence is not mistaken for a package without one.</summary>
    internal static void AddUnread(string packageDirectory, string licensePath, ScanComponent[] components, int componentIndex, string corpusVersion)
        => AddUnread(components, componentIndex, GetLogicalPath(packageDirectory, licensePath), corpusVersion);

    private static void AddUnread(ScanComponent[] components, int componentIndex, string logicalPath, string corpusVersion)
    {
        var evidence = new LicenseEvidence(
            LicenseEvidenceKind.PackageArtifact,
            PackageArtifact: PackageArtifactEvidence.CreateUnread(GetArtifact(components[componentIndex]), logicalPath, corpusVersion));
        components[componentIndex] = LicenseReconciler.AddCandidate(
            components[componentIndex],
            new LicenseCandidate(LicenseCandidateSource.PackageArtifact, LicenseCandidateKind.License, default, default, LicenseStatus.Unknown, false, LicenseCandidateWarnings.None, evidence));
    }

    private static bool PathEquals(string left, string right)
        => string.Equals(left, right, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static string GetLogicalPath(string packageDirectory, string licensePath)
        => Path.GetRelativePath(packageDirectory, licensePath).Replace(Path.DirectorySeparatorChar, '/');

    private static string GetArtifact(in ScanComponent component)
        => component.Purl.IsEmpty ? component.SourceId.ToString() : component.Purl.ToString();

    private static string? TryResolveContainedFile(string packageDirectory, string relativePath)
        => TryResolveContainedPath(packageDirectory, relativePath) is { } path && File.Exists(path) ? path : null;

    private static string? TryResolveContainedPath(string packageDirectory, string relativePath)
    {
        // A package writes this path, and a null character in it would make the path functions throw and end the whole scan.
        if (string.IsNullOrWhiteSpace(relativePath) || relativePath.Contains('\0') || Path.IsPathFullyQualified(relativePath)) return null;
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(packageDirectory));
        var candidate = Path.GetFullPath(Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return candidate.Length > root.Length
            && candidate.StartsWith(root, comparison)
            && Path.EndsInDirectorySeparator(candidate.AsSpan(0, root.Length + 1))
            ? candidate
            : null;
    }

    private static bool TryReadBounded(string path, int maximumBytes, out byte[] content, out int length)
    {
        content = [];
        length = 0;
        try
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.SequentialScan);
            var fileLength = RandomAccess.GetLength(handle);
            if (fileLength <= 0 || fileLength > maximumBytes || fileLength > int.MaxValue) return false;
            content = ArrayPool<byte>.Shared.Rent((int)fileLength);
            while (length < fileLength)
            {
                var read = RandomAccess.Read(handle, content.AsSpan(length, (int)fileLength - length), length);
                if (read == 0) break;
                length += read;
            }

            if (length == fileLength) return true;
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        if (content.Length != 0) ArrayPool<byte>.Shared.Return(content);
        content = [];
        length = 0;
        return false;
    }

    private static ReadOnlySpan<byte> SkipUtf8Bom(ReadOnlySpan<byte> value)
        => value.Length >= 3 && value[0] == 0xef && value[1] == 0xbb && value[2] == 0xbf ? value[3..] : value;
}

internal static class PackageArtifactComponentIndex
{
    internal static int[] Rent(ReadOnlySpan<ScanComponent> components, string ecosystem, out int length)
    {
        length = GetTableLength(components.Length);
        var table = ArrayPool<int>.Shared.Rent(length);
        table.AsSpan(0, length).Clear();
        var mask = length - 1;
        for (var index = 0; index < components.Length; index++)
        {
            if (!string.Equals(components[index].Ecosystem, ecosystem, StringComparison.OrdinalIgnoreCase)) continue;
            var slot = (int)(Fnv1a.Hash(components[index].SourceId.Span) & (uint)mask);
            while (table[slot] != 0) slot = (slot + 1) & mask;
            table[slot] = index + 1;
        }

        return table;
    }

    internal static int Find(ReadOnlySpan<ScanComponent> components, ReadOnlySpan<int> table, ReadOnlySpan<byte> sourceId)
    {
        var mask = table.Length - 1;
        var slot = (int)(Fnv1a.Hash(sourceId) & (uint)mask);
        while (true)
        {
            var stored = table[slot];
            if (stored == 0) return -1;
            var index = stored - 1;
            if (components[index].SourceId.Span.SequenceEqual(sourceId)) return index;
            slot = (slot + 1) & mask;
        }
    }

    /// <summary>Marks every component with this source id and version. Components of several inputs can share a source id.</summary>
    internal static void Mark(ReadOnlySpan<ScanComponent> components, ReadOnlySpan<int> table, ReadOnlySpan<byte> sourceId, ReadOnlySpan<byte> version, Span<bool> marks)
    {
        var mask = table.Length - 1;
        var slot = (int)(Fnv1a.Hash(sourceId) & (uint)mask);
        while (table[slot] != 0)
        {
            var index = table[slot] - 1;
            if (components[index].SourceId.Span.SequenceEqual(sourceId) && components[index].Version.Span.SequenceEqual(version)) marks[index] = true;
            slot = (slot + 1) & mask;
        }
    }

    internal static int FindNormalizedPython(
        ReadOnlySpan<ScanComponent> components,
        ReadOnlySpan<int> table,
        ReadOnlySpan<byte> name,
        ReadOnlySpan<byte> version)
    {
        var hash = HashNormalizedPythonName(name);
        hash = Fnv1a.Hash("@"u8, hash);
        hash = Fnv1a.Hash(version, hash);
        var mask = table.Length - 1;
        var slot = (int)(hash & (uint)mask);
        while (true)
        {
            var stored = table[slot];
            if (stored == 0) return -1;
            var index = stored - 1;
            var sourceId = components[index].SourceId.Span;
            var separator = sourceId.LastIndexOf((byte)'@');
            if (separator > 0
                && sourceId[(separator + 1)..].SequenceEqual(version)
                && PythonNameEquals(sourceId[..separator], name)) return index;
            slot = (slot + 1) & mask;
        }
    }

    private static int GetTableLength(int count)
        => count <= 1 ? 4 : (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)Math.Min(count, 1 << 29) * 2);

    private static uint HashNormalizedPythonName(ReadOnlySpan<byte> value)
    {
        var hash = Fnv1a.OffsetBasis;
        Span<byte> currentBuffer = stackalloc byte[1];
        var separator = false;
        for (var index = 0; index < value.Length; index++)
        {
            var current = value[index];
            if (current is (byte)'.' or (byte)'_' or (byte)'-')
            {
                if (separator) continue;
                current = (byte)'-';
                separator = true;
            }
            else
            {
                separator = false;
                if (current is >= (byte)'A' and <= (byte)'Z') current += 32;
            }

            currentBuffer[0] = current;
            hash = Fnv1a.Hash(currentBuffer, hash);
        }

        return hash;
    }

    private static bool PythonNameEquals(ReadOnlySpan<byte> normalized, ReadOnlySpan<byte> value)
    {
        var normalizedIndex = 0;
        var separator = false;
        for (var index = 0; index < value.Length; index++)
        {
            var current = value[index];
            if (current is (byte)'.' or (byte)'_' or (byte)'-')
            {
                if (separator) continue;
                current = (byte)'-';
                separator = true;
            }
            else
            {
                separator = false;
                if (current is >= (byte)'A' and <= (byte)'Z') current += 32;
            }

            if ((uint)normalizedIndex >= (uint)normalized.Length || normalized[normalizedIndex++] != current) return false;
        }

        return normalizedIndex == normalized.Length;
    }
}

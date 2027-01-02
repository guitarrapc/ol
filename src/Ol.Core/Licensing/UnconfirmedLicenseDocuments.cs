namespace Ol.Core.Licensing;

/// <summary>Identifies why Ol cannot say what a license document contains.</summary>
public enum UnconfirmedDocumentKind : byte
{
    /// <summary>Nothing is unconfirmed.</summary>
    None,

    /// <summary>Ol read the document and identified no license in it.</summary>
    NotRecognized,

    /// <summary>Ol identified a license, and no rule explains some of the other words.</summary>
    Unexplained,

    /// <summary>The package declares a license file that the scan did not read.</summary>
    FileNotCollected,

    /// <summary>The package metadata holds a license text that the scan did not read.</summary>
    TextNotCollected,

    /// <summary>The package names its license only by a URL that the scan neither read nor recognized.</summary>
    LocationNotCollected,

    /// <summary>The report does not say whether the document holds unexplained text, so it has to be produced again.</summary>
    NotMeasured,
}

/// <summary>Provides stable UTF-8 identifiers for why a document is unconfirmed.</summary>
public static class UnconfirmedDocumentIdentifiers
{
    /// <summary>Returns the identifier. Reasons that an unresolved license shares keep its identifier.</summary>
    public static ReadOnlySpan<byte> ToUtf8(this UnconfirmedDocumentKind value) => value switch
    {
        UnconfirmedDocumentKind.NotRecognized => "license_not_recognized"u8,
        UnconfirmedDocumentKind.Unexplained => "license_text_not_explained"u8,
        UnconfirmedDocumentKind.FileNotCollected => "declared_license_file_not_collected"u8,
        UnconfirmedDocumentKind.TextNotCollected => "declared_license_text_not_collected"u8,
        UnconfirmedDocumentKind.LocationNotCollected => "declared_license_location_not_collected"u8,
        UnconfirmedDocumentKind.NotMeasured => "license_text_not_measured"u8,
        _ => default,
    };
}

/// <summary>Represents one license document of a component whose contents are not confirmed.</summary>
/// <param name="CandidateIndex">The candidate that carries the document, or -1 when the report carries no evidence at all.</param>
/// <param name="Kind">Why it is unconfirmed.</param>
public readonly record struct UnconfirmedLicenseDocument(int CandidateIndex, UnconfirmedDocumentKind Kind);

/// <summary>Finds the license documents of a component that are not confirmed.</summary>
/// <remarks>
/// It covers the documents Ol read and the ones a package declares. A repository license file that only GitHub
/// inspected is not one of them, and a component without any document has nothing to confirm.
/// </remarks>
public static class UnconfirmedLicenseDocuments
{
    /// <summary>Returns the unconfirmed documents in candidate order, or an empty array.</summary>
    public static UnconfirmedLicenseDocument[] Find(in ScanComponent component)
    {
        // Ol never resolves a license from no evidence, so such a report lost what it was resolved from.
        if (component.CandidateCount == 0)
        {
            return component.Status == LicenseStatus.Matched ? [new UnconfirmedLicenseDocument(-1, UnconfirmedDocumentKind.NotMeasured)] : [];
        }

        List<UnconfirmedLicenseDocument>? found = null;
        var documents = ReadLicenseDocuments.Find(component);
        for (var i = 0; i < component.CandidateCount; i++)
        {
            var kind = Classify(component, component.GetCandidate(i), documents);
            if (kind != UnconfirmedDocumentKind.None) (found ??= []).Add(new UnconfirmedLicenseDocument(i, kind));
        }

        return found is null ? [] : [.. found];
    }

    /// <summary>Reports whether the scan read a license document of this component.</summary>
    public static bool HasReadDocument(in ScanComponent component)
    {
        for (var i = 0; i < component.CandidateCount; i++)
        {
            if (IsReadDocument(component.GetCandidate(i))) return true;
        }

        return false;
    }

    private static UnconfirmedDocumentKind Classify(in ScanComponent component, in LicenseCandidate candidate, ReadLicenseDocuments documents)
    {
        // Every claim Ol writes names its source. Without one, nothing says what the claim was about or where it came from.
        if (candidate.Source == LicenseCandidateSource.None) return UnconfirmedDocumentKind.NotMeasured;
        if (IsReadDocument(candidate))
        {
            if (candidate.Evidence.PackageArtifact is not { Path.Length: > 0 } document) return UnconfirmedDocumentKind.NotMeasured;
            if (candidate.Status == LicenseStatus.Unknown) return UnconfirmedDocumentKind.NotRecognized;
            return document.Unexplained switch
            {
                null => UnconfirmedDocumentKind.NotMeasured,
                { WordCount: 0 } => UnconfirmedDocumentKind.None,
                _ => UnconfirmedDocumentKind.Unexplained,
            };
        }

        if (candidate.Evidence.DeclaredReference is not { } declared || documents.Contains(component, declared)) return UnconfirmedDocumentKind.None;
        return declared.Kind switch
        {
            DeclaredLicenseReferenceKind.ArtifactPath => UnconfirmedDocumentKind.FileNotCollected,
            DeclaredLicenseReferenceKind.InlineText => UnconfirmedDocumentKind.TextNotCollected,
            // A URL beside a license the same claim states, or one that SPDX lists for a license, is not a document to read.
            // Words that Ol cannot read as a license do not state one, so they leave the URL as the place to look.
            DeclaredLicenseReferenceKind.Location when candidate.Status != LicenseStatus.Matched => UnconfirmedDocumentKind.LocationNotCollected,
            _ => UnconfirmedDocumentKind.None,
        };
    }

    /// <remarks>Either field is enough, so a report that damages one of them does not make the document disappear.</remarks>
    private static bool IsReadDocument(in LicenseCandidate candidate)
        => candidate.Source == LicenseCandidateSource.PackageArtifact || candidate.Evidence.Kind == LicenseEvidenceKind.PackageArtifact;
}

/// <summary>The candidates that hold the documents the scan read; empty when it read none.</summary>
/// <remarks>
/// Each declaration is compared with the read documents. Looking for them again per declaration made
/// a component with many declarations quadratic, including one for which nothing was read at all, and so
/// did walking the declarations that lie between two documents. <paramref name="Scattered"/> is null while
/// the documents are adjacent, which needs no list.
/// </remarks>
internal readonly record struct ReadLicenseDocuments(int First, int End, int[]? Scattered = null)
{
    /// <summary>Finds the read documents once per component.</summary>
    public static ReadLicenseDocuments Find(in ScanComponent component)
    {
        var first = 0;
        var end = 0;
        var count = 0;
        for (var i = 0; i < component.CandidateCount; i++)
        {
            if (component.GetCandidate(i).Evidence.PackageArtifact is null) continue;
            if (end == 0) first = i;
            end = i + 1;
            count++;
        }

        if (count == end - first) return new ReadLicenseDocuments(first, end);
        var scattered = new int[count];
        for (int i = first, next = 0; i < end; i++)
        {
            if (component.GetCandidate(i).Evidence.PackageArtifact is not null) scattered[next++] = i;
        }

        return new ReadLicenseDocuments(first, end, scattered);
    }

    /// <summary>Reports whether a declared file or URL is a document this scan read.</summary>
    /// <remarks>
    /// A publisher often declares the very document a collector then reads. Calling it "not collected"
    /// would send the reader to fetch what the scan already has, so the declared-file and
    /// declared-location mechanisms are left to declarations that were not read, and the outcome of the
    /// read explains the rest.
    /// <para>
    /// A path names a document only together with what it is relative to, so each read document is
    /// compared by exactly one name. A repository file is never the package's file, whatever its path:
    /// it answers only the declared URL that was followed to it. A package document the collector reached
    /// by following a declaration is known by that declaration, because the file can be installed
    /// somewhere else: pip keeps a declared <c>LICENSE.txt</c> under <c>licenses/</c>, where its
    /// installed path spells a different declaration. Only a document found by its conventional name is
    /// known by its installed path. A leading <c>./</c> names the same file and is the one spelling of a
    /// path set aside; a URL is compared exactly.
    /// </para>
    /// </remarks>
    public bool Contains(in ScanComponent component, DeclaredLicenseReference declared)
    {
        string? value = null;
        var count = Scattered?.Length ?? End - First;
        for (var n = 0; n < count; n++)
        {
            if (component.GetCandidate(Scattered is null ? First + n : Scattered[n]).Evidence.PackageArtifact is not { } document) continue;
            value ??= declared.Value.ToString();
            if (declared.Kind == DeclaredLicenseReferenceKind.Location)
            {
                if (document.Origin == PackageArtifactOrigin.RepositoryFile && document.DeclaredPath.Length != 0 && string.Equals(value, document.DeclaredPath, StringComparison.Ordinal)) return true;
            }
            // Only a declared file is compared by path. An embedded text is not a file, whatever value it carries.
            else if (declared.Kind == DeclaredLicenseReferenceKind.ArtifactPath
                && document.Origin == PackageArtifactOrigin.Package
                && IsSameRelativePath(value, document.DeclaredPath.Length != 0 ? document.DeclaredPath : document.Path))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsSameRelativePath(ReadOnlySpan<char> left, ReadOnlySpan<char> right)
    {
        while (left.StartsWith("./")) left = left[2..];
        while (right.StartsWith("./")) right = right[2..];
        return !right.IsEmpty && left.SequenceEqual(right);
    }
}

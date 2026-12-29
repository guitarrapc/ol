using Ol.Core;
using Ol.Core.Licensing;
using Ol.Core.PackageManagers;

namespace Ol.Internals;

/// <summary>Identifies the bounded unresolved-mechanism vocabulary without allocating its display name.</summary>
internal enum UnresolvedMechanismKind : byte
{
    None,
    ExternalEvidenceNotCollected,
    PackageMetadataNotFound,
    DeclaredLicenseFileNotCollected,
    DeclaredLicenseTextNotCollected,
    LicenseNotRecognized,
    LicenseNotDetected,
    DeclaredLicenseLocationNotCollected,
    LicenseClassifierNotSpecific,
    PackageMetadataNoPurl,
    PackageMetadataUnversionedPurl,
    UnsupportedPackageMetadata,
    UnsupportedSourceRepository,
    SourceRepositorySubdirectory,
    SourceRepositoryUnavailable,
    SourceRepositoryFetchFailed,
    PackageMetadataFetchFailed,
}

/// <summary>
/// Names the one mechanism that left a component's license unresolved, and the place evidence pointed at.
/// </summary>
/// <remarks>
/// A status alone does not tell a reviewer what to do next; the mechanism does: wait for Ol to gain a
/// capability, open a document, or ask the publisher. Both the scan report's unresolved section and the
/// <c>check</c> violation table answer that question about the same components, so one vocabulary and one
/// ranking serve both. A fact carried by only one projection of a run is a fact the reader of the other
/// never gets, and <c>check</c> is the projection a CI job actually reads.
/// </remarks>
internal static class UnresolvedMechanism
{
    /// <summary>Selects the one mechanism that best explains an unresolved component.</summary>
    /// <remarks>
    /// A component can carry several warnings at once, and listing all of them restates plumbing instead of naming
    /// the next action. A component with no mechanism at all yields an empty value: the scan report omits its row
    /// rather than repeating its status, while <c>check</c> still prints the row its violation requires.
    /// <see cref="SelectReason"/> holds the order, which is a reported contract rather than an implementation detail.
    /// </remarks>
    internal static bool TryGetReason(in ScanComponent component, out UnresolvedMechanismKind reason)
    {
        reason = SelectReason(CollectEvidence(component));
        return reason != UnresolvedMechanismKind.None;
    }

    /// <summary>Returns the stable UTF-8 identifier for one mechanism.</summary>
    internal static ReadOnlySpan<byte> GetNameUtf8(UnresolvedMechanismKind reason) => reason switch
    {
        UnresolvedMechanismKind.ExternalEvidenceNotCollected => "external_evidence_not_collected"u8,
        UnresolvedMechanismKind.PackageMetadataNotFound => "package_metadata_not_found"u8,
        UnresolvedMechanismKind.DeclaredLicenseFileNotCollected => "declared_license_file_not_collected"u8,
        UnresolvedMechanismKind.DeclaredLicenseTextNotCollected => "declared_license_text_not_collected"u8,
        UnresolvedMechanismKind.LicenseNotRecognized => "license_not_recognized"u8,
        UnresolvedMechanismKind.LicenseNotDetected => "license_not_detected"u8,
        UnresolvedMechanismKind.DeclaredLicenseLocationNotCollected => "declared_license_location_not_collected"u8,
        UnresolvedMechanismKind.LicenseClassifierNotSpecific => "license_classifier_not_specific"u8,
        UnresolvedMechanismKind.PackageMetadataNoPurl => "package_metadata_no_purl"u8,
        UnresolvedMechanismKind.PackageMetadataUnversionedPurl => "package_metadata_unversioned_purl"u8,
        UnresolvedMechanismKind.UnsupportedPackageMetadata => "unsupported_package_metadata"u8,
        UnresolvedMechanismKind.UnsupportedSourceRepository => "unsupported_source_repository"u8,
        UnresolvedMechanismKind.SourceRepositorySubdirectory => "source_repository_subdirectory"u8,
        UnresolvedMechanismKind.SourceRepositoryUnavailable => "source_repository_unavailable"u8,
        UnresolvedMechanismKind.SourceRepositoryFetchFailed => "source_repository_fetch_failed"u8,
        UnresolvedMechanismKind.PackageMetadataFetchFailed => "package_metadata_fetch_failed"u8,
        _ => "no mechanism reported"u8,
    };

    /// <summary>
    /// Reduces a component's candidates to the facts the ranking asks about.
    /// </summary>
    /// <remarks>
    /// Declared references and the family classifier are derived here rather than recorded by each provider, because
    /// what a reviewer does next follows from the kind of place a publisher named and from nothing else. Several
    /// sources can each declare a different kind for one component, so the flags accumulate and the ranking picks the
    /// strongest present rather than whichever source spoke first.
    /// </remarks>
    private static Evidence CollectEvidence(in ScanComponent component)
    {
        // Derived rather than recorded, because the report already carries it in typed form: a warning
        // restating a field would be the same mistake the three retired NuGet license warnings were. It
        // also makes the mechanism independent of whether the run collected anything, which the two
        // failures it replaces were not — collection invented a repository outcome for it, and
        // --no-external-evidence left it with nothing said at all.
        var evidence = new Evidence { NoPurl = component.Purl.IsEmpty };
        var documents = FindReadDocuments(component);
        for (var i = 0; i < component.CandidateCount; i++)
        {
            var candidate = component.GetCandidate(i);
            evidence.Warnings |= candidate.Warnings;
            switch (candidate.Evidence.DeclaredReference?.Kind)
            {
                case DeclaredLicenseReferenceKind.ArtifactPath: evidence.DeclaredFile = evidence.DeclaredFile || !WasRead(component, documents, candidate.Evidence.DeclaredReference!); break;
                case DeclaredLicenseReferenceKind.InlineText: evidence.DeclaredText = true; break;
                case DeclaredLicenseReferenceKind.Location: evidence.DeclaredLocation = evidence.DeclaredLocation || !WasRead(component, documents, candidate.Evidence.DeclaredReference!); break;
            }

            evidence.FamilyClassifier |= candidate.Status == LicenseStatus.Ambiguous && PyPiLicenseClassifier.IsNotSpecific(candidate.Raw.Span);
        }

        return evidence;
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
    private static bool WasRead(in ScanComponent component, ReadDocuments documents, DeclaredLicenseReference declared)
    {
        string? value = null;
        for (var i = documents.First; i < documents.End; i++)
        {
            if (component.GetCandidate(i).Evidence.PackageArtifact is not { } document) continue;
            value ??= declared.Value.ToString();
            if (declared.Kind == DeclaredLicenseReferenceKind.Location)
            {
                if (document.Origin == PackageArtifactOrigin.RepositoryFile && document.DeclaredPath.Length != 0 && string.Equals(value, document.DeclaredPath, StringComparison.Ordinal)) return true;
            }
            else if (document.Origin == PackageArtifactOrigin.Package
                && IsSameRelativePath(value, document.DeclaredPath.Length != 0 ? document.DeclaredPath : document.Path))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The span of candidates that holds every document the scan read; empty when it read none.</summary>
    private readonly record struct ReadDocuments(int First, int End);

    /// <summary>Finds the read documents once per component.</summary>
    /// <remarks>
    /// Each declaration is compared with the read documents. Looking for them again per declaration made
    /// a component with many declarations quadratic, including one for which nothing was read at all.
    /// </remarks>
    private static ReadDocuments FindReadDocuments(in ScanComponent component)
    {
        var first = 0;
        var end = 0;
        for (var i = 0; i < component.CandidateCount; i++)
        {
            if (component.GetCandidate(i).Evidence.PackageArtifact is null) continue;
            if (end == 0) first = i;
            end = i + 1;
        }

        return new ReadDocuments(first, end);
    }

    private static bool IsSameRelativePath(ReadOnlySpan<char> left, ReadOnlySpan<char> right)
    {
        while (left.StartsWith("./")) left = left[2..];
        while (right.StartsWith("./")) right = right[2..];
        return !right.IsEmpty && left.SequenceEqual(right);
    }

    /// <summary>Ranks the mechanisms from the most specific and actionable to the most general.</summary>
    private static UnresolvedMechanismKind SelectReason(Evidence evidence)
    {
        // Collection that never ran, or a registry that answered "no such package", settles the component: no later
        // mechanism can explain more than the fact that there was nothing to explain.
        if (evidence.Has(LicenseCandidateWarnings.ExternalEvidenceNotCollected)) return UnresolvedMechanismKind.ExternalEvidenceNotCollected;
        if (evidence.Has(LicenseCandidateWarnings.PackageMetadataNotFound)) return UnresolvedMechanismKind.PackageMetadataNotFound;

        // A document that certainly answers the question outranks any outcome about where Ol looked.
        if (evidence.DeclaredFile) return UnresolvedMechanismKind.DeclaredLicenseFileNotCollected;
        if (evidence.DeclaredText) return UnresolvedMechanismKind.DeclaredLicenseTextNotCollected;

        // A document Ol did read but could not classify still points at something to open.
        if (evidence.Has(LicenseCandidateWarnings.SourceLicenseNotRecognized)) return UnresolvedMechanismKind.LicenseNotRecognized;
        if (evidence.Has(LicenseCandidateWarnings.SourceLicenseNotDetected)) return UnresolvedMechanismKind.LicenseNotDetected;

        // A URL may lead anywhere, so it ranks below a named document; a family classifier names no place at all.
        if (evidence.DeclaredLocation) return UnresolvedMechanismKind.DeclaredLicenseLocationNotCollected;
        if (evidence.FamilyClassifier) return UnresolvedMechanismKind.LicenseClassifierNotSpecific;

        // A component no registry could be asked about also has no repository, because nothing produced one. Naming
        // the repository would report the consequence and send the reader hunting for something never sought.
        // No identity at all comes first in this family: the other two have a purl that could not be used, while
        // this one has nothing to use, and no evidence any source could add would change that.
        if (evidence.NoPurl) return UnresolvedMechanismKind.PackageMetadataNoPurl;
        if (evidence.Has(LicenseCandidateWarnings.PackageMetadataUnversionedPurl)) return UnresolvedMechanismKind.PackageMetadataUnversionedPurl;
        if (evidence.Has(LicenseCandidateWarnings.UnsupportedPackageMetadata)) return UnresolvedMechanismKind.UnsupportedPackageMetadata;

        // Last come the outcomes that describe only where Ol looked, ending with the two that a later run may change.
        if (evidence.Has(LicenseCandidateWarnings.UnsupportedSourceRepository)) return UnresolvedMechanismKind.UnsupportedSourceRepository;
        if (evidence.Has(LicenseCandidateWarnings.SourceRepositorySubdirectory)) return UnresolvedMechanismKind.SourceRepositorySubdirectory;
        if (evidence.Has(LicenseCandidateWarnings.SourceRepositoryUnavailable)) return UnresolvedMechanismKind.SourceRepositoryUnavailable;
        if (evidence.Has(LicenseCandidateWarnings.SourceRepositoryFetchFailed)) return UnresolvedMechanismKind.SourceRepositoryFetchFailed;
        if (evidence.Has(LicenseCandidateWarnings.PackageMetadataFetchFailed)) return UnresolvedMechanismKind.PackageMetadataFetchFailed;

        return UnresolvedMechanismKind.None;
    }

    /// <summary>The facts about one component that decide which unresolved mechanism is reported.</summary>
    private struct Evidence
    {
        public LicenseCandidateWarnings Warnings;
        public bool DeclaredFile;
        public bool DeclaredText;
        public bool DeclaredLocation;
        public bool FamilyClassifier;
        public bool NoPurl;

        public readonly bool Has(LicenseCandidateWarnings warning) => (Warnings & warning) != 0;
    }

    /// <summary>Returns the location that goes with this reason, or an empty value.</summary>
    /// <remarks>
    /// The reference is looked up from the reason, in this order:
    /// <list type="bullet">
    /// <item><c>license_not_recognized</c>: the license URL of a repository license file GitHub could not
    /// identify; else, for a document Ol read and could not identify, the declared URL that was followed
    /// to a repository file or the path inside the package; else empty.</item>
    /// <item><c>unsupported_source_repository</c>: the repository value Ol cannot collect from; else empty.</item>
    /// <item>Any other reason: a declared file the scan did not read; else a declared URL it did not read;
    /// else empty. Embedded text has an empty value and is skipped.</item>
    /// </list>
    /// When several candidates qualify equally, the first one is used, so the order of candidates can
    /// decide between two unread URLs. Ol does not construct a URL that evidence did not supply.
    /// </remarks>
    internal static string GetReference(in ScanComponent component, UnresolvedMechanismKind reason)
    {
        if (reason == UnresolvedMechanismKind.LicenseNotRecognized)
        {
            // A repository URL can be opened as it stands, so it is preferred over a path.
            for (var i = 0; i < component.CandidateCount; i++)
            {
                var candidate = component.GetCandidate(i);
                if ((candidate.Warnings & LicenseCandidateWarnings.SourceLicenseNotRecognized) != 0
                    && candidate.Evidence.SourceRepository is { LicenseUrl.Length: > 0 } evidence)
                {
                    return evidence.LicenseUrl;
                }
            }

            for (var i = 0; i < component.CandidateCount; i++)
            {
                var candidate = component.GetCandidate(i);
                if (UnidentifiedLicenseDocuments.GetPath(candidate) is not { } path) continue;
                var document = candidate.Evidence.PackageArtifact!;
                return document.Origin == PackageArtifactOrigin.RepositoryFile && document.DeclaredPath.Length != 0 ? document.DeclaredPath : path;
            }

            // The reason is about a document no evidence locates. GitHub can report a license file
            // without its URL. A place another source declared is not that document.
            return string.Empty;
        }

        if (reason == UnresolvedMechanismKind.UnsupportedSourceRepository)
        {
            for (var i = 0; i < component.CandidateCount; i++)
            {
                var candidate = component.GetCandidate(i);
                if ((candidate.Warnings & LicenseCandidateWarnings.UnsupportedSourceRepository) != 0 && !candidate.Raw.IsEmpty) return candidate.Raw.ToString();
            }

            return string.Empty;
        }

        // Embedded text names no place at all and is retained with an empty value by design, so it is
        // skipped rather than returned: reporting it would print a blank reference.
        var documents = FindReadDocuments(component);
        var best = -1;
        var bestRank = 0;
        for (var i = 0; i < component.CandidateCount && bestRank < 2; i++)
        {
            if (component.GetCandidate(i).Evidence.DeclaredReference is not { Value.IsEmpty: false } declared) continue;
            var rank = declared.Kind == DeclaredLicenseReferenceKind.ArtifactPath ? 2 : 1;
            if (rank > bestRank && !WasRead(component, documents, declared)) (best, bestRank) = (i, rank);
        }

        return best >= 0 ? component.GetCandidate(best).Evidence.DeclaredReference!.Value.ToString() : string.Empty;
    }
}

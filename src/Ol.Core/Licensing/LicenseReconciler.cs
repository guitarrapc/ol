using System.Buffers;
using Ol.Core.PackageManagers;
using Ol.Core.Spdx;

namespace Ol.Core.Licensing;

/// <summary>
/// Reconciles license candidates from all available evidence sources.
/// </summary>
public static class LicenseReconciler
{
    /// <summary>
    /// Adds a candidate and recalculates the component's display license, status, and warnings.
    /// </summary>
    /// <param name="component">The component to enrich.</param>
    /// <param name="candidate">The additional candidate.</param>
    /// <returns>The reconciled component.</returns>
    public static ScanComponent AddCandidate(ScanComponent component, LicenseCandidate candidate)
    {
        if (component.PrimaryCandidate.Source == LicenseCandidateSource.None)
        {
            return Reconcile(component with { PrimaryCandidate = candidate });
        }

        var additional = new LicenseCandidate[component.AdditionalCandidates.Length + 1];
        component.AdditionalCandidates.CopyTo(additional, 0);
        additional[^1] = candidate;
        return Reconcile(component with { AdditionalCandidates = additional });
    }

    /// <summary>
    /// Reconciles all candidates for a component.
    /// </summary>
    /// <param name="component">The component to reconcile.</param>
    /// <returns>The reconciled component.</returns>
    public static ScanComponent Reconcile(ScanComponent component)
    {
        var matched = ArrayPool<Utf8Slice>.Shared.Rent(component.CandidateCount);
        var hasInvalid = false;
        var hasAmbiguous = false;
        // A text Ol read, or a listed license it read, outranks a claim it could not read.
        var hasRead = false;
        var hasError = false;
        var matchedCount = 0;
        var candidateWarnings = LicenseCandidateWarnings.None;
        var (hasDeclaration, hasSingleDeclaration) = FindReadDeclaration(component);
        try
        {
            for (var i = 0; i < component.CandidateCount; i++)
            {
                var candidate = component.GetCandidate(i);
                candidateWarnings |= candidate.Warnings;
                switch (candidate.Status)
                {
                    case LicenseStatus.Matched:
                        matchedCount = AddExpression(matched, matchedCount, candidate.Normalized);
                        break;
                    case LicenseStatus.Invalid:
                        hasInvalid = true;
                        break;
                    case LicenseStatus.Ambiguous:
                        hasAmbiguous = true;
                        hasRead |= candidate.Kind == LicenseCandidateKind.SharedText || candidate.Evidence.ListingEntry == SbomListingEntry.Read;
                        break;
                    case LicenseStatus.Error:
                        hasError = true;
                        break;
                }
            }

            // Every claim, detections included, has to agree before a detection is set aside. Beside a declaration that
            // Ol read, or whose spelling names another license, the result is then what the other evidence states, never
            // what the detections add to it.
            var agreed = default(Utf8Slice);
            if (matchedCount == 1 && (hasDeclaration || HoldsKnownSpellingOfAnotherLicense(component, matched[0])))
            {
                agreed = matched[0];
                matchedCount = AddStatedExpressions(component, matched);
                if (matchedCount == 0 && !FindContradictingText(component, agreed).IsEmpty)
                {
                    // The detections resolve nothing, but a license text that contradicts them is still a conflict.
                    matched[0] = agreed;
                    matchedCount = 1;
                }
            }

            var contradiction = matchedCount == 1 ? FindContradictingText(component, matched[0]) : default;
            var isOpenListing = matchedCount == 1 && HoldsOpenListedLicense(component, matched[0]);
            // The agreed expression says more than the other evidence only because of a detection. A declared listing that
            // stays open can still mean that, unless a single declaration already said otherwise.
            if (matchedCount == 1 && contradiction.IsEmpty && !agreed.IsEmpty
                && !SpdxExpressionRelation.IsAccountedFor(agreed.Span, matched[0].Span)
                && (hasSingleDeclaration || !HoldsOpenDeclaredListing(component, matched[0])))
            {
                contradiction = agreed;
            }

            var failedText = matchedCount == 0 && hasAmbiguous ? FindUnnamedFailedText(component, out contradiction) : default;
            var (license, status) = matchedCount switch
            {
                0 when !failedText.IsEmpty => (LicenseText.Conflict(contradiction, failedText), LicenseStatus.Conflict),
                1 when !contradiction.IsEmpty => (LicenseText.Conflict(matched[0], contradiction), LicenseStatus.Conflict),
                1 when isOpenListing => (DisplayClaims(matched[0], false, component.PrimaryCandidate, component.AdditionalCandidates), LicenseStatus.Ambiguous),
                1 => (matched[0], LicenseStatus.Matched),
                > 1 => (LicenseText.Conflict(matched[0], matched[1]), LicenseStatus.Conflict),
                _ when hasInvalid && !hasRead => (DisplayUnresolved(component.PrimaryCandidate, component.AdditionalCandidates), LicenseStatus.Invalid),
                _ when hasAmbiguous => (DisplayUnresolved(component.PrimaryCandidate, component.AdditionalCandidates), LicenseStatus.Ambiguous),
                _ when hasError => (default(Utf8Slice), LicenseStatus.Error),
                _ => (default(Utf8Slice), LicenseStatus.Unknown),
            };

            return component with { License = license, Status = status, Warnings = candidateWarnings };
        }
        finally
        {
            Array.Clear(matched, 0, component.CandidateCount);
            ArrayPool<Utf8Slice>.Shared.Return(matched);
        }
    }

    /// <summary>Shows a license or a shared text and the other claims policy evaluates beside it.</summary>
    /// <remarks>
    /// Such a claim can be what stops the component, so a report that shows the first value alone would name only
    /// licenses the allow-list may hold. A claim of the license or of one of the text's own identifiers adds nothing. Ol writes a set of licenses
    /// with <c>;</c> and policy reads it, but not free text with the same spelling, so that is shown as a quotation.
    /// </remarks>
    /// <param name="first">The value to show first.</param>
    /// <param name="isSet">Whether <paramref name="first"/> is a set of licenses that Ol wrote.</param>
    /// <param name="primary">The first candidate of the component.</param>
    /// <param name="additional">The other candidates of the component.</param>
    internal static Utf8Slice DisplayClaims(Utf8Slice first, bool isSet, in LicenseCandidate primary, ReadOnlySpan<LicenseCandidate> additional)
    {
        var shown = new List<Utf8Slice> { first };
        HashSet<Utf8Slice>? seen = null;
        for (var i = -1; i < additional.Length; i++)
        {
            var candidate = i < 0 ? primary : additional[i];
            if (candidate.Normalized.IsEmpty) continue;
            var claim = ShowClaim(candidate);
            if (claim.Equals(first) || isSet && IsMember(claim.Span, first.Span)) continue;
            if ((seen ??= []).Add(claim)) shown.Add(claim);
        }

        return LicenseText.WithUncertainty(shown);
    }

    /// <summary>Shows the claims of a component when none of them resolves a license.</summary>
    /// <remarks>
    /// The first one is what Ol could read best. A value that is the only one stated is shown as the source wrote it.
    /// </remarks>
    internal static Utf8Slice DisplayUnresolved(in LicenseCandidate primary, ReadOnlySpan<LicenseCandidate> additional)
    {
        var first = primary;
        foreach (ref readonly var candidate in additional)
        {
            if (Rank(candidate) > Rank(first)) first = candidate;
        }

        var hasOther = IsOther(primary, first);
        foreach (ref readonly var candidate in additional)
        {
            hasOther |= IsOther(candidate, first);
        }

        if (hasOther) return DisplayClaims(ShowClaim(first), IsSet(first), primary, additional);
        return LicenseText.WithUncertainty(first.Evidence.ListingEntry == SbomListingEntry.Read ? first.Normalized : first.Raw);

        static bool IsOther(in LicenseCandidate candidate, in LicenseCandidate first)
            => !candidate.Normalized.IsEmpty && (!candidate.Normalized.Equals(first.Normalized) || IsSet(candidate) != IsSet(first));

        static int Rank(in LicenseCandidate candidate) => candidate.Status switch
        {
            LicenseStatus.Ambiguous when candidate.Kind == LicenseCandidateKind.SharedText => 4,
            LicenseStatus.Ambiguous when candidate.Evidence.ListingEntry == SbomListingEntry.Read => 3,
            LicenseStatus.Invalid => 2,
            LicenseStatus.Ambiguous => 1,
            _ => 0,
        };
    }

    private static Utf8Slice ShowClaim(in LicenseCandidate candidate)
        => !IsSet(candidate) && candidate.Normalized.Span.Contains((byte)';') ? Utf8Slice.FromString($"stated as \"{candidate.Normalized}\"") : candidate.Normalized;

    private static bool IsSet(in LicenseCandidate candidate) => candidate.Kind is LicenseCandidateKind.SharedText or LicenseCandidateKind.LicenseSet;

    private static bool IsMember(ReadOnlySpan<byte> license, ReadOnlySpan<byte> sharedText)
    {
        foreach (var range in sharedText.Split("; "u8))
        {
            if (sharedText[range].SequenceEqual(license)) return true;
        }

        return false;
    }

    /// <summary>
    /// Finds a license text in the package that <paramref name="expression"/> does not account for.
    /// </summary>
    /// <returns>The identifiers of the text, or an empty value when nothing contradicts the expression.</returns>
    /// <remarks>
    /// Which of the identifiers applies is unknown, so the text alone resolves nothing. That it is none of the
    /// licenses the expression names is known, and staying silent about that let a package that declares ISC
    /// and ships the GPL pass as ISC.
    /// </remarks>
    private static Utf8Slice FindContradictingText(in ScanComponent component, Utf8Slice expression)
    {
        for (var i = 0; i < component.CandidateCount; i++)
        {
            var candidate = component.GetCandidate(i);
            if (candidate.Kind == LicenseCandidateKind.SharedText
                && !SpdxExpressionRelation.NamesSharedText(expression.Span, candidate.Normalized.Span))
            {
                return candidate.Normalized;
            }

            if (IsFailedText(candidate) && !SpdxExpressionRelation.NamesSharedText(expression.Span, candidate.Raw.Span))
            {
                return candidate.Raw;
            }
        }

        return default;
    }

    /// <summary>Tests whether a candidate is a license text that failed to match.</summary>
    /// <remarks>It states no license, and keeps the identifier its URL names only as the raw value.</remarks>
    internal static bool IsFailedText(in LicenseCandidate candidate)
        => candidate.Status == LicenseStatus.Unknown && candidate.Evidence.PackageArtifact is not null && !candidate.Raw.IsEmpty;

    /// <summary>Finds a text that failed to match and that the claims of an ambiguous component do not name.</summary>
    /// <param name="component">The component, in which no expression resolved.</param>
    /// <param name="claim">What the text contradicts.</param>
    /// <returns>The identifier of the failed text, or an empty value.</returns>
    /// <remarks>
    /// Every shared text and every listing has to name it. One entry of a listing is enough, but a listing does not speak
    /// for another one: a detected listing that holds Apache-2.0 does not settle a declared one that does not. Without
    /// this, a changed Apache-2.0 text beside the GPL passed where only the GPL is allowed.
    /// </remarks>
    private static Utf8Slice FindUnnamedFailedText(in ScanComponent component, out Utf8Slice claim)
    {
        for (var i = 0; i < component.CandidateCount; i++)
        {
            var failed = component.GetCandidate(i);
            if (!IsFailedText(failed)) continue;
            // The first entry of the listing being read, until an entry of it names the license.
            claim = default;
            for (var j = 0; j < component.CandidateCount; j++)
            {
                var other = component.GetCandidate(j);
                var isEntry = other.Evidence.ListingEntry == SbomListingEntry.Read;
                if (!isEntry && other.Kind is not (LicenseCandidateKind.SharedText or LicenseCandidateKind.LicenseSet)) continue;
                if (isEntry && other.Evidence.StartsListing)
                {
                    if (!claim.IsEmpty) return failed.Raw;
                    claim = other.Normalized;
                }

                if (NamesLicense(other, failed.Raw))
                {
                    if (isEntry) claim = default;
                }
                else if (!isEntry)
                {
                    claim = other.Normalized;
                    return failed.Raw;
                }
            }

            if (!claim.IsEmpty) return failed.Raw;
        }

        claim = default;
        return default;
    }

    private static bool NamesLicense(in LicenseCandidate candidate, Utf8Slice license)
    {
        foreach (var range in candidate.Normalized.Span.Split("; "u8))
        {
            if (SpdxExpressionRelation.NamesSharedText(candidate.Normalized.Span[range], license.Span)) return true;
        }

        return false;
    }

    /// <summary>Tests whether an SBOM declares a license that Ol read, in a listing or as a single expression.</summary>
    private static (bool HasDeclaration, bool HasSingle) FindReadDeclaration(in ScanComponent component)
    {
        var isListed = false;
        for (var i = 0; i < component.CandidateCount; i++)
        {
            var candidate = component.GetCandidate(i);
            if (candidate.Evidence.SbomField != SbomLicenseField.CycloneDxLicenses) continue;
            if (candidate.Status == LicenseStatus.Matched) return (true, true);
            isListed |= candidate.Evidence.ListingEntry == SbomListingEntry.Read;
        }

        return (isListed, false);
    }

    /// <summary>Tests whether a claim other than a detection is a known spelling of a license, and <paramref name="expression"/> is not that license alone.</summary>
    /// <remarks>
    /// Ol resolves no such spelling, but knows which license it names. Letting the detection resolve the component let
    /// one that declares the Apache classifier pass as MIT because its producer detected MIT OR Apache-2.0.
    /// </remarks>
    private static bool HoldsKnownSpellingOfAnotherLicense(in ScanComponent component, Utf8Slice expression)
    {
        for (var i = 0; i < component.CandidateCount; i++)
        {
            var candidate = component.GetCandidate(i);
            if (candidate.Normalized.IsEmpty || IsRead(candidate) || candidate.Evidence.SbomField == SbomLicenseField.CycloneDxEvidenceLicenses) continue;
            if (LicenseRepetition.NamesOtherThan(candidate.Raw.Span, expression.Span)) return true;
        }

        return false;
    }

    /// <summary>Records the expressions that anything other than a detection states.</summary>
    /// <remarks>
    /// The observed licenses contract in spdx.md. The SBOM reader applies it to one component. A merge reads every
    /// candidate again, and treating the detection as one more source let a package that declares SSPL-1.0 pass as
    /// MIT OR SSPL-1.0 because its producer detected that.
    /// </remarks>
    private static int AddStatedExpressions(in ScanComponent component, Span<Utf8Slice> stated)
    {
        var count = 0;
        for (var i = 0; i < component.CandidateCount; i++)
        {
            var candidate = component.GetCandidate(i);
            if (candidate.Status == LicenseStatus.Matched && candidate.Evidence.SbomField != SbomLicenseField.CycloneDxEvidenceLicenses)
            {
                count = AddExpression(stated, count, candidate.Normalized);
            }
        }

        return count;
    }

    /// <summary>
    /// Tests whether an SBOM license listing holds an entry that <paramref name="expression"/> does not name.
    /// </summary>
    /// <remarks>
    /// Evidence that identifies one entry does not say that the others do not apply. Resolving the component to
    /// that entry let one that lists MIT and SSPL-1.0 pass as MIT as soon as an MIT text was read. An expression
    /// that names every entry states how they relate, so it does resolve. A detected listing is no claim beside
    /// a declaration of the expression, as spdx.md states for observed licenses. A classifier from any other source, such
    /// as a lockfile, is not a detection.
    /// </remarks>
    private static bool HoldsOpenListedLicense(in ScanComponent component, Utf8Slice expression)
    {
        var isDeclared = false;
        var hasOpenDetection = false;
        for (var i = 0; i < component.CandidateCount; i++)
        {
            var candidate = component.GetCandidate(i);
            var entry = candidate.Evidence.ListingEntry;
            var isDeclaration = candidate.Evidence.SbomField == SbomLicenseField.CycloneDxLicenses;
            if (IsClaimAccountedFor(candidate, expression)) isDeclared |= isDeclaration && IsRead(candidate);
            // One value Ol cannot read gives way to a license another source states. A classifier does not, because it names one.
            else if (candidate.Normalized.IsEmpty || entry == SbomListingEntry.None && !PyPiLicenseClassifier.IsClassifier(candidate.Raw.Span)) continue;
            else if (candidate.Evidence.SbomField != SbomLicenseField.CycloneDxEvidenceLicenses) return true;
            else hasOpenDetection = true;
        }

        return hasOpenDetection && !isDeclared;
    }

    /// <summary>Tests whether a listing an SBOM declares holds an entry that <paramref name="expression"/> does not name.</summary>
    /// <remarks>Narrower than <see cref="HoldsOpenListedLicense"/>: a classifier alone in its row lists nothing, so a detection cannot say how its entries relate.</remarks>
    private static bool HoldsOpenDeclaredListing(in ScanComponent component, Utf8Slice expression)
    {
        for (var i = 0; i < component.CandidateCount; i++)
        {
            var candidate = component.GetCandidate(i);
            if (candidate.Evidence.SbomField == SbomLicenseField.CycloneDxLicenses && candidate.Evidence.ListingEntry != SbomListingEntry.None
                && !candidate.Normalized.IsEmpty && !IsClaimAccountedFor(candidate, expression))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsRead(in LicenseCandidate candidate) => candidate.Status == LicenseStatus.Matched || candidate.Evidence.ListingEntry == SbomListingEntry.Read;

    // Only an expression Ol read can be compared as one. Another value has to be a known spelling of a license in it.
    private static bool IsClaimAccountedFor(in LicenseCandidate candidate, Utf8Slice expression)
        => IsRead(candidate)
            ? SpdxExpressionRelation.IsAccountedFor(candidate.Normalized.Span, expression.Span)
            : LicenseRepetition.IsNamedBy(candidate.Raw.Span, expression.Span);

    /// <summary>
    /// Adds a valid expression to the ones that no other accounts for.
    /// </summary>
    /// <param name="kept">The expressions recorded so far. None accounts for another.</param>
    /// <param name="count">The number of expressions in <paramref name="kept"/>.</param>
    /// <param name="candidate">The expression to add.</param>
    /// <returns>The new number of expressions. More than one means that the sources disagree.</returns>
    /// <remarks>
    /// The relation is defined by <see cref="SpdxExpressionRelation.IsAccountedFor"/>; this decides only
    /// which expressions survive. The one that accounts for another is kept, because narrowing to the
    /// observation would drop a choice nothing withdrew, and widening past the statement would drop a
    /// term the publisher required. It replaces every expression it accounts for, not only the first. Stopping
    /// there made MIT, SSPL-1.0 and MIT OR SSPL-1.0 a conflict in that order and a match in the reverse one.
    /// Expressions that account for each other keep the one already recorded, so the reported spelling
    /// depends on candidate order alone, which is deterministic.
    /// </remarks>
    private static int AddExpression(Span<Utf8Slice> kept, int count, Utf8Slice candidate)
    {
        for (var i = 0; i < count; i++)
        {
            if (SpdxExpressionRelation.IsAccountedFor(candidate.Span, kept[i].Span)) return count;
        }

        var remaining = 0;
        var isAdded = false;
        for (var i = 0; i < count; i++)
        {
            var existing = kept[i];
            if (SpdxExpressionRelation.IsAccountedFor(existing.Span, candidate.Span))
            {
                if (isAdded) continue;
                existing = candidate;
                isAdded = true;
            }

            kept[remaining++] = existing;
        }

        if (!isAdded) kept[remaining++] = candidate;
        return remaining;
    }
}

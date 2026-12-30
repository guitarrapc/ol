using System.Buffers;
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
        LicenseCandidate? invalid = null;
        LicenseCandidate? ambiguous = null;
        LicenseCandidate? sharedText = null;
        var hasError = false;
        var matchedCount = 0;
        var candidateWarnings = LicenseCandidateWarnings.None;
        try
        {
            for (var i = 0; i < component.CandidateCount; i++)
            {
                var candidate = component.GetCandidate(i);
                candidateWarnings |= candidate.Warnings;
                switch (candidate.Status)
                {
                    case LicenseStatus.Matched:
                        var combined = false;
                        for (var matchedIndex = 0; matchedIndex < matchedCount; matchedIndex++)
                        {
                            if (!TryCombine(matched[matchedIndex], candidate.Normalized, out var kept))
                            {
                                continue;
                            }

                            matched[matchedIndex] = kept;
                            combined = true;
                            break;
                        }

                        if (!combined)
                        {
                            matched[matchedCount] = candidate.Normalized;
                            matchedCount++;
                        }

                        break;
                    case LicenseStatus.Invalid:
                        invalid ??= candidate;
                        break;
                    case LicenseStatus.Ambiguous:
                        if (candidate.Kind == LicenseCandidateKind.SharedText) sharedText ??= candidate;
                        else ambiguous ??= candidate;
                        break;
                    case LicenseStatus.Error:
                        hasError = true;
                        break;
                }
            }

            var contradiction = matchedCount == 1 ? FindContradictingText(component, matched[0]) : default;
            var isOpenListing = matchedCount == 1 && HoldsOpenListedLicense(component, matched[0]);
            var (license, status) = matchedCount switch
            {
                1 when !contradiction.IsEmpty => (LicenseText.Conflict(matched[0], contradiction), LicenseStatus.Conflict),
                1 when isOpenListing => (DisplayClaims(matched[0], false, component.PrimaryCandidate, component.AdditionalCandidates), LicenseStatus.Ambiguous),
                1 => (matched[0], LicenseStatus.Matched),
                > 1 => (LicenseText.Conflict(matched[0], matched[1]), LicenseStatus.Conflict),
                // A text Ol read outranks a claim it could not read, as a single matched text does.
                _ when sharedText is { } value => (DisplayClaims(value.Normalized, true, component.PrimaryCandidate, component.AdditionalCandidates), LicenseStatus.Ambiguous),
                _ when invalid is { } value => (DisplayUnresolved(value, component), LicenseStatus.Invalid),
                _ when ambiguous is { } value => (DisplayUnresolved(value, component), LicenseStatus.Ambiguous),
                _ when hasError => (default(Utf8Slice), LicenseStatus.Error),
                _ => (default(Utf8Slice), LicenseStatus.Unknown),
            };

            return component with { License = license, Status = status, Warnings = candidateWarnings };
        }
        finally
        {
            Array.Clear(matched, 0, matchedCount);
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
    /// <remarks>A value that is the only one stated is shown as the source wrote it.</remarks>
    private static Utf8Slice DisplayUnresolved(in LicenseCandidate first, in ScanComponent component)
    {
        for (var i = 0; i < component.CandidateCount; i++)
        {
            var claim = component.GetCandidate(i).Normalized;
            if (!claim.IsEmpty && !claim.Equals(first.Normalized)) return DisplayClaims(ShowClaim(first), IsSet(first), component.PrimaryCandidate, component.AdditionalCandidates);
        }

        return LicenseText.WithUncertainty(first.Raw);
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
    /// <returns>The identifiers that share the text, or an empty value when nothing contradicts the expression.</returns>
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
        }

        return default;
    }

    /// <summary>
    /// Tests whether an SBOM license listing holds an entry that <paramref name="expression"/> does not name.
    /// </summary>
    /// <remarks>
    /// Evidence that identifies one entry does not say that the others do not apply. Resolving the component to
    /// that entry let one that lists MIT and SSPL-1.0 pass as MIT as soon as an MIT text was read. An expression
    /// that names every entry states how they relate, so it does resolve. A detected listing is no claim beside
    /// a declaration of the expression, as spdx.md states for observed licenses. The entries of several SBOM rows can
    /// be merged in any order, so no answer here depends on which entry comes first.
    /// </remarks>
    private static bool HoldsOpenListedLicense(in ScanComponent component, Utf8Slice expression)
    {
        var isDeclared = false;
        var hasOpenDetection = false;
        for (var i = 0; i < component.CandidateCount; i++)
        {
            var candidate = component.GetCandidate(i);
            var isDeclaration = candidate.Evidence.SbomField == SbomLicenseField.CycloneDxLicenses;
            if (candidate.Normalized.IsEmpty || !isDeclaration && !candidate.Evidence.IsListed) continue;
            if (SpdxExpressionRelation.IsAccountedFor(candidate.Normalized.Span, expression.Span)) isDeclared |= isDeclaration;
            else if (!candidate.Evidence.IsListed) continue;
            else if (isDeclaration) return true;
            else hasOpenDetection = true;
        }

        return hasOpenDetection && !isDeclared;
    }

    /// <summary>
    /// Combines two valid expressions when neither withdraws what the other states.
    /// </summary>
    /// <param name="kept">The expression that drops no option and no obligation either source stated.</param>
    /// <returns><see langword="true"/> when the two do not disagree.</returns>
    /// <remarks>
    /// The relation is defined by <see cref="SpdxExpressionRelation.IsAccountedFor"/>; this decides only
    /// which of the two survives. The one that accounts for the other is kept, because narrowing to the
    /// observation would drop a choice nothing withdrew, and widening past the statement would drop a
    /// term the publisher required. Equal expressions keep the one already recorded, so the reported
    /// spelling depends on candidate order alone, which is deterministic.
    /// </remarks>
    private static bool TryCombine(Utf8Slice existing, Utf8Slice candidate, out Utf8Slice kept)
    {
        var existingSpan = existing.Span;
        var candidateSpan = candidate.Span;
        if (existingSpan.SequenceEqual(candidateSpan))
        {
            kept = existing;
            return true;
        }

        if (SpdxExpressionRelation.IsAccountedFor(candidateSpan, existingSpan))
        {
            kept = existing;
            return true;
        }

        if (SpdxExpressionRelation.IsAccountedFor(existingSpan, candidateSpan))
        {
            kept = candidate;
            return true;
        }

        kept = default;
        return false;
    }
}

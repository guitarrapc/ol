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
                    case LicenseStatus.Matched when hasDeclaration && IsDetection(candidate):
                        // Compared below with what the other evidence resolves. It supplies nothing beside a declaration.
                        break;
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

            if (matchedCount == 0 && hasDeclaration) matchedCount = AddDisagreeingDetections(component, matched);
            var contradiction = matchedCount == 1 ? FindContradictingText(component, matched[0]) : default;
            var isOpenListing = matchedCount == 1 && HoldsOpenListedLicense(component, matched[0]);
            if (contradiction.IsEmpty && hasDeclaration && matchedCount == 1) contradiction = FindUnstatedDetection(component, matched[0], isOpenListing && !hasSingleDeclaration);
            var (license, status) = matchedCount switch
            {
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

    private static bool IsDetection(in LicenseCandidate candidate) => candidate.Evidence.SbomField == SbomLicenseField.CycloneDxEvidenceLicenses;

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

    /// <summary>Finds a detection that <paramref name="expression"/>, which others stated, does not account for.</summary>
    /// <param name="component">The component that holds the detections.</param>
    /// <param name="expression">What the other evidence resolves.</param>
    /// <param name="isListingOpen">
    /// Whether the only declarations are listings and one stays open. A detection that covers the expression can then
    /// be how the entries relate, so it leaves the listing open. One that says something else is still a contradiction.
    /// </param>
    /// <remarks>
    /// The observed licenses contract in spdx.md. The SBOM reader applies it to one component. A merge reads every
    /// candidate again, and treating the detection as one more source let a package that declares SSPL-1.0 pass as
    /// MIT OR SSPL-1.0 because its producer detected that. An open listing in another row explains nothing about a
    /// single declaration and its detection, so it does not hide their contradiction.
    /// </remarks>
    private static Utf8Slice FindUnstatedDetection(in ScanComponent component, Utf8Slice expression, bool isListingOpen)
    {
        for (var i = 0; i < component.CandidateCount; i++)
        {
            var candidate = component.GetCandidate(i);
            if (candidate.Status != LicenseStatus.Matched || !IsDetection(candidate)) continue;
            if (SpdxExpressionRelation.IsAccountedFor(candidate.Normalized.Span, expression.Span)) continue;
            if (isListingOpen && SpdxExpressionRelation.IsAccountedFor(expression.Span, candidate.Normalized.Span)) continue;
            return candidate.Normalized;
        }

        return default;
    }

    /// <summary>Records the detections of a component that nothing else resolves, when they contradict each other.</summary>
    /// <returns>The number of expressions, or zero when the detections agree. They resolve nothing then.</returns>
    private static int AddDisagreeingDetections(in ScanComponent component, Span<Utf8Slice> matched)
    {
        var count = 0;
        for (var i = 0; i < component.CandidateCount; i++)
        {
            var candidate = component.GetCandidate(i);
            if (candidate.Status == LicenseStatus.Matched && IsDetection(candidate)) count = AddExpression(matched, count, candidate.Normalized);
        }

        return count > 1 ? count : 0;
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
            // Only an expression Ol read can be compared as one. Another value has to be a known spelling of a license in it.
            var isRead = candidate.Status == LicenseStatus.Matched || entry == SbomListingEntry.Read;
            var isAccountedFor = isRead
                ? SpdxExpressionRelation.IsAccountedFor(candidate.Normalized.Span, expression.Span)
                : LicenseRepetition.IsNamedBy(candidate.Raw.Span, expression.Span);
            if (isAccountedFor) isDeclared |= isDeclaration && isRead;
            // One value Ol cannot read gives way to a license another source states. A classifier does not, because it names one.
            else if (candidate.Normalized.IsEmpty || entry == SbomListingEntry.None && !PyPiLicenseClassifier.IsClassifier(candidate.Raw.Span)) continue;
            else if (candidate.Evidence.SbomField != SbomLicenseField.CycloneDxEvidenceLicenses) return true;
            else hasOpenDetection = true;
        }

        return hasOpenDetection && !isDeclared;
    }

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

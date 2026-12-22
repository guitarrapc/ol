namespace Ol.Core.Licensing;

/// <summary>Associates one license document with the components that carry it under the same references and claims.</summary>
/// <param name="Document">The recorded allowance, or the document as found when none is recorded.</param>
/// <param name="ComponentIndices">The components carrying the document, in component order.</param>
public sealed record LicenseDocumentUse(AllowedLicenseDocument Document, int[] ComponentIndices);

/// <summary>Groups the license documents a policy result depends on, so a reviewer decides per document rather than per package.</summary>
/// <param name="Allowed">The documents that allowed a component.</param>
/// <param name="NotAllowed">The documents of violating components that no allowance covers.</param>
/// <param name="AllowedComponentCount">The number of components allowed by their documents.</param>
public sealed record LicenseDocumentReview(LicenseDocumentUse[] Allowed, LicenseDocumentUse[] NotAllowed, int AllowedComponentCount)
{
    /// <summary>Projects the documents behind one completed evaluation.</summary>
    public static LicenseDocumentReview Create(
        ReadOnlySpan<ScanComponent> components,
        ReadOnlySpan<LicensePolicyViolation> violations,
        LicenseAllowPolicy policy,
        LicenseBaseline? baseline)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var allowed = new Dictionary<string, (AllowedLicenseDocument Document, List<int> Components)>(StringComparer.Ordinal);
        var notAllowed = new Dictionary<string, (AllowedLicenseDocument Document, List<int> Components)>(StringComparer.Ordinal);
        var allowedComponentCount = 0;
        if (baseline is not null)
        {
            for (var i = 0; i < components.Length; i++)
            {
                if (!policy.IsAllowedByDocument(components[i], baseline)) continue;
                allowedComponentCount++;
                Collect(components[i], i, baseline, allowed, allowed);
            }
        }

        for (var i = 0; i < violations.Length; i++)
        {
            var index = violations[i].ComponentIndex;
            // A document cannot excuse a component a baseline cannot acknowledge, so naming it would suggest an action that does nothing.
            if (policy.CanAcknowledge(components[index])) Collect(components[index], index, baseline, null, notAllowed);
        }

        return new LicenseDocumentReview(Order(allowed), Order(notAllowed), allowedComponentCount);
    }

    private static void Collect(
        in ScanComponent component,
        int componentIndex,
        LicenseBaseline? baseline,
        Dictionary<string, (AllowedLicenseDocument Document, List<int> Components)>? allowed,
        Dictionary<string, (AllowedLicenseDocument Document, List<int> Components)> notAllowed)
    {
        for (var i = 0; i < component.CandidateCount; i++)
        {
            if (AllowedLicenseDocument.GetUnresolvedDocument(component.GetCandidate(i)) is not { } evidence) continue;

            var document = AllowedLicenseDocument.Describe(component, evidence);
            var key = document.GetKey();
            AllowedLicenseDocument? recorded = null;
            var target = baseline is not null && baseline.TryGetAllowance(document, key, out recorded) ? allowed : notAllowed;
            if (target is null) continue;

            if (!target.TryGetValue(key, out var use))
            {
                use = (recorded ?? document, []);
                target.Add(key, use);
            }

            // One document can be recorded once per input that resolved the package.
            if (use.Components.Count == 0 || use.Components[^1] != componentIndex) use.Components.Add(componentIndex);
        }
    }

    private static LicenseDocumentUse[] Order(Dictionary<string, (AllowedLicenseDocument Document, List<int> Components)> uses)
    {
        if (uses.Count == 0) return [];

        var ordered = new KeyValuePair<string, (AllowedLicenseDocument Document, List<int> Components)>[uses.Count];
        ((ICollection<KeyValuePair<string, (AllowedLicenseDocument Document, List<int> Components)>>)uses).CopyTo(ordered, 0);
        Array.Sort(ordered, static (left, right) =>
        {
            var byCount = right.Value.Components.Count.CompareTo(left.Value.Components.Count);
            return byCount != 0 ? byCount : string.CompareOrdinal(left.Key, right.Key);
        });

        var result = new LicenseDocumentUse[ordered.Length];
        for (var i = 0; i < ordered.Length; i++) result[i] = new LicenseDocumentUse(ordered[i].Value.Document, [.. ordered[i].Value.Components]);
        return result;
    }
}

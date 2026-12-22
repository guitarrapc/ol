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
        var allowed = new List<Group>();
        var notAllowed = new List<Group>();
        var allowedComponentCount = 0;
        if (baseline is { HasAllowances: true })
        {
            for (var i = 0; i < components.Length; i++)
            {
                if (!policy.IsAllowedByDocument(components[i], baseline)) continue;
                allowedComponentCount++;
                Collect(components[i], i, baseline, collectAllowed: true, allowed);
            }
        }

        for (var i = 0; i < violations.Length; i++)
        {
            var index = violations[i].ComponentIndex;
            // A document cannot excuse a component a baseline cannot acknowledge, so naming it would suggest an action that does nothing.
            if (policy.CanAcknowledge(components[index])) Collect(components[index], index, baseline, collectAllowed: false, notAllowed);
        }

        return new LicenseDocumentReview(Order(allowed), Order(notAllowed), allowedComponentCount);
    }

    private readonly record struct Group(AllowedLicenseDocument Document, List<int> Components);

    private static void Collect(in ScanComponent component, int componentIndex, LicenseBaseline? baseline, bool collectAllowed, List<Group> groups)
    {
        for (var i = 0; i < component.CandidateCount; i++)
        {
            if (AllowedLicenseDocument.GetUnresolvedDocument(component.GetCandidate(i)) is not { } evidence) continue;

            AllowedLicenseDocument? recorded = null;
            if ((baseline is not null && baseline.TryGetAllowance(component, evidence, out recorded)) != collectAllowed) continue;

            // Documents are few even when packages are many, so they are found by comparison and described once each.
            var index = 0;
            while (index < groups.Count && !IsSame(groups[index].Document, component, evidence, recorded)) index++;
            if (index == groups.Count) groups.Add(new Group(recorded ?? AllowedLicenseDocument.Describe(component, evidence), []));

            // One document can be recorded once per input that resolved the package.
            var indices = groups[index].Components;
            if (indices.Count == 0 || indices[^1] != componentIndex) indices.Add(componentIndex);
        }
    }

    private static bool IsSame(AllowedLicenseDocument document, in ScanComponent component, PackageArtifactEvidence evidence, AllowedLicenseDocument? recorded)
        => recorded is not null
            ? ReferenceEquals(document, recorded)
            : string.Equals(document.ContentSha256, evidence.ContentSha256, StringComparison.Ordinal) && document.Matches(component);

    private static LicenseDocumentUse[] Order(List<Group> groups)
    {
        if (groups.Count == 0) return [];

        groups.Sort(static (left, right) =>
        {
            var byCount = right.Components.Count.CompareTo(left.Components.Count);
            return byCount != 0 ? byCount : AllowedLicenseDocument.CompareIdentity(left.Document, right.Document);
        });

        var result = new LicenseDocumentUse[groups.Count];
        for (var i = 0; i < result.Length; i++) result[i] = new LicenseDocumentUse(groups[i].Document, [.. groups[i].Components]);
        return result;
    }
}

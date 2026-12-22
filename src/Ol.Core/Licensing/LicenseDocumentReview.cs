namespace Ol.Core.Licensing;

/// <summary>Associates one license document with the components that carry it under the same references and claims.</summary>
/// <param name="Document">The recorded allowance, or the document as found when none is recorded.</param>
/// <param name="ComponentIndices">The components carrying the document, in component order.</param>
public sealed record LicenseDocumentUse(AllowedLicenseDocument Document, int[] ComponentIndices);

/// <summary>Groups the license documents a policy result depends on, so a reviewer decides per document rather than per package.</summary>
/// <param name="Allowed">The documents that allowed a component.</param>
/// <param name="NotAllowed">The documents of violating components that no allowance covers.</param>
/// <param name="UnreadComponents">The violating components with a document that could not be read, so no allowance can accept them.</param>
/// <param name="AllowedComponentCount">The number of components allowed by their documents.</param>
public sealed record LicenseDocumentReview(LicenseDocumentUse[] Allowed, LicenseDocumentUse[] NotAllowed, int[] UnreadComponents, int AllowedComponentCount)
{
    /// <summary>Projects the documents behind one completed evaluation.</summary>
    public static LicenseDocumentReview Create(
        ReadOnlySpan<ScanComponent> components,
        ReadOnlySpan<LicensePolicyViolation> violations,
        LicenseAllowPolicy policy,
        LicenseBaseline? baseline)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var allowed = new Dictionary<string, List<Group>>(StringComparer.Ordinal);
        var notAllowed = new Dictionary<string, List<Group>>(StringComparer.Ordinal);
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

        var unread = new List<int>();
        for (var i = 0; i < violations.Length; i++)
        {
            var index = violations[i].ComponentIndex;
            // Naming the document of a component it cannot allow would suggest an action that does nothing.
            if (!policy.CanAllowByDocument(components[index])) continue;
            Collect(components[index], index, baseline, collectAllowed: false, notAllowed);
            if (HasUnreadDocument(components[index])) unread.Add(index);
        }

        return new LicenseDocumentReview(Order(allowed), Order(notAllowed), [.. unread], allowedComponentCount);
    }

    private static bool HasUnreadDocument(in ScanComponent component)
    {
        for (var i = 0; i < component.CandidateCount; i++)
        {
            if (AllowedLicenseDocument.GetUnresolvedDocument(component.GetCandidate(i)) is { ContentSha256.Length: 0 }) return true;
        }

        return false;
    }

    private readonly record struct Group(AllowedLicenseDocument Document, List<int> Components);

    private static void Collect(in ScanComponent component, int componentIndex, LicenseBaseline? baseline, bool collectAllowed, Dictionary<string, List<Group>> groupsByHash)
    {
        for (var i = 0; i < component.CandidateCount; i++)
        {
            if (AllowedLicenseDocument.GetUnresolvedDocument(component.GetCandidate(i)) is not { ContentSha256.Length: not 0 } evidence) continue;

            AllowedLicenseDocument? recorded = null;
            if ((baseline is not null && baseline.TryGetAllowance(component, evidence, out recorded)) != collectAllowed) continue;

            if (!groupsByHash.TryGetValue(evidence.ContentSha256, out var groups)) groupsByHash.Add(evidence.ContentSha256, groups = []);
            var index = 0;
            while (index < groups.Count && !IsSame(groups[index].Document, component, recorded)) index++;
            if (index == groups.Count) groups.Add(new Group(recorded ?? AllowedLicenseDocument.Describe(component, evidence), []));

            // One document can be recorded once per input that resolved the package.
            var indices = groups[index].Components;
            if (indices.Count == 0 || indices[^1] != componentIndex) indices.Add(componentIndex);
        }
    }

    private static bool IsSame(AllowedLicenseDocument document, in ScanComponent component, AllowedLicenseDocument? recorded)
        => recorded is not null
            ? ReferenceEquals(document, recorded)
            : document.Matches(component);

    private static LicenseDocumentUse[] Order(Dictionary<string, List<Group>> groupsByHash)
    {
        if (groupsByHash.Count == 0) return [];

        var groups = new List<Group>(groupsByHash.Count);
        foreach (var sameHash in groupsByHash.Values) groups.AddRange(sameHash);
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

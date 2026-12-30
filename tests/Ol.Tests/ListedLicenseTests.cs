using System.Text;
using Ol.Core;
using Ol.Core.Licensing;
using Ol.Core.Spdx;

namespace Ol.Tests;

/// <summary>
/// Covers an SBOM component that lists several licenses without stating how they relate.
/// </summary>
/// <remarks>
/// The listing is one unresolved observation. An entry Ol cannot read, or a text that identifies one of the
/// entries, says nothing about the others, so neither may let the component pass as that one license.
/// </remarks>
public sealed class ListedLicenseTests
{
    private static readonly SpdxLicenseIndex Spdx = SpdxData.Load(null).Index;

    [Test]
    // One readable entry does not resolve a listing.
    [Arguments("id:MIT|name:LicenseRef-Commercial", LicenseStatus.Ambiguous, "MIT, LicenseRef-Commercial (?)", 1)]
    [Arguments("name:Example License|id:MIT", LicenseStatus.Ambiguous, "MIT, Example License (?)", 1)]
    [Arguments("id:MIT|name:MIT AND Example", LicenseStatus.Ambiguous, "MIT, MIT AND Example (?)", 1)]
    [Arguments("id:MIT|id:SSPL-1.0", LicenseStatus.Ambiguous, "MIT, SSPL-1.0 (?)", 1)]
    [Arguments("id:MIT|id:Apache-2.0", LicenseStatus.Ambiguous, "MIT, Apache-2.0 (?)", 0)]
    // Every entry that can stop the component is shown.
    [Arguments("id:MIT|id:Apache-2.0|id:SSPL-1.0|name:Example License", LicenseStatus.Ambiguous, "MIT, Apache-2.0, SSPL-1.0, Example License (?)", 1)]
    // One entry, and entries that state nothing, are no listing.
    [Arguments("id:MIT", LicenseStatus.Matched, "MIT", 0)]
    [Arguments("id:MIT|name:NOASSERTION", LicenseStatus.Matched, "MIT", 0)]
    // A classifier usually repeats the license field of a Python package, and only an OSI-approved one is set aside.
    [Arguments("id:Apache-2.0|name:License :: OSI Approved :: Apache Software License", LicenseStatus.Matched, "Apache-2.0", 0)]
    [Arguments("id:MIT|name:License :: Other/Proprietary License", LicenseStatus.Ambiguous, "MIT, License :: Other/Proprietary License (?)", 1)]
    public async Task Scan_ListedLicenses_ResolveOnlyWhenOneIsStated(string licenses, LicenseStatus expected, string license, int violations)
    {
        var component = Scan(licenses, null);

        await Assert.That(component.Status).IsEqualTo(expected);
        await Assert.That(component.License.ToString()).IsEqualTo(license);
        await Assert.That(Violations(component, "MIT", "Apache-2.0")).IsEqualTo(violations);
    }

    [Test]
    // The other evidence names one entry and leaves the others open.
    [Arguments("id:MIT|id:SSPL-1.0", "MIT", LicenseStatus.Ambiguous, "MIT, SSPL-1.0 (?)", 1)]
    [Arguments("id:SSPL-1.0|id:MIT", "MIT", LicenseStatus.Ambiguous, "MIT, SSPL-1.0 (?)", 1)]
    [Arguments("id:MIT|name:LicenseRef-Commercial", "MIT", LicenseStatus.Ambiguous, "MIT, LicenseRef-Commercial (?)", 1)]
    [Arguments("name:Example License|name:Other License", "MIT", LicenseStatus.Ambiguous, "MIT, Example License, Other License (?)", 1)]
    [Arguments("id:MIT|id:Apache-2.0|id:SSPL-1.0", "MIT", LicenseStatus.Ambiguous, "MIT, Apache-2.0, SSPL-1.0 (?)", 1)]
    [Arguments("id:MIT|id:Apache-2.0", "MIT", LicenseStatus.Ambiguous, "MIT, Apache-2.0 (?)", 0)]
    // The other evidence states how the entries relate.
    [Arguments("id:MIT|id:SSPL-1.0", "MIT OR SSPL-1.0", LicenseStatus.Matched, "MIT OR SSPL-1.0", 0)]
    [Arguments("id:MIT|id:SSPL-1.0", "MIT AND SSPL-1.0", LicenseStatus.Matched, "MIT AND SSPL-1.0", 1)]
    [Arguments("id:MIT|id:MIT", "MIT", LicenseStatus.Matched, "MIT", 0)]
    // A single value is no listing, and a text still outranks one that Ol cannot read.
    [Arguments("name:Example License", "MIT", LicenseStatus.Matched, "MIT", 0)]
    [Arguments("id:MIT|name:NOASSERTION", "MIT", LicenseStatus.Matched, "MIT", 0)]
    [Arguments("id:MIT|name:License :: OSI Approved :: MIT License", "MIT", LicenseStatus.Matched, "MIT", 0)]
    public async Task Reconcile_ListedLicensesBesideOtherEvidence_KeepEveryEntry(string licenses, string evidence, LicenseStatus expected, string license, int violations)
    {
        var component = LicenseReconciler.AddCandidate(Scan(licenses, null), LicenseCandidateFactory.Create(LicenseCandidateSource.PackageArtifact, LicenseCandidateKind.License, Utf8Slice.FromString(evidence), Spdx));

        await Assert.That(component.Status).IsEqualTo(expected);
        await Assert.That(component.License.ToString()).IsEqualTo(license);
        await Assert.That(Violations(component, "MIT", "Apache-2.0")).IsEqualTo(violations);
    }

    // A detection never replaces what the component declares, so a detected listing leaves a declared license alone.
    [Test]
    [Arguments("id:MIT", LicenseStatus.Matched)]
    [Arguments(null, LicenseStatus.Ambiguous)]
    public async Task Reconcile_DetectedListing_AppliesOnlyWithoutADeclaration(string? declared, LicenseStatus expected)
    {
        var component = LicenseReconciler.AddCandidate(Scan(declared, "id:MIT|id:SSPL-1.0"), LicenseCandidateFactory.Create(LicenseCandidateSource.PackageArtifact, LicenseCandidateKind.License, Utf8Slice.FromString("MIT"), Spdx));

        await Assert.That(component.Status).IsEqualTo(expected);
    }

    private static ScanComponent Scan(string? declared, string? detected)
    {
        var sbom = Encoding.UTF8.GetBytes($$"""
            { "bomFormat": "CycloneDX", "specVersion": "1.6",
              "components": [ { "type": "library", "name": "example", "version": "1.0.0", "purl": "pkg:npm/example@1.0.0"
                {{(declared is null ? "" : $", \"licenses\": [ {Entries(declared)} ]")}}
                {{(detected is null ? "" : $", \"evidence\": {{ \"licenses\": [ {Entries(detected)} ] }}")}} } ] }
            """);
        return DependencyInputScanner.Scan(sbom, Spdx).Components[0];

        static string Entries(string licenses) => string.Join(", ", licenses.Split('|').Select(static license => license.Split(':', 2)).Select(static parts => $$"""{ "license": { "{{parts[0]}}": "{{parts[1]}}" } }"""));
    }

    private static int Violations(ScanComponent component, params string[] allowed)
    {
        LicenseAllowPolicy.TryCreate(allowed, Spdx, out var policy, out _);
        return policy.Evaluate([component]).Length;
    }
}

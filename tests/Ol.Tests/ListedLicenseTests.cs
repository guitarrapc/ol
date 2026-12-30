using System.Text;
using Ol.Core;
using Ol.Core.Licensing;
using Ol.Core.PackageManagers;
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
    // A classifier that stands for the license beside it repeats it.
    [Arguments("id:Apache-2.0|name:License :: OSI Approved :: Apache Software License", LicenseStatus.Matched, "Apache-2.0", 0)]
    [Arguments("id:MIT|name:License :: Other/Proprietary License", LicenseStatus.Ambiguous, "MIT, License :: Other/Proprietary License (?)", 1)]
    [Arguments("name:Example License|name:Other License", LicenseStatus.Ambiguous, "Example License, Other License (?)", 1)]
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

    // A detected listing holds what the declaration does not say when Ol cannot read the declaration.
    [Test]
    public async Task Reconcile_DetectedListingBesideAnUnreadDeclaration_StaysOpen()
    {
        var component = LicenseReconciler.AddCandidate(Scan("name:Example License", "id:MIT|id:SSPL-1.0"), LicenseCandidateFactory.Create(LicenseCandidateSource.PackageArtifact, LicenseCandidateKind.License, Utf8Slice.FromString("MIT"), Spdx));

        await Assert.That(component.Status).IsEqualTo(LicenseStatus.Ambiguous);
        await Assert.That(component.License.ToString()).IsEqualTo("MIT, Example License, SSPL-1.0 (?)");
    }

    // Several SBOM rows of one package are merged into the row of a lockfile, in the order the SBOM has them.
    [Test]
    [Arguments(null, "id:MIT", "id:SSPL-1.0|name:LicenseRef-Commercial", null, LicenseStatus.Ambiguous, 1)]
    [Arguments(null, "id:MIT|id:SSPL-1.0", "id:MIT", null, LicenseStatus.Matched, 0)]
    [Arguments("id:MIT", null, "id:MIT|id:SSPL-1.0", null, LicenseStatus.Ambiguous, 1)]
    [Arguments("id:MIT", null, "id:SSPL-1.0", null, LicenseStatus.Conflict, 1)]
    [Arguments("id:MIT|id:MIT", null, "name:License :: OSI Approved :: MIT License", null, LicenseStatus.Ambiguous, 0)]
    [Arguments("id:MIT|id:MIT", null, "name:License :: OSI Approved :: GNU General Public License v3 (GPLv3)", null, LicenseStatus.Ambiguous, 1)]
    // Two rows with one entry each are no listing.
    [Arguments("id:MIT", null, "name:Example License", null, LicenseStatus.Matched, 0)]
    public async Task Merge_RowsInEitherOrder_ReachTheSameResult(string? firstDeclared, string? firstDetected, string? secondDeclared, string? secondDetected, LicenseStatus expected, int violations)
    {
        var first = Scan(firstDeclared, firstDetected);
        var second = Scan(secondDeclared, secondDetected);

        foreach (var component in new[] { Merge(first, second), Merge(second, first) })
        {
            await Assert.That(component.Status).IsEqualTo(expected);
            await Assert.That(Violations(component, "MIT")).IsEqualTo(violations);
        }
    }

    // Evidence that resolves nothing leaves the listing as the SBOM alone shows it, apart from the order.
    [Test]
    [Arguments("id:MIT|id:SSPL-1.0", "MIT, SSPL-1.0 (?)")]
    [Arguments("id:MIT|name:LicenseRef-Commercial", "MIT, LicenseRef-Commercial (?)")]
    [Arguments("name:Example License|name:Other License", "Example License, Other License (?)")]
    [Arguments("name:MIT; SSPL-1.0|name:Other License", "stated as \"MIT; SSPL-1.0\", Other License (?)")]
    [Arguments("name:Example License", "Example License (?)")]
    [Arguments("name:MIT; SSPL-1.0", "MIT; SSPL-1.0 (?)")]
    public async Task Reconcile_WithoutAResolvingSource_ShowsEveryEntry(string licenses, string expected)
    {
        var scanned = Scan(licenses, null);
        var unknown = LicenseCandidateFactory.Create(LicenseCandidateSource.PackageRegistry, LicenseCandidateKind.License, default(Utf8Slice), Spdx);
        var error = LicenseCandidateFactory.CreateError(LicenseCandidateSource.PackageRegistry, LicenseCandidateKind.License, LicenseCandidateWarnings.None);

        foreach (var component in new[] { scanned, LicenseReconciler.Reconcile(scanned), LicenseReconciler.AddCandidate(scanned, unknown), LicenseReconciler.AddCandidate(scanned, error) })
        {
            await Assert.That(component.License.ToString()).IsEqualTo(expected);
            await Assert.That(Violations(component, "MIT")).IsEqualTo(1);
        }
    }

    // A classifier repeats the license beside it only when it stands for that license.
    [Test]
    [Arguments("id:MIT|name:License :: OSI Approved :: MIT License", LicenseStatus.Matched, 0)]
    [Arguments("id:Apache-2.0|name:License :: OSI Approved :: Apache Software License", LicenseStatus.Matched, 0)]
    [Arguments("id:MIT|name:License :: OSI Approved", LicenseStatus.Matched, 0)]
    [Arguments("expression:MIT OR GPL-3.0-only|name:License :: OSI Approved :: MIT License|name:License :: OSI Approved :: GNU General Public License v3 (GPLv3)", LicenseStatus.Matched, 0)]
    [Arguments("id:MIT|id:Apache-2.0|name:License :: OSI Approved :: MIT License", LicenseStatus.Ambiguous, 0)]
    [Arguments("id:MIT|name:License :: OSI Approved :: GNU General Public License v3 (GPLv3)", LicenseStatus.Ambiguous, 1)]
    [Arguments("id:MIT|id:Apache-2.0|name:License :: OSI Approved :: GNU General Public License v3 (GPLv3)", LicenseStatus.Ambiguous, 1)]
    [Arguments("id:MIT|name:License :: OSI Approved :: BSD License", LicenseStatus.Ambiguous, 1)]
    // Ol does not know what this one stands for.
    [Arguments("id:MIT|name:License :: OSI Approved :: Motosoto License", LicenseStatus.Ambiguous, 1)]
    [Arguments("id:MIT|name:License :: Other/Proprietary License", LicenseStatus.Ambiguous, 1)]
    // Nothing beside the classifier names a license.
    [Arguments("name:License :: OSI Approved :: MIT License", LicenseStatus.Ambiguous, 1)]
    [Arguments("name:License :: OSI Approved :: MIT License|name:License :: OSI Approved :: Apache Software License", LicenseStatus.Ambiguous, 1)]
    [Arguments("name:License :: OSI Approved :: GNU General Public License v3 (GPLv3)", LicenseStatus.Invalid, 1)]
    public async Task Scan_ClassifierInAListing_IsSetAsideOnlyWhenItRepeatsALicense(string licenses, LicenseStatus expected, int violations)
    {
        var component = Scan(licenses, null);

        await Assert.That(component.Status).IsEqualTo(expected);
        await Assert.That(Violations(component, "MIT", "Apache-2.0")).IsEqualTo(violations);
    }

    [Test]
    [Arguments("GPL-2.0-or-later", "GNU General Public License v2 or later (GPLv2+)", true)]
    [Arguments("GPL-2.0", "GNU General Public License v2 or later (GPLv2+)", true)]
    [Arguments("GPL-2.0-only", "GNU General Public License v2 or later (GPLv2+)", false)]
    [Arguments("GPL-2.0-or-later", "GNU General Public License v2 (GPLv2)", true)]
    [Arguments("GPL-2.0-only WITH Classpath-exception-2.0", "GNU General Public License v2 (GPLv2)", true)]
    [Arguments("LGPL-3.0-only", "GNU General Public License v3 (GPLv3)", false)]
    [Arguments("AGPL-3.0-only", "GNU General Public License (GPL)", false)]
    [Arguments("BSD-3-Clause", "BSD License", true)]
    [Arguments("(MIT OR BSD-2-Clause) AND ISC", "BSD License", true)]
    [Arguments("MIT-0", "MIT License", false)]
    [Arguments("MIT", "BSD License", false)]
    public async Task IsNamedBy_ComparesTheFamilyTheClassifierStandsFor(string expression, string classifier, bool expected)
    {
        var value = Encoding.UTF8.GetBytes("License :: OSI Approved :: " + classifier);

        await Assert.That(PyPiLicenseClassifier.IsNamedBy(value, Encoding.UTF8.GetBytes(expression))).IsEqualTo(expected);
    }

    // The classifiers stay compared when another source states a license.
    [Test]
    [Arguments("id:MIT|name:License :: OSI Approved :: GNU General Public License v3 (GPLv3)", "MIT", LicenseStatus.Ambiguous)]
    [Arguments("id:MIT|name:License :: OSI Approved :: GNU General Public License v3 (GPLv3)", "MIT OR GPL-3.0-only", LicenseStatus.Matched)]
    [Arguments("name:Apache 2.0|name:License :: OSI Approved :: Apache Software License", "Apache-2.0", LicenseStatus.Matched)]
    [Arguments("name:License :: OSI Approved :: BSD License", "BSD-3-Clause", LicenseStatus.Matched)]
    [Arguments("name:License :: OSI Approved :: BSD License|name:License :: OSI Approved :: GNU General Public License (GPL)", "BSD-3-Clause", LicenseStatus.Ambiguous)]
    // An entry that is no SPDX expression is not compared as one.
    [Arguments("id:MIT|name:MIT OR ", "MIT", LicenseStatus.Ambiguous)]
    [Arguments("name:MIT OR |name:Example License", "MIT", LicenseStatus.Ambiguous)]
    public async Task Reconcile_EntriesOlCannotRead_ResolveOnlyWhenNothingIsLeft(string licenses, string evidence, LicenseStatus expected)
    {
        var component = LicenseReconciler.AddCandidate(Scan(licenses, null), LicenseCandidateFactory.Create(LicenseCandidateSource.PackageArtifact, LicenseCandidateKind.License, Utf8Slice.FromString(evidence), Spdx));

        await Assert.That(component.Status).IsEqualTo(expected);
    }

    // A lockfile that states no license merges the row into its own, which reconciles the same claims again.
    [Test]
    public async Task Merge_IntoARowWithoutALicense_ChangesNothing()
    {
        string[] entries =
        [
            "id:MIT", "id:Apache-2.0", "id:SSPL-1.0", "name:NOASSERTION", "name:Example License", "name:MIT OR ", "name:MIT; SSPL-1.0", "expression:MIT OR SSPL-1.0",
            "name:License :: OSI Approved :: MIT License", "name:License :: OSI Approved :: GNU General Public License v3 (GPLv3)", "name:License :: Other/Proprietary License",
        ];
        var differences = new List<string>();
        foreach (var first in entries)
        {
            foreach (var second in entries)
            {
                foreach (var third in entries)
                {
                    var listing = $"{first}|{second}|{third}";
                    Compare(Scan(listing, null), listing);
                    Compare(Scan(null, listing), "detected " + listing);
                }

                Compare(Scan($"{first}|{second}", null), $"{first}|{second}");
            }

            Compare(Scan(first, null), first);
        }

        await Assert.That(differences).IsEmpty();

        void Compare(ScanComponent scanned, string listing)
        {
            var merged = LicenseReconciler.Reconcile(scanned);
            if (merged.Status != scanned.Status || scanned.Status != LicenseStatus.Unknown && !merged.License.Equals(scanned.License) || Violations(merged, "MIT", "Apache-2.0") != Violations(scanned, "MIT", "Apache-2.0"))
            {
                differences.Add($"{listing}: {scanned.Status} {scanned.License} -> {merged.Status} {merged.License}");
            }
        }
    }

    private static ScanComponent Merge(ScanComponent first, ScanComponent second)
    {
        var merged = first with { License = default, Status = LicenseStatus.Unknown, PrimaryCandidate = default, AdditionalCandidates = [] };
        foreach (var row in new[] { first, second })
        {
            for (var i = 0; i < row.CandidateCount; i++) merged = LicenseReconciler.AddCandidate(merged, row.GetCandidate(i));
        }

        return merged;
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

        static string Entries(string licenses) => string.Join(", ", licenses.Split('|').Select(static license => license.Split(':', 2)).Select(static parts => parts[0] == "expression" ? $$"""{ "expression": "{{parts[1]}}" }""" : $$"""{ "license": { "{{parts[0]}}": "{{parts[1]}}" } }"""));
    }

    private static int Violations(ScanComponent component, params string[] allowed)
    {
        LicenseAllowPolicy.TryCreate(allowed, Spdx, out var policy, out _);
        return policy.Evaluate([component]).Length;
    }
}

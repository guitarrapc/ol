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
    // A classifier is compared with the license of another row, also when each row has one entry.
    [Arguments("id:MIT", null, "name:License :: OSI Approved :: MIT License", null, LicenseStatus.Matched, 0)]
    [Arguments("id:MIT", null, "name:License :: OSI Approved :: GNU General Public License v3 (GPLv3)", null, LicenseStatus.Ambiguous, 1)]
    [Arguments("id:MIT", null, "name:License :: OSI Approved :: Future License", null, LicenseStatus.Ambiguous, 1)]
    [Arguments("id:MIT", null, "name:LicenseRef-Commercial|name:License :: OSI Approved :: MIT License", null, LicenseStatus.Ambiguous, 1)]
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
    [Arguments("id:MIT|name:License :: OSI Approved :: Motosoto License", LicenseStatus.Ambiguous, 1)]
    // Ol does not know what these stand for.
    [Arguments("id:MIT|name:License :: OSI Approved :: Future License", LicenseStatus.Ambiguous, 1)]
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

        await Assert.That(LicenseRepetition.IsNamedBy(value, Encoding.UTF8.GetBytes(expression))).IsEqualTo(expected);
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
    // Another spelling is recognized only when it is known, whatever stands beside it.
    [Arguments("name:LicenseRef-Commercial|name:License :: OSI Approved :: MIT License", "MIT", LicenseStatus.Ambiguous)]
    [Arguments("name:MIT OR |name:License :: OSI Approved :: MIT License", "MIT", LicenseStatus.Ambiguous)]
    [Arguments("name:Apache 2.0|name:License :: OSI Approved :: Apache Software License", "Apache-1.1", LicenseStatus.Ambiguous)]
    [Arguments("name:Apache Software License, Version 2.0, http://www.apache.org/licenses/LICENSE-2.0|name:License :: OSI Approved :: Apache Software License", "Apache-2.0", LicenseStatus.Matched)]
    [Arguments("name:Apache Software License, Version 2.0, http://www.apache.org/licenses/|name:License :: OSI Approved :: Apache Software License", "Apache-2.0", LicenseStatus.Ambiguous)]
    [Arguments("id:Apache-2.0|name:apache 2.0", "Apache-2.0", LicenseStatus.Matched)]
    // A classifier that stands alone still names a license.
    [Arguments("name:License :: OSI Approved :: GNU General Public License v3 (GPLv3)", "MIT", LicenseStatus.Ambiguous)]
    [Arguments("name:License :: OSI Approved :: Future License", "MIT", LicenseStatus.Ambiguous)]
    public async Task Reconcile_EntriesOlCannotRead_ResolveOnlyWhenNothingIsLeft(string licenses, string evidence, LicenseStatus expected)
    {
        var component = LicenseReconciler.AddCandidate(Scan(licenses, null), LicenseCandidateFactory.Create(LicenseCandidateSource.PackageArtifact, LicenseCandidateKind.License, Utf8Slice.FromString(evidence), Spdx));

        await Assert.That(component.Status).IsEqualTo(expected);
    }

    // A lockfile that states no license merges the rows into its own, which reconciles the same claims again.
    [Test]
    public async Task Merge_EveryCombination_KeepsWhatTheRowsState()
    {
        const string Gpl = "name:License :: OSI Approved :: GNU General Public License v3 (GPLv3)";
        string[] entries =
        [
            "id:MIT", "id:Apache-2.0", "id:SSPL-1.0", "name:NOASSERTION", "name:Example License", "name:MIT OR ", "name:MIT; SSPL-1.0", "expression:MIT OR SSPL-1.0", "name:Apache 2.0",
            "name:License :: OSI Approved :: MIT License", Gpl, "name:License :: Other/Proprietary License",
        ];
        // No allow-list of MIT and Apache-2.0 admits these, wherever they stand.
        string[] stopping = ["id:SSPL-1.0", Gpl, "name:License :: Other/Proprietary License"];
        var failures = new List<string>();
        var rows = new List<string>(entries);
        foreach (var first in entries)
        {
            foreach (var second in entries)
            {
                rows.Add($"{first}|{second}");
                foreach (var third in entries) CompareAlone($"{first}|{second}|{third}");
            }
        }

        foreach (var row in rows) CompareAlone(row);
        var scanned = rows.ConvertAll(static row => Scan(row, null));
        for (var i = 0; i < rows.Count; i++)
        {
            for (var j = i; j < rows.Count; j++)
            {
                var forward = Merge(scanned[i], scanned[j]);
                var backward = Merge(scanned[j], scanned[i]);
                var violations = Violations(forward, "MIT", "Apache-2.0");
                var both = $"{rows[i]} and {rows[j]}";
                if (forward.Status != backward.Status || violations != Violations(backward, "MIT", "Apache-2.0")) failures.Add($"{both}: {forward.Status} {forward.License}, reversed {backward.Status} {backward.License}");
                // MIT OR SSPL-1.0 states how SSPL-1.0 relates to MIT, so it accounts for the entry.
                var states = both.Split([" and ", "|"], StringSplitOptions.None);
                if (violations == 0 && states.Any(state => stopping.Contains(state) && !(state == "id:SSPL-1.0" && states.Contains("expression:MIT OR SSPL-1.0")))) failures.Add($"{both}: {forward.Status} {forward.License} passes");
                // An entry that Ol cannot read, beside another in its own collection, needs an acknowledgement.
                if (violations == 0 && (IsOpen(rows[i]) || IsOpen(rows[j]))) failures.Add($"{both}: {forward.Status} {forward.License} passes with an unread entry");
            }
        }

        await Assert.That(failures).IsEmpty();

        static bool IsOpen(string row) => row.Contains('|') && !row.Contains("NOASSERTION") && (row.Contains("Example License") || row.Contains("name:MIT OR ") || row.Contains("name:MIT; SSPL-1.0"));

        void CompareAlone(string row)
        {
            foreach (var component in new[] { Scan(row, null), Scan(null, row) })
            {
                var merged = LicenseReconciler.Reconcile(component);
                if (merged.Status != component.Status || component.Status != LicenseStatus.Unknown && !merged.License.Equals(component.License) || Violations(merged, "MIT", "Apache-2.0") != Violations(component, "MIT", "Apache-2.0"))
                {
                    failures.Add($"{row}: {component.Status} {component.License}, merged {merged.Status} {merged.License}");
                }
            }
        }
    }

    // What the SBOM reader decides about a declaration and the detection beside it has to hold after a merge.
    [Test]
    [Arguments("id:SSPL-1.0", "expression:MIT OR SSPL-1.0", "id:MIT", LicenseStatus.Conflict, 1)]
    [Arguments("id:SSPL-1.0", "expression:MIT OR SSPL-1.0", "id:SSPL-1.0", LicenseStatus.Conflict, 1)]
    [Arguments("id:SSPL-1.0", "expression:MIT OR SSPL-1.0", null, LicenseStatus.Conflict, 1)]
    [Arguments("id:SSPL-1.0", "expression:MIT AND SSPL-1.0", "id:MIT", LicenseStatus.Conflict, 1)]
    [Arguments("id:MIT", "expression:MIT OR SSPL-1.0", "id:MIT", LicenseStatus.Conflict, 1)]
    [Arguments("id:MIT|id:SSPL-1.0", "expression:MIT OR SSPL-1.0", null, LicenseStatus.Ambiguous, 1)]
    [Arguments("id:MIT|id:SSPL-1.0", "expression:MIT OR SSPL-1.0", "id:MIT", LicenseStatus.Ambiguous, 1)]
    [Arguments("id:MIT|id:ISC", "id:Apache-2.0", "id:MIT", LicenseStatus.Conflict, 1)]
    // The declaration, or another source, accounts for the detection.
    [Arguments("expression:MIT OR SSPL-1.0", "id:MIT", "id:MIT", LicenseStatus.Matched, 0)]
    [Arguments("id:SSPL-1.0", "id:MIT", "expression:MIT OR SSPL-1.0", LicenseStatus.Matched, 0)]
    [Arguments("id:SSPL-1.0", "expression:MIT OR SSPL-1.0", "expression:MIT OR SSPL-1.0", LicenseStatus.Matched, 0)]
    public async Task Merge_DetectionBesideADeclaration_IsNeverAdopted(string declared, string detected, string? other, LicenseStatus expected, int violations)
    {
        var together = Scan(declared, detected);
        var declaration = Scan(declared, null);
        var detection = Scan(null, detected);
        var source = other is null ? default(ScanComponent?) : Scan(other, null);
        // The lockfile row states the other license, so it is no SBOM declaration.
        var row = source is { } stated ? stated with { PrimaryCandidate = stated.PrimaryCandidate with { Source = LicenseCandidateSource.DependencyInput, Evidence = default } } : together with { PrimaryCandidate = default, AdditionalCandidates = [] };
        ScanComponent[] results =
        [
            Merge(row, together), Merge(together, row),
            Merge(row, declaration, detection), Merge(row, detection, declaration), Merge(detection, row, declaration), Merge(declaration, detection, row),
        ];
        foreach (var component in results)
        {
            await Assert.That(component.Status).IsEqualTo(expected);
            await Assert.That(Violations(component, "MIT")).IsEqualTo(violations);
        }
    }

    // A listing in another row explains nothing about a declaration and the detection beside it.
    [Test]
    public async Task Merge_ListingBesideAContradiction_NeverHidesIt()
    {
        string[] licenses = ["id:MIT", "id:ISC", "id:Apache-2.0", "expression:MIT OR SSPL-1.0", "expression:MIT AND ISC"];
        string?[] detections = [null, .. licenses, "id:MIT|id:ISC"];
        var hidden = new List<string>();
        var contradictions = 0;
        foreach (var declared in licenses)
        {
            foreach (var detected in licenses)
            {
                var row = Scan(declared, detected);
                if (row.Status != LicenseStatus.Conflict) continue;
                contradictions++;
                foreach (var listed in detections)
                {
                    var listing = Scan("id:MIT|id:ISC", listed);
                    foreach (var component in new[] { Merge(row, listing), Merge(listing, row) })
                    {
                        if (component.Status != LicenseStatus.Conflict || Violations(component, "MIT", "ISC", "Apache-2.0", "SSPL-1.0") != 1) hidden.Add($"{declared}, {detected}, {listed}: {component.Status}");
                    }
                }
            }
        }

        await Assert.That(contradictions).IsGreaterThan(10);
        await Assert.That(hidden).IsEmpty();
    }

    // Only an entry of a declared listing can be explained by a detection that says more. A classifier alone in another
    // row lists nothing, so adding that row leaves the conflict.
    [Test]
    public async Task Merge_LoneClassifierBesideAResolvedListing_KeepsTheConflict()
    {
        var lockfile = FromLockfile("MIT OR ISC");
        var listing = Scan("id:MIT|id:ISC", "expression:MIT OR ISC OR Apache-2.0");
        var classifier = Scan("name:License :: OSI Approved :: Apache Software License", null);
        ScanComponent[] rows = [lockfile, listing, classifier];

        await Assert.That(Merge(lockfile, listing).Status).IsEqualTo(LicenseStatus.Conflict);
        foreach (var order in Orders)
        {
            var component = Merge(rows[order[0]], rows[order[1]], rows[order[2]]);

            await Assert.That(component.Status).IsEqualTo(LicenseStatus.Conflict);
            await Assert.That(Violations(component, "MIT", "ISC")).IsEqualTo(1);
        }
    }

    // A detection that offers a license as one choice does not make a declared spelling of it a repetition.
    // The allow-list has to admit the license itself.
    [Test]
    [Arguments("id:MIT|name:License :: OSI Approved :: Apache Software License", "expression:MIT OR Apache-2.0", 1, 0)]
    [Arguments("id:MIT|name:Apache 2.0", "expression:MIT OR Apache-2.0", 1, 0)]
    [Arguments("id:MIT|name:Apache 2.0", "expression:MIT OR Apache-2.0 WITH LLVM-exception", 1, 0)]
    [Arguments("id:MIT|name:Apache 2.0", "expression:MIT OR (Apache-2.0) WITH LLVM-exception", 1, 0)]
    [Arguments("id:MIT|name:Apache 2.0", "expression:MIT OR ((Apache-2.0) WITH LLVM-exception)", 1, 0)]
    [Arguments("id:MIT|name:Apache 2.0", "expression:MIT OR (ISC AND (Apache-2.0))", 1, 0)]
    [Arguments("id:MIT|name:Apache 2.0", "expression:MIT AND Apache-2.0", 1, 0)]
    [Arguments("id:MIT|name:Apache 2.0", null, 1, 1)]
    public async Task Merge_SpellingThatOnlyADetectionNames_NeedsAnAllowedLicense(string declared, string? detected, int withMit, int withBoth)
    {
        var row = Scan(declared, detected);
        foreach (var component in new[] { Merge(row), Merge(FromLockfile("MIT"), row), Merge(row, FromLockfile("MIT")) })
        {
            await Assert.That(Violations(component, "MIT")).IsEqualTo(withMit);
            await Assert.That(Violations(component, "MIT", "Apache-2.0")).IsEqualTo(withBoth);
        }
    }

    // A classifier or a known spelling names a license, so a detection alone resolves the component only when it is that
    // license. Merging a row that states nothing gives the result of the SBOM alone.
    [Test]
    [Arguments("name:License :: OSI Approved :: Apache Software License", "expression:MIT OR Apache-2.0", LicenseStatus.Ambiguous, 1, 0)]
    [Arguments("name:License :: OSI Approved :: Apache Software License", "expression:MIT AND Apache-2.0", LicenseStatus.Ambiguous, 1, 0)]
    [Arguments("name:License :: OSI Approved :: Apache Software License", "id:MIT", LicenseStatus.Ambiguous, 1, 1)]
    [Arguments("name:License :: OSI Approved :: Apache Software License", "id:Apache-2.0", LicenseStatus.Matched, 1, 0)]
    [Arguments("name:License :: OSI Approved :: Apache Software License", "expression:Apache-2.0 OR Apache-2.0", LicenseStatus.Matched, 1, 0)]
    [Arguments("name:License :: OSI Approved :: GNU General Public License v3 (GPLv3)", "expression:MIT OR GPL-3.0-only", LicenseStatus.Invalid, 1, 1)]
    [Arguments("name:Apache 2.0", "expression:MIT OR Apache-2.0", LicenseStatus.Ambiguous, 1, 0)]
    [Arguments("name:Apache 2.0", "id:MIT", LicenseStatus.Ambiguous, 1, 1)]
    // It names no license, so nothing contradicts the detection.
    [Arguments("name:License :: OSI Approved", "id:MIT", LicenseStatus.Matched, 0, 0)]
    // Ol does not know what it stands for.
    [Arguments("name:Example License", "id:MIT", LicenseStatus.Matched, 0, 0)]
    public async Task Merge_DetectionBesideOneKnownSpelling_ResolvesOnlyThatLicense(string declared, string detected, LicenseStatus expected, int withMit, int withBoth)
    {
        var row = Scan(declared, detected);
        var empty = Scan(null, null);
        foreach (var component in new[] { Merge(row), Merge(empty, row), Merge(row, empty) })
        {
            await Assert.That(component.Status).IsEqualTo(expected);
            await Assert.That(Violations(component, "MIT")).IsEqualTo(withMit);
            await Assert.That(Violations(component, "MIT", "Apache-2.0")).IsEqualTo(withBoth);
        }
    }

    // Other evidence can still state the choice. It cannot state MIT alone, because the declaration names Apache-2.0.
    [Test]
    [Arguments("MIT OR Apache-2.0", LicenseStatus.Matched, 0)]
    [Arguments("Apache-2.0", LicenseStatus.Conflict, 1)]
    [Arguments("MIT", LicenseStatus.Conflict, 1)]
    public async Task Merge_KnownSpellingAndDetectedChoiceBesideOtherEvidence_FollowsThatEvidence(string other, LicenseStatus expected, int violations)
    {
        var row = Scan("name:License :: OSI Approved :: Apache Software License", "expression:MIT OR Apache-2.0");
        foreach (var component in new[] { Merge(FromLockfile(other), row), Merge(row, FromLockfile(other)) })
        {
            await Assert.That(component.Status).IsEqualTo(expected);
            await Assert.That(Violations(component, "MIT")).IsEqualTo(violations);
        }
    }

    // Beside a declaration that Ol read, or whose spelling it knows, adding a detection does not turn a failure into a
    // pass. Apache-2.0 is in no allow-list here: when it is, a detection that names it can show what the declared
    // spelling stands for.
    [Test]
    public async Task Merge_AddingADetection_NeverTurnsAFailureIntoAPass()
    {
        const string classifier = "name:License :: OSI Approved :: Apache Software License";
        string?[] declarations = [null, "id:MIT", "id:Apache-2.0", "expression:MIT OR ISC", "id:MIT|id:ISC", classifier, "name:Apache 2.0", "id:MIT|" + classifier, "id:MIT|id:ISC|" + classifier];
        string?[] detections = [null, "id:MIT", "id:Apache-2.0", "expression:MIT OR ISC", "expression:MIT OR Apache-2.0", "expression:MIT OR ISC OR Apache-2.0", "id:MIT|id:ISC", classifier];
        string[][] policies = [["MIT"], ["MIT", "ISC"]];
        var rows = declarations.SelectMany(declared => detections.Select(detected => (Declared: declared, Row: Scan(declared, detected), Alone: Scan(declared, null)))).ToArray();
        var loosened = new List<string>();
        foreach (var locked in new[] { "", "MIT OR ISC", "License :: OSI Approved :: Apache Software License" })
        {
            var lockfile = locked.Length == 0 ? Scan(null, null) : FromLockfile(locked);
            foreach (var first in rows)
            {
                foreach (var second in rows)
                {
                    if (first.Declared is null && second.Declared is null && !locked.StartsWith("License ::", StringComparison.Ordinal)) continue;
                    var alone = Merge(lockfile, first.Alone, second.Alone);
                    var detected = Merge(lockfile, first.Row, second.Row);
                    foreach (var policy in policies)
                    {
                        if (Violations(alone, policy) == 1 && Violations(detected, policy) == 0) loosened.Add($"{locked}: {first.Row.License} and {second.Row.License}, allow {string.Join(", ", policy)}: {detected.Status} {detected.License}");
                    }
                }
            }
        }

        await Assert.That(loosened).IsEmpty();
    }

    // Two detections that contradict each other stay a conflict beside a listing. Other evidence resolves that only
    // when it accounts for both, not when each of them covers it.
    [Test]
    [Arguments(null, "id:MIT", "id:ISC", LicenseStatus.Conflict)]
    [Arguments(null, "id:MIT", "id:MIT", LicenseStatus.Ambiguous)]
    [Arguments("MIT", "expression:MIT OR ISC", "expression:MIT AND ISC", LicenseStatus.Conflict)]
    [Arguments("MIT", "expression:MIT OR SSPL-1.0", "expression:MIT OR Apache-2.0", LicenseStatus.Conflict)]
    [Arguments("MIT", "expression:MIT OR ISC", "expression:MIT OR ISC", LicenseStatus.Ambiguous)]
    [Arguments("MIT", "expression:MIT OR ISC", "expression:MIT OR ISC OR Apache-2.0", LicenseStatus.Ambiguous)]
    [Arguments("MIT OR ISC", "id:MIT", "id:ISC", LicenseStatus.Matched)]
    [Arguments("MIT OR ISC", "expression:MIT OR ISC", "expression:MIT AND ISC", LicenseStatus.Conflict)]
    public async Task Merge_DetectionsBesideAListing_HaveToAgreeWithEachOther(string? other, string first, string second, LicenseStatus expected)
    {
        var one = Scan("id:MIT|id:ISC", first);
        var two = Scan("id:MIT|id:ISC", second);
        foreach (var merged in new[] { Merge(one, two), Merge(two, one) })
        {
            var component = other is null ? merged : LicenseReconciler.AddCandidate(merged, LicenseCandidateFactory.Create(LicenseCandidateSource.PackageRegistry, LicenseCandidateKind.License, Encoding.UTF8.GetBytes(other), Spdx));

            await Assert.That(component.Status).IsEqualTo(expected);
        }
    }

    // A detection beside a listing resolves nothing, but the text in the package still contradicts it.
    [Test]
    [Arguments("id:MIT", LicenseStatus.Conflict)]
    [Arguments("id:GPL-3.0-only", LicenseStatus.Ambiguous)]
    public async Task Reconcile_DetectionBesideAListing_IsStillComparedWithASharedText(string detected, LicenseStatus expected)
    {
        var set = Utf8Slice.FromString("GPL-3.0-only; GPL-3.0-or-later");
        var component = LicenseReconciler.AddCandidate(
            Scan("id:MIT|id:GPL-3.0-only", detected),
            new LicenseCandidate(LicenseCandidateSource.PackageArtifact, LicenseCandidateKind.SharedText, set, set, LicenseStatus.Ambiguous, false, LicenseCandidateWarnings.None, default));

        await Assert.That(component.Status).IsEqualTo(expected);
    }

    // The expression that accounts for the others can come first, between them, or last.
    [Test]
    [Arguments("MIT", "SSPL-1.0", "MIT OR SSPL-1.0", LicenseStatus.Matched, 0)]
    [Arguments("MIT", "SSPL-1.0", "MIT AND SSPL-1.0", LicenseStatus.Matched, 1)]
    [Arguments("MIT", "MIT OR Apache-2.0", "MIT OR Apache-2.0 OR SSPL-1.0", LicenseStatus.Matched, 0)]
    [Arguments("MIT", "SSPL-1.0", "MIT OR Apache-2.0", LicenseStatus.Conflict, 1)]
    [Arguments("MIT", "SSPL-1.0", "Apache-2.0", LicenseStatus.Conflict, 1)]
    [Arguments("MIT", "MIT OR MIT", "MIT AND MIT-0", LicenseStatus.Matched, 1)]
    public async Task Merge_ThreeRowsInAnyOrder_ReachTheSameResult(string first, string second, string third, LicenseStatus expected, int violations)
    {
        var rows = new[] { first, second, third }.Select(static expression => Scan("expression:" + expression, null)).ToArray();
        foreach (var order in Orders)
        {
            var component = Merge(rows[order[0]], rows[order[1]], rows[order[2]]);

            await Assert.That(component.Status).IsEqualTo(expected);
            await Assert.That(Violations(component, "MIT")).IsEqualTo(violations);
        }
    }

    [Test]
    public async Task Merge_FourRowsWithARepeatedChoice_ReachTheSameResultInAnyOrder()
    {
        var rows = new[] { "MIT", "Apache-2.0", "MIT OR MIT", "MIT AND Apache-2.0" }.Select(static expression => Scan("expression:" + expression, null)).ToArray();
        foreach (var order in Orders)
        {
            for (var last = 0; last <= 3; last++)
            {
                var four = order.Select(index => rows[index]).ToList();
                four.Insert(last, rows[3]);
                var component = Merge([.. four]);

                await Assert.That(component.Status).IsEqualTo(LicenseStatus.Matched);
                await Assert.That(Violations(component, "MIT", "Apache-2.0")).IsEqualTo(0);
            }
        }
    }

    [Test]
    public async Task Merge_EveryThreeRows_DoNotDependOnTheirOrder()
    {
        string[] rows =
        [
            "id:MIT", "id:Apache-2.0", "id:SSPL-1.0", "expression:MIT OR SSPL-1.0", "expression:SSPL-1.0 OR MIT", "expression:MIT AND SSPL-1.0", "expression:(MIT OR SSPL-1.0) AND Apache-2.0", "expression:MIT OR Apache-2.0 OR SSPL-1.0", "expression:MIT OR MIT",
            "id:MIT|id:SSPL-1.0", "id:MIT|id:Apache-2.0", "name:Example License", "name:Apache 2.0", "name:LicenseRef-Commercial|name:License :: OSI Approved :: MIT License",
            "name:License :: OSI Approved :: MIT License", "name:License :: OSI Approved :: GNU General Public License v3 (GPLv3)",
        ];
        // One row can also state a declaration and a detection together.
        (string Declared, string Detected)[] both =
        [
            ("id:SSPL-1.0", "expression:MIT OR SSPL-1.0"), ("id:SSPL-1.0", "expression:MIT AND SSPL-1.0"), ("expression:MIT OR SSPL-1.0", "id:MIT"), ("id:MIT", "id:SSPL-1.0"),
            ("id:MIT|id:SSPL-1.0", "expression:MIT OR SSPL-1.0"), ("id:MIT|id:SSPL-1.0", "id:Apache-2.0"), ("id:MIT|id:SSPL-1.0", "expression:MIT AND SSPL-1.0"), ("id:MIT|id:SSPL-1.0", "expression:MIT OR Apache-2.0"), ("name:Example License", "id:MIT"), ("id:MIT", "id:MIT|id:SSPL-1.0"),
        ];
        var scanned = rows.Select(static row => Scan(row, null)).Concat(rows.Select(static row => Scan(null, row))).Concat(both.Select(static row => Scan(row.Declared, row.Detected))).ToArray();
        var differences = new List<string>();
        for (var i = 0; i < scanned.Length; i++)
        {
            for (var j = i; j < scanned.Length; j++)
            {
                for (var k = j; k < scanned.Length; k++)
                {
                    ScanComponent[] three = [scanned[i], scanned[j], scanned[k]];
                    var results = Orders.Select(order => Merge(three[order[0]], three[order[1]], three[order[2]])).Select(static component => (component.Status, Violations(component, "MIT", "Apache-2.0"))).Distinct().ToArray();
                    if (results.Length != 1) differences.Add($"{i}, {j}, {k}: {string.Join(" or ", results)}");
                }
            }
        }

        await Assert.That(differences).IsEmpty();
    }

    // A classifier is compared whichever source states it. Only a detection gives way to a declaration.
    [Test]
    [Arguments("License :: OSI Approved :: GNU General Public License v3 (GPLv3)", LicenseStatus.Ambiguous, 1)]
    [Arguments("License :: OSI Approved :: MIT License", LicenseStatus.Matched, 0)]
    public async Task Merge_ClassifierFromALockfile_IsComparedWithTheDeclaration(string classifier, LicenseStatus expected, int violations)
    {
        var declared = Scan("id:MIT", null);
        var lockfile = declared with
        {
            PrimaryCandidate = LicenseCandidateFactory.Create(LicenseCandidateSource.DependencyInput, LicenseCandidateKind.License, Utf8Slice.FromString(classifier), Spdx, new LicenseEvidence(LicenseEvidenceKind.DependencyInput)),
        };

        foreach (var component in new[] { Merge(lockfile, declared), Merge(declared, lockfile) })
        {
            await Assert.That(component.Status).IsEqualTo(expected);
            await Assert.That(Violations(component, "MIT")).IsEqualTo(violations);
        }
    }

    // Another source can state several licenses as one value, in any order.
    [Test]
    [Arguments("License :: OSI Approved :: MIT License", 0, 0)]
    [Arguments("License :: OSI Approved :: Apache Software License", 0, 0)]
    // A license field beside a shared text is evaluated, as SharedLicenseTextTests covers.
    [Arguments("Apache 2.0", 0, 1)]
    [Arguments("License :: OSI Approved :: BSD License", 1, 1)]
    public async Task Evaluate_SpellingBesideASet_ComparesEachMember(string value, int violations, int violationsBesideASharedText)
    {
        foreach (var set in new[] { "MIT; Apache-2.0", "Apache-2.0; MIT" })
        {
            var component = LicenseReconciler.AddCandidate(Scan("name:" + value, null), LicenseCandidateFactory.CreateLicenseSet(LicenseCandidateSource.PackageRegistry, Utf8Slice.FromString(set), Spdx));
            var shared = LicenseReconciler.AddCandidate(Scan("name:" + value, null), new LicenseCandidate(LicenseCandidateSource.PackageArtifact, LicenseCandidateKind.SharedText, Utf8Slice.FromString(set), Utf8Slice.FromString(set), LicenseStatus.Ambiguous, false, LicenseCandidateWarnings.None, default));
            // Free text with the same spelling is not a set.
            var text = LicenseReconciler.AddCandidate(Scan("name:" + value, null), LicenseCandidateFactory.Create(LicenseCandidateSource.PackageRegistry, LicenseCandidateKind.License, Utf8Slice.FromString(set), Spdx));

            await Assert.That(Violations(component, "MIT", "Apache-2.0")).IsEqualTo(violations);
            await Assert.That(Violations(shared, "MIT", "Apache-2.0")).IsEqualTo(violationsBesideASharedText);
            await Assert.That(Violations(text, "MIT", "Apache-2.0")).IsEqualTo(1);
        }
    }

    private static readonly int[][] Orders = [[0, 1, 2], [0, 2, 1], [1, 0, 2], [1, 2, 0], [2, 0, 1], [2, 1, 0]];

    private static ScanComponent Merge(params ReadOnlySpan<ScanComponent> rows)
    {
        var merged = rows[0] with { License = default, Status = LicenseStatus.Unknown, PrimaryCandidate = default, AdditionalCandidates = [] };
        foreach (var row in rows)
        {
            for (var i = 0; i < row.CandidateCount; i++) merged = LicenseReconciler.AddCandidate(merged, row.GetCandidate(i));
        }

        return merged;
    }

    private static ScanComponent FromLockfile(string license) => Scan("id:MIT", null) with
    {
        PrimaryCandidate = LicenseCandidateFactory.Create(LicenseCandidateSource.DependencyInput, LicenseCandidateKind.License, Utf8Slice.FromString(license), Spdx, new LicenseEvidence(LicenseEvidenceKind.DependencyInput)),
    };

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

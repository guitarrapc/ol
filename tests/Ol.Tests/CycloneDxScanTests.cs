using System.Text;
using System.Text.Json;
using Ol.Core;
using Ol.Core.Licensing;
using Ol.Core.Spdx;

namespace Ol.Tests;

public sealed class CycloneDxScanTests
{
    private static readonly SpdxLicenseIndex Spdx = new(["Apache-2.0", "GPL-2.0-only", "MIT"], ["Classpath-exception-2.0"]);

    [Test]
    public async Task Scan_RegisteredFormat_UsesItsOwnMarkerAndParser()
    {
        var format = new ScanInputFormat("test-json", "test-json-parser", "Test JSON");
        var registry = new DependencyInputRegistry([
          new DependencyInputHandler(ScanInputKind.Sbom, format, new(new DependencyInputMarker[] { new("testFormat"u8.ToArray(), DependencyInputMarkerValueKind.StringEquals, "test"u8.ToArray()) }), static (_, _, _, _) => new DependencyInventory(default, [], [], [], [])),
        ]);

        var report = DependencyInputScanner.Scan(Encoding.UTF8.GetBytes("""{ "testFormat": "test" }"""), Spdx, registry);

        await Assert.That(report.Input.Format).IsEqualTo(format);
    }

    [Test]
    public async Task Registry_WithDuplicatePublicInputFormat_RejectsRegistration()
    {
        var first = new DependencyInputHandler(ScanInputKind.Sbom, new ScanInputFormat("shared", "first-json", "First"), new(new DependencyInputMarker[] { new("first"u8.ToArray(), DependencyInputMarkerValueKind.StringEquals, "one"u8.ToArray()) }), static (_, _, _, _) => default);
        var second = new DependencyInputHandler(ScanInputKind.Sbom, new ScanInputFormat("SHARED", "second-json", "Second"), new(new DependencyInputMarker[] { new("second"u8.ToArray(), DependencyInputMarkerValueKind.StringEquals, "two"u8.ToArray()) }), static (_, _, _, _) => default);

        await Assert.That(() => new DependencyInputRegistry([first, second])).Throws<ArgumentException>();
    }

    [Test]
    public async Task TryNormalizeLicenseIdUtf8_KnownIdentifier_NormalizesWithoutInputString()
    {
        var normalized = Spdx.TryNormalizeLicenseIdUtf8("mit"u8, out var identifier);

        await Assert.That(normalized).IsTrue();
        await Assert.That(identifier).IsEqualTo("MIT");
    }

    [Test]
    public async Task Scan_CycloneDxGroup_QualifiesTheNameOnlyWhereTheEcosystemNamesPackagesThatWay()
    {
        // Every row carries a group. Whether it belongs in the package name is an ecosystem fact:
        // npm, Go, and Composer name a package with its namespace, Maven does not, and an unknown
        // ecosystem has no convention to apply.
        var sbom = Encoding.UTF8.GetBytes(
            """
            {
              "bomFormat": "CycloneDX",
              "specVersion": "1.6",
              "components": [
                { "type": "library", "group": "@tailwindcss", "name": "cli", "version": "4.1.11", "purl": "pkg:npm/%40tailwindcss/cli@4.1.11" },
                { "type": "library", "group": "github.com/gorilla", "name": "mux", "version": "1.8.1", "purl": "pkg:golang/github.com%2Fgorilla/mux@1.8.1" },
                { "type": "library", "group": "symfony", "name": "console", "version": "6.4.0", "purl": "pkg:composer/symfony/console@6.4.0" },
                { "type": "library", "group": "org.apache.commons", "name": "commons-lang3", "version": "3.12.0", "purl": "pkg:maven/org.apache.commons/commons-lang3@3.12.0" },
                { "type": "library", "group": "Some.Group", "name": "Newtonsoft.Json", "version": "13.0.3", "purl": "pkg:nuget/Newtonsoft.Json@13.0.3" },
                { "type": "library", "group": "unknown-group", "name": "mystery", "version": "1.0.0", "purl": "pkg:conan/mystery@1.0.0" }
              ]
            }
            """);

        var inventory = DependencyInputScanner.Scan(sbom, Spdx);

        await Assert.That(Names(inventory)).IsEquivalentTo([
            "@tailwindcss/cli",
            "github.com/gorilla/mux",
            "symfony/console",
            "commons-lang3",
            "Newtonsoft.Json",
            "mystery",
        ]);
    }

    [Test]
    public async Task Scan_CycloneDxScopedNpmPackage_NamesItAsTheNpmLockfileAdapterDoes()
    {
        var sbom = Encoding.UTF8.GetBytes(
            """
            {
              "bomFormat": "CycloneDX",
              "specVersion": "1.6",
              "components": [
                { "type": "library", "group": "@scope", "name": "pkg", "version": "1.2.3", "purl": "pkg:npm/%40scope/pkg@1.2.3" }
              ]
            }
            """);
        var packageLock = Encoding.UTF8.GetBytes(
            """
            {
              "lockfileVersion": 3,
              "name": "app",
              "version": "1.0.0",
              "packages": {
                "": { "name": "app", "version": "1.0.0", "dependencies": { "@scope/pkg": "^1.2.3" } },
                "node_modules/@scope/pkg": { "version": "1.2.3" }
              }
            }
            """);

        var fromSbom = DependencyInputScanner.Scan(sbom, Spdx);
        var fromLockfile = DependencyInputScanner.Scan(packageLock, Spdx);

        var sbomComponent = fromSbom.Components.Single();
        var lockfileComponent = fromLockfile.Components.Single(static component => component.Name.ToString() != "app");
        await Assert.That(sbomComponent.Name.ToString()).IsEqualTo("@scope/pkg");
        await Assert.That(sbomComponent.Name.ToString()).IsEqualTo(lockfileComponent.Name.ToString());
        await Assert.That(sbomComponent.Purl.ToString()).IsEqualTo(lockfileComponent.Purl.ToString());
    }

    [Test]
    public async Task Scan_CycloneDxGroupEdgeCases_LeaveTheNameUnchanged()
    {
        var sbom = Encoding.UTF8.GetBytes(
            """
            {
              "bomFormat": "CycloneDX",
              "specVersion": "1.6",
              "components": [
                { "type": "library", "name": "plain", "version": "1.0.0", "purl": "pkg:npm/plain@1.0.0" },
                { "type": "library", "group": "", "name": "empty-group", "version": "1.0.0", "purl": "pkg:npm/empty-group@1.0.0" },
                { "type": "library", "group": "@scope", "name": "@scope/already-qualified", "version": "1.0.0", "purl": "pkg:npm/%40scope/already-qualified@1.0.0" },
                { "type": "library", "group": "@scope", "name": "no-purl", "version": "1.0.0" }
              ]
            }
            """);

        var inventory = DependencyInputScanner.Scan(sbom, Spdx);

        await Assert.That(Names(inventory)).IsEquivalentTo([
            "plain",
            "empty-group",
            "@scope/already-qualified",
            "no-purl",
        ]);
    }

    private static string[] Names(DependencyInventory inventory)
        => [.. inventory.Components.Select(static component => component.Name.ToString())];

    [Test]
    public async Task ScanCycloneDxComponentWithSpdxLicenseIdReturnsMatchedComponent()
    {
        var sbom = Encoding.UTF8.GetBytes(
            """
            {
              "bomFormat": "CycloneDX",
              "specVersion": "1.5",
              "components": [
                {
                  "bom-ref": "pkg:npm/left-pad@1.3.0",
                  "type": "library",
                  "name": "left-pad",
                  "version": "1.3.0",
                  "purl": "pkg:npm/left-pad@1.3.0",
                  "licenses": [
                    {
                      "license": {
                        "id": "MIT"
                      }
                    }
                  ]
                }
              ]
            }
            """);

        var report = DependencyInputScanner.Scan(sbom, Spdx);

        await Assert.That(report.Input.Format).IsEqualTo(ScanInputFormat.CycloneDx);
        await Assert.That(report.Components.Length).IsEqualTo(1);

        var component = report.Components[0];
        await Assert.That(component.Name.ToString()).IsEqualTo("left-pad");
        await Assert.That(component.Version.ToString()).IsEqualTo("1.3.0");
        await Assert.That(component.Purl.ToString()).IsEqualTo("pkg:npm/left-pad@1.3.0");
        await Assert.That(component.Ecosystem).IsEqualTo("npm");
        await Assert.That(component.DependencyType).IsEqualTo(DependencyType.Unknown);
        await Assert.That(component.Status).IsEqualTo(LicenseStatus.Matched);
        await Assert.That(component.License.ToString()).IsEqualTo("MIT");
        await Assert.That(component.CandidateCount).IsEqualTo(1);
        await Assert.That(component.AdditionalCandidates.Length).IsEqualTo(0);
        await Assert.That(component.GetCandidate(0).Normalized.ToString()).IsEqualTo("MIT");
    }

    [Test]
    // The license list of this test has SSPL-1.0 and MIT, and only the first is stated as a license.
    [Arguments("""{ "license": { "id": "SSPL-1.0", "properties": [ { "name": "MIT", "value": "x" } ] } }""")]
    [Arguments("""{ "license": { "id": "SSPL-1.0", "licensing": { "licensor": { "organization": { "name": "MIT" } } } } }""")]
    [Arguments("""{ "license": { "id": "SSPL-1.0", "licensing": { "purchaser": { "individual": { "name": "MIT" } }, "altIds": [ "MIT" ] } } }""")]
    [Arguments("""{ "license": { "properties": [ { "name": "MIT", "value": "x" } ], "id": "SSPL-1.0" } }""")]
    [Arguments("""{ "expression": "SSPL-1.0", "properties": [ { "name": "MIT", "value": "x" } ] }""")]
    [Arguments("""{ "properties": [ { "name": "MIT", "value": "x" } ], "license": { "id": "SSPL-1.0" } }""")]
    public async Task Scan_CycloneDxLicenseWithNestedNames_KeepsTheStatedLicense(string entry)
    {
        var component = ScanLicenseEntry(entry);

        await Assert.That(component.Status).IsEqualTo(LicenseStatus.Matched);
        await Assert.That(component.License.ToString()).IsEqualTo("SSPL-1.0");
        await Assert.That(component.CandidateCount).IsEqualTo(1);
    }

    [Test]
    public async Task Scan_CycloneDxLicenseWithOnlyNestedNames_StatesNoLicense()
    {
        var component = ScanLicenseEntry("""{ "license": { "properties": [ { "name": "MIT", "value": "x" } ] } }""");

        await Assert.That(component.Status).IsEqualTo(LicenseStatus.Unknown);
    }

    [Test]
    [Arguments("""{ "license": { "text": { "content": "x" }, "properties": [ { "name": "MIT", "acknowledgement": "concluded", "url": "https://example.com/nested" } ], "name": "Custom", "acknowledgement": "declared", "url": "https://example.com/license" } }""")]
    [Arguments("""{ "license": { "name": "Custom", "acknowledgement": "declared", "url": "https://example.com/license", "text": { "content": "x" }, "properties": [ { "name": "MIT", "acknowledgement": "concluded", "url": "https://example.com/nested" } ] } }""")]
    public async Task Scan_CycloneDxLicenseWithNestedObjects_ReadsOnlyItsOwnMembers(string entry)
    {
        var component = ScanLicenseEntry(entry);

        var candidate = component.GetCandidate(0);
        await Assert.That(candidate.Raw.ToString()).IsEqualTo("Custom");
        await Assert.That(candidate.Evidence.Acknowledgement).IsEqualTo(LicenseAcknowledgement.Declared);
        await Assert.That(candidate.Evidence.DeclaredReference!.Value.ToString()).IsEqualTo("https://example.com/license");
    }

    private static ScanComponent ScanLicenseEntry(string entry)
    {
        var sbom = Encoding.UTF8.GetBytes($$"""
            { "bomFormat": "CycloneDX", "components": [ { "name": "example", "version": "1.0.0", "purl": "pkg:npm/example@1.0.0", "licenses": [ {{entry}} ] } ] }
            """);
        return DependencyInputScanner.Scan(sbom, new SpdxLicenseIndex(["MIT", "SSPL-1.0"], [])).Components[0];
    }

    [Test]
    public async Task Scan_UnescapedComponentText_RetainsUtf8SlicesUntilRendered()
    {
        var sbom = Encoding.UTF8.GetBytes(
            """
            {
              "bomFormat": "CycloneDX",
              "components": [
                {
                  "bom-ref": "pkg:npm/example@1.0.0",
                  "name": "example",
                  "version": "1.0.0",
                  "purl": "pkg:npm/example@1.0.0",
                  "licenses": [ { "license": { "id": "MIT" } } ]
                }
              ]
            }
            """);

        var component = DependencyInputScanner.Scan(sbom, Spdx).Components[0];

        await Assert.That(component.Name.Span.SequenceEqual("example"u8)).IsTrue();
        await Assert.That(component.Purl.Span.SequenceEqual("pkg:npm/example@1.0.0"u8)).IsTrue();
        await Assert.That(component.GetCandidate(0).Raw.Span.SequenceEqual("MIT"u8)).IsTrue();
    }

    [Test]
    public async Task Scan_PurlWithMixedCaseType_DetectsEcosystemWithoutDecoding()
    {
        var sbom = Encoding.UTF8.GetBytes(
            """
            {
              "bomFormat": "CycloneDX",
              "components": [
                { "name": "example", "purl": "pkg:NPM/example@1.0.0", "licenses": [ { "license": { "id": "MIT" } } ] }
              ]
            }
            """);

        var component = DependencyInputScanner.Scan(sbom, Spdx).Components[0];

        await Assert.That(component.Ecosystem).IsEqualTo("npm");
    }

    [Test]
    public async Task ScanCycloneDxComponentWithMultipleLicenseIdsReturnsAmbiguousComponent()
    {
        var sbom = Encoding.UTF8.GetBytes(
            """
            {
              "bomFormat": "CycloneDX",
              "components": [
                {
                  "name": "dual",
                  "licenses": [
                    { "license": { "id": "MIT" } },
                    { "license": { "id": "Apache-2.0" } }
                  ]
                }
              ]
            }
            """);

        var report = DependencyInputScanner.Scan(sbom, Spdx);

        await Assert.That(report.Components[0].Status).IsEqualTo(LicenseStatus.Ambiguous);
        await Assert.That(report.Components[0].License.ToString()).IsEqualTo("MIT, Apache-2.0 (?)");
        await Assert.That(report.Components[0].CandidateCount).IsEqualTo(2);
        await Assert.That(report.Components[0].GetCandidate(0).Raw.ToString()).IsEqualTo("MIT");
        await Assert.That(report.Components[0].GetCandidate(1).Raw.ToString()).IsEqualTo("Apache-2.0");
    }

    [Test]
    public async Task ScanCycloneDxComponentWithNoAssertionReturnsUnknownComponent()
    {
        var sbom = Encoding.UTF8.GetBytes(
            """
            {
              "bomFormat": "CycloneDX",
              "components": [
                {
                  "name": "mystery",
                  "licenses": [
                    { "license": { "id": "NOASSERTION" } }
                  ]
                }
              ]
            }
            """);

        var report = DependencyInputScanner.Scan(sbom, Spdx);

        await Assert.That(report.Components[0].Status).IsEqualTo(LicenseStatus.Unknown);
        await Assert.That(report.Components[0].License.ToString()).IsEqualTo("-");
    }

    [Test]
    public async Task Scan_WithUnknownLikeLicense_RetainsRawCandidateAndEvidence()
    {
        var sbom = Encoding.UTF8.GetBytes(
            """
            {
              "bomFormat": "CycloneDX",
              "components": [
                {
                  "name": "mystery",
                  "licenses": [ { "license": { "id": "NOASSERTION" } } ]
                }
              ]
            }
            """);

        var report = DependencyInputScanner.Scan(sbom, Spdx);

        var component = report.Components[0];
        await Assert.That(component.CandidateCount).IsEqualTo(1);
        await Assert.That(component.GetCandidate(0).Raw.ToString()).IsEqualTo("NOASSERTION");
        await Assert.That(component.GetCandidate(0).Status).IsEqualTo(LicenseStatus.Unknown);
    }

    [Test]
    public async Task Scan_WithDeprecatedIdentifierInsideExpression_AddsCandidateWarning()
    {
        var sbom = Encoding.UTF8.GetBytes(
            """
            {
              "bomFormat": "CycloneDX",
              "components": [
                {
                  "name": "deprecated-expression",
                  "licenses": [ { "license": { "expression": "gpl-2.0-only OR MIT" } } ]
                }
              ]
            }
            """);
        var deprecatedSpdx = new SpdxLicenseIndex(["GPL-2.0-only", "MIT"], [], ["GPL-2.0-only"]);

        var report = DependencyInputScanner.Scan(sbom, deprecatedSpdx);

        await Assert.That(report.Components[0].GetCandidate(0).Deprecated).IsTrue();
        await Assert.That(report.Components[0].Warnings.ToStrings()[0]).IsEqualTo("deprecated_spdx_identifier");
    }

    [Test]
    public async Task Scan_WithCycloneDxExpression_NormalizesSpdxExpression()
    {
        var sbom = Encoding.UTF8.GetBytes(
            """
            {
              "bomFormat": "CycloneDX",
              "components": [
                {
                  "name": "licensed",
                  "licenses": [
                    { "license": { "expression": "mit OR (apache-2.0 WITH classpath-exception-2.0)" } }
                  ]
                }
              ]
            }
            """);

        var report = DependencyInputScanner.Scan(sbom, Spdx);

        await Assert.That(report.Components[0].Status).IsEqualTo(LicenseStatus.Matched);
        await Assert.That(report.Components[0].License.ToString()).IsEqualTo("MIT OR (Apache-2.0 WITH Classpath-exception-2.0)");
    }

    [Test]
    public async Task Scan_WithUnknownIdentifierInCycloneDxExpression_ReturnsInvalidComponent()
    {
        var sbom = Encoding.UTF8.GetBytes(
            """
            {
              "bomFormat": "CycloneDX",
              "components": [
                {
                  "name": "invalid",
                  "licenses": [
                    { "license": { "expression": "MIT OR Not-A-License" } }
                  ]
                }
              ]
            }
            """);

        var report = DependencyInputScanner.Scan(sbom, Spdx);

        await Assert.That(report.Components[0].Status).IsEqualTo(LicenseStatus.Invalid);
        await Assert.That(report.Components[0].License.ToString()).IsEqualTo("MIT OR Not-A-License (?)");
    }

    [Test]
    public async Task Scan_WithNaturalLanguageCycloneDxLicenseName_ReturnsAmbiguousComponent()
    {
        var sbom = Encoding.UTF8.GetBytes(
            """
            {
              "bomFormat": "CycloneDX",
              "components": [
                {
                  "name": "ambiguous",
                  "licenses": [
                    { "license": { "name": "Apache License" } }
                  ]
                }
              ]
            }
            """);

        var report = DependencyInputScanner.Scan(sbom, Spdx);

        await Assert.That(report.Components[0].Status).IsEqualTo(LicenseStatus.Ambiguous);
        await Assert.That(report.Components[0].License.ToString()).IsEqualTo("Apache License (?)");
    }

    [Test]
    public async Task Scan_WithCycloneDxDependencyGraph_ClassifiesRootDirectAndTransitiveComponents()
    {
        var sbom = Encoding.UTF8.GetBytes(
            """
            {
              "bomFormat": "CycloneDX",
              "metadata": {
                "component": {
                  "bom-ref": "pkg:npm/app@1.0.0",
                  "name": "app",
                  "version": "1.0.0",
                  "purl": "pkg:npm/app@1.0.0",
                  "licenses": [ { "license": { "id": "MIT" } } ]
                }
              },
              "components": [
                {
                  "bom-ref": "pkg:npm/direct@1.0.0",
                  "name": "direct",
                  "version": "1.0.0",
                  "purl": "pkg:npm/direct@1.0.0",
                  "licenses": [ { "license": { "id": "MIT" } } ]
                },
                {
                  "bom-ref": "pkg:npm/transitive@1.0.0",
                  "name": "transitive",
                  "version": "1.0.0",
                  "purl": "pkg:npm/transitive@1.0.0",
                  "licenses": [ { "license": { "id": "MIT" } } ]
                }
              ],
              "dependencies": [
                { "ref": "pkg:npm/app@1.0.0", "dependsOn": [ "pkg:npm/direct@1.0.0" ] },
                { "ref": "pkg:npm/direct@1.0.0", "dependsOn": [ "pkg:npm/transitive@1.0.0" ] }
              ]
            }
            """);

        var report = DependencyInputScanner.Scan(sbom, Spdx);

        await Assert.That(report.Components.Length).IsEqualTo(3);
        await Assert.That(report.Components[0].Name.ToString()).IsEqualTo("app");
        await Assert.That(report.Components[0].DependencyType).IsEqualTo(DependencyType.Root);
        await Assert.That(report.Components[1].Name.ToString()).IsEqualTo("direct");
        await Assert.That(report.Components[1].DependencyType).IsEqualTo(DependencyType.Direct);
        await Assert.That(report.Components[2].Name.ToString()).IsEqualTo("transitive");
        await Assert.That(report.Components[2].DependencyType).IsEqualTo(DependencyType.Transitive);
    }

    [Test]
    public async Task Scan_WithAmbiguousFormatMarkers_ThrowsUnsupportedFormatError()
    {
        var sbom = Encoding.UTF8.GetBytes(
          """
          {
            "bomFormat": "CycloneDX",
            "spdxVersion": "SPDX-2.3",
            "components": [],
            "packages": []
          }
          """);

        await Assert.That(() => DependencyInputScanner.Scan(sbom, Spdx)).Throws<JsonException>();
    }
}

public sealed class SpdxScanTests
{
    private static readonly SpdxLicenseIndex Spdx = new(["Apache-2.0", "GPL-2.0-only", "MIT"], ["Classpath-exception-2.0"]);

    [Test]
    public async Task ScanSpdxPackageWithMatchingDeclaredAndConcludedReturnsMatchedComponent()
    {
        var sbom = Encoding.UTF8.GetBytes(
            """
            {
              "spdxVersion": "SPDX-2.3",
              "packages": [
                {
                  "SPDXID": "SPDXRef-Package-left-pad",
                  "name": "left-pad",
                  "versionInfo": "1.3.0",
                  "licenseDeclared": "mit",
                  "licenseConcluded": "MIT",
                  "externalRefs": [
                    {
                      "referenceCategory": "PACKAGE-MANAGER",
                      "referenceType": "purl",
                      "referenceLocator": "pkg:npm/left-pad@1.3.0"
                    }
                  ]
                }
              ]
            }
            """);

        var report = DependencyInputScanner.Scan(sbom, Spdx);

        await Assert.That(report.Input.Format).IsEqualTo(ScanInputFormat.Spdx);
        await Assert.That(report.Components.Length).IsEqualTo(1);

        var component = report.Components[0];
        await Assert.That(component.Name.ToString()).IsEqualTo("left-pad");
        await Assert.That(component.Version.ToString()).IsEqualTo("1.3.0");
        await Assert.That(component.Purl.ToString()).IsEqualTo("pkg:npm/left-pad@1.3.0");
        await Assert.That(component.Ecosystem).IsEqualTo("npm");
        await Assert.That(component.Status).IsEqualTo(LicenseStatus.Matched);
        await Assert.That(component.License.ToString()).IsEqualTo("MIT");
    }

    [Test]
    public async Task ScanSpdxPackageWithDifferentDeclaredAndConcludedReturnsConflictComponent()
    {
        var sbom = Encoding.UTF8.GetBytes(
            """
            {
              "spdxVersion": "SPDX-2.3",
              "packages": [
                {
                  "name": "conflicted",
                  "licenseDeclared": "MIT",
                  "licenseConcluded": "Apache-2.0"
                }
              ]
            }
            """);

        var report = DependencyInputScanner.Scan(sbom, Spdx);

        await Assert.That(report.Components[0].Status).IsEqualTo(LicenseStatus.Conflict);
        await Assert.That(report.Components[0].License.ToString()).IsEqualTo("MIT, Apache-2.0 (?)");
    }

    [Test]
    public async Task Scan_WithInvalidSpdxExpressionAndNoValidEvidence_ReturnsInvalidComponent()
    {
        var sbom = Encoding.UTF8.GetBytes(
            """
            {
              "spdxVersion": "SPDX-2.3",
              "packages": [
                {
                  "SPDXID": "SPDXRef-Package-invalid",
                  "name": "invalid",
                  "licenseDeclared": "MIT OR Not-A-License",
                  "licenseConcluded": "NOASSERTION"
                }
              ]
            }
            """);

        var report = DependencyInputScanner.Scan(sbom, Spdx);

        await Assert.That(report.Components[0].Status).IsEqualTo(LicenseStatus.Invalid);
        await Assert.That(report.Components[0].License.ToString()).IsEqualTo("MIT OR Not-A-License (?)");
    }

    [Test]
    public async Task Scan_WithSpdxRelationships_ClassifiesRootDirectAndTransitivePackages()
    {
        var sbom = Encoding.UTF8.GetBytes(
            """
            {
              "spdxVersion": "SPDX-2.3",
              "packages": [
                { "SPDXID": "SPDXRef-App", "name": "app", "licenseDeclared": "MIT" },
                { "SPDXID": "SPDXRef-Direct", "name": "direct", "licenseDeclared": "MIT" },
                { "SPDXID": "SPDXRef-Transitive", "name": "transitive", "licenseDeclared": "MIT" }
              ],
              "relationships": [
                { "spdxElementId": "SPDXRef-DOCUMENT", "relationshipType": "DESCRIBES", "relatedSpdxElement": "SPDXRef-App" },
                { "spdxElementId": "SPDXRef-App", "relationshipType": "DEPENDS_ON", "relatedSpdxElement": "SPDXRef-Direct" },
                { "spdxElementId": "SPDXRef-Direct", "relationshipType": "DEPENDS_ON", "relatedSpdxElement": "SPDXRef-Transitive" }
              ]
            }
            """);

        var report = DependencyInputScanner.Scan(sbom, Spdx);

        await Assert.That(report.Components[0].DependencyType).IsEqualTo(DependencyType.Root);
        await Assert.That(report.Components[1].DependencyType).IsEqualTo(DependencyType.Direct);
        await Assert.That(report.Components[2].DependencyType).IsEqualTo(DependencyType.Transitive);
    }
}

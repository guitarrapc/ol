using System.Text;
using System.Text.Json;
using Ol.Core;
using Ol.Core.Licensing;
using Ol.Core.PackageManagers;
using Ol.Core.Spdx;

namespace Ol.Tests;

/// <summary>Covers a license field that holds the whole text of a license instead of its identifier or name.</summary>
/// <remarks>
/// PyPI packages such as tiktoken publish the MIT text in their license field. The field has no place to report
/// unexplained words, so only a text without any resolves.
/// </remarks>
public sealed class LicenseFieldTextTests
{
    private const string Restriction = "Commercial use is prohibited.";

    private static readonly SpdxLicenseIndex Spdx = SpdxData.Load(null).Index;
    private static readonly string Mit = Render("MIT");
    private static readonly string Bsd = Render("BSD-3-Clause");

    [Test]
    [Arguments("MIT")]
    [Arguments("BSD-3-Clause")]
    [Arguments("Apache-2.0")]
    public async Task Create_WholeText_ResolvesTheLicense(string licenseId)
    {
        var text = Render(licenseId);

        var candidate = Create(text);

        await Assert.That(candidate.Status).IsEqualTo(LicenseStatus.Matched);
        await Assert.That(candidate.Normalized.ToString()).IsEqualTo(licenseId);
        // The report keeps what the publisher wrote.
        await Assert.That(candidate.Raw.ToString()).IsEqualTo(text);
    }

    [Test]
    public async Task Create_TextThatSaysMoreOrLess_StaysUnread()
    {
        string[] values =
        [
            // The template of MIT accepts any words before the text and in the place of the holder.
            $"{Restriction}\n\n{Mit}",
            Mit.Replace("Permission is hereby", $"{Restriction}\n\nPermission is hereby", StringComparison.Ordinal),
            $"{Mit}\n\n{Restriction}",
            $"{Mit}\n\n{Bsd}",
            Mit[..(Mit.Length / 2)],
            // Several identifiers share the text.
            Render("GPL-3.0-only"),
            // The URL names a license without stating its text.
            "Licensed under the terms that are published for everybody who wants to read them in full at the address https://www.apache.org/licenses/LICENSE-2.0",
            "MIT License, see the LICENSE file",
        ];
        foreach (var value in values)
        {
            var candidate = Create(value);

            await Assert.That(candidate.Status is LicenseStatus.Ambiguous or LicenseStatus.Invalid).IsTrue();
            await Assert.That(candidate.Normalized.ToString()).IsEqualTo(value);
        }
    }

    [Test]
    public async Task Create_DeprecatedIdentifierOfAText_IsReported()
    {
        var index = new SpdxLicenseIndex(["Old-1.0"], [], ["Old-1.0"]);
        var text = string.Join(' ', Enumerable.Range(0, 40).Select(static number => $"word{number}"));
        var reading = index.WithLicenseTexts(new SpdxLicenseTextMatcher("test", [new("Old-1.0", text)], licenseIndex: index));

        await Assert.That(Create(text, reading).Warnings).IsEqualTo(LicenseCandidateWarnings.DeprecatedSpdxIdentifier);
        // An index without license texts, as for SPDX data that holds none, reads names and identifiers only.
        await Assert.That(Create(text, index).Status).IsEqualTo(LicenseStatus.Ambiguous);
    }

    // Strict matching keeps its promise for a field as well.
    [Test]
    public async Task Create_TextWithAnAcceptedDifference_FollowsTheStrictMode()
    {
        var text = Mit.TrimEnd()[..^1];

        await Assert.That(Create(text).Normalized.ToString()).IsEqualTo("MIT");
        await Assert.That(Create(text, SpdxData.Load(null, strict: true).Index).Status).IsNotEqualTo(LicenseStatus.Matched);
    }

    // The text states the license as its identifier does, so whatever stands beside it has the same effect.
    [Test]
    public async Task Scan_TextInsteadOfTheIdentifier_ReachesTheSameResult()
    {
        string[] others =
        [
            "", """, { "license": { "id": "MIT" } }""", """, { "license": { "id": "SSPL-1.0" } }""", """, { "license": { "name": "LicenseRef-Commercial" } }""",
            """, { "license": { "name": "License :: OSI Approved :: MIT License" } }""", """, { "license": { "name": "License :: OSI Approved :: BSD License" } }""",
        ];
        string[] detections = ["", """{ "license": { "id": "MIT" } }""", """{ "license": { "id": "Apache-2.0" } }""", """{ "expression": "MIT OR SSPL-1.0" }"""];
        foreach (var other in others)
        {
            foreach (var detected in detections)
            {
                var text = Scan($$"""{ "license": { "name": {{JsonSerializer.Serialize(Mit)}} } }{{other}}""", detected);
                var identifier = Scan($$"""{ "license": { "id": "MIT" } }{{other}}""", detected);

                await Assert.That(text.Status).IsEqualTo(identifier.Status);
                await Assert.That(text.License.ToString()).IsEqualTo(identifier.License.ToString());
            }
        }
    }

    [Test]
    public async Task Scan_PipInspectLicenseField_ReadsTheText()
    {
        var input = Encoding.UTF8.GetBytes($$"""
            { "version": "1", "pip_version": "26.0", "environment": { "implementation_name": "cpython", "python_full_version": "3.13.1", "sys_platform": "linux", "platform_machine": "x86_64" },
              "installed": [ { "metadata": { "metadata_version": "2.1", "name": "example", "version": "1.0.0", "license": {{JsonSerializer.Serialize(Mit)}} }, "metadata_location": "/site/example-1.0.0.dist-info", "installer": "pip", "requested": true } ] }
            """);

        var component = DependencyInputScanner.Scan(input, Spdx, expectedFormat: ScanInputFormat.PipInspect).Components.Single(static component => component.Name.ToString() == "example");

        await Assert.That(component.Status).IsEqualTo(LicenseStatus.Matched);
        await Assert.That(component.License.ToString()).IsEqualTo("MIT");
    }

    private static LicenseCandidate Create(string value, SpdxLicenseIndex? index = null)
        => LicenseCandidateFactory.Create(LicenseCandidateSource.PackageRegistry, LicenseCandidateKind.License, Utf8Slice.FromString(value), index ?? Spdx);

    private static ScanComponent Scan(string licenses, string detected)
        => DependencyInputScanner.Scan(Encoding.UTF8.GetBytes($$"""
            { "bomFormat": "CycloneDX", "specVersion": "1.6",
              "components": [ { "type": "library", "name": "example", "version": "1.0.0", "purl": "pkg:pypi/example@1.0.0",
                "licenses": [ {{licenses}} ], "evidence": { "licenses": [ {{detected}} ] } } ] }
            """), Spdx).Components[0];

    private static string Render(string licenseId)
        => SpdxLicenseTextMatcherTests.RenderTemplate(SpdxLicenseTextMatcherTests.ReadBundledTemplates().Single(template => template.LicenseId == licenseId).Template, keepOptional: true, static () => false);
}

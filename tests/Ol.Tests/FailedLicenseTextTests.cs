using Ol.Core;
using Ol.Core.Licensing;
using Ol.Core.PackageManagers;
using Ol.Core.Spdx;
using Ol.Internals;

namespace Ol.Tests;

/// <summary>Covers a document that reproduces most of a license text, fails to match it, and holds the URL of that license.</summary>
/// <remarks>
/// The URL does not say how the text differs, so it resolves nothing. It still shows that the document is about
/// that license, and dropping that would let a package that declares MIT and ships a changed Apache-2.0 text pass as MIT.
/// </remarks>
public sealed class FailedLicenseTextTests
{
    private static readonly string Apache = SpdxLicenseTextMatcherTests.RenderTemplate(
        SpdxLicenseTextMatcherTests.ReadBundledTemplates().Single(template => template.LicenseId == "Apache-2.0").Template, keepOptional: true, static () => false);

    private static readonly string Changed = Apache + "\n\nCommercial use is prohibited.";

    private static readonly string Mit = SpdxLicenseTextMatcherTests.RenderTemplate(
        SpdxLicenseTextMatcherTests.ReadBundledTemplates().Single(template => template.LicenseId == "MIT").Template, keepOptional: true, static () => false);

    [Test]
    [Arguments("", "", LicenseStatus.Unknown)]
    [Arguments("Apache-2.0", "Apache-2.0", LicenseStatus.Matched)]
    [Arguments("MIT OR Apache-2.0", "MIT OR Apache-2.0", LicenseStatus.Matched)]
    [Arguments("MIT", "MIT, Apache-2.0 (?)", LicenseStatus.Conflict)]
    public async Task Collect_FailedText_ResolvesNothingAndContradictsAnotherLicense(string declared, string license, LicenseStatus status)
    {
        var component = Collect(declared, ("LICENSE", Changed));

        await Assert.That(component.License.ToString()).IsEqualTo(license);
        await Assert.That(component.Status).IsEqualTo(status);
        var document = component.GetCandidate(component.CandidateCount - 1);
        await Assert.That(document.Raw.ToString()).IsEqualTo("Apache-2.0");
        await Assert.That(document.Normalized.IsEmpty).IsTrue();
        // The document stays listed whatever the component resolves.
        await Assert.That(UnidentifiedLicenseDocuments.GetPath(document)).IsEqualTo("LICENSE");
    }

    [Test]
    // The files are read in the order of their names.
    [Arguments("COPYING", "LICENSE")]
    [Arguments("LICENSE", "COPYING")]
    public async Task Collect_FailedTextBesideTheTextOfAnotherLicense_IsAConflict(string failed, string matched)
    {
        var component = Collect("", (failed, Changed), (matched, Mit));

        await Assert.That(component.Status).IsEqualTo(LicenseStatus.Conflict);
        await Assert.That(component.License.ToString()).IsEqualTo("MIT, Apache-2.0 (?)");
    }

    [Test]
    // None of these is an expression, and the text that failed does not make up for that.
    [Arguments("SEE LICENSE IN LICENSE")]
    [Arguments("Apache 2")]
    [Arguments("License :: OSI Approved :: Apache Software License")]
    public async Task Check_FailedTextBesideAValueOlCannotRead_IsNotAllowed(string declared)
    {
        var component = Collect(declared, ("LICENSE", Changed));
        var spdx = SpdxData.Load(null);

        await Assert.That(component.Status).IsEqualTo(LicenseStatus.Ambiguous);
        await Assert.That(LicenseAllowPolicy.TryCreate(["Apache-2.0"], spdx.Index, out var policy, out _)).IsTrue();
        await Assert.That(policy.Evaluate([component]).Length).IsEqualTo(1);
    }

    private static ScanComponent Collect(string declared, params (string Name, string Text)[] documents)
    {
        var directory = Directory.CreateTempSubdirectory("ol-failed-");
        try
        {
            foreach (var (name, text) in documents) File.WriteAllText(Path.Combine(directory.FullName, name), text);
            var spdx = SpdxData.Load(null);
            ScanComponent[] components = [new("example", "1.0.0", default, "npm", DependencyType.Direct, LicenseStatus.Unknown, "pkg:npm/example@1.0.0", default, default, [])];
            if (declared.Length != 0)
            {
                components[0] = LicenseReconciler.AddCandidate(components[0], LicenseCandidateFactory.Create(
                    LicenseCandidateSource.DependencyInput, LicenseCandidateKind.License, Utf8Slice.FromString(declared), spdx.Index, new LicenseEvidence(LicenseEvidenceKind.DependencyInput)));
            }

            PackageArtifactDocumentCollector.CollectConventional(directory.FullName, components, 0, spdx.Matcher, spdx.Index);
            return components[0];
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}

using Ol.Core;
using Ol.Core.Licensing;
using Ol.Core.PackageManagers;
using Ol.Core.Spdx;

namespace Ol.Tests;

/// <summary>Holds real license documents whose text a template accepts although it states more than that license.</summary>
/// <remarks>
/// They are what 29 package versions without a declared license ship, found by comparing 2,863 license files with the text of
/// the license they resolve. <c>.github/docs/specs/resolution.md</c> says what a document must explain before it
/// alone establishes a license. Ol does not meet that yet, so each document states the license that a package without
/// a declaration should resolve from it and the one it resolves. The package is asked and not the matcher, because a
/// license may be detected without resolving the package. A change that closes a gap fails here and has to remove the recorded gap.
/// </remarks>
public class LicenseDocumentExpectationTests
{
    /// <summary>The expected answer of a document that does not establish a license on its own.</summary>
    private const string Nothing = "";

    [Test]
    // Another part of the package has another license, and the document says so.
    [Arguments("xamarin-androidx", Nothing, "MIT", 55)]
    [Arguments("speakeasy", Nothing, "MIT", 21)]
    [Arguments("signoz", Nothing, "MIT", 79)]
    [Arguments("portable-xaml", Nothing, "MIT", 29)]
    [Arguments("openfontsharp", Nothing, "MIT", 165)]
    [Arguments("yaml-v2", Nothing, "MIT", 39)]
    // One license twice, and a sentence about where a file comes from. Ol cannot tell that from a restriction.
    [Arguments("gopsutil-v2", Nothing, "BSD-3-Clause", 24)]
    [Arguments("gopsutil-v3", Nothing, "BSD-3-Clause", 24)]
    // A title, and a copyright notice that names further holders.
    [Arguments("amqp091-go", "BSD-2-Clause", "BSD-2-Clause", 6)]
    [Arguments("dapr", "Apache-2.0", "Apache-2.0", 10)]
    // Only the license. The name of the holder stands where the template has a variable.
    [Arguments("gonum-tools", "BSD-3-Clause", "BSD-3-Clause", 0)]
    [Arguments("goautoneg", "BSD-3-Clause", "BSD-3-Clause", 0)]
    public async Task Collect_PackageWithOnlyADocument_ResolvesTheRecordedAnswer(string document, string expected, string today, int unexplainedWords)
    {
        var directory = Directory.CreateTempSubdirectory("ol-document-");
        try
        {
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "license-documents", document + ".txt"), Path.Combine(directory.FullName, "LICENSE"));
            ScanComponent[] components = [new(document, "1.0.0", default, "npm", DependencyType.Direct, LicenseStatus.Unknown, $"pkg:npm/{document}@1.0.0", default, default, [])];
            var spdx = SpdxData.Load(null);

            var summary = PackageArtifactDocumentCollector.CollectConventional(directory.FullName, components, 0, spdx.Matcher, spdx.Index);

            await Assert.That(summary.DocumentCount).IsEqualTo(1);
            await Assert.That(components[0].License.ToString()).IsEqualTo(today).Because(expected == today
                ? "this document establishes the license"
                : $"the recorded gap is '{today}'; when a package resolves '{expected}', record that as the answer of today");
            await Assert.That(components[0].Status).IsEqualTo(today == Nothing ? LicenseStatus.Unknown : LicenseStatus.Matched);
            // What keeps a document from establishing a license is recorded, although it does not change the answer yet.
            await Assert.That(components[0].PrimaryCandidate.Evidence.PackageArtifact!.Unexplained!.Value.WordCount).IsEqualTo(unexplainedWords);
            // The URL inside a document can name a license too, and these documents are here for the template.
            await Assert.That(components[0].PrimaryCandidate.Evidence.PackageArtifact!.Matcher).IsEqualTo("spdx-template");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}

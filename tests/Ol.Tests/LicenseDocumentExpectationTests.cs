using Ol.Core.Spdx;

namespace Ol.Tests;

/// <summary>Holds real license documents whose text a template accepts although it states more than that license.</summary>
/// <remarks>
/// They are what 29 package versions without a declared license ship, found by comparing 2,863 license files with the text of
/// the license they resolve. <c>.github/docs/specs/resolution.md</c> says what a document must explain before it
/// alone establishes a license. Ol does not meet that yet, so each document states the answer it should get and the
/// answer it gets. A change that closes a gap fails here and has to remove the recorded gap.
/// </remarks>
public class LicenseDocumentExpectationTests
{
    /// <summary>The expected answer of a document that does not establish a license on its own.</summary>
    private const string Nothing = "";

    [Test]
    // Another part of the package has another license, and the document says so.
    [Arguments("xamarin-androidx", Nothing, "MIT")]
    [Arguments("speakeasy", Nothing, "MIT")]
    [Arguments("signoz", Nothing, "MIT")]
    [Arguments("portable-xaml", Nothing, "MIT")]
    [Arguments("openfontsharp", Nothing, "MIT")]
    [Arguments("yaml-v2", Nothing, "MIT")]
    // One license twice, and a sentence about where a file comes from. Ol cannot tell that from a restriction.
    [Arguments("gopsutil-v2", Nothing, "BSD-3-Clause")]
    [Arguments("gopsutil-v3", Nothing, "BSD-3-Clause")]
    // A title, and a copyright notice that names further holders.
    [Arguments("amqp091-go", "BSD-2-Clause", "BSD-2-Clause")]
    [Arguments("dapr", "Apache-2.0", "Apache-2.0")]
    // Only the license. The name of the holder stands where the template has a variable.
    [Arguments("gonum-tools", "BSD-3-Clause", "BSD-3-Clause")]
    [Arguments("goautoneg", "BSD-3-Clause", "BSD-3-Clause")]
    public async Task Match_DocumentStatingMoreThanALicense_ResolvesTheRecordedAnswer(string document, string expected, string today)
    {
        var text = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "license-documents", document + ".txt"));

        SpdxData.Load(null).Matcher.TryMatch(text, out var licenseId, out var kind);

        await Assert.That(licenseId).IsEqualTo(today).Because(expected == today
            ? "this document establishes the license"
            : $"the recorded gap is '{today}'; when Ol answers '{expected}', record that as the answer of today");
        await Assert.That(kind).IsEqualTo(SpdxLicenseTextMatchKind.Template);
    }
}

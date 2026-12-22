using System.Security.Cryptography;

namespace Ol.Core.Licensing;

/// <summary>Represents one license document a reviewer accepts although no SPDX identifier names it.</summary>
/// <remarks>
/// The document is identified by its bytes, so an unchanged license stays allowed across package versions
/// and a changed one fails again. The references and claims are recorded with it because a bundled document
/// alone does not prove what the publisher licenses the package under: when those change, the acceptance no
/// longer describes the same situation.
/// </remarks>
/// <param name="ContentSha256">The lowercase SHA-256 of the exact document bytes.</param>
/// <param name="DeclaredLicenseReferences">The distinct license references the publisher declared, in ordinal order.</param>
/// <param name="Claims">The distinct license claims other evidence made, in ordinal order.</param>
public sealed record AllowedLicenseDocument(
    string ContentSha256,
    string[] DeclaredLicenseReferences,
    string[] Claims)
{
    /// <summary>Gets the name a reviewer gave the license.</summary>
    public string Title { get; init; } = string.Empty;

    /// <summary>Gets why a reviewer accepted the license.</summary>
    public string Reason { get; init; } = string.Empty;

    /// <summary>Gets one package that carries the document, so a reviewer can open it.</summary>
    public string Example { get; init; } = string.Empty;

    /// <summary>Gets where the document is inside <see cref="Example"/>.</summary>
    public string Path { get; init; } = string.Empty;

    /// <summary>Normalizes a SHA-256 written as hexadecimal, or rejects anything else.</summary>
    public static bool TryNormalizeHash(string value, out string contentSha256)
    {
        var trimmed = value.AsSpan().Trim();
        if (trimmed.Length != SHA256.HashSizeInBytes * 2 || trimmed.ContainsAnyExcept(HexDigits))
        {
            contentSha256 = string.Empty;
            return false;
        }

        contentSha256 = trimmed.ToString().ToLowerInvariant();
        return true;
    }

    /// <summary>Describes one document of a component in the form an allowance is compared in.</summary>
    internal static AllowedLicenseDocument Describe(in ScanComponent component, PackageArtifactEvidence document)
    {
        var references = new SortedSet<string>(StringComparer.Ordinal);
        var claims = new SortedSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < component.CandidateCount; i++)
        {
            var candidate = component.GetCandidate(i);
            if (candidate.Evidence.DeclaredReference is { } reference)
            {
                // The text itself would copy a whole license into the baseline, and its document is hashed instead.
                references.Add(reference.Kind == DeclaredLicenseReferenceKind.InlineText ? "inline-text" : reference.Value.ToString());
            }

            if (IsClaim(candidate.Kind) && !candidate.Raw.IsEmpty) claims.Add(FormatClaim(candidate.Raw));
        }

        return new AllowedLicenseDocument(document.ContentSha256, [.. references], [.. claims])
        {
            Example = component.Purl.IsEmpty ? document.Artifact : component.Purl.ToString(),
            Path = document.Path,
        };
    }

    /// <summary>Gets the comparison key covering everything an allowance depends on.</summary>
    internal string GetKey()
        => string.Concat(ContentSha256, "\u001e", string.Join('\u001f', DeclaredLicenseReferences), string.Concat("\u001e", string.Join('\u001f', Claims)));

    /// <summary>Gets the document a candidate carries when no SPDX identifier was found for it.</summary>
    internal static PackageArtifactEvidence? GetUnresolvedDocument(in LicenseCandidate candidate)
        => candidate.Normalized.IsEmpty ? candidate.Evidence.PackageArtifact : null;

    private static readonly System.Buffers.SearchValues<char> HexDigits = System.Buffers.SearchValues.Create("0123456789abcdefABCDEF");

    /// <summary>Separates kinds that state a license from those that record how collecting one ended.</summary>
    private static bool IsClaim(LicenseCandidateKind kind) => kind
        is LicenseCandidateKind.License
        or LicenseCandidateKind.Id
        or LicenseCandidateKind.Name
        or LicenseCandidateKind.Expression
        or LicenseCandidateKind.Declared
        or LicenseCandidateKind.Concluded
        or LicenseCandidateKind.LicenseSet;

    /// <summary>Keeps a short claim readable and replaces a long one by its hash, so no difference is lost to truncation.</summary>
    private static string FormatClaim(Utf8Slice raw)
    {
        var value = raw.ToString();
        if (value.Length <= LicenseBaseline.MaxRawLength) return value;

        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(raw.Span, hash);
        return string.Concat("sha256:", Convert.ToHexStringLower(hash));
    }
}

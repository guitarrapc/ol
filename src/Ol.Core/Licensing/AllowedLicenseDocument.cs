using System.Security.Cryptography;
using System.Text;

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
    private readonly byte[][] referencesUtf8 = Encode(DeclaredLicenseReferences);
    private readonly byte[][] claimsUtf8 = Encode(Claims);

    /// <summary>Gets the distinct license references the publisher declared, in ordinal order.</summary>
    public string[] DeclaredLicenseReferences { get; } = DeclaredLicenseReferences;

    /// <summary>Gets the distinct license claims other evidence made, in ordinal order.</summary>
    public string[] Claims { get; } = Claims;

    /// <summary>Gets the name a reviewer gave the license.</summary>
    public string Title { get; init; } = string.Empty;

    /// <summary>Gets why a reviewer accepted the license.</summary>
    public string Reason { get; init; } = string.Empty;

    /// <summary>Gets one package that carries the document, so a reviewer can open it.</summary>
    public string Example { get; init; } = string.Empty;

    /// <summary>Gets the path of the document in <see cref="Example"/>, or in the repository its declared reference names.</summary>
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
                references.Add(Encoding.UTF8.GetString(ReferenceUtf8(reference)));
            }

            if (IsClaim(candidate.Kind) && !candidate.Raw.IsEmpty) claims.Add(FormatClaim(candidate.Raw));
        }

        return new AllowedLicenseDocument(document.ContentSha256, [.. references], [.. claims])
        {
            Example = GetIdentity(component).ToString(),
            Path = document.Path,
        };
    }

    /// <summary>
    /// Determines whether a component carrying this document declares the same references and claims.
    /// </summary>
    /// <remarks>
    /// Every component of a report can ask this, so it compares the source-backed UTF-8 and builds nothing.
    /// Candidates may repeat a value, which is why each side is looked up in the other instead of counted.
    /// </remarks>
    internal bool Matches(in ScanComponent component)
    {
        for (var i = 0; i < component.CandidateCount; i++)
        {
            var candidate = component.GetCandidate(i);
            if (candidate.Evidence.DeclaredReference is { } reference && !Contains(referencesUtf8, ReferenceUtf8(reference))) return false;
            if (IsClaim(candidate.Kind) && !candidate.Raw.IsEmpty && !ContainsClaim(claimsUtf8, candidate.Raw.Span)) return false;
        }

        foreach (var reference in referencesUtf8)
        {
            if (!DeclaresReference(component, reference)) return false;
        }

        foreach (var claim in claimsUtf8)
        {
            if (!MakesClaim(component, claim)) return false;
        }

        return true;
    }

    /// <summary>Orders entries by everything an allowance depends on.</summary>
    internal static int CompareIdentity(AllowedLicenseDocument left, AllowedLicenseDocument right)
    {
        var result = string.CompareOrdinal(left.ContentSha256, right.ContentSha256);
        if (result != 0) return result;
        result = left.DeclaredLicenseReferences.AsSpan().SequenceCompareTo(right.DeclaredLicenseReferences, StringComparer.Ordinal);
        return result != 0 ? result : left.Claims.AsSpan().SequenceCompareTo(right.Claims, StringComparer.Ordinal);
    }

    /// <summary>Gets the identity naming a component as an example.</summary>
    internal static Utf8Slice GetIdentity(in ScanComponent component)
        => component.Purl.IsEmpty ? component.SourceId : component.Purl;

    /// <summary>Gets the key that merges entries of several files. Built per recorded entry, never per component.</summary>
    /// <remarks>Lengths separate the values, because a value may contain any separator character.</remarks>
    internal string GetKey()
    {
        var key = new StringBuilder(ContentSha256).Append(DeclaredLicenseReferences.Length);
        foreach (var reference in DeclaredLicenseReferences) key.Append(':').Append(reference.Length).Append(':').Append(reference);
        foreach (var claim in Claims) key.Append(':').Append(claim.Length).Append(':').Append(claim);
        return key.ToString();
    }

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

    private static bool DeclaresReference(in ScanComponent component, ReadOnlySpan<byte> expected)
    {
        for (var i = 0; i < component.CandidateCount; i++)
        {
            if (component.GetCandidate(i).Evidence.DeclaredReference is { } reference && ReferenceUtf8(reference).SequenceEqual(expected)) return true;
        }

        return false;
    }

    private static bool MakesClaim(in ScanComponent component, ReadOnlySpan<byte> expected)
    {
        for (var i = 0; i < component.CandidateCount; i++)
        {
            var candidate = component.GetCandidate(i);
            if (IsClaim(candidate.Kind) && !candidate.Raw.IsEmpty && ClaimEquals(candidate.Raw.Span, expected)) return true;
        }

        return false;
    }

    private static bool Contains(byte[][] values, ReadOnlySpan<byte> value)
    {
        foreach (var current in values)
        {
            if (value.SequenceEqual(current)) return true;
        }

        return false;
    }

    private static bool ContainsClaim(byte[][] values, ReadOnlySpan<byte> raw)
    {
        foreach (var current in values)
        {
            if (ClaimEquals(raw, current)) return true;
        }

        return false;
    }

    private static bool ClaimEquals(ReadOnlySpan<byte> raw, ReadOnlySpan<byte> recorded)
    {
        if (!IsOverlong(raw)) return raw.SequenceEqual(recorded);
        if (recorded.Length != HashedClaimLength) return false;

        Span<byte> formatted = stackalloc byte[HashedClaimLength];
        FormatHashedClaim(raw, formatted);
        return formatted.SequenceEqual(recorded);
    }

    /// <summary>Gets a reference as recorded. Inline text is collected without its value, so only that it was declared is recorded.</summary>
    private static ReadOnlySpan<byte> ReferenceUtf8(DeclaredLicenseReference reference)
        => reference.Kind == DeclaredLicenseReferenceKind.InlineText ? "inline-text"u8 : reference.Value.Span;

    private static byte[][] Encode(string[] values)
    {
        if (values.Length == 0) return [];
        var result = new byte[values.Length][];
        for (var i = 0; i < values.Length; i++) result[i] = Encoding.UTF8.GetBytes(values[i]);
        return result;
    }

    private static ReadOnlySpan<byte> HashedClaimPrefix => "sha256:"u8;

    private static int HashedClaimLength => HashedClaimPrefix.Length + (SHA256.HashSizeInBytes * 2);

    /// <summary>A claim has no more characters than bytes, so only one with more bytes than the limit is counted.</summary>
    private static bool IsOverlong(ReadOnlySpan<byte> raw)
        => raw.Length > LicenseBaseline.MaxRawLength && Encoding.UTF8.GetCharCount(raw) > LicenseBaseline.MaxRawLength;

    private static void FormatHashedClaim(ReadOnlySpan<byte> raw, Span<byte> destination)
    {
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(raw, hash);
        HashedClaimPrefix.CopyTo(destination);
        Convert.TryToHexStringLower(hash, destination[HashedClaimPrefix.Length..], out _);
    }

    /// <summary>Keeps a short claim readable and replaces a long one by its hash, so no difference is lost to truncation.</summary>
    private static string FormatClaim(Utf8Slice raw)
    {
        if (!IsOverlong(raw.Span)) return raw.ToString();

        Span<byte> formatted = stackalloc byte[HashedClaimLength];
        FormatHashedClaim(raw.Span, formatted);
        return Encoding.UTF8.GetString(formatted);
    }
}

using System.Buffers;
using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Ol.Core.Licensing;

/// <summary>Represents one license evidence item retained for review inside a baseline entry.</summary>
/// <param name="Source">The evidence source token.</param>
/// <param name="Kind">The evidence kind token.</param>
/// <param name="Raw">The raw claim, truncated for display when overlong.</param>
/// <param name="Truncated">Whether <paramref name="Raw"/> was shortened.</param>
/// <param name="DeclaredLicenseReferenceKind">What sort of license reference the publisher declared.</param>
/// <param name="DeclaredLicenseReference">The declared license reference, exactly as the publisher wrote it.</param>
public readonly record struct LicenseBaselineEvidence(
    string Source,
    string Kind,
    string Raw,
    bool Truncated,
    string DeclaredLicenseReferenceKind = "",
    string DeclaredLicenseReference = "");

/// <summary>Represents one unconfirmed license document retained for review inside a baseline entry.</summary>
/// <param name="Reason">Why the document is unconfirmed, as the identifier that <c>check</c> prints.</param>
/// <remarks>Only a document the scan read, with a SHA-256 hash, is retained.</remarks>
/// <param name="Origin">Where the document was read from: <c>package</c> or <c>repository-file</c>.</param>
/// <param name="Path">The path of the document.</param>
/// <param name="ContentSha256">The SHA-256 hash of the document.</param>
public readonly record struct LicenseBaselineDocument(string Reason, string Origin, string Path, string ContentSha256);

/// <summary>Represents one acknowledged component: either its unresolved license, or its unconfirmed documents.</summary>
/// <param name="Ecosystem">The package ecosystem, when known.</param>
/// <param name="Name">The component name.</param>
/// <param name="Version">The component version.</param>
/// <param name="Purl">The versioned package URL, when available.</param>
/// <param name="Status">The status token of the component.</param>
/// <param name="Evidence">The claims and declared references that produced the status.</param>
/// <param name="Fingerprint">The lowercase hex SHA-256 over the status and untruncated evidence, or over the documents.</param>
/// <param name="Documents">The unconfirmed documents this entry acknowledges. Without any, it acknowledges the license status.</param>
public sealed record LicenseBaselineEntry(
    string Ecosystem,
    string Name,
    string Version,
    string Purl,
    string Status,
    LicenseBaselineEvidence[] Evidence,
    string Fingerprint,
    LicenseBaselineDocument[]? Documents = null);

/// <summary>
/// Holds the unresolved components a reviewer has already accepted, so that only newly unresolved
/// components fail a policy check. Acknowledgement removes a violation; it never alters evidence.
/// </summary>
public sealed class LicenseBaseline
{
    /// <summary>The persisted schema version.</summary>
    public const int SchemaVersion = 1;

    /// <summary>The maximum raw claim length retained in the file. The fingerprint covers the untruncated value.</summary>
    public const int MaxRawLength = 200;

    private const byte FieldSeparator = 0x1f;
    private const byte RecordSeparator = 0x1e;

    private readonly FrozenSet<string> acknowledged;

    private LicenseBaseline(FrozenSet<string> acknowledged) => this.acknowledged = acknowledged;

    /// <summary>Gets the number of acknowledged entries.</summary>
    public int Count => acknowledged.Count;

    /// <summary>Determines whether a component matches an entry by identity and unchanged evidence.</summary>
    public bool IsAcknowledged(in ScanComponent component)
        => acknowledged.Count != 0 && acknowledged.Contains(BuildLookupKey(component, ComputeFingerprint(component)));

    /// <summary>
    /// Computes the fingerprint that makes an acknowledgement expire by itself. It covers the status and
    /// every raw claim and declared reference, so a version bump, a corrected registry record, or a changed license file drops
    /// the entry and the component fails again until it is reviewed anew.
    /// </summary>
    public static string ComputeFingerprint(in ScanComponent component)
    {
        var candidateCount = component.CandidateCount;
        var buffer = new ArrayBufferWriter<byte>(64 + (candidateCount * 32));
        Write(buffer, component.Status.ToUtf8());
        buffer.Write([RecordSeparator]);

        // Sorting keeps the fingerprint independent of evidence completion order.
        var candidates = candidateCount == 0 ? [] : new LicenseCandidate[candidateCount];
        for (var i = 0; i < candidateCount; i++) candidates[i] = component.GetCandidate(i);
        Array.Sort(candidates, CandidateComparison);

        for (var i = 0; i < candidateCount; i++)
        {
            var candidate = candidates[i];
            Write(buffer, candidate.Source.ToUtf8());
            buffer.Write([FieldSeparator]);
            Write(buffer, candidate.Kind.ToUtf8());
            buffer.Write([FieldSeparator]);
            Write(buffer, candidate.Raw.Span);
            if (candidate.Evidence.DeclaredReference is { } declaredReference)
            {
                buffer.Write([FieldSeparator]);
                Write(buffer, DeclaredReferenceKindToUtf8(declaredReference.Kind));
                buffer.Write([FieldSeparator]);
                Write(buffer, declaredReference.Value.Span);
            }
            buffer.Write([RecordSeparator]);
        }

        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(buffer.WrittenSpan, hash);
        return Convert.ToHexStringLower(hash);
    }

    /// <summary>Determines whether an entry states exactly these unconfirmed documents, unchanged, for the component.</summary>
    internal bool AreDocumentsAcknowledged(in ScanComponent component, ReadOnlySpan<UnconfirmedLicenseDocument> documents)
        => acknowledged.Count != 0 && acknowledged.Contains(BuildLookupKey(component, ComputeDocumentFingerprint(component, CreateDocuments(component, documents))));

    /// <summary>Computes the fingerprint of an acknowledgement of documents.</summary>
    /// <remarks>
    /// It begins with a token that no status uses, so an entry for documents never acknowledges a license, and the
    /// other way round. It covers the license the documents were reviewed beside, and not why a document is
    /// unconfirmed, because the reviewer read the document and an Ol version can word the reason differently.
    /// </remarks>
    private static string ComputeDocumentFingerprint(in ScanComponent component, LicenseBaselineDocument[] documents)
    {
        var buffer = new ArrayBufferWriter<byte>(64 + (documents.Length * 128));
        Write(buffer, "documents"u8);
        buffer.Write([RecordSeparator]);
        Write(buffer, component.Status.ToUtf8());
        buffer.Write([FieldSeparator]);
        Write(buffer, component.License.Span);
        buffer.Write([RecordSeparator]);
        foreach (var document in documents)
        {
            Write(buffer, Encoding.UTF8.GetBytes(document.Origin));
            buffer.Write([FieldSeparator]);
            Write(buffer, Encoding.UTF8.GetBytes(document.Path));
            buffer.Write([FieldSeparator]);
            Write(buffer, Encoding.UTF8.GetBytes(document.ContentSha256));
            buffer.Write([RecordSeparator]);
        }

        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(buffer.WrittenSpan, hash);
        return Convert.ToHexStringLower(hash);
    }

    /// <summary>Projects the documents in a fixed order without repetition, so the order of evidence changes nothing.</summary>
    private static LicenseBaselineDocument[] CreateDocuments(in ScanComponent component, ReadOnlySpan<UnconfirmedLicenseDocument> documents)
    {
        var result = new HashSet<LicenseBaselineDocument>(documents.Length);
        foreach (var document in documents)
        {
            // Only documents the scan read reach here, because the policy lets no other be acknowledged.
            var artifact = component.GetCandidate(document.CandidateIndex).Evidence.PackageArtifact!;
            result.Add(new LicenseBaselineDocument(Encoding.UTF8.GetString(document.Kind.ToUtf8()), artifact.Origin == PackageArtifactOrigin.RepositoryFile ? "repository-file" : "package", artifact.Path, artifact.ContentSha256));
        }

        return [.. result
            .OrderBy(static document => document.Origin, StringComparer.Ordinal)
            .ThenBy(static document => document.Path, StringComparer.Ordinal)
            .ThenBy(static document => document.ContentSha256, StringComparer.Ordinal)];
    }

    /// <summary>Creates an in-memory baseline from entries, so a freshly written snapshot can be applied without re-reading it.</summary>
    public static LicenseBaseline FromEntries(ReadOnlySpan<LicenseBaselineEntry> entries)
    {
        var keys = new HashSet<string>(entries.Length, StringComparer.Ordinal);
        for (var i = 0; i < entries.Length; i++)
        {
            var entry = entries[i];
            keys.Add(BuildLookupKey(entry.Ecosystem, entry.Name, entry.Version, entry.Purl, entry.Fingerprint));
        }

        return new LicenseBaseline(keys.ToFrozenSet(StringComparer.Ordinal));
    }

    /// <summary>Unions several baselines into the set a component is checked against.</summary>
    /// <remarks>
    /// A component is acknowledged when any supplied baseline states it, so the composition is a union and
    /// the result cannot depend on the order the files were named. Nothing has to be reconciled: an entry
    /// already identifies itself by identity and evidence fingerprint, so two files stating different
    /// evidence for one component contribute two keys, and whichever matches the report is the one that
    /// applies.
    /// </remarks>
    public static LicenseBaseline Compose(ReadOnlySpan<LicenseBaseline> baselines)
    {
        if (baselines.Length == 1) return baselines[0];

        var keys = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < baselines.Length; i++)
        {
            ArgumentNullException.ThrowIfNull(baselines[i]);
            keys.UnionWith(baselines[i].acknowledged);
        }

        return new LicenseBaseline(keys.ToFrozenSet(StringComparer.Ordinal));
    }

    /// <summary>Builds the deterministic snapshot of every non-root component the policy allows to be acknowledged.</summary>
    /// <param name="components">The report components.</param>
    /// <param name="policy">The policy that decides what may be acknowledged.</param>
    /// <param name="earlier">What other baselines already acknowledge, which the snapshot leaves out.</param>
    public static LicenseBaselineEntry[] CreateEntries(ReadOnlySpan<ScanComponent> components, LicenseAllowPolicy policy, LicenseBaseline? earlier = null, ReadOnlySpan<DependencyUsage> componentUsages = default)
    {
        ArgumentNullException.ThrowIfNull(policy);
        if (components.IsEmpty) return [];

        var entries = new List<LicenseBaselineEntry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < components.Length; i++)
        {
            ref readonly var component = ref components[i];
            if (component.DependencyType == DependencyType.Root) continue;
            if (policy.CanAcknowledge(component) && earlier?.IsAcknowledged(component) != true)
            {
                var fingerprint = ComputeFingerprint(component);
                if (seen.Add(BuildLookupKey(component, fingerprint))) entries.Add(CreateEntry(component, fingerprint));
            }

            // A separate entry, so accepting a document never accepts a license status, and a baseline written
            // before the policy asked about documents does not answer for them.
            if (!policy.CanAcknowledgeDocuments(component, (uint)i < (uint)componentUsages.Length ? componentUsages[i] : DependencyUsage.Unknown)) continue;
            var unconfirmed = UnconfirmedLicenseDocuments.Find(component);
            if (earlier?.AreDocumentsAcknowledged(component, unconfirmed) == true) continue;
            var documents = CreateDocuments(component, unconfirmed);
            var documentFingerprint = ComputeDocumentFingerprint(component, documents);
            if (seen.Add(BuildLookupKey(component, documentFingerprint))) entries.Add(CreateEntry(component, documentFingerprint) with { Documents = documents });
        }

        var result = entries.ToArray();
        Array.Sort(result, CompareEntries);
        return result;
    }

    /// <summary>
    /// Writes the baseline as deterministic UTF-8 JSON. No generation timestamp is written so that
    /// regenerating an unchanged baseline produces no diff.
    /// </summary>
    public static byte[] Serialize(ReadOnlySpan<LicenseBaselineEntry> entries, string toolVersion, string licenseListVersion)
    {
        var buffer = new ArrayBufferWriter<byte>(256 + (entries.Length * 192));
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion"u8, SchemaVersion);

            writer.WriteStartObject("tool"u8);
            writer.WriteString("version"u8, toolVersion);
            writer.WriteEndObject();

            writer.WriteStartObject("spdx"u8);
            writer.WriteString("licenseListVersion"u8, licenseListVersion);
            writer.WriteEndObject();

            writer.WriteStartArray("acknowledged"u8);
            for (var i = 0; i < entries.Length; i++)
            {
                var entry = entries[i];
                writer.WriteStartObject();
                if (entry.Ecosystem.Length != 0) writer.WriteString("ecosystem"u8, entry.Ecosystem);
                writer.WriteString("name"u8, entry.Name);
                writer.WriteString("version"u8, entry.Version);
                if (entry.Purl.Length != 0) writer.WriteString("purl"u8, entry.Purl);
                writer.WriteString("status"u8, entry.Status);

                writer.WriteStartArray("evidence"u8);
                for (var j = 0; j < entry.Evidence.Length; j++)
                {
                    var evidence = entry.Evidence[j];
                    writer.WriteStartObject();
                    writer.WriteString("source"u8, evidence.Source);
                    writer.WriteString("kind"u8, evidence.Kind);
                    writer.WriteString("raw"u8, evidence.Raw);
                    if (evidence.Truncated) writer.WriteBoolean("truncated"u8, true);
                    if (evidence.DeclaredLicenseReferenceKind.Length != 0)
                    {
                        writer.WriteString("declaredLicenseReferenceKind"u8, evidence.DeclaredLicenseReferenceKind);
                        writer.WriteString("declaredLicenseReference"u8, evidence.DeclaredLicenseReference);
                    }
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                if (entry.Documents is { } documents)
                {
                    writer.WriteStartArray("documents"u8);
                    foreach (var document in documents)
                    {
                        writer.WriteStartObject();
                        writer.WriteString("reason"u8, document.Reason);
                        writer.WriteString("origin"u8, document.Origin);
                        writer.WriteString("path"u8, document.Path);
                        if (document.ContentSha256.Length != 0) writer.WriteString("contentSha256"u8, document.ContentSha256);
                        writer.WriteEndObject();
                    }

                    writer.WriteEndArray();
                }

                writer.WriteString("fingerprint"u8, entry.Fingerprint);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>
    /// Parses a persisted baseline. An unusable document is an error rather than a silently empty
    /// baseline, so a mistyped path is reported instead of changing which components fail.
    /// </summary>
    public static bool TryParse(ReadOnlySpan<byte> utf8, out LicenseBaseline baseline, out string error)
    {
        baseline = null!;
        try
        {
            var reader = new Utf8JsonReader(utf8);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            {
                error = "The baseline must be a JSON object.";
                return false;
            }

            var schemaVersion = -1;
            var keys = new HashSet<string>(StringComparer.Ordinal);
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                if (reader.ValueTextEquals("schemaVersion"u8))
                {
                    if (!reader.Read() || reader.TokenType != JsonTokenType.Number || !reader.TryGetInt32(out schemaVersion))
                    {
                        error = "The baseline schemaVersion must be a number.";
                        return false;
                    }
                }
                else if (reader.ValueTextEquals("acknowledged"u8))
                {
                    if (!TryReadEntries(ref reader, keys, out error)) return false;
                }
                else
                {
                    reader.Read();
                    reader.Skip();
                }
            }

            if (schemaVersion < 0)
            {
                error = "The baseline is missing schemaVersion.";
                return false;
            }

            if (schemaVersion != SchemaVersion)
            {
                error = $"Unsupported baseline schemaVersion {schemaVersion}; this build supports {SchemaVersion}.";
                return false;
            }

            baseline = new LicenseBaseline(keys.ToFrozenSet(StringComparer.Ordinal));
            error = string.Empty;
            return true;
        }
        catch (JsonException exception)
        {
            error = $"The baseline is not valid JSON: {exception.Message}";
            return false;
        }
    }

    private static bool TryReadEntries(ref Utf8JsonReader reader, HashSet<string> keys, out string error)
    {
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartArray)
        {
            error = "The baseline acknowledged value must be an array.";
            return false;
        }

        while (reader.Read() && reader.TokenType == JsonTokenType.StartObject)
        {
            string ecosystem = string.Empty, name = string.Empty, version = string.Empty, purl = string.Empty, fingerprint = string.Empty;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                if (reader.ValueTextEquals("ecosystem"u8)) ecosystem = ReadString(ref reader);
                else if (reader.ValueTextEquals("name"u8)) name = ReadString(ref reader);
                else if (reader.ValueTextEquals("version"u8)) version = ReadString(ref reader);
                else if (reader.ValueTextEquals("purl"u8)) purl = ReadString(ref reader);
                else if (reader.ValueTextEquals("fingerprint"u8)) fingerprint = ReadString(ref reader);
                else
                {
                    reader.Read();
                    reader.Skip();
                }
            }

            if (fingerprint.Length == 0 || (purl.Length == 0 && name.Length == 0))
            {
                error = "A baseline entry must have a fingerprint and an identity.";
                return false;
            }

            keys.Add(BuildLookupKey(ecosystem, name, version, purl, fingerprint));
        }

        error = string.Empty;
        return true;
    }

    private static string ReadString(ref Utf8JsonReader reader)
        => reader.Read() && reader.TokenType == JsonTokenType.String ? reader.GetString() ?? string.Empty : string.Empty;

    private static LicenseBaselineEntry CreateEntry(in ScanComponent component, string fingerprint)
    {
        var candidateCount = component.CandidateCount;
        var evidence = candidateCount == 0 ? [] : new LicenseBaselineEvidence[candidateCount];
        for (var i = 0; i < candidateCount; i++)
        {
            var candidate = component.GetCandidate(i);
            var raw = candidate.Raw.ToString();
            var truncated = raw.Length > MaxRawLength;
            var declaredReference = candidate.Evidence.DeclaredReference;
            evidence[i] = new LicenseBaselineEvidence(
                Encoding.UTF8.GetString(candidate.Source.ToUtf8()),
                Encoding.UTF8.GetString(candidate.Kind.ToUtf8()),
                truncated ? raw[..MaxRawLength] : raw,
                truncated,
                declaredReference is null ? string.Empty : Encoding.UTF8.GetString(DeclaredReferenceKindToUtf8(declaredReference.Kind)),
                declaredReference?.Value.ToString() ?? string.Empty);
        }

        Array.Sort(evidence, static (left, right) =>
        {
            var result = string.CompareOrdinal(left.Source, right.Source);
            if (result != 0) return result;
            result = string.CompareOrdinal(left.Kind, right.Kind);
            if (result != 0) return result;
            result = string.CompareOrdinal(left.Raw, right.Raw);
            if (result != 0) return result;
            result = string.CompareOrdinal(left.DeclaredLicenseReferenceKind, right.DeclaredLicenseReferenceKind);
            return result != 0 ? result : string.CompareOrdinal(left.DeclaredLicenseReference, right.DeclaredLicenseReference);
        });

        return new LicenseBaselineEntry(
            component.Ecosystem ?? string.Empty,
            component.Name.ToString(),
            component.Version.ToString(),
            component.Purl.ToString(),
            Encoding.UTF8.GetString(component.Status.ToUtf8()),
            evidence,
            fingerprint);
    }

    private static int CompareEntries(LicenseBaselineEntry left, LicenseBaselineEntry right)
    {
        var result = string.CompareOrdinal(left.Ecosystem, right.Ecosystem);
        if (result != 0) return result;
        result = string.CompareOrdinal(left.Name, right.Name);
        if (result != 0) return result;
        result = string.CompareOrdinal(left.Version, right.Version);
        if (result != 0) return result;
        result = string.CompareOrdinal(left.Purl, right.Purl);
        return result != 0 ? result : string.CompareOrdinal(left.Fingerprint, right.Fingerprint);
    }

    private static readonly Comparison<LicenseCandidate> CandidateComparison = CompareCandidates;

    private static int CompareCandidates(LicenseCandidate left, LicenseCandidate right)
    {
        var result = left.Source.ToUtf8().SequenceCompareTo(right.Source.ToUtf8());
        if (result != 0) return result;
        result = left.Kind.ToUtf8().SequenceCompareTo(right.Kind.ToUtf8());
        if (result != 0) return result;
        result = Utf8Slice.CompareOrdinal(left.Raw, right.Raw);
        if (result != 0) return result;

        var leftReference = left.Evidence.DeclaredReference;
        var rightReference = right.Evidence.DeclaredReference;
        if (leftReference is null) return rightReference is null ? 0 : -1;
        if (rightReference is null) return 1;

        result = leftReference.Kind.CompareTo(rightReference.Kind);
        return result != 0 ? result : Utf8Slice.CompareOrdinal(leftReference.Value, rightReference.Value);
    }

    /// <summary>Maps a declared reference kind to the token the fingerprint and the baseline entry name it by.</summary>
    /// <remarks>
    /// A reference is null when nothing was declared, so <see cref="DeclaredLicenseReferenceKind.None"/> never reaches
    /// here and the one remaining kind is the fallback. The tokens are the ones the report writes and reads back, so a
    /// fingerprint and the report that explains it name the same reference the same way.
    /// </remarks>
    private static ReadOnlySpan<byte> DeclaredReferenceKindToUtf8(DeclaredLicenseReferenceKind kind) => kind switch
    {
        DeclaredLicenseReferenceKind.Location => "location"u8,
        DeclaredLicenseReferenceKind.InlineText => "inline-text"u8,
        _ => "artifact-path"u8,
    };

    private static string BuildLookupKey(in ScanComponent component, string fingerprint)
        => BuildLookupKey(component.Ecosystem ?? string.Empty, component.Name.ToString(), component.Version.ToString(), component.Purl.ToString(), fingerprint);

    private static string BuildLookupKey(string ecosystem, string name, string version, string purl, string fingerprint)
        => purl.Length != 0
            ? string.Concat(purl, " ", fingerprint)
            : string.Join(' ', ecosystem, name, version, fingerprint);

    private static void Write(ArrayBufferWriter<byte> buffer, ReadOnlySpan<byte> value)
    {
        if (value.IsEmpty) return;
        buffer.Write(value);
    }
}

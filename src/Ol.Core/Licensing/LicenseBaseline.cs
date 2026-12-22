using System.Buffers;
using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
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

/// <summary>Represents one acknowledged unresolved component.</summary>
/// <param name="Ecosystem">The package ecosystem, when known.</param>
/// <param name="Name">The component name.</param>
/// <param name="Version">The component version.</param>
/// <param name="Purl">The versioned package URL, when available.</param>
/// <param name="Status">The acknowledged unresolved status token.</param>
/// <param name="Evidence">The claims and declared references that produced the status.</param>
/// <param name="Fingerprint">The lowercase hex SHA-256 over the status and untruncated evidence.</param>
public sealed record LicenseBaselineEntry(
    string Ecosystem,
    string Name,
    string Version,
    string Purl,
    string Status,
    LicenseBaselineEvidence[] Evidence,
    string Fingerprint);

/// <summary>
/// Holds the unresolved components and the license documents a reviewer has already accepted, so that only
/// newly unresolved components fail a policy check. Acceptance removes a violation; it never alters evidence.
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
    private readonly AllowedLicenseDocument[] documents;
    private readonly FrozenDictionary<string, AllowedLicenseDocument[]> documentsByHash;
    private readonly FrozenSet<string> documentHashes;

    private LicenseBaseline(HashSet<string> acknowledged, Dictionary<string, AllowedLicenseDocument> documentsByKey, HashSet<string> documentHashes)
    {
        this.acknowledged = acknowledged.ToFrozenSet(StringComparer.Ordinal);
        this.documentHashes = documentHashes.ToFrozenSet(StringComparer.Ordinal);
        documents = Order(documentsByKey);
        documentsByHash = GroupByHash(documents);
    }

    /// <summary>Gets the number of acknowledged entries.</summary>
    public int Count => acknowledged.Count;

    /// <summary>Gets the recorded document allowances in the order they are written.</summary>
    public ReadOnlySpan<AllowedLicenseDocument> AllowedDocuments => documents;

    /// <summary>Gets whether any license document is allowed.</summary>
    internal bool HasAllowances => documents.Length != 0 || documentHashes.Count != 0;

    /// <summary>Determines whether a component carries unresolved documents and every one of them is allowed.</summary>
    internal bool AllowsEveryDocument(in ScanComponent component)
    {
        if (!HasAllowances) return false;

        var found = false;
        for (var i = 0; i < component.CandidateCount; i++)
        {
            if (AllowedLicenseDocument.GetUnresolvedDocument(component.GetCandidate(i)) is not { } evidence) continue;
            if (!TryGetAllowance(component, evidence, out _)) return false;
            found = true;
        }

        return found;
    }

    /// <summary>Finds the allowance covering a document. An allowance made for one run has no recorded entry to return.</summary>
    /// <remarks>The hash is asked first, so a component whose document nobody allowed is dismissed by one lookup.</remarks>
    internal bool TryGetAllowance(in ScanComponent component, PackageArtifactEvidence evidence, out AllowedLicenseDocument? recorded)
    {
        if (documentsByHash.TryGetValue(evidence.ContentSha256, out var entries))
        {
            foreach (var entry in entries)
            {
                if (!entry.Matches(component)) continue;
                recorded = entry;
                return true;
            }
        }

        recorded = null;
        return documentHashes.Contains(evidence.ContentSha256);
    }

    /// <summary>Splits the ordered entries, where those of one hash are adjacent.</summary>
    private static FrozenDictionary<string, AllowedLicenseDocument[]> GroupByHash(AllowedLicenseDocument[] documents)
    {
        if (documents.Length == 0) return FrozenDictionary<string, AllowedLicenseDocument[]>.Empty;

        var groups = new Dictionary<string, AllowedLicenseDocument[]>(StringComparer.Ordinal);
        for (var start = 0; start < documents.Length;)
        {
            var hash = documents[start].ContentSha256;
            var end = start + 1;
            while (end < documents.Length && string.Equals(documents[end].ContentSha256, hash, StringComparison.Ordinal)) end++;
            groups.Add(hash, documents[start..end]);
            start = end;
        }

        return groups.ToFrozenDictionary(StringComparer.Ordinal);
    }

    /// <summary>Determines whether a component matches an entry by identity and unchanged evidence.</summary>
    public bool IsAcknowledged(in ScanComponent component)
        => acknowledged.Count != 0 && acknowledged.Contains(BuildLookupKey(component, ComputeFingerprint(component)));

    /// <summary>
    /// Computes the fingerprint that makes an acknowledgement expire by itself. It covers the status and
    /// every raw claim and declared reference, so a version bump or a corrected registry record drops the entry
    /// and the component fails again until it is reviewed anew. The content of a collected document is not covered.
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

    /// <summary>Creates an in-memory baseline from entries, so a freshly written snapshot can be applied without re-reading it.</summary>
    public static LicenseBaseline FromEntries(ReadOnlySpan<LicenseBaselineEntry> entries, ReadOnlySpan<AllowedLicenseDocument> documents = default)
    {
        var keys = new HashSet<string>(entries.Length, StringComparer.Ordinal);
        for (var i = 0; i < entries.Length; i++)
        {
            var entry = entries[i];
            keys.Add(BuildLookupKey(entry.Ecosystem, entry.Name, entry.Version, entry.Purl, entry.Fingerprint));
        }

        return new LicenseBaseline(keys, Index(documents), []);
    }

    /// <summary>Creates an in-memory baseline allowing documents for one run, whatever references and claims accompany them.</summary>
    /// <param name="hashes">Hashes normalized by <see cref="AllowedLicenseDocument.TryNormalizeHash"/>.</param>
    public static LicenseBaseline FromDocumentHashes(ReadOnlySpan<string> hashes)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < hashes.Length; i++) set.Add(hashes[i]);
        return new LicenseBaseline([], [], set);
    }

    /// <summary>Unions several baselines into the set a component is checked against.</summary>
    /// <remarks>
    /// A component is acknowledged when any supplied baseline states it, so the composition is a union and
    /// the result cannot depend on the order the files were named. Nothing has to be reconciled: an entry
    /// already identifies itself by identity and evidence fingerprint, so two files stating different
    /// evidence for one component contribute two keys, and whichever matches the report is the one that
    /// applies. Two entries allowing the same document differ only in what a reviewer wrote, where the one
    /// with a title is kept.
    /// </remarks>
    public static LicenseBaseline Compose(ReadOnlySpan<LicenseBaseline> baselines)
    {
        if (baselines.Length == 1) return baselines[0];

        var keys = new HashSet<string>(StringComparer.Ordinal);
        var documents = new Dictionary<string, AllowedLicenseDocument>(StringComparer.Ordinal);
        var hashes = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < baselines.Length; i++)
        {
            ArgumentNullException.ThrowIfNull(baselines[i]);
            keys.UnionWith(baselines[i].acknowledged);
            hashes.UnionWith(baselines[i].documentHashes);
            foreach (var document in baselines[i].documents) Add(documents, document.GetKey(), document);
        }

        return new LicenseBaseline(keys, documents, hashes);
    }

    /// <summary>
    /// Adds the documents with the given hashes to the recorded ones, once per distinct set of references and
    /// claims found with them. Recorded entries are kept as they are, including what a reviewer wrote.
    /// </summary>
    /// <remarks>
    /// A hash neither recorded nor carried by a component it could allow fails, because recording it would
    /// state an acceptance of a document nobody saw. What <paramref name="earlier"/> allows is not recorded
    /// again, for the same reason acknowledgements it states are not.
    /// </remarks>
    public static bool TryCreateDocuments(
        ReadOnlySpan<ScanComponent> components,
        LicenseAllowPolicy policy,
        ReadOnlySpan<string> hashes,
        ReadOnlySpan<AllowedLicenseDocument> recorded,
        out AllowedLicenseDocument[] documents,
        out string missingHash,
        LicenseBaseline? earlier = null)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var kept = FromEntries([], recorded);
        var remaining = new HashSet<string>(StringComparer.Ordinal);
        var requested = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < hashes.Length; i++)
        {
            requested.Add(hashes[i]);
            if (!kept.documentsByHash.ContainsKey(hashes[i]) && (earlier is null || !earlier.documentsByHash.ContainsKey(hashes[i]))) remaining.Add(hashes[i]);
        }

        var found = new Dictionary<string, List<(AllowedLicenseDocument Document, int ComponentIndex)>>(StringComparer.Ordinal);
        var foundCount = 0;
        for (var i = 0; requested.Count != 0 && i < components.Length; i++)
        {
            ref readonly var component = ref components[i];
            for (var j = 0; j < component.CandidateCount; j++)
            {
                if (AllowedLicenseDocument.GetUnresolvedDocument(component.GetCandidate(j)) is not { } evidence
                    || !requested.Contains(evidence.ContentSha256)
                    || !policy.CanAllowByDocument(component)) continue;

                remaining.Remove(evidence.ContentSha256);
                if (kept.TryGetAllowance(component, evidence, out _) || (earlier is not null && earlier.TryGetAllowance(component, evidence, out _))) continue;

                if (!found.TryGetValue(evidence.ContentSha256, out var entries)) found.Add(evidence.ContentSha256, entries = []);
                var index = 0;
                while (index < entries.Count && !entries[index].Document.Matches(component)) index++;
                if (index == entries.Count)
                {
                    entries.Add((AllowedLicenseDocument.Describe(component, evidence), i));
                    foundCount++;
                    continue;
                }

                // The smallest package is named, so the entry does not depend on the order of the report.
                var current = entries[index];
                var order = Utf8Slice.CompareOrdinal(AllowedLicenseDocument.GetIdentity(component), AllowedLicenseDocument.GetIdentity(components[current.ComponentIndex]));
                if (order < 0 || (order == 0 && string.CompareOrdinal(evidence.Path, current.Document.Path) < 0))
                {
                    entries[index] = (AllowedLicenseDocument.Describe(component, evidence), i);
                }
            }
        }

        foreach (var hash in hashes)
        {
            if (!remaining.Contains(hash)) continue;
            documents = [];
            missingHash = hash;
            return false;
        }

        documents = new AllowedLicenseDocument[kept.documents.Length + foundCount];
        kept.documents.CopyTo(documents, 0);
        var next = kept.documents.Length;
        foreach (var entries in found.Values)
        {
            foreach (var (document, _) in entries) documents[next++] = document;
        }

        Array.Sort(documents, AllowedLicenseDocument.CompareIdentity);
        missingHash = string.Empty;
        return true;
    }

    private static Dictionary<string, AllowedLicenseDocument> Index(ReadOnlySpan<AllowedLicenseDocument> documents)
    {
        var result = new Dictionary<string, AllowedLicenseDocument>(documents.Length, StringComparer.Ordinal);
        for (var i = 0; i < documents.Length; i++) Add(result, documents[i].GetKey(), documents[i]);
        return result;
    }

    /// <summary>Adds an entry, choosing between two for one document without regard to which came first.</summary>
    private static void Add(Dictionary<string, AllowedLicenseDocument> documents, string key, AllowedLicenseDocument document)
    {
        if (!documents.TryGetValue(key, out var current) || CompareText(document, current) < 0) documents[key] = document;
    }

    private static int CompareText(AllowedLicenseDocument left, AllowedLicenseDocument right)
    {
        var result = (left.Title.Length == 0).CompareTo(right.Title.Length == 0);
        if (result != 0) return result;
        result = (left.Reason.Length == 0).CompareTo(right.Reason.Length == 0);
        if (result != 0) return result;
        result = string.CompareOrdinal(left.Title, right.Title);
        if (result != 0) return result;
        result = string.CompareOrdinal(left.Reason, right.Reason);
        if (result != 0) return result;
        result = string.CompareOrdinal(left.Example, right.Example);
        return result != 0 ? result : string.CompareOrdinal(left.Path, right.Path);
    }

    private static AllowedLicenseDocument[] Order(Dictionary<string, AllowedLicenseDocument> documents)
    {
        if (documents.Count == 0) return [];

        var result = new AllowedLicenseDocument[documents.Count];
        documents.Values.CopyTo(result, 0);
        Array.Sort(result, AllowedLicenseDocument.CompareIdentity);
        return result;
    }

    /// <summary>Builds the deterministic snapshot of every non-root component the policy allows to be acknowledged.</summary>
    public static LicenseBaselineEntry[] CreateEntries(ReadOnlySpan<ScanComponent> components, LicenseAllowPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        if (components.IsEmpty) return [];

        var entries = new List<LicenseBaselineEntry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < components.Length; i++)
        {
            ref readonly var component = ref components[i];
            if (component.DependencyType == DependencyType.Root) continue;
            if (!policy.CanAcknowledge(component)) continue;

            var fingerprint = ComputeFingerprint(component);
            if (!seen.Add(BuildLookupKey(component, fingerprint))) continue;

            entries.Add(CreateEntry(component, fingerprint));
        }

        var result = entries.ToArray();
        Array.Sort(result, CompareEntries);
        return result;
    }

    /// <summary>
    /// Writes the baseline as deterministic UTF-8 JSON. No generation timestamp is written so that
    /// regenerating an unchanged baseline produces no diff.
    /// </summary>
    public static byte[] Serialize(
        ReadOnlySpan<LicenseBaselineEntry> entries,
        string toolVersion,
        string licenseListVersion,
        ReadOnlySpan<AllowedLicenseDocument> documents = default)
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
                writer.WriteString("fingerprint"u8, entry.Fingerprint);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            if (!documents.IsEmpty) WriteDocuments(writer, documents);
            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }

    private static void WriteDocuments(Utf8JsonWriter writer, ReadOnlySpan<AllowedLicenseDocument> documents)
    {
        writer.WriteStartArray("allowedLicenseDocuments"u8);
        foreach (var document in documents)
        {
            writer.WriteStartObject();
            if (document.Title.Length != 0) writer.WriteString("title"u8, Readable(document.Title));
            if (document.Reason.Length != 0) writer.WriteString("reason"u8, Readable(document.Reason));
            writer.WriteString("contentSha256"u8, document.ContentSha256);
            WriteStrings(writer, "declaredLicenseReferences"u8, document.DeclaredLicenseReferences);
            WriteStrings(writer, "claims"u8, document.Claims);
            if (document.Example.Length != 0) writer.WriteString("example"u8, Readable(document.Example));
            if (document.Path.Length != 0) writer.WriteString("path"u8, Readable(document.Path));
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static void WriteStrings(Utf8JsonWriter writer, ReadOnlySpan<byte> name, string[] values)
    {
        writer.WriteStartArray(name);
        for (var i = 0; i < values.Length; i++) writer.WriteStringValue(Readable(values[i]));
        writer.WriteEndArray();
    }

    /// <summary>Encodes text so most of what a reviewer wrote in another script stays readable. What the encoder still escapes reads back as the same text.</summary>
    private static JsonEncodedText Readable(string value)
        => JsonEncodedText.Encode(value, JavaScriptEncoder.UnsafeRelaxedJsonEscaping);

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
            var documents = new Dictionary<string, AllowedLicenseDocument>(StringComparer.Ordinal);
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
                else if (reader.ValueTextEquals("allowedLicenseDocuments"u8))
                {
                    if (!TryReadDocuments(ref reader, documents, out error)) return false;
                }
                else
                {
                    reader.Read();
                    reader.Skip();
                }
            }

            // Reading once more rejects content after the object instead of ignoring it.
            reader.Read();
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

            baseline = new LicenseBaseline(keys, documents, []);
            error = string.Empty;
            return true;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            // Reading text that is not valid Unicode throws the second one.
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

        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (reader.TokenType != JsonTokenType.StartObject)
            {
                error = "A baseline acknowledged entry must be an object.";
                return false;
            }

            var isText = true;
            string ecosystem = string.Empty, name = string.Empty, version = string.Empty, purl = string.Empty, fingerprint = string.Empty;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                if (reader.ValueTextEquals("ecosystem"u8)) isText &= TryReadString(ref reader, out ecosystem);
                else if (reader.ValueTextEquals("name"u8)) isText &= TryReadString(ref reader, out name);
                else if (reader.ValueTextEquals("version"u8)) isText &= TryReadString(ref reader, out version);
                else if (reader.ValueTextEquals("purl"u8)) isText &= TryReadString(ref reader, out purl);
                else if (reader.ValueTextEquals("fingerprint"u8)) isText &= TryReadString(ref reader, out fingerprint);
                else
                {
                    reader.Read();
                    reader.Skip();
                }
            }

            if (!isText)
            {
                error = "A baseline acknowledged entry must hold its identity and fingerprint as strings.";
                return false;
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

    private static bool TryReadDocuments(ref Utf8JsonReader reader, Dictionary<string, AllowedLicenseDocument> documents, out string error)
    {
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartArray)
        {
            error = "The baseline allowedLicenseDocuments value must be an array.";
            return false;
        }

        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (reader.TokenType != JsonTokenType.StartObject)
            {
                error = "A baseline allowedLicenseDocuments entry must be an object.";
                return false;
            }

            var isText = true;
            string title = string.Empty, reason = string.Empty, hash = string.Empty, example = string.Empty, path = string.Empty;
            string[] references = [], claims = [];
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                if (reader.ValueTextEquals("title"u8)) isText &= TryReadString(ref reader, out title);
                else if (reader.ValueTextEquals("reason"u8)) isText &= TryReadString(ref reader, out reason);
                else if (reader.ValueTextEquals("contentSha256"u8)) isText &= TryReadString(ref reader, out hash);
                else if (reader.ValueTextEquals("example"u8)) isText &= TryReadString(ref reader, out example);
                else if (reader.ValueTextEquals("path"u8)) isText &= TryReadString(ref reader, out path);
                else if (reader.ValueTextEquals("declaredLicenseReferences"u8))
                {
                    if (!TryReadStrings(ref reader, out references))
                    {
                        error = "A baseline allowedLicenseDocuments entry must list declaredLicenseReferences as strings.";
                        return false;
                    }
                }
                else if (reader.ValueTextEquals("claims"u8))
                {
                    if (!TryReadStrings(ref reader, out claims))
                    {
                        error = "A baseline allowedLicenseDocuments entry must list claims as strings.";
                        return false;
                    }
                }
                else
                {
                    reader.Read();
                    reader.Skip();
                }
            }

            if (!isText)
            {
                error = "A baseline allowedLicenseDocuments entry must hold title, reason, contentSha256, example and path as strings.";
                return false;
            }

            if (!AllowedLicenseDocument.TryNormalizeHash(hash, out hash))
            {
                error = "A baseline allowedLicenseDocuments entry must have a contentSha256 of 64 hexadecimal digits.";
                return false;
            }

            var document = new AllowedLicenseDocument(hash, references, claims) { Title = title, Reason = reason, Example = example, Path = path };
            Add(documents, document.GetKey(), document);
        }

        error = string.Empty;
        return true;
    }

    /// <summary>Reads a list as the distinct ordinal order it is compared in, so a hand-edited order changes nothing.</summary>
    private static bool TryReadStrings(ref Utf8JsonReader reader, out string[] values)
    {
        values = [];
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartArray) return false;

        var result = new SortedSet<string>(StringComparer.Ordinal);
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (reader.TokenType != JsonTokenType.String) return false;
            result.Add(reader.GetString()!);
        }

        values = [.. result];
        return true;
    }

    /// <summary>Reads a string, or null as an empty one. Any other value is passed over whole, so the reader stays on the entry.</summary>
    private static bool TryReadString(ref Utf8JsonReader reader, out string value)
    {
        value = string.Empty;
        reader.Read();
        if (reader.TokenType == JsonTokenType.String)
        {
            value = reader.GetString()!;
            return true;
        }

        reader.Skip();
        return reader.TokenType == JsonTokenType.Null;
    }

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

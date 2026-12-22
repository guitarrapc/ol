using System.Buffers;
using System.Buffers.Text;
using System.Text;
using ConsoleAppFramework;
using Ol.Core;
using Ol.Core.Licensing;
using Ol.Core.Reporting;
using Ol.Core.Spdx;
using Ol.Internals;

/// <summary>Check a canonical JSON scan report against an allow-list.</summary>
internal sealed class CheckCommands
{
    /// <summary>Gets the running tool version recorded in generated artifacts.</summary>
    internal static string ToolVersion => typeof(CheckCommands).Assembly.GetName().Version?.ToString() ?? "0.0.0";

    /// <summary>Check a canonical JSON scan report against allowed SPDX licenses.</summary>
    /// <param name="report">Persisted canonical JSON scan report to evaluate.</param>
    /// <param name="allowLicenses">Comma-separated SPDX License Identifiers.</param>
    /// <param name="allowDevLicenses">Comma-separated SPDX License Identifiers additionally allowed for development-only components.</param>
    /// <param name="excludePackages">Comma-separated package URL prefixes whose components are not evaluated. A prefix may stop at the ecosystem, as in pkg:github/.</param>
    /// <param name="spdxData">Directory containing licenses.json and exceptions.json.</param>
    /// <param name="verbose">Include persisted report diagnostics.</param>
    /// <param name="baseline">Repeatable baseline files acknowledging already reviewed unresolved components. A component is acknowledged when any of them states it.</param>
    /// <param name="updateBaseline">Rewrite the last baseline file, holding what the earlier ones do not already acknowledge.</param>
    /// <param name="allowLicenseDocuments">Comma-separated SHA-256 hashes of reviewed license documents to allow. With --update-baseline they are recorded in the last baseline; otherwise they apply to this run only.</param>
    /// <param name="sarif">Write violations as SARIF to this file for CI code scanning.</param>
    /// <param name="format">Output format: text or markdown.</param>
    [Command("check")]
    public int Check(
        string report,
        string allowLicenses,
        string? allowDevLicenses = null,
        string? excludePackages = null,
        string? spdxData = null,
        bool verbose = false,
        [InputPathsParser] string[]? baseline = null,
        bool updateBaseline = false,
        string? allowLicenseDocuments = null,
        string? sarif = null,
        CheckFormat format = CheckFormat.Text)
    {
        if (string.IsNullOrWhiteSpace(report))
        {
            Console.Error.WriteLine("Invalid license policy: --report must be specified.");
            return 1;
        }

        var developmentLicenseIds = allowDevLicenses is null
            ? []
            : allowDevLicenses.Split(',', StringSplitOptions.None);

        // An empty option is a supplied-but-empty scope statement, which is a configuration error rather than "exclude nothing".
        var excludedPackagePrefixes = excludePackages is null
            ? []
            : excludePackages.Split(',', StringSplitOptions.None);

        if (!TryParseDocumentHashes(allowLicenseDocuments, out var documentHashes, out var documentHashError))
        {
            Console.Error.WriteLine($"Invalid license policy: {documentHashError}");
            return 1;
        }

        var baselinePaths = NormalizeBaselinePaths(baseline);
        if (updateBaseline && baselinePaths.Length == 0)
        {
            Console.Error.WriteLine("Invalid license policy: --update-baseline requires --baseline.");
            return 1;
        }

        if (!ScanExecution.TryResolveSpdx(spdxData, out var reportSpdx, out var spdxError))
        {
            Console.Error.WriteLine(spdxError);
            return 1;
        }

        if (!LicenseAllowPolicy.TryCreate(allowLicenses.Split(',', StringSplitOptions.None), developmentLicenseIds, excludedPackagePrefixes, reportSpdx.Index, out var policy, out var reportPolicyError))
        {
            Console.Error.WriteLine($"Invalid license policy: {reportPolicyError}");
            return 1;
        }

        if (!ScanReportFile.TryRead(report, out var persisted, out var readError))
        {
            Console.Error.WriteLine(readError);
            return 1;
        }

        var components = persisted.Components;
        var inventory = persisted.Inventory;
        var reportComponentUsages = persisted.ComponentUsages;
        var licenseListVersion = reportSpdx.LicenseListVersion;
        if (verbose)
        {
            Console.Error.WriteLine($"Evaluating persisted report: {persisted.SourceReference}; SPDX {persisted.LicenseListVersion} at scan time");
        }

        // An unusable baseline is a command failure rather than a silently empty baseline, so a mistyped
        // path is reported instead of changing which components fail. When updating, the last file is the
        // one being replaced, so only the files before it state what is already acknowledged.
        var readCount = updateBaseline ? baselinePaths.Length - 1 : baselinePaths.Length;
        if (!TryComposeBaselines(baselinePaths.AsSpan(0, readCount), out var acknowledgements, out var baselineError))
        {
            Console.Error.WriteLine(baselineError);
            return 1;
        }

        if (updateBaseline)
        {
            // Only what the earlier files do not already state. Writing the complete snapshot would copy
            // the shared population into the file that composes with it, which is the duplication
            // composing them removes.
            // Allowed documents are the exception: a reviewer wrote part of them, so the replaced file is
            // read for them, and one that cannot be read is not overwritten.
            if (!BaselineFile.TryReadReplaced(baselinePaths[^1], out var replaced, out var replacedError))
            {
                Console.Error.WriteLine(replacedError);
                return 1;
            }

            if (!LicenseBaseline.TryCreateDocuments(components, policy, documentHashes, replaced is null ? [] : replaced.AllowedDocuments, out var documents, out var missingHash, acknowledgements))
            {
                Console.Error.WriteLine($"Invalid license policy: no component a document allowance can apply to carries license document {missingHash}.");
                return 1;
            }

            var allowances = Compose(acknowledgements, LicenseBaseline.FromEntries([], documents));
            var entries = LicenseBaseline.CreateEntries(SelectUnaccepted(components, allowances, policy), policy);
            if (!BaselineFile.TryWrite(baselinePaths[^1], entries, documents, licenseListVersion, out var writeError))
            {
                Console.Error.WriteLine(writeError);
                return 1;
            }

            acknowledgements = Compose(allowances, LicenseBaseline.FromEntries(entries));
        }
        else if (documentHashes.Length != 0)
        {
            acknowledgements = Compose(acknowledgements, LicenseBaseline.FromDocumentHashes(documentHashes));
        }

        int acknowledgedCount;
        int policyComponentCount;
        int excludedCount;
        int ambiguityAllowedCount;
        int developmentAllowedCount;
        var developmentAllowedComponents = Array.Empty<int>();
        LicensePolicyViolation[] violations;
        if (developmentLicenseIds.Length == 0)
        {
            violations = policy.Evaluate(components, default, acknowledgements, out acknowledgedCount, out policyComponentCount, out _, out excludedCount, out ambiguityAllowedCount);
            developmentAllowedCount = -1;
        }
        else if (reportComponentUsages is not null)
        {
            // A persisted report already carries per-component usage aligned with its components.
            violations = policy.Evaluate(components, reportComponentUsages, acknowledgements, out acknowledgedCount, out policyComponentCount, out developmentAllowedComponents, out excludedCount, out ambiguityAllowedCount);
            developmentAllowedCount = developmentAllowedComponents.Length;
        }
        else
        {
            // A report without persisted usage cannot prove development-only reachability and therefore fails closed.
            violations = policy.Evaluate(components, default, acknowledgements, out acknowledgedCount, out policyComponentCount, out developmentAllowedComponents, out excludedCount, out ambiguityAllowedCount);
            developmentAllowedCount = developmentAllowedComponents.Length;
        }

        var documentReview = LicenseDocumentReview.Create(components, violations, policy, acknowledgements);

        // Per-prefix attribution makes an exclusion entry that matches nothing visible, which the aggregate count cannot show.
        if (verbose && excludePackages is not null)
        {
            WriteExclusionMatches(policy, components);
        }

        // SARIF carries the same violation set as the text result; it is an additional projection, not a filter.
        if (!string.IsNullOrWhiteSpace(sarif))
        {
            try
            {
                File.WriteAllBytes(sarif, SarifRenderer.Render(inventory, components, violations, developmentAllowedComponents, ToolVersion, persisted.View, persisted.ExcludedInputPaths, persisted.DeclaresNoComponents));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                Console.Error.WriteLine($"Unable to write SARIF: {exception.Message}");
                return 1;
            }
        }

        try
        {
            using var writer = new PooledStreamBufferWriter(Console.OpenStandardOutput());
            if (format == CheckFormat.Markdown)
            {
                var resolvedLicenseIds = CollectResolvedLicenseIds(components, policy, reportSpdx.Index);
                CheckRenderer.WriteMarkdown(
                    writer,
                    persisted,
                    violations,
                    policyComponentCount,
                    baselinePaths.Length == 0 ? -1 : acknowledgedCount,
                    developmentAllowedCount,
                    excludePackages is null ? -1 : excludedCount,
                    ambiguityAllowedCount,
                    allowLicenses,
                    resolvedLicenseIds,
                    documentReview);
            }
            else
            {
                CheckRenderer.Write(
                    writer,
                    inventory,
                    components,
                    violations,
                    policyComponentCount,
                    baselinePaths.Length == 0 ? -1 : acknowledgedCount,
                    developmentAllowedCount,
                    excludePackages is null ? -1 : excludedCount,
                    ambiguityAllowedCount,
                    persisted.ExcludedInputPaths,
                    persisted.View,
                    persisted.DeclaresNoComponents,
                    verbose,
                    documentReview);
            }
        }
        catch (IOException exception)
        {
            Console.Error.WriteLine($"Unable to write check result: {exception.Message}");
            return 1;
        }

        // The run completed and the report is complete; what it proves is nothing, which is the state exit 3
        // exists to name. A pass here would make an unrestored project read as a project whose dependencies
        // are all allowed, and no baseline can acknowledge an inventory that has no components to acknowledge.
        if (persisted.DeclaresNoComponents) return 3;

        if (violations.Length == 0) return 0;

        // A run whose only findings are collection failures resolved nothing and proved nothing; reporting it as a
        // policy violation would make a registry outage indistinguishable from a forbidden license in CI.
        return CheckRenderer.IsIncomplete(violations) ? 3 : 2;
    }

    /// <summary>Drops empty entries so a supplied-but-blank option is not read as a path.</summary>
    private static string[] NormalizeBaselinePaths(string[]? baseline)
    {
        if (baseline is null || baseline.Length == 0) return [];

        var paths = new List<string>(baseline.Length);
        for (var i = 0; i < baseline.Length; i++)
        {
            if (!string.IsNullOrWhiteSpace(baseline[i])) paths.Add(baseline[i]);
        }

        return [.. paths];
    }

    /// <summary>Reads the allowed hashes. A supplied-but-empty entry is an error, as it is for the other lists.</summary>
    private static bool TryParseDocumentHashes(string? value, out string[] hashes, out string error)
    {
        hashes = value is null ? [] : value.Split(',', StringSplitOptions.None);
        for (var i = 0; i < hashes.Length; i++)
        {
            if (AllowedLicenseDocument.TryNormalizeHash(hashes[i], out var hash))
            {
                hashes[i] = hash;
                continue;
            }

            error = $"--allow-license-documents entries must be SHA-256 hashes of 64 hexadecimal digits: '{hashes[i]}'";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static string CollectResolvedLicenseIds(
        ReadOnlySpan<ScanComponent> components,
        LicenseAllowPolicy policy,
        SpdxLicenseIndex spdxLicenseIndex)
    {
        var licenseIds = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < components.Length; i++)
        {
            ref readonly var component = ref components[i];
            if (component.Status != LicenseStatus.Matched
                || component.License.IsEmpty
                || !policy.IsInScope(component))
            {
                continue;
            }

            SpdxExpression.TryCollectLicenseIds(component.License.Span, spdxLicenseIndex, licenseIds);
        }

        if (licenseIds.Count == 0) return string.Empty;
        var ordered = new string[licenseIds.Count];
        licenseIds.CopyTo(ordered);
        Array.Sort(ordered, StringComparer.Ordinal);
        return string.Join(',', ordered);
    }

    /// <summary>Reads every supplied baseline and unions them, or reports the first that cannot be read.</summary>
    private static bool TryComposeBaselines(ReadOnlySpan<string> paths, out LicenseBaseline? composed, out string error)
    {
        composed = null;
        error = string.Empty;
        if (paths.IsEmpty) return true;

        var baselines = new LicenseBaseline[paths.Length];
        for (var i = 0; i < paths.Length; i++)
        {
            if (!BaselineFile.TryRead(paths[i], out var parsed, out error)) return false;
            baselines[i] = parsed!;
        }

        composed = LicenseBaseline.Compose(baselines);
        return true;
    }

    private static LicenseBaseline Compose(LicenseBaseline? earlier, LicenseBaseline written)
        => earlier is null ? written : LicenseBaseline.Compose([earlier, written]);

    /// <summary>Returns the components neither acknowledged by an already-supplied baseline nor allowed by their documents.</summary>
    private static ScanComponent[] SelectUnaccepted(ScanComponent[] components, LicenseBaseline accepted, LicenseAllowPolicy policy)
    {
        if (accepted.Count == 0 && accepted.AllowedDocuments.IsEmpty) return components;

        var remaining = new List<ScanComponent>(components.Length);
        for (var i = 0; i < components.Length; i++)
        {
            if (!accepted.IsAcknowledged(components[i]) && !policy.IsAllowedByDocument(components[i], accepted)) remaining.Add(components[i]);
        }

        return [.. remaining];
    }

    private static void WriteExclusionMatches(LicenseAllowPolicy policy, ReadOnlySpan<ScanComponent> components)
    {
        var prefixes = policy.ExclusionPrefixes;
        if (prefixes.IsEmpty) return;

        var counts = ArrayPool<int>.Shared.Rent(prefixes.Length);
        try
        {
            policy.CountExclusionMatches(components, counts.AsSpan(0, prefixes.Length));
            PurlPrefixDiagnostics.WriteMatches("Exclusion", prefixes, counts.AsSpan(0, prefixes.Length));
        }
        finally
        {
            ArrayPool<int>.Shared.Return(counts);
        }
    }

}

/// <summary>Selects the check command output format.</summary>
internal enum CheckFormat
{
    /// <summary>Human-readable ASCII output for terminals.</summary>
    Text,

    /// <summary>GitHub-flavored Markdown output for CI summaries.</summary>
    Markdown,
}

/// <summary>Reads a persisted scan report at the application I/O boundary.</summary>
internal static class ScanReportFile
{
    public static bool TryRead(string path, out ScanReport report, out string error)
    {
        report = default;
        byte[] content;
        try
        {
            content = File.ReadAllBytes(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            error = $"Unable to read report: {exception.Message}";
            return false;
        }

        if (ScanReportReader.TryRead(content, out report, out var parseError))
        {
            error = string.Empty;
            return true;
        }

        error = $"Unable to read report: {parseError}";
        return false;
    }
}

/// <summary>Reads and writes the acknowledgement baseline at the application I/O boundary.</summary>
internal static class BaselineFile
{
    private static ReadOnlySpan<byte> Utf8Preamble => [0xEF, 0xBB, 0xBF];

    /// <summary>Reads the file an update replaces. One that is absent or empty states nothing, so there is nothing to keep.</summary>
    public static bool TryReadReplaced(string path, out LicenseBaseline? baseline, out string error)
    {
        baseline = null;
        error = string.Empty;
        return !File.Exists(path) || (TryReadContent(path, out var utf8, out error) && (utf8.IsEmpty || TryParse(utf8, out baseline, out error)));
    }

    public static bool TryRead(string path, out LicenseBaseline? baseline, out string error)
    {
        baseline = null;
        return TryReadContent(path, out var utf8, out error) && TryParse(utf8, out baseline, out error);
    }

    /// <summary>Reads the file without the preamble an editor may have added.</summary>
    private static bool TryReadContent(string path, out ReadOnlySpan<byte> utf8, out string error)
    {
        utf8 = default;
        try
        {
            utf8 = File.ReadAllBytes(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            error = $"Unable to read baseline: {exception.Message}";
            return false;
        }

        if (utf8.StartsWith(Utf8Preamble)) utf8 = utf8[Utf8Preamble.Length..];
        error = string.Empty;
        return true;
    }

    private static bool TryParse(ReadOnlySpan<byte> utf8, out LicenseBaseline? baseline, out string error)
    {
        baseline = null;
        if (LicenseBaseline.TryParse(utf8, out var parsed, out var parseError))
        {
            baseline = parsed;
            error = string.Empty;
            return true;
        }

        error = $"Unable to read baseline: {parseError}";
        return false;
    }

    public static bool TryWrite(string path, ReadOnlySpan<LicenseBaselineEntry> entries, ReadOnlySpan<AllowedLicenseDocument> documents, string licenseListVersion, out string error)
    {
        try
        {
            File.WriteAllBytes(path, LicenseBaseline.Serialize(entries, ToolVersion(), licenseListVersion, documents));
            error = string.Empty;
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            error = $"Unable to write baseline: {exception.Message}";
            return false;
        }
    }

    private static string ToolVersion()
        => typeof(BaselineFile).Assembly.GetName().Version?.ToString() ?? "0.0.0";
}

internal static class CheckRenderer
{
    /// <summary>Reports whether every violation is a collection failure, which makes the run inconclusive rather than failed.</summary>
    public static bool IsIncomplete(ReadOnlySpan<LicensePolicyViolation> violations)
    {
        for (var i = 0; i < violations.Length; i++)
        {
            if (violations[i].Kind != LicensePolicyViolationKind.Error) return false;
        }

        return true;
    }

    public static void Write(
        IBufferWriter<byte> writer,
        in DependencyInventory inventory,
        ReadOnlySpan<ScanComponent> components,
        ReadOnlySpan<LicensePolicyViolation> violations,
        int policyComponentCount,
        int acknowledgedCount = -1,
        int developmentAllowedCount = -1,
        int excludedCount = -1,
        int ambiguityAllowedCount = 0,
        string[]? excludedInputPaths = null,
        ScanReportViewScope view = default,
        bool declaresNoComponents = false,
        bool verbose = false,
        LicenseDocumentReview? documents = null)
    {
        WriteDependencyFilter(writer, view);
        WriteExcludedInputPaths(writer, excludedInputPaths);
        WriteOptionalCount(writer, "Excluded from evaluation: "u8, excludedCount, includeZero: true);
        WriteOptionalCount(writer, "Acknowledged by baseline: "u8, acknowledgedCount, includeZero: true);
        WriteOptionalCount(writer, "Allowed by development policy: "u8, developmentAllowedCount, includeZero: true);
        WriteOptionalCount(writer, "Allowed on every reading of ambiguous evidence: "u8, ambiguityAllowedCount, includeZero: false);
        if (documents is { AllowedComponentCount: > 0 })
        {
            WriteOptionalCount(writer, "Allowed by license document: "u8, documents.AllowedComponentCount, includeZero: false);
            WriteNewLine(writer);
            WriteUtf8(writer, "Allowed license documents"u8);
            WriteNewLine(writer);
            WriteTextDocuments(writer, documents.Allowed, allowed: true);
            WriteNewLine(writer);
        }

        // A report whose input contributed no inventory proves nothing about licenses, and every count being zero
        // is exactly what a fully allowed project looks like. Stated before the allow-list result, because the
        // allow-list result is the sentence a reader would otherwise take as the answer.
        if (declaresNoComponents)
        {
            WriteUtf8(writer, "License check incomplete: the report states its input declared no resolved dependencies."u8);
            WriteNewLine(writer);
            return;
        }

        if (violations.IsEmpty)
        {
            WriteUtf8(writer, "License check passed: "u8);
            WriteInt32(writer, policyComponentCount);
            WriteUtf8(writer, policyComponentCount == 1 ? " component satisfies the allow-list."u8 : " components satisfy the allow-list."u8);
            WriteNewLine(writer);
            return;
        }

        // An incomplete run is stated as such: nothing was proven about those components, which is not the same
        // claim as a policy violation, and the exit code makes the same distinction.
        if (IsIncomplete(violations))
        {
            WriteUtf8(writer, "License check incomplete: "u8);
            WriteInt32(writer, violations.Length);
            WriteUtf8(writer, violations.Length == 1 ? " component could not be evaluated."u8 : " components could not be evaluated."u8);
        }
        else
        {
            WriteUtf8(writer, "License check failed: "u8);
            WriteInt32(writer, violations.Length);
            WriteUtf8(writer, violations.Length == 1 ? " violation."u8 : " violations."u8);
        }
        WriteNewLine(writer);
        WriteNewLine(writer);
        // Reason states why policy rejected the component; Mechanism states why its evidence never settled,
        // and only the second one names an action. The path names the direct dependency a reviewer can
        // actually change, which the row identifying only the offending package never does when the
        // violation is transitive.
        Span<int> widths = stackalloc int[]
        {
            "Package"u8.Length,
            "Version"u8.Length,
            "Ecosystem"u8.Length,
            "Purl"u8.Length,
            "License/Status"u8.Length,
            "Reason"u8.Length,
            "Mechanism"u8.Length,
            "Reference"u8.Length,
            "Path"u8.Length,
            "Origins"u8.Length,
        };
        if (!verbose) widths = widths[..9];
        // The reference and the path are built strings, so the width pass keeps what it derived and the
        // write pass replays it. Resolve first, so nothing sits between the rental and its try.
        using var rootPaths = DependencyPathResolver.BuildRootPaths(inventory);
        var inventoryComponents = ComponentInventoryProjection.Create(inventory.Components, components);
        var origins = verbose
            ? UsageOriginProjection.Create(inventory, violations, inventoryComponents)
            : default;
        var originContexts = new List<int>();
        var originReferences = verbose ? new string[violations.Length] : [];
        if (verbose)
        {
            var numbers = new int[inventory.Contexts.Length];
            foreach (var origin in origins.ByOrigin)
            {
                if (originContexts.Count == 0 || !UsageOriginEquals(inventory.Contexts[originContexts[^1]], inventory.Contexts[origin.ContextIndex]))
                    originContexts.Add(origin.ContextIndex);
                numbers[origin.ContextIndex] = originContexts.Count;
            }
            for (var i = 0; i < violations.Length; i++)
            {
                var references = new StringBuilder();
                foreach (var origin in origins.GetOrigins(i))
                {
                    if (references.Length != 0) references.Append(", ");
                    references.Append('[').Append(numbers[origin.ContextIndex]).Append(']');
                }
                originReferences[i] = references.Length == 0 ? "-" : references.ToString();
                TextTable.Include(ref widths[9], originReferences[i]);
            }
        }
        var rows = ArrayPool<ViolationRow>.Shared.Rent(violations.Length);
        try
        {
            for (var i = 0; i < violations.Length; i++)
            {
                var violation = violations[i];
                ref readonly var component = ref components[violation.ComponentIndex];
                var path = DependencyPath(inventory, rootPaths, inventoryComponents.Get(violation.ComponentIndex));
                var row = ProjectViolation(component, violation.Kind, path);
                rows[i] = row;
                TextTable.Include(ref widths[0], Display(component.Name));
                TextTable.Include(ref widths[1], Display(component.Version));
                TextTable.Include(ref widths[2], component.Ecosystem);
                TextTable.Include(ref widths[3], Display(component.Purl));
                TextTable.Include(ref widths[4], LicenseOrStatus(component, violation.Kind));
                TextTable.Include(ref widths[5], Reason(violation.Kind));
                TextTable.Include(ref widths[6], MechanismUtf8(row));
                TextTable.Include(ref widths[7], row.Reference);
                TextTable.Include(ref widths[8], row.Path);
            }

            TextTable.WriteCell(writer, "Package"u8, widths[0]);
            TextTable.WriteCell(writer, "Version"u8, widths[1]);
            TextTable.WriteCell(writer, "Ecosystem"u8, widths[2]);
            TextTable.WriteCell(writer, "Purl"u8, widths[3]);
            TextTable.WriteCell(writer, "License/Status"u8, widths[4]);
            TextTable.WriteCell(writer, "Reason"u8, widths[5]);
            TextTable.WriteCell(writer, "Mechanism"u8, widths[6]);
            TextTable.WriteCell(writer, "Reference"u8, widths[7]);
            TextTable.WriteCell(writer, "Path"u8, widths[8], last: !verbose);
            if (verbose) TextTable.WriteCell(writer, "Origins"u8, widths[9], last: true);
            TextTable.WriteNewLine(writer);
            TextTable.WriteSeparator(writer, widths);

            var mechanismTally = new MechanismTally();
            for (var i = 0; i < violations.Length; i++)
            {
                var violation = violations[i];
                ref readonly var component = ref components[violation.ComponentIndex];
                var row = rows[i];
                if (row.Tallied) mechanismTally.Add(row.MechanismKind);

                TextTable.WriteCell(writer, Display(component.Name), widths[0]);
                TextTable.WriteCell(writer, Display(component.Version), widths[1]);
                TextTable.WriteCell(writer, component.Ecosystem, widths[2]);
                TextTable.WriteCell(writer, Display(component.Purl), widths[3]);
                TextTable.WriteCell(writer, LicenseOrStatus(component, violation.Kind), widths[4]);
                TextTable.WriteCell(writer, Reason(violation.Kind), widths[5]);
                TextTable.WriteCell(writer, MechanismUtf8(row), widths[6]);
                TextTable.WriteCell(writer, row.Reference, widths[7]);
                TextTable.WriteCell(writer, row.Path, widths[8], last: !verbose);
                if (verbose) TextTable.WriteCell(writer, originReferences[i], widths[9], last: true);
                TextTable.WriteNewLine(writer);
            }

            if (verbose) WriteTextOrigins(writer, inventory.Contexts, originContexts);
            mechanismTally.Write(writer);
            if (documents is { NotAllowed.Length: > 0 })
            {
                WriteNewLine(writer);
                WriteUtf8(writer, "License documents not allowed (review the text, then pass its SHA-256 to --allow-license-documents)"u8);
                WriteNewLine(writer);
                WriteTextDocuments(writer, documents.NotAllowed, allowed: false);
            }

            if (documents is { UnreadComponents.Length: > 0 })
            {
                WriteNewLine(writer);
                WriteUtf8(writer, "Packages with a license document that could not be read, which no SHA-256 can allow: "u8);
                WriteInt32(writer, documents.UnreadComponents.Length);
                WriteNewLine(writer);
            }
        }
        finally
        {
            ArrayPool<ViolationRow>.Shared.Return(rows, clearArray: true);
        }
    }

    /// <summary>Writes one row per document. An allowed one is named by its title, and one awaiting review by the hash to copy.</summary>
    private static void WriteTextDocuments(IBufferWriter<byte> writer, LicenseDocumentUse[] uses, bool allowed)
    {
        var heading = allowed ? "License" : "SHA-256";
        Span<int> widths = stackalloc int[] { heading.Length, "Packages"u8.Length, "Reference"u8.Length, "Claims"u8.Length, "Example"u8.Length, "Document"u8.Length };
        foreach (var use in uses)
        {
            TextTable.Include(ref widths[0], allowed ? DocumentTitle(use.Document) : use.Document.ContentSha256);
            TextTable.Include(ref widths[1], use.ComponentIndices.Length);
            TextTable.Include(ref widths[2], string.Join(", ", use.Document.DeclaredLicenseReferences));
            TextTable.Include(ref widths[3], string.Join(", ", use.Document.Claims));
            TextTable.Include(ref widths[4], use.Document.Example);
            TextTable.Include(ref widths[5], TextDocumentPath(use.Document, allowed));
        }

        TextTable.WriteCell(writer, heading, widths[0]);
        TextTable.WriteCell(writer, "Packages"u8, widths[1]);
        TextTable.WriteCell(writer, "Reference"u8, widths[2]);
        TextTable.WriteCell(writer, "Claims"u8, widths[3]);
        TextTable.WriteCell(writer, "Example"u8, widths[4]);
        TextTable.WriteCell(writer, "Document"u8, widths[5], last: true);
        WriteNewLine(writer);
        TextTable.WriteSeparator(writer, widths);
        foreach (var use in uses)
        {
            TextTable.WriteCell(writer, allowed ? DocumentTitle(use.Document) : use.Document.ContentSha256, widths[0]);
            TextTable.WriteCell(writer, use.ComponentIndices.Length, widths[1]);
            TextTable.WriteCell(writer, string.Join(", ", use.Document.DeclaredLicenseReferences), widths[2]);
            TextTable.WriteCell(writer, string.Join(", ", use.Document.Claims), widths[3]);
            TextTable.WriteCell(writer, use.Document.Example, widths[4]);
            TextTable.WriteCell(writer, TextDocumentPath(use.Document, allowed), widths[5], last: true);
            WriteNewLine(writer);
        }
    }

    private static string DocumentTitle(AllowedLicenseDocument document)
        => document.Title.Length == 0 ? "(untitled)" : document.Title;

    /// <summary>Tells apart allowed documents that share a title or have none.</summary>
    private static string TextDocumentPath(AllowedLicenseDocument document, bool allowed)
        => allowed ? $"{document.Path} ({document.ContentSha256.AsSpan(0, 8)}...)" : document.Path;

    private static void WriteMarkdownDocuments(IBufferWriter<byte> writer, LicenseDocumentUse[] uses, ReadOnlySpan<ScanComponent> components, bool allowed)
    {
        WriteUtf8(writer, allowed
            ? "| License | Packages | Declared reference | Claims | Document |"u8
            : "| SHA-256 | Packages | Declared reference | Claims | Document | Example |"u8);
        WriteNewLine(writer);
        WriteUtf8(writer, allowed ? "|---|---:|---|---|---|"u8 : "|---|---:|---|---|---|---|"u8);
        WriteNewLine(writer);
        foreach (var use in uses)
        {
            var document = use.Document;
            WriteUtf8(writer, "| "u8);
            WriteMarkdownValue(writer, allowed ? DocumentTitle(document) : document.ContentSha256);
            WriteUtf8(writer, " | "u8);
            WriteInt32(writer, use.ComponentIndices.Length);
            WriteUtf8(writer, " | "u8);
            WriteMarkdownValue(writer, string.Join(", ", document.DeclaredLicenseReferences));
            WriteUtf8(writer, " | "u8);
            WriteMarkdownValue(writer, string.Join(", ", document.Claims));
            WriteUtf8(writer, " | "u8);
            WriteMarkdownValue(writer, document.Path);
            if (allowed)
            {
                WriteUtf8(writer, " (`"u8);
                WriteUtf8(writer, document.ContentSha256.AsSpan(0, 8));
                WriteUtf8(writer, "...`)"u8);
            }
            else
            {
                WriteUtf8(writer, " | "u8);
                WriteMarkdownValue(writer, document.Example);
            }

            WriteUtf8(writer, " |"u8);
            WriteNewLine(writer);
        }

        foreach (var use in uses)
        {
            WriteNewLine(writer);
            WriteUtf8(writer, "<details>"u8);
            WriteNewLine(writer);
            WriteUtf8(writer, "<summary>"u8);
            WriteMarkdownValue(writer, allowed ? DocumentTitle(use.Document) : use.Document.ContentSha256);
            WriteUtf8(writer, ": packages ("u8);
            WriteInt32(writer, use.ComponentIndices.Length);
            WriteUtf8(writer, ")</summary>"u8);
            WriteNewLine(writer);
            WriteNewLine(writer);
            WriteMarkdownPackages(writer, use.ComponentIndices, components);
            WriteNewLine(writer);
            WriteUtf8(writer, "</details>"u8);
            WriteNewLine(writer);
        }
    }

    private static void WriteMarkdownPackages(IBufferWriter<byte> writer, int[] componentIndices, ReadOnlySpan<ScanComponent> components)
    {
        for (var i = 0; i < componentIndices.Length; i++)
        {
            ref readonly var component = ref components[componentIndices[i]];
            if (i != 0) WriteUtf8(writer, ", "u8);
            WriteMarkdownValue(writer, component.Name);
            if (component.Version.IsEmpty) continue;
            WriteUtf8(writer, " "u8);
            WriteMarkdownValue(writer, component.Version);
        }

        WriteNewLine(writer);
    }

    private static void WriteTextOrigins(IBufferWriter<byte> writer, DependencyResolutionContext[] contexts, List<int> originContexts)
    {
        if (originContexts.Count == 0) return;
        Span<int> widths = stackalloc int[] { 6, 7, 5 };
        for (var i = 0; i < originContexts.Count; i++)
        {
            ref readonly var context = ref contexts[originContexts[i]];
            TextTable.Include(ref widths[0], $"[{i + 1}]");
            TextTable.Include(ref widths[1], GetUsageOriginPrimary(context).Span);
            TextTable.Include(ref widths[2], GetUsageOriginInputPath(context).Span);
        }
        WriteNewLine(writer);
        TextTable.WriteCell(writer, "Origin"u8, widths[0]);
        TextTable.WriteCell(writer, "Project"u8, widths[1]);
        TextTable.WriteCell(writer, "Input"u8, widths[2], last: true);
        WriteNewLine(writer);
        TextTable.WriteSeparator(writer, widths);
        for (var i = 0; i < originContexts.Count; i++)
        {
            ref readonly var context = ref contexts[originContexts[i]];
            TextTable.WriteCell(writer, $"[{i + 1}]", widths[0]);
            TextTable.WriteCell(writer, GetUsageOriginPrimary(context).Span, widths[1]);
            TextTable.WriteCell(writer, GetUsageOriginInputPath(context).Span, widths[2], last: true);
            WriteNewLine(writer);
        }
    }

    /// <summary>Writes the policy result and scan evidence as GitHub-flavored Markdown.</summary>
    public static void WriteMarkdown(
        IBufferWriter<byte> writer,
        in ScanReport report,
        ReadOnlySpan<LicensePolicyViolation> violations,
        int policyComponentCount,
        int acknowledgedCount = -1,
        int developmentAllowedCount = -1,
        int excludedCount = -1,
        int ambiguityAllowedCount = 0,
        string allowLicenses = "",
        string resolvedLicenseIds = "",
        LicenseDocumentReview? documents = null)
    {
        var components = report.Components;
        var summary = ScanSummary.Create(components);
        var inventoryComponents = ComponentInventoryProjection.Create(report.Inventory.Components, components);
        var allOrigins = UsageOriginProjection.Create(report.Inventory, [], inventoryComponents, allComponentCount: components.Length);
        var originIndex = MarkdownOriginIndex.Create(allOrigins, report.Inventory.Contexts);

        WriteUtf8(writer, "# License Review (ol)"u8);
        WriteNewLine(writer);
        WriteNewLine(writer);
        WriteMarkdownResultBanner(writer, report.DeclaresNoComponents, violations, policyComponentCount);
        WriteNewLine(writer);
        WriteUtf8(writer, "| Item | Value |"u8);
        WriteNewLine(writer);
        WriteUtf8(writer, "|---|---|"u8);
        WriteNewLine(writer);
        WriteMarkdownTextRow(writer, "Result"u8, GetMarkdownResult(report.DeclaresNoComponents, violations));
        WriteMarkdownTextRow(writer, "Allow-list"u8, allowLicenses);
        WriteMarkdownTextRow(writer, "Resolved license IDs"u8, resolvedLicenseIds);
        WriteMarkdownCountTextRow(writer, "Evaluated components"u8, policyComponentCount);
        WriteMarkdownCountTextRow(writer, "Violations"u8, violations.Length);
        WriteMarkdownOptionalTextRow(writer, "Acknowledged by baseline"u8, acknowledgedCount);
        WriteMarkdownOptionalTextRow(writer, "Allowed by development policy"u8, developmentAllowedCount);
        WriteMarkdownOptionalTextRow(writer, "Excluded from evaluation"u8, excludedCount);
        if (ambiguityAllowedCount > 0)
        {
            WriteMarkdownCountTextRow(writer, "Allowed on every ambiguous reading"u8, ambiguityAllowedCount);
        }
        if (documents is { AllowedComponentCount: > 0 })
        {
            WriteMarkdownCountTextRow(writer, "Allowed by license document"u8, documents.AllowedComponentCount);
        }

        if (report.DeclaresNoComponents)
        {
            WriteMarkdownTextRow(writer, "Note"u8, "report declares no resolved dependencies"u8);
        }
        else if (!violations.IsEmpty && IsIncomplete(violations))
        {
            WriteMarkdownTextRow(writer, "Note"u8, "collection failures make the result inconclusive"u8);
        }

        WriteNewLine(writer);
        WriteUtf8(writer, "## Violations"u8);
        WriteNewLine(writer);
        WriteNewLine(writer);
        if (violations.IsEmpty)
        {
            WriteUtf8(writer, "No policy violations."u8);
            WriteNewLine(writer);
        }
        else
        {
            using var rootPaths = DependencyPathResolver.BuildRootPaths(report.Inventory);
            var packageSources = ProjectPackageSources(report.Inventory, violations, inventoryComponents);
            WriteMarkdownViolationGroups(writer, violations, components, packageSources);
            WriteNewLine(writer);
            WriteUtf8(writer, "<details open>"u8);
            WriteNewLine(writer);
            WriteUtf8(writer, "<summary>Violation details ("u8);
            WriteInt32(writer, violations.Length);
            WriteUtf8(writer, ")</summary>"u8);
            WriteNewLine(writer);
            WriteNewLine(writer);
            WriteUtf8(writer, "| Package | Version | Ecosystem | Package source | Purl | License/Status | Reason | Mechanism | Reference | Origin(s) | Path |"u8);
            WriteNewLine(writer);
            WriteUtf8(writer, "|---|---|---|---|---|---|---|---|---|---|---|"u8);
            WriteNewLine(writer);

            var usageOrigins = UsageOriginProjection.Create(report.Inventory, violations, inventoryComponents);
            for (var i = 0; i < violations.Length; i++)
            {
                var violation = violations[i];
                ref readonly var component = ref components[violation.ComponentIndex];
                var path = DependencyPath(report.Inventory, rootPaths, inventoryComponents.Get(violation.ComponentIndex));
                var row = ProjectViolation(component, violation.Kind, path);
                WriteUtf8(writer, "| "u8);
                WriteMarkdownValue(writer, component.Name);
                WriteUtf8(writer, " | "u8);
                WriteMarkdownValue(writer, component.Version);
                WriteUtf8(writer, " | "u8);
                WriteMarkdownValue(writer, component.Ecosystem);
                WriteUtf8(writer, " | "u8);
                WriteUtf8(writer, GetPackageSourceUtf8(packageSources[i]));
                WriteUtf8(writer, " | "u8);
                WriteMarkdownValue(writer, component.Purl);
                WriteUtf8(writer, " | "u8);
                WriteMarkdownValue(writer, MarkdownLicenseOrStatus(component, violation.Kind));
                WriteUtf8(writer, " | "u8);
                WriteMarkdownValue(writer, Reason(violation.Kind));
                WriteUtf8(writer, " | "u8);
                WriteMarkdownValue(writer, MechanismUtf8(row));
                WriteUtf8(writer, " | "u8);
                WriteMarkdownValue(writer, row.Reference);
                WriteUtf8(writer, " | "u8);
                WriteMarkdownOrigins(writer, usageOrigins.GetOrigins(i), originIndex);
                WriteUtf8(writer, " | "u8);
                WriteMarkdownValue(writer, row.Path);
                WriteUtf8(writer, " |"u8);
                WriteNewLine(writer);
            }

            WriteNewLine(writer);
            WriteUtf8(writer, "</details>"u8);
            WriteNewLine(writer);
            WriteMarkdownUsageOrigins(writer, usageOrigins, components, report.Inventory.Contexts, originIndex);
        }

        if (documents is { NotAllowed.Length: > 0 })
        {
            WriteNewLine(writer);
            WriteUtf8(writer, "## License documents not allowed"u8);
            WriteNewLine(writer);
            WriteNewLine(writer);
            WriteUtf8(writer, "Review the text, then pass its SHA-256 to `--allow-license-documents`."u8);
            WriteNewLine(writer);
            WriteNewLine(writer);
            WriteMarkdownDocuments(writer, documents.NotAllowed, components, allowed: false);
        }

        if (documents is { UnreadComponents.Length: > 0 })
        {
            WriteNewLine(writer);
            WriteUtf8(writer, "## Unread license documents"u8);
            WriteNewLine(writer);
            WriteNewLine(writer);
            WriteUtf8(writer, "These packages have a license document that could not be read, which no SHA-256 can allow: "u8);
            WriteMarkdownPackages(writer, documents.UnreadComponents, components);
        }

        if (documents is { AllowedComponentCount: > 0 })
        {
            WriteNewLine(writer);
            WriteUtf8(writer, "## Allowed license documents"u8);
            WriteNewLine(writer);
            WriteNewLine(writer);
            WriteMarkdownDocuments(writer, documents.Allowed, components, allowed: true);
        }

        WriteNewLine(writer);
        WriteUtf8(writer, "## Resolved license usage"u8);
        WriteNewLine(writer);
        WriteNewLine(writer);
        WriteMarkdownLicenseCounts(writer, components);

        WriteNewLine(writer);
        WriteMarkdownCoverage(writer, summary, components);

        WriteNewLine(writer);
        WriteMarkdownAllComponents(writer, components, allOrigins, originIndex);
        WriteMarkdownOriginIndex(writer, originIndex, report.Inventory.Contexts);

        WriteNewLine(writer);
        WriteMarkdownScanDiagnostics(writer, report);
    }

    /// <summary>
    /// States the <c>--dependency</c> filter the producing scan applied, when it applied one.
    /// </summary>
    /// <remarks>
    /// A filtered report is a narrower population than the scan resolved, and <c>check</c> evaluates whatever the
    /// report holds. Saying nothing would leave a partial evaluation reading exactly like a complete one, which is
    /// the failure the report's own <c>metadata.view</c> exists to prevent. The excluded relationships no input
    /// determined are counted separately because policy keeps those fail-closed, so dropping them is the part of the
    /// exclusion that changes what a gate can prove.
    /// </remarks>
    private static void WriteDependencyFilter(IBufferWriter<byte> writer, in ScanReportViewScope view)
    {
        if (!view.IsFiltered) return;

        WriteUtf8(writer, "Dependency filter: "u8);
        WriteUtf8(writer, view.DependencyFilter);
        WriteUtf8(writer, "; "u8);
        WriteInt32(writer, view.ExcludedCount);
        WriteUtf8(writer, view.ExcludedCount == 1 ? " component excluded by the producing scan"u8 : " components excluded by the producing scan"u8);
        if (view.ExcludedUnknownCount > 0)
        {
            WriteUtf8(writer, ", "u8);
            WriteInt32(writer, view.ExcludedUnknownCount);
            WriteUtf8(writer, " with an unknown relationship"u8);
        }

        WriteUtf8(writer, "."u8);
        WriteNewLine(writer);
    }

    private static void WriteExcludedInputPaths(IBufferWriter<byte> writer, string[]? excludedInputPaths)
    {
        if (excludedInputPaths is not { Length: > 0 }) return;

        WriteUtf8(writer, "Excluded input paths: "u8);
        for (var i = 0; i < excludedInputPaths.Length; i++)
        {
            if (i != 0) WriteUtf8(writer, ", "u8);
            WriteUtf8(writer, excludedInputPaths[i]);
        }
        WriteUtf8(writer, "."u8);
        WriteNewLine(writer);
    }

    /// <summary>One violation row's derived text, kept between the width pass and the write pass.</summary>
    private readonly record struct ViolationRow(bool Tallied, bool NamedMechanism, UnresolvedMechanismKind MechanismKind, string Reference, string Path);

    private enum PackageSourceDisplayKind : byte
    {
        Unknown,
        Registry,
        PrivateRegistry,
        Git,
        LocalPath,
        DirectUrl,
        External,
        Mixed,
    }

    private static PackageSourceDisplayKind[] ProjectPackageSources(
        in DependencyInventory inventory,
        ReadOnlySpan<LicensePolicyViolation> violations,
        in ComponentInventoryProjection inventoryComponents)
    {
        var inventorySources = new PackageSourceDisplayKind[inventory.Components.Length];
        var occurrences = inventory.Occurrences;
        for (var i = 0; i < occurrences.Length; i++)
        {
            var occurrence = occurrences[i];
            if ((uint)occurrence.ComponentIndex >= (uint)inventorySources.Length) continue;
            if (occurrence.PackageSource == PackageSourceKind.Unknown) continue;
            var source = GetPackageSourceDisplayKind(occurrence.PackageSource);
            ref var current = ref inventorySources[occurrence.ComponentIndex];
            current = current == PackageSourceDisplayKind.Unknown || current == source
                ? source
                : PackageSourceDisplayKind.Mixed;
        }

        var result = new PackageSourceDisplayKind[violations.Length];
        for (var i = 0; i < violations.Length; i++)
        {
            var reportComponentIndex = violations[i].ComponentIndex;
            var inventoryComponentIndex = inventoryComponents.Get(reportComponentIndex);
            if ((uint)inventoryComponentIndex < (uint)inventorySources.Length)
            {
                result[i] = inventorySources[inventoryComponentIndex];
            }
        }

        return result;
    }

    private static PackageSourceDisplayKind GetPackageSourceDisplayKind(PackageSourceKind source) => source switch
    {
        PackageSourceKind.Registry => PackageSourceDisplayKind.Registry,
        PackageSourceKind.PrivateRegistry => PackageSourceDisplayKind.PrivateRegistry,
        PackageSourceKind.Git => PackageSourceDisplayKind.Git,
        PackageSourceKind.LocalPath => PackageSourceDisplayKind.LocalPath,
        PackageSourceKind.DirectUrl => PackageSourceDisplayKind.DirectUrl,
        PackageSourceKind.External => PackageSourceDisplayKind.External,
        _ => PackageSourceDisplayKind.Unknown,
    };

    private static ReadOnlySpan<byte> GetPackageSourceUtf8(PackageSourceDisplayKind source)
        => source switch
        {
            PackageSourceDisplayKind.Registry => "registry"u8,
            PackageSourceDisplayKind.PrivateRegistry => "private registry"u8,
            PackageSourceDisplayKind.Git => "git"u8,
            PackageSourceDisplayKind.LocalPath => "local path"u8,
            PackageSourceDisplayKind.DirectUrl => "direct URL"u8,
            PackageSourceDisplayKind.External => "external"u8,
            PackageSourceDisplayKind.Mixed => "mixed"u8,
            _ => "unknown"u8,
        };

    private static string DependencyPath(
        in DependencyInventory inventory,
        scoped in DependencyRootPaths rootPaths,
        int inventoryComponentIndex)
    {
        if (inventoryComponentIndex < 0) return string.Empty;
        var path = rootPaths.GetPath(inventoryComponentIndex);
        return path.Length > 1 ? DependencyPathText.Format(inventory, path) : string.Empty;
    }

    private readonly record struct ViolationSummaryRow(
        LicensePolicyViolationKind Kind,
        bool NamedMechanism,
        UnresolvedMechanismKind MechanismKind,
        PackageSourceDisplayKind PackageSource,
        int ComponentIndex);

    private sealed class ViolationSummaryRowComparer(ScanComponent[] components) : IComparer<ViolationSummaryRow>
    {
        public int Compare(ViolationSummaryRow left, ViolationSummaryRow right)
        {
            var byKind = left.Kind.CompareTo(right.Kind);
            if (byKind != 0) return byKind;

            var byNamedMechanism = left.NamedMechanism.CompareTo(right.NamedMechanism);
            if (byNamedMechanism != 0) return byNamedMechanism;

            if (left.NamedMechanism)
            {
                var byMechanism = UnresolvedMechanism.GetNameUtf8(left.MechanismKind)
                    .SequenceCompareTo(UnresolvedMechanism.GetNameUtf8(right.MechanismKind));
                if (byMechanism != 0) return byMechanism;
            }

            ref readonly var leftComponent = ref components[left.ComponentIndex];
            ref readonly var rightComponent = ref components[right.ComponentIndex];
            var byEcosystem = StringComparer.Ordinal.Compare(leftComponent.Ecosystem, rightComponent.Ecosystem);
            if (byEcosystem != 0) return byEcosystem;

            var byPackageSource = left.PackageSource.CompareTo(right.PackageSource);
            if (byPackageSource != 0) return byPackageSource;

            var byName = Utf8Slice.CompareOrdinal(leftComponent.Name, rightComponent.Name);
            if (byName != 0) return byName;
            var byVersion = Utf8Slice.CompareOrdinal(leftComponent.Version, rightComponent.Version);
            if (byVersion != 0) return byVersion;
            var byPurl = Utf8Slice.CompareOrdinal(leftComponent.Purl, rightComponent.Purl);
            return byPurl != 0 ? byPurl : left.ComponentIndex.CompareTo(right.ComponentIndex);
        }
    }

    /// <summary>Associates one violated report component with one inventory resolution context.</summary>
    private readonly record struct ComponentOrigin(int ViolationIndex, int ComponentIndex, int ContextIndex);

    /// <summary>Identifies a report row using the fields persisted in both the result and inventory projections.</summary>
    private readonly record struct ComponentProjectionKey(
        Utf8Slice Name,
        Utf8Slice Version,
        Utf8Slice Purl,
        Utf8Slice SourceId,
        string Ecosystem,
        DependencyType DependencyType)
    {
        public ComponentProjectionKey(in ScanComponent component)
            : this(
                component.Name,
                component.Version,
                component.Purl,
                component.SourceId,
                component.Ecosystem,
                component.DependencyType)
        {
        }
    }

    private readonly record struct ComponentIndexChain(int Head, int Tail);

    /// <summary>Maps sorted report rows one-to-one onto the inventory rows they were copied from.</summary>
    private readonly record struct ComponentInventoryProjection(int[] ByReportComponent)
    {
        public static ComponentInventoryProjection Create(
            ReadOnlySpan<ScanComponent> inventoryComponents,
            ReadOnlySpan<ScanComponent> reportComponents)
        {
            if (inventoryComponents.IsEmpty || reportComponents.IsEmpty)
            {
                return new ComponentInventoryProjection([]);
            }

            var next = new int[inventoryComponents.Length];
            next.AsSpan().Fill(-1);
            var chains = new Dictionary<ComponentProjectionKey, ComponentIndexChain>(inventoryComponents.Length);
            for (var i = 0; i < inventoryComponents.Length; i++)
            {
                var key = new ComponentProjectionKey(inventoryComponents[i]);
                if (chains.TryGetValue(key, out var chain))
                {
                    next[chain.Tail] = i;
                    chains[key] = chain with { Tail = i };
                }
                else
                {
                    chains.Add(key, new ComponentIndexChain(i, i));
                }
            }

            var result = new int[reportComponents.Length];
            result.AsSpan().Fill(-1);
            for (var i = 0; i < reportComponents.Length; i++)
            {
                var key = new ComponentProjectionKey(reportComponents[i]);
                if (!chains.TryGetValue(key, out var chain)) continue;

                result[i] = chain.Head;
                var following = next[chain.Head];
                if (following < 0)
                {
                    chains.Remove(key);
                }
                else
                {
                    chains[key] = chain with { Head = following };
                }
            }

            return new ComponentInventoryProjection(result);
        }

        public int Get(int reportComponentIndex)
            => (uint)reportComponentIndex < (uint)ByReportComponent.Length
                ? ByReportComponent[reportComponentIndex]
                : -1;
    }

    /// <summary>Projects distinct usage origins once for both the violation rows and the origin summary.</summary>
    private readonly record struct UsageOriginProjection(
        ComponentOrigin[] ByViolation,
        ComponentOrigin[] ByOrigin,
        OriginRange[] Ranges)
    {
        public static UsageOriginProjection Create(
            in DependencyInventory inventory,
            ReadOnlySpan<LicensePolicyViolation> violations,
            in ComponentInventoryProjection inventoryComponents,
            int? allComponentCount = null)
        {
            // All-components rows use their report index directly; violation rows use the policy selection.
            var rowCount = allComponentCount ?? violations.Length;
            var contexts = inventory.Contexts;
            var occurrences = inventory.Occurrences;
            if (contexts.Length == 0 || occurrences.Length == 0)
            {
                return new UsageOriginProjection([], [], []);
            }

            var violationByComponent = new int[inventory.Components.Length];
            violationByComponent.AsSpan().Fill(-1);
            for (var violationIndex = 0; violationIndex < rowCount; violationIndex++)
            {
                var reportComponentIndex = allComponentCount.HasValue ? violationIndex : violations[violationIndex].ComponentIndex;
                var inventoryComponentIndex = inventoryComponents.Get(reportComponentIndex);

                if ((uint)inventoryComponentIndex < (uint)violationByComponent.Length)
                {
                    violationByComponent[inventoryComponentIndex] = violationIndex;
                }
            }

            // Sized for every occurrence, but only the violating and distinct pairs survive: rent the scratch
            // buffer so its unused tail is not retained for the length of the Markdown write.
            var pairs = ArrayPool<ComponentOrigin>.Shared.Rent(occurrences.Length);
            try
            {
                var pairCount = 0;
                for (var occurrenceIndex = 0; occurrenceIndex < occurrences.Length; occurrenceIndex++)
                {
                    var occurrence = occurrences[occurrenceIndex];
                    if ((uint)occurrence.ComponentIndex >= (uint)violationByComponent.Length
                        || (uint)occurrence.ContextIndex >= (uint)contexts.Length)
                    {
                        continue;
                    }

                    var violationIndex = violationByComponent[occurrence.ComponentIndex];
                    if (violationIndex < 0 || GetUsageOriginPrimary(contexts[occurrence.ContextIndex]).IsEmpty) continue;
                    pairs[pairCount++] = new ComponentOrigin(
                        violationIndex,
                        allComponentCount.HasValue ? violationIndex : violations[violationIndex].ComponentIndex,
                        occurrence.ContextIndex);
                }

                if (pairCount == 0)
                {
                    return new UsageOriginProjection([], [], []);
                }

                var comparer = new ComponentOriginComparer(contexts, originFirst: false);
                Array.Sort(pairs, 0, pairCount, comparer);
                var distinctCount = 0;
                for (var i = 0; i < pairCount; i++)
                {
                    if (distinctCount != 0
                        && pairs[distinctCount - 1].ViolationIndex == pairs[i].ViolationIndex
                        && UsageOriginEquals(contexts[pairs[distinctCount - 1].ContextIndex], contexts[pairs[i].ContextIndex]))
                    {
                        continue;
                    }

                    pairs[distinctCount++] = pairs[i];
                }

                var ranges = new OriginRange[rowCount];
                for (var start = 0; start < distinctCount;)
                {
                    var end = start + 1;
                    while (end < distinctCount && pairs[end].ViolationIndex == pairs[start].ViolationIndex) end++;
                    ranges[pairs[start].ViolationIndex] = new OriginRange(start, end - start);
                    start = end;
                }

                var byViolation = pairs.AsSpan(0, distinctCount).ToArray();
                var byOrigin = byViolation.AsSpan().ToArray();
                Array.Sort(byOrigin, new ComponentOriginComparer(contexts, originFirst: true));
                return new UsageOriginProjection(byViolation, byOrigin, ranges);
            }
            finally
            {
                ArrayPool<ComponentOrigin>.Shared.Return(pairs);
            }
        }

        public ReadOnlySpan<ComponentOrigin> GetOrigins(int violationIndex)
        {
            if ((uint)violationIndex >= (uint)Ranges.Length) return [];
            var range = Ranges[violationIndex];
            return ByViolation.AsSpan(range.Start, range.Length);
        }
    }

    private readonly record struct OriginRange(int Start, int Length);

    private sealed class ComponentOriginComparer(DependencyResolutionContext[] contexts, bool originFirst) : IComparer<ComponentOrigin>
    {
        public int Compare(ComponentOrigin left, ComponentOrigin right)
        {
            var byOrigin = CompareUsageOrigin(contexts[left.ContextIndex], contexts[right.ContextIndex]);
            var byViolation = left.ViolationIndex.CompareTo(right.ViolationIndex);
            return originFirst
                ? byOrigin != 0 ? byOrigin : byViolation
                : byViolation != 0 ? byViolation : byOrigin;
        }
    }

    private static Utf8Slice GetUsageOriginPrimary(in DependencyResolutionContext context)
        => context.ProjectIdentity.IsEmpty ? context.InputPath : context.ProjectIdentity;

    private static Utf8Slice GetUsageOriginInputPath(in DependencyResolutionContext context)
        => context.ProjectIdentity.IsEmpty
            || context.InputPath.IsEmpty
            || context.ProjectIdentity.Equals(context.InputPath)
                ? default
                : context.InputPath;

    private static int CompareUsageOrigin(in DependencyResolutionContext left, in DependencyResolutionContext right)
    {
        var byPrimary = Utf8Slice.CompareOrdinal(GetUsageOriginPrimary(left), GetUsageOriginPrimary(right));
        return byPrimary != 0
            ? byPrimary
            : Utf8Slice.CompareOrdinal(GetUsageOriginInputPath(left), GetUsageOriginInputPath(right));
    }

    private static bool UsageOriginEquals(in DependencyResolutionContext left, in DependencyResolutionContext right)
        => GetUsageOriginPrimary(left).Equals(GetUsageOriginPrimary(right))
            && GetUsageOriginInputPath(left).Equals(GetUsageOriginInputPath(right));

    private readonly record struct MarkdownOriginIndex(int[] Numbers, int[] Contexts)
    {
        public static MarkdownOriginIndex Create(in UsageOriginProjection origins, DependencyResolutionContext[] contexts)
        {
            var numbers = new int[contexts.Length];
            var distinct = new List<int>();
            foreach (var origin in origins.ByOrigin)
            {
                if (distinct.Count == 0 || !UsageOriginEquals(contexts[distinct[^1]], contexts[origin.ContextIndex]))
                    distinct.Add(origin.ContextIndex);
                numbers[origin.ContextIndex] = distinct.Count;
            }
            return new MarkdownOriginIndex(numbers, distinct.ToArray());
        }
    }

    private static void WriteOriginReference(IBufferWriter<byte> writer, int first, int last)
    {
        WriteUtf8(writer, "["u8);
        WriteInt32(writer, first);
        if (last != first)
        {
            WriteUtf8(writer, "–"u8);
            WriteInt32(writer, last);
        }
        WriteUtf8(writer, "]"u8);
    }

    private static void WriteMarkdownOriginIndex(IBufferWriter<byte> writer, in MarkdownOriginIndex index, DependencyResolutionContext[] contexts)
    {
        if (index.Contexts.Length == 0) return;
        WriteNewLine(writer);
        WriteUtf8(writer, "<details>\n<summary>Origin references</summary>\n\n| Origin | Project | Input |\n|---|---|---|\n"u8);
        for (var i = 0; i < index.Contexts.Length; i++)
        {
            ref readonly var context = ref contexts[index.Contexts[i]];
            WriteUtf8(writer, "| "u8);
            WriteOriginReference(writer, i + 1, i + 1);
            WriteUtf8(writer, " | "u8);
            WriteMarkdownValue(writer, GetUsageOriginPrimary(context));
            WriteUtf8(writer, " | "u8);
            WriteMarkdownValue(writer, GetUsageOriginInputPath(context));
            WriteUtf8(writer, " |"u8);
            WriteNewLine(writer);
        }
        WriteNewLine(writer);
        WriteUtf8(writer, "</details>"u8);
        WriteNewLine(writer);
    }

    private static void WriteMarkdownOrigins(
        IBufferWriter<byte> writer,
        ReadOnlySpan<ComponentOrigin> origins,
        in MarkdownOriginIndex index)
    {
        if (origins.IsEmpty)
        {
            WriteUtf8(writer, "-"u8);
            return;
        }

        for (var i = 0; i < origins.Length;)
        {
            if (i != 0) WriteUtf8(writer, ", "u8);
            var first = index.Numbers[origins[i].ContextIndex];
            var last = first;
            i++;
            while (i < origins.Length && index.Numbers[origins[i].ContextIndex] == last + 1)
                last = index.Numbers[origins[i++].ContextIndex];
            WriteOriginReference(writer, first, last);
        }
    }

    private static void WriteMarkdownUsageOrigins(
        IBufferWriter<byte> writer,
        in UsageOriginProjection projection,
        ReadOnlySpan<ScanComponent> components,
        DependencyResolutionContext[] contexts,
        in MarkdownOriginIndex index)
    {
        WriteNewLine(writer);
        WriteUtf8(writer, "## Usage origins"u8);
        WriteNewLine(writer);
        WriteNewLine(writer);
        var origins = projection.ByOrigin;
        if (origins.Length == 0)
        {
            WriteUtf8(writer, "No usage origins are recorded for these violations."u8);
            WriteNewLine(writer);
            return;
        }

        WriteUtf8(writer, "| Origin | Ecosystem | Violating packages |"u8);
        WriteNewLine(writer);
        WriteUtf8(writer, "|---|---|---|"u8);
        WriteNewLine(writer);
        var ecosystems = new HashSet<string>(StringComparer.Ordinal);
        for (var start = 0; start < origins.Length;)
        {
            ref readonly var origin = ref contexts[origins[start].ContextIndex];
            var end = start + 1;
            while (end < origins.Length && UsageOriginEquals(origin, contexts[origins[end].ContextIndex])) end++;

            WriteUtf8(writer, "| "u8);
            var number = index.Numbers[origins[start].ContextIndex];
            WriteOriginReference(writer, number, number);
            WriteUtf8(writer, " | "u8);
            WriteMarkdownOriginEcosystems(writer, origins[start..end], components, ecosystems);
            WriteUtf8(writer, " | "u8);
            for (var i = start; i < end; i++)
            {
                if (i != start) WriteUtf8(writer, ", "u8);
                ref readonly var component = ref components[origins[i].ComponentIndex];
                WriteMarkdownValue(writer, component.Name);
                if (!component.Version.IsEmpty)
                {
                    WriteUtf8(writer, " "u8);
                    WriteMarkdownValue(writer, component.Version);
                }
            }
            WriteUtf8(writer, " |"u8);
            WriteNewLine(writer);
            start = end;
        }
    }

    private static void WriteMarkdownOriginEcosystems(
        IBufferWriter<byte> writer,
        ReadOnlySpan<ComponentOrigin> origins,
        ReadOnlySpan<ScanComponent> components,
        HashSet<string> ecosystems)
    {
        ecosystems.Clear();
        var written = 0;
        for (var i = 0; i < origins.Length; i++)
        {
            var ecosystem = components[origins[i].ComponentIndex].Ecosystem;
            if (!ecosystems.Add(ecosystem)) continue;
            if (written++ != 0) WriteUtf8(writer, ", "u8);
            WriteMarkdownValue(writer, ecosystem);
        }
    }

    private static void WriteMarkdownViolationGroups(
        IBufferWriter<byte> writer,
        ReadOnlySpan<LicensePolicyViolation> violations,
        ScanComponent[] components,
        ReadOnlySpan<PackageSourceDisplayKind> packageSources)
    {
        WriteUtf8(writer, "| Reason | Mechanism | Ecosystem | Package source | Violations | Packages |"u8);
        WriteNewLine(writer);
        WriteUtf8(writer, "|---|---|---|---|---:|---|"u8);
        WriteNewLine(writer);

        var rows = ArrayPool<ViolationSummaryRow>.Shared.Rent(violations.Length);
        try
        {
            for (var i = 0; i < violations.Length; i++)
            {
                var violation = violations[i];
                ProjectMechanism(components[violation.ComponentIndex], violation.Kind, out var namedMechanism, out var mechanismKind);
                rows[i] = new ViolationSummaryRow(violation.Kind, namedMechanism, mechanismKind, packageSources[i], violation.ComponentIndex);
            }

            Array.Sort(rows, 0, violations.Length, new ViolationSummaryRowComparer(components));
            for (var start = 0; start < violations.Length;)
            {
                var end = start + 1;
                while (end < violations.Length && ViolationGroupEquals(rows[start], rows[end], components)) end++;

                ref readonly var first = ref rows[start];
                ref readonly var component = ref components[first.ComponentIndex];
                WriteUtf8(writer, "| "u8);
                WriteMarkdownValue(writer, Reason(first.Kind));
                WriteUtf8(writer, " | "u8);
                WriteMarkdownValue(writer, MechanismUtf8(first.NamedMechanism, first.MechanismKind));
                WriteUtf8(writer, " | "u8);
                WriteMarkdownValue(writer, component.Ecosystem);
                WriteUtf8(writer, " | "u8);
                WriteUtf8(writer, GetPackageSourceUtf8(first.PackageSource));
                WriteUtf8(writer, " | "u8);
                WriteInt32(writer, end - start);
                WriteUtf8(writer, " | "u8);
                WriteMarkdownViolationPackages(writer, rows.AsSpan(start, end - start), components);
                WriteUtf8(writer, " |"u8);
                WriteNewLine(writer);
                start = end;
            }
        }
        finally
        {
            ArrayPool<ViolationSummaryRow>.Shared.Return(rows);
        }
    }

    private static bool ViolationGroupEquals(
        in ViolationSummaryRow left,
        in ViolationSummaryRow right,
        ScanComponent[] components)
        => left.Kind == right.Kind
            && left.NamedMechanism == right.NamedMechanism
            && (!left.NamedMechanism || left.MechanismKind == right.MechanismKind)
            && left.PackageSource == right.PackageSource
            && StringComparer.Ordinal.Equals(
                components[left.ComponentIndex].Ecosystem,
                components[right.ComponentIndex].Ecosystem);

    private static void WriteMarkdownViolationPackages(
        IBufferWriter<byte> writer,
        ReadOnlySpan<ViolationSummaryRow> rows,
        ScanComponent[] components)
    {
        for (var start = 0; start < rows.Length;)
        {
            ref readonly var component = ref components[rows[start].ComponentIndex];
            var end = start + 1;
            while (end < rows.Length)
            {
                ref readonly var next = ref components[rows[end].ComponentIndex];
                if (!component.Name.Equals(next.Name) || !component.Version.Equals(next.Version)) break;
                end++;
            }

            if (start != 0) WriteUtf8(writer, ", "u8);
            WriteMarkdownValue(writer, component.Name);
            if (!component.Version.IsEmpty)
            {
                WriteUtf8(writer, " "u8);
                WriteMarkdownValue(writer, component.Version);
            }
            if (end - start > 1)
            {
                WriteUtf8(writer, " ×"u8);
                WriteInt32(writer, end - start);
            }

            start = end;
        }
    }

    /// <summary>Projects the Mechanism and Reference columns and the mechanism tally key.</summary>
    /// <remarks>
    /// A resolved license the allow-list rejects has no collection mechanism to name, so it is left out of
    /// the tally rather than counted as an unexplained one: the allow-list already explains it, and mixing
    /// the two populations would make the tally report the larger one.
    /// </remarks>
    private static ViolationRow ProjectViolation(in ScanComponent component, LicensePolicyViolationKind kind, string path)
    {
        ProjectMechanism(component, kind, out var namedMechanism, out var mechanismKind);
        if (kind == LicensePolicyViolationKind.NotAllowed)
        {
            return new ViolationRow(Tallied: false, NamedMechanism: false, default, "-", path);
        }

        if (!namedMechanism)
        {
            return new ViolationRow(Tallied: true, NamedMechanism: false, UnresolvedMechanismKind.None, "-", path);
        }

        var reference = UnresolvedMechanism.GetReference(component, mechanismKind);
        return new ViolationRow(Tallied: true, NamedMechanism: true, mechanismKind, reference.Length == 0 ? "-" : reference, path);
    }

    private static void ProjectMechanism(
        in ScanComponent component,
        LicensePolicyViolationKind kind,
        out bool namedMechanism,
        out UnresolvedMechanismKind mechanismKind)
    {
        mechanismKind = UnresolvedMechanismKind.None;
        namedMechanism = kind != LicensePolicyViolationKind.NotAllowed
            && UnresolvedMechanism.TryGetReason(component, out mechanismKind);
    }

    private static ReadOnlySpan<byte> MechanismUtf8(in ViolationRow row)
        => MechanismUtf8(row.NamedMechanism, row.MechanismKind);

    private static ReadOnlySpan<byte> MechanismUtf8(bool namedMechanism, UnresolvedMechanismKind mechanismKind)
        => namedMechanism ? UnresolvedMechanism.GetNameUtf8(mechanismKind) : "-"u8;

    /// <summary>
    /// Counts how many violations each unresolved mechanism explains.
    /// </summary>
    /// <remarks>
    /// A hundred rows reading "license is unresolved" look like a hundred problems. They are usually a
    /// handful of populations, and which population a component belongs to decides what a reviewer does
    /// about all of them at once. Ordered by count so the largest is read first, ties broken by name so
    /// two runs over the same report print the same block.
    /// </remarks>
    private sealed class MechanismTally
    {
        private readonly Dictionary<UnresolvedMechanismKind, int> counts = [];

        public void Add(UnresolvedMechanismKind mechanism)
            => counts[mechanism] = counts.TryGetValue(mechanism, out var count) ? count + 1 : 1;

        public void Write(IBufferWriter<byte> writer)
        {
            if (counts.Count == 0)
            {
                return;
            }

            var ordered = new KeyValuePair<UnresolvedMechanismKind, int>[counts.Count];
            ((ICollection<KeyValuePair<UnresolvedMechanismKind, int>>)counts).CopyTo(ordered, 0);
            Array.Sort(ordered, static (left, right) =>
            {
                var byCount = right.Value.CompareTo(left.Value);
                return byCount != 0
                    ? byCount
                    : UnresolvedMechanism.GetNameUtf8(left.Key).SequenceCompareTo(UnresolvedMechanism.GetNameUtf8(right.Key));
            });

            WriteNewLine(writer);
            WriteUtf8(writer, "Unresolved mechanisms"u8);
            WriteNewLine(writer);
            for (var i = 0; i < ordered.Length; i++)
            {
                WriteUtf8(writer, "  "u8);
                WriteUtf8(writer, UnresolvedMechanism.GetNameUtf8(ordered[i].Key));
                WriteUtf8(writer, ": "u8);
                WriteInt32(writer, ordered[i].Value);
                WriteNewLine(writer);
            }
        }

    }

    private static void WriteMarkdownLicenseCounts(IBufferWriter<byte> writer, ReadOnlySpan<ScanComponent> components)
    {
        var counts = new Dictionary<Utf8Slice, int>();
        for (var i = 0; i < components.Length; i++)
        {
            var component = components[i];
            if (component.Status != LicenseStatus.Matched || component.License.IsEmpty) continue;
            counts[component.License] = counts.TryGetValue(component.License, out var count) ? count + 1 : 1;
        }

        if (counts.Count == 0)
        {
            WriteUtf8(writer, "No resolved license expressions."u8);
            WriteNewLine(writer);
            return;
        }

        var ordered = new KeyValuePair<Utf8Slice, int>[counts.Count];
        ((ICollection<KeyValuePair<Utf8Slice, int>>)counts).CopyTo(ordered, 0);
        Array.Sort(ordered, static (left, right) =>
        {
            var byCount = right.Value.CompareTo(left.Value);
            return byCount != 0 ? byCount : Utf8Slice.CompareOrdinal(left.Key, right.Key);
        });

        WriteUtf8(writer, "| SPDX expression | Components |"u8);
        WriteNewLine(writer);
        WriteUtf8(writer, "|---|---:|"u8);
        WriteNewLine(writer);
        for (var i = 0; i < ordered.Length; i++)
        {
            WriteUtf8(writer, "| "u8);
            WriteMarkdownValue(writer, ordered[i].Key);
            WriteUtf8(writer, " | "u8);
            WriteInt32(writer, ordered[i].Value);
            WriteUtf8(writer, " |"u8);
            WriteNewLine(writer);
        }
    }

    private static void WriteMarkdownResultBanner(
        IBufferWriter<byte> writer,
        bool declaresNoComponents,
        ReadOnlySpan<LicensePolicyViolation> violations,
        int policyComponentCount)
    {
        WriteUtf8(writer, "> "u8);
        if (declaresNoComponents)
        {
            WriteUtf8(writer, "⚠️ **inconclusive** — report declares no resolved dependencies."u8);
        }
        else if (!violations.IsEmpty && IsIncomplete(violations))
        {
            WriteUtf8(writer, "⚠️ **inconclusive** — collection failures make the result inconclusive."u8);
        }
        else if (violations.IsEmpty)
        {
            WriteUtf8(writer, "✅ No license issues found. — "u8);
            WriteInt32(writer, policyComponentCount);
            WriteUtf8(writer, policyComponentCount == 1 ? " component satisfies the allow-list."u8 : " components satisfy the allow-list."u8);
        }
        else
        {
            WriteUtf8(writer, "❌ **failed** — "u8);
            WriteInt32(writer, violations.Length);
            WriteUtf8(writer, violations.Length == 1 ? " violation."u8 : " violations."u8);
        }

        WriteNewLine(writer);
    }

    private static void WriteMarkdownCoverage(IBufferWriter<byte> writer, in ScanSummary summary, ReadOnlySpan<ScanComponent> components)
    {
        WriteUtf8(writer, "## Coverage"u8);
        WriteNewLine(writer);
        WriteNewLine(writer);
        WriteUtf8(writer, "| License status | Components |"u8);
        WriteNewLine(writer);
        WriteUtf8(writer, "|---|---:|"u8);
        WriteNewLine(writer);
        WriteMarkdownCountRow(writer, "Total"u8, components.Length);
        WriteMarkdownCountRow(writer, "Matched"u8, summary.Matched);
        WriteMarkdownCountRow(writer, "Conflict"u8, summary.Conflict);
        WriteMarkdownCountRow(writer, "Unknown"u8, summary.Unknown);
        WriteMarkdownCountRow(writer, "Ambiguous"u8, summary.Ambiguous);
        WriteMarkdownCountRow(writer, "Invalid"u8, summary.Invalid);
        WriteMarkdownCountRow(writer, "Error"u8, summary.Error);
        WriteNewLine(writer);
        WriteUtf8(writer, "| Supplied by | Components |"u8);
        WriteNewLine(writer);
        WriteUtf8(writer, "|---|---:|"u8);
        WriteNewLine(writer);
        WriteMarkdownCountRow(writer, "SBOM only"u8, summary.SbomOnlyCount);
        WriteMarkdownCountRow(writer, "Package manager only"u8, summary.PackageManagerOnlyCount);
        WriteMarkdownCountRow(writer, "Both"u8, summary.BothSuppliedCount);
        WriteNewLine(writer);
        WriteUtf8(writer, "| Finding | Count |"u8);
        WriteNewLine(writer);
        WriteUtf8(writer, "|---|---:|"u8);
        WriteNewLine(writer);
        WriteMarkdownCountRow(writer, "Warnings on unresolved components"u8, summary.UnresolvedWarningCount);
        WriteMarkdownCountRow(writer, "Warnings on resolved components"u8, summary.ResolvedWarningCount);
        WriteMarkdownCountRow(writer, "Deprecated SPDX identifiers"u8, summary.DeprecatedSpdxCount);
        WriteNewLine(writer);
        WriteMarkdownEcosystemRows(writer, components);
    }

    private static void WriteMarkdownEcosystemRows(IBufferWriter<byte> writer, ReadOnlySpan<ScanComponent> components)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < components.Length; i++)
        {
            var ecosystem = components[i].Ecosystem;
            counts[ecosystem] = counts.TryGetValue(ecosystem, out var count) ? count + 1 : 1;
        }

        WriteUtf8(writer, "| Ecosystem | Components |"u8);
        WriteNewLine(writer);
        WriteUtf8(writer, "|---|---:|"u8);
        WriteNewLine(writer);

        if (counts.Count == 0) return;

        var ordered = new KeyValuePair<string, int>[counts.Count];
        ((ICollection<KeyValuePair<string, int>>)counts).CopyTo(ordered, 0);
        Array.Sort(ordered, static (left, right) =>
        {
            var byCount = right.Value.CompareTo(left.Value);
            return byCount != 0 ? byCount : StringComparer.Ordinal.Compare(left.Key, right.Key);
        });

        for (var i = 0; i < ordered.Length; i++)
        {
            WriteUtf8(writer, "| "u8);
            WriteMarkdownValue(writer, ordered[i].Key);
            WriteUtf8(writer, " | "u8);
            WriteInt32(writer, ordered[i].Value);
            WriteUtf8(writer, " |"u8);
            WriteNewLine(writer);
        }
    }

    private static void WriteMarkdownAllComponents(
        IBufferWriter<byte> writer,
        ReadOnlySpan<ScanComponent> components,
        in UsageOriginProjection origins,
        in MarkdownOriginIndex index)
    {
        WriteUtf8(writer, "## All components"u8);
        WriteNewLine(writer);
        WriteNewLine(writer);
        WriteUtf8(writer, "<details>"u8);
        WriteNewLine(writer);
        WriteUtf8(writer, "<summary>Show all components ("u8);
        WriteInt32(writer, components.Length);
        WriteUtf8(writer, ")</summary>"u8);
        WriteNewLine(writer);
        WriteNewLine(writer);
        WriteUtf8(writer, "| Package | Version | Ecosystem | License | Status | Dependency | Supply | Purl | Origin(s) |"u8);
        WriteNewLine(writer);
        WriteUtf8(writer, "|---|---|---|---|---|---|---|---|---|"u8);
        WriteNewLine(writer);
        for (var i = 0; i < components.Length; i++)
        {
            ref readonly var component = ref components[i];
            WriteUtf8(writer, "| "u8);
            WriteMarkdownValue(writer, component.Name);
            WriteUtf8(writer, " | "u8);
            WriteMarkdownValue(writer, component.Version);
            WriteUtf8(writer, " | "u8);
            WriteMarkdownValue(writer, component.Ecosystem);
            WriteUtf8(writer, " | "u8);
            WriteMarkdownValue(writer, Display(component.License));
            WriteUtf8(writer, " | "u8);
            WriteMarkdownValue(writer, component.Status.ToUtf8());
            WriteUtf8(writer, " | "u8);
            WriteMarkdownValue(writer, GetDependencyTypeUtf8(component.DependencyType));
            WriteUtf8(writer, " | "u8);
            WriteMarkdownValue(writer, GetSuppliedByUtf8(component.SuppliedBy));
            WriteUtf8(writer, " | "u8);
            WriteMarkdownValue(writer, component.Purl);
            WriteUtf8(writer, " | "u8);
            WriteMarkdownOrigins(writer, origins.GetOrigins(i), index);
            WriteUtf8(writer, " |"u8);
            WriteNewLine(writer);
        }

        WriteNewLine(writer);
        WriteUtf8(writer, "</details>"u8);
        WriteNewLine(writer);
    }

    private static void WriteMarkdownScanDiagnostics(IBufferWriter<byte> writer, in ScanReport report)
    {
        WriteUtf8(writer, "## Diagnostics"u8);
        WriteNewLine(writer);
        WriteNewLine(writer);
        WriteUtf8(writer, "- source: "u8);
        if (!string.IsNullOrEmpty(report.Tool.Name))
        {
            WriteMarkdownValue(writer, report.Tool.Name);
            if (!string.IsNullOrEmpty(report.Tool.Version))
            {
                WriteUtf8(writer, " "u8);
                WriteMarkdownValue(writer, report.Tool.Version);
            }
        }
        else
        {
            WriteMarkdownValue(writer, report.SourceReference);
        }
        WriteNewLine(writer);
        WriteUtf8(writer, "- SPDX license list: "u8);
        WriteMarkdownValue(writer, report.LicenseListVersion);
        WriteNewLine(writer);
        WriteUtf8(writer, "- input: `"u8);
        WriteMarkdownValue(writer, report.Inventory.Input.Kind.Name);
        WriteUtf8(writer, "/"u8);
        WriteMarkdownValue(writer, report.Inventory.Input.Format.Name);
        WriteUtf8(writer, "`"u8);
        WriteNewLine(writer);

        if (report.ExcludedInputPaths is { Length: > 0 } excludedInputPaths)
        {
            WriteUtf8(writer, "- excluded input paths: "u8);
            for (var i = 0; i < excludedInputPaths.Length; i++)
            {
                if (i != 0) WriteUtf8(writer, ", "u8);
                WriteUtf8(writer, "`"u8);
                WriteMarkdownValue(writer, excludedInputPaths[i]);
                WriteUtf8(writer, "`"u8);
            }

            WriteNewLine(writer);
        }

        if (report.InputDiscovery is { } inputDiscovery)
        {
            WriteUtf8(writer, "- detected input files: "u8);
            WriteInt32(writer, inputDiscovery.DetectedFileCount);
            WriteNewLine(writer);
            if (inputDiscovery.DetectedInputPaths is { Length: > 0 } detectedInputPaths)
            {
                WriteNewLine(writer);
                WriteUtf8(writer, "<details>"u8);
                WriteNewLine(writer);
                WriteUtf8(writer, "<summary>Detected input files</summary>"u8);
                WriteNewLine(writer);
                WriteNewLine(writer);
                foreach (var path in detectedInputPaths.Order(StringComparer.Ordinal))
                {
                    WriteUtf8(writer, "- `"u8);
                    WriteMarkdownValue(writer, path);
                    WriteUtf8(writer, "`"u8);
                    WriteNewLine(writer);
                }
                WriteNewLine(writer);
                WriteUtf8(writer, "</details>"u8);
                WriteNewLine(writer);
                WriteNewLine(writer);
            }
            if (inputDiscovery.IgnoredCandidates is { Length: > 0 })
            {
                WriteUtf8(writer, "- ignored input candidates: "u8);
                for (var i = 0; i < inputDiscovery.IgnoredCandidates.Length; i++)
                {
                    if (i != 0) WriteUtf8(writer, ", "u8);
                    WriteUtf8(writer, "`"u8);
                    WriteMarkdownValue(writer, inputDiscovery.IgnoredCandidates[i]);
                    WriteUtf8(writer, "`"u8);
                }

                WriteNewLine(writer);
            }

            if (inputDiscovery.IncompleteInputSetCount > 0)
            {
                WriteUtf8(writer, "- incomplete input sets: "u8);
                WriteInt32(writer, inputDiscovery.IncompleteInputSetCount);
                WriteNewLine(writer);
            }
        }

        if (report.View.IsFiltered)
        {
            WriteUtf8(writer, "- dependency filter: `"u8);
            WriteMarkdownValue(writer, report.View.DependencyFilter);
            WriteUtf8(writer, "`, "u8);
            WriteInt32(writer, report.View.ExcludedCount);
            WriteUtf8(writer, " excluded, "u8);
            WriteInt32(writer, report.View.ExcludedUnknownCount);
            WriteUtf8(writer, " with unknown relationship"u8);
            WriteNewLine(writer);
        }

        if (report.Warnings is { Length: > 0 } warnings)
        {
            WriteUtf8(writer, "- warnings: "u8);
            for (var i = 0; i < warnings.Length; i++)
            {
                if (i != 0) WriteUtf8(writer, ", "u8);
                WriteUtf8(writer, "`"u8);
                WriteMarkdownValue(writer, warnings[i]);
                WriteUtf8(writer, "`"u8);
            }

            WriteNewLine(writer);
        }
    }

    private static void WriteMarkdownCountRow(IBufferWriter<byte> writer, ReadOnlySpan<byte> label, int count)
    {
        WriteUtf8(writer, "| "u8);
        WriteUtf8(writer, label);
        WriteUtf8(writer, " | "u8);
        WriteInt32(writer, count);
        WriteUtf8(writer, " |"u8);
        WriteNewLine(writer);
    }

    private static void WriteMarkdownTextRow(IBufferWriter<byte> writer, ReadOnlySpan<byte> label, ReadOnlySpan<byte> value)
    {
        WriteUtf8(writer, "| "u8);
        WriteUtf8(writer, label);
        WriteUtf8(writer, " | "u8);
        WriteMarkdownValue(writer, value);
        WriteUtf8(writer, " |"u8);
        WriteNewLine(writer);
    }

    private static void WriteMarkdownTextRow(IBufferWriter<byte> writer, ReadOnlySpan<byte> label, string value)
    {
        WriteUtf8(writer, "| "u8);
        WriteUtf8(writer, label);
        WriteUtf8(writer, " | "u8);
        WriteMarkdownValue(writer, value);
        WriteUtf8(writer, " |"u8);
        WriteNewLine(writer);
    }

    private static void WriteMarkdownCountTextRow(IBufferWriter<byte> writer, ReadOnlySpan<byte> label, int count)
    {
        WriteUtf8(writer, "| "u8);
        WriteUtf8(writer, label);
        WriteUtf8(writer, " | "u8);
        WriteInt32(writer, count);
        WriteUtf8(writer, " |"u8);
        WriteNewLine(writer);
    }

    private static void WriteMarkdownOptionalTextRow(IBufferWriter<byte> writer, ReadOnlySpan<byte> label, int count)
    {
        if (count < 0) return;
        WriteMarkdownCountTextRow(writer, label, count);
    }

    private static ReadOnlySpan<byte> GetMarkdownResult(bool declaresNoComponents, ReadOnlySpan<LicensePolicyViolation> violations)
        => declaresNoComponents || !violations.IsEmpty && IsIncomplete(violations)
            ? "inconclusive"u8
            : violations.IsEmpty ? "passed"u8 : "failed"u8;

    /// <summary>Writes one optional component counter without materializing its decimal or surrounding sentence.</summary>
    private static void WriteOptionalCount(IBufferWriter<byte> writer, ReadOnlySpan<byte> prefix, int count, bool includeZero)
    {
        if (count < 0 || (!includeZero && count == 0)) return;

        WriteUtf8(writer, prefix);
        WriteInt32(writer, count);
        WriteUtf8(writer, count == 1 ? " component."u8 : " components."u8);
        WriteNewLine(writer);
    }

    private static ReadOnlySpan<byte> Display(Utf8Slice value)
        => value.IsEmpty ? "-"u8 : value.Span;

    /// <summary>Writes a table value while keeping source-backed UTF-8 values zero-copy.</summary>
    private static void WriteMarkdownValue(IBufferWriter<byte> writer, Utf8Slice value)
        => MarkdownTableCellWriter.Write(writer, value);

    /// <summary>Writes a UTF-8 table value while keeping source-backed bytes zero-copy.</summary>
    private static void WriteMarkdownValue(IBufferWriter<byte> writer, ReadOnlySpan<byte> value)
        => MarkdownTableCellWriter.Write(writer, value);

    /// <summary>Writes an owned table value without allocating an escaped copy.</summary>
    private static void WriteMarkdownValue(IBufferWriter<byte> writer, string value)
        => MarkdownTableCellWriter.Write(writer, value);

    private static ReadOnlySpan<byte> LicenseOrStatus(in ScanComponent component, LicensePolicyViolationKind kind)
        => component.Status == LicenseStatus.Matched ? Display(component.License) : Status(kind);

    private static ReadOnlySpan<byte> MarkdownLicenseOrStatus(in ScanComponent component, LicensePolicyViolationKind kind)
        => !component.License.IsEmpty ? Display(component.License) : Status(kind);

    private static ReadOnlySpan<byte> GetDependencyTypeUtf8(DependencyType value) => value switch
    {
        DependencyType.Unknown => "unknown"u8,
        DependencyType.Root => "root"u8,
        DependencyType.Direct => "direct"u8,
        DependencyType.Transitive => "transitive"u8,
        _ => default,
    };

    private static ReadOnlySpan<byte> GetSuppliedByUtf8(ComponentSupply value) => value switch
    {
        ComponentSupply.Sbom => "sbom"u8,
        ComponentSupply.PackageManager => "package-manager"u8,
        ComponentSupply.Sbom | ComponentSupply.PackageManager => "sbom,package-manager"u8,
        _ => "-"u8,
    };

    private static void WriteInt32(IBufferWriter<byte> writer, int value)
    {
        var destination = writer.GetSpan(11);
        Utf8Formatter.TryFormat(value, destination, out var written);
        writer.Advance(written);
    }

    private static void WriteNewLine(IBufferWriter<byte> writer)
        => WriteUtf8(writer, Environment.NewLine);

    private static void WriteUtf8(IBufferWriter<byte> writer, ReadOnlySpan<byte> value)
    {
        value.CopyTo(writer.GetSpan(value.Length));
        writer.Advance(value.Length);
    }

    private static void WriteUtf8(IBufferWriter<byte> writer, string value)
    {
        var byteCount = Encoding.UTF8.GetByteCount(value);
        var destination = writer.GetSpan(byteCount);
        writer.Advance(Encoding.UTF8.GetBytes(value, destination));
    }

    private static void WriteUtf8(IBufferWriter<byte> writer, ReadOnlySpan<char> value)
    {
        var byteCount = Encoding.UTF8.GetByteCount(value);
        var destination = writer.GetSpan(byteCount);
        writer.Advance(Encoding.UTF8.GetBytes(value, destination));
    }

    private static ReadOnlySpan<byte> Status(LicensePolicyViolationKind kind) => kind switch
    {
        LicensePolicyViolationKind.Conflict => "conflict"u8,
        LicensePolicyViolationKind.Unknown => "unknown"u8,
        LicensePolicyViolationKind.Ambiguous => "ambiguous"u8,
        LicensePolicyViolationKind.Invalid => "invalid"u8,
        LicensePolicyViolationKind.Error => "error"u8,
        _ => "matched"u8,
    };

    private static ReadOnlySpan<byte> Reason(LicensePolicyViolationKind kind) => kind switch
    {
        LicensePolicyViolationKind.NotAllowed => "license is not allowed"u8,
        LicensePolicyViolationKind.Conflict => "license evidence conflicts"u8,
        LicensePolicyViolationKind.Unknown => "license is unresolved"u8,
        LicensePolicyViolationKind.Ambiguous => "license is ambiguous"u8,
        LicensePolicyViolationKind.Invalid => "license expression is invalid"u8,
        LicensePolicyViolationKind.Error => "license evidence could not be completed"u8,
        _ => "license policy violation"u8,
    };
}

using System.Buffers;
using Ol.Core;
using Ol.Core.Licensing;
using Ol.Core.Reporting;
using Ol.Core.Spdx;

namespace Ol.Internals;

/// <summary>
/// States which identified license documents hold text that no rule explains.
/// </summary>
/// <remarks>
/// Many SPDX templates accept any text before the license, so a document that adds a restriction there reads like
/// the plain license. Ol cannot tell a restriction from a harmless remark, so it states where the text starts and
/// leaves the judgment to the reader. This changes no status. <see cref="UnidentifiedLicenseDocuments"/> covers the
/// documents in which Ol identified nothing.
/// </remarks>
internal static class PartlyExplainedLicenseDocuments
{
    private static ReadOnlySpan<byte> HeadingUtf8 => "License documents with unexplained text"u8;

    private static ReadOnlySpan<byte> SentenceUtf8 => "Ol identified a license in these documents and cannot explain WORDS words of them. TEXT is where they start; it can be a harmless remark or a condition."u8;

    private readonly record struct Row(int Component, string Document, UnexplainedLicenseText Unexplained, string Path);

    /// <summary>Selects the non-root components that carry such a document, whatever their status.</summary>
    /// <param name="components">The report components.</param>
    /// <param name="policy">The policy whose scope narrows the selection, or <see langword="null"/> for every component.</param>
    /// <returns>Component indexes in report order. Empty when there is nothing to state.</returns>
    public static int[] Select(ReadOnlySpan<ScanComponent> components, LicenseAllowPolicy? policy = null)
    {
        List<int>? selected = null;
        for (var i = 0; i < components.Length; i++)
        {
            ref readonly var component = ref components[i];
            if (component.DependencyType == DependencyType.Root
                || !HasDocument(component)
                || (policy is not null && !policy.IsInScope(component)))
            {
                continue;
            }

            (selected ??= []).Add(i);
        }

        return selected is null ? [] : [.. selected];
    }

    /// <summary>Writes the section as text, or nothing when no component was selected.</summary>
    public static void WriteText(IBufferWriter<byte> writer, in DependencyInventory inventory, ReadOnlySpan<ScanComponent> components, ReadOnlySpan<int> selected)
    {
        if (selected.IsEmpty) return;

        TextTable.WriteNewLine(writer);
        TextTable.WriteLine(writer, HeadingUtf8);
        writer.Write("  "u8);
        TextTable.WriteLine(writer, SentenceUtf8);

        Span<int> widths = stackalloc int[]
        {
            "NAME"u8.Length,
            "VERSION"u8.Length,
            "LICENSE"u8.Length,
            "DOCUMENT"u8.Length,
            "WORDS"u8.Length,
            "TEXT"u8.Length,
            "PATH"u8.Length,
        };
        var rows = CreateRows(inventory, components, selected);
        foreach (var row in rows)
        {
            ref readonly var component = ref components[row.Component];
            TextTable.Include(ref widths[0], Display(component.Name));
            TextTable.Include(ref widths[1], Display(component.Version));
            TextTable.Include(ref widths[2], Display(component.License));
            TextTable.Include(ref widths[3], row.Document);
            TextTable.Include(ref widths[4], row.Unexplained.WordCount);
            TextTable.Include(ref widths[5], row.Unexplained.Text);
            TextTable.Include(ref widths[6], row.Path);
        }

        TextTable.WriteCell(writer, "NAME"u8, widths[0]);
        TextTable.WriteCell(writer, "VERSION"u8, widths[1]);
        TextTable.WriteCell(writer, "LICENSE"u8, widths[2]);
        TextTable.WriteCell(writer, "DOCUMENT"u8, widths[3]);
        TextTable.WriteCell(writer, "WORDS"u8, widths[4]);
        TextTable.WriteCell(writer, "TEXT"u8, widths[5]);
        TextTable.WriteCell(writer, "PATH"u8, widths[6], last: true);
        TextTable.WriteNewLine(writer);
        TextTable.WriteSeparator(writer, widths);
        foreach (var row in rows)
        {
            ref readonly var component = ref components[row.Component];
            TextTable.WriteCell(writer, Display(component.Name), widths[0]);
            TextTable.WriteCell(writer, Display(component.Version), widths[1]);
            TextTable.WriteCell(writer, Display(component.License), widths[2]);
            TextTable.WriteCell(writer, row.Document, widths[3]);
            TextTable.WriteCell(writer, row.Unexplained.WordCount, widths[4]);
            TextTable.WriteCell(writer, row.Unexplained.Text, widths[5]);
            TextTable.WriteCell(writer, row.Path, widths[6], last: true);
            TextTable.WriteNewLine(writer);
        }
    }

    /// <summary>Writes the section as Markdown, or nothing when no component was selected.</summary>
    /// <param name="collapsed">Whether the table sits in a closed disclosure, for a document whose subject is something else.</param>
    public static void WriteMarkdown(IBufferWriter<byte> writer, in DependencyInventory inventory, ReadOnlySpan<ScanComponent> components, ReadOnlySpan<int> selected, bool collapsed = false)
    {
        if (selected.IsEmpty) return;

        TextTable.WriteNewLine(writer);
        writer.Write("## "u8);
        TextTable.WriteLine(writer, HeadingUtf8);
        TextTable.WriteNewLine(writer);
        TextTable.WriteLine(writer, SentenceUtf8);
        TextTable.WriteNewLine(writer);
        if (collapsed)
        {
            TextTable.WriteLine(writer, "<details>"u8);
            TextTable.WriteLine(writer, $"<summary>Show components ({selected.Length})</summary>");
            TextTable.WriteNewLine(writer);
        }

        TextTable.WriteLine(writer, "| NAME | VERSION | LICENSE | DOCUMENT | WORDS | TEXT | PATH |"u8);
        TextTable.WriteLine(writer, "|---|---|---|---|---:|---|---|"u8);
        foreach (var row in CreateRows(inventory, components, selected))
        {
            ref readonly var component = ref components[row.Component];
            writer.Write("| "u8);
            MarkdownTableCellWriter.Write(writer, component.Name);
            writer.Write(" | "u8);
            MarkdownTableCellWriter.Write(writer, component.Version);
            writer.Write(" | "u8);
            MarkdownTableCellWriter.Write(writer, component.License);
            writer.Write(" | "u8);
            MarkdownTableCellWriter.Write(writer, row.Document);
            writer.Write(" | "u8);
            TextTable.WriteCell(writer, row.Unexplained.WordCount, 0, last: true);
            writer.Write(" | "u8);
            MarkdownTableCellWriter.Write(writer, row.Unexplained.Text);
            writer.Write(" | "u8);
            MarkdownTableCellWriter.Write(writer, row.Path);
            TextTable.WriteLine(writer, " |"u8);
        }

        if (collapsed)
        {
            TextTable.WriteNewLine(writer);
            TextTable.WriteLine(writer, "</details>"u8);
        }
    }

    private static List<Row> CreateRows(in DependencyInventory inventory, ReadOnlySpan<ScanComponent> components, ReadOnlySpan<int> selected)
    {
        using var rootPaths = DependencyPathResolver.BuildRootPaths(inventory);
        var rows = new List<Row>(selected.Length);
        foreach (var index in selected)
        {
            ref readonly var component = ref components[index];
            var path = DependencyPathText.Introducer(inventory, rootPaths, component, index);
            for (var i = 0; i < component.CandidateCount; i++)
            {
                var candidate = component.GetCandidate(i);
                if (!TryGetUnexplained(candidate, out var unexplained)) continue;
                var document = candidate.Evidence.PackageArtifact!;
                var origin = document.Origin == PackageArtifactOrigin.RepositoryFile ? "repository: " : string.Empty;
                // A report that Ol did not write can lack the line.
                var line = unexplained.Line == 0 ? string.Empty : $":{unexplained.Line}";
                rows.Add(new Row(index, $"{origin}{document.Path}{line}", unexplained, path));
            }
        }

        return rows;
    }

    private static bool HasDocument(in ScanComponent component)
    {
        for (var i = 0; i < component.CandidateCount; i++)
        {
            if (TryGetUnexplained(component.GetCandidate(i), out _)) return true;
        }

        return false;
    }

    private static bool TryGetUnexplained(in LicenseCandidate candidate, out UnexplainedLicenseText unexplained)
    {
        unexplained = candidate.Evidence.PackageArtifact?.Unexplained ?? default;
        return unexplained.WordCount != 0;
    }

    private static ReadOnlySpan<byte> Display(Utf8Slice value) => value.IsEmpty ? "-"u8 : value.Span;
}

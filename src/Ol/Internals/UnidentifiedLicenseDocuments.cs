using System.Buffers;
using Ol.Core;
using Ol.Core.Licensing;
using Ol.Core.Reporting;

namespace Ol.Internals;

/// <summary>
/// States which components carry a license document Ol read and could not identify.
/// </summary>
/// <remarks>
/// A component that resolves from its other evidence alone reads exactly like one whose document
/// agreed. A package that declares MIT and ships another license's text is therefore invisible unless
/// the document itself is named. This is a statement and not a status: a document Ol could not
/// identify yields no identifier to compare with the declaration, so Ol cannot tell a restatement of
/// the declared license from a different one. An
/// unresolved component is listed too, because the one mechanism <see cref="UnresolvedMechanism"/>
/// selects for it can be about something else, such as collection that was skipped, and then names
/// no document.
/// </remarks>
internal static class UnidentifiedLicenseDocuments
{
    private static ReadOnlySpan<byte> HeadingUtf8 => "Unidentified license documents"u8;

    private static ReadOnlySpan<byte> SentenceUtf8 => "Ol read these documents and could not identify a license in them; LICENSE, when present, comes from other evidence."u8;

    /// <summary>Selects the non-root components that carry an unidentified document, whatever their status.</summary>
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

    /// <summary>Returns the path of an unidentified document, or <see langword="null"/> when the candidate is not one.</summary>
    public static string? GetPath(in LicenseCandidate candidate)
        => candidate.Status == LicenseStatus.Unknown && candidate.Evidence.PackageArtifact is { Path.Length: > 0 } document
            ? document.Path
            : null;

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
            "PATH"u8.Length,
        };
        // The document list and the path are built strings, so the width pass keeps them for the write pass.
        using var rootPaths = DependencyPathResolver.BuildRootPaths(inventory);
        var rows = new (string Documents, string Path)[selected.Length];
        for (var i = 0; i < selected.Length; i++)
        {
            ref readonly var component = ref components[selected[i]];
            rows[i] = (JoinPaths(component), DependencyPathText.Introducer(inventory, rootPaths, component, selected[i]));
            TextTable.Include(ref widths[0], Display(component.Name));
            TextTable.Include(ref widths[1], Display(component.Version));
            TextTable.Include(ref widths[2], Display(component.License));
            TextTable.Include(ref widths[3], rows[i].Documents);
            TextTable.Include(ref widths[4], rows[i].Path);
        }

        TextTable.WriteCell(writer, "NAME"u8, widths[0]);
        TextTable.WriteCell(writer, "VERSION"u8, widths[1]);
        TextTable.WriteCell(writer, "LICENSE"u8, widths[2]);
        TextTable.WriteCell(writer, "DOCUMENT"u8, widths[3]);
        TextTable.WriteCell(writer, "PATH"u8, widths[4], last: true);
        TextTable.WriteNewLine(writer);
        TextTable.WriteSeparator(writer, widths);
        for (var i = 0; i < selected.Length; i++)
        {
            ref readonly var component = ref components[selected[i]];
            TextTable.WriteCell(writer, Display(component.Name), widths[0]);
            TextTable.WriteCell(writer, Display(component.Version), widths[1]);
            TextTable.WriteCell(writer, Display(component.License), widths[2]);
            TextTable.WriteCell(writer, rows[i].Documents, widths[3]);
            TextTable.WriteCell(writer, rows[i].Path, widths[4], last: true);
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

        TextTable.WriteLine(writer, "| NAME | VERSION | LICENSE | DOCUMENT | PATH |"u8);
        TextTable.WriteLine(writer, "|---|---|---|---|---|"u8);
        using var rootPaths = DependencyPathResolver.BuildRootPaths(inventory);
        for (var i = 0; i < selected.Length; i++)
        {
            ref readonly var component = ref components[selected[i]];
            writer.Write("| "u8);
            MarkdownTableCellWriter.Write(writer, component.Name);
            writer.Write(" | "u8);
            MarkdownTableCellWriter.Write(writer, component.Version);
            writer.Write(" | "u8);
            MarkdownTableCellWriter.Write(writer, component.License);
            writer.Write(" | "u8);
            MarkdownTableCellWriter.Write(writer, JoinPaths(component));
            writer.Write(" | "u8);
            MarkdownTableCellWriter.Write(writer, DependencyPathText.Introducer(inventory, rootPaths, component, selected[i]));
            TextTable.WriteLine(writer, " |"u8);
        }

        if (collapsed)
        {
            TextTable.WriteNewLine(writer);
            TextTable.WriteLine(writer, "</details>"u8);
        }
    }

    private static bool HasDocument(in ScanComponent component)
    {
        for (var i = 0; i < component.CandidateCount; i++)
        {
            if (GetPath(component.GetCandidate(i)) is not null) return true;
        }

        return false;
    }

    private static string JoinPaths(in ScanComponent component)
    {
        var joined = string.Empty;
        for (var i = 0; i < component.CandidateCount; i++)
        {
            var candidate = component.GetCandidate(i);
            if (GetPath(candidate) is not { } path) continue;
            // A repository's file and the package's file can share a path and differ, so the one that is
            // not inside the package says where it was read from.
            if (candidate.Evidence.PackageArtifact!.Origin == PackageArtifactOrigin.RepositoryFile) path = "repository: " + path;
            joined = joined.Length == 0 ? path : $"{joined}, {path}";
        }

        return joined;
    }

    private static ReadOnlySpan<byte> Display(Utf8Slice value) => value.IsEmpty ? "-"u8 : value.Span;
}

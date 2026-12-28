namespace Ol.Core.Spdx;

/// <summary>Holds how much of a document a template consumes at the least, outside optional rules and variables.</summary>
/// <remarks>
/// A document can hold two licenses only when it is as long as both together. That comparison may skip a
/// license, so a length here is never more than what a match of the template consumes. Spellings therefore
/// stay apart from the other text: how short one can be depends on the document. The document itself is
/// never shortened, because a spelling may begin in one license and end in the other.
/// </remarks>
/// <param name="fixedLength">The characters every match consumes. Whitespace does not count, and adjacent quotation marks count as one.</param>
/// <param name="spellings">The equivalent spellings the template requires, by group.</param>
internal sealed class SpdxLicenseRequiredText(int fixedLength, SpdxRequiredSpelling[] spellings)
{
    /// <summary>Gets the length in a document that uses the shortest spelling of every group.</summary>
    public int GetShortestLength()
    {
        var length = fixedLength;
        foreach (var spelling in spellings) length += spelling.Count * SpdxLicenseTextEquivalents.GetShortestLength(spelling.Group);
        return length;
    }

    /// <summary>Gets the length in a document that matches the template, using only spellings the document contains.</summary>
    /// <param name="foldedText">The folded document.</param>
    public int GetShortestLengthIn(ReadOnlySpan<char> foldedText)
    {
        var length = fixedLength;
        foreach (var spelling in spellings) length += spelling.Count * SpdxLicenseTextEquivalents.GetShortestLengthIn(foldedText, spelling.Group);
        return length;
    }
}

/// <summary>Counts how often a template requires a spelling of one group.</summary>
internal readonly record struct SpdxRequiredSpelling(int Group, int Count);

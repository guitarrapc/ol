namespace Ol.Core.Spdx;

/// <summary>Describes the words of an identified license document that no rule accounts for.</summary>
/// <param name="WordCount">The number of unexplained words. Zero states that Ol looked and found none.</param>
/// <param name="Line">The line of the first unexplained words, counted from one, or zero when there are none.</param>
/// <param name="Text">The start of that line, on one line and without control characters, or empty when there are none.</param>
public readonly record struct UnexplainedLicenseText(int WordCount, int Line, string Text)
{
    /// <summary>Gets the result of a document whose words are all explained.</summary>
    public static UnexplainedLicenseText None => new(0, 0, string.Empty);
}

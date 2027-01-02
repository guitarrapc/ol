using System.Text;

using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Runtime.InteropServices;

namespace Ol.Core.Spdx;

/// <summary>Pairs one SPDX identifier with its standard license template.</summary>
/// <param name="LicenseId">The canonical SPDX license identifier.</param>
/// <param name="Template">The SPDX standard license template.</param>
public readonly record struct SpdxLicenseTextTemplate(string LicenseId, string Template);

/// <summary>Names which observable evidence in a license document produced the identifier.</summary>
public enum SpdxLicenseTextMatchKind : byte
{
    /// <summary>The document resolved nothing.</summary>
    None = 0,

    /// <summary>The document reproduces one SPDX license text.</summary>
    Template = 1,

    /// <summary>The document declares one license by a URL the SPDX license list publishes for it.</summary>
    DeclaredUrl = 2,

    /// <summary>The document reproduces a text that SPDX publishes for several licenses, and does not say which one applies.</summary>
    SharedTemplate = 3,

    /// <summary>The document reproduces most of a license text but fails to match it, and only the URL inside names the license.</summary>
    FailedText = 4,
}

/// <summary>Provides the stable matcher identifiers persisted as evidence provenance.</summary>
public static class SpdxLicenseTextMatchKinds
{
    /// <summary>Gets the stable matcher identifier a report and a baseline record.</summary>
    public static string ToMatcherId(this SpdxLicenseTextMatchKind value) => value switch
    {
        SpdxLicenseTextMatchKind.Template or SpdxLicenseTextMatchKind.SharedTemplate => "spdx-template",
        SpdxLicenseTextMatchKind.DeclaredUrl or SpdxLicenseTextMatchKind.FailedText => "spdx-license-url",
        _ => "",
    };
}

/// <summary>Matches bounded UTF-8 license documents against a versioned SPDX template corpus.</summary>
/// <remarks>
/// Construction validates template rules and indexes required literal anchors. A candidate is
/// compiled on first use, after the anchor index selects it, and one compiled program is kept. Runtime matching bounds both document
/// bytes and match work, never elapsed time, and identifiers whose templates match equally well are not narrowed to one.
/// </remarks>
public sealed class SpdxLicenseTextMatcher
{
    /// <summary>The default maximum document size accepted by the matcher.</summary>
    public const int DefaultMaximumTextBytes = 1024 * 1024;

    private const int MaximumDeclaredUrlChars = 512;

    /// <summary>The character and position steps one template may spend on one document.</summary>
    private const long MaximumMatchWork = 16 * 1024 * 1024;

    /// <summary>The longest secondary anchor searched for before a template is matched.</summary>
    /// <remarks>That search is not counted as match work, so its cost per document character has to be bounded here.</remarks>
    private const int MaximumSecondaryAnchorLength = 64;

    /// <summary>The shortest word a template is indexed by.</summary>
    private const int MinimumAnchorLength = 4;

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private readonly byte[]? templateBytes;
    private readonly TemplatePattern[] patterns;
    private readonly FrozenDictionary<string, int[]> anchoredPatterns;
    private readonly int[] unanchoredPatternIndexes;
    private readonly int maximumTextBytes;
    private readonly SpdxLicenseIndex? licenseIndex;
    private readonly bool strict;
    private readonly ConcurrentDictionary<string, HashSet<string>> titles = new(StringComparer.Ordinal);
    private ulong[]? passages;
    private Func<ulong[]>? readPassages;

    /// <summary>Initializes an immutable matcher for one versioned SPDX template corpus.</summary>
    /// <remarks>
    /// Supplying <paramref name="licenseIndex"/> lets the matcher also read a license URL the SPDX
    /// license list itself publishes as one license's <c>seeAlso</c>. A document that states
    /// <c>Licensed under the Apache License, Version 2.0</c> and links the canonical Apache page
    /// declares its license without reproducing the text, and the same reading makes a document that
    /// quotes one license in full while linking another resolve to neither.
    /// <paramref name="strict"/> keeps an answer only when the document matches the template by the SPDX
    /// matching guidelines alone, without the further differences this project also treats as the same text.
    /// </remarks>
    public SpdxLicenseTextMatcher(
        string corpusVersion,
        SpdxLicenseTextTemplate[] templates,
        int maximumTextBytes = DefaultMaximumTextBytes,
        SpdxLicenseIndex? licenseIndex = null,
        bool strict = false)
    {
        this.licenseIndex = licenseIndex;
        this.strict = strict;
        ArgumentException.ThrowIfNullOrWhiteSpace(corpusVersion);
        ArgumentNullException.ThrowIfNull(templates);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumTextBytes);

        CorpusVersion = corpusVersion;
        this.maximumTextBytes = maximumTextBytes;
        templateBytes = null;
        patterns = new TemplatePattern[templates.Length];
        var anchorGroups = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        var licenseIds = new HashSet<string>(templates.Length, StringComparer.Ordinal);
        var unanchored = new List<int>();
        for (var i = 0; i < templates.Length; i++)
        {
            var template = templates[i];
            if (string.IsNullOrWhiteSpace(template.LicenseId) || string.IsNullOrWhiteSpace(template.Template))
            {
                throw new ArgumentException("SPDX license text templates require an identifier and template text.", nameof(templates));
            }
            if (!licenseIds.Add(template.LicenseId))
            {
                throw new ArgumentException($"SPDX license text templates contain duplicate identifier: {template.LicenseId}", nameof(templates));
            }

            try
            {
                var anchors = FindRequiredAnchors(template.Template);
                patterns[i] = new TemplatePattern(template.LicenseId, template.Template, anchors);
                AddAnchors(anchorGroups, unanchored, i, anchors.Primary);
            }
            catch (ArgumentException exception)
            {
                throw new ArgumentException($"SPDX license template is invalid: {template.LicenseId}", nameof(templates), exception);
            }
        }

        var frozenInput = new Dictionary<string, int[]>(anchorGroups.Count, StringComparer.Ordinal);
        foreach (var pair in anchorGroups) frozenInput.Add(pair.Key, [.. pair.Value]);
        anchoredPatterns = frozenInput.ToFrozenDictionary(StringComparer.Ordinal);
        unanchoredPatternIndexes = [.. unanchored];
    }

    internal SpdxLicenseTextMatcher(
        SpdxLicenseTextCorpusUtf8Data corpus,
        int maximumTextBytes,
        SpdxLicenseIndex licenseIndex,
        bool strict)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(corpus.CorpusVersion);
        ArgumentNullException.ThrowIfNull(corpus.TemplateBytes);
        ArgumentNullException.ThrowIfNull(corpus.Templates);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumTextBytes);
        ArgumentNullException.ThrowIfNull(licenseIndex);

        CorpusVersion = corpus.CorpusVersion;
        this.maximumTextBytes = maximumTextBytes;
        this.licenseIndex = licenseIndex;
        this.strict = strict;
        templateBytes = corpus.TemplateBytes;
        patterns = new TemplatePattern[corpus.Templates.Length];
        var anchorGroups = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        var licenseIds = new HashSet<string>(corpus.Templates.Length, StringComparer.Ordinal);
        var unanchored = new List<int>();
        for (var i = 0; i < corpus.Templates.Length; i++)
        {
            var template = corpus.Templates[i];
            if (string.IsNullOrWhiteSpace(template.LicenseId) || template.Length == 0)
            {
                throw new ArgumentException("SPDX license text templates require an identifier and template text.", nameof(corpus));
            }
            if (!licenseIds.Add(template.LicenseId))
            {
                throw new ArgumentException($"SPDX license text templates contain duplicate identifier: {template.LicenseId}", nameof(corpus));
            }

            try
            {
                var anchors = FindRequiredAnchorsUtf8(templateBytes.AsSpan(template.Offset, template.Length));
                patterns[i] = new TemplatePattern(template.LicenseId, template.Offset, template.Length, anchors);
                AddAnchors(anchorGroups, unanchored, i, anchors.Primary);
            }
            catch (ArgumentException exception)
            {
                throw new ArgumentException($"SPDX license template is invalid: {template.LicenseId}", nameof(corpus), exception);
            }
        }

        var frozenInput = new Dictionary<string, int[]>(anchorGroups.Count, StringComparer.Ordinal);
        foreach (var pair in anchorGroups) frozenInput.Add(pair.Key, [.. pair.Value]);
        anchoredPatterns = frozenInput.ToFrozenDictionary(StringComparer.Ordinal);
        unanchoredPatternIndexes = [.. unanchored];
    }

    /// <summary>Gets the SPDX corpus version whose templates this matcher uses.</summary>
    public string CorpusVersion { get; }

    /// <summary>Gets the maximum document size this matcher accepts.</summary>
    public int MaximumTextBytes => maximumTextBytes;

    internal int UnanchoredTemplateCount => unanchoredPatternIndexes.Length;

    /// <summary>Attempts to identify exactly one SPDX license from a UTF-8 document.</summary>
    public bool TryMatch(ReadOnlySpan<byte> licenseTextUtf8, out string licenseId)
        => TryMatch(licenseTextUtf8, out licenseId, out _);

    /// <summary>Attempts to identify exactly one SPDX license, reporting which evidence named it.</summary>
    /// <param name="licenseTextUtf8">The UTF-8 license document.</param>
    /// <param name="licenseId">The resolved SPDX license identifier.</param>
    /// <param name="kind">The evidence that produced <paramref name="licenseId"/>, for provenance.</param>
    /// <returns><see langword="true" /> when the document names exactly one license.</returns>
    public bool TryMatch(ReadOnlySpan<byte> licenseTextUtf8, out string licenseId, out SpdxLicenseTextMatchKind kind)
    {
        if (TryIdentify(licenseTextUtf8, out licenseId, out kind) && kind is SpdxLicenseTextMatchKind.Template or SpdxLicenseTextMatchKind.DeclaredUrl) return true;
        licenseId = string.Empty;
        kind = SpdxLicenseTextMatchKind.None;
        return false;
    }

    /// <summary>Attempts to identify one SPDX license, or the licenses that share the document's text.</summary>
    /// <param name="licenseTextUtf8">The UTF-8 license document.</param>
    /// <param name="licenseIds">
    /// The resolved identifier. For <see cref="SpdxLicenseTextMatchKind.SharedTemplate"/>, the identifiers
    /// that share the text, separated by <c>; </c>. The document does not say which one applies.
    /// For <see cref="SpdxLicenseTextMatchKind.FailedText"/>, the license whose text the document fails to match.
    /// </param>
    /// <param name="kind">The evidence that produced <paramref name="licenseIds"/>, for provenance.</param>
    /// <returns><see langword="true" /> when the document names one license, one shared text, or the license of a text that failed to match.</returns>
    public bool TryIdentify(ReadOnlySpan<byte> licenseTextUtf8, out string licenseIds, out SpdxLicenseTextMatchKind kind)
        => TryIdentify(licenseTextUtf8, explain: false, out licenseIds, out kind, out _);

    /// <summary>Identifies a document as <see cref="TryIdentify(ReadOnlySpan{byte}, out string, out SpdxLicenseTextMatchKind)"/> does, and measures what remains unexplained in it.</summary>
    /// <param name="licenseTextUtf8">The UTF-8 license document.</param>
    /// <param name="licenseIds">The resolved identifiers.</param>
    /// <param name="kind">The evidence that produced <paramref name="licenseIds"/>, for provenance.</param>
    /// <param name="unexplained">
    /// The words that neither the license text nor a stated rule explains, or <see langword="null"/> when nothing was
    /// identified or the text failed to match, because then the whole document is unconfirmed.
    /// </param>
    public bool TryIdentify(ReadOnlySpan<byte> licenseTextUtf8, out string licenseIds, out SpdxLicenseTextMatchKind kind, out UnexplainedLicenseText? unexplained)
        => TryIdentify(licenseTextUtf8, explain: true, out licenseIds, out kind, out unexplained);

    private bool TryIdentify(ReadOnlySpan<byte> licenseTextUtf8, bool explain, out string licenseIds, out SpdxLicenseTextMatchKind kind, out UnexplainedLicenseText? unexplained)
    {
        unexplained = null;
        licenseIds = string.Empty;
        kind = SpdxLicenseTextMatchKind.None;
        if (licenseTextUtf8.IsEmpty || licenseTextUtf8.Length > maximumTextBytes)
        {
            return false;
        }

        const int maximumStackCharacters = 512;
        int characterCount;
        try
        {
            characterCount = StrictUtf8.GetCharCount(licenseTextUtf8);
        }
        catch (DecoderFallbackException)
        {
            return false;
        }

        if (characterCount <= maximumStackCharacters)
        {
            Span<char> characters = stackalloc char[characterCount];
            StrictUtf8.GetChars(licenseTextUtf8, characters);
            return TryMatchCharacters(characters, explain, out licenseIds, out kind, out unexplained);
        }

        var rented = System.Buffers.ArrayPool<char>.Shared.Rent(characterCount);
        try
        {
            var written = StrictUtf8.GetChars(licenseTextUtf8, rented);
            return TryMatchCharacters(rented.AsSpan(0, written), explain, out licenseIds, out kind, out unexplained);
        }
        finally
        {
            System.Buffers.ArrayPool<char>.Shared.Return(rented);
        }
    }

    private bool TryMatchCharacters(ReadOnlySpan<char> text, bool explain, out string licenseId, out SpdxLicenseTextMatchKind kind, out UnexplainedLicenseText? unexplained)
    {
        unexplained = null;
        licenseId = string.Empty;
        kind = SpdxLicenseTextMatchKind.None;
        if (TryMatchTemplatesAndUrls(text, explain, removesNotices: !strict, ref licenseId, ref kind, ref unexplained)) return true;
        unexplained = null;
        licenseId = string.Empty;
        return false;
    }

    private bool TryMatchTemplatesAndUrls(ReadOnlySpan<char> text, bool explain, bool removesNotices, ref string licenseId, ref SpdxLicenseTextMatchKind kind, ref UnexplainedLicenseText? unexplained)
    {
        var visited = ArrayPool<bool>.Shared.Rent(patterns.Length);
        visited.AsSpan(0, patterns.Length).Clear();
        var rentedText = ArrayPool<char>.Shared.Rent(text.Length);
        // A word has at least one character and a separator, so its two bounds never outnumber the characters by more than one.
        var wordBounds = ArrayPool<int>.Shared.Rent(text.Length + 1);
        try
        {
            var foldedText = rentedText.AsSpan(0, text.Length);
            SpdxLicenseTemplateProgram.Fold(text, foldedText);
            var lookup = anchoredPatterns.GetAlternateLookup<ReadOnlySpan<char>>();
            var best = -1;
            List<int>? tied = null;
            var wordStart = 0;
            var boundCount = 0;
            // Anchors are folded like the document, so the index never drops a template the match would accept.
            for (var index = 0; index <= foldedText.Length; index++)
            {
                if (index < foldedText.Length && SpdxLicenseTemplateProgram.IsWordPart(foldedText[index])) continue;
                var word = foldedText[wordStart..index];
                if (word.Length != 0)
                {
                    wordBounds[boundCount++] = wordStart;
                    wordBounds[boundCount++] = index;
                }

                if (word.Length >= 4 && lookup.TryGetValue(word, out var candidateIndexes))
                {
                    for (var candidateIndex = 0; candidateIndex < candidateIndexes.Length; candidateIndex++)
                    {
                        var patternIndex = candidateIndexes[candidateIndex];
                        if (visited[patternIndex]) continue;
                        visited[patternIndex] = true;
                        if (!TryConsider(patternIndex, foldedText, ref best, ref tied)) return false;
                    }
                }

                wordStart = index + 1;
            }

            for (var index = 0; index < unanchoredPatternIndexes.Length; index++)
            {
                visited[unanchoredPatternIndexes[index]] = true;
                if (!TryConsider(unanchoredPatternIndexes[index], foldedText, ref best, ref tied)) return false;
            }

            var words = wordBounds.AsSpan(0, boundCount);
            if (best >= 0)
            {
                if (!IsOneText(best, tied) || HoldsAnotherLicenseText(best, tied, visited, foldedText) || HoldsAnotherLicensePassage(GetOwnRuns(best), foldedText, words)) return false;
                // Measured first, because a strict match folds the text again.
                if (explain) unexplained = Explain(best, patterns[best].LicenseId, text, foldedText, words);
                if (tied is not null || patterns[best].GetGrants(patterns).Length != 0) return TryListShared(best, tied, text, foldedText, ref licenseId, ref kind);
                licenseId = patterns[best].LicenseId;
            }

            if (licenseIndex is not null && !TryMatchDeclaredUrls(text, ref licenseId)) return false;
            if (licenseId.Length == 0) return false;
            if (best >= 0)
            {
                // The license is chosen with every accepted difference, and only then is the difference refused. Choosing
                // among strict matches would let a shorter license answer for the one whose text the document is.
                if (strict)
                {
                    SpdxLicenseTemplateProgram.Fold(text, foldedText, strict: true);
                    if (!patterns[best].IsStrictMatch(foldedText, templateBytes)) return false;
                }

                kind = SpdxLicenseTextMatchKind.Template;
                return true;
            }

            // Only the URL named the license, and a text may hold its own URL, as Apache-2.0 does. A document that reproduces
            // the text has failed to match it, and the URL inside does not say how the two differ.
            var own = GetOwnRuns(FindPattern(licenseId));
            if (HoldsAnotherLicensePassage(own, foldedText, words)) return false;
            kind = SpdxLicenseTextMatchKind.DeclaredUrl;
            var resolved = licenseId;
            if (SpdxLicenseTextPassages.HoldsHalf(foldedText, words, own)
                && !(removesNotices && TryMatchWithoutNotices(text, foldedText, words, ref resolved, ref kind)))
            {
                kind = SpdxLicenseTextMatchKind.FailedText;
                return true;
            }

            if (explain) unexplained = Explain(FindPattern(licenseId), licenseId, text, foldedText, words);
            licenseId = resolved;
            return true;
        }
        finally
        {
            ArrayPool<int>.Shared.Return(wordBounds);
            ArrayPool<char>.Shared.Return(rentedText);
            ArrayPool<bool>.Shared.Return(visited);
        }
    }

    /// <summary>Matches what is left of a document without the notices at its start and its end, as a document of its own.</summary>
    /// <remarks>
    /// Every rule of a match applies to the rest, so a change inside the text, another text, or words that are no notice
    /// still fail. The SPDX matching guidelines do not name this difference, so strict matching does not use it.
    /// </remarks>
    /// <param name="text">The document.</param>
    /// <param name="foldedText">The folded document.</param>
    /// <param name="words">The start and the end of every word of the document, in order.</param>
    /// <param name="licenseId">The license that the document names by URL, and then the licenses that the rest resolves.</param>
    /// <param name="kind">How the rest resolves them.</param>
    private bool TryMatchWithoutNotices(ReadOnlySpan<char> text, ReadOnlySpan<char> foldedText, ReadOnlySpan<int> words, ref string licenseId, ref SpdxLicenseTextMatchKind kind)
    {
        var patternIndex = FindPattern(licenseId);
        if (patternIndex < 0 || !SpdxLicenseTextNotices.TryRemove(text, foldedText, words, patterns[patternIndex].GetOptionalText(templateBytes), out var rest)) return false;
        var document = text.ToArray();
        SpdxLicenseTextPresentation.EraseDividedComments(document, rest);
        var resolved = string.Empty;
        var resolvedKind = SpdxLicenseTextMatchKind.None;
        UnexplainedLicenseText? none = null;
        if (!TryMatchTemplatesAndUrls(document.AsSpan()[rest], explain: false, removesNotices: false, ref resolved, ref resolvedKind, ref none)) return false;
        if (resolvedKind is not (SpdxLicenseTextMatchKind.Template or SpdxLicenseTextMatchKind.SharedTemplate) || !resolved.Split("; ").Contains(licenseId)) return false;
        licenseId = resolved;
        kind = resolvedKind;
        return true;
    }

    /// <summary>Measures the words of a document that the text of a license and the stated rules do not explain.</summary>
    private UnexplainedLicenseText Explain(int patternIndex, string licenseId, ReadOnlySpan<char> text, ReadOnlySpan<char> foldedText, ReadOnlySpan<int> words)
    {
        // SPDX gives the name of a deprecated identifier such as GPL-2.0 to GPL-2.0-only as well, and the index keeps the latter.
        var title = titles.GetOrAdd(licenseId, static (id, index) => SpdxLicenseTextRemainder.CreateTitle(id, index?.FindName(id) ?? index?.FindName(id + "-only") ?? string.Empty), licenseIndex);
        return SpdxLicenseTextRemainder.Measure(text, foldedText, words, GetOwnRuns(patternIndex), title);
    }

    /// <summary>Lists the licenses that share the document's text.</summary>
    /// <remarks>
    /// They are the ones whose templates match equally well, and the <see cref="TemplatePattern.GetGrants">grants</see>
    /// of each. A URL that names one of them does not select it, since the shared text itself can hold that URL.
    /// Strict matching keeps the list only when the templates that match strictly name every license of it, because
    /// a shorter list would be another answer. It overwrites <paramref name="foldedText"/>, so no comparison may follow.
    /// </remarks>
    private bool TryListShared(int best, List<int>? tied, ReadOnlySpan<char> text, Span<char> foldedText, ref string licenseId, ref SpdxLicenseTextMatchKind kind)
    {
        var licenseIds = new SortedSet<string>(StringComparer.Ordinal);
        Add(licenseIds, best);
        foreach (var index in tied ?? []) Add(licenseIds, index);

        var named = string.Empty;
        if (licenseIndex is not null && (!TryMatchDeclaredUrls(text, ref named) || (named.Length != 0 && !licenseIds.Contains(named)))) return false;

        if (strict)
        {
            SpdxLicenseTemplateProgram.Fold(text, foldedText, strict: true);
            var strictIds = new SortedSet<string>(StringComparer.Ordinal);
            if (patterns[best].IsStrictMatch(foldedText, templateBytes)) Add(strictIds, best);
            foreach (var index in tied ?? [])
            {
                if (patterns[index].IsStrictMatch(foldedText, templateBytes)) Add(strictIds, index);
            }

            if (!strictIds.SetEquals(licenseIds)) return false;
        }

        licenseId = string.Join("; ", licenseIds);
        kind = SpdxLicenseTextMatchKind.SharedTemplate;
        return true;

        void Add(SortedSet<string> ids, int index)
        {
            var grants = patterns[index].GetGrants(patterns);
            if (grants.Length == 0) ids.Add(patterns[index].LicenseId);
            else ids.UnionWith(grants);
        }
    }

    /// <summary>Reads every SPDX-published license URL the document declares under the single-answer rule.</summary>
    /// <remarks>
    /// Only a URL the SPDX license list publishes for exactly one license resolves anything, so a
    /// redirector, a project's own page, or a page SPDX shares between licenses contributes nothing.
    /// A URL naming a license the templates did not name leaves the document unresolved, because
    /// nothing observable says which of the two governs the work.
    /// </remarks>
    private bool TryMatchDeclaredUrls(ReadOnlySpan<char> text, ref string licenseId)
    {
        var offset = 0;
        while (offset < text.Length)
        {
            var start = IndexOfUrlStart(text[offset..]);
            if (start < 0) return true;
            start += offset;
            var url = TrimUrlBoundary(text[start..(start + UrlLength(text[start..]))]);
            offset = start + Math.Max(url.Length, 1);
            if (url.Length is 0 or > MaximumDeclaredUrlChars || !licenseIndex!.TryResolveLicenseUrl(url, out var resolved)) continue;
            if (licenseId.Length != 0 && !string.Equals(licenseId, resolved, StringComparison.Ordinal))
            {
                licenseId = string.Empty;
                return false;
            }

            licenseId = resolved;
        }

        return true;
    }

    /// <summary>Finds the next <c>http</c> scheme that begins a URL rather than continuing a word.</summary>
    private static int IndexOfUrlStart(ReadOnlySpan<char> text)
    {
        var offset = 0;
        while (true)
        {
            var index = text[offset..].IndexOf("http", StringComparison.OrdinalIgnoreCase);
            if (index < 0) return -1;
            index += offset;
            var scheme = text[index..];
            var isScheme = scheme.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || scheme.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
            if (isScheme && (index == 0 || !char.IsLetterOrDigit(text[index - 1]))) return index;
            offset = index + 4;
            if (offset >= text.Length) return -1;
        }
    }

    /// <summary>Measures the URL run, stopping at the characters prose uses to delimit a URL.</summary>
    private static int UrlLength(ReadOnlySpan<char> text)
    {
        for (var index = 0; index < text.Length; index++)
        {
            var current = text[index];
            if (char.IsWhiteSpace(current) || current is '"' or '\'' or '<' or '>' or '(' or ')' or '[' or ']' or '{' or '}' or ',' or ';' or '|' or '\\' or '`') return index;
        }

        return text.Length;
    }

    /// <summary>Removes the sentence punctuation a URL can pick up when prose ends on it.</summary>
    private static ReadOnlySpan<char> TrimUrlBoundary(ReadOnlySpan<char> url) => url.TrimEnd('.').TrimEnd(':');

    /// <summary>Matches one candidate and keeps the matching template that requires the most text.</summary>
    /// <remarks>
    /// A template whose variable accepts arbitrary text also accepts a longer license that ends in its own
    /// text. The longer license's template requires that text, so it explains more of the document. Two
    /// matching templates that require the same amount are both kept, and <see cref="IsOneText"/> compares what they require.
    /// </remarks>
    /// <returns><see langword="false" /> when the work limit was spent, which resolves nothing.</returns>
    private bool TryConsider(int patternIndex, ReadOnlySpan<char> foldedText, ref int best, ref List<int>? tied)
    {
        var pattern = patterns[patternIndex];
        var matched = pattern.IsMatch(foldedText, templateBytes, contained: false, out var exhausted);
        if (exhausted) return false;
        if (!matched) return true;
        if (best < 0 || pattern.RequiredLength > patterns[best].RequiredLength)
        {
            best = patternIndex;
            tied = null;
        }
        else if (pattern.RequiredLength == patterns[best].RequiredLength)
        {
            (tied ??= []).Add(patternIndex);
        }

        return true;
    }

    /// <summary>Tests whether the matching templates that require the same amount of text require the same text.</summary>
    /// <remarks>
    /// Only then do their licenses share a text. Templates of two licenses can require the same amount by chance and
    /// both match a document that joins the two texts, each through a variable that accepts the other.
    /// </remarks>
    private bool IsOneText(int best, List<int>? tied)
    {
        if (tied is null) return true;
        var required = patterns[best].GetRequiredWords(templateBytes);
        foreach (var index in tied)
        {
            if (!required.AsSpan().SequenceEqual(patterns[index].GetRequiredWords(templateBytes))) return false;
        }

        return true;
    }

    /// <summary>Tests whether the document holds the complete text of a license other than the one that matched.</summary>
    /// <remarks>
    /// The matching template accepted that text through a variable, so the document states two licenses and
    /// names neither alone. Only a document long enough to hold both required texts is examined, because a
    /// license whose own text includes a shorter license would otherwise never resolve.
    /// </remarks>
    private bool HoldsAnotherLicenseText(int best, List<int>? tied, bool[] candidates, ReadOnlySpan<char> foldedText)
    {
        // Each count sees room that the other misses: one when the document writes marks in another way than the
        // templates, the other when its marks make up for an equivalent word that is shorter than the template's.
        var length = SpdxLicenseTemplateProgram.CountText(foldedText);
        var remaining = length - patterns[best].RequiredLength;
        var remainingUnmarked = length - SpdxLicenseTemplateProgram.CountMarks(foldedText) - patterns[best].RequiredUnmarkedLength;
        for (var index = 0; index < patterns.Length; index++)
        {
            if (index == best || !candidates[index] || tied?.Contains(index) == true) continue;
            if (patterns[index].RequiredLength > remaining && patterns[index].RequiredUnmarkedLength > remainingUnmarked) continue;
            if (patterns[index].IsMatch(foldedText, templateBytes, contained: true, out var exhausted) || exhausted) return true;
        }

        return false;
    }

    /// <summary>Tests whether the document holds a passage of a license other than the one that a template or a URL named.</summary>
    /// <remarks>
    /// A variable of the matching template accepted that passage, or no template accepted the document. The
    /// document then states terms of two licenses, although it holds the complete text of at most one, and
    /// names neither alone.
    /// </remarks>
    private bool HoldsAnotherLicensePassage(ulong[] own, ReadOnlySpan<char> foldedText, ReadOnlySpan<int> wordBounds)
        => SpdxLicenseTextPassages.HoldsPassage(foldedText, wordBounds, own, readPassages ??= GetPassages);

    /// <summary>Gets the runs of words that a template explains. A license without a template, given as a negative index, explains none.</summary>
    private ulong[] GetOwnRuns(int patternIndex)
        => patternIndex < 0 ? SpdxLicenseTextPassages.CreateSet() : patterns[patternIndex].GetOwnRuns(templateBytes);

    /// <summary>Finds the template of a license, or returns a negative index when the corpus has none.</summary>
    private int FindPattern(string licenseId)
    {
        for (var index = 0; index < patterns.Length; index++)
        {
            if (string.Equals(patterns[index].LicenseId, licenseId, StringComparison.Ordinal)) return index;
        }

        return -1;
    }

    /// <summary>Gets every template's passages, which are indexed when the first document needs them.</summary>
    private ulong[] GetPassages()
    {
        var current = Volatile.Read(ref passages);
        if (current is not null) return current;
        var words = new List<ulong>();
        var created = SpdxLicenseTextPassages.CreateSet();
        var count = 0;
        foreach (var pattern in patterns)
        {
            words.Clear();
            pattern.ReadWords(templateBytes, acrossRules: false, words);
            SpdxLicenseTextPassages.AddRuns(CollectionsMarshal.AsSpan(words), SpdxLicenseTextPassages.PassageLength, ref created, ref count);
        }

        return Interlocked.CompareExchange(ref passages, created, null) ?? created;
    }

    private static RequiredAnchors FindRequiredAnchors(ReadOnlySpan<char> template)
    {
        SpdxLicenseTemplateProgram.FindRequiredWords(template, out var primary, out var secondary, out var requiredLength, out var requiredMarks);
        // A document may write a required word in an equivalent spelling, so the anchor is any one of them.
        var primaries = primary.Length == 0 ? [] : SpdxLicenseTextEquivalents.GetSelectingWords(primary, MinimumAnchorLength);
        var secondaries = secondary.Length == 0 ? [] : SpdxLicenseTextEquivalents.GetSelectingWords(secondary, MinimumAnchorLength);
        // The start of a required word is required too, so a shortened anchor still never hides a match.
        if (secondary.Length > MaximumSecondaryAnchorLength) secondaries = [secondary[..MaximumSecondaryAnchorLength]];

        return new RequiredAnchors(primaries, secondaries, requiredLength, requiredLength - requiredMarks);
    }

    /// <summary>Registers a template under each word that selects it, or as one every document is matched against.</summary>
    private static void AddAnchors(Dictionary<string, List<int>> anchorGroups, List<int> unanchored, int patternIndex, string[] anchors)
    {
        if (anchors.Length == 0) unanchored.Add(patternIndex);
        foreach (var anchor in anchors)
        {
            if (!anchorGroups.TryGetValue(anchor, out var indexes))
            {
                indexes = [];
                anchorGroups.Add(anchor, indexes);
            }

            indexes.Add(patternIndex);
        }
    }

    private static RequiredAnchors FindRequiredAnchorsUtf8(ReadOnlySpan<byte> template)
    {
        const int maximumStackCharacters = 128;
        var characterCount = StrictUtf8.GetCharCount(template);
        if (characterCount <= maximumStackCharacters)
        {
            Span<char> characters = stackalloc char[maximumStackCharacters];
            var written = StrictUtf8.GetChars(template, characters);
            return FindRequiredAnchorsValidated(characters[..written]);
        }

        var rented = ArrayPool<char>.Shared.Rent(characterCount);
        try
        {
            var written = StrictUtf8.GetChars(template, rented);
            return FindRequiredAnchorsValidated(rented.AsSpan(0, written));
        }
        finally
        {
            ArrayPool<char>.Shared.Return(rented);
        }
    }

    private static RequiredAnchors FindRequiredAnchorsValidated(ReadOnlySpan<char> template)
    {
        for (var index = 0; index < template.Length; index++)
        {
            if (!char.IsWhiteSpace(template[index])) return FindRequiredAnchors(template);
        }

        throw new ArgumentException("SPDX license text templates require template text.", nameof(template));
    }

    private static SpdxLicenseTemplateProgram CompileUtf8(ReadOnlySpan<byte> template, bool contained, bool strict)
    {
        const int maximumStackCharacters = 128;
        var characterCount = StrictUtf8.GetCharCount(template);
        if (characterCount <= maximumStackCharacters)
        {
            Span<char> characters = stackalloc char[maximumStackCharacters];
            var written = StrictUtf8.GetChars(template, characters);
            return SpdxLicenseTemplateProgram.Compile(characters[..written], contained, strict);
        }

        var rented = ArrayPool<char>.Shared.Rent(characterCount);
        try
        {
            var written = StrictUtf8.GetChars(template, rented);
            return SpdxLicenseTemplateProgram.Compile(rented.AsSpan(0, written), contained, strict);
        }
        finally
        {
            ArrayPool<char>.Shared.Return(rented);
        }
    }

    private static bool ContainsAny(ReadOnlySpan<char> foldedText, string[] words)
    {
        foreach (var word in words)
        {
            if (foldedText.IndexOf(word) >= 0) return true;
        }

        return false;
    }

    private readonly record struct RequiredAnchors(string[] Primary, string[] Secondary, int RequiredLength, int RequiredUnmarkedLength);

    private sealed class TemplatePattern
    {
        private readonly string? template;
        private readonly int templateOffset;
        private readonly int templateLength;
        private readonly string[] secondaryAnchors;
        private SpdxLicenseTemplateProgram? program;
        private SpdxLicenseTemplateProgram? containedProgram;
        private SpdxLicenseTemplateProgram? strictProgram;
        private ulong[]? ownRuns;
        private ulong[]? requiredWords;
        private SpdxLicenseTextNotices.OptionalText? optionalText;
        private string[]? grants;

        public TemplatePattern(string licenseId, string template, RequiredAnchors anchors)
        {
            LicenseId = licenseId;
            this.template = template;
            secondaryAnchors = anchors.Secondary;
            RequiredLength = anchors.RequiredLength;
            RequiredUnmarkedLength = anchors.RequiredUnmarkedLength;
        }

        public TemplatePattern(string licenseId, int templateOffset, int templateLength, RequiredAnchors anchors)
        {
            LicenseId = licenseId;
            this.templateOffset = templateOffset;
            this.templateLength = templateLength;
            secondaryAnchors = anchors.Secondary;
            RequiredLength = anchors.RequiredLength;
            RequiredUnmarkedLength = anchors.RequiredUnmarkedLength;
        }

        public string LicenseId { get; }
        public int RequiredLength { get; }

        /// <summary>Gets the required length without the marks a document may write in another way.</summary>
        public int RequiredUnmarkedLength { get; }

        /// <summary>Gets the <c>-only</c> and <c>-or-later</c> identifiers of a GNU license text, or nothing for any other text.</summary>
        /// <remarks>
        /// The two differ in what the author grants, which the text does not state. Their templates still differ in
        /// the optional appendix, so a document can match one of them alone. The deprecated <c>GPL-2.0</c> and
        /// <c>GPL-2.0+</c> are the same two grants.
        /// </remarks>
        public string[] GetGrants(TemplatePattern[] patterns)
        {
            var current = Volatile.Read(ref grants);
            if (current is not null) return current;
            var created = FindGrants(patterns);
            return Interlocked.CompareExchange(ref grants, created, null) ?? created;
        }

        private string[] FindGrants(TemplatePattern[] patterns)
        {
            var text = LicenseId.EndsWith("-only", StringComparison.Ordinal) ? LicenseId[..^"-only".Length]
                : LicenseId.EndsWith("-or-later", StringComparison.Ordinal) ? LicenseId[..^"-or-later".Length]
                : LicenseId.TrimEnd('+');
            var only = text + "-only";
            var orLater = text + "-or-later";
            return Array.Exists(patterns, pattern => pattern.LicenseId == only) && Array.Exists(patterns, pattern => pattern.LicenseId == orLater)
                ? [only, orLater]
                : [];
        }

        /// <summary>Reads the template's words as <see cref="SpdxLicenseTemplateProgram.ReadWords"/> does.</summary>
        public void ReadWords(byte[]? templateBytes, bool acrossRules, List<ulong> words)
        {
            if (template is not null)
            {
                SpdxLicenseTemplateProgram.ReadWords(template, acrossRules, words);
                return;
            }

            var bytes = templateBytes!.AsSpan(templateOffset, templateLength);
            var rented = ArrayPool<char>.Shared.Rent(StrictUtf8.GetCharCount(bytes));
            try
            {
                SpdxLicenseTemplateProgram.ReadWords(rented.AsSpan(0, StrictUtf8.GetChars(bytes, rented)), acrossRules, words);
            }
            finally
            {
                ArrayPool<char>.Shared.Return(rented);
            }
        }

        /// <summary>Gets the words the template requires outside optional rules and variables, in order, read on first use.</summary>
        public ulong[] GetRequiredWords(byte[]? templateBytes)
        {
            var current = Volatile.Read(ref requiredWords);
            if (current is not null) return current;
            var words = new List<ulong>();
            SpdxLicenseTemplateProgram.ReadRequiredWords(template ?? StrictUtf8.GetString(templateBytes!.AsSpan(templateOffset, templateLength)), words);
            var created = words.ToArray();
            return Interlocked.CompareExchange(ref requiredWords, created, null) ?? created;
        }

        /// <summary>Gets the text the template marks as optional, read on first use.</summary>
        public SpdxLicenseTextNotices.OptionalText GetOptionalText(byte[]? templateBytes)
        {
            var current = Volatile.Read(ref optionalText);
            if (current is not null) return current;
            var created = SpdxLicenseTextNotices.CreateOptionalText(SpdxLicenseTemplateProgram.ReadOptionalText(template ?? StrictUtf8.GetString(templateBytes!.AsSpan(templateOffset, templateLength))));
            return Interlocked.CompareExchange(ref optionalText, created, null) ?? created;
        }

        /// <summary>Gets the runs of words that tie a document's words to this template, read on first use.</summary>
        public ulong[] GetOwnRuns(byte[]? templateBytes)
        {
            var current = Volatile.Read(ref ownRuns);
            if (current is not null) return current;
            var words = new List<ulong>();
            var created = SpdxLicenseTextPassages.CreateSet();
            var count = 0;
            ReadWords(templateBytes, acrossRules: true, words);
            SpdxLicenseTextPassages.AddRuns(CollectionsMarshal.AsSpan(words), SpdxLicenseTextPassages.OwnLength, ref created, ref count);
            return Interlocked.CompareExchange(ref ownRuns, created, null) ?? created;
        }

        /// <summary>Matches the document, or with <paramref name="contained"/> a part of it, against the template.</summary>
        public bool IsMatch(ReadOnlySpan<char> foldedText, byte[]? templateBytes, bool contained, out bool exhausted)
        {
            exhausted = false;
            if (secondaryAnchors.Length != 0 && !ContainsAny(foldedText, secondaryAnchors)) return false;
            return GetProgram(ref contained ? ref containedProgram : ref program, templateBytes, contained, strict: false)
                .IsMatch(foldedText, MaximumMatchWork, out exhausted, out _);
        }

        /// <summary>Matches a document folded for strict matching with only the differences the SPDX matching guidelines name.</summary>
        public bool IsStrictMatch(ReadOnlySpan<char> foldedText, byte[]? templateBytes)
            => GetProgram(ref strictProgram, templateBytes, contained: false, strict: true).IsMatch(foldedText, MaximumMatchWork, out _, out _);

        /// <summary>Gets a program that is compiled on first use.</summary>
        private SpdxLicenseTemplateProgram GetProgram(ref SpdxLicenseTemplateProgram? slot, byte[]? templateBytes, bool contained, bool strict)
        {
            var current = Volatile.Read(ref slot);
            if (current is null)
            {
                var created = template is not null
                    ? SpdxLicenseTemplateProgram.Compile(template, contained, strict)
                    : CompileUtf8(templateBytes!.AsSpan(templateOffset, templateLength), contained, strict);
                current = Interlocked.CompareExchange(ref slot, created, null) ?? created;
            }

            return current;
        }
    }
}

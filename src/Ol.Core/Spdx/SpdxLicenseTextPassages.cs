namespace Ol.Core.Spdx;

/// <summary>Finds text of another license in a document that one template already matched.</summary>
/// <remarks>
/// Many templates begin with a variable that accepts any 5,000 characters, written for a copyright notice.
/// It also accepts license terms. This type tells the two apart with the templates themselves: a run of
/// <see cref="PassageLength"/> consecutive words that some template has as its text, standing where the
/// matched template has no <see cref="OwnLength"/> consecutive words in common, is text of another license.
/// Words are compared folded and without the punctuation and whitespace between them.
/// </remarks>
internal static class SpdxLicenseTextPassages
{
    /// <summary>The number of consecutive words of a template that make a passage of its license.</summary>
    public const int PassageLength = 16;

    /// <summary>The number of consecutive words that tie document words to the matched template.</summary>
    public const int OwnLength = 5;

    private const ulong Multiplier = 0x9E3779B97F4A7C15;

    /// <summary>The distance between the runs every document is tested for.</summary>
    /// <remarks>A passage holds <c>PassageLength - OwnLength + 1</c> runs, so one of them starts at a multiple of that number.</remarks>
    private const int SampleDistance = PassageLength - OwnLength + 1;

    /// <summary>Adds the hash of every run of <paramref name="length"/> consecutive words in a template to a set.</summary>
    /// <param name="words">The hashes of the template's words in order, where zero ends a run.</param>
    /// <param name="length">The number of words in a run.</param>
    /// <param name="set">The set, which is replaced when it grows.</param>
    /// <param name="count">The number of runs in the set.</param>
    public static void AddRuns(ReadOnlySpan<ulong> words, int length, ref ulong[] set, ref int count)
    {
        var leaving = 1UL;
        for (var power = 0; power < length; power++) leaving *= Multiplier;
        var run = 0UL;
        var held = 0;
        for (var index = 0; index < words.Length; index++)
        {
            if (words[index] == 0)
            {
                run = 0;
                held = 0;
                continue;
            }

            // The run rolls: the new word enters, and the word that is now one too far back leaves.
            run = (run * Multiplier) + words[index];
            if (held == length) run -= words[index - length] * leaving;
            else held++;
            if (held == length) Add(ref set, ref count, run);
        }
    }

    /// <summary>Appends the hash of every word of a text, which need not be folded.</summary>
    public static void AddWords(ReadOnlySpan<char> text, List<ulong> words)
    {
        var index = 0;
        while (TryReadWord(text, ref index, out var word)) words.Add(word);
    }

    /// <summary>Creates an empty set of run hashes.</summary>
    /// <remarks>The set is an open-addressing table at most half full, in which zero marks a free slot.</remarks>
    public static ulong[] CreateSet() => new ulong[64];

    private static void Add(ref ulong[] set, ref int count, ulong run)
    {
        var stored = Stored(run);
        var slot = Slot(set, run);
        for (; set[slot] != 0; slot = (slot + 1) & (set.Length - 1))
        {
            if (set[slot] == stored) return;
        }

        set[slot] = stored;
        if (++count * 2 <= set.Length) return;
        var grown = new ulong[set.Length * 2];
        foreach (var value in set)
        {
            if (value == 0) continue;
            var target = Slot(grown, value);
            while (grown[target] != 0) target = (target + 1) & (grown.Length - 1);
            grown[target] = value;
        }

        set = grown;
    }

    private static bool Contains(ulong[] set, ulong run)
    {
        var stored = Stored(run);
        for (var slot = Slot(set, run); set[slot] != 0; slot = (slot + 1) & (set.Length - 1))
        {
            if (set[slot] == stored) return true;
        }

        return false;
    }

    private static ulong Stored(ulong run) => run == 0 ? 1 : run;

    private static int Slot(ulong[] set, ulong run) => (int)((Stored(run) * Multiplier) >> 40) & (set.Length - 1);

    /// <summary>Tests whether a document holds a passage of a license other than the one that matched it.</summary>
    /// <remarks>
    /// A word is explained when it belongs to a run of <see cref="OwnLength"/> words the matched template has.
    /// A passage is <see cref="PassageLength"/> consecutive unexplained words that some template has as a run.
    /// Such a passage always holds a run that starts at a multiple of <see cref="SampleDistance"/> words and
    /// that the matched template does not have, so only those runs are tested for every document, and the
    /// words around one that fails are examined exactly.
    /// </remarks>
    /// <param name="foldedText">The folded document.</param>
    /// <param name="wordBounds">The start and the end of every word of the document, in order.</param>
    /// <param name="own">The matched template's runs of <see cref="OwnLength"/> words, as <see cref="AddRuns"/> stores them.</param>
    /// <param name="passages">The source of every template's runs of <see cref="PassageLength"/> words, read only when the document has that many consecutive unexplained words.</param>
    /// <param name="extendsText">
    /// Whether the document holds no such passage, but reproduces the license's text and also holds
    /// <see cref="PassageLength"/> consecutive unexplained words that no template has. It reproduces the text when it
    /// holds at least half of the template's runs, where a run the document repeats counts once.
    /// </param>
    public static bool HoldsPassage(ReadOnlySpan<char> foldedText, ReadOnlySpan<int> wordBounds, ulong[] own, Func<ulong[]> passages, out bool extendsText)
    {
        extendsText = false;
        const int window = (2 * PassageLength) + OwnLength - 2;
        var count = wordBounds.Length / 2;
        Span<bool> explained = stackalloc bool[window];
        ulong[]? all = null;
        var ownSamples = 0;
        var holdsOtherWords = false;
        for (var sample = 0; sample + OwnLength <= count; sample += SampleDistance)
        {
            if (Contains(own, HashRun(foldedText, wordBounds, sample, OwnLength)))
            {
                ownSamples++;
                continue;
            }

            // Every passage that holds this run lies in these words.
            var first = Math.Max(0, sample - (PassageLength - OwnLength));
            var last = Math.Min(count, sample + PassageLength);
            var words = explained[..(last - first)];
            words.Clear();
            for (var start = Math.Max(0, first - OwnLength + 1); start < last && start + OwnLength <= count; start++)
            {
                if (start == sample || !Contains(own, HashRun(foldedText, wordBounds, start, OwnLength))) continue;
                for (var word = Math.Max(start, first); word < Math.Min(start + OwnLength, last); word++) words[word - first] = true;
            }

            var unexplained = 0;
            for (var word = first; word < last; word++)
            {
                unexplained = words[word - first] ? 0 : unexplained + 1;
                if (unexplained < PassageLength) continue;
                holdsOtherWords = true;
                all ??= passages();
                if (Contains(all, HashRun(foldedText, wordBounds, word + 1 - PassageLength, PassageLength))) return true;
            }
        }

        if (holdsOtherWords && ownSamples != 0)
        {
            var ownRuns = own.Length - own.AsSpan().Count(0UL);
            // The tested runs only estimate how much of the template the document holds, and count a repeated notice each time.
            extendsText = ownSamples * SampleDistance * 2 >= ownRuns && CountDistinctRuns(foldedText, wordBounds, own) * 2 >= ownRuns;
        }

        return false;
    }

    /// <summary>Counts the runs of <see cref="OwnLength"/> words of a set that a document holds, each of them once.</summary>
    private static int CountDistinctRuns(ReadOnlySpan<char> foldedText, ReadOnlySpan<int> wordBounds, ulong[] own)
    {
        var held = new HashSet<ulong>();
        for (var word = 0; word + OwnLength <= wordBounds.Length / 2; word++)
        {
            var run = HashRun(foldedText, wordBounds, word, OwnLength);
            if (Contains(own, run)) held.Add(run);
        }

        return held.Count;
    }

    private static ulong HashRun(ReadOnlySpan<char> foldedText, ReadOnlySpan<int> wordBounds, int first, int length)
    {
        var hash = 0UL;
        for (var word = first; word < first + length; word++)
        {
            hash = (hash * Multiplier) + HashWord(foldedText[wordBounds[word * 2]..wordBounds[(word * 2) + 1]]);
        }

        return hash;
    }

    /// <summary>Reads the next word of a text that need not be folded.</summary>
    private static bool TryReadWord(ReadOnlySpan<char> text, ref int index, out ulong word)
    {
        const int maximumStackCharacters = 64;
        while (index < text.Length && !SpdxLicenseTemplateProgram.IsWordPart(text[index])) index++;
        var start = index;
        while (index < text.Length && SpdxLicenseTemplateProgram.IsWordPart(text[index])) index++;
        var length = index - start;
        var folded = length <= maximumStackCharacters ? stackalloc char[maximumStackCharacters] : new char[length];
        for (var offset = 0; offset < length; offset++) folded[offset] = SpdxLicenseTemplateProgram.Fold(text[start + offset]);
        word = HashWord(folded[..length]);
        return length != 0;
    }

    /// <summary>Hashes the characters of a folded word to a value that is never zero.</summary>
    private static ulong HashWord(ReadOnlySpan<char> word)
    {
        var hash = 14695981039346656037;
        // Four characters at a time, so a word costs a few multiplications instead of one per character.
        for (; word.Length >= 4; word = word[4..])
        {
            hash = (hash ^ (word[0] | ((ulong)word[1] << 16) | ((ulong)word[2] << 32) | ((ulong)word[3] << 48))) * 1099511628211;
        }

        foreach (var character in word) hash = (hash ^ character) * 1099511628211;
        return hash == 0 ? 1 : hash;
    }
}

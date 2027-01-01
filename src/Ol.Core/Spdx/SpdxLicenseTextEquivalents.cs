using System.Collections.Frozen;

namespace Ol.Core.Spdx;

/// <summary>Holds the spellings that are equivalent and interchangeable.</summary>
/// <remarks>
/// All groups but the last two are the ones the SPDX matching guidelines declare: the words are the SPDX equivalent words list. The guidelines also make <c>http://</c> equal to
/// <c>https://</c>, and the copyright sign equal to <c>(c)</c>. A space in a form stands for any whitespace.
/// A template compiles each occurrence into the alternatives of its group, so documents are compared as
/// written and a variable's <c>match</c> expression sees the text it was written for.
/// </remarks>
internal static class SpdxLicenseTextEquivalents
{
    private static readonly string[][] Groups =
    [
        ["acknowledgement", "acknowledgment"], ["analog", "analogue"], ["and", "&"], ["analyze", "analyse"], ["artifact", "artefact"],
        ["authorization", "authorisation"], ["authorized", "authorised"], ["caliber", "calibre"], ["canceled", "cancelled"],
        ["capitalizations", "capitalisations"], ["catalog", "catalogue"], ["categorize", "categorise"], ["center", "centre"],
        ["copyright holder", "copyright owner"], ["emphasized", "emphasised"], ["favor", "favour"], ["favorite", "favourite"],
        ["fulfill", "fulfil"], ["fulfillment", "fulfilment"], ["initialize", "initialise"], ["judgement", "judgment"],
        ["labeling", "labelling"], ["labor", "labour"], ["license", "licence"], ["maximize", "maximise"],
        ["merchantability", "merchantibility"], ["modeled", "modelled"], ["modeling", "modelling"], ["noncommercial", "non-commercial"],
        ["offense", "offence"], ["optimize", "optimise"], ["organization", "organisation"], ["organize", "organise"],
        ["percent", "per cent"], ["practice", "practise"], ["program", "programme"], ["realize", "realise"], ["recognize", "recognise"],
        ["signaling", "signalling"], ["sublicense", "sub-license", "sub license"], ["utilization", "utilisation"], ["while", "whilst"],
        ["wilfull", "wilful"], ["http://", "https://"], ["(c)", "\u00a9"],
        // The list has no such entry and says that it is not exhaustive, so this group is this project's decision.
        ["noninfringement", "non-infringement", "non infringement"],
        // Copies of Apache-2.0 show one pair or the other in the appendix. Also this project's decision, and only in that sentence.
        ["[]", "{}"],
    ];

    /// <summary>The group of the brackets, which are equivalent only between <see cref="BeforeBrackets"/> and <see cref="AfterBrackets"/>.</summary>
    private static readonly int BracketGroup = Groups.Length - 1;

    // Folded, as literal text is compared. A space stands for any whitespace.
    private const string BeforeBrackets = "to apply the apache license to your work, attach the following boilerplate notice, with the fields enclosed by brackets \"";
    private const string AfterBrackets = "\" replaced with your own identifying information";

    /// <summary>The number of leading groups that the SPDX matching guidelines declare, which are the ones strict matching applies.</summary>
    private static readonly int GuidelineGroupCount = Groups.Length - 2;

    // Indexed by the first character of a form, so a template character that begins none costs one lookup.
    private static readonly FrozenDictionary<char, int[]> GroupsByFirstCharacter = CreateIndex();
    private static readonly FrozenDictionary<string, string[]> SelectingWords = CreateSelectingWords();

    /// <summary>Gets the words one of which every document contains that matches a template requiring the given word.</summary>
    /// <remarks>
    /// A template is selected by a word it requires. A document may write that word in another form of its
    /// group, so each form contributes its longest word. The result is empty when a form has no word long
    /// enough to select by, and then the word cannot select the template.
    /// </remarks>
    /// <param name="word">The folded word.</param>
    /// <param name="minimumLength">The shortest word that can select a template.</param>
    public static string[] GetSelectingWords(string word, int minimumLength)
    {
        if (!SelectingWords.TryGetValue(word, out var words)) return [word];
        return Array.TrueForAll(words, selecting => selecting.Length >= minimumLength) ? words : [];
    }

    /// <summary>Gets the forms of one group.</summary>
    public static string[] GetForms(int group) => Groups[group];

    /// <summary>Finds the form that literal template text spells at a position.</summary>
    /// <param name="literal">The literal text.</param>
    /// <param name="position">The position a form has to begin at.</param>
    /// <param name="startsTemplate">Whether the literal begins the template.</param>
    /// <param name="endsTemplate">Whether the literal ends the template.</param>
    /// <param name="strict">Whether only the groups of the SPDX matching guidelines count.</param>
    /// <param name="group">The group of the form.</param>
    /// <param name="length">The length of the text that spells the form.</param>
    public static bool TryFindAt(ReadOnlySpan<char> literal, int position, bool startsTemplate, bool endsTemplate, bool strict, out int group, out int length)
    {
        group = 0;
        length = 0;
        if (!GroupsByFirstCharacter.TryGetValue(SpdxLicenseTemplateProgram.Fold(literal[position]), out var candidates)) return false;
        foreach (var candidate in candidates)
        {
            var isGuideline = candidate < GuidelineGroupCount;
            if (strict && !isGuideline) continue;
            foreach (var form in Groups[candidate])
            {
                // Forms of one group that begin alike differ later, so the longest one that fits is the one written.
                var spelled = MeasureForm(literal, position, form);
                if (spelled <= length) continue;
                if (candidate == BracketGroup && !IsInAppendix(literal, position, spelled)) continue;
                // A rule beside the literal may accept the rest of a longer word, so the spelling is not known to be a whole one.
                if (!isGuideline
                    && (SpdxLicenseTemplateProgram.TouchesRuleBefore(literal, position, startsTemplate)
                        || SpdxLicenseTemplateProgram.TouchesRuleAfter(literal, position + spelled, endsTemplate))) continue;
                group = candidate;
                length = spelled;
            }
        }

        return length != 0;
    }

    /// <summary>Tests whether brackets stand in the sentence of the Apache-2.0 appendix that shows them.</summary>
    private static bool IsInAppendix(ReadOnlySpan<char> literal, int position, int length)
    {
        if (MeasureForm(literal, position + length, AfterBrackets) == 0) return false;
        var index = position;
        for (var expected = BeforeBrackets.Length - 1; expected >= 0; expected--)
        {
            if (BeforeBrackets[expected] == ' ')
            {
                var end = index;
                while (index > 0 && char.IsWhiteSpace(literal[index - 1])) index--;
                if (index == end) return false;
            }
            else if (index == 0 || SpdxLicenseTemplateProgram.Fold(literal[--index]) != BeforeBrackets[expected])
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Measures the text that spells a form as whole words, or returns zero.</summary>
    private static int MeasureForm(ReadOnlySpan<char> literal, int position, string form)
    {
        if (SpdxLicenseTemplateProgram.IsWordPart(form[0]) && position > 0 && SpdxLicenseTemplateProgram.IsWordPart(literal[position - 1])) return 0;
        var index = position;
        foreach (var expected in form)
        {
            if (expected == ' ')
            {
                var start = index;
                while (index < literal.Length && char.IsWhiteSpace(literal[index])) index++;
                if (index == start) return 0;
            }
            else if (index >= literal.Length || SpdxLicenseTemplateProgram.Fold(literal[index++]) != expected)
            {
                return 0;
            }
        }

        if (SpdxLicenseTemplateProgram.IsWordPart(form[^1]) && index < literal.Length && SpdxLicenseTemplateProgram.IsWordPart(literal[index])) return 0;
        return index - position;
    }

    private static FrozenDictionary<char, int[]> CreateIndex()
    {
        var index = new Dictionary<char, List<int>>();
        for (var group = 0; group < Groups.Length; group++)
        {
            foreach (var form in Groups[group])
            {
                if (!index.TryGetValue(form[0], out var groups)) index.Add(form[0], groups = []);
                if (!groups.Contains(group)) groups.Add(group);
            }
        }

        return index.ToFrozenDictionary(static pair => pair.Key, static pair => pair.Value.ToArray());
    }

    /// <summary>Maps every word of a form to the longest word of each form of the groups that have the word.</summary>
    private static FrozenDictionary<string, string[]> CreateSelectingWords()
    {
        var selecting = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var group in Groups)
        {
            var words = Array.ConvertAll(group, SplitWords);
            foreach (var formWords in words)
            {
                foreach (var word in formWords)
                {
                    if (!selecting.TryGetValue(word, out var longest)) selecting.Add(word, longest = new HashSet<string>(StringComparer.Ordinal));
                    // A form that has the word keeps it: the word may also stand alone, outside the group.
                    foreach (var other in words) longest.Add(Array.IndexOf(other, word) >= 0 ? word : other.MaxBy(static candidate => candidate.Length) ?? string.Empty);
                }
            }
        }

        return selecting.ToFrozenDictionary(static pair => pair.Key, static pair => pair.Value.ToArray(), StringComparer.Ordinal);
    }

    private static string[] SplitWords(string form)
    {
        var words = new List<string>();
        var start = 0;
        for (var index = 0; index <= form.Length; index++)
        {
            if (index < form.Length && SpdxLicenseTemplateProgram.IsWordPart(form[index])) continue;
            if (index > start) words.Add(form[start..index]);
            start = index + 1;
        }

        return [.. words];
    }
}

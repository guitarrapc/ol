using System.Buffers;
using System.Globalization;
using System.Text;

namespace Ol.Core.Spdx;

/// <summary>One SPDX license template compiled into operations over sets of document positions.</summary>
/// <remarks>
/// Every operation maps the positions reachable so far to the positions reachable after it, so all
/// alternatives advance together and nothing backtracks. The cost depends only on the template and the
/// document, which is what allows the bound to count work instead of elapsed time: the same bytes give
/// the same answer on an idle and on a saturated machine.
/// </remarks>
internal sealed class SpdxLicenseTemplateProgram
{
    /// <summary>The deepest nesting of optional rules, and of groups in one expression, a template may use.</summary>
    /// <remarks>Matching recurses once per level, and so does compiling a group, so unbounded nesting would overflow the stack.</remarks>
    public const int MaximumNestingDepth = 64;

    /// <summary>The folded character every quotation mark compares as.</summary>
    private const char FoldedQuote = '"';

    // Every template is read at startup, so classifying an ASCII character is a table lookup.
    private static readonly CharacterKind[] AsciiKinds = CreateAsciiKinds();

    private readonly string literals;
    private readonly Node root;

    private SpdxLicenseTemplateProgram(string literals, Node root)
    {
        this.literals = literals;
        this.root = root;
    }

    /// <summary>Compiles one template.</summary>
    /// <param name="template">The template.</param>
    /// <param name="contained">
    /// Whether the program accepts a document that holds the template's text anywhere, instead of one that is
    /// that text. The text must then be delimited by the document's edges or by characters that are not word
    /// characters, which is what lets the words found by <see cref="FindRequiredWords"/> select it.
    /// </param>
    /// <param name="strict">Whether only the differences the SPDX matching guidelines name are accepted.</param>
    /// <param name="licenseId">The license of the template, which selects how its copyright notice is read.</param>
    public static SpdxLicenseTemplateProgram Compile(ReadOnlySpan<char> template, bool contained = false, bool strict = false, string licenseId = "")
    {
        var literals = new StringBuilder(template.Length);
        var scopes = new Stack<List<Node>>();
        var nodes = new List<Node>();
        if (contained) nodes.Add(ParseExpression(@"(.*\W)?", literals));
        nodes.Add(Node.Run(CharacterClass.Whitespace, 0));
        var reader = new TemplateReader(template, strict, licenseId);
        while (reader.Read())
        {
            switch (reader.Kind)
            {
                case PartKind.Literal:
                    AddLiteral(nodes, literals, reader.Text, reader.StartsTemplate, reader.EndsTemplate, strict);
                    if (reader.EndsWithOmittablePeriod)
                    {
                        nodes.Add(Node.Run(CharacterClass.Whitespace, 0));
                        nodes.Add(ParseExpression(@"\.?", literals));
                    }

                    break;
                case PartKind.BeginOptional:
                    scopes.Push(nodes);
                    nodes = [];
                    break;
                case PartKind.EndOptional:
                    var optional = Node.Repeat(Node.Sequence([.. nodes]), 0, 1);
                    nodes = scopes.Pop();
                    nodes.Add(optional);
                    break;
                default:
                    nodes.Add(ParseExpression(ReadVariableMatch(reader.Text), literals));
                    break;
            }
        }

        nodes.Add(Node.Run(CharacterClass.Whitespace, 0));
        if (contained) nodes.Add(ParseExpression(@"(\W.*)?", literals));
        return new SpdxLicenseTemplateProgram(literals.ToString(), Node.Sequence([.. nodes]));
    }

    /// <summary>Validates a template and finds the two longest words every matching document contains as whole words.</summary>
    /// <remarks>
    /// A caller may skip a template whose word is absent from a document. That is sound only because this
    /// method reads the template through the same reader and tokenizer as <see cref="Compile"/>: a word
    /// qualifies when the compiled program requires its characters and requires a non-word character, or
    /// an edge of the document, on both sides. Whitespace beside a rule is optional, so a word there can
    /// join the text of a variable or of an optional rule and does not qualify.
    /// </remarks>
    /// <param name="template">The template.</param>
    /// <param name="longest">The longest such word, folded, or an empty string when none has four characters.</param>
    /// <param name="second">The longest such word that differs from <paramref name="longest"/>, folded, or an empty string.</param>
    /// <param name="requiredLength">The <see cref="CountText">text</see> the template requires outside optional rules and variables.</param>
    /// <param name="strict">Whether the words are the ones a strictly compiled template requires.</param>
    /// <param name="licenseId">The license of the template, as given to <see cref="Compile"/>.</param>
    /// <exception cref="ArgumentException">The template is malformed or uses unsupported syntax.</exception>
    public static void FindRequiredWords(ReadOnlySpan<char> template, out string longest, out string second, out int requiredLength, bool strict = false, string licenseId = "")
    {
        ReadOnlySpan<char> best = default;
        ReadOnlySpan<char> runnerUp = default;
        requiredLength = 0;
        var reader = new TemplateReader(template, strict, licenseId);
        while (reader.Read())
        {
            if (reader.Kind == PartKind.Variable)
            {
                ValidateVariable(reader.Text);
            }
            else if (reader.Kind == PartKind.Literal && reader.OptionalDepth == 0)
            {
                requiredLength += CountText(reader.Text);
                ConsiderWords(reader.Text, reader.StartsTemplate, reader.EndsTemplate, ref best, ref runnerUp);
            }
        }

        longest = best.Length >= 4 ? FoldToString(best) : string.Empty;
        second = runnerUp.Length >= 4 ? FoldToString(runnerUp) : string.Empty;
    }

    /// <summary>Reads the words of a template in order as <see cref="SpdxLicenseTextPassages"/> hashes them.</summary>
    /// <param name="template">The template.</param>
    /// <param name="acrossRules">
    /// Whether the words continue across rules, with a variable read as its <c>original</c> text. Otherwise
    /// every rule adds a zero, which ends a run of words, so that a run is text the template states itself.
    /// </param>
    /// <param name="words">The list that receives the word hashes.</param>
    /// <param name="licenseId">The license of the template, as given to <see cref="Compile"/>.</param>
    public static void ReadWords(ReadOnlySpan<char> template, bool acrossRules, List<ulong> words, string licenseId = "")
    {
        // Strictness changes marks and spellings, not which words a template has.
        var reader = new TemplateReader(template, strict: false, licenseId);
        while (reader.Read())
        {
            if (reader.Kind == PartKind.Literal) SpdxLicenseTextPassages.AddWords(reader.Text, words);
            else if (!acrossRules) words.Add(0);
            else if (reader.Kind == PartKind.Variable) SpdxLicenseTextPassages.AddWords(ReadVariableOriginal(reader.Text), words);
        }
    }

    /// <summary>Reads the example text of a variable rule, or nothing when the rule has none.</summary>
    private static ReadOnlySpan<char> ReadVariableOriginal(ReadOnlySpan<char> rule)
    {
        const string marker = ";original=\"";
        var start = rule.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0) return default;
        var text = rule[(start + marker.Length)..];
        var end = text.IndexOf("\";", StringComparison.Ordinal);
        return end < 0 ? default : text[..end];
    }

    private static void ConsiderWords(ReadOnlySpan<char> literal, bool startsTemplate, bool endsTemplate, ref ReadOnlySpan<char> best, ref ReadOnlySpan<char> runnerUp)
    {
        var tokens = new LiteralTokenizer(literal);
        // A word is no longer than its token, so only a token longer than the words already found is examined.
        while (tokens.ReadText(Math.Max(4, runnerUp.Length + 1)))
        {
            var text = literal.Slice(tokens.Start, tokens.Length);
            var boundedBefore = startsTemplate || tokens.HasRequiredBefore;
            var boundedAfter = endsTemplate || tokens.HasRequiredAfter;
            var wordStart = 0;
            for (var index = 0; index <= text.Length; index++)
            {
                if (index < text.Length && IsWordPart(text[index])) continue;
                var word = text[wordStart..index];
                // Inside the token the neighbors are required characters that are not part of a word.
                if ((wordStart > 0 || boundedBefore) && (index < text.Length || boundedAfter))
                {
                    if (word.Length > best.Length)
                    {
                        runnerUp = best;
                        best = word;
                    }
                    else if (word.Length > runnerUp.Length && !word.Equals(best, StringComparison.OrdinalIgnoreCase))
                    {
                        runnerUp = word;
                    }
                }

                wordStart = index + 1;
            }
        }
    }

    /// <summary>Counts the characters of a text other than spaces, tabs and line breaks.</summary>
    /// <remarks>Line wrapping differs between a template and a document, so those characters say nothing about how much text there is.</remarks>
    public static int CountText(ReadOnlySpan<char> text)
        => text.Length - text.Count(' ') - text.Count('\n') - text.Count('\r') - text.Count('\t');

    /// <summary>Measures the text a template requires outside optional rules and variables.</summary>
    /// <remarks>It reads the spellings and the quotation marks that <see cref="Compile"/> compiles, so no match consumes less than it reports.</remarks>
    /// <param name="template">The template.</param>
    /// <param name="strict">Whether the template is compiled strictly.</param>
    /// <param name="licenseId">The license of the template, as given to <see cref="Compile"/>.</param>
    public static SpdxLicenseRequiredText MeasureRequiredText(ReadOnlySpan<char> template, bool strict, string licenseId)
    {
        var fixedLength = 0;
        var spellings = new List<SpdxRequiredSpelling>();
        var reader = new TemplateReader(template, strict, licenseId);
        while (reader.Read())
        {
            if (reader.Kind != PartKind.Literal || reader.OptionalDepth != 0) continue;
            var literal = reader.Text;
            var previous = CharacterKind.Whitespace;
            for (var position = 0; position < literal.Length;)
            {
                if (SpdxLicenseTextEquivalents.TryFindAt(literal, position, strict, out var group, out var length))
                {
                    var index = spellings.FindIndex(spelling => spelling.Group == group);
                    if (index < 0) spellings.Add(new SpdxRequiredSpelling(group, 1));
                    else spellings[index] = spellings[index] with { Count = spellings[index].Count + 1 };
                    position += length;
                    previous = CharacterKind.Other;
                    continue;
                }

                var kind = Classify(literal[position++]);
                if (kind != CharacterKind.Whitespace && (kind != CharacterKind.Quotation || previous != CharacterKind.Quotation)) fixedLength++;
                previous = kind;
            }
        }

        return new SpdxLicenseRequiredText(fixedLength, [.. spellings]);
    }

    /// <summary>Tests whether a character continues a word of the folded document.</summary>
    public static bool IsWordPart(char value) => Classify(value) == CharacterKind.Word;

    /// <summary>Classifies one character of a template literal or of a document, folded or not.</summary>
    private static CharacterKind Classify(char value) => value < 128 ? AsciiKinds[value] : ClassifyUncached(value);

    private static CharacterKind ClassifyUncached(char value)
        => char.IsWhiteSpace(value) ? CharacterKind.Whitespace
            : Fold(value) == FoldedQuote ? CharacterKind.Quotation
            : char.IsLetterOrDigit(Fold(value)) ? CharacterKind.Word
            : CharacterKind.Other;

    private static CharacterKind[] CreateAsciiKinds()
    {
        var kinds = new CharacterKind[128];
        for (var value = 0; value < kinds.Length; value++) kinds[value] = ClassifyUncached((char)value);
        return kinds;
    }

    private static string FoldToString(ReadOnlySpan<char> text)
    {
        var folded = new char[text.Length];
        Fold(text, folded);
        return new string(folded);
    }

    /// <summary>Validates one variable rule without retaining its compiled form.</summary>
    /// <exception cref="ArgumentException">The rule has no match expression, or uses syntax this matcher does not support.</exception>
    public static void ValidateVariable(ReadOnlySpan<char> rule)
    {
        var expression = ReadVariableMatch(rule);
        var position = 1;
        // A lone quantified wildcard needs no nodes to be validated, which keeps startup from allocating for it.
        if (expression.Length > 1 && expression[0] == '.'
            && TryReadQuantifier(expression, ref position, out _, out _)
            && position == expression.Length) return;
        _ = ParseExpression(expression, new StringBuilder());
    }

    /// <summary>Writes the case-, quotation-, dash- and presentation-insensitive form of a document that programs compare against.</summary>
    /// <remarks>The result keeps one character per input character. The SPDX matching guidelines treat every variation of quotation marks as equivalent, and every variation of a dash. <see cref="SpdxLicenseTextPresentation"/> decides which marks are not text.</remarks>
    public static void Fold(ReadOnlySpan<char> text, Span<char> destination, bool strict = false)
    {
        for (var index = 0; index < text.Length; index++) destination[index] = Fold(text[index]);
        SpdxLicenseTextPresentation.EraseDocumentMarks(destination[..text.Length], strict);
    }

    /// <summary>Matches a complete document already converted by <see cref="Fold(ReadOnlySpan{char}, Span{char})"/>.</summary>
    /// <param name="foldedText">The folded document.</param>
    /// <param name="workLimit">The number of character and position steps this match may spend.</param>
    /// <param name="exhausted">Whether the match spent more than the limit, in which case it reports no match.</param>
    /// <param name="work">The number of steps spent.</param>
    public bool IsMatch(ReadOnlySpan<char> foldedText, long workLimit, out bool exhausted, out long work)
    {
        using var matcher = new Matcher(foldedText, literals, workLimit);
        var matched = matcher.Match(in root);
        exhausted = matcher.Exhausted;
        work = matcher.Work;
        return matched && !exhausted;
    }

    /// <summary>Folds one character as <see cref="Fold(ReadOnlySpan{char}, Span{char})"/> does.</summary>
    public static char Fold(char value)
    {
        if (value < 128) return value is >= 'A' and <= 'Z' ? (char)(value | 0x20) : value is '\'' or '`' ? FoldedQuote : value;
        if (value is '\u00b4' or '\u00ab' or '\u00bb' or (>= '\u2018' and <= '\u201f') or '\u2039' or '\u203a') return FoldedQuote;
        return value is (>= '\u2010' and <= '\u2015') or '\u2212' ? '-' : char.ToLowerInvariant(value);
    }

    /// <summary>Compiles literal template text with SPDX's whitespace- and quotation-insensitive comparison.</summary>
    private static void AddLiteral(List<Node> nodes, StringBuilder literals, ReadOnlySpan<char> literal, bool startsTemplate, bool endsTemplate, bool strict)
    {
        var start = 0;
        for (var position = 0; position < literal.Length;)
        {
            if (!SpdxLicenseTextEquivalents.TryFindAt(literal, position, strict, out var group, out var length))
            {
                position++;
                continue;
            }

            AddLiteral(nodes, literals, literal, start, position, startsTemplate, endsTemplate, strict);
            nodes.Add(CreateEquivalent(group, literals));
            position += length;
            start = position;
        }

        AddLiteral(nodes, literals, literal, start, literal.Length, startsTemplate, endsTemplate, strict);
    }

    /// <summary>Compiles one spelling into the alternatives the SPDX matching guidelines make equivalent to it.</summary>
    private static Node CreateEquivalent(int group, StringBuilder literals)
    {
        var forms = SpdxLicenseTextEquivalents.GetForms(group);
        var branches = new Node[forms.Length];
        for (var index = 0; index < forms.Length; index++)
        {
            var words = forms[index].Split(' ');
            var nodes = new Node[(words.Length * 2) - 1];
            for (var word = 0; word < words.Length; word++)
            {
                if (word != 0) nodes[(word * 2) - 1] = Node.Run(CharacterClass.Whitespace, 1);
                nodes[word * 2] = Node.Text(literals.Length, words[word].Length);
                literals.Append(words[word]);
            }

            branches[index] = nodes.Length == 1 ? nodes[0] : Node.Sequence(nodes);
        }

        return Node.Equivalent(group, branches);
    }

    /// <summary>Compiles a part of a literal, reading the characters beside the part to decide which whitespace is required.</summary>
    private static void AddLiteral(List<Node> nodes, StringBuilder literals, ReadOnlySpan<char> literal, int start, int end, bool startsTemplate, bool endsTemplate, bool strict)
    {
        var tokens = new LiteralTokenizer(literal, start, end);
        while (tokens.Read())
        {
            switch (tokens.Kind)
            {
                case TokenKind.Whitespace:
                    nodes.Add(Node.Run(CharacterClass.Whitespace, tokens.Required ? 1 : 0));
                    break;
                case TokenKind.Quotation:
                    // Inside a word the mark is an apostrophe, which emphasis does not replace. A rule beside the
                    // literal may accept a word, so the mark quotes only when the literal itself shows its outer side.
                    var next = tokens.Start + tokens.Length;
                    var quotes = (tokens.Start == 0 ? startsTemplate : !IsWordPart(literal[tokens.Start - 1]))
                        || (next == literal.Length ? endsTemplate : !IsWordPart(literal[next]));
                    nodes.Add(Node.Run(strict || !quotes ? CharacterClass.Quotation : CharacterClass.QuotationOrEmphasis, 1));
                    break;
                default:
                    var offset = literals.Length;
                    foreach (var value in literal.Slice(tokens.Start, tokens.Length)) literals.Append(Fold(value));
                    nodes.Add(Node.Text(offset, tokens.Length));
                    break;
            }
        }
    }

    private static ReadOnlySpan<char> ReadVariableMatch(ReadOnlySpan<char> rule)
    {
        const string marker = "match=\"";
        var start = -1;
        for (var search = 0; search < rule.Length;)
        {
            var found = rule[search..].IndexOf(marker, StringComparison.Ordinal);
            if (found < 0) break;
            search += found + marker.Length;
            // The attribute follows a separator, so one whose name merely ends in "match" is not read as the expression.
            var before = rule[..(search - marker.Length)].TrimEnd();
            if (before.Length == 0 || before[^1] != ';') continue;
            if (start >= 0) throw new ArgumentException("SPDX variable rule has more than one match expression.", nameof(rule));
            start = search;
        }

        if (start < 0) throw new ArgumentException("SPDX variable rule has no match expression.", nameof(rule));
        for (var i = start; i < rule.Length; i++)
        {
            if (rule[i] != '"') continue;
            var backslashes = 0;
            for (var j = i - 1; j >= start && rule[j] == '\\'; j--) backslashes++;
            if ((backslashes & 1) == 0) return rule[start..i];
        }

        throw new ArgumentException("SPDX variable rule contains an unterminated match expression.", nameof(rule));
    }

    /// <summary>Compiles the regular-expression subset SPDX templates use in <c>match</c>.</summary>
    /// <remarks>
    /// Supports literals, escapes, <c>.</c>, character classes, groups, alternation, and quantifiers.
    /// Anchors, look-around, and backreferences are rejected rather than approximated.
    /// </remarks>
    private static Node ParseExpression(ReadOnlySpan<char> expression, StringBuilder literals)
    {
        var position = 0;
        var node = ParseAlternation(expression, ref position, literals, 0);
        if (position != expression.Length) throw UnsupportedExpression();
        return node;
    }

    private static Node ParseAlternation(ReadOnlySpan<char> expression, ref int position, StringBuilder literals, int depth)
    {
        var branches = new List<Node> { ParseSequence(expression, ref position, literals, depth) };
        while (position < expression.Length && expression[position] == '|')
        {
            position++;
            branches.Add(ParseSequence(expression, ref position, literals, depth));
        }

        return branches.Count == 1 ? branches[0] : Node.Alternation([.. branches]);
    }

    private static Node ParseSequence(ReadOnlySpan<char> expression, ref int position, StringBuilder literals, int depth)
    {
        var nodes = new List<Node>();
        while (position < expression.Length && expression[position] is not ('|' or ')'))
        {
            var atom = ParseAtom(expression, ref position, literals, depth);
            if (TryReadQuantifier(expression, ref position, out var minimum, out var maximum))
            {
                nodes.Add(atom.Kind switch
                {
                    NodeKind.Any => Node.Any(minimum, maximum),
                    NodeKind.Class when minimum <= 1 && maximum == int.MaxValue => Node.Run(atom.Class!, minimum),
                    _ => Node.Repeat(atom, minimum, maximum),
                });
            }
            else if (atom.Kind == NodeKind.Text && nodes.Count != 0
                && nodes[^1] is { Kind: NodeKind.Text } previous
                && previous.First + previous.Second == atom.First)
            {
                nodes[^1] = Node.Text(previous.First, previous.Second + atom.Second);
            }
            else
            {
                nodes.Add(atom);
            }
        }

        return nodes.Count == 1 ? nodes[0] : Node.Sequence([.. nodes]);
    }

    private static Node ParseAtom(ReadOnlySpan<char> expression, ref int position, StringBuilder literals, int depth)
    {
        var value = expression[position++];
        switch (value)
        {
            case '.':
                return Node.Any(1, 1);
            case '[':
                return Node.OneOf(ParseClass(expression, ref position));
            case '(':
                if (position < expression.Length && expression[position] == '?')
                {
                    if (!expression[position..].StartsWith("?:", StringComparison.Ordinal)) throw UnsupportedExpression();
                    position += 2;
                }

                if (depth >= MaximumNestingDepth) throw UnsupportedExpression();
                var group = ParseAlternation(expression, ref position, literals, depth + 1);
                if (position >= expression.Length || expression[position] != ')') throw UnsupportedExpression();
                position++;
                // A group stays one unit: a later literal must not merge into it, and an outer quantifier
                // must repeat it rather than replace the bounds of a wildcard inside it.
                return group.Kind is NodeKind.Text or NodeKind.Any ? Node.Sequence([group]) : group;
            case '\\':
                if (TryReadEscape(expression, ref position, out value, out var category))
                {
                    if (value is '<' or '\'' && IsBackreferenceBody(expression[position..], value == '<' ? '>' : '\'')) throw UnsupportedExpression();
                    break;
                }

                return Node.OneOf(new CharacterClass([new CharacterRange('\0', '\0', category)], negated: false));
            case '^' or '$' or '*' or '+' or '?':
            case '{' when BoundedQuantifierLength(expression[(position - 1)..]) != 0:
                throw UnsupportedExpression();
        }

        literals.Append(Fold(value));
        return Node.Text(literals.Length - 1, 1);
    }

    /// <summary>Reads the character after a backslash as either a literal character or a class category.</summary>
    /// <returns><see langword="true" /> for a literal character, and <see langword="false" /> for a category.</returns>
    private static bool TryReadEscape(ReadOnlySpan<char> expression, ref int position, out char value, out char category)
    {
        if (position >= expression.Length) throw UnsupportedExpression();
        value = expression[position++];
        category = '\0';
        switch (value)
        {
            case 's' or 'S' or 'd' or 'D' or 'w' or 'W':
                category = value;
                return false;
            case 'n': value = '\n'; return true;
            case 'r': value = '\r'; return true;
            case 't': value = '\t'; return true;
            case 'f': value = '\f'; return true;
            case 'v': value = '\v'; return true;
        }

        // An escaped word character or joiner is either an escape this matcher does not implement or an error in .NET.
        if (IsNameCharacter(value)) throw UnsupportedExpression();
        return true;
    }

    /// <summary>Reports whether the text after an escaped delimiter is a group number or name closed by the other delimiter.</summary>
    /// <remarks>Outside a class that spells a backreference. A number followed by anything but the delimiter stays literal text.</remarks>
    private static bool IsBackreferenceBody(ReadOnlySpan<char> expression, char close)
    {
        var end = 0;
        if (expression.Length != 0 && expression[0] is >= '1' and <= '9')
        {
            while (end < expression.Length && char.IsAsciiDigit(expression[end])) end++;
        }
        else
        {
            while (end < expression.Length && IsNameCharacter(expression[end])) end++;
        }

        return end != 0 && end < expression.Length && expression[end] == close;
    }

    private static bool IsNameCharacter(char value) => IsWordCharacter(value) || value is '\u200c' or '\u200d';

    private static CharacterClass ParseClass(ReadOnlySpan<char> expression, ref int position)
    {
        var ranges = new List<CharacterRange>();
        var negated = position < expression.Length && expression[position] == '^';
        if (negated) position++;
        var first = true;
        while (true)
        {
            if (position >= expression.Length) throw UnsupportedExpression();
            var low = expression[position++];
            if (low == ']' && !first) return new CharacterClass([.. ranges], negated);
            // Class subtraction and POSIX-style names would otherwise read as literal brackets.
            if (position < expression.Length
                && ((low == '-' && !first && expression[position] == '[') || (low == '[' && expression[position] == ':'))) throw UnsupportedExpression();
            first = false;
            var escaped = low == '\\';
            if (escaped && !TryReadEscape(expression, ref position, out low, out var category))
            {
                ranges.Add(new CharacterRange('\0', '\0', category));
                continue;
            }

            // .NET never starts a range at an escaped hyphen.
            if ((escaped && low == '-') || position + 1 >= expression.Length || expression[position] != '-' || expression[position + 1] == ']')
            {
                ranges.Add(new CharacterRange(low, low, '\0'));
                continue;
            }

            position++;
            var high = expression[position++];
            if (high == '[' || (high == '\\' && !TryReadEscape(expression, ref position, out high, out _)) || high < low) throw UnsupportedExpression();
            ranges.Add(new CharacterRange(low, high, '\0'));
        }
    }

    /// <summary>Reads an optional quantifier. Laziness selects which match is found, never whether one exists, so it is ignored.</summary>
    private static bool TryReadQuantifier(ReadOnlySpan<char> expression, ref int position, out int minimum, out int maximum)
    {
        minimum = 0;
        maximum = int.MaxValue;
        if (position >= expression.Length) return false;
        switch (expression[position])
        {
            case '*':
                position++;
                break;
            case '+':
                minimum = 1;
                position++;
                break;
            case '?':
                maximum = 1;
                position++;
                break;
            case '{':
                // Braces that do not spell a quantifier are literal. A quantifier whose bounds do not fit is an error.
                var length = BoundedQuantifierLength(expression[position..]);
                if (length == 0) return false;
                var bounds = expression.Slice(position + 1, length - 2);
                var comma = bounds.IndexOf(',');
                if (!int.TryParse(comma < 0 ? bounds : bounds[..comma], NumberStyles.None, null, out minimum)) throw UnsupportedExpression();
                if (comma < 0) maximum = minimum;
                else if (comma + 1 < bounds.Length && !int.TryParse(bounds[(comma + 1)..], NumberStyles.None, null, out maximum)) throw UnsupportedExpression();
                if (maximum < minimum) throw UnsupportedExpression();
                position += length;
                break;
            default:
                return false;
        }

        if (position < expression.Length && expression[position] == '?') position++;
        return true;
    }

    /// <summary>Measures a leading <c>{n}</c>, <c>{n,}</c>, or <c>{n,m}</c>, or returns zero when the brace is literal.</summary>
    private static int BoundedQuantifierLength(ReadOnlySpan<char> expression)
    {
        var index = 1;
        while (index < expression.Length && char.IsAsciiDigit(expression[index])) index++;
        if (index == 1) return 0;
        if (index < expression.Length && expression[index] == ',')
        {
            index++;
            while (index < expression.Length && char.IsAsciiDigit(expression[index])) index++;
        }

        return index < expression.Length && expression[index] == '}' ? index + 1 : 0;
    }

    /// <summary>Tests the Unicode categories .NET regular expressions define as <c>\w</c>.</summary>
    private static bool IsWordCharacter(char value) => char.GetUnicodeCategory(value) is
        UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter
        or UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter or UnicodeCategory.NonSpacingMark
        or UnicodeCategory.DecimalDigitNumber or UnicodeCategory.ConnectorPunctuation;

    private static ArgumentException UnsupportedExpression()
        => new("SPDX variable rule contains an unsupported match expression.");

    private enum NodeKind : byte
    {
        /// <summary>Consumes one exact folded literal.</summary>
        Text,

        /// <summary>Consumes between a minimum and a maximum number of arbitrary characters.</summary>
        Any,

        /// <summary>Consumes one character of a class.</summary>
        Class,

        /// <summary>Consumes any number of characters of a class, from a minimum of zero or one.</summary>
        Run,
        Sequence,
        Alternation,
        Repeat,
    }

    /// <summary>One operation. <c>First</c> and <c>Second</c> are offset and length for text, and minimum and maximum otherwise.</summary>
    private readonly record struct Node(NodeKind Kind, int First, int Second, CharacterClass? Class, Node[]? Children)
    {
        public static Node Text(int offset, int length) => new(NodeKind.Text, offset, length, null, null);
        public static Node Any(int minimum, int maximum) => new(NodeKind.Any, minimum, maximum, null, null);
        public static Node OneOf(CharacterClass value) => new(NodeKind.Class, 1, 1, value, null);
        public static Node Run(CharacterClass value, int minimum) => new(NodeKind.Run, minimum, int.MaxValue, value, null);
        public static Node Sequence(Node[] children) => new(NodeKind.Sequence, 0, 0, null, children);
        public static Node Alternation(Node[] children) => new(NodeKind.Alternation, 0, 0, null, children);

        /// <summary>An alternation of the forms of one equivalent spelling, whose group is <c>First</c> minus one.</summary>
        public static Node Equivalent(int group, Node[] children) => new(NodeKind.Alternation, group + 1, 0, null, children);
        public static Node Repeat(Node child, int minimum, int maximum) => new(NodeKind.Repeat, minimum, maximum, null, [child]);
    }

    private enum PartKind : byte
    {
        Literal,
        BeginOptional,
        EndOptional,
        Variable,
    }

    /// <summary>Reads a template as literal text and rules.</summary>
    /// <remarks>Compiling and anchor selection both read through this type, so they cannot divide a template differently.</remarks>
    private ref struct TemplateReader(ReadOnlySpan<char> template, bool strict, string licenseId)
    {
        /// <summary>The copyright notice that the <c>WTFPL</c> template states as text of the license.</summary>
        /// <remarks>
        /// The SPDX matching guidelines ignore copyright notices, and a template marks one with a variable.
        /// This template does not, so the notice is read as the variable below. It accepts the form of a notice
        /// and not any line, because a line may also state terms: a year is required, a name has at most four
        /// words, and nothing but the address may follow a period or a comma of the name. Its spaces are written out, because
        /// a wildcard would accept every line break other than a line feed.
        /// </remarks>
        private const string UnmarkedNoticeLicenseId = "WTFPL";
        private const string UnmarkedNotice = "Copyright (C) 2004 Sam Hocevar <sam@hocevar.net>";
        private const string NoticeYears = @"[0-9]{4}([ \t]*[,-][ \t]*([0-9]{2,4}|present))*,?";
        private const string NoticeSpace = @"[ \t]+";
        private const string NoticeInitial = @"\w\." + NoticeSpace;
        private const string NoticeWord = @"(\w+([&'-]\w+)*|&)";
        // Only an initial before the first or the last word may have a period inside a name. Any other word with
        // a period ends the notice, so that "Doe. No resale" and "Inc. No resale" are not read as names.
        private const string NoticeName = "(" + NoticeWord + "(" + NoticeSpace + NoticeWord + "){0,3}"
            + "|" + NoticeInitial + NoticeWord + "(" + NoticeSpace + NoticeWord + "){0,2}"
            + "|" + NoticeInitial + NoticeInitial + NoticeWord + "(" + NoticeSpace + NoticeWord + ")?"
            + "|" + NoticeWord + NoticeSpace + NoticeInitial + NoticeWord + ")" + @"(,[ \t]*\w{1,4}\.|\.)?";
        private const string UnmarkedNoticeRule = @"var;name=""copyright"";original=""" + UnmarkedNotice
            + @""";match=""Copyright([ \t]*(\(c\)|" + "\u00a9" + @"))?[ \t]*" + NoticeYears + @"[ \t]+(by[ \t]+)?" + NoticeName + @"([ \t]*<[^<>\s]{1,100}>)?""";

        private readonly ReadOnlySpan<char> template = template;
        private readonly bool strict = strict;
        private readonly bool hasUnmarkedNotice = licenseId == UnmarkedNoticeLicenseId;
        private int position;

        public PartKind Kind { get; private set; }

        /// <summary>Gets the literal text without its presentation marks, or the body of a variable rule.</summary>
        public ReadOnlySpan<char> Text { get; private set; }

        /// <summary>Gets the number of optional rules open around the current part.</summary>
        public int OptionalDepth { get; private set; }

        /// <summary>Gets whether the current literal begins the template.</summary>
        public bool StartsTemplate { get; private set; }

        /// <summary>Gets whether the current literal ends the template.</summary>
        public bool EndsTemplate { get; private set; }

        /// <summary>Gets whether the current literal was followed by a period that ends the template and may be missing.</summary>
        /// <remarks>
        /// The SPDX matching guidelines compare punctuation because it can change the meaning of a sentence.
        /// Nothing follows this period, so it separates nothing. Strict matching requires it all the same.
        /// </remarks>
        public bool EndsWithOmittablePeriod { get; private set; }

        public bool Read()
        {
            if (position >= template.Length)
            {
                if (OptionalDepth != 0) throw new ArgumentException("SPDX license template contains an unclosed optional rule.");
                return false;
            }

            var ruleStart = template[position..].IndexOf("<<", StringComparison.Ordinal);
            // "<<<" is a literal "<" followed by a rule.
            var literalLength = ruleStart < 0 ? template.Length - position
                : ruleStart != 0 ? ruleStart
                : position + 2 < template.Length && template[position + 2] == '<' ? 1 : 0;
            if (literalLength != 0)
            {
                var notice = hasUnmarkedNotice ? template.Slice(position, literalLength).IndexOf(UnmarkedNotice) : -1;
                if (notice == 0)
                {
                    Kind = PartKind.Variable;
                    Text = UnmarkedNoticeRule;
                    position += UnmarkedNotice.Length;
                    return true;
                }

                if (notice > 0) literalLength = notice;
                Kind = PartKind.Literal;
                Text = SpdxLicenseTextPresentation.EraseTemplateMarks(template.Slice(position, literalLength), strict);
                StartsTemplate = position == 0;
                position += literalLength;
                EndsTemplate = position == template.Length;
                var trimmed = EndsTemplate && !strict ? Text.TrimEnd() : default;
                EndsWithOmittablePeriod = trimmed.EndsWith('.') && !trimmed.EndsWith("..");
                if (EndsWithOmittablePeriod) Text = trimmed[..^1];
                return true;
            }

            var ruleLength = template[(position + 2)..].IndexOf(">>", StringComparison.Ordinal);
            if (ruleLength < 0) throw new ArgumentException("SPDX license template contains an unterminated rule.");
            var rule = template.Slice(position + 2, ruleLength).Trim();
            position += ruleLength + 4;
            if (rule.SequenceEqual("beginOptional"))
            {
                if (OptionalDepth >= MaximumNestingDepth) throw new ArgumentException("SPDX license template nests optional rules too deeply.");
                Kind = PartKind.BeginOptional;
                OptionalDepth++;
            }
            else if (rule.SequenceEqual("endOptional"))
            {
                if (OptionalDepth == 0) throw new ArgumentException("SPDX license template closes an optional rule that was not opened.");
                Kind = PartKind.EndOptional;
                OptionalDepth--;
            }
            else if (rule.StartsWith("var;", StringComparison.Ordinal))
            {
                Kind = PartKind.Variable;
                Text = rule;
            }
            else
            {
                throw new ArgumentException("SPDX license template contains an unsupported rule.");
            }

            return true;
        }
    }

    /// <summary>What one character is to a literal: the first two kinds form text, and a word is a run of the first.</summary>
    private enum CharacterKind : byte
    {
        Word,
        Other,
        Whitespace,
        Quotation,
    }

    private enum TokenKind : byte
    {
        /// <summary>Characters a document must reproduce exactly, after folding.</summary>
        Text,
        Whitespace,

        /// <summary>One or more quotation marks, which a document may write with any marks.</summary>
        Quotation,
    }

    /// <summary>Divides literal template text into the units a document is compared with.</summary>
    private ref struct LiteralTokenizer(ReadOnlySpan<char> literal, int start, int end)
    {
        private readonly ReadOnlySpan<char> literal = literal;
        private readonly int end = end;
        private int index = start;

        public LiteralTokenizer(ReadOnlySpan<char> literal)
            : this(literal, 0, literal.Length)
        {
        }

        public TokenKind Kind { get; private set; }
        public int Start { get; private set; }
        public int Length { get; private set; }

        /// <summary>Gets whether a matching document has at least one character for this token.</summary>
        /// <remarks>Only whitespace that does not separate two words of the same literal is optional.</remarks>
        public bool Required { get; private set; }

        /// <summary>Gets whether a required token precedes the current one.</summary>
        /// <remarks>Text and quotation marks are always required, so this is any character that is not whitespace.</remarks>
        public readonly bool HasRequiredBefore
        {
            get
            {
                var previous = Start - 1;
                while (previous >= 0 && Classify(literal[previous]) == CharacterKind.Whitespace) previous--;
                return previous >= 0;
            }
        }

        /// <summary>Gets whether a required token follows the current one.</summary>
        public readonly bool HasRequiredAfter
        {
            get
            {
                var next = index;
                while (next < literal.Length && Classify(literal[next]) == CharacterKind.Whitespace) next++;
                return next < literal.Length;
            }
        }

        /// <summary>Advances to the next text token of at least <paramref name="minimumLength"/> characters.</summary>
        /// <remarks>
        /// Reads the same tokens as <see cref="Read"/>, without reporting the ones it passes. A token that
        /// long has no whitespace or quotation mark in its first characters, so the search looks for one
        /// from the end of that window and restarts after it, which skips most of a literal unread.
        /// </remarks>
        public bool ReadText(int minimumLength)
        {
            var text = literal;
            var position = index;
            while (position <= text.Length - minimumLength)
            {
                var probe = position + minimumLength - 1;
                while (probe >= position && Classify(text[probe]) <= CharacterKind.Other) probe--;
                if (probe >= position)
                {
                    position = probe + 1;
                    continue;
                }

                var end = position + minimumLength;
                while (end < text.Length && Classify(text[end]) <= CharacterKind.Other) end++;
                index = end;
                Kind = TokenKind.Text;
                Start = position;
                Length = end - position;
                Required = true;
                return true;
            }

            index = text.Length;
            return false;
        }

        public bool Read()
        {
            if (index >= end) return false;
            Start = index;
            var kind = Classify(literal[index++]);
            Required = true;
            if (kind == CharacterKind.Whitespace)
            {
                while (index < end && Classify(literal[index]) == CharacterKind.Whitespace) index++;
                Kind = TokenKind.Whitespace;
                Required = Start > 0
                    && index < literal.Length
                    && Classify(literal[Start - 1]) == CharacterKind.Word
                    && Classify(literal[index]) == CharacterKind.Word;
            }
            else if (kind == CharacterKind.Quotation)
            {
                while (index < end && Classify(literal[index]) == CharacterKind.Quotation) index++;
                Kind = TokenKind.Quotation;
            }
            else
            {
                while (index < end && Classify(literal[index]) <= CharacterKind.Other) index++;
                Kind = TokenKind.Text;
            }

            Length = index - Start;
            return true;
        }
    }

    /// <summary>One item of a character class as written: an inclusive range, or a <c>\s</c>-style category when <c>Category</c> is set.</summary>
    private readonly record struct CharacterRange(char Low, char High, char Category);

    private sealed class CharacterClass
    {
        public static readonly CharacterClass Whitespace = new([new('\0', '\0', 's')], negated: false);
        public static readonly CharacterClass Quotation = new([new(FoldedQuote, FoldedQuote, '\0')], negated: false);

        /// <summary>A quotation mark, or the <c>*</c> with which Markdown emphasizes the text a template quotes.</summary>
        public static readonly CharacterClass QuotationOrEmphasis = new([new(FoldedQuote, FoldedQuote, '\0'), new('*', '*', '\0')], negated: false);

        private readonly CharacterRange[] ranges;
        private readonly string categories;
        private readonly bool negated;

        /// <summary>Folds the written items into ascending, disjoint ranges and distinct categories.</summary>
        /// <remarks>
        /// Single characters and ranges fold through the same code, and a test costs a binary search
        /// however many items the template wrote.
        /// </remarks>
        public CharacterClass(CharacterRange[] items, bool negated)
        {
            this.negated = negated;
            var written = new List<CharacterRange>(items.Length);
            var distinct = string.Empty;
            var highest = '\0';
            foreach (var item in items)
            {
                if (item.Category != '\0')
                {
                    if (!distinct.Contains(item.Category)) distinct += item.Category;
                    continue;
                }

                written.Add(item);
                if (item.High > highest) highest = item.High;
            }

            categories = distinct;
            written.Sort(static (left, right) => left.Low.CompareTo(right.Low));
            // An ASCII character folds to an ASCII character, so only other classes need the whole alphabet.
            var rented = highest < 128 ? null : ArrayPool<bool>.Shared.Rent(char.MaxValue + 1);
            Span<bool> folded = rented is null ? stackalloc bool[128] : rented.AsSpan(0, char.MaxValue + 1);
            folded.Clear();
            // Skipping what an earlier item covered bounds this by the alphabet, however often an item repeats.
            var next = 0;
            foreach (var item in written)
            {
                for (var value = Math.Max(next, item.Low); value <= item.High; value++) folded[Fold((char)value)] = true;
                next = Math.Max(next, item.High + 1);
            }

            var merged = new List<CharacterRange>();
            for (var value = 0; value < folded.Length; value++)
            {
                if (!folded[value]) continue;
                var start = value;
                while (value + 1 < folded.Length && folded[value + 1]) value++;
                merged.Add(new CharacterRange((char)start, (char)value, '\0'));
            }

            if (rented is not null) ArrayPool<bool>.Shared.Return(rented);
            ranges = [.. merged];
        }

        /// <summary>Tests one folded character.</summary>
        public bool Contains(char folded)
        {
            foreach (var category in categories)
            {
                var contained = category switch
                {
                    's' => char.IsWhiteSpace(folded),
                    'S' => !char.IsWhiteSpace(folded),
                    'd' => char.IsDigit(folded),
                    'D' => !char.IsDigit(folded),
                    'w' => IsWordCharacter(folded),
                    _ => !IsWordCharacter(folded),
                };
                if (contained) return !negated;
            }

            var low = 0;
            var high = ranges.Length - 1;
            while (low <= high)
            {
                var middle = (low + high) >>> 1;
                if (folded < ranges[middle].Low) high = middle - 1;
                else if (folded > ranges[middle].High) low = middle + 1;
                else return !negated;
            }

            return negated;
        }
    }

    /// <summary>An inclusive range of document positions.</summary>
    private readonly record struct PositionRange(int Start, int End);

    /// <summary>Owns the position sets of one match as a stack inside a single rented buffer.</summary>
    /// <remarks>
    /// A set is a slice of ascending, disjoint, non-adjacent ranges, so an unbounded variable costs one
    /// range rather than one entry per character. Operations write behind their input and then replace it.
    /// The rental lives for one match, and a <c>ref struct</c> keeps it from leaving that scope.
    /// </remarks>
    private ref struct Matcher
    {
        private readonly ReadOnlySpan<char> text;
        private readonly ReadOnlySpan<char> literals;
        private readonly long workLimit;
        private PositionRange[] ranges;

        public Matcher(ReadOnlySpan<char> text, ReadOnlySpan<char> literals, long workLimit)
        {
            this.text = text;
            this.literals = literals;
            this.workLimit = workLimit;
            ranges = ArrayPool<PositionRange>.Shared.Rent(64);
        }

        public long Work { get; private set; }
        public readonly bool Exhausted => Work > workLimit;

        public void Dispose()
        {
            var rented = ranges;
            ranges = [];
            ArrayPool<PositionRange>.Shared.Return(rented);
        }

        public bool Match(in Node root)
        {
            ranges[0] = new PositionRange(0, 0);
            var count = Apply(in root, 0, 1);
            return count != 0 && ranges[count - 1].End == text.Length;
        }

        /// <summary>Replaces the set at <paramref name="start"/> with the positions reachable through one operation.</summary>
        /// <returns>The new set's range count, which is zero when nothing is reachable or the work limit is spent.</returns>
        private int Apply(in Node node, int start, int count)
        {
            Work += count;
            if (Exhausted) return 0;
            switch (node.Kind)
            {
                case NodeKind.Sequence:
                    var children = node.Children!;
                    for (var index = 0; index < children.Length && count != 0; index++) count = Apply(in children[index], start, count);
                    return count;
                case NodeKind.Alternation:
                    return node.First != 0 && TryApplyEquivalent(SpdxLicenseTextEquivalents.GetForms(node.First - 1), start, count, out var reached)
                        ? reached
                        : ApplyAlternation(node.Children!, start, count);
                case NodeKind.Repeat:
                    return ApplyRepeat(in node, start, count);
                case NodeKind.Text:
                    return Replace(start, count, ApplyText(literals.Slice(node.First, node.Second), start, count));
                case NodeKind.Any:
                    return Replace(start, count, ApplyAny(node.First, node.Second, start, count));
                case NodeKind.Class:
                    return Replace(start, count, ApplyClass(node.Class!, start, count));
                default:
                    return Replace(start, count, ApplyRun(node.Class!, node.First, start, count));
            }
        }

        private int ApplyText(ReadOnlySpan<char> literal, int start, int count)
        {
            var output = start + count;
            var written = 0;
            // A probe of at most two characters is searched in linear time. The rest is compared and counted here.
            var probe = literal[..Math.Min(2, literal.Length)];
            for (var index = 0; index < count && !Exhausted; index++)
            {
                var range = ranges[start + index];
                var last = (int)Math.Min(range.End, (long)text.Length - literal.Length);
                var offset = range.Start;
                // Every skipped and every compared character is counted, so overlapping candidates cannot hide work.
                while (offset <= last && !Exhausted)
                {
                    var skipped = text[offset..(last + probe.Length)].IndexOf(probe);
                    if (skipped < 0)
                    {
                        Work += last + 1 - offset;
                        break;
                    }

                    offset += skipped;
                    var common = text.Slice(offset, literal.Length).CommonPrefixLength(literal);
                    Work += skipped + common + 1;
                    if (common == literal.Length) Emit(output, ref written, offset + literal.Length, offset + literal.Length);
                    offset++;
                }
            }

            return written;
        }

        private int ApplyAny(int minimum, int maximum, int start, int count)
        {
            var output = start + count;
            var written = 0;
            for (var index = 0; index < count; index++)
            {
                var range = ranges[start + index];
                if ((long)range.Start + minimum > text.Length) break;
                Emit(output, ref written, range.Start + minimum, (int)Math.Min(text.Length, (long)range.End + maximum));
            }

            return written;
        }

        private int ApplyClass(CharacterClass value, int start, int count)
        {
            var output = start + count;
            var written = 0;
            for (var index = 0; index < count && !Exhausted; index++)
            {
                var range = ranges[start + index];
                var end = Math.Min(range.End, text.Length - 1);
                Work += Math.Max(0, end - range.Start);
                for (var position = range.Start; position <= end; position++)
                {
                    if (value.Contains(text[position])) Emit(output, ref written, position + 1, position + 1);
                }
            }

            return written;
        }

        private int ApplyRun(CharacterClass value, int minimum, int start, int count)
        {
            var output = start + count;
            var written = 0;
            // Ranges ascend, so a position before the last run's end lies inside that run and need not rescan it.
            var runEnd = 0;
            for (var index = 0; index < count && !Exhausted; index++)
            {
                var range = ranges[start + index];
                if (minimum == 0)
                {
                    runEnd = FindRunEnd(value, range.End, runEnd);
                    Emit(output, ref written, range.Start, runEnd);
                    continue;
                }

                Work += range.End - range.Start;
                for (var position = range.Start; position <= range.End; position++)
                {
                    runEnd = FindRunEnd(value, position, runEnd);
                    if (runEnd == position) continue;
                    Emit(output, ref written, position + 1, runEnd);
                    position = runEnd;
                }
            }

            return written;
        }

        /// <summary>Finds where the run containing <paramref name="position"/> ends, or the position itself when it starts none.</summary>
        private int FindRunEnd(CharacterClass value, int position, int knownRunEnd)
        {
            if (position < knownRunEnd) return knownRunEnd;
            var end = position;
            while (end < text.Length && value.Contains(text[end])) end++;
            Work += end - position;
            return end;
        }

        /// <summary>Applies the forms of one equivalent spelling to a few positions without copying the set for each form.</summary>
        /// <remarks>
        /// A word of literal text is reached from one position, or from the few a run of whitespace leaves, so
        /// this is the common case. It reaches exactly the positions the alternation of the forms reaches: a form
        /// begins with a character that is not whitespace, so whitespace inside it is always consumed whole.
        /// </remarks>
        /// <returns><see langword="false" /> when the set is too large, and the alternation has to be applied instead.</returns>
        private bool TryApplyEquivalent(string[] forms, int start, int count, out int reached)
        {
            const int maximumPositions = 8;
            reached = 0;
            var range = ranges[start];
            var last = Math.Min(range.End, text.Length - 1);
            if (count != 1 || last - range.Start >= maximumPositions) return false;
            Span<int> ends = stackalloc int[last > range.Start ? maximumPositions * forms.Length : forms.Length];
            var found = 0;
            for (var position = range.Start; position <= last; position++)
            {
                var first = text[position];
                foreach (var form in forms)
                {
                    if (form[0] != first) continue;
                    var index = position + 1;
                    var matched = true;
                    for (var offset = 1; offset < form.Length && matched; offset++)
                    {
                        if (form[offset] == ' ')
                        {
                            var run = index;
                            while (index < text.Length && char.IsWhiteSpace(text[index])) index++;
                            matched = index != run;
                        }
                        else
                        {
                            matched = index < text.Length && text[index++] == form[offset];
                        }
                    }

                    Work += index - position;
                    if (matched) ends[found++] = index;
                }
            }

            Work += last - range.Start + 1;
            if (found == 0) return true;
            ends = ends[..found];
            if (found > 1) ends.Sort();
            var output = start + count;
            var written = 0;
            foreach (var end in ends) Emit(output, ref written, end, end);
            reached = Replace(start, count, written);
            return true;
        }

        private int ApplyAlternation(Node[] branches, int start, int count)
        {
            var accumulated = start + count;
            var accumulatedCount = 0;
            for (var index = 0; index < branches.Length && !Exhausted; index++)
            {
                var branch = accumulated + accumulatedCount;
                Copy(start, branch, count);
                var branchCount = Apply(in branches[index], branch, count);
                accumulatedCount = Union(accumulated, accumulatedCount, branchCount);
            }

            return Replace(start, count, accumulatedCount);
        }

        private int ApplyRepeat(in Node node, int start, int count)
        {
            ref readonly var child = ref node.Children![0];
            for (var iteration = 0; iteration < node.First && count != 0; iteration++) count = Apply(in child, start, count);
            if (count == 0 || node.First >= node.Second) return count;

            // Only the positions the last iteration added can add more. Repeating the child over the whole
            // set would spend work quadratic in the length of a run the child matches.
            var added = start + count;
            var addedCount = count;
            Copy(start, added, count);
            for (var iteration = node.First; iteration < node.Second && !Exhausted; iteration++)
            {
                var reachedCount = Apply(in child, added, addedCount);
                addedCount = Replace(added, reachedCount, SubtractBehind(start, count, reachedCount));
                if (addedCount == 0) break;
                var last = ranges[added - 1];
                var first = ranges[added];
                if (first.Start > last.End)
                {
                    // Everything added lies beyond the set, so it extends the set without merging the whole of it.
                    var joined = first.Start == last.End + 1 ? 1 : 0;
                    var kept = added + addedCount;
                    Copy(added, kept, addedCount);
                    if (joined == 1) ranges[added - 1] = new PositionRange(last.Start, first.End);
                    Copy(kept + joined, added, addedCount - joined);
                    count += addedCount - joined;
                    Copy(kept, start + count, addedCount);
                    added = start + count;
                    continue;
                }

                var mergedCount = MergeBehind(start, count, addedCount);
                var merged = added + addedCount;
                Copy(added, merged + mergedCount, addedCount);
                Copy(merged, start, mergedCount);
                Copy(merged + mergedCount, start + mergedCount, addedCount);
                count = mergedCount;
                added = start + count;
            }

            return count;
        }

        /// <summary>Writes behind two consecutive sets the positions of the second that the first lacks.</summary>
        private int SubtractBehind(int start, int count, int secondCount)
        {
            var leftEnd = start + count;
            var output = leftEnd + secondCount;
            var written = 0;
            if (secondCount == 0) return 0;

            // Ranges ascend, so the first set is searched for where the second begins instead of walked from its start.
            var left = start;
            var high = leftEnd;
            var firstPosition = ranges[leftEnd].Start;
            while (left < high)
            {
                var middle = left + ((high - left) >> 1);
                if (ranges[middle].End < firstPosition) left = middle + 1;
                else high = middle;
            }

            Work += leftEnd - left + secondCount;
            for (var right = leftEnd; right < output; right++)
            {
                var range = ranges[right];
                var position = range.Start;
                while (position <= range.End)
                {
                    while (left < leftEnd && ranges[left].End < position) left++;
                    if (left == leftEnd || ranges[left].Start > range.End)
                    {
                        Emit(output, ref written, position, range.End);
                        break;
                    }

                    if (ranges[left].Start > position) Emit(output, ref written, position, ranges[left].Start - 1);
                    if (ranges[left].End >= range.End) break;
                    position = ranges[left].End + 1;
                }
            }

            return written;
        }

        /// <summary>Replaces the first of two consecutive sets with their union.</summary>
        private int Union(int start, int count, int secondCount)
        {
            if (secondCount == 0) return count;
            if (count == 0) return secondCount;
            var merged = MergeBehind(start, count, secondCount);
            Copy(start + count + secondCount, start, merged);
            return merged;
        }

        /// <summary>Writes the union of two consecutive sets behind them.</summary>
        private int MergeBehind(int start, int count, int secondCount)
        {
            var left = start;
            var leftEnd = start + count;
            var right = leftEnd;
            var rightEnd = right + secondCount;
            var written = 0;
            Work += count + secondCount;
            while (left < leftEnd || right < rightEnd)
            {
                var takeLeft = right == rightEnd || (left < leftEnd && ranges[left].Start <= ranges[right].Start);
                var range = ranges[takeLeft ? left++ : right++];
                Emit(rightEnd, ref written, range.Start, range.End);
            }

            return written;
        }

        /// <summary>Appends a range to the set at <paramref name="output"/>, joining it to the previous range when they touch.</summary>
        private void Emit(int output, ref int written, int start, int end)
        {
            if (written != 0)
            {
                ref var previous = ref ranges[output + written - 1];
                if (start <= previous.End + 1)
                {
                    if (end > previous.End) previous = new PositionRange(previous.Start, end);
                    return;
                }
            }

            EnsureCapacity(output + written + 1);
            ranges[output + written++] = new PositionRange(start, end);
        }

        private int Replace(int start, int count, int outputCount)
        {
            Copy(start + count, start, outputCount);
            return outputCount;
        }

        private void Copy(int source, int destination, int count)
        {
            Work += count;
            EnsureCapacity(destination + count);
            ranges.AsSpan(source, count).CopyTo(ranges.AsSpan(destination));
        }

        private void EnsureCapacity(int required)
        {
            if (required <= ranges.Length) return;
            var replacement = ArrayPool<PositionRange>.Shared.Rent(Math.Max(required, ranges.Length * 2));
            ranges.CopyTo(replacement.AsSpan());
            ArrayPool<PositionRange>.Shared.Return(ranges);
            ranges = replacement;
        }
    }
}

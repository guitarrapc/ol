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
    /// <remarks>Compiling and matching recurse once per level, so unbounded nesting would overflow the stack.</remarks>
    public const int MaximumNestingDepth = 64;

    /// <summary>The folded character every quotation mark compares as.</summary>
    private const char FoldedQuote = '"';

    private readonly string literals;
    private readonly Node root;

    private SpdxLicenseTemplateProgram(string literals, Node root)
    {
        this.literals = literals;
        this.root = root;
    }

    /// <summary>Compiles one template.</summary>
    public static SpdxLicenseTemplateProgram Compile(ReadOnlySpan<char> template)
    {
        var literals = new StringBuilder(template.Length);
        var scopes = new Stack<List<Node>>();
        var nodes = new List<Node> { Node.Run(CharacterClass.Whitespace, 0) };
        var position = 0;
        while (position < template.Length)
        {
            var ruleStart = template[position..].IndexOf("<<", StringComparison.Ordinal);
            if (ruleStart < 0)
            {
                AddLiteral(nodes, literals, template[position..]);
                break;
            }
            ruleStart += position;

            AddLiteral(nodes, literals, template.Slice(position, ruleStart - position));
            if (ruleStart + 2 < template.Length && template[ruleStart + 2] == '<')
            {
                AddLiteral(nodes, literals, "<");
                position = ruleStart + 1;
                continue;
            }

            var ruleEnd = template[(ruleStart + 2)..].IndexOf(">>", StringComparison.Ordinal);
            if (ruleEnd < 0) throw new ArgumentException("SPDX license template contains an unterminated rule.", nameof(template));
            ruleEnd += ruleStart + 2;

            var rule = template.Slice(ruleStart + 2, ruleEnd - ruleStart - 2).Trim();
            if (rule.SequenceEqual("beginOptional"))
            {
                if (scopes.Count >= MaximumNestingDepth) throw new ArgumentException("SPDX license template nests optional rules too deeply.", nameof(template));
                scopes.Push(nodes);
                nodes = [];
            }
            else if (rule.SequenceEqual("endOptional"))
            {
                if (scopes.Count == 0) throw new ArgumentException("SPDX license template closes an optional rule that was not opened.", nameof(template));
                var optional = Node.Repeat(Node.Sequence([.. nodes]), 0, 1);
                nodes = scopes.Pop();
                nodes.Add(optional);
            }
            else if (rule.StartsWith("var;", StringComparison.Ordinal))
            {
                nodes.Add(ParseExpression(ReadVariableMatch(rule), literals));
            }
            else
            {
                throw new ArgumentException("SPDX license template contains an unsupported rule.", nameof(template));
            }

            position = ruleEnd + 2;
        }

        if (scopes.Count != 0) throw new ArgumentException("SPDX license template contains an unclosed optional rule.", nameof(template));
        nodes.Add(Node.Run(CharacterClass.Whitespace, 0));
        return new SpdxLicenseTemplateProgram(literals.ToString(), Node.Sequence([.. nodes]));
    }

    /// <summary>Validates one variable rule without retaining its compiled form.</summary>
    /// <exception cref="ArgumentException">The rule has no match expression, or uses syntax this matcher does not support.</exception>
    public static void ValidateVariable(ReadOnlySpan<char> rule)
    {
        var expression = ReadVariableMatch(rule);
        var position = 1;
        if (expression.Length > 1 && expression[0] == '.'
            && TryReadQuantifier(expression, ref position, out _, out _)
            && position == expression.Length) return;
        _ = ParseExpression(expression, new StringBuilder());
    }

    /// <summary>Writes the case- and quotation-insensitive form of a document that programs compare against.</summary>
    /// <remarks>The result keeps one character per input character. The SPDX matching guidelines treat every variation of quotation marks as equivalent.</remarks>
    public static void Fold(ReadOnlySpan<char> text, Span<char> destination)
    {
        for (var index = 0; index < text.Length; index++) destination[index] = Fold(text[index]);
    }

    /// <summary>Matches a complete document already converted by <see cref="Fold(ReadOnlySpan{char}, Span{char})"/>.</summary>
    /// <param name="foldedText">The folded document.</param>
    /// <param name="workLimit">The number of character and position steps this match may spend.</param>
    /// <param name="exhausted">Whether the limit ended the match before it was decided.</param>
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
        return value is '\u00b4' or '\u00ab' or '\u00bb' or (>= '\u2018' and <= '\u201f') or '\u2039' or '\u203a'
            ? FoldedQuote
            : char.ToLowerInvariant(value);
    }

    /// <summary>Compiles literal template text with SPDX's whitespace- and quotation-insensitive comparison.</summary>
    /// <remarks>A run of quotation marks is one mark, because <c>``AS IS''</c> spells the same quotation as <c>"AS IS"</c>.</remarks>
    private static void AddLiteral(List<Node> nodes, StringBuilder literals, ReadOnlySpan<char> literal)
    {
        var index = 0;
        while (index < literal.Length)
        {
            var start = index;
            if (char.IsWhiteSpace(literal[index]))
            {
                while (index < literal.Length && char.IsWhiteSpace(literal[index])) index++;
                var separatesWords = start > 0
                    && index < literal.Length
                    && char.IsLetterOrDigit(literal[start - 1])
                    && char.IsLetterOrDigit(literal[index]);
                nodes.Add(Node.Run(CharacterClass.Whitespace, separatesWords ? 1 : 0));
                continue;
            }

            if (Fold(literal[index]) == FoldedQuote)
            {
                while (index < literal.Length && Fold(literal[index]) == FoldedQuote) index++;
                nodes.Add(Node.Run(CharacterClass.Quotation, 1));
                continue;
            }

            var offset = literals.Length;
            while (index < literal.Length && !char.IsWhiteSpace(literal[index]) && Fold(literal[index]) != FoldedQuote)
            {
                literals.Append(Fold(literal[index]));
                index++;
            }

            nodes.Add(Node.Text(offset, index - start));
        }
    }

    private static ReadOnlySpan<char> ReadVariableMatch(ReadOnlySpan<char> rule)
    {
        const string marker = "match=\"";
        var start = rule.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0) throw new ArgumentException("SPDX variable rule has no match expression.", nameof(rule));
        start += marker.Length;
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
                if (TryReadEscape(expression, ref position, out value, out var category)) break;
                return Node.OneOf(new CharacterClass([new CharacterRange('\0', '\0', category)], negated: false));
            case '^' or '$' or '*' or '+' or '?':
            case '{' when BoundedQuantifierLength(expression[(position - 1)..]) != 0:
                throw UnsupportedExpression();
        }

        literals.Append(Fold(value));
        return Node.Text(literals.Length - 1, 1);
    }

    /// <summary>Reads the character after a backslash as either a literal character or a class category.</summary>
    /// <returns><see langword="true" /> for a literal character; <see langword="false" /> for a category.</returns>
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

        // .NET reserves an escaped word character, and the two joiners, for escapes it may define later.
        if (IsWordCharacter(value) || value is '\u200c' or '\u200d') throw UnsupportedExpression();
        return true;
    }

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
                low = Fold(low);
                ranges.Add(new CharacterRange(low, low, '\0'));
                continue;
            }

            position++;
            var high = expression[position++];
            if (high == '[' || (high == '\\' && !TryReadEscape(expression, ref position, out high, out _)) || high < low) throw UnsupportedExpression();
            AddFoldedRange(ranges, low, high);
        }
    }

    /// <summary>Adds what every character of a range folds to, so that a range and its characters written singly compare alike.</summary>
    private static void AddFoldedRange(List<CharacterRange> ranges, char low, char high)
    {
        // An ASCII character folds to an ASCII character.
        Span<bool> folded = high < 128 ? stackalloc bool[128] : new bool[char.MaxValue + 1];
        folded.Clear();
        for (var value = (int)low; value <= high; value++) folded[Fold((char)value)] = true;
        for (var value = 0; value < folded.Length; value++)
        {
            if (!folded[value]) continue;
            var start = value;
            while (value + 1 < folded.Length && folded[value + 1]) value++;
            ranges.Add(new CharacterRange((char)start, (char)value, '\0'));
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
                // Braces that do not spell a quantifier are literal; a quantifier whose bounds do not fit is an error.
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
        public static Node Repeat(Node child, int minimum, int maximum) => new(NodeKind.Repeat, minimum, maximum, null, [child]);
    }

    /// <summary>An inclusive character range, or a <c>\s</c>-style category when <c>Category</c> is set.</summary>
    private readonly record struct CharacterRange(char Low, char High, char Category);

    private sealed class CharacterClass(CharacterRange[] ranges, bool negated)
    {
        public static readonly CharacterClass Whitespace = new([new('\0', '\0', 's')], negated: false);
        public static readonly CharacterClass Quotation = new([new(FoldedQuote, FoldedQuote, '\0')], negated: false);

        /// <summary>Tests one folded character; literal ranges hold folded characters too.</summary>
        public bool Contains(char folded)
        {
            for (var index = 0; index < ranges.Length; index++)
            {
                var range = ranges[index];
                var contained = range.Category switch
                {
                    's' => char.IsWhiteSpace(folded),
                    'S' => !char.IsWhiteSpace(folded),
                    'd' => char.IsDigit(folded),
                    'D' => !char.IsDigit(folded),
                    'w' => IsWordCharacter(folded),
                    'W' => !IsWordCharacter(folded),
                    _ => folded >= range.Low && folded <= range.High,
                };
                if (contained) return !negated;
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
        /// <returns>The new set's range count; zero when nothing is reachable or the work limit is spent.</returns>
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
                    return ApplyAlternation(node.Children!, start, count);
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
            // A probe of at most two characters is searched in linear time; the rest is compared and counted here.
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
            for (var iteration = node.First; iteration < node.Second && count != 0 && !Exhausted; iteration++)
            {
                var next = start + count;
                Copy(start, next, count);
                var nextCount = Apply(in child, next, count);
                if (nextCount == 0) break;
                var merged = next + nextCount;
                var mergedCount = MergeBehind(start, count, nextCount);
                if (mergedCount == count && ranges.AsSpan(merged, count).SequenceEqual(ranges.AsSpan(start, count))) break;
                Copy(merged, start, mergedCount);
                count = mergedCount;
            }

            return count;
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

namespace Ol.Core.Spdx;

/// <summary>
/// Decides whether one normalized SPDX expression states anything another does not already account for.
/// </summary>
/// <remarks>
/// <para>
/// Two sources describing one package are usually not two claims of equal completeness. A publisher
/// states an expression; a detector answers with the one license it identified. Comparing them as text,
/// or as sets that must match, made collecting more evidence produce a worse result than collecting
/// none, so the comparison is a relation rather than an equality.
/// </para>
/// <para>
/// Deliberately shallow: nothing is distributed or simplified beyond what the normalizer established, a
/// <c>WITH</c> exception is one license, and anything undecidable this way stays a disagreement.
/// </para>
/// </remarks>
internal static class SpdxExpressionRelation
{
    private static ReadOnlySpan<byte> Or => " OR "u8;
    private static ReadOnlySpan<byte> And => " AND "u8;

    /// <summary>
    /// Reports whether <paramref name="stated"/> already accounts for everything <paramref name="observed"/> says.
    /// </summary>
    /// <param name="observed">The expression being checked against the other.</param>
    /// <param name="stated">The expression that may already cover it.</param>
    /// <returns><see langword="true"/> when the two do not disagree.</returns>
    /// <remarks>
    /// The two rules of expression agreement in spdx.md: a choice covered by a wider choice, and a single license
    /// named among the licenses another expression requires. Keep the second restricted to one license on one side —
    /// two compound expressions can share a license and still require different terms. A choice that repeats one
    /// license, such as <c>MIT OR MIT</c>, is that license. The first rule already treats the two as equal, so the
    /// second has to as well, or the relation is not transitive and reconciliation depends on evidence order.
    /// </remarks>
    public static bool IsAccountedFor(ReadOnlySpan<byte> observed, ReadOnlySpan<byte> stated)
    {
        // Sources often repeat the same expression, and comparing its disjuncts takes quadratic time.
        if (observed.SequenceEqual(stated) || IsSubsetOf(observed, stated)) return true;
        var remainder = observed;
        var license = TakeDisjunct(ref remainder);
        return IsSingleLicense(license) && IsSubsetOf(remainder, license) && Names(stated, license);
    }

    /// <summary>
    /// Reports whether every top-level disjunct of <paramref name="subset"/> also occurs in
    /// <paramref name="superset"/>.
    /// </summary>
    /// <remarks>
    /// Both expressions must already be normalized. Operator spelling and spacing are canonical there,
    /// so a separator can be located by scanning bytes without parsing the expression again. A disjunct
    /// is the exact normalized text between top-level <c>OR</c> operators, and nothing inside one is
    /// interpreted: a conjunction, a parenthesized group, and a <c>WITH</c> exception are each compared
    /// as a whole. An expression whose top level is <c>AND</c> therefore has exactly one disjunct,
    /// itself.
    /// </remarks>
    public static bool IsSubsetOf(ReadOnlySpan<byte> subset, ReadOnlySpan<byte> superset)
    {
        var remainder = subset;
        while (!remainder.IsEmpty)
        {
            if (!ContainsDisjunct(superset, TakeDisjunct(ref remainder)))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Reports whether an expression is one license, with or without a <c>WITH</c> exception.</summary>
    private static bool IsSingleLicense(ReadOnlySpan<byte> value)
        => !value.IsEmpty
        && !value.ContainsAny((byte)'(', (byte)')')
        && value.IndexOf(Or) < 0
        && value.IndexOf(And) < 0;

    /// <summary>Reports whether <paramref name="expression"/> names <paramref name="license"/> among its licenses.</summary>
    private static bool Names(ReadOnlySpan<byte> expression, ReadOnlySpan<byte> license)
    {
        var remainder = expression;
        while (!remainder.IsEmpty)
        {
            if (TakeLicense(ref remainder).SequenceEqual(license))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Reports whether an expression names a license whose text is the one shared by several identifiers.
    /// </summary>
    /// <param name="expression">The normalized expression.</param>
    /// <param name="sharedText">The identifiers that share the text, separated by <c>; </c>.</param>
    /// <remarks>
    /// An exception adds a permission to the text it modifies, so an expression that states one still names the
    /// text. The deprecated GNU identifiers name the text of the current ones.
    /// </remarks>
    public static bool NamesSharedText(ReadOnlySpan<byte> expression, ReadOnlySpan<byte> sharedText)
    {
        var remainder = expression;
        while (!remainder.IsEmpty)
        {
            var license = TakeLicense(ref remainder);
            foreach (var range in sharedText.Split("; "u8))
            {
                if (IsLicenseOfText(license, sharedText[range])) return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Reports whether an expression names a license that one of the patterns matches.
    /// </summary>
    /// <param name="expression">The normalized expression.</param>
    /// <param name="patterns">Identifiers separated by a space. One that ends in <c>*</c> matches every identifier that starts with it.</param>
    /// <remarks>An exception adds a permission to a license, so an expression that states one still names the license.</remarks>
    public static bool NamesAny(ReadOnlySpan<byte> expression, ReadOnlySpan<byte> patterns) => TryTakeNamed(ref expression, patterns, out _);

    /// <summary>Takes the next license identifier that one of the patterns matches and advances <paramref name="remainder"/> past it.</summary>
    /// <param name="remainder">The normalized expression, or what a previous call left of it.</param>
    /// <param name="patterns">The patterns, as <see cref="NamesAny"/> reads them.</param>
    /// <param name="identifier">The identifier without parentheses or an exception, or empty when no other matches.</param>
    public static bool TryTakeNamed(ref ReadOnlySpan<byte> remainder, ReadOnlySpan<byte> patterns, out ReadOnlySpan<byte> identifier)
    {
        while (!remainder.IsEmpty)
        {
            identifier = TakeLicense(ref remainder);
            var exception = identifier.IndexOf(" WITH "u8);
            if (exception >= 0) identifier = Unwrap(identifier[..exception]);
            foreach (var range in patterns.Split((byte)' '))
            {
                var pattern = patterns[range];
                if (pattern.EndsWith("*"u8) ? identifier.StartsWith(pattern[..^1]) : identifier.SequenceEqual(pattern)) return true;
            }
        }

        identifier = default;
        return false;
    }

    private static bool IsLicenseOfText(ReadOnlySpan<byte> license, ReadOnlySpan<byte> sharing)
    {
        var exception = license.IndexOf(" WITH "u8);
        // Ol accepts and keeps parentheses around the license before WITH.
        if (exception >= 0) license = Unwrap(license[..exception]);
        if (license.SequenceEqual(sharing)) return true;
        if (!sharing.EndsWith("-only"u8)) return false;

        // GPL-3.0-only is the text GPL-3.0, which the deprecated GPL-3.0, GPL-3.0+ and GPL-3.0-with-...-exception name.
        var text = sharing[..^"-only"u8.Length];
        if (license.StartsWith(text) && (license[text.Length..] is [] or [(byte)'+'] || license[text.Length..].StartsWith("-with-"u8))) return true;

        // The LGPL-3.0 text incorporates the GPL-3.0 text, and GNU asks authors to ship both.
        return text.SequenceEqual("GPL-3.0"u8) && license.StartsWith("LGPL-3.0"u8);
    }

    private static bool ContainsDisjunct(ReadOnlySpan<byte> expression, ReadOnlySpan<byte> disjunct)
    {
        var remainder = expression;
        while (!remainder.IsEmpty)
        {
            if (TakeDisjunct(ref remainder).SequenceEqual(disjunct))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Takes the next top-level disjunct and advances <paramref name="remainder"/> past its separator.</summary>
    private static ReadOnlySpan<byte> TakeDisjunct(ref ReadOnlySpan<byte> remainder)
    {
        var depth = 0;
        for (var i = 0; i < remainder.Length; i++)
        {
            var current = remainder[i];
            if (current == (byte)'(')
            {
                depth++;
            }
            else if (current == (byte)')')
            {
                depth--;
            }
            else if (depth == 0 && current == (byte)' ' && remainder[i..].StartsWith(Or))
            {
                var disjunct = remainder[..i];
                remainder = remainder[(i + Or.Length)..];
                return disjunct;
            }
        }

        var last = remainder;
        remainder = default;
        return last;
    }

    /// <summary>
    /// Takes the next license and advances <paramref name="remainder"/> past its operator.
    /// </summary>
    /// <remarks>
    /// Splits on both operators at every depth, because which licenses an expression names does not
    /// depend on how they are grouped. Grouping parentheses are stripped from the result; a license
    /// identifier never contains one, so nothing else can be removed by mistake. <c>WITH</c> is not an
    /// operator here: the exception is part of the license it modifies, so
    /// <c>Apache-2.0 WITH LLVM-exception</c> is one name and is not matched by <c>Apache-2.0</c>.
    /// </remarks>
    private static ReadOnlySpan<byte> TakeLicense(ref ReadOnlySpan<byte> remainder)
    {
        for (var i = 0; i < remainder.Length; i++)
        {
            if (remainder[i] != (byte)' ')
            {
                continue;
            }

            var rest = remainder[i..];
            if (rest.StartsWith(Or))
            {
                var license = remainder[..i];
                remainder = remainder[(i + Or.Length)..];
                return Unwrap(license);
            }

            if (rest.StartsWith(And))
            {
                var license = remainder[..i];
                remainder = remainder[(i + And.Length)..];
                return Unwrap(license);
            }
        }

        var last = remainder;
        remainder = default;
        return Unwrap(last);
    }

    private static ReadOnlySpan<byte> Unwrap(ReadOnlySpan<byte> value)
    {
        var start = 0;
        var end = value.Length;
        while (start < end && (value[start] == (byte)'(' || value[start] == (byte)' '))
        {
            start++;
        }

        while (end > start && (value[end - 1] == (byte)')' || value[end - 1] == (byte)' '))
        {
            end--;
        }

        return value[start..end];
    }
}

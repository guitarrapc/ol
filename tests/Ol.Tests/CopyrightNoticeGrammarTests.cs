using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using Ol.Core.Spdx;

namespace Ol.Tests;

/// <summary>Covers the grammar that decides which lines are removed as copyright notices.</summary>
/// <remarks>
/// The lists name lines from real files and lines from reviews. The changed lines test the grammar itself: whatever a
/// rule does not name refuses the whole line, whichever word it is.
/// </remarks>
public sealed class CopyrightNoticeGrammarTests
{
    internal static readonly string[] Notices =
    [
        "Copyright 2024",
        "Copyright 2013-2017 Docker, Inc.",
        "Copyright 2014 Vishvananda Ishaya.",
        "Copyright 2014-2021 Vaadin Ltd.",
        "Copyright 2015 The Linux Foundation.",
        "Copyright 2026 Exploring Data B.V.",
        "Copyright 2017-2022 Determined.ai, Inc.  All rights reserved.",
        "Copyright 2018- The Hugging Face team. All rights reserved.",
        "Copyright (c) 2016 PaddlePaddle Authors. All Rights Reserved",
        "Copyright (c) 2017-present PyO3 Project and Contributors.",
        "Copyright 2017 IBM and its contributors",
        "Copyright 2019, 2020 OCI Contributors",
        "Copyright 2019, The NodeRT Contributors",
        "Copyright 2021 The fast_float authors",
        "Copyright The containerd Authors",
        "© 2024 Example Inc. and its affiliates",
        "(c) 2024 Jane Doe",
        "(c) Copyright 2024 Jane O'Brien",
        "Copyright 2024 Example All rights reserved.",
        "Copyright 2024 Jane Doe All rights reserved.",
        "Copyright 2024 Jane Doe And its affiliates",
        "Copyright 2013–2017 Example",
    ];

    [Test]
    public async Task IsNotice_Notices_AreRead()
    {
        foreach (var notice in Notices) await Assert.That(CopyrightNoticeGrammar.IsNotice(notice)).IsTrue().Because(notice);
    }

    [Test]
    [Arguments("")]
    [Arguments("Copyright 2024 Example. All")]
    [Arguments("Copyright 2024 Example. All rights")]
    [Arguments("Copyright 2024 Example All")]
    [Arguments("Copyright 2024 Example and")]
    [Arguments("Copyright 2024 Example and its")]
    [Arguments("Copyright 2024 The")]
    [Arguments("Copyright")]
    [Arguments("Copyright Example")]
    [Arguments("Copyright Example Inc.")]
    [Arguments("2024 Example")]
    [Arguments("2014-2024 xarray Developers")]
    [Arguments("Copyright 30 days")]
    [Arguments("Copyright 20245")]
    [Arguments("(c) The containerd Authors")]
    [Arguments("(c) pay authors")]
    [Arguments("Copyright pay authors")]
    [Arguments("Copyright 2024 pay authors")]
    [Arguments("Copyright 2024 example")]
    [Arguments("Copyright 2024 The project must pay authors")]
    [Arguments("Copyright 2024 Example, Jane Doe")]
    [Arguments("Copyright 2024 Example MIT License")]
    [Arguments("Copyright 2024 MIT License")]
    [Arguments("Copyright 2024 Example https://example.com/terms")]
    [Arguments("Copyright 2024 Example <legal@example.com>")]
    [Arguments("Copyright 2024 No Commercial Use")]
    [Arguments("Copyright 2024 Example COMMERCIAL USE PROHIBITED")]
    [Arguments("Copyright 2024 Example Inc. COMMERCIAL USE PROHIBITED")]
    [Arguments("Copyright 2024 Example. All rights reserved for commercial use")]
    [Arguments("Copyright 2024 Example\nNo Commercial Use")]
    public async Task IsNotice_OtherLines_AreRefused(string line)
    {
        await Assert.That(CopyrightNoticeGrammar.IsNotice(line)).IsFalse();
    }

    [Test]
    [Arguments("unknown")]
    [Arguments("pay authors")]
    [Arguments("No Commercial Use")]
    [Arguments("30")]
    [Arguments(": X")]
    [Arguments("?")]
    [Arguments("✗")]
    public async Task IsNotice_TextAddedAtTheEnd_RefusesTheLine(string added)
    {
        foreach (var notice in Notices)
        {
            foreach (var line in new[] { $"{notice} {added}", $"{notice.TrimEnd('.')}. {added}", $"{notice.TrimEnd('.')}, {added}" })
            {
                await Assert.That(CopyrightNoticeGrammar.IsNotice(line)).IsFalse().Because(line);
            }
        }
    }

    [Test]
    [Arguments(" unknown ")]
    [Arguments(" pay ")]
    [Arguments(". Pay ")]
    [Arguments("; ")]
    [Arguments(": ")]
    [Arguments("! ")]
    [Arguments(" ✗ ")]
    public async Task IsNotice_TextInsertedBetweenWords_RefusesTheLine(string inserted)
    {
        foreach (var notice in Notices)
        {
            for (var index = notice.IndexOf(' '); index >= 0; index = notice.IndexOf(' ', index + 1))
            {
                var line = notice[..index].TrimEnd() + inserted + notice[(index + 1)..].TrimStart();
                await Assert.That(CopyrightNoticeGrammar.IsNotice(line)).IsFalse().Because(line);
            }
        }
    }

    /// <summary>Compares the code with the grammar that <c>spdx.md</c> states, for every sequence of up to four words after each beginning.</summary>
    [Test]
    [Arguments("")]
    [Arguments("Copyright 2024")]
    [Arguments("Copyright 2024 Example Example")]
    [Arguments("© The pay")]
    public async Task IsNotice_EveryShortSequence_AgreesWithTheDocumentedGrammar(string beginning)
    {
        string[] alphabet = ["Copyright", "©", "(c)", "2024", "-", ",", ".", "Example", "pay", "The", "Authors", "Inc", "and", "its", "All", "rights", "reserved", "present", "✗"];
        var grammar = ReadGrammar(out _);
        var differences = new List<string>();
        var accepted = 0;
        Compare(beginning, 4);

        await Assert.That(string.Join('\n', differences.Take(10))).IsEqualTo("");
        await Assert.That(accepted).IsGreaterThan(3);

        void Compare(string line, int remaining)
        {
            var expected = grammar.IsMatch(line.Length == 0 ? line : line + " ");
            if (expected) accepted++;
            if (CopyrightNoticeGrammar.IsNotice(line) != expected) differences.Add($"{line}: the document says {expected}");
            if (remaining == 0) return;
            foreach (var word in alphabet) Compare(line.Length == 0 ? word : $"{line} {word}", remaining - 1);
        }
    }

    [Test]
    public async Task IsNotice_EveryQuotedWord_AgreesWithTheDocumentedGrammar()
    {
        var grammar = ReadGrammar(out var quoted);
        await Assert.That(quoted.Count).IsGreaterThan(30);
        foreach (var word in quoted)
        {
            foreach (var line in new[] { $"Copyright 2024 {word}", $"Copyright 2024 Example {word}", $"Copyright 2024 Example , {word}", $"Copyright 2024 Example and {word}", $"Copyright 2024 Example and {word} Authors", $"© The pay {word}", $"© The {word} Authors", $"{word} 2024" })
            {
                await Assert.That(CopyrightNoticeGrammar.IsNotice(line)).IsEqualTo(grammar.IsMatch(line + " ")).Because(line);
            }
        }
    }

    /// <summary>Translates the grammar of the document into an expression over words that are each followed by a space.</summary>
    private static Regex ReadGrammar(out HashSet<string> quoted, [CallerFilePath] string sourceFilePath = "")
    {
        var document = File.ReadAllText(Path.Combine(Path.GetDirectoryName(sourceFilePath)!, "..", "..", ".github", "docs", "specs", "spdx.md"));
        var start = document.IndexOf("CopyrightLine = (", StringComparison.Ordinal);
        var rules = document[start..document.IndexOf("```", start, StringComparison.Ordinal)].Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(static rule => rule.Split('=', 2, StringSplitOptions.TrimEntries)).ToDictionary(static rule => rule[0], static rule => rule[1]);
        // The words that the document describes in prose, for the words of these tests.
        var terminals = new Dictionary<string, string> { ["Year"] = "(?:2024 )", ["NameWord"] = "(?:Example )", ["Identifier"] = "(?:(?:Example|pay) )" };
        var words = new HashSet<string>(StringComparer.Ordinal);
        var expression = Translate("CopyrightLine");
        quoted = words;
        return new Regex($"^{expression}$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

        string Translate(string name)
        {
            if (terminals.TryGetValue(name, out var terminal)) return terminal;
            var result = new StringBuilder("(?:");
            foreach (Match part in Regex.Matches(rules[name], "\"(?<word>[^\"]+)\"|(?<name>[A-Za-z]+)|(?<mark>[^\\s])"))
            {
                if (part.Groups["word"].Success)
                {
                    words.Add(part.Groups["word"].Value);
                    result.Append(name == "Organization" ? "(?:" : "(?i:").Append(Regex.Escape(part.Groups["word"].Value)).Append(" )");
                }
                else if (part.Groups["name"].Success)
                {
                    result.Append(Translate(part.Groups["name"].Value));
                }
                else
                {
                    result.Append(part.Value switch { "(" or "[" or "{" => "(?:", ")" => ")", "]" => ")?", "}" => ")*", "|" => "|", "," => "", _ => throw new InvalidOperationException(part.Value) });
                }
            }

            return result.Append(')').ToString();
        }
    }

    /// <summary>A position is one bit of 64, so 63 words and marks use the last one.</summary>
    [Test]
    public async Task IsNotice_LineAtTheLimitOfItsLength_IsReadUpTo63WordsAndMarks()
    {
        var sixtyTwo = "Copyright " + string.Join(',', Enumerable.Range(1990, 31));

        await Assert.That(CopyrightNoticeGrammar.IsNotice(sixtyTwo)).IsTrue();
        await Assert.That(CopyrightNoticeGrammar.IsNotice(sixtyTwo + " Example")).IsTrue();
        await Assert.That(CopyrightNoticeGrammar.IsNotice(sixtyTwo + " Example Doe")).IsFalse();
    }

    /// <summary>Records the known limit: the grammar reads forms and not meanings, and one or two words with capitals are a name.</summary>
    [Test]
    [Arguments("Copyright 2024 Noncommercial Only")]
    [Arguments("Copyright 2024 Pay Authors")]
    [Arguments("Copyright 2024 No-Commercial-Use")]
    public async Task IsNotice_ConditionInTheFormOfAName_IsRead(string line)
    {
        await Assert.That(CopyrightNoticeGrammar.IsNotice(line)).IsTrue();
    }

    [Test]
    public async Task IsNotice_WithoutARequiredPart_RefusesTheLine()
    {
        foreach (var (line, part) in new[] { ("Copyright The containerd Authors", "The "), ("Copyright The containerd Authors", " Authors"), ("Copyright 2021 The fast_float authors", "The "), ("(c) 2024 Jane Doe", "2024 "), ("Copyright 2014 Vishvananda Ishaya.", "2014 "), ("Copyright 2026 Exploring Data Services B.V.", " B.V.") })
        {
            await Assert.That(CopyrightNoticeGrammar.IsNotice(line)).IsTrue().Because(line);
            await Assert.That(CopyrightNoticeGrammar.IsNotice(line.Replace(part, string.Empty, StringComparison.Ordinal))).IsFalse().Because($"{line} without {part}");
        }
    }
}

using Ol.Core.Spdx;

namespace Ol.Tests;

/// <summary>Covers the grammar that decides which lines are removed as copyright notices.</summary>
/// <remarks>
/// The lists name lines from real files and lines from reviews. The changed lines test the grammar itself: whatever a
/// rule does not name refuses the whole line, whichever word it is.
/// </remarks>
public sealed class CopyrightNoticeGrammarTests
{
    private static readonly string[] Notices =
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
    ];

    [Test]
    public async Task IsNotice_Notices_AreRead()
    {
        foreach (var notice in Notices) await Assert.That(CopyrightNoticeGrammar.IsNotice(notice)).IsTrue().Because(notice);
    }

    [Test]
    [Arguments("")]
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

    /// <summary>Records the known limit: the grammar reads forms and not meanings, and one or two words with capitals are a name.</summary>
    [Test]
    [Arguments("Copyright 2024 Noncommercial Only")]
    [Arguments("Copyright 2024 Pay Authors")]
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

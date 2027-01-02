# SPDX Data and License Semantics Specification

This document defines how `ol` uses SPDX License List data and how it interprets SPDX license identifiers and expressions.

SPDX data is foundational for all versions because license matching must be explainable and versioned. The tool should not silently depend on whatever SPDX list is current on the network at scan time.

## Design Basis

This specification derives from the [Ol architecture](../Architecture.md), especially the decisions to [normalize only against versioned SPDX data](../Architecture.md#decision-versioned-spdx), [prefer explicit SPDX selection while retaining an offline fallback](../Architecture.md#decision-spdx-resolution), [preserve evidence instead of selecting a single authoritative source](../Architecture.md#decision-evidence-preservation), and [separate factual resolution from organizational policy](../Architecture.md#decision-policy-separation).

Those decisions require normalization to be reproducible and explainable rather than heuristic. Therefore Ol records the active SPDX source and hashes, restores official casing, retains raw claims, and distinguishes `unknown`, `ambiguous`, `invalid`, `conflict`, and deprecated-but-valid identifiers. A normalized `matched` result establishes what the evidence says; it does not establish that organizational policy permits the license. [License Resolution Guarantees](resolution.md) defines what a detection and `matched` are meant to guarantee, and lists where this specification does not reach that yet.

## Development-Time Bundled Data Generation

`Ol.Update` is a development-time external generator, not an `ol` runtime dependency. Running `ol-update generate` refreshes the bundled SPDX snapshot used as the offline fallback. This keeps the published CLI independent from the generator and network while retaining versioned, reproducible data.

The snapshot carries license identifiers, license [names](#contract-spdx-license-name), exception identifiers, the deprecated set, and the standard license-text templates. Names are emitted as an array sharing its index with the identifier array, and a license that states no name keeps an empty entry so the two stay aligned; sorting them apart would give every license its neighbour's name. Templates are emitted as a versioned, Brotli-compressed binary resource rather than C# string literals. User-managed data supplies identifier fields from `licenses.json` and, when installed by Ol, templates from `license-texts.bin.br`.

`ol-update generate` reads the current upstream list and has no way to regenerate a snapshot at the version already bundled, so adding a field to the generated data necessarily advances the SPDX list version with it. Which licenses that upstream change adds, removes, or deprecates belongs in the same review as the field.

<a id="contract-spdx-data-resolution"></a>
## Data Sources

SPDX data is resolved in this order:

1. `--spdx-data <dir>`
2. User-managed data selected by `ol spdx use`
3. CLI-bundled data

The active data source must be recorded in JSON reports.

`--spdx-data <dir>` points to a directory containing:

```text
licenses.json
exceptions.json
license-texts.bin.br  # optional for legacy/custom identifier-only directories
```

These match the JSON files published by SPDX License List data. The `details/` and per-license JSON directories are not required for v1 validation.

## User-Managed Data

User-managed SPDX data is stored by version. Installation and selection are separate operations: `ol spdx update` installs data without changing the selection, while `ol spdx use` explicitly selects an installed version. The active selection persists across commands until it is changed, switched back to bundled data, or cleared.

The exact platform-specific user data root is not part of this spec. Reports must not emit absolute paths to it.

<a id="contract-spdx-commands"></a>
## Commands

### `ol spdx update`

Downloads the latest `licenses.json`, `exceptions.json`, and standard license templates into the user-managed SPDX data store. The template archive download is bounded; every license listed in `licenses.json` must have exactly one detail template, and the installed corpus must record the same License List version as `licenses.json`. Validation completes before an invalid snapshot creates its version directory. Installation does not change the active selection; `ol spdx use <version>` activates the installed version explicitly.

```text
installed: 3.27.0
```

This is a user-facing command. It is distinct from `ol-update generate`, the development-time tool that refreshes generated bundled SPDX data.

### `ol spdx version`

Displays the effective active version and source, the selected user-managed version, and the bundled version. It does not display the platform-specific user data path.

Example:

```text
active: 3.27.0 (user)
user-selected: 3.27.0
bundled: 3.26.0
```

When no user-managed version is selected, `user-selected` is `none` and the bundled version is active.

### `ol spdx list`

Lists the bundled version and all valid installed user-managed versions. Every entry is identified by version and source, and the effective active entry is prefixed with `*`.

Example:

```text
* 3.26.0 (bundled)
  3.27.0 (user)
```

Bundled and user-managed data with the same version remain separate entries because their sources and selection state differ.

### `ol spdx use <version>`

Sets a valid installed user-managed SPDX version as current. The argument is a version identifier, not a directory or path. A valid installation is an immediate child of the user data root whose `licenses.json` and `exceptions.json` exist and whose declared License List version matches the directory name.

`ol spdx use bundled` clears the user-managed selection without deleting installed versions and makes the bundled version active.

Successful selection reports the effective version and source, for example `active: 3.27.0 (user)` or `active: 3.26.0 (bundled)`.

### `ol spdx clear`

Removes user-managed SPDX data. After clearing, scans fall back to bundled SPDX data unless `--spdx-data` is supplied.

## Report Metadata

Every JSON scan report includes active SPDX data metadata:

```json
{
  "spdx": {
    "source": "cli-argument | user | bundled",
    "licenseListVersion": "3.27.0",
    "dataRef": "ol/spdx/3.27.0",
    "licensesSha256": "...",
    "exceptionsSha256": "...",
    "strictTextMatching": false
  }
}
```

`strictTextMatching` states whether the scan ran with [strict matching](#contract-spdx-license-text-strict), so a persisted report says by which rule its license texts were read.

`dataRef` is a logical reference, not an absolute path. Examples:

- `ol/spdx/<version>` for user-managed data
- `bundled/spdx/<version>` for bundled data
- `cli-argument` for `--spdx-data`

<a id="contract-spdx-normalization"></a>
## License Identifiers and Expressions

`ol` validates SPDX License Identifiers, SPDX License Exception Identifiers, and SPDX License Expressions using the active SPDX data.

Valid examples:

```text
MIT
Apache-2.0
BSD-3-Clause
MIT OR Apache-2.0
GPL-2.0-only WITH Classpath-exception-2.0
```

SPDX identifier and exception matching is case-insensitive, but normalized output uses official SPDX casing.

Examples:

```text
mit -> MIT
apache-2.0 -> Apache-2.0
classpath-exception-2.0 -> Classpath-exception-2.0
```

<a id="contract-spdx-license-name"></a>

A declared value that is not an identifier is matched against the SPDX license list's `name` field next, exactly apart from case, and resolves to the identifier SPDX gives that name.

```text
MIT License                              -> MIT
Apache License 2.0                       -> Apache-2.0
BSD 3-Clause "New" or "Revised" License  -> BSD-3-Clause
```

This is not alias guessing. A name is published by the same SPDX record that defines the identifier, so resolving it reads the active SPDX data rather than interpreting a spelling. Loose aliases are still not normalized, and the distinction is what a value leaves unstated rather than how close it looks: `Apache 2.0` and `Modified BSD License` name no SPDX record, and a PyPI Trove classifier such as `License :: OSI Approved :: BSD License` names a family without a version, so all of them stay `ambiguous`.

Two rules follow from a name being one license rather than an expression. It is resolved for a whole declared value only, never for an operand inside an expression, because admitting names there would make a value's meaning depend on whether a name happens to contain an operator word. And it is attempted before the value is read as an expression, because SPDX names do contain those words: `BSD 3-Clause "New" or "Revised" License` was previously parsed as a disjunction and rejected as `invalid`.

Where SPDX gives one name to two identifiers, it is always a deprecated identifier and the replacement that supersedes it — `GPL-2.0` and `GPL-2.0-only` share a name because they are the same license — so the replacement is the answer and [deprecation](#contract-deprecated-identifiers) is not reported for the name. A name Ol cannot attribute to exactly one current identifier that way resolves nothing.

License exception names are not matched. An exception is only ever an operand of `WITH`, where the operand is an identifier.

<a id="contract-spdx-license-field-text"></a>

A license field can hold the whole text of a license instead of a name. PyPI packages such as `tiktoken` publish it that way. A value of at least 128 bytes that is no identifier, name or expression is therefore compared with the [license text templates](#contract-spdx-license-text-matcher), and resolves to the identifier of the one it matches. The candidate keeps the published text as `raw`.

This is stricter than reading a license file, because a field has no place to report what remains unexplained. The value stays unresolved when any of its words is [unexplained](#contract-spdx-license-text-unexplained), when [several identifiers share the text](#contract-spdx-license-text-shared), or when only a URL names the license. [`--strict`](#contract-spdx-license-text-strict) applies as it does to files. Without license texts in the active SPDX data, no value is read this way.

In a sample of PyPI packages, 47 had 60 or more characters in the field and a license file that Ol identifies. 40 of the fields resolve, each to the license of the file. The other 7 are a GPL text, two texts with a further license or notice, two changed texts, a notice with a URL, and the matplotlib license.

<a id="contract-license-set"></a>

A source that enumerates the licenses it found without saying whether they are alternatives or cumulative states a license listing. deps.dev answers that way for Go modules and Maven artifacts. Each member is resolved against the active SPDX data where the listing is built, and the candidate records the result as kind `license-set`, written with `;` between members because `;` is not an SPDX operator and no expression will ever contain it.

```text
["MIT", "Apache-2.0"]  -> license-set  MIT; Apache-2.0        (ambiguous)
["non-standard", ...]  -> license                             (ambiguous, unresolved)
```

The status stays `ambiguous`. The members are known; the relation is not, and no member count makes it known. What resolution adds is that every member is a valid SPDX expression, that a deprecated member is reported as [deprecated](#contract-deprecated-identifiers), and that the value carries one kind whatever the members spell. That last point is the lesson: classifying the joined value instead read it as `ambiguous` or `invalid` depending on whether a member happened to contain an operator word, because the joined value parses as neither an identifier nor an expression and the heuristic that decides between them was written for publisher free text.

A member that resolves nothing leaves the whole value to ordinary classification. deps.dev answers `non-standard` for a license it could not identify, and a listing Ol cannot enumerate is not one a later reader may treat as enumerated.

The kind is what states that a value is a listing, not the separator. A publisher who writes a semicolon in a license field has not stated a listing, so their value is classified and evaluated whole like any other. Deciding this by punctuation instead would let a policy read free text as an enumeration Ol never built and never validated.

<a id="contract-spdx-license-see-also"></a>

A [declared license location](#contract-declared-license-reference) is matched against the SPDX license list's `seeAlso` URLs, and resolves to the identifier that publishes it.

```text
https://www.apache.org/licenses/LICENSE-2.0  -> Apache-2.0
https://opensource.org/license/MIT           -> MIT
```

This is the same reading as a name, applied to a value spelled as a URL: SPDX publishes the URL in the record that defines the identifier, so recognizing it is not reading the page and is not following a redirect. It is attempted only for a candidate whose own license value resolved nothing, so a declaration never overrides a license the publisher stated, and the resolved candidate keeps the URL in its evidence with kind `location` so a report shows what the value was read from.

Matching ignores only the spellings that cannot change which document a URL names: its scheme, its case, a leading `www.`, and a trailing slash. Nothing else is rewritten. A URL a site has since renamed is therefore not resolved — `http://opensource.org/licenses/MIT` is not `https://opensource.org/license/MIT` — because the equivalence lives in that site's redirects rather than in SPDX, and encoding it would make Ol assert third-party routing as a fact.

Where SPDX gives one URL to several identifiers it is not the deprecated-and-replacement pair the name rule resolves: one GNU page serves four LGPL identifiers, and one OSI page serves both `LGPL-2.1` and `LGPL-2.1-or-later`, which are different licenses. A shared URL therefore names no single license and resolves nothing.

Measured against the declared locations of 15 widely used libraries across five package managers, this resolves very little: 1 of 308 distinct URLs, on a component that already stated its license. Legacy NuGet `licenseUrl` values overwhelmingly name a redirector (`go.microsoft.com/fwlink`), a nuget.org rendering of the license page, a repository blob, or a vendor EULA — none of which SPDX publishes, and the first two of which are not licenses at all. The rule earns its place by resolving canonical URLs such as `apache.org/licenses/LICENSE-2.0` for packages that carry nothing else, not by rescuing the legacy NuGet corpus.

<a id="contract-license-family-classifier"></a>

A PyPI license classifier that names a license family resolves nothing and is [reported as that](cli.md#contract-unresolved-section) rather than only as `ambiguous`. The set is the one PEP 639's appendix enumerates as classifiers that "intend to specify a particular license, but do not specify the particular version or variant", and from which tools "MUST NOT attempt to automatically infer a `License-Expression`" — `License :: OSI Approved :: BSD License`, `... :: Apache Software License`, and twelve others. Recognizing them resolves nothing: a component that states only such a value stays unresolved, and `check` fails closed on it. Beside a license it stands for, the value is a [repetition](#contract-license-repetition). What changes is that a report can say the value can never resolve, so a reviewer asks the publisher or reads the artifact instead of waiting for Ol to gain a capability.

Matching is exact. A classifier comes from a closed vocabulary PyPI validates on upload, and PEP 639 states that new license classifiers must not be added to it, so a value differing at all is not one of these and is not described as one.

Ol resolves no classifier to an identifier. Its own table of what classifiers stand for is used only to recognize a [repetition](#contract-license-repetition) of a license that another claim states. PEP 639 says the remaining classifiers each correspond to one SPDX identifier and permits tools to infer them when analyzing packages, but publishes no machine-readable table for that direction: of PyPI's 89 license classifiers only 29 are derivable from the SPDX name they contain, and the rest embed an identifier or an abbreviation under no consistent rule. Resolving a license from the remainder would make Ol the author of that conclusion rather than a reader of published data, which is the same reason the free-text `License` field is left alone — PEP 639 forbids converting that field without affirmative user action, and no authority defines what `Apache 2.0`, `Modified BSD License`, or `PSFL` denote.

<a id="contract-strict-normalization"></a>
## Strict Normalization

v1 normalization is intentionally strict.

Valid SPDX identifiers or expressions become `matched` and are normalized to official casing.

Examples that remain ambiguous:

```text
Apache License
BSD
GPL
LGPL
MIT/Apache
Dual licensed
SEE LICENSE IN LICENSE
Custom
Commercial
Freeware
```

The tool must not guess that these mean a specific SPDX expression. Later evidence from package metadata or source repository hints may improve confidence, but the original ambiguous evidence remains recorded.

## Unknown Values

These values are treated as `unknown`:

- empty or missing license fields
- `NOASSERTION`
- `NONE`
- `UNKNOWN`

`NONE` is not treated as safe or matched. It is grouped with `unknown` because its policy meaning is difficult and should not be silently accepted.

The raw value should remain in JSON evidence.

<a id="contract-spdx-license-text-matcher"></a>
## SPDX License Text Matcher

`Ol.Core` exposes an immutable matcher for a caller-supplied, versioned collection of SPDX standard license templates. Construction validates the SPDX `beginOptional`, `endOptional`, and `var` rules and indexes required literal anchors. After the index selects a candidate, it is compiled on first use and one compiled program is retained. Threads that first use it at the same time may each compile it, and they keep the same one. Matching accepts UTF-8 document bytes, treats literal template whitespace as insignificant, treats [quotation marks](#contract-spdx-license-text-quotation) as equivalent, ignores [presentation marks](#contract-spdx-license-text-presentation), applies each variable's SPDX `match` expression, and resolves [one identifier](#contract-spdx-license-text-single-answer) or nothing. No match, invalid UTF-8, matching templates that none of the rules below prefers, a second license text inside the document, a document above the configured byte limit, or an exhausted match-work limit resolves nothing rather than guessing or failing the scan.

The template collection is trusted versioned data; the document is package-controlled input. The default document limit is 1 MiB and each template match has a bounded amount of work. The matcher records no policy decision and performs no file or network I/O. A package-manager adapter added later supplies artifact bytes and chooses the template corpus; the current CLI scan pipeline does not yet inspect installed package artifacts.

The work limit counts character and position steps, never elapsed time, so the result does not depend on machine speed or load: the same build of `ol` gives the same result for the same bytes and corpus on every machine. Case-insensitive comparison of non-ASCII letters uses the .NET runtime's invariant case data, which `ol` ships with (`InvariantGlobalization`); a host that embeds `Ol.Core` without that setting takes this data from its operating system, and can differ for letters added to Unicode recently. An earlier version bounded a backtracking regex by one second of wall-clock time: templates with several unbounded variables needed most of that second merely to be rejected, so a busy machine turned a match into no match. A match therefore advances every alternative together instead of backtracking, and the limit exists only for adversarial input; it is far above what any observed license document needs.

A variable's `match` expression may use literals, escapes, `.`, character classes, groups, alternation, and quantifiers. Anchors, look-around, backreferences, every group form other than `(...)` and `(?:...)`, character-class subtraction, every escaped word character other than `\s \S \d \D \w \W \n \r \t \f \v`, and nesting deeper than 64 levels (of groups, or of optional rules) are rejected when the matcher is constructed, and `ol spdx update` rejects a corpus containing them before installing it, because approximating one would silently change what a template accepts. A `match` expression is read as the regular language it denotes. .NET's regex engines disagree with each other, and with that reading, on some repeated groups that can match the empty string, so they are the reference only outside those.

The anchor index is only a filter: a template the matcher would accept must always be selected as a candidate. An anchor is therefore a word the template requires with a non-word character or a document edge required on both sides. A word next to an optional rule or a variable is not an anchor, because the whitespace separating them is insignificant and the document may write the word joined to what the rule matched (`1Redistributions` for a numbered clause). Lesson learned: the anchor finder and the matcher were once two separate readings of the template, and they disagreed in exactly such places, so some documents that matched a template were never offered to it. Both now read the template through one tokenizer, and a test sweeps every bundled template with its optional parts and whitespace omitted to confirm that selection never hides a match. A required word that has an [equivalent spelling](#contract-spdx-license-text-equivalents) selects its template by every spelling: the document may write `licence` where the template requires `license`, so the template is indexed under both, and under the longest word of a spelling that has several words.

A character class is normalized when the template is compiled into sorted, non-overlapping ranges of folded characters, so testing one document character costs the same however many items or repetitions the class was written with, and the counted work stays proportional to the work done.

<a id="contract-spdx-license-text-quotation"></a>

Every variation of quotation marks in literal template text is equivalent, as the SPDX matching guidelines require: straight, curly, angle, backtick, and doubled marks such as ``` ``AS IS'' ``` compare equal, and an apostrophe is one of them. Many npm packages ship MIT with `'Software'` and `'AS IS'`, which states the same terms. A missing mark, or any character in its place other than the [emphasis](#contract-spdx-license-text-tolerated) below, is still a difference. Inside a variable's `match` expression, a quotation mark written alone or covered by a class likewise stands for any one quotation mark. A hyphen, a non-breaking hyphen, a figure, en or em dash, a horizontal bar and a minus sign are equivalent to each other in the same way, one character for one character, so two hyphens do not equal one em dash. Where SPDX distinguishes a deprecated identifier from its successor by quotation style alone, both templates match, and the [rule for several matching templates](#contract-spdx-license-text-single-answer) decides: the standard texts of `BSD-2-Clause-FreeBSD`, `BSD-2-Clause-NetBSD`, and `bzip2-1.0.5` resolve those identifiers, because their templates require more of the text.

<a id="contract-spdx-license-text-presentation"></a>

Marks that present a license text without being part of it are not compared. They read as whitespace in the document and in the template alike, wherever they stand, because the two may wrap the same text differently:

- **Separators.** One of `-`, `=`, `_`, `*`, `~` or `#` repeated three or more times. The SPDX matching guidelines require this for a repeated non-letter character that separates text; other characters, such as the dots of an elision, are still text.
- **Comment indicators.** `//`, `#`, `;`, `--` or `*` that begins every line with text, and a `/* ... */` around lines that each begin with `*`. The guidelines require this too. It applies to the document only, and a document in which any line lacks the indicator is compared as written.
- **Markdown headings and bold.** `#` or `##` at the start of a word, and `**`. The guidelines do not mention them, so this is a decision of Ol. It is taken because the `FSL` and `PolyForm` templates require their heading marks literally, which made a document with a different heading level fail its own template. SPDX's own `tools-java` also skips these marks when they stand alone as a token.

A single `*` that does not stand [where the template has a quotation mark](#contract-spdx-license-text-tolerated), a list bullet, a `#` inside a word as in a URL fragment, and every other punctuation character are compared as before. A variable's `match` expression sees whitespace where a mark stood, so an expression that demands a mark never matches; no bundled template has one.

<a id="contract-spdx-license-text-equivalents"></a>

Spellings that the SPDX matching guidelines make equivalent compare equal in literal template text, whichever of them the template or the document uses:

- **Varietal word spellings.** Every group of the guidelines' equivalent-words list, such as `license` and `licence`, `sublicense`, `sub-license` and `sub license`, `copyright holder` and `copyright owner`, or `and` and `&`.
- **URL scheme.** `http://` and `https://`.
- **Copyright symbol.** `(c)` and `©`.

A spelling is equivalent only as a whole word, so `licenses` is not `licences` and `ftp://` is not `http://`; the list has no plural forms, and none are derived. The guidelines also make the word `Copyright` equivalent to the two symbols. That is not implemented, because a template that requires `Copyright (c)` would then accept `(c) (c)`. The document is not rewritten, so a variable's `match` expression still sees the spelling the document used.

Lesson learned: before this, a bundled text with `http://` changed to `https://`, `(c)` to `©`, or one listed word to its other spelling failed its own template, and for six of them a shorter template then resolved the document alone (`OpenSSL` as `SSLeay-standalone`, `OLDAP-2.0` as `Plexus`, `FSL-1.1-MIT` as `MIT`, `Sleepycat` as `BSD-3-Clause`, and `Caldera` as `Caldera-no-preamble` twice). A test now respells every bundled text and requires the answer of the text as published.

<a id="contract-spdx-license-text-tolerated"></a>

Four further differences are accepted, because each leaves every word of the license in place and changes nothing the license says. Each is tied to one place in the template, so none removes a character from the document wherever it appears:

- **The final period.** The period that ends the template may be missing. Nothing follows it, so it separates nothing. `@types/*` packages on npm ship `MIT` this way. The guidelines compare punctuation, so this is a decision of Ol. A period anywhere else is required, and a period with text after it is not the final one.
- **Emphasis in place of quotation marks.** `*` is accepted where the template has a quotation mark, as in `*AS IS*`. This is a decision of Ol. `_` is not accepted, a missing mark is still a difference, and so is a `*` in place of an apostrophe inside a word. A mark beside a rule counts as an apostrophe unless the template itself shows on the other side of the mark that no word continues, because the rule may accept the rest of the word. Whitespace between the mark and the rule changes nothing, because a document may leave it out.
- **`NONINFRINGEMENT`.** `noninfringement`, `non-infringement` and `non infringement` are equivalent. The guidelines' equivalent-words list has no such entry and says that it is not exhaustive, so this is a decision of Ol. It is a whole word, so `INFRINGEMENT` is still a difference, and a template that puts a rule beside the word, with or without whitespace between them, accepts only its own spelling, because the rule may continue the word.
- **Brackets in the appendix of `Apache-2.0`.** The appendix shows which brackets to replace, and copies in use write `"[]"` or `"{}"`. Either is accepted in that one sentence. This is a decision of Ol. Brackets elsewhere, other marks such as `"()"`, and the same appendix of `ECL-2.0`, `ImageMagick` and `SHL` are still compared as written. Without this rule only the URL inside the text resolved such a copy, and a URL says nothing about the rest of the document. On 2,863 license files from five ecosystems, 50 files that the URL resolved now match the template, and no default answer changed. Under `--strict` the same 50 files no longer resolve, because a text that strict matching rejects contributes no identifier, not even by its URL.

A difference is accepted only when it meets five conditions: the words stay the same, its place can be named in the template, the reading stays the same, no bundled text comes to resolve another identifier, and no real file gets a wrong answer. A test applies each difference to all bundled texts and requires the original answer or none. On 4,559 distinct license files from npm, PyPI, crates.io, NuGet and Go, no identifier was lost or changed, and 27 files gained one: 15 through the final period, 8 through `noninfringement` and 6 through the emphasis, of which 2 needed both of the last two. No file has a comma in place of the final period. Accepting one changed, added or missing period or comma inside the text was measured on the files of at most 6,000 bytes that stay unresolved. It identified no file with a typing error and one file that writes its list markers in another way, and it wrongly resolved two files that also name another license. Text after the license, inserted clauses, changed words, and a quoted `>` prefix were examined and are still differences: real files put separate terms after the license. Only [notices](#contract-spdx-license-text-with-notices) around the whole text are accepted. Ignoring `>` resolved a file that quotes `MIT` beside other terms to `MIT`.

<a id="contract-spdx-license-text-strict"></a>

`ol scan --strict` accepts only what the SPDX matching guidelines describe. It turns off every decision of Ol above: the final period, the emphasis, the `noninfringement` spellings, the brackets of the `Apache-2.0` appendix, Markdown headings and bold, and [notices around the whole text](#contract-spdx-license-text-with-notices). It keeps separators, comment indicators, equivalent words, the URL scheme and the copyright symbol, because the guidelines state those. The mode changes how a text is read and never which evidence is collected, and caches hold documents rather than answers, so both modes share one cache.

A strict answer is always the answer of the default, or none. The license is chosen with every accepted difference, and is then kept only when the document matches its template without them. Choosing among strict matches instead would let a shorter neighbor answer: `BSD-2-Clause-FreeBSD` without its final period would resolve `BSD-2-Clause-Views`. A test applies each difference to all bundled texts and requires this. A [shared text](#contract-spdx-license-text-shared) follows the same rule: strict matching names all of its licenses or nothing, and it names them only when the templates that match strictly stand for every one of them. For the GPL, LGPL and AGPL texts one matching template is enough, because it stands for both grants.

<a id="contract-spdx-license-text-single-answer"></a>

Many templates begin with a variable that accepts up to 5,000 arbitrary characters, written for a copyright notice. Such a template also accepts a document that puts other license terms in front of its own text, so one document can match several templates, and a template can match a document that is not that license alone. Three rules decide what such a document resolves.

- **Several templates match the whole document.** The one that requires the most text resolves it. Required text is the template text outside optional rules and variables, counted without spaces, tabs and line breaks. A template that requires less accepted the rest through a variable, while the other states it as its own terms: the standard `Sleepycat` text also matches `BSD-3-Clause`, and resolves `Sleepycat`. When several templates require the largest amount, no single identifier is resolved. The document names a [shared text](#contract-spdx-license-text-shared) when those templates require the same words, and nothing when they do not.
- **The document also holds the complete text of another license.** Nothing is resolved, because the document states two licenses and names neither alone. The other text must match its template as a part of the document that stands apart from the words around it, and the document must be long enough to hold the required text of both. Without the length condition a license whose text includes a shorter license, as `X11` includes `MIT`, could never resolve. The length is measured twice, and a license is examined when it fits by either measure. One measure counts every character except spaces, tabs and line breaks. The other also leaves out all other whitespace, quotation marks, `*` and hyphens, because a document may write those in another way than the template: otherwise `noninfringement` in place of `non-infringement` would make a document appear too short to hold a license that it does hold. Comparing lengths has two known limits. A license whose text includes a shorter license stays unresolved when its copyright notices are long enough to be the shorter license: `X11`, which includes `MIT`, resolves with 593 added characters and not with 594. Examining both lengths brings that limit forward by at most 15 characters, for 20 of the 384 bundled texts that have one within 4,000 characters, compared with the first length alone. That is accepted, because the answer is then missing and not wrong. The other limit hides a license: an equivalent word of another length, such as `&` for `and`, makes the document appear too short. Among 118,967 pairs of bundled licenses, written one after the other with every such word shortened, it hid the first license in 12: `NLPL`, `TermReadKey`, `any-OSI` or `diffmark` in front of `EUPL-1.0`, `EUPL-1.1` or `Hippocratic-2.1`. A document that repeats one license resolves that license.

- **The document also holds a passage of another license.** Nothing is resolved either. A passage is 16 consecutive words that some template states as its own text, between its rules, where no word belongs to a run of 5 consecutive words of the matching template. Words are compared without the punctuation and whitespace between them, and a variable of the matching template counts with its `original` text. The complete-text rule does not see such a document, because the other license is there only in part or in a variant no template accepts: several X.Org `COPYING` files put an older permission notice in front of the `MIT` text and resolved `MIT`.

The passage rule uses no list of words that Ol chose. What makes text a license's terms is that an SPDX template states it, and what makes it foreign is that the matching template does not. A sentence that only names the license, an author list, a URL, or a packaging note is text of no template and is accepted as before. The two lengths are the only chosen numbers: 5 words tie a document word to the matching template, and 16 words are longer than every notice that was found to coincide with template text (the longest was the ten words of `the Regents of the University of California. All rights reserved`). On 1,114 license files from package caches the rule changed four from resolved to unresolved, each holding terms of more than one license, and none that held one license.

Lessons learned from measuring these rules on the bundled templates and on license files found in package caches:

- Counting optional text as well made the first rule choose a wrong identifier for ten standard texts instead of one, so only required text is counted. The remaining one is `SMLNJ`, whose text without its optional parts resolves `StandardML-NJ`; SPDX deprecated `StandardML-NJ` in favour of `SMLNJ`, and both name the same license.
- A limit on how much text a variable may accept was rejected. Files that repeat one license two or three times exceed any such limit that stops a two-license file, and the number has no basis in SPDX data.
- The first two rules do not cover a document whose own template fails to match. When one more `#` in a Markdown heading made the `FSL-1.1-MIT` template reject its text, `MIT` still accepted it and the document resolved `MIT`. Ignoring [presentation marks](#contract-spdx-license-text-presentation) removes that cause, and a test writes every bundled text in ten presentations and requires the answer of the plain text. When another cause makes the template fail, such as a sentence in front of the text, the passage rule leaves the document unresolved, because what `MIT` accepted in front of its own text is text of the `FSL-1.1-MIT` template. Restrictive terms that SPDX has no template for still resolve `MIT` when they stand in front of the MIT text, and are only [recorded as unexplained](#contract-spdx-license-text-unexplained). [The plan](../plans/plan_license_text_misresolution.md) records what was measured and the options.

<a id="contract-spdx-license-text-shared"></a>

SPDX publishes some license texts for several identifiers. The `GPL-3.0` text does not say whether the author grants `GPL-3.0-only` or `GPL-3.0-or-later`, and `MPL-2.0` and `MPL-2.0-no-copyleft-exception` have one text. Such a document resolves no single identifier, but it does show which text it holds, so the candidate records every identifier of that text as kind `shared-text`, with status `ambiguous`:

```text
GPL-3.0 text  -> shared-text  GPL-3.0-only; GPL-3.0-or-later
```

The identifiers are the ones whose templates match the document equally well and require the same words in the same order. The length alone does not show that: `MIT-advertising` and `X11-no-permit-persons` require 967 characters each, and both match a document that holds the two texts one after the other. In the bundled data, every group of templates that one license text matches equally well requires the same words. A matching template of a GNU text adds both its `-only` and its `-or-later` identifier, whichever of the two matched, and the deprecated `GPL-3.0` and `GPL-3.0+` are not repeated. The second rule is needed because the templates of one GNU text can differ in the optional appendix. A GFDL text is published for up to six identifiers, and all whose templates match equally well are recorded. The rules for a second license in the document apply unchanged. A URL that names another license leaves the document unresolved, and a URL that names one of the identifiers does not select it, because the shared text itself can hold that URL.

[Reconciliation](#contract-shared-text-agreement) compares the shared text with the declaration. When no source resolves an expression, the component is `ambiguous` and shows the shared identifiers, followed by every other value stated for it, such as `GPL-3.0-only; GPL-3.0-or-later, SSPL-1.0 (?)`, because such a value can be what stops the component. Free text that holds a `;` is shown as `stated as "…"`, because policy reads `;` only in a set of licenses that Ol wrote. Policy then admits it when the allow-list holds every one of them and allows every other value stated for the component, or when a baseline acknowledges it.

A shared text leaves the other claims of an `ambiguous` component in its policy evaluation. Every candidate of such a component that states a value must be allowed as well, including one entry of an SBOM listing, whose status is `ambiguous` although its identifier is known. Free text is no exception: Ol cannot read `GPL` or `See EULA`, so it cannot say that the value names no other license. A package that declares only such a value and ships an allowed shared text stays `ambiguous`, and a baseline entry can admit it. A `matched` component is evaluated by its resolved expression alone.

Lessons learned: before this, such a document was recorded as unidentified, so the npm package `apsystems`, which declares `ISC` and ships the GPL-3.0 text, resolved `ISC`. And where the appendix let only the template of the deprecated `GPL-2.0` match, the document resolved that identifier alone, so packages that declare `GPL-2.0-or-later` and ship the GPL-2.0 text were reported as `conflict`. A first version set aside every `ambiguous` claim beside a shared text. An SBOM that lists `GPL-3.0-only` and `SSPL-1.0` then passed an allow-list without `SSPL-1.0` as soon as the GPL-3.0 text was read, because the status alone does not tell whether a claim names a license. A second version searched the free text for identifiers and missed `MIT+SSPL-1.0`. The search admitted each spelling it did not know, so the policy now makes no exception for free text.

The template of `LGPL-3.0` can also hold the whole GPL-3.0 text. A document that holds both texts still resolves nothing, under the rule for the complete text of another license.

The normal scan preparation constructs one matcher from the active SPDX snapshot. Bundled data loads the embedded compressed corpus; `ol spdx update` installs a version-matched corpus; a custom or legacy directory without `license-texts.bin.br` remains valid for identifier and expression normalization but constructs an empty matcher. A present corpus whose version differs from `licenses.json` is rejected instead of combining two SPDX snapshots. Corpus format version 2 records the total UTF-8 template byte length so runtime loading can retain all templates in one exactly sized owned buffer; format version 1 remains readable for installed-data compatibility. Matcher construction happens once per active `SpdxData` instance and package-controlled document bytes are never retained by it.

Corpus decoding bounds both compressed input and decompressed strings, validates declared lengths and UTF-8, and rejects truncation or trailing decompressed data. Non-seekable input is copied only through the same compressed-size bound before decoding.

<a id="contract-spdx-license-text-unexplained"></a>

An identified document can hold words that are not part of the license, because a template variable accepted them or because only a URL names the license. The evidence records how many such words no rule explains, and the line and the start of the first ones. This changes no answer. `ol` cannot tell a restriction from a harmless remark, so [the reports show the words](cli.md#contract-unexplained-text), and a user can choose to [fail on them](cli.md#contract-check-fail-on-unconfirmed).

A word is license text when it belongs to 5 consecutive words of the template. The other words are judged line by line, wherever they stand, and these forms are explained:

- **A title.** Every word is part of the identifier or the SPDX name, or is a common word such as `the`, `license`, `version` or `released under the terms of`. Other names of one license, such as `Expat`, count only for that license. `This software is not released under the MIT License` is not a title, because `not` is none of these.
- **A copyright notice.** It names a holder or a year. A year is a number from 1900 to 2099, so `30 days` names none. With the year first, as in `Copyright 2024 Example`, the rest of the sentence is not read. Without one, or with the year later, every word has to be one that can belong to a name, so `© Commercial use is prohibited` is counted. Two words or fewer before a year can be written without capitals, as in `Copyright jane doe 2024`, and `(c)` alone needs a year because it also numbers a list item. It begins with `Copyright`, `(c)`, `©` or `All rights reserved`, which only title words or `Portions` may precede. Every sentence of the line, including one that begins with such a mark, has to be a notice or a title on its own, so `(c) Commercial use is prohibited` after a notice is counted. A sentence ends with `.`, `!` or `?` and whitespace, or with a mark such as `。` that needs no whitespace. The period of an initial or an abbreviation such as `Inc.` ends no sentence when every word up to the next end of a sentence can belong to a name: a word with a capital, a year, an address, a word such as `and` or `affiliates`, or the word between `The` and `authors` or `contributors`, as in `The containerd Authors`.
- **An address.** A web or mail address adds no words to a title and ends no notice.
- **A name inside the license text.** At most 12 words without a second sentence, which share a line with the license text before or after them, as in `Neither the name of <name> nor the names of its contributors`. In the sample below, the longer passages in such places were sentences.

Nothing is recorded for a document that identified no license or whose [text failed to match](#contract-spdx-license-text-declared-url), because none of it is confirmed. That differs from a recorded count of zero.

In 2,863 license files from five ecosystems, 95 of the 2,392 measured files hold unexplained words. They include code under another license and dual licensing that the answer does not show, and also product names, author lists and remarks on where code comes from. Judged by their files and declared value alone, they belong to 112 of 3,405 package versions, 48 of which declare no license.

A count of zero does not show that a document adds no condition:

- A condition that holds only words that can belong to a name, as in `© COMMERCIAL USE PROHIBITED`, is read as a holder. So is one after `Copyright` in a script without capitals, and anything after `Copyright (c)` or `Copyright ©`.
- A condition written inside a copyright line without ending a sentence, such as `Copyright (c) 2024 Example, non-commercial use only`, is read as part of the notice. One file in the sample has such a remark: `covers everything not specially attributed to others below`.
- The end of a sentence is not seen when no whitespace follows the period, when all that follows an initial or an abbreviation is written like a name, as in `X. COMMERCIAL USE PROHIBITED`, or in a script whose marks are not listed above.
- A condition of at most 12 words in the place of a name is read as the name.
- The page an address leads to is not read.

<a id="contract-spdx-license-text-declared-url"></a>

A matcher constructed with the active license index also reads the license URLs the document itself contains, resolved by the same [`seeAlso`](#contract-spdx-license-see-also) rule a declared location uses, and subject to the same single-identifier requirement as the templates. A document that names one license by URL and no other, and does not reproduce its text, resolves that license; a document whose URL names a license its reproduced text does not resolves nothing.

When no template matches and only a URL names the license, the document must also hold no [passage of another license](#contract-spdx-license-text-single-answer), measured against the template of the license the URL names. A URL of a license can be part of that license's own text, as it is in `Apache-2.0` and `Unlicense`. A document that puts the text of another license beside such a text matches no template as a whole, so before this rule the URL alone resolved it: `Apache-2.0` followed by `BSD-3-Clause` resolved `Apache-2.0`. A license the corpus has no template for explains no words, so a passage of any license leaves such a document unresolved.

A document that reproduces the text of the license its URL names has failed to match that text. The URL is often part of the text and does not say how the two differ, so it resolves nothing, unless the text matches once [notices around it](#contract-spdx-license-text-with-notices) are removed. A document reproduces the text when it holds at least half of the different runs of 5 words in the template. A run that the document repeats counts once, so a short notice repeated for many files stays a notice. In 2,863 distinct license files from five package ecosystems, 102 were resolved by a URL alone: 58 hold more than 90% of those runs and 44 hold fewer than 6%, so any line between the two separates them the same way.

The name of such a license is kept, because the document is evidence about it. Its candidate has status `unknown`, keeps the identifier only as its raw value, and reports `license_not_recognized`. Alone it resolves nothing, and no allow-list admits it. When an expression resolves the component, the component is a `conflict` if that expression does not name the license. The listings are then compared with the expression and not with the failed text. When no expression resolves it, the component is a `conflict` if a [shared text](#contract-shared-text-agreement) beside it does not name the license, or if a listing without a relation holds no entry that does. Each listing is then read alone: a detected listing of `MIT` and `Apache-2.0` does not settle a declared one of `MIT` and `BSD-3-Clause`. An ambiguous component that names it passes only when the allow-list also holds it, and no baseline acknowledges it when the allow-list does not. Without this, a package that declares `MIT` and ships a changed `Apache-2.0` text would go from `conflict` to `matched` `MIT`, and a package that ships that text beside the GPL-3.0 text would pass where only the GPL is allowed. Beside an expression that names it, the expression stands and the document is listed as [unidentified](cli.md#contract-unidentified-documents).

This gives up answers that were right. Those 58 files were read: none adds a restriction, and two reword a term. In the same sample, 42 files fail today, and 15 package versions without a declaration depend on them, judged by their files alone. A component that declares its license still resolves. Before this rule, such a document resolved nothing only when it also held 16 consecutive words that were not in the text, so `Commercial use is prohibited.` after the `Apache-2.0` text, or a grant rewritten to be non-commercial, still resolved `Apache-2.0`.

The rule has these limits:

- A document that holds less than half of the text, such as a notice, still resolves the license its URL names when it holds no passage of another license. Any other words in it are only [recorded](#contract-spdx-license-text-unexplained). Of the 44 such files, `mimic-concordia` puts a package under `BUSL-1.1` and names `Apache-2.0` for a dependency, and resolves `Apache-2.0`.
- A document that a template matches is not measured, so terms that the template accepts through a variable do not change the answer, as [described above](#contract-spdx-license-text-single-answer).
- A license the corpus has no template for is not measured.

<a id="contract-spdx-license-text-with-notices"></a>

When a document that names a license by URL fails to match its text, notices are removed from its start and its end, and what is left is matched again as a document of its own. Many `Apache-2.0` files put a copyright line and the license's own notice in place of the appendix, or a copyright line in front of the title, and the template has no place for either. This is a decision of Ol.

```text
Document = { Notice } LicenseBody { Notice }
Notice   = CopyrightLine | OptionalBlock
```

- Only whole notices at the start and the end are removed. Blank lines, rules such as `----`, and comment marks are passed over. Any other character that fits no notice stays, and the template refuses it.
- The rest has to match as any document does, including [shared texts](#contract-spdx-license-text-shared) and [passages of another license](#contract-spdx-license-text-single-answer), and to resolve to the license the URL names. Removing a notice never decides the answer.
- `--strict` removes nothing.

An `OptionalBlock` is a sentence, or a paragraph such as a heading, that the template of the license marks as optional. `Apache-2.0` marks its title and its appendix, which holds the notice. The words and the punctuation between them have to be the same, and the document may end no sentence inside it. Only line breaks, quotation marks, brackets and comment marks may differ. So a notice that is cut off after `you may not use this file`, or split there by a period, stays.

A `CopyrightLine` has to fit this grammar from its first character to its last one. A comma joins words or marks, and only spaces and tabs may stand between them:

```ebnf
CopyrightLine = ( Mark, Years, [ Holder ] | WordMark, Project ), [ "." | "," ], [ "All", "rights", "reserved", [ "." ] ] ;
Mark          = WordMark | "(c)" ;
WordMark      = "Copyright", [ "©" | "(c)" ] | "©", [ "Copyright" ] | "(c)", "Copyright" ;
Years         = YearRange, { ",", YearRange }, [ "," ] ;
YearRange     = Year, [ ( "-" | "–" ), [ Year | "present" ] ] ;
Holder        = Project
              | LongName, Role
              | LongName, [ "," ], Organization, [ "." ], [ Further ]
              | ShortName, [ Further ] ;
LongName      = [ "The" ], NameWord, [ NameWord ], [ NameWord ], [ NameWord ] ;
ShortName     = [ "The" ], NameWord, [ NameWord ] ;
Project       = "The", Identifier, Role ;
Role          = "Authors" | "Contributors" | "Developers" | "Team" ;
Organization  = "Inc" | "Ltd" | "Limited" | "LLC" | "Corp" | "Corporation" | "Co" | "Company"
              | "GmbH" | "AG" | "S.A" | "B.V" | "Foundation" ;
Further       = "and", [ "its" | "the" | "other" ], ( "Authors" | "Contributors" | "Affiliates" | "Subsidiaries" | "Others" ) ;
```

- An `Identifier` is a word that begins with a letter, that the grammar does not quote, and that does not begin with `licen`, because that names a license. A `NameWord` is one that also begins with a capital. So `All` or `Inc` is never a part of a name, and a name without a capital is read only in `The fast_float authors`.
- A word can hold `.`, `-`, `_` or an apostrophe between two letters or digits, as in `Determined.ai`. A `Year` is from 1900 to 2099, and is a word of its own in `2013-2017`.
- Only `Organization` depends on case.
- `(c)` alone needs a year, because it also numbers an item of a list.
- A holder that no `Role` or `Organization` shows to be one has at most two words. Three are enough for a condition such as `COMMERCIAL USE PROHIBITED`.
- A line of more than 63 words and marks is not read.

**When a position is fixed.** Reading a rule fixes nothing. Every rule returns all positions at which it can end, and a line is a notice only when the end of the line is one of them. So an optional part that is there only in part, as in `Example. All rights`, refuses the line, and no rule takes words that a later rule needs. A test reads the grammar from this document and compares it with the code for every sequence of up to four words and marks from a set of 19, after each of four beginnings. The set does not hold every quoted word, so another test puts each of them into eight fixed lines.

**Where a part begins and ends.** Each character belongs to one part of the document. A line with a word belongs to the notice or the text that the word belongs to, up to the line break. When a sentence ends inside a line, only the marks that touch its last word belong to it. Lines without a word between two parts may hold only decoration, such as `----`. A mark in front of a notice, such as `©`, therefore never belongs to the notice above it.

The two marks of a block comment stay together. When what is left begins or ends inside a comment, all marks of that comment are erased, as they are for a comment around a whole document. Otherwise `/*` would stay without its `*/`, and the answer would depend on which end has the notice.

The grammar is closed: a form that is missing costs an answer and accepts nothing wrong. Before adding one, show which real files need it and which conditions it would also accept.

In 2,863 license files, 32 files resolve again, 28 as `Apache-2.0` and 4 as `Unlicense`. No other answer changed. 34 package versions without a declaration depend on them. Files that stay unresolved although they hold the whole text include a list of other licenses for parts of the code, an exception to the license, a reworded notice, a copyright line with a web address, a holder of three words, and a holder such as `2014-2024 xarray Developers` without a copyright mark.

Known limit: a grammar reads forms and not meanings. A condition that has the form of a holder, such as `Copyright 2024 Noncommercial Only` or `Copyright 2024 No-Commercial-Use`, is removed, and the report does not show it either.

Lesson learned: two earlier versions asked whether each word can belong to a name. The first reused the rules that [explain words for a reader](#contract-spdx-license-text-unexplained), and resolved `Apache-2.0` for a text followed by a cut-off notice, by `This software is licensed under the Expat License.`, or by `(c) No Commercial Use`. The second had rules of its own, and still removed `(c) pay authors` and `Copyright 2024 Example Inc. No Commercial Use`. A list of words that are allowed or forbidden has no end. The third had the grammar, and read it greedily, so the code accepted lines that the grammar refuses, and the reverse. A rule that decides has to read the whole line and refuse what it does not name.

This exists because reproducing a license text and pointing at it are both declarations, and recognizing only the first made the second invisible to the ambiguity rule rather than merely unrecognized. A `LICENSE` file that carries the Apache-2.0 notice paragraph and the canonical Apache URL states its license as plainly as one that reproduces the text. The reverse case is what makes it necessary: xunit 2.4.1 ships a `license.txt` that puts the project under Apache-2.0 in notice form and then quotes MIT in full for imported code in one subdirectory. Reading templates alone found exactly one identifier there and reported the package as MIT, which is both wrong and the failure mode the single-identifier requirement exists to prevent. GitHub's own license API answers `NOASSERTION` for that file.

Only a URL SPDX publishes for exactly one license resolves anything, so a redirector, a project's own page, and a page SPDX shares between licenses stay unread and unresolved, and a document listing several licenses' URLs resolves nothing. A URL is read where prose ends it, apart from trailing sentence punctuation, and only the spellings [`seeAlso`](#contract-spdx-license-see-also) already ignores are normalized. Evidence records which reading produced the identifier: `spdx-template` for a reproduced text and `spdx-license-url` for a declared URL, so a reviewer knows whether to look in the document for a license body or for a link. A document that only failed to match, and names a license by URL, keeps `spdx-license-url` although it resolves nothing, because the URL produced the identifier in its raw value. A document that gave no identifier keeps `spdx-template`, because that is what was attempted.

Lesson learned: the tests of the single-answer rules used a matcher without license URLs, so they showed that two complete texts resolve nothing while a scan resolved 42 of 182 pairs of 14 common licenses to one of the two. In 2,962 distinct license files from five package ecosystems, 58 of the 221 answers that came from a URL were wrong, against 5 of 2,273 from a template. The passage rule stops 45 of those 58, and leaves one file unresolved that names one license: a `NOTICE` that also reproduces the notices of the projects it was forked from. In a second sample of 2,073 files that the first did not contain, it changed 25 answers, and each of those files holds terms the named license does not have. It does not see a license that is only named, or linked by a URL SPDX does not publish: `https://opensource.org/licenses/MIT` beside the Apache URL still resolves `Apache-2.0`.

<a id="contract-deprecated-identifiers"></a>
## Deprecated Identifiers

If an SPDX identifier exists in the active SPDX data but is deprecated, the component may still be `matched`, but the report records a warning.

Example candidate warning:

```json
{
  "raw": "GPL-2.0",
  "normalized": "GPL-2.0",
  "deprecated": true,
  "warnings": ["deprecated_spdx_identifier"]
}
```

stderr summary should include deprecated identifier warning counts.

<a id="contract-candidate-evidence"></a>
## Candidate and Evidence Records

Each component JSON record retains every license claim once in `licenseCandidates`. Each candidate includes:

- `source`
- `kind`, such as `declared`, `concluded`, `expression`, `id`, `name`, `location`, `license-set`, or `shared-text`
- `raw` and normalized SPDX expression when valid
- classification `status`
- `deprecated` and candidate `warnings`
- one typed `evidence` object describing the provenance that is not already represented by the candidate

The former component-level `evidence` array duplicated `licenseCandidates` and is removed by JSON report schema version 1. Evidence is now subordinate to the claim it substantiates:

Audit evidence is a traceable observation, not an independent license conclusion. It identifies the input field or collected record from which the candidate was derived closely enough for a reviewer to locate and re-check it. Candidate fields hold the observed claim and Ol's interpretation; nested evidence holds only non-duplicated provenance needed to audit that claim.

- SBOM evidence records the exact source field. CycloneDX license `acknowledgement` is retained only when explicitly present; SPDX `licenseDeclared` and `licenseConcluded` are identified by field and are not relabeled as CycloneDX acknowledgements.
- Package registry evidence records the opaque cache-key hash and collection timestamp when known.
- Source repository evidence records the logical repository/ref, collection status, opaque cache-key hash, and detected license-file metadata when known.
- Package artifact evidence records the versioned logical artifact identity, logical path inside that artifact, SHA-256 of the exact document bytes, stable matcher identifier, and SPDX template corpus version. It never records an absolute local path or the document body.

<a id="contract-declared-license-reference"></a>

A publisher that cannot state an SPDX expression often states where its license is instead. Ol retains that as a declared license reference: a kind and the value exactly as the publisher wrote it. The same shapes occur across ecosystems, and one representation keeps them one concept rather than one vocabulary per ecosystem.

| Kind | JSON | Sources | Value |
|---|---|---|---|
| location | `location` | NuGet `licenseUrl`, CycloneDX `license.url`, npm's legacy license collection | The URL as written. |
| artifact path | `artifact-path` | NuGet `licenseFile`, Cargo `license_file`, PyPI `license_files`, CocoaPods `license.file` | The path as written. |
| inline text | `inline-text` | CocoaPods `license.text` | Always empty. Only that a document exists is recorded; a license document is never retained in a cache or a report. |

Because the kind decides what a reviewer does next, an unresolved component's [reason](cli.md#contract-unresolved-section) is derived from it rather than recorded per ecosystem. Inline text is a declaration with no place to name, so it must reach a report as its own outcome and never as an empty location.

A reference is not a license and is not license text. Ol has not read what it names, so a reference is resolved by reading the thing it names, or it stays an unresolved declaration. Measuring the declared locations in three .NET repositories found that most lead to a licensing overview page or a redirector rather than to a license document, which is why the retained fact is where the publisher pointed and not what is there.

The identifier-only exception reads no page: a `location` whose URL the SPDX license list itself publishes as one license's [`seeAlso`](#contract-spdx-license-see-also). That value is a URL spelling of an identifier rather than a pointer to unread text, so it resolves like a [name](#contract-spdx-license-name). Every other kind of reference, and every URL SPDX does not publish, contributes no license value by itself. Separately, the explicit [declared GitHub file collector](source.md) may read a narrowly validated exact file URL and match the returned bytes against a versioned SPDX template corpus; its conclusion is new package-artifact evidence, not trust in the URL declaration.

`acknowledgement: declared|concluded` records the producer's assertion semantics. It is not a verified attestation. CycloneDX `declarations.attestations`, BOM signatures, SPDX annotations, and package verification codes have broader document, conformance, or identity semantics and must not be projected onto a license candidate without an explicit relationship and a recorded verification result. Ol does not emit an inferred `attested` boolean.

<a id="contract-observed-licenses"></a>

CycloneDX `component.evidence.licenses` records what a producer detected rather than what it was told, which is a weaker claim than `component.licenses` and the reason the field exists separately. Ol reads it, because for some generators it is the only license fact in the document: a Go SBOM carries an identifier there for every module and nothing under `licenses` unless the producer was asked to assert its detections.

A detection never replaces a declared value. It supplies a license only where the component declares none. It can still contradict a declaration, and surfacing that is the reason to read the field at all: it is how a scan sees that an SBOM's stated license disagrees with what its own producer found. Agreement is decided by [expression agreement](#contract-expression-agreement), so a detected option of a declared disjunction agrees rather than conflicts.

That relation is read in one direction only here, unlike reconciliation across sources. The declaration must account for the detection; a detection that accounts for the declaration is not agreement, because it says something the publisher did not. Both shapes of "more" are a disagreement to report rather than a value to adopt: a detection offering an option the declaration withheld would widen a license nobody granted, and one requiring a term the declaration omitted would attach an obligation nobody stated. Where a declaration exists, the detected expression is therefore never the reconciled value.

The same holds when the component is merged with a lockfile's row or gains evidence from a registry. Beside a declaration that Ol read, in the same row or in another SBOM row of the package, these rules apply:

- Every single expression, detected ones included, has to agree first, as [cross-source reconciliation](#contract-expression-set) describes. When two of them contradict each other and no other one accounts for both, the status is `conflict`. `MIT` in a lockfile does not settle a detected `MIT OR ISC` beside a detected `MIT AND ISC`, although each of them covers `MIT`. An independent `MIT OR ISC` does settle a detected `MIT` beside a detected `ISC`.
- The result is what the evidence other than the detections states. A detection that says more than that result is a `conflict`: `SSPL-1.0` declared and `MIT OR SSPL-1.0` detected stay a conflict when a lockfile states `MIT`. An independent source that states `MIT OR SSPL-1.0` itself does resolve them.
- When the only declarations are listings and one stays open, a detection that says more leaves the component `ambiguous`, because it can be how the entries relate. A single declaration in another row takes this away: `MIT` declared and `MIT OR SSPL-1.0` detected stay a conflict beside a row that lists `MIT` and `ISC`. Only an entry of a declared listing keeps it open. A classifier alone in its row lists nothing, so it does not turn such a conflict into `ambiguous`.
- When the other evidence resolves nothing, neither does the detection.

The rule that the result is what the other evidence states also applies beside a classifier or another [spelling Ol knows](#contract-license-repetition), from the SBOM or a lockfile, unless every single expression agrees on that one license. Ol does not resolve such a value, but it knows which license the value names. `License :: OSI Approved :: Apache Software License` declared and `MIT OR Apache-2.0` detected stay `ambiguous` when a lockfile row without a license is added, as they are in the SBOM alone, and policy then needs `Apache-2.0` as well as the choice. The same classifier beside a detected `Apache-2.0` resolves `Apache-2.0`. Before this rule, adding that lockfile row made the first component `matched`, and it passed an allow-list that holds only `MIT`.

A declaration whose meaning Ol does not know, such as `Example License` or `LicenseRef-Commercial`, does not have this effect after a merge: a detected `MIT` then resolves the component, although the SBOM alone leaves it `ambiguous`. A classifier that names no license, such as `License :: OSI Approved`, does not have it either.

A collection of several licenses states no relationship between its entries. It stays one unresolved observation: it never concludes an expression and never becomes a disagreement. This applies to `component.licenses` equally, and it constrains the entries and not just the collection — an entry of a collection that resolves to nothing does not itself resolve a license. Leaving each entry as a resolved claim would let a later evidence source find two of them disagreeing and report a conflict that no source ever stated. The individual claims stay readable in the report; only what they conclude changes.

A CycloneDX collection stays open until an expression accounts for every entry of it that counts, as defined below. When another source, or a license text, identifies one entry, the component stays `ambiguous`, because that says nothing about the others: an SBOM that lists `MIT` and `SSPL-1.0` does not become `MIT` when an MIT text is read. `MIT OR SSPL-1.0` from another source does resolve it, because it states how the entries relate. Entries are read as one collection only when one `licenses` array holds them. When several SBOM rows of one package are merged into a lockfile's row, two rows with one entry each are separate claims. The order of the rows does not change the status or the policy result, as [cross-source reconciliation](#contract-expression-set) describes. A detected collection is set aside only when a declaration states a license that the resolved expression accounts for. Policy admits an open collection when the allow-list admits every entry and the other evidence, or when a baseline acknowledges it. The component shows every entry that states a value, also when no other source resolves a license, such as `MIT, Apache-2.0, SSPL-1.0 (?)`. A listing that another source gives as one value, such as `MIT; SSPL-1.0` from deps.dev, is not covered: an MIT text beside it still resolves `MIT`.

An entry Ol cannot read, such as `LicenseRef-Commercial`, counts as a license of the collection, so one readable entry beside it does not resolve the component either. An entry that states nothing, such as `NOASSERTION`, does not count. An entry that is not a valid SPDX expression, such as `MIT OR `, is never compared as one, so an expression from another source does not account for it. An open collection with a readable entry is `ambiguous`; one with none is `invalid` when an entry is a malformed expression.

<a id="contract-license-repetition"></a>

An SBOM can write one declaration several times. A generator can put the PyPI classifiers of a package beside its license field: `requests` has `Apache-2.0` and `License :: OSI Approved :: Apache Software License`. A value Ol cannot read is set aside as a repetition only when Ol knows which identifiers it stands for and another claim names one of them:

| License | Beside it | Result |
|---|---|---|
| `MIT` | `License :: OSI Approved :: MIT License` | `MIT` |
| `Apache-2.0` | `Apache 2.0` | `Apache-2.0` |
| `BSD-3-Clause` | `BSD`, or the classifier `BSD License` | `BSD-3-Clause`. A value without a version or variant stands for every identifier of its family. |
| `GPL-2.0-only` | the classifier `GNU General Public License v2 or later (GPLv2+)` | `ambiguous` |
| `MIT` | the classifier `GNU General Public License v3 (GPLv3)` | `ambiguous` |
| `MIT` | `LicenseRef-Commercial`, `License :: Other/Proprietary License`, or any other value Ol does not know | `ambiguous` |
| `MIT` | `License :: OSI Approved` or `License :: DFSG approved` alone | `MIT`. They name no license. |

The identifiers are two tables of Ol's own, one of PyPI classifiers and one of common spellings, because no authority publishes them. The tables never resolve a license: a component that states only such values stays unresolved, and `check` fails it.

The rule is the same wherever the values stand. When a text or another source resolves the component, every value of a collection that states several is compared with that expression, so `LicenseRef-Commercial` beside the MIT classifier stays open beside an MIT text. A classifier is compared also when it stands alone in its row or comes from a lockfile, because it names a license. Any other single value that Ol cannot read gives way to a license that another source states. Policy sets a repetition aside when any claim of the component names the license, because that claim is evaluated itself. An expression that an SBOM detected can name the license as one choice of several and be allowed for another, so beside it the value is set aside only when the allow-list also admits a license the value stands for: `MIT` and `Apache 2.0` listed, with `MIT OR Apache-2.0` detected, need `Apache-2.0` allowed. The members of a set that Ol wrote, such as `MIT; Apache-2.0`, are compared one by one. Beside a [shared text](#contract-spdx-license-text-shared) only a classifier is set aside; a license field such as `GPL` is still evaluated.

The component `warnings` array aggregates candidate warnings. This preserves unknown-like, ambiguous, invalid, and deprecated values for later evidence sources to reconcile in v2 and v3.

## SBOM Field Reconciliation

SPDX SBOMs can contain both `licenseDeclared` and `licenseConcluded`. Both are evidence.

- If valid license candidates collapse to one expression, status is `matched`.
- If valid license candidates disagree, status is `conflict`.
- Unknown-like values do not create a conflict when a valid candidate exists.

<a id="contract-expression-agreement"></a>

Two valid expressions collapse to one when neither withdraws what the other states. Ol decides that with two rules, matching the two ways a source can say less than another without contradicting it. Otherwise they disagree and the status is `conflict`.

**A choice is covered by a wider choice.** Compare **top-level disjunct sets**: the exact normalized text between top-level `OR` operators. When one set contains the other, the two agree. A disjunction states a choice the publisher offers, not a claim that every option applies at once, and repository license detection answers with the one file it found at the repository root, so it names one option out of several by construction. Reading that as disagreement makes every dual-licensed package a conflict, which is the ordinary case in some ecosystems, and leaves a scan that collected more evidence worse off than one that collected none.

**A single license is covered by an expression that names it.** When one side is one license — with or without a `WITH` exception — and the other names that license among the licenses it requires, the two agree. This rule exists because a repository-level detector cannot express a conjunction at all: `(MIT OR Apache-2.0) AND Unicode-3.0` beside an observed `Apache-2.0` is one source stating the terms and another naming a license those terms already list, not two sources disagreeing. Without it, every Rust project reaching `unicode-ident` reported a conflict that no source ever stated.

It is restricted to a single license on one side, because two compound expressions can share a license and still require different terms: `MIT AND Unicode-3.0` and `MIT AND BSL-1.0` remain a disagreement. A choice that repeats one license, such as `MIT OR MIT`, counts as that single license. `WITH` binds to the license it modifies rather than acting as an operator, so `Apache-2.0 WITH LLVM-exception OR MIT` is not satisfied by a bare `Apache-2.0`, which is not among the options offered.

<a id="contract-expression-set"></a>

**More than two expressions.** Reconciliation keeps the expressions that no other one accounts for. An expression that accounts for several others replaces all of them, so `MIT`, `SSPL-1.0` and `MIT OR SSPL-1.0` resolve to `MIT OR SSPL-1.0` whichever comes first. One remaining expression is the reconciled value; two or more are a `conflict`. The order of the evidence decides only what is shown: which spelling of equal choices, and which two expressions of a conflict.

The reconciled value is the expression that accounts for the other, never the narrower observation. That is also the safe direction for policy in both rules: an allow-list permitting only an unobserved `OR` option still passes, and every `AND` term the publisher required is still evaluated, whereas narrowing to the observed license would drop options in the first case and obligations in the second.

<a id="contract-shared-text-agreement"></a>

**A shared text is covered by an expression that names one of its licenses.** A [shared text](#contract-spdx-license-text-shared) does not say which of its licenses applies, so reconciliation takes no expression from it. When the other sources agree on one expression, the text is compared with it: an expression that names none of the licenses makes the status `conflict`, except for the `LGPL-3.0` case below. A text that [failed to match](#contract-spdx-license-text-declared-url) is compared in the same way. A deprecated GNU identifier, such as `GPL-3.0+`, names the text of the current ones, and a license with an exception, written with or without parentheses around the license, names the text it modifies, because the exception is stated apart from the text. `LGPL-3.0` also covers the `GPL-3.0` text, which it incorporates and which GNU asks authors to ship beside it. The reverse is a conflict.

The comparison stays deliberately shallow. Nothing is distributed, simplified, or interpreted beyond what the normalizer established, and relations Ol cannot decide this way remain `conflict` rather than becoming a guess. Equal sets written in a different order agree, and the reconciled value is the spelling of the first candidate in evidence order, which keeps the result deterministic.

For CycloneDX, a single `expression` or a single license `id` can be `matched`. Multiple license IDs without explicit `AND`/`OR` semantics are `ambiguous`, not automatically synthesized into a license expression, and each of those IDs is `ambiguous` too, as [observed licenses](#contract-observed-licenses) requires.

Only the members of the entry and of its `license` object state the license, its `acknowledgement`, and its `url`. A `name` or `url` inside a nested object, such as `properties`, `licensing`, or `expressionDetails`, is not read. Before this rule, a property named `MIT` replaced the `id` of the license it was attached to.

## Lessons Learned

- Comparing normalized expressions as text made collecting more evidence produce a worse result. Measured against a Rust project, adding registry and repository evidence to a lockfile scan turned 164 resolved components into 76 resolved and 94 conflicting, because `MIT OR Apache-2.0` and an observed `Apache-2.0` differ as strings while agreeing as offers. Reconciliation across sources needs a relation between expressions, not equality.
- The disjunct-set relation covered 93 of those 94 conflicts. The single remaining one had a top-level `AND`, and it was read as the shallow relation reaching its limit rather than as a case still to answer. That was the wrong conclusion: it was `unicode-ident`, which `proc-macro2` pulls into nearly every Rust dependency tree, so the one remaining conflict was not a tail case but a permanent finding for a whole ecosystem. A relation measured against one repository can undercount a case that is rare per component and universal per project; how far a single unresolved component reaches is worth checking before calling a relation sufficient.
- Answering it needed no deeper interpretation, only a second relation of the same shallowness. The detector's limitation is the same for `AND` as for `OR` — it names one license because that is all it can name — so the fix was to state that a single license is covered by an expression naming it, not to distribute conjunctions.
- A collection-level status is not enough on its own. A collection of several identifiers was already reported `ambiguous`, but its entries stayed individually resolved, so the first evidence source added afterwards saw two resolved claims disagreeing and produced a conflict the document never stated. Whatever a group concludes has to be pushed down to what its members conclude, or the group's meaning is lost as soon as another source arrives.
- Reading `component.evidence.licenses` needed no new reconciliation rule. Once expression agreement existed, a detection could be compared with a declaration safely, and the only added rule was that a detection does not replace a declared value.
- `Ol.Update` remains a development-time generator. The Native AOT CLI consumes generated SPDX lookup data through `Ol.Core` and must not acquire a runtime dependency on the generator.
- Installing and selecting user-managed SPDX data are separate operations. Explicit selection prevents a network refresh from silently changing the version used by later scans.
- A version argument must resolve through the validated installation inventory rather than through path combination. Treating an arbitrary directory name as a version can escape the managed data root and can make command output disagree with the data a scan actually resolves.

# License Resolution Guarantees

This document defines what Ol may conclude from license evidence, and what a user may rely on when Ol detects a license, reports a component as `matched`, or ends `ol check` with exit code `0`.

It is a target. Ol does not meet all of it yet, and [Conformance](#conformance) lists the known differences. [spdx.md](spdx.md), [source.md](source.md), [packagemanager.md](packagemanager.md) and [cli.md](cli.md) describe what Ol does today. Where one of them differs from this document, it describes the current behavior and this document describes the behavior to reach. A change that closes a difference updates both.

This document fixes no data structure, option name, length threshold, or matching algorithm.

## Design Basis

This specification derives from the [Ol architecture](../Architecture.md), especially the decisions to [preserve evidence instead of selecting a single authoritative source](../Architecture.md#decision-evidence-preservation) and to [separate factual resolution from organizational policy](../Architecture.md#decision-policy-separation).

The matching rules in [spdx.md](spdx.md#contract-spdx-license-text-matcher) decide which document resolves which identifier. They do not define what a resolved identifier guarantees, so they give no basis for deciding whether a proposed rule is acceptable. This document gives that basis.

## Responsibilities

| Stage | Question | Input | Output |
|---|---|---|---|
| **Detection** | What does this document contain? | One document | The licenses found, how each was found, and whether anything is left unexplained |
| **Reconciliation** | Which license expression applies to this component? | Every claim and detection for the component | One expression, or the reason there is none, and the items that stay unconfirmed |
| **Policy** | Is this component acceptable here? | The persisted report and the user's options | Pass, violation, or inconclusive |

Detection does not decide which license a component has. Reconciliation does not decide whether a license is allowed. Policy reads only the persisted report, so it cannot act on a fact that the earlier stages did not record.

## Terms

Detection and collection keep these states apart:

| Term | Meaning |
|---|---|
| **Complete text** | The document holds the text of a license, accepted by a stated matching rule. |
| **Shared text** | The document holds a complete text that SPDX publishes for several identifiers, such as the GPL-3.0 text. |
| **Reference** | The document names a license without holding its complete text, for example by URL or identifier. |
| **Known additional term** | Ol recognizes a term that the detected license does not contain, such as the Commons Clause. |
| **Unexplained part** | Text in a document that no stated rule accounts for. |
| **Unidentified document** | Ol read the document and found no license in it. |
| **Uncollected document** | Ol knows that a document exists but did not read it, for example because the request failed. |
| **No evidence** | Ol found neither a claim nor a document. |

Text is **explained** when a stated rule says what it is: license text, an accepted spelling of it, a copyright notice, or another form that a rule names. Text that a template variable accepts is not explained by that alone. Many SPDX templates begin with a variable that accepts any text, so acceptance does not show that the text is a copyright notice.

Ol does not need to tell a restriction from a harmless remark. `Commercial use is prohibited.` and a sentence about the origin of the project are both unexplained. Recognizing a known additional term gives a more specific result, but safety must not depend on how complete such a list is.

An **independent declaration** is a statement by the publisher that names a license and does not depend on reading the document in question, such as `MIT` in the license field of a package. `SEE LICENSE IN LICENSE.md` is not one, because it only says where to look. A URL or a name inside a document is not independent of that document.

An **unconfirmed item** is an unexplained part, an unidentified document, or an uncollected document that the report records. A known additional term and a contradiction are not unconfirmed items. Ol knows what they are, so they take part in reconciliation.

## Guarantees

<a id="contract-guarantee-detection"></a>

### Detection

Ol reports complete texts, shared texts, references, known additional terms and unexplained parts as different things.

A detected license means that the document contains that text or reference. It does not mean that the license applies to the whole document or to the component.

Ol does not have to report the exact position of an unexplained part. It has to report that one exists.

<a id="contract-guarantee-matched"></a>

### `matched`

A component is `matched` when the collected evidence resolves one SPDX license expression, and no identified evidence is incompatible with it. The expression can hold several licenses, such as `MIT OR Apache-2.0`.

- The absence of a contradiction is necessary and not sufficient. Something must establish the expression.
- When a document is the only basis, every part of that document must be explained, and a reference alone does not establish the license.
- When an independent declaration is the basis, unconfirmed items can remain. Ol reports them apart from the resolved expression.
- A known additional term or a contradiction is never reported as an unconfirmed item beside `matched`.

`matched` does not say that Ol collected every license document of the component.

<a id="contract-guarantee-exit-zero"></a>

### Exit code `0` of `ol check`

Every component in policy scope satisfies the given policy, or a baseline acknowledges it under [its rules](cli.md#contract-policy-baseline). Roots and components removed by `--exclude-packages` are outside the scope, and a [report narrowed by the scan](cli.md#contract-policy-filtered-report) covers only what it holds.

When the policy requires unconfirmed items to be resolved, the unconfirmed items recorded in the report satisfy that requirement too. Without such a policy, exit code `0` says nothing about them.

Exit code `0` does not guarantee that evidence Ol did not collect does not exist, and it is not a statement of legal compliance.

## Decision Principles

1. **Conclude only what the evidence establishes.** Otherwise state what is missing.
2. **Identifying a part is not identifying the whole.** A license found in a document does not explain the rest of it.
3. **Do not promote evidence that failed.** When the text of a document fails to match, weaker information from the same document, such as a URL in it, does not resolve the license. This applies to every fallback, not only to URLs. Independent evidence still can.
4. **Judge unexplained text the same way wherever it stands.** The beginning, the middle and the end of a document follow one standard, unless a stated rule accepts a specific form in a specific place, such as a copyright notice before the text or the appendix of a license.
5. **Do not invent a relation.** Two licenses are not joined with `AND` or `OR` unless evidence states how they relate.
6. **Contradicting evidence never widens what is allowed.**
7. **Order and repetition do not change the result.** The order of collection and repeated equal evidence have no effect on the status or the policy result.
8. **Keep what could not be identified.** It stays visible in the report.
9. **A threshold supports detection and is not a guarantee.** A length or a ratio may decide what to look for. Text below it does not count as explained because it is short.
10. **The user decides whether unconfirmed items are acceptable.** They do not fail a policy by default, and a user must be able to choose that they do. This is separate from `scan --strict`, which selects how texts are compared.

## Expected Results

Each row is one component whose package holds the document. **Declared** is an independent declaration. "Not `matched`" leaves the choice among the other statuses to the implementing change.

The **Today** column is the result of `ol scan` at commit `780754c` on an npm package made for the row, with no registry or GitHub evidence. **Meets** compares it with the expected result.

### One document

| Document | Declared | Expected | Today | Meets |
|---|---|---|---|---|
| Complete MIT text with a copyright notice before it | none | `matched` `MIT` | `matched` `MIT` | yes |
| Complete MIT text, then a copyright notice | none | `matched` `MIT`, once a rule accepts a notice there | `unknown` | no |
| Unknown sentence before or inside the MIT text | none | MIT detected, not `matched` | `matched` `MIT` | **no** |
| Unknown sentence after the MIT text | none | MIT detected, not `matched` | `unknown`, MIT not reported | partly |
| Unknown sentence before or inside the MIT text | `MIT` | `matched` `MIT`, unexplained part reported | `matched` `MIT`, nothing reported | **no** |
| Unknown sentence after the MIT text | `MIT` | `matched` `MIT`, unexplained part reported | `matched` `MIT`, document reported as unidentified | partly |
| Commons Clause before the MIT text | none | Not `matched` | `matched` `MIT` | **no** |
| Commons Clause before or after the MIT text | `MIT` | Not `matched` once Ol recognizes the clause. Until then, as an unknown sentence | `matched` `MIT`; reported only when it stands after the text | **no** |
| Complete MIT text, then complete BSD-3-Clause text | none | Both detected, not `matched` | `unknown`, neither reported | partly |
| GPL-3.0 text | none | `ambiguous`, both grants named | `ambiguous`, both grants named | yes |
| GPL-3.0 text | `GPL-3.0-or-later` | `matched` `GPL-3.0-or-later` | the same | yes |
| GPL-3.0 text | `MIT` | `conflict` | `conflict` | yes |
| Complete BSD-3-Clause text | `MIT` | `conflict` | `conflict` | yes |
| Proprietary notice that Ol cannot identify | `MIT` | `matched` `MIT`, document reported as unidentified | the same | yes |
| Complete MIT text | `SEE LICENSE IN LICENSE` | `matched` `MIT` | `matched` `MIT` | yes |
| Unknown sentence before the MIT text | `SEE LICENSE IN LICENSE` | Not `matched` | `matched` `MIT` | **no** |

### References and failed texts

| Document | Declared | Expected | Today | Meets |
|---|---|---|---|---|
| Complete Apache-2.0 text | none | `matched` `Apache-2.0` | the same | yes |
| Apache-2.0 text whose appendix writes `"{}"` for `"[]"` | none | `matched` `Apache-2.0`, through a rule limited to that appendix | `matched` `Apache-2.0`, through the URL in the text | result only |
| Apache-2.0 text, then an unknown sentence | none | Apache-2.0 detected, not `matched` | `matched` `Apache-2.0` | **no** |
| Apache-2.0 text with its grants changed to paid and non-commercial | none | Reference detected, not `matched` | `matched` `Apache-2.0` | **no** |
| The same changed text | `Apache-2.0` | `matched` `Apache-2.0`, unexplained part reported | `matched` `Apache-2.0`, nothing reported | **no** |
| "This software is NOT licensed under the Apache License", with its URL | none | Reference detected, not `matched` | `matched` `Apache-2.0` | **no** |
| Only the Apache-2.0 URL | none | Reference detected, not `matched` | `matched` `Apache-2.0` | **no** |

### No usable document

| Evidence | Declared | Expected | Today | Meets |
|---|---|---|---|---|
| No document found | `MIT` | `matched` `MIT` | the same | yes |
| No document found | none | `unknown` | `unknown` | yes |
| The document the declaration points to is missing | `SEE LICENSE IN LICENSE` | Not `matched` | `ambiguous` | yes |

## Conformance

### What a user can rely on today

- A `matched` component has one resolved expression. The rules by which sources agree or conflict are in [spdx.md](spdx.md#contract-expression-agreement).
- An unidentified document is [listed by `scan`](cli.md#contract-unidentified-documents) and [counted by `check`](cli.md#contract-check-unidentified-documents), and changes neither the status nor the exit code.
- Exit code `0` means that the components in scope satisfy the given policy or are acknowledged by a baseline. It does not mean that Ol explained their license documents.

### What does not hold yet

| Gap | Requirement | Current behavior |
|---|---|---|
| A URL resolves a document whose text failed to match | Principle 3 | Ol rejects the document only when it holds another license's passage, or at least half of the license's text and 16 consecutive unexplained words. See [the limits](spdx.md#contract-spdx-license-text-declared-url). |
| Text accepted by a template variable counts as explained | Principles 2 and 4 | Terms placed before the MIT text are invisible. The same sentence after the text leaves the document unidentified. |
| Licenses in a document that is not wholly explained are lost | Detection, principle 8 | The document is recorded as unidentified, without the licenses found in it. |
| Unexplained parts are not recorded | `matched`, principle 8 | A document is identified or unidentified. Nothing states that a part was left over. |
| Known additional terms are not recognized | `matched` | The Commons Clause is ordinary unexplained text. |
| No policy requires unconfirmed items to be resolved | Principle 10 | `check` prints a count and no option changes the result. |

These gaps depend on each other:

- Closing the URL gap first would lose correct answers. In a sample of 2,863 distinct license files from npm, PyPI, crates.io, NuGet and Go, 108 files hold at least half of a license text and resolve only through a URL. They belong to 142 package versions that declare no license, 133 of them in Go. Reading `"{}"` as `"[]"` in those files let the template match 50 of the 108, and left 42 of the 142 package versions with a file that resolves only through a URL. The accepted difference must stay limited to that appendix, must be kept apart from what the SPDX guidelines accept, and needs tests that changed grants are still rejected.
- A policy on unconfirmed items can only act on items that are recorded. Offered before unexplained parts are recorded, it would pass the MIT text with a restriction in front of it. An option that covers only unidentified documents could come earlier, if its name and contract say so.

## Open Questions

This document does not decide the following. Each needs a decision before the change that depends on it.

- **Short notices.** A document can hold the license notice that Apache-2.0 recommends and not the license text. It is more than a URL, and it is not a complete text. In the same sample, 44 files resolve through a URL while holding less than half of the text. Whether a stated rule may accept the exact wording of such a notice as establishing the license is open. A URL alone does not establish it.
- **A second complete text beside a declaration.** A package that declares `MIT` can hold the MIT text and the text of a bundled component's license in one file. The second license is identified, and how it relates to the package is not. Treating it as a contradiction would stop packages that only ship third-party notices. Treating it as unconfirmed could hide a real contradiction. Today it is unidentified, and the component is `matched`.
- **Another document beside an explained one.** When nothing is declared, `LICENSE` is wholly explained, and a second document is unidentified, Ol today resolves the first and reports the second. Whether that is enough without a declaration is open.
- **Detections by other tools.** The GitHub license API, and a license detected in an SBOM, name a license without showing whether the document was wholly explained. They are not declarations by the publisher. Whether one of them alone may establish `matched`, as it can today, is open.

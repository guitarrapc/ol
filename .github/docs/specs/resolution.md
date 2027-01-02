# License Resolution Guarantees

This document defines what Ol may conclude from license evidence, and what a user can rely on when Ol detects a license, reports `matched`, or ends `ol check` with exit code `0`.

It is a target. [spdx.md](spdx.md), [source.md](source.md), [packagemanager.md](packagemanager.md) and [cli.md](cli.md) describe current behavior, and [Conformance](#conformance) lists where it falls short. A change that closes a gap updates both sides.

## Why

Matching rules decide which document resolves which identifier. Without a statement of what that identifier guarantees, there is no basis for accepting or rejecting a new rule. This document follows the decisions to [preserve evidence](../Architecture.md#decision-evidence-preservation) and to [separate resolution from policy](../Architecture.md#decision-policy-separation).

## Stages

| Stage | Question | Result |
|---|---|---|
| **Detection** | What does this document contain? | Licenses, how each was found, and whether anything is unexplained |
| **Reconciliation** | Which expression applies to this component? | One expression or the reason there is none, and the unconfirmed items |
| **Policy** | Is this component acceptable here? | Pass, violation, or inconclusive |

Policy reads only the persisted report, so it cannot act on a fact that an earlier stage did not record.

## Terms

| Term | Meaning |
|---|---|
| **Complete text** | The text of a license, accepted by a stated rule |
| **Shared text** | A complete text that SPDX publishes for several identifiers, such as GPL-3.0 |
| **Reference** | A URL, identifier or name of a license, without its complete text |
| **Known additional term** | A recognized term that the detected license does not contain, such as the Commons Clause |
| **Unexplained part** | Text that no stated rule accounts for |
| **Unidentified document** | Read, and no license found in it |
| **Uncollected document** | Known to exist, and not read |
| **No evidence** | Neither a claim nor a document was found |
| **Independent declaration** | The publisher names the license without relying on the document in question, such as `MIT` in a license field. `SEE LICENSE IN LICENSE` and a URL inside the document are not independent. |
| **Unconfirmed item** | An unexplained part, an unidentified document or an uncollected document |

Text is **explained** when a stated rule says what it is, such as license text or a copyright notice. Text that a template variable accepts is not explained by that alone, because many SPDX templates begin with a variable that accepts any text.

Ol does not have to tell a restriction from a harmless remark. Both are unexplained. Recognizing known terms gives a better report, but safety must not depend on how complete that list is.

## Guarantees

<a id="contract-guarantee-detection"></a>

### Detection

Ol reports complete texts, shared texts, references, known additional terms and unexplained parts as different things. A detected license does not mean that it applies to the whole document or to the component.

<a id="contract-guarantee-matched"></a>

### `matched`

The collected evidence resolves one SPDX license expression, and no identified evidence is incompatible with it. The absence of a contradiction is necessary, not sufficient.

- **When resolution relies solely on documents that Ol read**, the expression must come from fully explained ones. A reference does not establish it. Several incomplete documents do not establish it by naming the same license.
- **With an independent declaration**, unconfirmed items can remain. Ol reports them apart from the expression.
- A known additional term or a contradiction is never an unconfirmed item. Ol knows what it is, so it takes part in reconciliation. An additional term prevents `matched` unless the expression accounts for it, as `WITH` does for an SPDX exception.

`matched` does not mean that Ol collected every license document.

<a id="contract-guarantee-exit-zero"></a>

### Exit code `0` of `ol check`

Every component in policy scope satisfies the policy, or a [baseline](cli.md#contract-policy-baseline) acknowledges it. Excluded components and those a [narrowed report](cli.md#contract-policy-filtered-report) does not hold are outside the scope.

When the policy requires unconfirmed items to be resolved ([`--fail-on-unconfirmed`](cli.md#contract-check-fail-on-unconfirmed)), the report must also show that Ol looked for them and that none is left unresolved or unacknowledged. A component without any document has none; `check` states how many there are. A scope from which the caller excluded every component passes, as it does without the option. A report that cannot show that the check was made does not pass, because missing information is not a count of zero.

Exit code `0` does not show that uncollected evidence does not exist, and it is not a statement of legal compliance.

## Principles

These are part of the target. [Conformance](#conformance) lists where current behavior falls short.

1. **Conclude only what the evidence establishes.** Identifying a part of a document is not identifying the whole.
2. **Do not promote evidence that failed.** When the text of a document fails to match, weaker information in it, such as a URL, does not resolve the license. Independent evidence still can.
3. **Judge unexplained text the same way wherever it stands**, unless a stated rule accepts a specific form in a specific place.
4. **Do not invent a relation.** Licenses are joined with `AND` or `OR` only when evidence says so.
5. **Contradicting evidence never turns a failure into a pass** under the same policy, baseline and scope. With `Apache-2.0` allowed, a component declared `MIT` still fails when Apache-2.0 evidence that contradicts the declaration is added. Evidence that settles an open question may pass: with `GPL-3.0-only` allowed, the GPL-3.0 shared text fails alone and passes beside a `GPL-3.0-only` declaration.
6. **Order and repetition of evidence do not change the result.**
7. **A threshold supports detection and is not a guarantee.** Text is not explained because it is short.
8. **The user decides whether unconfirmed items are acceptable.** They do not fail a policy by default, and a user can require that they do. This is separate from `scan --strict`, which selects how texts are compared.

## Expected Results

**Declared** is the value the package supplies: an independent declaration, or a reference to a document. **Today** is the current result for a synthetic npm package without registry or GitHub evidence. **Bold** marks a gap. "Reported" means reported as unconfirmed. `LicenseDocumentExpectationTests` records both, and the number of unexplained words, for a package that declares nothing and ships one of twelve real documents that a template accepts.

### Documents

"Unknown sentence" is `Commercial use is prohibited.` "Before" is ahead of the text or between the copyright notice and the grant, where the template has a variable. "Inside" is between two paragraphs of the fixed text.

| Document | Declared | Expected | Today |
|---|---|---|---|
| MIT text | none | `matched` `MIT` | as expected |
| MIT text, then a copyright notice | none | `matched` `MIT`, once a rule accepts it there | **`unknown`** |
| MIT text, unknown sentence before | none | MIT detected, not `matched` | **`matched` `MIT`**, reported |
| MIT text, unknown sentence inside or after | none | Not `matched`. MIT detected when the sentence is after | `unknown`, **MIT not reported** |
| MIT text, unknown sentence before | `MIT` | `matched` `MIT`, reported | as expected |
| MIT text, unknown sentence inside or after | `MIT` | `matched` `MIT`, reported | `matched` `MIT`, reported as an unidentified document |
| MIT text, unknown sentence before | `SEE LICENSE IN LICENSE` | Not `matched` | **`matched` `MIT`**, reported |
| Two files, each the MIT text with another unknown sentence before | none | Not `matched` | **`matched` `MIT`**, both reported |
| The same two files | `MIT` | `matched` `MIT`, both reported | as expected |
| MIT text, recognized Commons Clause | `MIT` or none | Not `matched` | **Not recognized, so as an unknown sentence** |
| MIT text, then BSD-3-Clause text | none | Both detected, not `matched` | `unknown`, **neither reported** |
| BSD-3-Clause text | `MIT` | `conflict` | as expected |
| GPL-3.0 text | none | `ambiguous`, both grants named | as expected |
| GPL-3.0 text | `GPL-3.0-or-later` | `matched` `GPL-3.0-or-later` | as expected |
| GPL-3.0 text | `MIT` | `conflict` | as expected |
| Unidentified proprietary notice | `MIT` | `matched` `MIT`, reported | as expected |
| None found | `MIT` | `matched` `MIT` | as expected |
| None found | none | `unknown` | as expected |

### References and failed texts

| Document | Declared | Expected | Today |
|---|---|---|---|
| Apache-2.0 text | none | `matched` `Apache-2.0` | as expected |
| Apache-2.0 text with `"{}"` for `"[]"` in its appendix | none | `matched` `Apache-2.0`, by [a rule limited to that appendix](spdx.md#contract-spdx-license-text-tolerated) | as expected |
| Apache-2.0 text, then an unknown sentence | none | Apache-2.0 detected, not `matched` | `unknown`, the license only as the raw value of the evidence |
| Apache-2.0 text with paid, non-commercial grants | none | Reference detected, not `matched` | `unknown`, as above |
| The same changed text | `Apache-2.0` | `matched` `Apache-2.0`, reported | `matched` `Apache-2.0`, reported as an unidentified document |
| The same changed text | `MIT` | `conflict` | as expected |
| The same changed text, and a second file with the GPL-3.0 text | none | `conflict` | as expected |
| "NOT licensed under the Apache License", with its URL | none | Reference detected, not `matched` | **`matched` `Apache-2.0`**, reported |
| Only the Apache-2.0 URL | none | Reference detected, not `matched` | **`matched` `Apache-2.0`** |
| Only the Apache-2.0 URL | `MIT` | [Open](#open-questions) | `conflict` |

### Policy

| Report | Policy | Expected | Today |
|---|---|---|---|
| `matched` `MIT` with an unconfirmed item | Allows `MIT` | Pass, reported | Pass, reported except for licenses in an unidentified document and uncollected documents |
| `matched` `MIT` with an unconfirmed item | Allows `MIT`, requires items to be resolved | Not a pass | Violation, for the documents [the option covers](cli.md#contract-check-fail-on-unconfirmed) |
| `matched` `MIT`, from a version that did not look for unexplained parts | Allows `MIT`, requires items to be resolved | Not a pass | Inconclusive when it holds an identified document or none at all |
| `matched` `MIT`, and no document was read for any component | Allows `MIT`, requires items to be resolved | Not a pass | Inconclusive |
| Declared `MIT`, before and after contradicting Apache-2.0 evidence | Allows `Apache-2.0` | Fails both times | as expected |

## Conformance

Today a `matched` component has one resolved expression, and an unidentified document is [listed by `scan`](cli.md#contract-unidentified-documents) and `check` [counts the components](cli.md#contract-check-unidentified-documents) that have one. [Unexplained text](spdx.md#contract-spdx-license-text-unexplained) in an identified document is recorded, [listed](cli.md#contract-unexplained-text) and counted in the same way. None of this changes the result unless the user asks for it with [`--fail-on-unconfirmed`](cli.md#contract-check-fail-on-unconfirmed). A document that [reproduces most of a license text and names it by URL](spdx.md#contract-spdx-license-text-declared-url) is also a contradiction beside a claim that does not name that license. One without such a URL is only unidentified. Exit code `0` does not yet mean that Ol explained the license documents.

| Gap | Current behavior |
|---|---|
| A URL alone resolves a document | Rejected only when the document [holds at least half of the license text](spdx.md#contract-spdx-license-text-declared-url), so a notice still resolves with any other words in it, except a [passage of another license](spdx.md#contract-spdx-license-text-single-answer). A document that matches once the [notices around its text](spdx.md#contract-spdx-license-text-with-notices) are removed resolves by its text |
| Unexplained text does not prevent `matched` | Terms before the MIT text are reported, and the document still resolves `MIT` alone. In the sample below, 48 of 1,288 package versions without a declaration ship such a document |
| Some conditions count as explained | One inside a [copyright line or in the place of a name](spdx.md#contract-spdx-license-text-unexplained) is not reported. One that has the form of a holder also does not stop a whole license text from [resolving](spdx.md#contract-spdx-license-text-with-notices) |
| Licenses in an unidentified document are not recorded | The MIT text with a sentence after it is an unidentified document, and the report does not name MIT |
| Known additional terms are not recognized | They are ordinary text |
| Some documents that were not read are not known to a policy | `--fail-on-unconfirmed` does not see a license file that could not be read, or one that only GitHub inspected. It counts the components for which no document was read |

One thing to know before closing them:

- **Closing the URL gap costs answers.** The remaining part is notices and bare references. In a sample of 2,863 license files from five ecosystems, 44 files are resolved this way, and 11 package versions without a declaration depend on them. The decision on [short notices](#open-questions) comes first. Texts that failed to match came before, and 15 such package versions [have no answer](spdx.md#contract-spdx-license-text-declared-url) because of them.

## Open Questions

Each needs a decision before the change that depends on it.

- **Short notices.** May the exact wording of a notice, such as the one Apache-2.0 recommends, establish the license? A URL alone does not.
- **A reference beside a different declaration.** `MIT` is declared and the document holds only the Apache-2.0 URL. The reference does not show that Apache-2.0 applies, so it could be a contradiction or an unconfirmed item.
- **A second complete text beside a declaration.** `MIT` is declared and one file holds the MIT text and another license's text. Calling it a contradiction stops packages that only ship third-party notices. Calling it unconfirmed can hide a real one.
- **An unidentified document beside an explained one, without a declaration.** Today the explained one resolves the component and the other is reported, unless the other is a [failed text](spdx.md#contract-spdx-license-text-declared-url) of a license that the explained one does not name. That is a `conflict`.
- **Detections by other tools.** GitHub and SBOM producers name a license without showing whether the document was fully explained. May one of them establish `matched` without a declaration or a fully explained document, as today?

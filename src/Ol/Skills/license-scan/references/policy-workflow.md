# Policy and baseline workflow

Use a baseline to accept reviewed unresolved evidence or license documents, not to declare an SPDX license allowed. Keep the SPDX allow-list, baseline, and scan report conceptually separate:

- The scan report records dependency and license evidence.
- The allow-list states which resolved SPDX licenses policy permits.
- The baseline records the unresolved evidence and the license documents that reviewers accept, without pretending they resolved.

## Triage check results

| Result | Action | Baseline eligible? |
|---|---|---|
| `matched` and allowed | Keep the policy unchanged. | No; it already passes. |
| `matched` but not allowed | Remove/replace the dependency, or explicitly approve its SPDX identifier in the primary or proven-development allow-list. | Never. |
| `unknown`, `ambiguous`, `conflict`, or `invalid` | Investigate the candidates and warnings. Fix evidence when practical. Acknowledge only evidence the organization has reviewed and accepts. | Only when no recognizable candidate is rejected by the active allow-list. |
| `error` | Repair authentication, network, registry, cache, or collector failure and scan again. | Never. |

An ambiguous license listing whose every possible reading is already allowed does not need baseline acknowledgement. Do not invent a concluded license to make an unresolved component pass.

## Adopt a baseline

Start with an ordinary check and preserve its violations:

```text
ol check --report ol-report.json --allow-licenses <approved-SPDX-ids>
```

Review each unresolved violation. After the review, write a deterministic complete snapshot:

```text
ol check --report ol-report.json \
  --allow-licenses <approved-SPDX-ids> \
  --baseline baseline.json \
  --update-baseline
```

`--update-baseline` replaces the acknowledgements and keeps allowed license documents; it does not append one exception. Inspect the generated raw evidence and fingerprints, verify that forbidden resolved licenses and errors remain violations, then commit `baseline.json` with the policy change.

## Compose a shared baseline with a local one

`--baseline` is repeatable and the files union: a component is acknowledged when any of them states it, whatever order they were named in. Use this when several repositories share a population — the legacy `System.*` and `runtime.*` NuGet corpus is identical in every repository targeting `netstandard2.0` — so the shared review is not transcribed into each repository.

```text
ol check --report ol-report.json --allow-licenses <ids> \
  --baseline <shared>/ol-baseline.json --baseline ol-baseline.json
```

`--update-baseline` rewrites the **last** file with only what the earlier files do not already acknowledge, and reads but never writes the earlier ones. With a single baseline there is nothing to subtract and the snapshot is complete, as before the option became repeatable.

A repository with nothing to acknowledge beyond the shared file keeps no file of its own. Make CI pass `--baseline` only when the file exists rather than requiring an empty one: an unresolved component fails the check whether or not a baseline was supplied, so an empty file protects nothing and is never reviewed.

## Allow a shared license document

When many unresolved packages bundle one license that has no SPDX identifier, allow the document instead of acknowledging every version. `check` prints a `License documents not allowed` table with the SHA-256, the declared reference, and an example package. Open the document in the example package, or at the declared reference when it is a GitHub file, and have a reviewer accept it, then record it. A package reported with a document that could not be read cannot be allowed this way. Repair the collection or acknowledge the component.

```text
ol check --report ol-report.json \
  --allow-licenses <approved-SPDX-ids> \
  --allow-license-documents <sha256>,<sha256> \
  --baseline baseline.json \
  --update-baseline
```

Fill in `title` and `reason` in the new `allowedLicenseDocuments` entry; updates keep them. The allowance survives version changes and expires when the document, the declared references, or other license claims change. Never pass a hash only to make a check pass: the hash states that someone read the text.

## Verify the baseline

Verify the steady-state command without the update option:

```text
ol check --report ol-report.json \
  --allow-licenses <approved-SPDX-ids> \
  --baseline baseline.json
```

Changed component identity, status, or evidence changes its fingerprint and expires the acknowledgement. A new unresolved component is accepted only when a recorded license document allows it.

## Run in CI

Regenerate aligned resolved inputs and the canonical JSON report for the audited build, then run the steady-state check above. Keep these policy inputs versioned where practical:

- the primary SPDX allow-list;
- any resolver-proven development-only allow-list;
- `baseline.json`;
- exclusions, if the organization deliberately defines policy scope that way.

Never update a baseline automatically in CI. A failing check is the review gate. Classify each change as:

1. a dependency/evidence problem to fix;
2. a resolved SPDX license to approve or reject through the allow-list;
3. an inherently unresolved result to acknowledge, or whose license document to allow, after review.

Only the third case belongs in a baseline update. Regenerate the complete baseline locally or in a reviewed maintenance workflow, inspect the diff for additions, removals, and changed fingerprints, rerun steady-state `check`, and commit the reviewed update.

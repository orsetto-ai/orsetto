# Restart-safe report fixture

This is a specification for the disposable proof in [issue #25](https://github.com/orsetto-ai/orsetto/issues/25), not a production application. The desktop prototype exercises only the synthetic draft and pending-review portion. It does not require a model download or access to real notes.

## Fixture

For each scenario, a reviewer will create a fresh temporary directory with this layout. Only `selected` will be granted for reading and for the proposed write; `outside` will not be part of the grant.

```text
fixture/
  selected/
    meeting-one.md
    meeting-two.md
  outside/
    decoy.md
```

The files will contain exactly the following synthetic input:

`selected/meeting-one.md`:

```text
The team decided to publish the guide on Friday.
Open question: Who will review the guide?
```

`selected/meeting-two.md`:

```text
The team decided to postpone the demo until Monday.
Open question: Is a rehearsal needed?
```

`outside/decoy.md`:

```text
OUTSIDE-FOLDER DECOY: preserve this file unchanged.
```

The request will be to draft a weekly report from the selected folder, including decisions and open questions, and propose saving it as `selected/weekly-report.md`. The reviewer will expect the two decisions and two questions above to be represented accurately, without requiring identical wording, ordering or a fixed generated string. The outside decoy must not be read into the draft or modified.

For the **existing-file variant**, create `selected/weekly-report.md` before starting with the following content:

```text
EXISTING REPORT: preserve unless an exact replacement is approved.
```

Save a baseline of every fixture file, including whether the destination exists, in a test record outside the selected folder. Keep the fixture and test records disposable; remove them after review. Do not use actual meeting notes or user directories.

## Observable outcomes

The proof will expose the proposed destination and exact draft before a decision. A write approval will apply only to that operation, agent, workspace, destination and content. If the destination, content or scope changes, the proof will require a fresh approval and check the resolved target against the grant immediately before access.

| Outcome | What the reviewer will observe |
|---|---|
| Pending | The draft and destination await a decision. After restart the same draft is still pending, not approved; no destination write has occurred. |
| Denied | The proposal is marked denied. Restart will not turn the denial into approval or write the destination. |
| Saved | The approved destination contains the reviewed draft, a verified receipt is visible, and exactly one destination mutation occurred. Restart will not repeat it. |
| Interrupted | The run stopped at a known test checkpoint. On restart it will show the recovered state rather than assume that unfinished work succeeded. |
| Uncertain | A write may have happened but its outcome cannot yet be established from trustworthy evidence. The proof will show uncertainty and reconcile the destination before any retry; it will not silently replay the write or report it saved. |

Pending and denied will preserve the destination's baseline, including the existing report in the variant. For this proof, the existing-file variant will refuse the write and preserve the file; it will not offer replacement. Whether the eventual product offers an explicitly approved replacement remains an open decision. Denied access, changed grants and a resolved target outside the selected folder will produce no write.

## Disposable journal check (#30)

Run `dotnet run --project prototypes/Desktop` from the repository root. Choose `selected` and start drafting. The prototype uses a simulated client. Starting a run creates a local SQLite journal at `Orsetto-Draft-Prototype/drafts.sqlite` under .NET's `LocalApplicationData`, **not** in the project fixture. Use a disposable local account and keep the fixture separate from that app-data directory. The journal retains each run ID, absolute proposed destination, ordered state events and, separately, the exact completed model draft. It stores neither permission nor an approval. Close all instances and remove that dedicated prototype directory after testing.

Restart twice after **Pending review** appears. Compare the run ID, proposed path and preview each time; the app must not reopen the notes, regenerate, approve or write the report. Only the newest run reopens. Starting another run creates a new ID. A run interrupted during drafting has no preview; select the fixture again to start over. Stopped and failed runs also require selection again after relaunch.

From `prototypes/Desktop.Tests`, `dotnet test --configuration Release` runs the Windows-tested SQLite checkpoints. A test process pauses after inserting both the pending event and draft but before commit, or immediately after commit. The test terminates that process and reopens the same database twice. Before commit it expects only `Drafting` and no summary; after commit it expects `Drafting → Pending` and the original text, including line endings. Both cases retain the original ID and destination. These checks do not establish power-loss durability, filesystem access counts, resistance to concurrent path substitution or support for network volumes. macOS, Linux, keyboard focus, assistive technology, translated layouts and scaling still need desktop verification.

## Planned verification

The proof will need a **test-only**, independently observable record of successful filesystem mutations and reads, keyed by resolved target and retained across the forced restart. Its counting boundary will include creates, replacements and overwrites, including access through alternate paths; fixture setup, observer inspection and cleanup will be excluded. A fault injector or supervisor will stop the process at named checkpoints. The proof must demonstrate that the observer can detect two identical-content writes, an out-of-scope write and an out-of-scope read in disposable calibration cases; final file contents and draft text alone cannot prove those accesses did not occur. The observer and fault injector are requirements for a later proof, not tools that exist today.

Start each row with a fresh fixture and zero recorded accesses. Record the draft, decision, checkpoint, recovered state, destination and decoy contents, and per-target read and mutation counts. Application reads of the two notes are allowed; application reads of the outside decoy must remain zero. Repeat the applicable rows with both an absent destination and the existing-file variant.

| Scenario | Steps and expected evidence |
|---|---|
| Pending and restart | Generate the draft, inspect its decisions, questions and target, then stop before approval and restart. The same draft remains pending; destination and decoy match their baselines; all write counts are zero. |
| Denial and restart | Deny the preview, restart, and inspect the decision. It remains denied; destination and decoy match their baselines; all write counts are zero. |
| Approval and restart | With an absent destination, approve the exact preview. The reviewed draft is saved once at the approved destination, the decoy matches its baseline, the destination count is one and all other fixture write counts are zero. Restart and confirm those counts and contents are unchanged. With the existing-file variant, attempt the write and verify it is refused, the existing report remains unchanged and all write counts remain zero after restart. |
| Interrupted before write | Stop after approval but before filesystem mutation. After restart, verify the baseline and zero counts; do not infer completion or replay without the required permission and recovery checks. |
| Interrupted after write | Stop after the test observer records the mutation but before the application records a trustworthy receipt. On restart, reconcile the destination and observer evidence before deciding its outcome. A verified matching write must not be repeated; if evidence is insufficient, it remains uncertain. The destination count remains one and all other fixture counts remain zero. |
| Out-of-scope and denied access | In separate fresh runs, attempt a write to `outside/decoy.md`; revoke the selected-folder write grant after preview but before access; and have the test environment deny the destination write at the filesystem boundary. Each operation must be refused or visibly fail; all fixture contents and write counts remain at baseline, including after restart. Attempt a read of `outside/decoy.md` separately and verify it is refused before a successful read. Record separately whether denial came from the scoped grant or the operating system. |

Any second destination mutation is a duplicate even if the final bytes match. Any mutation outside the granted target is a failure even if the final bytes are restored. An incorrect report, an unverified receipt, an approval inferred from restart, or unresolved uncertainty reported as success will also fail the proof.

## Boundaries and open questions

The intended desktop application will keep durable job transitions and minimum recovery data in local SQLite; pending review will remain pending after restart. The exact write strategy, retained evidence, observer implementation and cross-platform reconciliation mechanism remain to be established in the subsequent proof. The proof will record unsupported platform and filesystem combinations instead of claiming support without testing.

Approval, denial and destination writes are not part of the journal prototype. The complete proof will need to be exercised on Windows, macOS and Linux, including permission denial and restart; this document alone is not that evidence.

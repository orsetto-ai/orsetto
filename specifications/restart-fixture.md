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

## Scoped input check (#31, part of #12)

The disposable reader requires Windows 10 or later and a local, drive-letter NTFS subfolder. It does not fall back to ordinary path reads. UNC, mapped network drives, redirected folders, junctions and other reparse points are not supported. Use the exact names above and UTF-8 without a BOM, LF or CRLF, with at most one final line ending. The limit is **512 bytes per note**, not characters. No other files or subfolders are requested.

The folder picker grants only the two named reads for this workflow. The reader also accepts an explicit single-file grant, bound to that file's name and identity; it cannot supply a pair. There is no single-file picker in this two-note workflow. No selection authorizes writes. A live handle identifies the selection until discarded; the journal never restores a grant.

At selection and again on each start, the reader walks from the local volume using relative handles, rejects reparse points and multiple hard links, checks selection identity and reads from the inspected handles. During a batch it withholds delete sharing on directories and write/delete sharing on notes. The simulated client gets the original decoded snapshot only after both notes match. Changes after buffering do not alter the request. Cancellation is cooperative between synchronous local operations on a worker, not an interruption of a kernel call.

From **Ready**, repeat with a fresh selection for each case: move the folder, replace it with an identical copy, delete the second note, lock it exclusively, truncate it, expand it to 513 bytes, or substitute a hard link to the outside decoy. Start must stop before client creation with a distinct status for changed folder, missing, unreadable, empty, oversized or denied input. Choose the folder again to retry. Also try a junction to `outside` as the selected directory or an ancestor, and a file symlink to the decoy where permitted. Do not elevate privileges. Verify status using keyboard focus and the live region; preserve the originals outside the test case.

The Release tests below check the fixture location independently of the reader. On a supported Windows NTFS checkout they capture the client messages and test two substitutions after **Ready**: a hard link to an outside note with the exact expected text, and a junction back to the original folder moved outside the selection. Both must be denied before client creation, even though the junction target retains the original directory identity. Junction setup requires no symbolic-link privilege; setup errors fail the test. This does not test file symlinks.

On non-Windows hosts or unsupported storage, xUnit reports the NTFS-dependent cases as **skipped** with a reason. A separate local-fixture test then expects `Unsupported` (or `Denied` for a reparse-point ancestor), disabled drafting, unchanged files and no journal or client. That test is skipped on a supported checkout. The synthetic UNC rejection, picker-denial and independent journal checks remain unconditional. A skip is not evidence for another platform. These tests do not count kernel reads or prove resistance to every concurrent filesystem mutation; independent read observation remains part of the later proof.

## Disposable journal check (#30)

Run `dotnet run --project prototypes/Desktop` from the repository root. Choose `selected` and start drafting. The prototype uses a simulated client. Starting a run creates a local SQLite journal at `Orsetto-Draft-Prototype/drafts.sqlite` under .NET's `LocalApplicationData`, **not** in the project fixture. Use a disposable local account and keep the fixture separate from that app-data directory. The journal retains each run ID, absolute proposed destination, ordered state events and, separately, the exact completed model draft. It stores neither permission nor an approval. Close all instances and remove that dedicated prototype directory after testing.

Restart twice after **Pending review** appears. Compare the run ID, proposed path and preview each time; the app must not reopen the notes, regenerate, approve or write the report. Only the newest run reopens. Starting another run creates a new ID. A run interrupted during drafting has no preview; select the fixture again to start over. Stopped and failed runs also require selection again after relaunch.

From `prototypes/Desktop.Tests`, `dotnet test --configuration Release` runs the Windows-tested SQLite checkpoints. A test process pauses after inserting both the pending event and draft but before commit, or immediately after commit. The test terminates that process and reopens the same database twice. Before commit it expects only `Drafting` and no summary; after commit it expects `Drafting → Pending` and the original text, including line endings. Both cases retain the original ID and destination. These checks do not establish power-loss durability, filesystem access counts, resistance to concurrent path substitution or support for network volumes. macOS, Linux, keyboard focus, assistive technology, translated layouts and scaling still need desktop verification.

## Exact review check (#32, part of #11)

Use the disposable Windows NTFS fixture above. Review the simulated `Orsetto / WeeklyReport` agent, project folder, proposed create, destination, run ID and complete read-only text. Tab through the review to **Deny this proposal** and **Approve simulation once**. Neither action writes a report. Check keyboard focus returns to the status, the result is announced, and long paths and translated labels wrap at increased scaling.

- Deny, restart and compare the fixture with the baseline. `Declined` is a terminal journal event, not a failure to read the notes. Closing before a decision leaves `Pending`: reopening shows the same preview and permits denial, but approval requires a new picker selection and a fresh run.
- Try the existing-file variant, then create the report after a different preview, or replace the selected directory. Existing reports are never offered for replacement. Failed scope checks block approval; select again and start over. The reader now also probes **metadata only** for the fixed destination at preview and immediately before recording. It uses the selected directory identity and handle-relative NTFS lookup; only a missing final name qualifies.
- Approve an unchanged preview twice. The Release tests inspect an in-memory recorder for one matching request, not a mutation. The journal adds only `SimulationEnded` to the pending history; neither that event nor the original two-event journals convey authority. Reopening never invokes the recorder. The latest pending run and exact draft are checked within the decision transaction.

The recorder checks eligibility under the SQLite transaction and keeps the verified directory handles open through commit. It exposes the observation only after commit succeeds. Release tests cancel at the commit boundary and force an actual SQLite commit failure using a deferred foreign key. Both must reopen as pending with no recorder entry. A separate test opens the original #30 schema without using the current journal writer.

The absence check is a point-in-time observation, **not** an atomic name reservation or permission to create a file. No report writer, receipt, persistent access observer or write reconciliation is implemented here. Actual mutation and crash reconciliation belong to #33. Other platforms and filesystems remain unsupported for review approval.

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

The journal prototype records denial and the end of an approved simulation, but does not write a destination or restore approval. The complete proof will need to be exercised on Windows, macOS and Linux, including permission denial and restart; this document alone is not that evidence.

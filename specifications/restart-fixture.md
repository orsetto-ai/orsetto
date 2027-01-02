# Restart-safe report fixture

This is a specification for the disposable proof in [issue #25](https://github.com/orsetto-ai/orsetto/issues/25), not a production application. The desktop prototype exercises synthetic drafting, review and a create-only report write. It does not require a model download or access to real notes.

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

Use the disposable Windows NTFS fixture above. Review the simulated `Orsetto / WeeklyReport` agent, project folder, proposed create, destination, run ID and complete read-only text. Tab through the review to **Deny this proposal** and **Approve and create report once**. Unlike the earlier simulation, approval now creates a real file. Check keyboard focus returns to the status, the result is announced, and long paths and translated labels wrap at increased scaling.

- Deny, restart and compare the fixture with the baseline. `Declined` is a terminal journal event, not a failure to read the notes. Closing before a decision leaves `Pending`: reopening shows the same preview and permits denial, but approval requires a new picker selection and a fresh run.
- Try the existing-file variant, then create the report after a different preview, or replace the selected directory. Existing reports are never offered for replacement. Failed scope checks block approval; select again and start over. The reader now also probes **metadata only** for the fixed destination at preview and immediately before recording. It uses the selected directory identity and handle-relative NTFS lookup; only a missing final name qualifies.
- Attempt to approve an unchanged preview twice. Only the first decision can proceed. The latest pending run and exact draft are checked within the decision transaction. Legacy `SimulationEnded` remains terminal and does not constitute a receipt.

Release tests cancel at the intent commit boundary and force an actual SQLite commit failure using a deferred foreign key. Both must reopen as pending with no create. A separate test opens the original #30 schema without using the current journal writer.

## Interrupted create (#33, part of #10)

The absence probe does not reserve the name. One consumed approval commits `WriteIntent` and a `report_intents` row keyed by run, with the exact destination, SHA-256 of the reviewed UTF-8 bytes and selected NTFS directory identity. Only that live continuation can create the fixed name. It checks the selection again and uses handle-relative `FILE_CREATE` with exclusive sharing, never open-or-replace. The report is UTF-8 without a BOM, preserving line endings.

After flushing, the writer records the volume serial and file index from the exclusive **create handle**. It keeps that handle and the checked directory chain open through readback and receipt commit. It rechecks the selected directory, file identity, length, every byte and link count, then checks the committed intent again before recording `Verified`. Short reads continue at the next offset; premature EOF or cancellation prevents a receipt. No chat transcript, picker grant or replayable approval is stored.

**Restart limitation:** No handle survives a process exit. Windows can reuse file IDs after deletion. Even a matching directory, file index and byte sequence cannot exclude an identical recreation. A historical receipt records the original save, not the identity of the file now present. **Review required** keeps the preview visible without opening the folder. A fresh selection permits a read-only comparison; mismatches and matches both remain in review. The comparison never issues a receipt or retries a write. Verification of the original interrupted write would need independent evidence of continuity that this prototype does not have.

Comparison distinguishes a match at the time of inspection, a missing or differing target, and an unavailable check (for example, a locked file or insufficient evidence). Neither a match nor a mismatch proves origin. These observations are transient, not receipts. Cancelling the picker makes no decision.

For an unresolved intent, a separate read-only review can record acceptance of the currently existing report, not verification of the original write. A fresh folder grant checks the intended parent and opens the destination without write access or sharing. The exact intended bytes and link count are checked before offering a decision. The warning identifies the temporary lock, says no report will be written, and states that neither origin nor continuity is established. Only a fresh explicit acceptance rechecks the grant and bytes while holding the same exclusive file handle and directory chain through the SQLite commit. The resulting `ReconciledExisting` event records the accepted current match; the preceding `WriteIntent` remains uncertain. Denial, cancellation, missing or changed files, stale decisions, and interruptions before the receipt commit do not issue this event. A matching replacement may be accepted as a current report without being misidentified as the originally written file.

Only the latest run reopens. An unresolved `WriteIntent` or `ReconciledExisting` blocks configuration and new runs in that journal, including from another instance. A historical `Verified` event is terminal and cannot be acknowledged as unresolved. For an uncertain intent, the acknowledgment warns that closing review is final and offers this decision: **I understand this write is unverified. Close this run as unresolved and allow a new run without changing the report.**

For a manual desktop check, Tab from comparison to acknowledgment and check the warning, accessible name and wrapping at increased scaling. Activate with Space or Enter. Check that the polite status announces progress, focus returns to the outcome, and the acknowledgment disappears. Cancellation should return to review. View-model tests cover notifications, not actual keyboard or screen-reader behavior.

Acknowledgment needs no folder grant or comparison. It checks the latest run, state, destination and exact draft against the journal and intent in one transaction. It appends `ClosedUnresolved`, not `Verified`, retaining the evidence and draft. It never reads, writes, retries, approves or deletes a report. Cancellation before commit leaves review open. A stale or competing decision cannot close a different run or append a second outcome. Reopen before starting another run to see the terminal status; a fresh run requires a new selection and its own review.

**Live ownership:** Before committing intent, the Windows writer must create a new global named event keyed by the run ID. It holds the handle across SQLite transactions until the write continuation and handle cleanup finish. Ownership depends only on exclusive creation, never on the event's signal state. Acknowledgment must claim the same name through commit. Starting a run checks the latest state under the SQLite write transaction: it refuses any open intent and also claims the previous pending or verified run on Windows to exclude admission and receipt cleanup races. Contention, an incompatible object or lack of access cannot authorize a takeover. There is no lock file, timeout-based takeover or PID check.

Windows releases process handles on exit. Only after the last handle closes can a fresh operation claim the name. A crash does not close the intent: a user must still explicitly acknowledge it before starting over. This coordinates cooperating copies of this version on one Windows host sharing the same kernel namespace and trusted local journal. Do not mix versions or share the database across machines or isolated namespaces. An unrelated holder can block progress, not establish provenance.

The process tests pause a child after intent before creation and after binding before receipt, outside SQLite transactions. The parent can read the journal but cannot acknowledge or begin a new run. Continuing the child yields one create and one receipt. Killing it leaves zero or one create respectively and requires explicit closure. A separate pause after receipt checks that new-run admission waits for writer cleanup; a conflicting kernel object tests failure without takeover.

The current-state receipt does not resolve the original write effect. Acknowledgment closes that effect as unresolved; neither operation establishes continuity.

An isolated Windows NTFS test explores a narrower continuity mechanism. A trusted test parent
duplicates a synthetic child's directory and exclusive create handles with `PROCESS_DUP_HANDLE`
after the child flushes, then terminates and waits for it. While the duplicates remain open, the
test checks handle identities and bytes, metadata-only `CreateFileW` opens, and rejection of a
fresh data read and renames. An invalid handle cannot be duplicated. After the observer closes
its handles, an identical replacement can be created. This is not a report-writer checkpoint:
the fixture uses path-based `CreateFileW` metadata inspection, not the writer's handle-relative
scope walk, and it does not reconcile a journal or record a receipt. The experiment neither
establishes normal application continuity nor counts independent system-wide accesses. Losing
the observer leaves the existing review-only recovery unchanged.

A second isolated test creates the synthetic report with read sharing enabled,
duplicates the writer's handles and terminates the child. A fresh read-only
open with compatible sharing then matches the retained file identity and bytes,
while new write opens and file or folder renames remain denied. It also checks
that these restrictions remain after the fresh reader closes. This does not
test a new picker grant, count independent mutations or produce a receipt.

On Windows NTFS, the same read-sharing fixture also obtains a fresh synthetic
folder grant after the child exits and calls the actual scoped `CompareReport`
with the retained folder and file identities and expected bytes. The comparison
fails closed as unreadable: its file open does not share the retained writer's
write access. A pre-cancelled comparison is cancelled, and a disposed grant is
denied. A compatible fresh reader still observes the original identity and
bytes afterward. This is not a UI picker test or a recovery receipt.

A third test transfers a reduced-rights duplicate of the retained file handle
to a new synthetic child after the writer exits. After the test supervisor closes
its file handle, the child compares the transferred handle and a fresh reader
against the original identity and bytes, and verifies that writes remain denied.
The child is not a restarted desktop process, and the test does not establish a
fresh picker grant, independent mutation counts or a receipt. These experiments
are not integrated into the writer and do not change review-only recovery.

The Windows NTFS Release tests kill a child before create (zero creates), after flush, after binding and after receipt (one create each). Only the last case retains a receipt. The parent counts successful create callbacks over a pipe and checks two reopens. Tests attempt edits and renames while the handle is held, then delete and recreate identical bytes after interruption without assuming that NTFS reused an ID. A separate matching comparison with the original file proves that a match alone does not promote an intent. Counts cover this writer, **not** independent system-wide access observation.

Separate current-state tests require fresh explicit acceptance, exercise a matching identical recreation, and kill a child before and after the current-state receipt commit. They check the original intent remains unresolved, destination bytes and modification time stay unchanged, competing writes and renames fail while the review handle is held, and the reconciliation worker reports no create. View-model tests count no recorder-observed write and reject missing, changed, locked and cancelled reviews. These checks do not replace the independently observed mutation proof below.

This assumes a trusted disposable journal and local NTFS volume. It cannot detect edits subsequently undone, defend against journal forgery or cloned volumes, or guarantee power-loss durability. A crash can leave an empty or partial file. Other filesystems, macOS and Linux remain unsupported for writes and reconciliation.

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

The independent access observer and cross-platform reconciliation mechanism remain to be established. The complete proof will need to be exercised on Windows, macOS and Linux, including permission denial and restart; this document alone is not that evidence.

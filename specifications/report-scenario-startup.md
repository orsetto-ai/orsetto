# Disposable report-scenario startup

The desktop prototype accepts `--report-scenario <isolated-journal-directory>`
as its complete argument list. Supply an existing absolute directory dedicated
to synthetic data. The application opens its `drafts.sqlite` there, not in the
default profile journal. Reuse that directory to inspect the same run after
closing and reopening the application. No folder grant or approval is restored.
The option does not initialize Foundry Local; the existing scripted client is
used. Invalid option arguments stop startup rather than using the default.
Other existing startup modes are unchanged.
For example, `dotnet run --project prototypes/Desktop -- --report-scenario
<isolated-journal-directory>` passes the option to the app. A shortcut to the
built executable can instead use the same two arguments.

The caller is responsible for making the directory genuinely isolated and
avoiding aliases, concurrent untrusted access, and real data. Validation of the
final directory is not an operating-system identity boundary for its ancestors,
SQLite files, or sidecars. Do not treat this disposable path-based journal as a
production storage design.

For a recovered pending proposal, selecting the current folder at the recorded
destination creates a new, in-memory grant for that current folder only. It
does not prove that the original folder survived restart. The fixed report must
be absent, and the same displayed draft requires a separate approval. The
writer records the newly selected directory identity with the write intent.
Denial needs no folder selection. An interrupted write intent still requires
the existing reconciliation flow and cannot be reauthorized or retried.

This supersedes the older restart fixture's requirement to start a new run to
approve a recovered pending proposal. It does not change the
[interrupted-write limitations](restart-fixture.md#interrupted-create-33-part-of-10)
described there.

## Bounded synthetic run

The report uses a scripted `IChatClient` with a Microsoft Agent Framework
`ChatClientAgent`. A declaration-only tool offers a fixed two-note read; the
dispatcher accepts one well-formed call with no arguments, checks the live
folder grant, reads both actual synthetic files and commits the read result to
the same run before giving it to the client. A nonempty final answer is accepted
only after that actual read. The dispatcher permits at most two model requests
and does not execute provider-supplied paths or other actions. The scripted
report is based on the returned notes. Model text claiming a read cannot create
a read receipt. This does not prove that an arbitrary model's final text is
semantically faithful.

The run journal retains the two synthetic source texts, the read call ID, and
a deterministic extract as the initial synthetic summary. A summary refresh
records a distinct attempt under the same run. Only a nonempty response marked
complete replaces the previous summary. Timeout, cancellation, truncation,
interruption or a superseded attempt preserves the prior summary and the
original notes and draft. A timeout presents a retry-or-review action; it does
not approve or write. The simulation toggle deliberately holds a cancellable
synthetic operation until the bounded timeout. No model or network is involved
in that summary simulation. A pending attempt found after restart remains
unconfirmed and can be superseded by a new explicit attempt.
Generation starts on a worker and cancellation callbacks do not hold up the
timeout record. Two noncooperative generators exhaust the shared in-process
capacity; further attempts report busy until cleanup completes. Late faults
remain observable through the test-facing cleanup task. A completed generator
must still win the journal's cancellation and current-attempt checks to replace
the summary.

The SQLite tables live in the existing disposable draft journal, not the
path-based conversation test host. The same trusted, isolated-directory
assumption and SQLite path/sidecar limitations still apply. The test-host
hard-link ownership problem described in the
[conversation fixture](context-recovery-fixture.md#trust-and-integration-boundary)
is not solved here, and this prototype must not be used as a production store.

## Observable outcomes and limits

| Case | Last successful step | Available action |
|---|---|---|
| Provider drops after the fixture read | Scoped read | Select the fixture and start a new run |
| Summary refresh times out | The previous successful summary, or the pending draft | Retry summary or review the unchanged draft |
| Denied | Denial recorded | No write; start a new run when desired |
| Stopped after write intent | Intent recorded; effect uncertain | Review without retrying |
| Approved and verified | Verification through the live create handle | Show the verified-at-creation reference, without launching it |

After restart, even a historical verified receipt does not establish current
file continuity and does not expose a live verified reference. The synthetic
folder reader and writer support local Windows NTFS only and fail closed on
unsupported platforms and storage. Native Foundry Local, cache/no-egress
integration, macOS and Linux were not tested by this scenario. The separate
#29 native proposal checkpoint has its own documented unsupported cases; the
scripted desktop result is not native model evidence.

## Windows scenario evidence (#35, part of #10)

The isolated scripted application was launched and exercised on Windows 11
Pro (10.0.26300), x64, local NTFS, AMD Ryzen 7 2700X, with .NET 10.0.16
and SDK 11.0.101 targeting .NET 10. Only invented notes and separate disposable
journals were used; no native SDK was initialized on this desktop.

| Criterion or fault | Observed result |
|---|---|
| Grounded fixture report | Both real fixture notes reached the bounded read operation; the pending preview contained their decisions and open questions. |
| Full restart while pending | Closing the window completely and reopening the same isolated journal restored the same run ID, draft and read context. Approval was disabled. Fresh folder selection alone created no report or write event. |
| Separate approval | Explicit approval created bytes exactly matching the journal draft in UTF-8, with one write intent and one verified event. The non-launching reference appeared only after live verification. |
| Restart after verification | Report hash, byte length, modification time and event sequence stayed unchanged. The live reference was hidden; only historical evidence and read-only review remained. |
| Denial | Enter-key activation denied the recovered proposal without a new folder grant. The journal recorded `Declined`, with no report, write intent or receipt. All notes and outside-folder decoys remained unchanged. |
| Provider drop after read | The UI reported failure with the successful scoped read and new-run recovery action. Reopening preserved the same failed run and read context; no draft, report or permission was restored. |
| Summary timeout | A previous successful summary, source context and exact pending draft remained unchanged, including after full restart. The UI offered retry or review; no write occurred. |
| Interrupted write | The automated grounded-write test stops after the saved-file checkpoint, reopens SQLite with the same run ID, checks exact draft bytes and one writer call, and leaves the intent review-only without retry or live reference. This fault was not manually injected into the window. |

The desktop test suite passed 423 tests with one documented platform skip.
Keyboard denial was exercised; screen readers, focus announcements, translated
resources, larger scaling and other desktop platforms were not tested. Native
desktop inference, model cancellation latency, cache behavior and no-egress
remain unverified. These results are a disposable checkpoint, not graduation
or a production support claim.

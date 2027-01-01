# Disposable conversation recovery fixture (#34)

Issue #34 belongs to chat continuity epic #9 and follows the disposable journal
work in #30. This is a test-only prototype, not a production chat implementation.
The recovery service and its host are compiled into the **test assembly only**,
not the desktop app. The app has no conversation screen yet.

## What the fixture checks

The SQLite conversation journal stores original synthetic entries separately
from summaries. Pins and tool-result text remain separate context; they are
data, not instructions or authority to run an action. Each summary attempt is
recorded before generation. Only a nonempty response explicitly marked complete
can replace the previous summary. A smaller retry that cannot cover previous
sources is recorded as partial and leaves that summary intact.

The tests use 80 invented messages, including a constraint in the middle, a pin,
and a tool-result record. Timeout, cancellation and truncation retain the
original entries and a scripted prior summary containing that constraint. The
tests check both a smaller retry and a next turn, and reopen the database. A
synthetic action marker remains single; the recovery service has no action
dispatcher. That marker is not an independent system-wide access observer.
Next-turn summary, source coverage and entries are read in one SQLite
transaction. A coordinated WAL test commits a new summary and appends entries
at the read boundary and checks that the returned context is one snapshot.

A separate test launches the test-assembly service in a child test process.
The child signals from inside the generator, after the service commits its
started attempt. The parent terminates it, waits for process exit and stdout
closure, then reopens twice. The started attempt becomes interrupted and the
previous summary, history, pin and tool result remain. This is a process
interruption check, not a power-loss or storage-durability guarantee.

The generator is scripted. A complete response is a protocol signal, **not
proof that a real model retained every constraint**. A prior summary can omit
meaning even though its source IDs are covered. Real-model semantic fidelity and
context sizing remain unverified. The timeout bounds the generation wait, not
SQLite or request construction. Two noncooperative generators exhaust the
shared host capacity; further requests report busy until work actually ends.
The host remains owned until those generators finish. Unexpected late faults
are observable through `WhenIdleAsync`.

## Trust and integration boundary

The test host accepts an existing disposable directory. Its fixed database name
and reparse-point checks do not make that directory trustworthy: path checks and
SQLite's path-based opens are not atomic. The ownership file coordinates
cooperating instances using the same normalized path, not the database identity.
Tests check stale-store rejection, a reparse-point directory, normalized path
aliases, and exclusion across processes followed by restart.

A separate test deliberately creates a hard link to the same database in a
second directory. Both test hosts acquire different ownership files, and the
second marks the first host's live attempt interrupted. This is evidence of a
real boundary failure, **not** a supported deployment. Concurrent path
substitution and SQLite sidecar substitution are also not prevented. Forged
journals, network volumes and cross-machine coordination are not secured.

The app therefore fails closed: it has no conversation host or recovery service
to call, and a test checks that the host type is absent from the app assembly.
The fixture must only use synthetic data in isolated test directories without
untrusted concurrent writers. Do not copy it back into the app as-is.

Removing this blocker requires an app-owned directory whose identity and access
policy remain trustworthy throughout every SQLite open, including journal,
WAL and shared-memory sidecars, plus ownership tied to the same database
identity across aliases and processes. The current path-based SQLite integration
and check-then-open code do not establish that. A verified operating-system
directory/identity boundary or an appropriate SQLite VFS would need design and
platform-specific tests; a lock name or a one-time path check alone is not
sufficient.

No local-model adapter, Foundry Local, Microsoft Agent Framework orchestration,
desktop UI, localization or accessibility behavior is implemented or verified
by this fixture. It does not change #33's report-write checkpoint.

## Smallest observable next step

After establishing the app-owned directory and SQLite identity boundary, a UI
specialist could add a synthetic-only view-model command that seeds this
fixture, starts a scripted attempt, and presents its status and recovered
context. A separate cancel command and explicit smaller retry or next-turn
action could make the failure path observable without executing any tool or
reading user files. The view should localize complete messages and expose status
to keyboard and assistive technology users. Exercise the actual desktop app,
including restart and focus/announcement behavior, before claiming #34 is
complete. Real-model integration and semantic checks require separate evidence.

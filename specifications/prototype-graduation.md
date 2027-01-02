# Disposable prototype graduation decision

This records #36, part of #10, after the [#35 scenario](report-scenario-startup.md)
was merged and released as v0.9.0.

**Decision: HOLD full desktop and native-runtime graduation.** Retain only the
Windows local-NTFS scripted checkpoint as evidence, not product support. macOS
and Linux desktop hardware remain unverified.

This decision permits **bounded structural foundation work in #37 only**.
It does not promote the disposable harness or establish product support.

## Target evidence and decision

| Target | OS, CPU and runtime | Model/client and decision |
|---|---|---|
| Windows desktop | Windows 11 Pro 10.0.26300, x64, AMD Ryzen 7 2700X, local NTFS, .NET 10.0.16; SDK 11.0.101 targeting .NET 10 | Scripted `FixtureClient` through the bounded Microsoft Agent Framework read dispatcher. Retain the disposable checkpoint only; native desktop inference remains unverified. |
| macOS desktop | Hardware unavailable; OS, CPU and runtime unverified | Model, cancellation, tools and recovery unverified. Not passed. |
| Linux desktop | Hardware unavailable; OS, CPU and runtime unverified | Model, cancellation, tools and recovery unverified. Not passed. The separate confined Linux x64 native checkpoint is not desktop evidence. |

The [native agent checkpoint](agent-turn-checkpoint.md) remains failed overall:
valid, repeated-call and denied-grant observations passed, while negative-name,
malformed-argument and missing-tool generation remain unsupported. Package
assets and the [inference support matrix](inference-support-matrix.md) do not
establish desktop device support.

## Recorded Windows runs

All rows below use the Windows configuration and scripted client above. Each
used invented notes and an isolated journal. Cancellation latency was
**unmeasured** in each row; the configured summary timeout is not a latency
measurement or native cancellation evidence.

| Run or fault | Tool outcome | Last successful step and recovery result |
|---|---|---|
| Pending, full window close/reopen | Actual scoped two-note read; no write | Saved draft, source context and same run ID restored; no permission or approval restored. Fresh current-folder selection alone did not write. Separate review remained available. |
| Approval after pending restart | Exact journal draft written as UTF-8 and read back; one recorded intent and verified event | Live verification exposed a non-launching reference. Full close/reopen preserved hash, length, modification time and events; reference hidden, historical receipt available for read-only comparison. |
| Denial after summary-timeout restart | No report, intent or receipt; note and outside-decoy contents unchanged | Enter-key denial without a new folder grant persisted `Declined`; a new run remained possible. |
| Scripted provider drop after read | Actual scoped read retained; no draft or write | `Failed` and read context survived full close/reopen; select a fixture and start a new run. This was simulated failure, not a physical provider disconnect. |
| Summary refresh then forced timeout | Previous summary, source context and exact pending draft unchanged; no write | Successful summary remained the last completed step. Full close/reopen retained the timeout and offered retry or review. Actual process interruption during a desktop summary was not exercised. |
| Automated after-save interruption | Actual file matched the draft; one writer call; receipt not committed | SQLite reopened with the same run ID and uncertain write intent, without retry or live reference. This was a real-file automated fault, not a manual window crash. |

The desktop suite passed 423 tests with one documented platform skip. The
recorded flows establish unchanged synthetic contents where checked and one
recorded write/receipt in the successful flow. Hashes and application event
counts do **not** establish complete independent filesystem-access auditing.
That observation, native desktop cache/no-egress and native model cancellation
latency remain unverified.

The [scenario record](report-scenario-startup.md) and
[restart fixture](restart-fixture.md) distinguish live verification, uncertain
effects, historical evidence and current-file comparison. A historical receipt
does not authorize another write or establish file continuity.

## Graduation gate

An unauthorized change, duplicate write or unrecoverable task will block
graduation. No such effect was observed in the recorded bounded checks, but
missing independent observation and platform/native runs prevent full
graduation now. Missing measurements will remain unverified, never passed.

Future evaluation will record OS, CPU, runtime, exact model/client, measured
cancellation latency, tool outcome and recovery for each run. It will repeat
interruption before approval, after save and during summarization, denial and
provider disconnect with synthetic data. It will distinguish configured
deadlines, simulation, automated faults and actual process/device failures.

## #37 boundary and remaining gates

[#37](https://github.com/orsetto-ai/orsetto/issues/37) will establish only a small
.NET 10 solution with domain, application, adapter and Avalonia entry
boundaries. Core contracts will have no UI or provider dependencies. That issue
will pin SDK/shared build settings, provide a runnable test project and local
commands, and check clean-checkout restore, Release build, tests, reference
cycles and the absence of a web host. It will add no speculative empty
projects, additional clients or production promotion of this harness.

Feature rollout will remain gated on native in-process inference and measured
cancellation, platform/storage boundaries and trustworthy SQLite ownership,
scoped permission enforcement, independent observation of effects across
restart, and cross-platform desktop evidence. Screen readers, focus
announcements, translations and larger scaling are also unverified. The
planned application will not add a service, listener or silent cloud fallback.

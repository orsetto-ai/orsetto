# Deterministic tests and opt-in model evaluation

Issue #40 separates ordinary fake-client regression tests from native model
evaluation. The former must not initialize Foundry Local or acquire model
weights. The latter is an explicitly authorized, disposable experiment—not
product support or a replacement for deterministic tests. No model assets are
tracked in the repository; a contributor must not assume a local cache exists.

## Fast fake-client lane

Run from the repository root on Windows with a .NET 10 SDK and Python 3.12 or
3.13 available (`Desktop.Tests` invokes Python for sanitized result-handoff
checks):

```text
dotnet test prototypes\Desktop.Tests\Desktop.Tests.csproj --configuration Release --verbosity minimal
```

The `Prototype fake-client tests` workflow runs the same command on
`windows-2025` for pull requests, pushes to `main` and manual dispatch. It also
runs the Python proof-orchestration unit tests below, selecting Python 3.13
before the .NET tests that invoke it. It restores ordinary
NuGet dependencies as needed, but does not download model weights, initialize
Foundry Local or call the live-evaluation entry point. The suite uses scripted
`IChatClient` responses (`prototypes/Desktop/FixtureClient.cs`), controllable
streaming backends and SDK-boundary fakes, plus synthetic data and temporary
directories. Examples include `AgentTurnTests`, `StreamingChatClientTests`,
`FoundryLocalStreamingBackendTests` and `TrainedProofTests`.

The Python proof-orchestration tests are another no-model check, not inference.
From `prototypes/OfflineInference`:

```text
python -B -m unittest test_run.py test_trained_run.py test_agent_run.py
```

They use mocked acquisition/container boundaries and synthetic result
artifacts. They do not execute `run.py --run`, `trained_run.py --run` or
`agent_run.py --run`. On a clean machine, test package restore may use NuGet;
“no model download” does not mean “no dependency restore.”
For a repeatability check, run the .NET test command and the Python unit-test
command twice; compare exit status and passed/failed/skipped test totals, not
elapsed time. Neither run is a model evaluation.

## Separately authorized native evaluation

The live trained proof is available only through manual dispatch of
`.github/workflows/offline-inference-proof.yml`: select `trained`, set
`authorized=true`, and separately set `trained_authorized=true`. It requires
the declared GitHub-hosted Ubuntu runner, Docker, connected preparation for
the pinned public files and locked NuGet packages, and a 180-minute job limit.
The trained container is restricted to Linux x64, with a 4 GiB memory and
memory-plus-swap limit and no network. The runner downloads and hash-checks
the fixed files before copying them into that container; the entire workflow
is not offline. Its disposable context is removed afterward. Direct local
invocation is guarded and is not a supported substitute for the authorized
workflow.

The authorized workflow's trained step invokes:

```text
python3 -B prototypes/OfflineInference/trained_run.py --run
```

This command acquires the pinned public files; do not invoke it without the
separate trained-evaluation authorization. The result exported from
confinement is a fixed, allowlisted numeric record. A failed result, missing
candidate file or model-load/inference error remains failed/unavailable; raw
model output and provider exception text are not evaluation evidence.

This proof registers the acquired candidate under the exact local SDK model
ID `orsetto-qwen25-05b-instruct-generic-cpu:1`
(`prototypes/OfflineInference/TrainedProof.cs`). Its pinned public source is
`techierathore/Qwen2.5-0.5B-Instruct-onnx-genai` at revision
`c056eda7447d7df98eba0950ffabd1f95d7aab55`
(`prototypes/OfflineInference/trained_run.py`). The publisher describes an
Apache-2.0 INT4 CPU conversion; provenance and licensing have not been
independently validated. This is not the separate catalog ID
`qwen2.5-0.5b-instruct-generic-cpu:4` documented in
[`inference-support-matrix.md`](inference-support-matrix.md).

The proof reports first-token and completion milliseconds, update and terminal
counts, peak working-set bytes, second-turn completion, busy rejection,
cancellation/timeout cleanup and an unavailable-name control. For example,
the tracked Linux x64 manager-reinitialization run reports 415.9898 ms first
token, 566.4551 ms completion, 9 updates, 1,562,390,528 peak working-set bytes,
and successful manager reinitialization in
[`OfflineInference/README.md`](../prototypes/OfflineInference/README.md).
These are observations from that fixed prompt, model artifact and container,
not language-quality scores, device requirements, latency guarantees or
cross-platform results. A complete model-quality evaluation metric set is not
implemented here.

The unavailable-name flag is a negative control: it demonstrates rejection of
an intentionally missing name before model loading. It is not evidence that
the target model generated a response. If the requested candidate assets are
missing, invalid, uncached where required, or fail to load/infer, record the
evaluation as unavailable/failed and stop. Never count that as a successful
inference, silently download outside the explicitly authorized acquisition,
or fall back to a cloud provider.

## Existing manual model evidence and limits

The public sanitized record in
[`inference-support-matrix.md`](inference-support-matrix.md) documents a
separately authorized Windows native-SDK exercise of
`qwen2.5-0.5b-instruct-generic-cpu:4`, including streamed text and a synthetic
tool-call round trip. It records Windows 11 x64, Ryzen 7 2700X and .NET runtime
10.0.16; the later cached-model run used SDK 10.0.405. This is existing
documented evidence, not a run performed for #40. It establishes one
machine/model/native-SDK exercise, not an Agent Framework `IChatClient`
evaluation, the distinct trained candidate above, user-cache compatibility,
offline desktop behavior, or supported hardware across platforms.

The #28 trained container evidence in
[`streaming-inference-boundary.md`](streaming-inference-boundary.md) is
separate again: it used its pinned public candidate on confined Linux x64.
Windows/macOS native desktop inference and the intended model evaluation on
each target platform remain device-specific checks. The #36 graduation hold
is unchanged.

## Issue #40 verification record

On 2027-01-02, the Windows fake-client command above ran twice with SDK
10.0.405 and Python 3.13.14: both runs passed 423 tests, failed none and
skipped the same one opposite-platform fixture
(`LocalFixtureFailsClosedOnNonWindowsOrUnsupportedStorage`). Each Python
unit-test run passed all 66 tests. Exit status and test totals matched;
elapsed time was not compared. These checks did not initialize a model.

This lane-only change reuses the separately authorized
[native checkpoint 53316920711](https://github.com/orsetto-ai/orsetto/actions/runs/53316920711),
at revision `75566c4c42ff90f5f948edc4f057abd78913471a`, as its supported
model exercise. The actual hosted log was checked against the numeric record:
the trained job succeeded with `passed=1`, `error=0`, one terminal result,
nine updates and the timings and memory above. The synthetic job was skipped
and is not counted as native evidence. This is historical evidence for the
declared Linux x64 candidate, not a fresh evaluation of this change.

The deterministic `TrainedProofTests` also reject missing names before client
creation or dispatch and reject uncached or changed-path registrations.
Python tests reject incomplete terminal evidence and malformed result
artifacts. Those negative controls cannot establish successful inference.
No model was acquired or initialized for #40; no native desktop, other
hardware, accessibility or translated-UI check was performed.

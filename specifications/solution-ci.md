# Three-OS solution checks

Issue #39, part of #2, will add unprivileged pull request checks for the actual
[solution targets](foundation-solution.md), separately from the opt-in native
inference proof. The [graduation hold](prototype-graduation.md) will remain
unchanged: headless CI will not establish desktop UI or native model support.

## Boundaries

The workflow will run restore, Release build and real synthetic tests on hosted
Windows 2025, macOS 15 Intel and Ubuntu 24.04 runners. Each matrix leg will finish
independently so one failure cannot cancel the other platform observations.
It will select a stable .NET 10 SDK under the existing root SDK policy.

`pull_request` and main-branch `push` will be unprivileged triggers. The token
will have only `contents: read`, checkout will not persist credentials, and
external actions will be pinned to verified full commit SHAs. There will be no
secret inputs, model acquisition, self-hosted runner, cache, artifact upload,
publishing, deployment or privileged follow-up workflow.

Tests will use public synthetic values and isolated temporary SQLite files.
Ordinary check logs will report SDK, build and discovered test results; no
private desktop input will be sent to CI. A failure will fail its job without
`continue-on-error`, a suppression or a success-shaped fallback.

## Verification checkpoint

The controlled negative [run 53354281651](https://github.com/orsetto-ai/orsetto/actions/runs/53354281651)
tested revision `339fcbcac9dcad71a146719925774e865c55fb77`. All three runners
selected SDK 10.0.405, restored and built Release with zero warnings/errors.
Each discovered both test assemblies: six core cases passed and the deliberate
wrong recovered-review expectation failed with Expected Approved, Actual Pending.
All 24 desktop cases passed on each runner. The test step and job failed with
exit code 1, without cancelling the other legs.

The first ARM macOS job remained queued without execution and was not counted
as evidence. That incomplete run was cancelled before retrying the documented
standard `macos-15-intel` label. The Intel observations above are headless tests,
not native desktop or ARM support.

The temporary expectation has been restored exactly to its prior Pending
assertion. No test will be weakened, disabled or replaced in the final net diff.
The restored revision will be observed on all three runners before issue #39
is completed; a valid YAML file or locally passing suite will not substitute
for those actual results.

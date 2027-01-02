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

## Verification

A temporary wrong expectation in the existing recovered-review test will
demonstrate that real test failure propagates on all three runners. It will
then be restored before completion. The final net change will not weaken,
disable or replace that test. Actual run IDs and per-platform outcomes will
be recorded after observation, not inferred from a valid YAML file.

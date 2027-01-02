# Desktop host lifecycle

This covers #38, part of #1, after the [solution foundation](foundation-solution.md).
The [graduation hold](prototype-graduation.md) remains unchanged.

The Avalonia lifetime will own one Generic Host. Its empty builder uses local
in-memory logging settings, not profile files, environment variables, command
line, user secrets, a web server or remote logging. No production job, agent
or storage service will be registered by this foundation.

Repeated starts and stops will share an operation. Startup will have a
30-second bound, with a separate 10-second cleanup wait on failure. Explicit
quit will have a 10-second total wait for cancellation, checkpoint, service
stop and disposal. Callbacks will execute away from the UI thread. Unconfirmed
effects will remain failures; a late callback will not relabel them successful.

Recovery will mean close and relaunch after confirmed cleanup, never rebuilding
the same failed host. An explicit warned Close anyway action will permit normal
window closure without reporting successful cleanup or retrying effects.
Expected failures will expose category-only exceptions; unexpected defects
will remain observable to callers, including late cleanup observers.

The recoverable-service contract will model cancellation and persistence
responsibilities. Tests will use an isolated synthetic SQLite checkpoint,
not application storage. Production jobs, permissions and storage will remain
later work. Forced termination, OS shutdown, assistive technology and other
desktop platforms will require separate verification.

## Checkpoint evidence

On Windows 11 x64 with SDK 10.0.405, these commands passed:

```text
dotnet restore Orsetto.slnx --verbosity quiet
dotnet build Orsetto.slnx --configuration Release --no-restore --verbosity quiet
dotnet test Orsetto.slnx --configuration Release --no-build --no-restore --verbosity minimal
dotnet list Orsetto.slnx package --vulnerable --include-transitive
```

The Release build had zero warnings and errors. All 24 desktop lifecycle and
seven core tests passed, with no skips. No vulnerable packages were reported.
Tests covered one host/service instance, delayed startup failure and cleanup,
quit during startup and active work, repeated quit, SQLite reopen, unconfirmed
checkpoint/cancellation, blocking disposal and late unexpected faults.
The failed-start/quit test measures one two-second total wait with a half-second
scheduler allowance, rejecting two successive full-budget waits; it is not a
native model cancellation-latency measurement.

A service fault racing with explicit quit first reproduced a false successful
stop. The fix observes background execution before disposal; the regression
now reports `ServiceFaulted`. A noncooperative background task also remains
undisposed until its execution actually ends. These are headless service
checks, not manually injected application failures.

The actual Windows foundation window displayed its running state and unavailable
model/file capabilities. Native Quit closed it; a fresh launch followed by native
window Close also closed it. The final rebuilt source was launched and Quit
was exercised again. No Orsetto desktop window remained in the native inventory.
An attempted Return-key delivery was rejected by automation's foreground
preflight, so keyboard operation is not claimed. Screen reader announcements,
focus traversal, translated cultures, scaling, OS shutdown and other desktop
platforms were not exercised. Complete messages use resources and the status
has a polite live-region setting; those declarations are not accessibility
verification.

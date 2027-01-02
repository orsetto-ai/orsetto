# .NET solution foundation

The #37 foundation is structural work only. The
[graduation decision](prototype-graduation.md) remains on hold; this solution
does not promote the disposable prototype or establish product support.

`Orsetto.Core` contains dependency-free domain and application code. Its
in-memory draft review preserves the exact proposed text and destination;
starting or replacing a review is pending, including after recovery. An
explicit decision is not a file grant or permission to write. Persistence,
grant enforcement, filesystem operations, model integration and production
recovery are not implemented here. Immutable review snapshots do not enforce
single-use approval or coordinate concurrent decisions.

`Orsetto.Desktop` is the Avalonia entry and integration boundary. No provider or
storage adapter is implemented yet. Its window communicates that integrations
are unavailable rather than implying they are functional. Core tests reference
only the core; desktop tests cover the [host lifecycle](desktop-host-lifecycle.md).
There is no web host.

Install a stable .NET 10 SDK. `global.json` selects the latest installed stable
feature band within .NET 10, starting at 10.0.100; it does not select .NET 11.
An optional project-local `.dotnet` SDK takes precedence over the host SDK.
It is ignored by Git and does not change the system installation. Using the
`paths` policy requires a .NET 10-or-later host; contributors can instead invoke
their installed .NET 10 SDK directly. A clean checkout still needs that SDK
installed locally or on the host; the SDK itself is never committed.
From the repository root:

```text
dotnet restore Orsetto.slnx
dotnet build Orsetto.slnx --configuration Release --no-restore
dotnet test Orsetto.slnx --configuration Release --no-build
dotnet run --project src/Orsetto.Desktop --configuration Release
```

These are local development commands, not a claim of supported platforms or
completed desktop accessibility, localization, inference or recovery checks.

## Verification checkpoint

The integrated solution restored and built in Release with zero warnings or
errors using SDK 10.0.405 on Windows x64. All seven core behavior tests passed;
the referenced packages had no reported vulnerabilities. The existing
disposable desktop suite also passed 423 tests with one documented platform
skip after the shared build settings were added.

The native foundation window was launched on Windows and its resource-bound
preview and unavailable-integration messages were observed. Native Close was
exercised. An Alt+F4 automation attempt had no safe dispatch path and does not
establish keyboard-close support. Screen readers, high contrast, larger
scaling, translations and macOS/Linux desktop execution remain unverified.
This entry has no file/model commands or restored permissions.

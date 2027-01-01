# Embedded inference support matrix

**Status:** Planning evidence for [issue #26](https://github.com/orsetto-ai/orsetto/issues/26), a delivery sub-issue of [epic #6](https://github.com/orsetto-ai/orsetto/issues/6). This document records candidates and evidence gaps; it does not establish product support or report a successful installation.

## Candidate decision

The proof will investigate the **Foundry Local C# SDK 2.5.0** with a **.NET 10.0.405 SDK** and the selected **`qwen2.5-0.5b-instruct-generic-cpu:4`** model. These selections are not a verified stack:

- Microsoft publishes `Microsoft.AI.Foundry.Local` 2.5.0 and its `Microsoft.AI.Foundry.Local.Runtime` 2.5.0 dependency. The .NET SDK page lists 10.0.405, but this checkout does not have that SDK installed.
- Microsoft’s C# tool-calling example resolves `qwen2.5-0.5b`, sets tool choice to `Required`, and handles a returned function call. This demonstrates the alias in an example, not a successful run on this machine or every model variant.
- Microsoft’s Agent Framework documentation says Foundry Local is **not currently supported in .NET**. The .NET proof therefore still needs an explicit integration decision and evidence; the runtime package alone does not prove an Agent Framework integration.

No model or execution provider was downloaded, and no application code or harness was created.

## Versions and package evidence

| Item | Candidate / observed value | Evidence and limits |
|---|---|---|
| .NET SDK | Candidate **10.0.405** | Listed on the official [.NET 10 download page](https://dotnet.microsoft.com/en-us/download/dotnet/10.0). Not installed or tested here. |
| Local SDK inventory | **9.0.205, 9.0.313, 9.0.321, 11.0.101** | Exact output of `dotnet --list-sdks` in this Windows checkout on 2027-01-01. No 10.x SDK is present. No SDK was installed for this task. |
| Foundry Local C# SDK | **Microsoft.AI.Foundry.Local 2.5.0** | [NuGet package](https://www.nuget.org/packages/Microsoft.AI.Foundry.Local/2.5.0); package metadata says target frameworks include `net8.0`, `net9.0`, and `.NETStandard2.0`. The package page describes .NET 8.0 or higher compatibility; direct use from a .NET 10 app has not been tested. |
| Native runtime | **Microsoft.AI.Foundry.Local.Runtime 2.5.0** | [NuGet package metadata](https://api.nuget.org/v3-flatcontainer/microsoft.ai.foundry.local.runtime/2.5.0/microsoft.ai.foundry.local.runtime.nuspec) declares native binaries for Windows x64/ARM64, Linux x64/ARM64 (ARM64 CPU-only), and macOS ARM64. |
| Runtime dependencies | `Microsoft.ML.OnnxRuntime` **1.32.0**; `Microsoft.ML.OnnxRuntimeGenAI.Foundry` **0.20.0** | Minimum versions declared by the runtime package nuspec; actual resolved versions have not been recorded. |
| SDK package archive | **749,757 bytes** | Public NuGet HEAD response for the 2.5.0 `.nupkg`; compressed archive size only. |
| Runtime package archive | **52,629,452 bytes** | Public NuGet HEAD response for the 2.5.0 runtime `.nupkg`; compressed archive size only. |

The SDK project source at the package's recorded repository commit lists these exact `RuntimeIdentifiers`: **`win-x64`, `win-arm64`, `linux-x64`, `linux-arm64`, `osx-arm64`** ([source at commit `b67031d`](https://github.com/microsoft/Foundry-Local/blob/b67031d25e6abce0ce1b333a3d656eca06a745b5/sdk_v2/cs/src/Microsoft.AI.Foundry.Local.csproj)). This is package asset evidence, not proof that each OS release or device configuration works.

## Platform and requirements matrix

“Candidate” means that the package publishes a matching native asset. It is not a tested or supported product claim. The 2.5.0 package metadata does not state minimum OS releases, CPU/GPU/NPU models, RAM/VRAM, or a minimum free-disk figure.

| Environment | 2.5.0 package evidence | Installation / inference result |
|---|---|---|
| Windows x64 | `win-x64` asset | **Not tested.** Current checkout is Windows, but only SDK inventory was observed; no Foundry runtime install or inference test was performed. |
| Windows ARM64 | `win-arm64` asset | **Not tested.** Minimum Windows version and hardware requirements remain unspecified. |
| Linux x64 | `linux-x64` asset | **Not tested.** Distribution/version, driver, and hardware requirements remain unspecified. |
| Linux ARM64 | `linux-arm64` asset; package explicitly describes it as **CPU-only** | **Not tested.** Minimum OS, processor, memory, and model suitability remain unspecified. |
| macOS Apple Silicon | `osx-arm64` asset | **Not tested.** Minimum macOS version and hardware/storage requirements remain unspecified. |
| macOS Intel (x64) | No `osx-x64` asset in the package's RID list | **Unsupported by the 2.5.0 native runtime package.** The .NET SDK itself supports Intel macOS, but that does not supply the missing Foundry runtime asset. |

Microsoft's separate [Windows WinML quickstart](https://learn.microsoft.com/en-us/windows/ai/foundry-local/get-started) requires Windows 11 24H2 or later. It uses the Windows-specific package, so that requirement is not treated as a verified minimum for this cross-platform package.

### Hardware and storage gaps

Do not convert package or model sizes into a complete device requirement. The two NuGet archive byte counts above do not represent extracted installation size, model weights, execution providers, caches, or peak working storage. The selected model's catalog-reported file size is recorded below. Foundry’s SDK documentation describes hardware detection and execution-provider downloads, but the reviewed catalog record does not give a minimum hardware or storage profile for this configuration. These values must be measured and recorded in later platform tests rather than guessed.

## Selected proof model and terms

**Selection:** `qwen2.5-0.5b-instruct-generic-cpu:4`, a CPU ONNX variant using RTN quantization. The public Foundry catalog record identifies it as version `4`, with alias `qwen2.5-0.5b`, `CPUExecutionProvider` and tool calling enabled. It reports `fileSizeBytes` **861,939,957** and `vRamFootprintBytes` **862,107,904**; neither value is a verified minimum for total disk, RAM, or VRAM. The record's resource requirements are empty, and the artifact hash was not established.

Microsoft’s [C# tool-calling guide](https://learn.microsoft.com/en-us/azure/foundry-local/how-to/how-to-use-tool-calling-with-foundry-local) uses the alias with `ToolChoice.Required`. An alias can select a hardware-appropriate variant, so the proof must verify the resolved ID and version before use rather than assume that the alias selected version 4. The C# acquisition pattern is catalog lookup followed by `model.DownloadAsync()` with user consent. Initial acquisition may require internet access; no model or execution provider was downloaded for this work.

The catalog identifies this version as a Microsoft conversion of [`Qwen/Qwen2.5-0.5B-Instruct`](https://huggingface.co/Qwen/Qwen2.5-0.5B-Instruct), labels it Apache-2.0, and points to the upstream [license](https://huggingface.co/Qwen/Qwen2.5-0.5B-Instruct/raw/main/LICENSE). Apache-2.0 permits redistribution subject to its conditions, including providing the license, retaining applicable notices, and marking modified files. This is a record of the catalog terms for the selected version, not a license determination for other variants. No weights will be bundled for this proof. Before any redistribution, verify the acquired artifact, current terms and applicable notices; its hash and complete distribution contents remain unverified.

The record was retrieved on 2027-01-01 from the public [Foundry catalog](https://www.foundrylocal.ai/models). Its [catalog client](https://github.com/microsoft/Foundry-Local/blob/main/www/src/routes/models/service.ts) posts to `https://www.foundrylocal.ai/api/models` with the device `cpu`, execution provider `CPUExecutionProvider`, and latest, non-archived Foundry Local model filters. The returned `assetId` was `azureml://registries/azureml/models/qwen2.5-0.5b-instruct-generic-cpu/versions/4`. Catalog results can change; recheck the version and terms when acquiring it.

## Process boundary and port requirement

The C# SDK exposes native in-process inference APIs; the tool-calling guide’s `ChatSession` example does not start a web server. The SDK also offers an **optional** REST/OpenAI-compatible service. That separate service listens on a configured local port. The proposed in-process proof will not enable it, so **no listening port is required** for the native SDK path. A CLI-managed service or REST integration would need a separate design decision and is outside this proof’s no-listener boundary.

## Verification record and remaining decisions

- **Performed:** Read issue #26 and confirmed it is a sub-issue of epic #6; checked official .NET and Foundry documentation, the NuGet 2.5.0 nuspecs and public package HEAD sizes, the SDK source at the package-recorded commit, the public catalog record, and the upstream model card/license. Ran `dotnet --list-sdks` and recorded the exact output above.
- **Not performed:** No SDK/runtime installation, package restore, model or execution-provider download, inference, tool-call execution, OS compatibility test, storage measurement, or redistribution review of a resolved catalog artifact. No macOS or Linux machine was tested.
- **Still needed before claiming support:** Confirm the .NET 10.0.405 + Foundry 2.5.0 combination; establish OS baselines and hardware/storage requirements; test each claimed RID on its named OS/device; verify the acquired artifact and notices; and decide how the unsupported .NET Agent Framework integration will be handled without introducing a listener or remote fallback.

## Sources

- [Foundry Local C# SDK 2.5.0 on NuGet](https://www.nuget.org/packages/Microsoft.AI.Foundry.Local/2.5.0) and [runtime 2.5.0 nuspec](https://api.nuget.org/v3-flatcontainer/microsoft.ai.foundry.local.runtime/2.5.0/microsoft.ai.foundry.local.runtime.nuspec)
- [SDK project and RIDs at the repository commit recorded by the NuGet package](https://github.com/microsoft/Foundry-Local/blob/b67031d25e6abce0ce1b333a3d656eca06a745b5/sdk_v2/cs/src/Microsoft.AI.Foundry.Local.csproj)
- [Foundry Local SDK reference](https://learn.microsoft.com/en-us/azure/foundry-local/reference/reference-sdk-current), [C# tool-calling guide](https://learn.microsoft.com/en-us/azure/foundry-local/how-to/how-to-use-tool-calling-with-foundry-local), and [Agent Framework Foundry Local integration status](https://learn.microsoft.com/en-us/agent-framework/integrations/by-component/model-providers/foundry-local)
- [Foundry model catalog](https://www.foundrylocal.ai/models) and its [catalog client](https://github.com/microsoft/Foundry-Local/blob/main/www/src/routes/models/service.ts)
- [Official .NET 10 SDK downloads](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)
- [Qwen2.5-0.5B-Instruct model card](https://huggingface.co/Qwen/Qwen2.5-0.5B-Instruct) and [its Apache-2.0 license](https://huggingface.co/Qwen/Qwen2.5-0.5B-Instruct/raw/main/LICENSE)

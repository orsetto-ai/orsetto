# Embedded inference support matrix

**Status:** Planning evidence for [issue #26](https://github.com/orsetto-ai/orsetto/issues/26), a delivery sub-issue of [epic #6](https://github.com/orsetto-ai/orsetto/issues/6). This document records observed evidence and evidence gaps; it does not establish general product support or a minimum system requirement.

## Candidate decision

The proof investigates **Microsoft.AI.Foundry.Local 2.5.0** and **Microsoft.AI.Foundry.Local.Runtime 2.5.0** with **.NET 10.0.405** and the model variant **`qwen2.5-0.5b-instruct-generic-cpu:4`**.

- Microsoft publishes the C# SDK and native runtime as 2.5.0 packages. The package metadata and restored proof dependency graph resolved those packages together with `Microsoft.ML.OnnxRuntime` 1.32.0 and `Microsoft.ML.OnnxRuntimeGenAI.Foundry` 0.20.0.
- A cached-model probe built with the isolated .NET SDK 10.0.405 also completed the synthetic native-SDK tool-call round trip on .NET runtime 10.0.16.
- Microsoft’s C# tool-calling guide demonstrates tool calls for a Foundry Local model, and an authorized Windows proof exercised the exact variant and tool-call round trip described below. This is evidence for one native-SDK configuration, not an Agent Framework integration or a cross-platform support claim.
- Microsoft’s Agent Framework documentation says Foundry Local is not currently supported in .NET. A separate provider decision and integration proof remain required.
- No weights or runtime were added to the repository.

## Versions and package evidence

| Item | Candidate / observed value | Evidence and limits |
|---|---|---|
| .NET SDK | Candidate **10.0.405** | Listed on the official [.NET 10 download page](https://dotnet.microsoft.com/en-us/download/dotnet/10.0). Installed in isolated session storage; the probe built with no warnings or errors and completed a cached-model round trip. |
| System SDK inventory | **9.0.205, 9.0.313, 9.0.321, 11.0.101** | `dotnet --list-sdks` on the observed Windows machine on 2027-01-01, before installing 10.0.405 separately. |
| Proof runtime | **.NET runtime 10.0.16** | Reported by the disposable probe executable. |
| Foundry Local C# SDK | **Microsoft.AI.Foundry.Local 2.5.0** | [NuGet package](https://www.nuget.org/packages/Microsoft.AI.Foundry.Local/2.5.0); package metadata includes `net8.0`, `net9.0`, and `.NETStandard2.0` assets. The package was restored successfully by the Windows proof. |
| Native runtime | **Microsoft.AI.Foundry.Local.Runtime 2.5.0** | Restored by the proof and published with native assets for Windows x64/ARM64, Linux x64/ARM64, and macOS ARM64. |
| Resolved runtime dependencies | `Microsoft.ML.OnnxRuntime` **1.32.0**; `Microsoft.ML.OnnxRuntimeGenAI.Foundry` **0.20.0** | Recorded in the proof’s resolved dependency graph. |
| SDK package archive | **749,757 bytes** | Public NuGet HEAD response for the 2.5.0 `.nupkg`; compressed archive size only. |
| Runtime package archive | **52,629,452 bytes** | Public NuGet HEAD response for the 2.5.0 runtime `.nupkg`; compressed archive size only. |

The SDK project source at the package-recorded commit lists these runtime identifiers: **`win-x64`, `win-arm64`, `linux-x64`, `linux-arm64`, `osx-arm64`** ([source at commit `b67031d`](https://github.com/microsoft/Foundry-Local/blob/b67031d25e6abce0ce1b333a3d656eca06a745b5/sdk_v2/cs/src/Microsoft.AI.Foundry.Local.csproj)). Package assets are not proof that every OS release or device configuration works.

## Platform and requirements matrix

“Candidate” means that 2.5.0 publishes a matching native asset. It is not a tested or supported product claim. The package metadata does not state a minimum OS release, CPU/GPU/NPU model, RAM/VRAM, or free-disk requirement.

| Environment | 2.5.0 package evidence | Installation / inference result |
|---|---|---|
| Windows x64 | `win-x64` asset | **Locally restored and exercised on one Windows 11 x64 machine.** This is not a minimum-hardware or cross-device result. |
| Windows ARM64 | `win-arm64` asset | **Not tested.** Minimum Windows version and hardware requirements remain unspecified. |
| Linux x64 | `linux-x64` asset; upstream documents glibc 2.28 or newer | **Not tested.** Distribution/version, driver, and hardware requirements remain unspecified. |
| Linux ARM64 | `linux-arm64` asset; package describes it as **CPU-only**; upstream documents glibc 2.34 or newer | **Not tested.** Minimum OS, processor, memory, and model suitability remain unspecified. |
| macOS Apple Silicon | `osx-arm64` asset | **Not tested.** Minimum macOS version and hardware/storage requirements remain unspecified. |
| macOS Intel (x64) | No `osx-x64` asset in the package RID list | **Unsupported by the 2.5.0 native runtime package.** The .NET SDK supports Intel macOS, but that does not supply a Foundry runtime asset. |

Microsoft’s separate [Windows WinML quickstart](https://learn.microsoft.com/en-us/windows/ai/foundry-local/get-started) requires Windows 11 24H2 or later. It uses Windows-specific APIs, so that requirement is not treated as a verified minimum for this cross-platform native package.

[Upstream runtime documentation at the package-recorded commit](https://github.com/microsoft/Foundry-Local/blob/b67031d25e6abce0ce1b333a3d656eca06a745b5/sdk_v2/cpp/README.md) specifies the Linux glibc prerequisites above, including for ARM64 CPU-only use. It also discusses CUDA on Linux ARM64, while the 2.5.0 runtime package describes that platform as CPU-only. This discrepancy is unresolved; neither GPU support nor these prerequisites have been tested in Orsetto.

Microsoft's [Foundry Local workshop](https://github.com/microsoft-foundry/Foundry-Local-Lab/blob/main/labs/part1-getting-started.md) says memory and disk vary by model and suggests 8 GB RAM and 10 GB of free disk for its examples. Those workshop recommendations are not verified requirements for this model or package.

### Hardware and storage

Do not convert package or model sizes into a complete device requirement.

The two NuGet archive byte counts do not represent extracted installation size, model weights, execution providers, caches, or peak working storage. The observed Windows proof used an AMD Ryzen 7 2700X CPU, Windows 11 Pro build 26300, and 51,480,219,648 bytes of physical RAM. The model cache occupied 878,097,722 bytes. These are single-machine observations, not minimum RAM or storage requirements.

Peak process working set varied with the executed run:

| Local Windows run | Peak working set |
|---|---:|
| Initial text-generation probe | 1,463,529,472 bytes |
| Tool-call probe | 1,719,783,424 bytes |
| Tool-call round trip | 1,779,294,208 bytes |
| Final listener-check round trip | 1,779,556,352 bytes |
| .NET 10 SDK cached-model round trip | 1,786,839,040 bytes |

The catalog’s `fileSizeBytes` value of 861,939,957 and `vRamFootprintBytes` value of 862,107,904 are not verified minimums for disk, RAM, or VRAM. The package metadata provides no minimum hardware profile.

## Selected proof model and terms

**Selection:** `qwen2.5-0.5b-instruct-generic-cpu:4`, a CPU ONNX variant using RTN quantization. The public Foundry catalog record identifies version `4`, alias `qwen2.5-0.5b`, `CPUExecutionProvider`, and tool calling enabled.

The [public conversion specification](https://github.com/Azure/azureml-assets/blob/main/assets/models/foundrylocal/qwen2.5-0.5b-instruct-generic-cpu/spec.yaml) identifies this version and labels it Apache-2.0. The catalog describes a Microsoft ONNX conversion of [`Qwen/Qwen2.5-0.5B-Instruct`](https://huggingface.co/Qwen/Qwen2.5-0.5B-Instruct) and links the upstream [Qwen license](https://huggingface.co/Qwen/Qwen2.5-0.5B-Instruct/raw/main/LICENSE). Apache-2.0 permits redistribution subject to conditions including providing the license, marking modifications, retaining applicable source notices and reproducing applicable NOTICE attributions when the work includes a NOTICE. The catalog and license do not independently verify the provenance or complete redistribution notice set for the exact downloaded conversion.

The downloaded conversion’s model directory contained no license or notice file. Before redistribution, verify the acquired artifact and applicable notices independently. No model weights or notices were added to this repository.

The downloaded `model.onnx.data` file was observed with SHA-256 `2B4B7D307030ABC296469752EB246E3D7E0080D9AE5AA429CDA97635967A35AB`. No independently published digest for the variant was verified.

The record was retrieved on 2027-01-01 from the public [Foundry catalog](https://www.foundrylocal.ai/models). Its [catalog client](https://github.com/microsoft/Foundry-Local/blob/main/www/src/routes/models/service.ts) posts to `https://www.foundrylocal.ai/api/models` with CPU and `CPUExecutionProvider` filters. Catalog results can change; recheck the resolved variant and terms before acquisition.

## Windows native-SDK proof

With user authorization, a disposable Windows x64 probe:

1. Restored `Microsoft.AI.Foundry.Local` 2.5.0 and `Microsoft.AI.Foundry.Local.Runtime` 2.5.0.
2. Resolved the exact catalog variant `qwen2.5-0.5b-instruct-generic-cpu:4`.
3. Downloaded and loaded the model through the native SDK.
4. Completed one synthetic text generation and observed nine streamed text updates.
5. Offered exactly one valid `multiply_numbers` tool call with integer arguments 7 and 6.
6. Supplied the synthetic tool result 42 in the follow-up and observed the native SDK return 42.
7. Kept the SDK listener configuration property at `null` before and after inference.

The text-generation run downloaded an initially uncached model and observed 878,097,722 bytes in the model cache. The later tool-call runs used the cached model. The initial runs used .NET SDK 11.0.101 and runtime 10.0.16. A separate probe built with isolated .NET SDK 10.0.405 used the cached model and the same runtime; it emitted one valid synthetic tool call, received the result 42 and returned a response containing 42. The first call produced no text updates because it requested a tool call. No model download was requested by that probe.

The proof set `DisableNonessentialTelemetry` before SDK initialization and also set diagnostic environment variables. The SDK documentation states that a minimal `ProcessInfo` event may still be sent. This experiment does not establish production telemetry behavior or prove that telemetry was suppressed.

This is a native-SDK tool-call round trip, **not** an integration with Microsoft Agent Framework. It is a local process proof, **not** an offline-connectivity test. No network or firewall traffic was disabled or measured by the proof; therefore, it does not establish that inference worked with all network access unavailable.

The SDK process reported no configured listener URL. A separate OS-level sampling run checked listening TCP connections owned by the process 16 times and observed no listeners in all samples. This is sampled evidence for that Windows process run, not a guarantee that every SDK run, optional REST service mode, host service, or package component has no listener or network traffic.

## Process boundary and port requirement

The C# SDK exposes native in-process inference APIs. The optional REST/OpenAI-compatible service is separate and listens on a configured local port. The proposed Orsetto process will use only the native in-process path and must not enable that REST service.

The proof did not start the optional REST service and observed no SDK-configured listener URL. This is sufficient evidence against listener use for this native-SDK run, but it does not prove an offline-only system or eliminate every host-level network dependency.

## Verification record

### Issue #26 acceptance evidence

- **Exact package and RID inventory:** Verified for Foundry Local 2.5.0 and its native runtime. A Windows cached-model round trip used the isolated SDK 10.0.405 build and runtime 10.0.16.
- **Small tool-capable model:** Verified the resolved CPU model variant and its native tool-call round trip. Acquisition, loading, and invocation were exercised on Windows only.
- **Acquisition and catalog terms:** Verified that the catalog selected exact variant 4 and that catalog terms are labeled Apache-2.0. The acquired directory lacked license/notice files, and independent redistribution verification remains necessary.
- **Tested versus untested configurations:** Verified only one Windows x64 configuration. Windows ARM64, Linux x64, Linux ARM64, and macOS Apple Silicon remain untested. macOS Intel is unsupported by the package’s missing `osx-x64` asset.
- **Hardware and storage:** The proof records observed cache, peak working set, RAM, CPU, and OS values, but not minimum requirements.
- **Listening behavior:** Recorded native-SDK listener configuration and sampled OS listening sockets for one process; did not prove offline operation or optional-service behavior.

### Genuine remaining verification

- Establish minimum and recommended OS, CPU, accelerator, RAM/VRAM, and installed-storage requirements from repeatable cross-platform tests.
- Test Windows ARM64, Linux x64, Linux ARM64, and macOS Apple Silicon; add explicit macOS Intel incompatibility to supported-product guidance.
- Decide and prove an Agent Framework integration strategy that preserves the no-listener, local-only boundary. The native SDK proof does not establish that integration.
- Perform an actual offline inference test with network connectivity disabled or blocked and record the result.
- Independently verify exact artifact provenance, license, source/modification notices, and redistribution contents for the resolved model conversion.
- Recheck the catalog version and terms at acquisition time because catalog results can change.

## Sources

- [Foundry Local C# SDK 2.5.0 on NuGet](https://www.nuget.org/packages/Microsoft.AI.Foundry.Local/2.5.0) and [runtime 2.5.0 nuspec](https://api.nuget.org/v3-flatcontainer/microsoft.ai.foundry.local.runtime/2.5.0/microsoft.ai.foundry.local.runtime.nuspec)
- [SDK project and RIDs at the repository commit recorded by the NuGet package](https://github.com/microsoft/Foundry-Local/blob/b67031d25e6abce0ce1b333a3d656eca06a745b5/sdk_v2/cs/src/Microsoft.AI.Foundry.Local.csproj)
- [Native runtime documentation at the package-recorded commit](https://github.com/microsoft/Foundry-Local/blob/b67031d25e6abce0ce1b333a3d656eca06a745b5/sdk_v2/cpp/README.md)
- [Foundry Local SDK reference](https://learn.microsoft.com/en-us/azure/foundry-local/reference/reference-sdk-current)
- [C# tool-calling guide](https://learn.microsoft.com/en-us/azure/foundry-local/how-to/how-to-use-tool-calling-with-foundry-local)
- [Agent Framework Foundry Local integration status](https://learn.microsoft.com/en-us/agent-framework/integrations/by-component/model-providers/foundry-local)
- [Foundry model catalog](https://www.foundrylocal.ai/models) and [its catalog client](https://github.com/microsoft/Foundry-Local/blob/main/www/src/routes/models/service.ts)
- [Official .NET 10 SDK downloads](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)
- [Qwen2.5-0.5B-Instruct model card](https://huggingface.co/Qwen/Qwen2.5-0.5B-Instruct) and [its Apache-2.0 license](https://huggingface.co/Qwen/Qwen2.5-0.5B-Instruct/raw/main/LICENSE)

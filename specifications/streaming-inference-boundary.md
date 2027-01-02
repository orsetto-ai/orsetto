# Streaming inference boundary

**Issue #28: verified disposable Linux x64 prototype.** The desktop prototype still uses its synthetic fixture
client. A narrowly scoped Foundry Local backend now takes exclusive ownership of
an empty `ChatSession`, enables streaming, and maps system, user and assistant text
messages. It rejects all non-null `ChatOptions` and unsupported message or
response content rather than silently ignoring them. It has not been wired into
the app and does not provide a desktop session/model factory. It does not initialize the
SDK, download a model, or persist request content. Its tests exercise the adapter
through a controllable SDK-boundary session, without native initialization.
The separate disposable Linux proof exercises native inference and cleanup
with a tiny synthetic fixture and a pinned trained model; it does not establish
production support.
The adapter treats a final `Stop` as completion and other finish reasons as a
sanitized failure, so a length-limited response is not reported as complete.
Synthetic tests cover this mapping; both Linux proofs exercised `Stop`.
`StreamingChatClient` remains an opt-in `IChatClient` wrapper over an injected
backend. A typed unavailable-model failure carries the name separately from its
generic diagnostic message. Callers must not log an untrusted name.

The issue's acceptance evidence is scoped to the pinned model and fixed synthetic
inputs in the confined Linux x64 harness: ordered partials and one observed
`Stop` result, caller cancellation and scheduled deadlines with cleanup/recovery,
busy rejection, named-model rejection before loading, and measured first-token
time, completion time and memory. Completion of this disposable prototype does
not imply active-compute interruption, universal timing bounds, SDK-downloaded
user-cache compatibility, native desktop integration or production graduation.
Those limitations and untested native platforms remain explicit below.

## Authoritative request history

Each `IChatClient` request supplies the complete intended conversation, including
prior assistant replies and any system instructions it needs. The adapter
validates and snapshots the entire message list before changing native history.
Before submitting a valid request, it calls `UndoTurns(TurnCount)` if its private
session has completed turns, and verifies that none remain. It never resets a
caller-maintained message list, journal or shared session. A populated injected
session is rejected before streaming is enabled, undo is attempted or disposal
ownership is accepted. After an empty session transfers, its caller must not use,
share or dispose it; the adapter owns it exclusively.

This is deliberate per-request context replacement, not incremental session
continuation: callers sending only a new user message will not implicitly receive
earlier context. An invalid request or cancellation during validation leaves the
private transcript untouched. A failed undo prevents submission; no request runs
against stale context. Direct adapter overlap and disposal while running are
rejected, and the wrapper keeps its existing busy/cancellation contract.

Pinned Foundry Local 2.5.0, commit
`b67031d25e6abce0ce1b333a3d656eca06a745b5`, establishes the rationale in source:

- [Requests append to retained messages][chat-append]; sending a full conversation
  twice without clearing the private session repeats earlier turns.
- [Transcript commits and undo publish atomically][chat-transcript]. There is no
  partially published turn for `TurnCount` to miss. A streaming prefix is not a
  committed turn. [Undoing every completed turn destroys retained generator
  state][chat-undo]; partial undo is not used by this adapter.
- [An uncommitted processing exit invalidates generator state][chat-uncommitted].
  Cancellation that wins before completion commits nothing. Native completion
  may instead win before consumer cancellation or publication failure; a `Length`
  result can also commit even though this adapter reports failure. On the next
  valid request, all such private completed turns are cleared.
- [Managed response cleanup waits for the producer][chat-cleanup]. The adapter's
  session task awaits response disposal before returning or throwing, so its
  busy gate and the wrapper's idle transition cannot admit a reset during cleanup.

Synthetic regressions cover full-conversation replay, independent requests,
populated-session rejection, validation before undo, failed/ineffective undo,
committed `Length`, publication failure, committed and uncommitted cancellation,
timeout and failure with held cleanup. These are adapter-contract tests and source
evidence. The separate Linux fixture proof exercised a second full-conversation
request, but not every native failure path above. Full-context replay may lose KV-cache
reuse; no native performance improvement or cross-platform behavior is claimed.

## Runtime and isolation limits

The [authorized disposable Linux proof](https://github.com/orsetto-ai/orsetto/actions/runs/53292504991)
and a separately authorized [repeat](https://github.com/orsetto-ai/orsetto/actions/runs/53293760958)
both returned stage 5, error 4: a runtime failure during SDK initialization. Their
preceding positive controls, confinement checks and fixture validation completed
according to the recorded stage sequence, but do not establish a general
no-egress boundary. Model registration and inference were not reached. The
sanitized result does not identify the initialization failure's cause; no SDK
logs or exception messages were inspected. A subsequent
[diagnostic run](https://github.com/orsetto-ai/orsetto/actions/runs/53296290173)
reported an uncoded SDK exception with a direct `DllNotFoundException` inner
exception. It did not identify a missing library or establish why it failed to
load. A later authorized [candidate proof](https://github.com/orsetto-ai/orsetto/actions/runs/53299870062)
passed with the derived tiny fixture in the confined Linux x64 container. It
validated streaming, a second request, cancellation, a simulated timeout,
busy rejection and unavailable-model handling. This is not a trained
cached-model test or proof of a production no-egress boundary. See the
[proof record](../prototypes/OfflineInference/README.md#authorized-run-results).

A subsequent [trained-model proof](https://github.com/orsetto-ai/orsetto/actions/runs/53305672603)
passed in the confined Linux x64 container after raising its memory limit to
4 GiB. It registered a pinned public model with the local catalog, measured
two turns, and exercised cancellation and a deadline while holding publication.
This does not prove a user's cached model will load, that native computation
was interrupted, or that the desktop has a production no-egress boundary.
Detailed metrics and earlier failed attempts are in the
[trained proof record](../prototypes/OfflineInference/README.md#separate-trained-model-candidate).

The current trained proof routes missing and pinned names through a proof-only
client creation boundary before loading. A null local lookup rejects the name
without entering the loader; synthetic resolver/client tests cover that decision.
The loader also requires an exact SDK model ID match. A later
[confined native run](https://github.com/orsetto-ai/orsetto/actions/runs/53308254481)
passed this path for the pinned model and an invented missing name on Linux x64.
A [subsequent run](https://github.com/orsetto-ai/orsetto/actions/runs/53308860608)
also verified the SDK's cached flag and expected registered directory before
loading. This is not a desktop factory or a test of an SDK-downloaded user cache.
The [refactored guard](https://github.com/orsetto-ai/orsetto/actions/runs/53310131693)
also passed with the registered model in the confined Linux x64 proof. Synthetic
tests reject an uncached model and an unexpected path.

A [later trained run](https://github.com/orsetto-ai/orsetto/actions/runs/53307057335)
observed SDK terminal cancellation after a delivered update without holding
publication, no committed turn, cleanup and a successful subsequent request.
It did not establish that native computation was active at cancellation.

The proposed trained stage 14 will separately exercise a scheduled deadline
without holding publication or supplying caller cancellation. A fresh deadline
source will be armed once with `CancelAfter(50 ms)` after the first delivered
update, and never reset by later updates. The proof will reject completion
winning the race, missing partial output or native canceled-terminal evidence,
any committed turn or successful final response, cleanup exceeding ten seconds
from arming, overlap, and hidden backend failures. It will require a successful
subsequent request with a fresh ordinary deadline. The trained result parser
will require the three numeric `native_timeout_*` keys and allow sanitized stage
14 failures only in trained mode. The [unheld deadline run](https://github.com/orsetto-ai/orsetto/actions/runs/53315694304)
passed on Linux x64 at revision `1f379a9c04a664072509ed1c7610579690266340`:
timeout won, the SDK terminal task canceled with zero committed turns, cleanup
took 58.234 ms from arming (including the scheduled 50 ms interval), and a
subsequent request completed. Fake-backend tests validate the proof logic without
SDK initialization. This single result does not establish active-compute
interruption or a general cleanup bound. It does not change the desktop adapter,
runtime, isolation or model pins; the temporary PR-label trigger was removed and
the workflow is dispatch-only again. Windows and macOS native execution remain
untested for this extension.

The proposed trained stage 15 will preserve the SDK-created local registration
after the first client, model and manager finish cleanup. A fresh SDK manager in
the same process will resolve the same named model without re-registration,
verify its cached flag and exact directory before loading, and complete one
ordered turn with one observed `Stop` final response and no overlap. It will then
unregister the model and dispose the fresh manager. Missing, uncached or
changed-path registrations must prevent loading; initialization and cleanup
failures will be sanitized and never retried. If fresh initialization fails, the
old manager will not be reused: container cleanup will discard the private state.
The trained parser will require `cached_restart_resolved=1` and
`cached_restart_turn=1`. The [SDK-manager reinitialization run](https://github.com/orsetto-ai/orsetto/actions/runs/53316920711)
passed on Linux x64 at revision `75566c4c42ff90f5f948edc4f057abd78913471a`:
the fresh manager resolved the preserved registration and completed its turn
without re-registering; model unloading, unregistration and manager disposal
also completed. The temporary trigger and label were removed. Windows and macOS
native reinitialization were not tested. This is SDK-manager reinitialization,
not process restart, crash recovery, public
SDK-downloaded cache compatibility or native desktop integration.

For the pinned generator path, source inspection identifies a limitation:
the [request cancellation bridge](https://github.com/microsoft/Foundry-Local/blob/b67031d25e6abce0ce1b333a3d656eca06a745b5/sdk_v2/cpp/src/api/request_admission.cc)
sets the request cancellation state; the embedded backend does not register a
separate cancellation action. The [chat loop](https://github.com/microsoft/Foundry-Local/blob/b67031d25e6abce0ce1b333a3d656eca06a745b5/sdk_v2/cpp/src/inferencing/generative/chat/chat_session.cc#L2628-L2634)
checks that state between synchronous token-generation calls and calls generator
cancellation after leaving the loop. The generator's termination option therefore
does not, on this source path alone, establish interruption of an already-running
token call. This is source analysis, not a measured upper bound or a claim about
other backends or SDK versions. The open [upstream issue](https://github.com/microsoft/foundry-local/issues/1137)
tracks interruption of Generator and Engine prefill and a bounded latency test.

The opt-in `--streaming-demo` desktop window uses a scripted synthetic backend.
It demonstrates partial text, cancellation, timeout, unavailability and failure;
its output is not model inference. It will keep the send action unavailable while
the synthetic backend is still cleaning up after a stopped request.

On Windows, a manual check of this existing window through a disposable
STAThread launcher observed Ctrl+Enter streaming partial text followed by
"Scripted response complete." Timeout and Stop retained partial text and showed
incomplete-response states. Send remained disabled during the disclosed busy
cleanup state, then recovered; a subsequent request completed. The missing-model
scenario identified the simulated "Orsetto-Demo" model as unavailable. The demo
window was closed afterward. No native model or persistent draft journal was
used. Screen-reader, scaling, translation and non-Windows UI checks were not
performed; this is not evidence of native desktop integration.

The 2.5.0 SDK can send a minimal ProcessInfo event even with nonessential telemetry
disabled. The isolated containers do not establish production desktop
no-egress, so the native SDK must not be wired into the app on that evidence.
An upstream CI-specific early return for
1DS uploads does not exclude other network paths. Neither `CI` nor
`ORT_DISABLE_TELEMETRY` is a verified no-egress boundary. No cloud fallback or
listener is enabled by this boundary.

The v2.5.0 managed configuration exposes `DisableNonessentialTelemetry`; its
documentation explicitly says ProcessInfo may still be sent. The pinned native
implementation also says the event is uploaded when possible and records app
version, publisher, OS name and version, architecture, process name, device-info
status and container status. It provides no documented production setting that
suppresses this event. `ORT_DISABLE_TELEMETRY` suppresses nonessential uploads,
not ProcessInfo. Do not set a CI marker in a desktop run to reach the SDK's
CI-only hard-disable branch. Sources: [managed configuration][managed-config],
[native telemetry][native-telemetry].

An [upstream feature request][telemetry-request] asks for a complete telemetry
opt-out across Foundry Local and its runtime components. Its reporter also
describes telemetry queues outside the configured application data directory
on Windows with SDK 2.2.1. That report has not been verified for the pinned
2.5.0 SDK or other platforms and does not establish a mitigation.

In SDK 2.5.0, `GetCachedModelsAsync()` on the default public catalog is not an
offline guard: [cached-model enumeration populates the catalog][cached-models],
and [public catalog population attempts a live fetch][public-catalog] before
falling back to its snapshot. The [local catalog][local-catalog] uses a local
registration index, but compatibility with the selected public-cache model and
its runtime components remains unverified. The managed API permits registering
caller-owned model assets and supplying execution-provider metadata, but that
route has not been exercised against the cached model and installed runtime.
These observations do not establish an egress boundary.

The SDK's desktop Windows HTTP client selects [WinHTTP][winhttp]. Its pinned
1DS dependency also uses WinHTTP with [automatic proxy discovery][1ds-proxy].
Windows ML provider preparation calls [WinMLEpEnsureReadyAsync][winml-ensure];
the Windows-side transport and process for that operation remain unverified.
These source observations are not verification of the installed binaries or
proof that an AppContainer blocks proxy and brokered paths.

In Windows-only synthetic probes, an ordinary process successfully connected
to two public IPv4 addresses and two public IPv6 addresses on TCP port 443.
Separate processes launched in an AppContainer with zero token capabilities and
no inherited handles received socket error 10013 for each connection. Each
disposable AppContainer profile was removed afterward. A system DNS lookup
succeeded outside the container but failed inside it with socket error 11001.
These observations do not prove that all DNS requests or direct connections
are blocked, or establish UDP, IPC, brokered-transfer or SDK isolation. The
probes did not initialize Foundry, run a model or change firewall settings.

A separate synthetic WinHTTP HTTPS `HEAD` request returned HTTP 200 outside
the container. With automatic-proxy mode selected, the zero-capability
AppContainer child failed at `WinHttpSendRequest` with error 12007 (name not
resolved). The test disabled cookies, redirects and automatic authentication
and supplied no credentials. A second request to an HTTPS IP literal returned
HTTP 301 outside without following the redirect and failed inside with error
12029 (cannot connect); certificate validation remained enabled. The tests did
not capture traffic or establish whether proxy discovery or PAC retrieval
occurred, so they do not prove that those paths, other brokers or the SDK
are isolated.

Microsoft documents that an [AppContainer][appcontainer] without the network
capability cannot access the network, but that general guarantee does not
establish that Foundry Local 2.5.0 and its WinHTTP/1DS paths work inside the
container or exclude every brokered path in this configuration. The existing
probes are not an end-to-end SDK test. [Windows Sandbox][sandbox] can be
configured with networking disabled, but it is a separate disposable VM rather
than the existing desktop process; using it would require an available, enabled
Sandbox feature and a separately verified model/runtime setup. Mapped folders
and clipboard are additional host channels that would need to be disabled or
explicitly controlled. No Sandbox, host feature installation, reboot or network
setting change was performed.

The backend contract requires serialized updates and a task that completes only
after the underlying producer and per-request cleanup have finished. The wrapper
preserves update order with bounded buffering, exposes completion or a sanitized
failure through the stream, and keeps the slot busy after cancellation or timeout
until that task and cancellation callbacks finish. It observes late failures without
retaining provider exceptions. A cancellation callback failure becomes a sanitized
producer failure. If cancellation or timeout was already returned to the consumer,
that terminal result cannot be replaced: `WhenIdleAsync` exposes the later producer
outcome, and `TakeFailure` retains a sanitized failure category across later turns.
The retained category coalesces failures and carries no provider details.

Disposal requests cancellation; asynchronous disposal waits for the backend before
disposing it. The idle transition and ownership of backend disposal are decided
together under a lock. A backend that returns before native cleanup violates the
contract and cannot safely be used. The timeout is observable while the consumer is
actively requesting updates. Caller cancellation or the deadline also requests
backend cancellation while the consumer is paused between updates; a paused
consumer observes its terminal outcome on its next move. An abandoned enumerator
must still be disposed.
Non-streaming responses support text only and reject other content rather than
discarding it. Tool calls in streaming updates remain proposals, not actions.

Before completing #28, establish an approved way to prevent unintended network
access and verify cached-model availability without a download. Set
`DisableNonessentialTelemetry` before SDK initialization. A native adapter must
enable streaming on its session and satisfy the backend lifetime contract. Test
actual cached inference and offline behavior only with explicit authorization and a
proven isolation method. Windows, macOS and Linux device results must be recorded
separately; none are established by this boundary.

The accompanying synthetic tests cover ordered updates, terminal failures,
cancellation, timeout, busy behavior, ignored cancellation, late faults and
disposal, including paused consumers, callback cleanup and competing disposal
transitions. These tests are not evidence of native SDK behavior.

[cached-models]: https://github.com/microsoft/Foundry-Local/blob/v2.5.0/sdk_v2/cpp/src/catalog/base_model_catalog.cc#L581-L607
[public-catalog]: https://github.com/microsoft/Foundry-Local/blob/v2.5.0/sdk_v2/cpp/src/catalog/azure_model_catalog.cc#L168-L209
[local-catalog]: https://github.com/microsoft/Foundry-Local/blob/v2.5.0/sdk_v2/cpp/src/catalog/local_model_catalog.cc#L220-L240
[managed-config]: https://github.com/microsoft/Foundry-Local/blob/v2.5.0/sdk_v2/cs/src/Configuration.cs
[native-telemetry]: https://github.com/microsoft/Foundry-Local/blob/v2.5.0/sdk_v2/cpp/src/telemetry/one_ds_telemetry.cc#L208-L238
[telemetry-request]: https://github.com/microsoft/Foundry-Local/issues/1254
[winhttp]: https://github.com/microsoft/Foundry-Local/blob/v2.5.0/sdk_v2/cpp/src/http/http_client.cc#L98-L108
[1ds-proxy]: https://github.com/microsoft/cpp_client_telemetry/blob/v3.10.309.1/lib/http/HttpClient_WinHttp.cpp#L1541-L1550
[winml-ensure]: https://github.com/microsoft/Foundry-Local/blob/v2.5.0/sdk_v2/cpp/src/ep_detection/winml_ep_bootstrapper.cc#L141-L170
[appcontainer]: https://learn.microsoft.com/en-us/windows/win32/secauthz/implementing-an-appcontainer
[sandbox]: https://learn.microsoft.com/en-us/windows/security/application-security/application-isolation/windows-sandbox/windows-sandbox-configure-using-wsb-file
[chat-append]: https://github.com/microsoft/Foundry-Local/blob/b67031d25e6abce0ce1b333a3d656eca06a745b5/sdk_v2/cpp/src/inferencing/generative/chat/chat_session.cc#L1743-L1749
[chat-transcript]: https://github.com/microsoft/Foundry-Local/blob/b67031d25e6abce0ce1b333a3d656eca06a745b5/sdk_v2/cpp/src/inferencing/generative/chat/chat_transcript.cc#L502-L579
[chat-undo]: https://github.com/microsoft/Foundry-Local/blob/b67031d25e6abce0ce1b333a3d656eca06a745b5/sdk_v2/cpp/src/inferencing/generative/chat/chat_session.cc#L2863-L2893
[chat-uncommitted]: https://github.com/microsoft/Foundry-Local/blob/b67031d25e6abce0ce1b333a3d656eca06a745b5/sdk_v2/cpp/src/inferencing/generative/chat/chat_session.cc#L1994-L2003
[chat-cleanup]: https://github.com/microsoft/Foundry-Local/blob/b67031d25e6abce0ce1b333a3d656eca06a745b5/sdk_v2/cs/src/StreamingResponse.cs#L159-L199

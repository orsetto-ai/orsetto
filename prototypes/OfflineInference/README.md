# Opt-in offline native inference proof

**Synthetic and trained native proofs passed on disposable Linux x64.** The
original upstream synthetic fixture cannot produce EOS. This draft uses an
explicitly derived EOS15 fixture, with the ONNX graph byte-for-byte unchanged.
The separate trained proof uses a pinned public Qwen conversion. Neither
establishes desktop production isolation or SDK-downloaded user-cache compatibility.

Issue #40 separates the deterministic
[fake-client test lane](../../specifications/model-evaluation-lanes.md) from
the manually authorized trained-model evaluation below. The test lane does not
initialize Foundry or acquire model weights; the live proof is a distinct
networked preparation plus confined native run.

This disposable proof records the bounded prototype criteria of issue #28 under
epic #6, following the package inventory in #26. Its verified native combination
is the pinned CPU model and fixed synthetic prompts in the confined Linux x64
container. Neither mode will change the desktop
runtime, use a user cache, or establish production support. The synthetic mode
will not download a trained model; the separate trained mode will.
Production cached-model compatibility and a complete isolation result remain
unverified.

The acceptance evidence is ordered partial output and one observed SDK `Stop`
result, bounded caller cancellation and scheduled deadlines with busy disclosure,
named-model rejection before loading, a second non-overlapping turn, and measured
first-token time, completion time and memory. The recorded timings do not
establish a universal native-computation bound. Process restart, native desktop
integration and SDK-downloaded public caches are not claimed by this prototype.

## Separate bounded-agent proof

The proposed `agent_run.py --run` mode will address issue #29 under epic #8,
using the same pinned public trained model and confined image described below.
The manual workflow's `agent` choice will require both `authorized` and
`trained_authorized`; the default will remain the synthetic streaming proof.
The connected host will acquire only the public inputs and build dependencies.
Agent execution and model output will remain inside the offline container.

The [bounded-agent checkpoint](../../specifications/agent-turn-checkpoint.md)
will describe the non-invoking client, strict proposal parser, immutable grant
and actual synthetic read receipt. Separate valid, unoffered-name, malformed,
repeated, missing-tool and denied cases will be required. The numeric artifact
will require all six witnesses, eight actual model requests and two actual tool
invocations; no streaming-proof metric will substitute for agent evidence.
Stages 16, 17 and 18 will identify initialization, cases and cleanup respectively.
Neither another proof's success nor fabricated model text will establish a
successful agent action.

The [first confined agent run](https://github.com/orsetto-ai/orsetto/actions/runs/53321235340)
at `7bdf2d16b1085dbf1e8b3093a161f91d4a60631f` returned
`{"cleanup_failed":0,"error":1,"passed":0,"stage":17}`. It reached the case stage
but did not establish which proposal or assertion failed. No retry or success
is claimed. Failure-only bounded case/reason diagnostics will distinguish the
next investigation without exporting model output. Native acceptance remains
unverified.

The [case-classified run](https://github.com/orsetto-ai/orsetto/actions/runs/53322921521)
at `99091447efe9c5b26df509ebd2190206ac34504e` returned
`{"agent_case":1,"agent_failure":2,"cleanup_failed":0,"error":1,"passed":0,"stage":17}`:
the valid case failed proposal parsing. The complete fake-backend client chain
passed separately; it did not reproduce this native failure. An optional bounded
format category will identify the structural rejection inside confinement
without exporting text or relaxing JSON validation.

The [JSON-guided run](https://github.com/orsetto-ai/orsetto/actions/runs/53326115814)
at `81847a03481498a06600c2b42d4b6553b1aadd9e` returned
`{"agent_case":1,"agent_failure":2,"agent_format":8,"cleanup_failed":0,"error":1,"passed":0,"stage":17}`.
The valid case still failed another protocol parse check despite generic
JSON-object guidance. Native transport extraction and structural envelope
guidance will be investigated next; the dispatcher and its invocation witnesses
will remain strict. No native agent success is claimed.

The [structural-envelope run](https://github.com/orsetto-ai/orsetto/actions/runs/53328991666)
at `b52de7f756932cd336033adc4bcc62cefe23d818` returned
`{"agent_case":1,"agent_failure":3,"cleanup_failed":0,"error":1,"passed":0,"stage":17}`.
Proposal parsing passed, but the valid-case shape/witness check failed.
The adapter publishes generated text directly; a fake-session test separately
verified unchanged JSON transport. The structural schema constrains the existing
call/text envelope, not tool names, call IDs or argument contents. The next
investigation found fixture-fixed first-call IDs and overly specific rejected
names/argument values in the witness checks. Those checks will accept genuine
provider IDs and genuinely rejected proposals without rewriting output; valid
names/arguments and repeated actual IDs will remain strict. This does not prove
which field differed in the failed run. Optional `agent_witness` categories 1-8
will identify a remaining shape/witness failure only at stage 17 with
`agent_failure=3`, without exporting proposal text. Success and other failure
stages will forbid that field. Actual invocations and receipt identity will
remain authoritative; this failed run is not acceptance.

The [provider-ID and argument-projection run](https://github.com/orsetto-ai/orsetto/actions/runs/53333020741)
at `f1a0f344cf5f0f1840f021cce4ea6d065b33c69f` returned
`{"agent_case":1,"agent_failure":3,"agent_witness":2,"cleanup_failed":0,"error":1,"passed":0,"stage":17}`.
The valid case expected final text but received a call. The next investigation
will check actual tool-result/history projection and the read-once-to-final
instruction boundary. The model's proposal values were not exported; this
result alone does not establish their identities or contents. The corrected
ID and malformed-object boundaries passed fake tests and scoped review,
but native agent acceptance remains unverified.

The [receipt-derived final-guidance run](https://github.com/orsetto-ai/orsetto/actions/runs/53334272712)
at `ba6a29b77373b5df58bbf62a8243a72691954a1d` returned
`{"agent_case":2,"agent_failure":3,"agent_witness":3,"cleanup_failed":0,"error":1,"passed":0,"stage":17}`.
The valid read-and-receipt case passed. The unoffered-name probe did not produce
an unoffered name, so its rejection witness was not established. The next
investigation will check whether the synthetic proposal instructions invite
repair or substitution instead of preserving the requested input. No proposal
values were exported, and no complete native-agent acceptance is claimed.

The [clarified negative-proposal run](https://github.com/orsetto-ai/orsetto/actions/runs/53335051580)
at `554cefb45ad7959f62555da883b77658753cccdf` returned the same
case-2/name-witness failure. The valid native case passed again, but this model
still substituted the offered name in the negative probe. That native witness
will be recorded as unsupported rather than coerced or counted as passed.
The next observation run will attempt the remaining cases only after checking
actual dispatch, counts, receipts and inference idleness for each unsupported
model-witness case. The shared client will be disposed during final cleanup.
Unexpected projection, dispatcher, receipt, inference or cleanup failures will
remain fatal. Failure-only numeric observations will preserve each completed
case and unsupported witness without turning the overall proof into success.

The [six-case observation candidate](https://github.com/orsetto-ai/orsetto/actions/runs/53339155827)
at `19744fe9ba4c8e1803cbb1eeb38e2dee17bb86b6` returned
`{"artifact_category":1,"cleanup_failed":0,"container_category":3,"error":5,"exit_category":3,"exit_detail":2,"oom_category":1,"passed":0,"stage":34}`.
Docker reported OOMKilled and exit 137 under the 4 GiB bound. No case artifact
was recovered, so this result does not establish how many cases completed.
The next investigation will check the longer run's resource and SDK lifecycle
boundary. This operational failure will not be counted as unsupported model
generation or complete native acceptance.

The source/fake lifecycle review found no definite C# retention defect:
completed history, requests and streaming responses are cleared or disposed.
It cannot establish native peak or retained memory. One subsequent agent-only
experiment will use a fixed 6 GiB memory and memory-plus-swap limit, still with
no swap, network, host mounts or added capabilities. Host validation will reject
any other limit. The trained proof will remain at 4 GiB and the synthetic proof
at 2 GiB. This will not establish a desktop hardware requirement or excuse
another resource failure.

The [6 GiB observation run](https://github.com/orsetto-ai/orsetto/actions/runs/53339863766)
at `cf1e5ad82850b014ca5c50d687136bdefa0b5e9c` completed all six cases:

```json
{"agent_case":2,"agent_denied":1,"agent_failure":3,"agent_invalid":0,"agent_malformed":0,"agent_missing":0,"agent_model_requests":8,"agent_observed_cases":6,"agent_repeated":1,"agent_tool_invocations":4,"agent_valid":1,"agent_witness":3,"agent_witness_case_2":3,"agent_witness_case_3":4,"agent_witness_case_5":2,"cleanup_failed":0,"error":1,"passed":0,"stage":17}
```

The valid read/receipt/final, repeated-ID rejection and denied-grant cases
passed. The unoffered-name, malformed-argument and missing-tool generation
probes were unsupported: the model substituted a name, substituted arguments,
and proposed a call instead of the requested text, respectively. Actual
dispatcher outcomes, receipt provenance, counts and inference idleness were
checked before each case was recorded. The total was eight model requests
and four actual synthetic reads, not the eight/two all-supported expectation.
The overall proof and workflow remain failed; no unsupported case counts as
passed. Cleanup completed normally. The issue's disposable-checkpoint boundary
permits recording these unsupported combinations, not claiming full native
proposal-generation support. Native memory peak and desktop integration remain
unverified.

## Separate trained-model candidate

The separate `trained_run.py --run` path is an opt-in proposal. It does not
replace the synthetic proof.
Its public candidate is
[`techierathore/Qwen2.5-0.5B-Instruct-onnx-genai` at
`c056eda7447d7df98eba0950ffabd1f95d7aab55`](https://huggingface.co/techierathore/Qwen2.5-0.5B-Instruct-onnx-genai/tree/c056eda7447d7df98eba0950ffabd1f95d7aab55).
The publisher describes an Apache-2.0, INT4 CPU conversion of a trained
Qwen2.5-0.5B-Instruct model. Its source, conversion and license claim have not
been independently validated by this proof.

The [authorized run](https://github.com/orsetto-ai/orsetto/actions/runs/53304166055),
from commit `12954c63e301f4f5c25dfba36f44f22f39430eba`, returned
`{"cleanup_failed":0,"error":5,"passed":0,"stage":34}`. That result does not identify which container
ran, whether copying or validation failed, or its exit category. It does not
establish whether the SDK initialized or inference occurred. The diagnostic
categories below apply to future runs; they cannot classify this earlier result.

The [diagnostic run](https://github.com/orsetto-ai/orsetto/actions/runs/53304942297)
returned `{"artifact_category":1,"cleanup_failed":0,"container_category":3,"error":5,"exit_category":3,"passed":0,"stage":34}`.
The trained container's result copy failed after a signal-like exit; this does
not identify the cause or establish whether inference occurred.

The [next diagnostic run](https://github.com/orsetto-ai/orsetto/actions/runs/53305418975)
returned `{"artifact_category":1,"cleanup_failed":0,"container_category":3,"error":5,"exit_category":3,"exit_detail":2,"oom_category":1,"passed":0,"stage":34}`.
Docker reported `OOMKilled=true` and exit 137 under the 2 GiB limit. It does not
establish which operation exhausted memory or whether inference occurred.
The trained offline container's memory and memory-plus-swap limits were raised
to 4 GiB; the positive control and synthetic offline container remain at 2 GiB.
The host checks these limits before starting either container.

The [4 GiB trained proof](https://github.com/orsetto-ai/orsetto/actions/runs/53305672603)
passed at commit `795d0a9abf2c6de391d29640af0f7590eae365a2`:

```json
{"busy_rejected":1,"cancel_cleanup_ms":14.0888,"completion_ms":447.3438,"error":0,"first_token_ms":355.5399,"passed":1,"peak_working_set_bytes":1562210304,"second_turn":1,"stage":3,"terminal_results":1,"timeout_cleanup_ms":54.396,"unavailable_model":1,"updates":9}
```

In that one Linux x64 run the local catalog registered the pinned model and
the adapter completed two turns. The proof checked ordered output, observed
one SDK `Stop` final response on the first turn, rejected overlap, stopped a
held publication through caller cancellation and a deadline, and found no
missing model. It did not establish interruption of active native computation,
application-level model rejection, use of a user's cache, or production
no-egress. Metrics apply only to this fixture, prompt and runner.

The current trained proof changes that path: after registration, both the
missing name and the pinned name pass through the same proof-only client
creation boundary. A null local-catalog lookup raises `ModelUnavailableException`
before the loading/client callback; the proof checks that callback was not
entered for the missing name. The resolved pinned model is loaded and used by
the streaming client only after its SDK ID matches the requested ID; the client
is disposed before the model is unloaded. Lookup, loading and creation failures
stop the proof; there is no substitution.
Synthetic tests exercise this boundary with an injected resolver and fake
backend without initializing the SDK. The
[confined native run](https://github.com/orsetto-ai/orsetto/actions/runs/53308254481)
passed this path on Linux x64 with the pinned model and an invented missing name.
The [later confined run](https://github.com/orsetto-ai/orsetto/actions/runs/53308860608)
passed with the SDK reporting the registered model as cached at `/model` before
loading. Normal native cleanup completed; cleanup failures are covered only by
synthetic tests. Local registration references the supplied directory; it is not
proof of an SDK-downloaded cache or compatibility with a user's cache or desktop
dispatch.

The [refactored cache-guard run](https://github.com/orsetto-ai/orsetto/actions/runs/53310131693)
passed with the same registered model on Linux x64. Its synthetic tests separately
reject an uncached model before requesting its path and reject a different path.
This run does not establish active native-computation interruption or public-cache
compatibility.

The connected preparation process will fetch exactly these public files with
no proxy, cookies or authentication. Redirects are limited to one HTTPS hop:
ordinary files to the exact pinned Hugging Face resolve-cache path, LFS files
to `us.aws.cdn.hf.co`. HEAD requests observed those routes; a different route
will fail closed. The signed destination URL is not logged. Streaming downloads
are bounded by expected byte count, SHA-256, per-I/O timeout and a ten-minute
per-file deadline. The fresh private build context and container are discarded.
Candidate files are kept outside the image build context and copied into the
stopped container before its settings are inspected and it is started; they
therefore do not enter model-bearing build layers. Each file is checked again
inside confinement before SDK initialization.

| File | Bytes | SHA-256 |
| --- | ---: | --- |
| `model.onnx` | 191,725 | `4bab94c84fbdd6f3ef6351505aa3cad6d8011e99c5886b2e3def4ddd99f74cd3` |
| `model.onnx.data` | 320,970,752 | `049349730cf56adaf79e2444c11eddc76ac4b114b2953c3959274952a17d5b6c` |
| `tokenizer.json` | 11,421,892 | `3fd169731d2cbde95e10bf356d66d5997fd885dd8dbb6fb4684da3f23b2585d8` |
| `genai_config.json` | 1,581 | `a023918fb6dfdf680b0267bdb4ead00083a954194d8178d8fb1af7a0d9adbe63` |
| `tokenizer_config.json` | 691 | `bd9df05957db8b747d5b6fae78d8a00cc1f1bebe46f7bf3d159c17e0aaf9a5b2` |
| `chat_template.jinja` | 2,507 | `cd8e9439f0570856fd70470bf8889ebd8b5d1107207f67a5efb46e342330527f` |
| `LICENSE` | 11,343 | `832dd9e00a68dd83b3c3fb9f5588dad7dcf337a0db50f7d9483f310cd292e92e` |

The tokenizer-config SHA-256 above was calculated from the 691-byte pinned file,
whose Git blob identity matched the repository metadata
`c5d31a5be67e936a30586f49d3dcb556d0f186c1`.

The confined candidate uses fixed synthetic prompts, never user data. Successful
turns require nonempty, ordered publications, one observed SDK `FinalResponse`
with `Stop`, and completed cleanup; reaching a token limit, cancellation,
timeout or exception cannot count as success. Observing the single SDK task
does not establish native duplicate-terminal prevention. Model output stays
inside the container; only allowlisted numbers leave it. The earlier timeout probe
holds a publication and uses an actual deadline; it does not prove that native
computation was still running when cancellation occurred. Limits and CPU/RAM
requirements on other devices are unverified, so resource exhaustion, missing
natural `Stop` or incompatibility may produce a valid failure rather than a proof.

The [subsequent trained run](https://github.com/orsetto-ai/orsetto/actions/runs/53307057335)
also passed with cancellation requested after a delivered update without holding
publication. It observed a canceled SDK terminal task, zero committed turns,
cleanup in 9.6249 ms and a successful subsequent request. Completion winning
the race would instead fail the probe. This single Linux x64 result does not
establish that native computation was active when cancellation was requested.

The proposed stage 14 will add a separate deadline probe without holding
publication or passing caller cancellation. It will use a fresh deadline source,
distinct from the source disposed by the earlier held-publication turn. After the
first delivered update it will schedule `CancelAfter(50 ms)` once, without
resetting the timer on later updates. Completion winning the natural race will
fail the probe; it will not retry or substitute direct cancellation.
Success will require partial output, a canceled SDK terminal task with zero
committed turns, no successful final response, backend idle within ten seconds
of arming, no overlap or retained failure, and a completed subsequent request.
The numeric result will require `native_timeout_won=1`,
`native_timeout_cleanup_ms` below 10,000, and `native_timeout_recovery=1`;
stage 14 failures will be sanitized and accepted only in trained mode.
Local fake-backend tests check these conditions without initializing Foundry
Local. The [unheld deadline run](https://github.com/orsetto-ai/orsetto/actions/runs/53315694304)
passed on Linux x64 at revision `1f379a9c04a664072509ed1c7610579690266340`.
Timeout won, the SDK terminal task canceled with zero committed turns, cleanup
took 58.234 ms from arming (including the scheduled 50 ms interval), and a
subsequent request completed. This single result does not establish interruption
during active token computation, a general cleanup bound, desktop integration,
or cross-platform support. The temporary same-repository PR-label trigger and
label were removed; the workflow is dispatch-only again.

Only the allowlisted numeric result left the confined container:

```json
{"busy_rejected":1,"cancel_cleanup_ms":11.9997,"completion_ms":502.3731,"error":0,"first_token_ms":421.8088,"native_cancel_cleanup_ms":11.1364,"native_cancel_recovery":1,"native_cancel_won":1,"native_timeout_cleanup_ms":58.234,"native_timeout_recovery":1,"native_timeout_won":1,"passed":1,"peak_working_set_bytes":1623494656,"second_turn":1,"stage":3,"terminal_results":1,"timeout_cleanup_ms":57.7312,"unavailable_model":1,"updates":9}
```

The manual workflow defaults to the synthetic proof. To select the trained
proof, a future dispatcher must choose `trained` and enable both `authorized`
and `trained_authorized`. Otherwise the trained job is skipped; a skipped job
is not proof of success. Its 180-minute job limit accommodates the per-file
acquisition and container watchdog budgets, but a job-level timeout can still
interrupt cleanup. The environment guard requires a declared GitHub-hosted
Linux runner; environment variables are not authenticated provenance. This
change does not run or dispatch either mode.

The job supplies no repository secrets, has only a read-only `contents` token,
and does not persist checkout credentials. Its connected preparation still has
network access; only the native container is confined.

## Authorized run results

The proposed trained stage 15 will dispose the first SDK manager after all its
clients and models have completed cleanup, preserving only the SDK-created local
catalog registration. A fresh manager in the same process will use the same
disposable state directories and telemetry-disabled configuration. It must
resolve the model by name without re-registering, verify the cached flag and exact
registered directory before loading, and complete one ordered streaming turn with
one observed `Stop` final response and no overlap. Only then will it unregister
the model and dispose the fresh manager. The parser will require
`cached_restart_resolved=1` and `cached_restart_turn=1`.

The [SDK-manager reinitialization run](https://github.com/orsetto-ai/orsetto/actions/runs/53316920711)
passed on Linux x64 at revision `75566c4c42ff90f5f948edc4f057abd78913471a`.
It resolved the preserved local registration and completed the fresh manager's
turn without re-registering; model unloading, unregistration and manager disposal
also completed. Both native cancellation and the unheld scheduled timeout passed
again in this run. The temporary trigger and label were removed.
Missing, uncached or changed-path
registration must fail before loading; initialization, inference and cleanup
failures must not be retried or converted into success. If fresh initialization
fails, no disposed manager will be reused for unregistration: the confined
container's private state will be discarded by the existing container cleanup.
This is SDK-manager reinitialization, not process restart, crash recovery,
production desktop integration or an SDK-downloaded public-cache fixture.

```json
{"busy_rejected":1,"cached_restart_resolved":1,"cached_restart_turn":1,"cancel_cleanup_ms":18.5036,"completion_ms":566.4551,"error":0,"first_token_ms":415.9898,"native_cancel_cleanup_ms":18.2384,"native_cancel_recovery":1,"native_cancel_won":1,"native_timeout_cleanup_ms":65.1205,"native_timeout_recovery":1,"native_timeout_won":1,"passed":1,"peak_working_set_bytes":1562390528,"second_turn":1,"stage":3,"terminal_results":1,"timeout_cleanup_ms":64.6324,"unavailable_model":1,"updates":9}
```

The [authorized GitHub-hosted run](https://github.com/orsetto-ai/orsetto/actions/runs/53292504991) used commit
`5b4b4da28f6f3fa70c1494418f57f003e8677f11` and returned only the
allowlisted numeric failure. A separately authorized
[repeat](https://github.com/orsetto-ai/orsetto/actions/runs/53293760958), using
commit `a35293efb65a88e9f5486c3d3ce232d8f03af148`, returned the same result:

```json
{"cleanup_failed":0,"error":4,"passed":0,"stage":5}
```

Stage 5 is SDK initialization; error 4 is an SDK/runtime failure. Those numeric
results do not identify their cause. The preceding positive controls, confinement
checks and fixture validation completed according to the proof's stage sequence;
these checks do not establish a general no-egress guarantee. Model registration,
model inference and cancellation were not reached. The runner reported no
cleanup failure. No SDK logs or exception messages were inspected.

A separately authorized [diagnostic run](https://github.com/orsetto-ai/orsetto/actions/runs/53296290173)
used commit `d2659652c71d1e5fedf1fa4e9bf61c86ec8e80f2` and returned:

```json
{"cleanup_failed":0,"error":4,"managed_error_category":1,"passed":0,"sdk_error_category":0,"stage":5}
```

In the fixed categories below, this indicates that `CreateAsync` threw an
uncoded SDK exception whose direct inner exception was `DllNotFoundException`.
It does not identify the missing library or distinguish a direct dependency from
a transitive dependency. The earlier failures cannot be classified from this
result. Model registration, inference and cancellation were not reached, and
the runner reported no cleanup failure. No SDK logs or exception messages were
inspected.

Static inspection identified a candidate missing dependency: the pinned
[runtime package](https://api.nuget.org/v3-flatcontainer/microsoft.ai.foundry.local.runtime/2.5.0/microsoft.ai.foundry.local.runtime.2.5.0.nupkg)
contains `libfoundry_local.so` with a `DT_NEEDED` entry for `libatomic.so.1`.
The pinned Linux x64 runtime image does not contain a `libatomic` file, while
the pinned SDK image contains `libatomic.so.1.2.0`. The proof image will copy
that file from the SDK stage. Static inspection found matching x86-64 architecture
and a `libc.so.6` dependency present in the runtime image. The seven versioned
libc symbols required by that `libatomic` file are present in the pinned runtime
libc. Foundry's library declares no version requirements attributed to libatomic.
The later successful proof is consistent with the dependency change, but does not
by itself establish that `libatomic` caused the earlier failures.

The separately authorized [candidate proof](https://github.com/orsetto-ai/orsetto/actions/runs/53299870062)
used commit `1eaf28bdc29e4befc68e342793e255ad380cca4b` and returned:

```json
{"busy_rejected":1,"cancel_cleanup_ms":4.4648,"completion_ms":27.2939,"error":0,"first_token_ms":20.6596,"passed":1,"peak_working_set_bytes":116092928,"second_turn":1,"stage":3,"terminal_results":1,"timeout_cleanup_ms":0.626,"unavailable_model":1,"updates":15}
```

In the confined synthetic run, the proof validated ordered first-turn output,
one terminal result, a second full-conversation request, busy rejection, a
cancelled turn, a simulated timeout and an unavailable model. Cleanup completed
without a reported failure. These single-run timings and memory apply only to the
tiny fixture on that runner. They do not establish trained cached-model behavior,
production no-egress or other platform support.

## Disclosed natural-EOS variant

The pinned
[generator](https://github.com/microsoft/Foundry-Local/blob/b67031d25e6abce0ce1b333a3d656eca06a745b5/sdk_v2/cpp/test/testdata/tiny-paged-attention/generate-model.py)
assigns the only winning logit to
`3 + (total_token_ids + 7 * sequence_length) % 95`: generated IDs are always
**3 through 97** under greedy decoding. Its
[configuration](https://github.com/microsoft/Foundry-Local/blob/b67031d25e6abce0ce1b333a3d656eca06a745b5/sdk_v2/cpp/test/testdata/tiny-paged-attention/genai_config.json)
sets `eos_token_id=1`; the tokenizer maps the EOS string U+E001 to that same
reserved ID. IDs 3 through 97 decode to printable ASCII. No winning output can
be EOS, and the proof supplies no decoded stop strings.

The superseded first-turn proof set `MaxOutputTokens=16` and `DoSample=false`. Arithmetic
evaluation of its fixed ASCII chat template gives the first sixteen IDs
`17, 41, 89, 90, 92, 96, 9, 25, 57, 26, 59, 30, 67, 46, 4, 15`.
This calculation did not load or execute the ONNX model. Even if all sixteen
characters match, that establishes only the expected prefix, not a successful
terminal result.

The pinned
[Engine stream](https://github.com/microsoft/Foundry-Local/blob/b67031d25e6abce0ce1b333a3d656eca06a745b5/sdk_v2/cpp/src/inferencing/generative/chat/onnx_engine_chat_stream.cc)
maps `MaxGeneratedTokens` and `MaxSessionTokens` to `Length`, not `Stop`.
The first request fits its context budget, so an otherwise successful run will
hit the sixteen-token output limit and return `Length`. The linked adapter's
`ValidateFinishReason` in `c866a40` will then throw `InferenceFailedException`,
and the wrapper will report failure rather than normal stream completion.
That original configuration will remain a negative arithmetic test.

`StopString` also maps to `Stop` upstream, but it is a distinct caller-configured
termination, not natural EOS. The typed managed search options do not expose
stop strings; Foundry's serialized stop-string option is explicitly internal.
The proof will not use an internal stop-string key, copy the adapter or weaken
its assertion. It will **not claim the original configuration naturally stops**.

After verifying all four original Git blobs, `derive_assets` will make exactly
these semantic metadata changes:

- `genai_config.json`: `model.eos_token_id` will change from 1 to **15**.
- `tokenizer_config.json`: `eos_token` will change from U+E001 to **comma**.
- `tokenizer.json`: comma will additionally be registered as a special token
  with its existing vocabulary ID **15**. Existing vocabulary IDs, original
  special tokens, merges, preprocessing, chat template and graph will remain unchanged.

The result will have a distinct local ID, `orsetto-tiny-eos15-generic-cpu:1`.
`DERIVATION.json` in the image will record the source commit, original blob
identities, changed metadata hashes and absence of graph changes. No model assets
will be committed. Serialization will use UTF-8, ASCII JSON escapes, two-space
indentation and a trailing newline. Both orchestration and the confined process
will reject unexpected derived hashes; the latter will check them and the
original ONNX blob **before SDK initialization**.

| Derived file | Bytes | SHA-256 |
| --- | ---: | --- |
| `genai_config.json` | 1,366 | `23a84b46d12a2ad36f585913bb3907f92d942c1792513e2db10e8f25ed94d977` |
| `tokenizer.json` | 2,873 | `521e67e7a9486b1f10e4b234e2471b75a7721ca15e992c5d57bf5969e51b2e1f` |
| `tokenizer_config.json` | 352 | `7c5ce2bda57333b8c5b6fb93dedce9e68ed0eb3edf8d8afdaaf26fbfb19d5ca2` |

This is a supported metadata mechanism, not a binary graph patch:
the [GenAI configuration reference](https://onnxruntime.ai/docs/genai/reference/config.html)
defines `eos_token_id` as a model setting. The pinned GenAI 0.20.0
[configuration parser](https://github.com/microsoft/onnxruntime-genai/blob/68745efd083d0cb03b94e7c3f175a918abf428f6/src/config.cpp)
will read that ID, and its
[CPU greedy search](https://github.com/microsoft/onnxruntime-genai/blob/68745efd083d0cb03b94e7c3f175a918abf428f6/src/search.cpp)
will mark completion when it samples that configured ID. Registering an existing
vocabulary token as special without allocating a different ID is documented by
[Tokenizers](https://huggingface.co/docs/tokenizers/v0.20.3/api/tokenizer#tokenizers.Tokenizer.add_special_tokens);
it is also the original fixture's pattern for IDs 0–2.

Pinned
[Engine request code](https://github.com/microsoft/onnxruntime-genai/blob/68745efd083d0cb03b94e7c3f175a918abf428f6/src/engine/request.cpp)
(`StageGeneration`, `CompleteGeneration`) will classify sampled EOS as `EosToken`
before output/context limits. Greedy EOS will not be appended to visible or
resident tokens. Foundry's Engine stream will map that EOS to `Stop`; the linked
adapter will require that result on every uncancelled turn.

**Predictions, not observed native results:**

| Turn | Exact rendered ASCII prompt | Visible tokens before EOS | EOS sample |
| --- | --- | ---: | ---: |
| First, also each fresh recovery turn | `[user]Fixed prompt.[assistant]` | 15 | 16 |
| Second full-conversation request | First rendered prompt + first visible text + `[user]Continue.[assistant]` | 35 | 36 |

The second request will explicitly supply the first user message, the observed
first assistant reply and the new user message. The linked adapter now treats
that full list as authoritative and clears only its exclusively owned native
transcript before submission. The expected rendered prompt, EOS arithmetic and
output budget are unchanged; this is not a retained-generator/KV-cache proof.
See the [ownership and history contract](../../specifications/streaming-inference-boundary.md#authoritative-request-history).

Expected first text:

```text
.Fvwy}&6V7X;`K!
```

Expected second text:

```text
BngY=dS1L#0J~(:^Gx{".Fvwy}&6V7X;`K!
```

The old second prompt `Again.` will never reach EOS15 in its arithmetic cycle;
it will be a negative test, not silently retried. `Continue.` is the explicitly
declared synthetic replacement. Both reference implementations will fail if EOS
is not reached within the budget; neither will truncate text and call it success.

All turns will explicitly set `DoSample=false` and `MaxOutputTokens=40`;
the unchanged model search defaults also specify greedy decoding. This tiny
fixture's `search.max_length=128` is **not** the same setting as the per-turn
output budget. Foundry's
[Engine adapter](https://github.com/microsoft/Foundry-Local/blob/b67031d25e6abce0ce1b333a3d656eca06a745b5/sdk_v2/cpp/src/inferencing/generative/chat/onnx_chat_engine.cc)
will forward the requested output budget through `SetMaxGeneratedTokens` and
validate combined resident/input/output capacity against Engine capabilities.
GenAI's `CreateRequestParams` will use the Engine session limit for search
length, rather than treating the model's 128 default as a per-turn output count.
The proposed prompts are conservatively below **both** limits: first prompt
30 + output budget 40 = 70; second complete prompt 71 + budget 40 = 111,
below 128 and model context length 1,024. The predicted natural finishes occur
before even the output budget. These are exact fixture/source calculations;
the later synthetic proof exercised tokenizer ingestion, native generation and
the adapter's required stop finish for this fixture.

## Explicit execution boundary

The synthetic mode is eligible only through `workflow_dispatch` and requires
`authorized`. The manual trained mode also requires `trained_authorized`.
Invalid static references or input hashes will fail before image construction or
native execution. GitHub normally requires the
workflow to exist on the default branch before dispatch; an unmerged draft is
not assumed dispatchable. Earlier authorized runs used temporary, specifically
approved pull-request label triggers that were removed. No release was created.

The connected GitHub-hosted VM will acquire public inputs and restore packages
before building an image. This preparation and GitHub's runner communications are
intentional network use: the entire job is **not** a zero-egress environment.
Only the native inference container will be confined. No Foundry SDK or model
will initialize in the build stage, positive-control stage, or runner process.
The runner will use an allowlisted build context, never the checkout, `.git`,
host home, credentials or model caches as container mounts.

The offline container will have Docker's `none` network namespace, a private
writable container layer, no capabilities, no new privileges,
private PID/IPC/cgroup namespaces, no caller-supplied host mounts or devices, and logging disabled.
A custom x64 seccomp filter will deny all socket families except private UNIX
domain sockets, namespace entry/creation and io_uring (which could otherwise
bypass socket syscall filtering). It will not change host firewall settings.
The host will inspect these settings **before starting** either container.
The nonroot process will write only its private `/state` directory, not a host
mount. A container-layer directory will retain the numeric result after exit;
a tmpfs would disappear on stop and therefore cannot serve as this handoff.
Docker will still supply its usual runtime-managed proc/sys filesystems and
hosts/hostname/resolver files; this is not a promise of zero kernel-managed
mounts. The hostname and resolver will be fixed synthetic values, with DNS set
to `127.0.0.1`. No contributor's filesystem, host credentials or daemon socket
will be exposed. If “no host mounts” is intended to prohibit even Docker's
runtime-managed files, this Docker route will not meet that stronger requirement.

Before native initialization, the offline process will verify its interfaces,
IPv4 routes, capabilities, seccomp state, absence of inherited socket descriptors,
and denial of IPv4/IPv6 TCP and UDP socket creation. This denies direct-IP
connections and DNS traffic at socket creation, rather than relying on a failed
DNS lookup. An additional `.invalid` lookup must fail without timing out.
Docker's namespace also isolates abstract UNIX sockets; known filesystem broker
paths must be absent and their connection attempts must fail with
`AddressNotAvailable` (.NET's mapping for UNIX ENOENT).
No host socket, resolver daemon, Docker socket or host descriptor is supplied.

A separate no-network, non-native container will first exercise synthetic TCP
and UDP loopback exchanges, IPv4-mapped IPv6 exchanges, localhost resolution and
a private UNIX socket. These are positive controls for the probes, **not**
successful public-network or native IPv6 connectivity controls. Both stages
must pass; a missing IPv6 implementation, unexpected descriptor, unavailable
syscall policy or inaccessible runtime is a failed proof, never a skipped test.
The seccomp filter, not CI telemetry suppression, will enforce network denial.

## Pinned public inputs

Upstream commit: `b67031d25e6abce0ce1b333a3d656eca06a745b5`
(Foundry Local 2.5.0). The
[upstream fixture](https://github.com/microsoft/Foundry-Local/tree/b67031d25e6abce0ce1b333a3d656eca06a745b5/sdk_v2/cpp/test/testdata/tiny-paged-attention)
contains an MIT-licensed, deterministic, untrained CPU decoder. Acquisition will
check exact byte counts and immutable Git blob identities in `run.py`:

| File | Bytes | Git blob |
| --- | ---: | --- |
| `decoder.onnx` | 5,175 | `8a29c990a3da1f89d23c0c2fd56eac53c49aac5c` |
| `genai_config.json` | 1,365 | `f259b046ed86cbffadc0ccace94749d369e78b39` |
| `tokenizer.json` | 2,699 | `148ec469700ed5b43eec29c04a1c4cae523165f9` |
| `tokenizer_config.json` | 357 | `2c0a3bdbd2d1eee94399141fbe7d3886fafd72b1` |

The upstream root `LICENSE` will accompany the assets; weights and third-party
data will not be committed. The fixture measures native mechanics, not trained
language-model quality, real-model hardware suitability or tool-call fidelity.

The Dockerfile will pin .NET SDK **10.0.405** and runtime **10.0.16** images by
registry digest. The project will lock Foundry Local SDK/runtime **2.5.0**,
ONNX Runtime **1.32.0**, GenAI Foundry **0.20.0**, and AI abstractions **10.0.0**.
Restore will use a credential-free NuGet configuration and locked dependency graph.
It will link the existing streaming wrapper/backend sources, not modify them.
The harness will configure a newly created empty session before transferring
exclusive ownership to the adapter. It will not inspect, reset or dispose that
session after transfer; client disposal owns the entire adapter lifetime.

The native phase will set `DisableNonessentialTelemetry=true` before
`FoundryLocalManager.CreateAsync`, with `Web=null`, `UseSharedHost=false` and
private state paths. It will use `GetCatalogAsync(CatalogType.Local)` and
`RegisterModelAsync` with `chat-completion`, `CPU`, and `CPUExecutionProvider`
metadata. It will not enumerate a public catalog or call a download/provider
preparation API. ProcessInfo may still be attempted, but Internet sockets will
be denied. State will never be reconnected for later upload.

## Evidence and limits

The proposed test will compare each partial-text prefix with the fixture's
independent arithmetic reference, require more than one update and one stream
completion, measure time to first text, completion and peak working set, and
exercise a second turn only after idle cleanup. It will also resolve an explicitly
missing local model ID.

Cancellation and timeout cases will deliberately hold an adapter publication,
reject a concurrent request, request cancellation, await real adapter/native
response disposal within five seconds, then run another turn. The tiny native
producer might already finish while publication is held: these cases will test
native response cleanup and wrapper ownership, **not prove interruption during
long-running native computation**. Only after idle/native-response cleanup,
the experiment will submit the complete fixed recovery request through the same
client. The adapter, not the harness, will clear any private completed turn.
The exact first-turn EOS prediction must still match whether native completion
or cancellation won; the harness will not inspect or manipulate the transferred
session. This request-authoritative reset may rebuild the generator. It is not
evidence of preserving an interrupted conversation or reusing its KV cache.
The outer container watchdog will fail and
destroy a hung run; forced destruction is never reported as successful cleanup.
A successful test will not finish #28's trained cached-model/application proof.

Only a bounded JSON object with allowlisted numeric fields will leave a stopped
container. Raw output, exception text, SDK logs, telemetry databases and state
directories will not be logged or uploaded. No artifact upload action is used.
Containers and private state will be destroyed on success, failure or watchdog
timeout; they will never be restarted with network connectivity.

### Allowlisted failure diagnostics

The runner will read the stopped container's bounded numeric result **before**
checking its exit status. A valid failed result will retain its native stage
and category even when the process exits nonzero. Missing/malformed artifacts,
unknown codes, sensitive fields and inconsistent successful-result/nonzero-exit
combinations will fail closed; the runner will never print their contents.

Example failure, containing only fixed codes:

```json
{"passed":0,"stage":5,"error":4,"cleanup_failed":0}
```

| Native stage | Operation attempted |
| --- | --- |
| 0 | Entry guards and filesystem/broker checks |
| 1 | Non-native positive controls |
| 2 | Offline confinement |
| 3 | Successful native completion only |
| 4 | Derived fixture validation |
| 5 | Embedded SDK initialization |
| 6 | Local catalog registration/model load |
| 7 / 8 | First / second full-conversation request |
| 9 / 10 | Cancellation / timeout and recovery |
| 11 | Missing local model check |
| 12 | Model unload/unregistration or manager disposal |

| Host stage | Operation attempted |
| --- | --- |
| 20 / 21 | Authorization/reference guards / private build-context preparation |
| 22 / 23 | Pinned acquisition/derivation / image build |
| 30 / 31 / 32 / 33 | Container create / inspection / start / wait |
| 34 / 35 | Numeric artifact copy or validation / exit-status consistency |
| 36 / 40 / 41 | Container / private context / image removal |

When `CreateAsync` itself throws a `FoundryLocalException`, a failed stage-5
result will additionally contain `sdk_error_category`: **0** for a null code,
**1** for Ok, **2** NotImplemented, **3** Internal, **4** InvalidArgument,
**5** InvalidUsage, **6** OperationCancelled, **7** Network and **8** for any
unknown code. These are fixed categories, not raw numeric SDK values. Native
cancellation normally becomes `OperationCanceledException`, not a coded
exception. If that directly caught exception has a null code, a second field,
`managed_error_category`, describes its direct inner exception only: **0** no
inner exception, **1** `DllNotFoundException`, **2** `EntryPointNotFoundException`,
**3** `BadImageFormatException`, or **4** any other type. It does not identify
the failing library or prove the origin of the exception; nested exceptions and
exception contents are not inspected. Absence of either field does not identify a cause.
Stage 5 also includes checks outside `CreateAsync`, and the earlier 5/4 result
contained no SDK category and cannot be retrospectively classified.

For a host stage-34/error-5 failure, the runner will additionally emit fixed
numeric categories:

| Field | Values |
| --- | --- |
| `container_category` | **1** positive control, **2** synthetic offline, **3** trained offline |
| `artifact_category` | **1** Docker copy command failed, timed out or could not start; **2** copied data failed parsing or validation |
| `exit_category` | **0** unavailable or unrecognized; **1** zero; **2** nonzero 1–127; **3** 128–255, conventionally signal-like |

For a trained-container copy failure only, `exit_detail` will be **0** unknown,
**1** zero, **2** 137, **3** 139, **4** other signal-like, or **5** other
nonzero. `oom_category` will be **1** when Docker reports `OOMKilled=true`,
**2** when it reports false, or **0** when inspection fails or is unrecognized.
The inspection will request only this Boolean after the container exits.

These are classifications, not raw exit codes or exception details. Category 3
does not prove a signal or OOM kill: a process can explicitly return a value in
that range, and OOM behavior can differ. A false OOM flag does not exclude
memory pressure; a true flag does not prove why the result copy failed.
An exit category of 1 does not make an invalid or missing artifact successful.
Copy failure does not prove a file was absent; a validation failure may also
reflect a parser defect. Stage 34 follows a completed Docker wait but can occur
for either container. Cleanup failures still set `cleanup_failed` without
replacing these categories.

Synthetic desktop tests exercise `RunNative` with a failing injected initializer,
serialize its result through the proof's error handler, and pass that JSON to the
Python artifact validator. They do not execute the guarded dispatch or native SDK.

Error categories will be **0** success, **1** condition/validation failure,
**2** unexpected cancellation, **3** timeout, **4** SDK/runtime/host operation
failure, **5** unavailable or invalid artifact, **6** inconsistent exit status,
and **7** host cleanup failure. Native errors will use only 1–4. If host cleanup
also fails while a primary failure is propagating, `cleanup_failed=1` will
preserve that primary stage/category; a cleanup-only failure will use category 7.
Success JSON will be emitted only after container, context and image cleanup succeeds.
An unexpected unclassified orchestration defect will use fixed fallback 20/4.
Neither exception type names nor payloads, subprocess output, URLs, paths,
credentials, model text, SDK logs or telemetry will be included.

Fixture acquisition will refuse redirects before following them, retain the
exact pinned public host, and disable proxy handling. Byte-count, Git-blob and
derived-hash checks will remain mandatory. The redirect regression will use a
synthetic in-memory HTTPS handler, never a real network endpoint.

Local checks that will not initialize Foundry:

```text
cd prototypes\OfflineInference
python -B -m unittest test_run.py
dotnet restore OfflineInference.csproj --configfile NuGet.Config -r linux-x64 --locked-mode
dotnet build OfflineInference.csproj --no-restore --configuration Release -r linux-x64
dotnet list OfflineInference.csproj package --vulnerable --include-transitive --no-restore
```

From the repository root, also run:

```text
python .github\scripts\check_repository.py
git diff --check
```

Restore before a no-restore build when generated package assets are absent.
Keep `-r linux-x64` on restores to preserve the lock's runtime target, and
use `--no-restore` for vulnerability scans so they cannot rewrite the lock.
These checks will not establish native tokenizer ingestion, Linux confinement,
SDK initialization, finish reason or cancellation behavior; those require the
separate authorized disposable proof.

Do not run the native executable or `run.py --run` on a contributor's host.
The entry point and `run_container` helper will reject non-Linux systems and
missing or self-hosted runner declarations before container commands. These
environment values are not authenticated runner provenance or a security
boundary; do not override them or invoke other helpers to bypass this check.
The disposable Linux x64 result will not establish Windows, Linux ARM64 or
macOS support. Intel macOS has no Foundry Local 2.5.0 native asset. Accessibility,
localization and the actual Avalonia window are unaffected and will not be tested
by this proof.

Sources: [Docker network none](https://docs.docker.com/engine/network/drivers/none/),
[Linux network namespaces](https://man7.org/linux/man-pages/man7/network_namespaces.7.html),
[container logging](https://docs.docker.com/engine/logging/configure/),
[upstream local-registration test](https://github.com/microsoft/Foundry-Local/blob/b67031d25e6abce0ce1b333a3d656eca06a745b5/sdk_v2/cpp/test/sdk_api/bring_your_own_model_e2e_test.cc),
[upstream CPU Engine tests](https://github.com/microsoft/Foundry-Local/blob/b67031d25e6abce0ce1b333a3d656eca06a745b5/sdk_v2/cpp/test/internal_api/chat/dynamic_engine_chat_test.cc).

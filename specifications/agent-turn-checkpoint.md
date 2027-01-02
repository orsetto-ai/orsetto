# Bounded agent turn: local model checkpoint

**Status:** Disposable prototype implementation for [issue #29](https://github.com/orsetto-ai/orsetto/issues/29), under [epic #8](https://github.com/orsetto-ai/orsetto/issues/8). This is not a production feature. The local native run remains an opt-in verification step and must pass before the issue is considered complete.

The proof uses Microsoft Agent Framework 1.25.0 with `UseProvidedChatClientAsIs = true`, a declaration-only `read_synthetic_note` tool, one fixed synthetic workspace, and a grant checked at the only action boundary. The shared dispatcher accepts only its sealed scripted fake or its sealed local proposal adapter; arbitrary or decorated `IChatClient` instances are rejected. A receipt is created only after that dispatcher validates the exact call, workspace, note, grant and cancellation state. Plain text, including text that claims a read happened, never creates a receipt.

Foundry Local 2.5's existing adapter accepts text only and rejects chat options and non-text content. The native proof therefore uses a narrowly scoped, prompt-projected JSON proposal protocol rather than assuming native tool-call support. Before transport, the adapter binds and validates the model id, agent identity, exact instructions, single declaration-only tool and supported option set. It projects only the fixed workspace/schema, the current synthetic request and dispatcher-verified calls/results. It calls the raw `StreamingChatClient` directly with one user text message and no options; it has no tool middleware, retries, arbitrary loops or action authority.

The native agent requests the typed `ChatResponseFormat.Json` format in its `ChatOptions`. The proof-owned Foundry `ChatSession` receives equivalent native guidance options `guidance_type=json_schema` and a structural `anyOf` schema for the exact tool-call and no-tool-text envelopes. The schema requires the envelope's fields and value kinds and rejects extra outer fields, but leaves tool names, call IDs, and the contents of the `arguments` object unrestricted. This preserves unoffered-name and malformed-argument witnesses for the parser and dispatcher; the schema does not constrain the note value or type.

The protocol accepts exactly one of two JSON object envelopes: a tool proposal with exactly `type`, `call_id`, `name` and `arguments` (`type` is `tool_call` and `arguments` has exactly one string property, `note`), or a no-tool answer with exactly `type` and `text` (`type` is `text`). Duplicate fields, malformed/oversized JSON, extra or missing fields, non-string values, nested arguments and non-object envelopes are invalid. Unknown tool names and out-of-enum note strings remain typed proposals so the dispatcher can witness their specific rejection categories. Plain text outside the envelope remains a no-tool response, not success.

Foundry Local streams typed `TextItem` instances; the adapter projects `TextItem.Text` verbatim into assistant text updates and uses the terminal `Response` only for its finish reason. A focused fake-session test verifies the generated JSON text crosses that adapter boundary unchanged without creating a native runtime or serializing the terminal response.

The local mode runs six one-shot cases against the cached named CPU model, using a maximum of two complete model requests per case:

1. Valid call, actual receipt and final text: two requests, one invocation.
2. Unoffered tool name: one request, no invocation.
3. Malformed note argument: one request, no invocation.
4. Repeated call id after the first actual receipt: two requests, one invocation total.
5. Plain text claiming a read without a call: one request, no invocation.
6. Valid call denied by the grant: one request, no invocation or receipt.

The expected total is eight actual model requests and two actual synthetic reads. The result reports `agent_valid`, `agent_invalid`, `agent_malformed`, `agent_repeated`, `agent_missing`, and `agent_denied` only after verifying each observed proposal category and dispatcher outcome; request and invocation totals come from the adapter and action boundary counters. Any unexpected native output fails the proof without retry, logging raw model output or altering it to fit a case.

For a failed agent stage only, the harness adds bounded numeric diagnostics; all are omitted after success:

- `agent_case`: `0` binding/setup, `1` valid, `2` unoffered, `3` malformed arguments, `4` repeated id, `5` missing tool, `6` denied grant.
- `agent_failure`: `1` binding, `2` malformed/oversized proposal parse, `3` proposal shape or witness mismatch, `4` dispatcher outcome, `5` model-request/action counts, `6` receipt identity/content, `7` local inference failure or timeout, `8` unexpected proof failure.
- `agent_format`: emitted only with `agent_failure=2`; `1` empty output, `2` Markdown fence, `3` non-object prefix, `4` missing object close/truncated JSON, `5` invalid JSON syntax, `6` duplicate properties, `7` oversized output, `8` other parse rejection.

These codes report only the failed stage/category, never exception text, SDK diagnostics, prompts or model output. Plain-text output remains a no-tool response; when a case requires a tool proposal, its structural format code can diagnose the mismatch without treating it as a receipt. A primary case failure retains its stage diagnostics even if cleanup also fails; a cleanup-only failure is stage 18 and carries no case diagnostics. The parser/host maps them to the sanitized proof result; successful output retains the exact six flags and actual request/invocation totals.

The full native pipeline owns manager initialization, cached model resolution at `/model`, CPU registration metadata, model load, `ChatSession`, bounded inference, idle wait, unload, unregister and manager disposal. It uses the same named model and safe in-process configuration as the trained proof. Native initialization and model generation are deliberately excluded from unit tests; execute the dedicated proof only inside the existing confined Linux harness. No service, listener, network fallback, download, shell tool, real workspace or production project is involved.

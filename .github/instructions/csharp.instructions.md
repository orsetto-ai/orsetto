---
applyTo: "**/*.cs,**/*.csproj,**/*.props,**/*.targets"
---

# C# and .NET 10

- Use nullable annotations and explicit types for job states, permission decisions and operation results. Keep a denied request distinct from cancellation and runtime failure.
- Pass `CancellationToken` through model, storage and file operations. Await work rather than blocking the UI thread. Dispose streams, database connections and model resources on failure and cancellation too.
- Use platform path APIs, not string prefixes or assumed case rules, to reason about file locations. Account for symbolic links and targets that change after review.
- Log operation identifiers and safe error categories, not prompts, document text, full paths or provider payloads. Preserve actionable errors without passing raw exceptions to the UI.
- Keep runtime-specific packages at the adapter boundary. Add dependencies only for an existing target with an explicit need.

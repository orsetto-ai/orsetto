---
applyTo: "**/*.cs,**/*.csproj,**/*.axaml,**/*.slnx,**/*.sln,**/*.md"
---

# Desktop architecture

- Keep the C#/.NET 10 desktop process self-contained across Windows, macOS and Linux. Views call application operations through view models. Keep Avalonia, SQLite and model runtime types out of domain decisions. No web UI, HTTP bridge or listener.
- Coordinate tasks with Microsoft Agent Framework. Supply `IChatClient` through an embedded Foundry Local adapter. Surface missing models, unsupported hardware and offline failures locally; do not redirect requests or start downloads without consent.
- Expose only named operations with typed inputs. Validate the resolved target against the user's grant immediately before access. Show the exact proposed write and request fresh approval if the target or contents change. Never execute arbitrary shell commands.
- Persist job transitions and the minimum recovery data transactionally in SQLite. Distinguish pending review from committed writes. Reconcile an interrupted write before retrying it; never replay an uncertain side effect blindly.
- For design changes, describe the affected boundary, data lifetime, failure path and cross-platform verification. Distinguish a proposal from shipped behavior.

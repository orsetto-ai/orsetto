<img src="assets/Orsetto-Cub.png" alt="Orsetto Cub logo" width="112" height="112">

# Orsetto

Orsetto is a planned native, local-first AI agent for Windows, macOS, and Linux. The goal is to let you work with files on your computer, review proposed changes, and decide what gets written, without needing a cloud account.

**Status:** Orsetto is in planning. A disposable desktop prototype is under development; there is no production application or public build.

## From a folder of notes to a report

Imagine selecting a folder of meeting notes and asking Orsetto:

> Draft a weekly report from these notes. List the decisions, open questions, and next steps.

Orsetto would show you the draft and where it proposes to save `weekly-report.md`. You could request edits or approve the write. If you restarted the app during review, you could pick up with the same draft, still waiting for your approval.

The [restart-safe report fixture](specifications/restart-fixture.md) specifies how this scenario will be verified with disposable data.

## Planned architecture

The desktop app would use **C# and .NET** with **Avalonia** for the native interface, **Foundry Local** to run models on your computer, and **Microsoft Agent Framework** to coordinate the agent's tasks. No web server would be required.

## Feedback

What would you want to review before an agent changes your files? [Share a use case or suggestion on GitHub Issues](https://github.com/orsetto-ai/orsetto/issues).

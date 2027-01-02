# Contributing to Orsetto

Orsetto is in planning. Today you can clarify a workflow, report a problem with the public materials, improve contributor tooling, or work on the disposable desktop prototype. There is no production application to install.

## Start with an issue

Search [open and closed issues](https://github.com/orsetto-ai/orsetto/issues) first. Use **Bug** for a reproducible problem, **Feature** for a user outcome, or **Task** for a bounded piece of work. For sensitive reports, follow [SECURITY.md](SECURITY.md) instead.

Before implementation or agent assignment, make the issue usable on its own:

- Link the parent epic or explain why this is standalone maintenance. New ideas can start untriaged; settle the parent before handoff.
- State the outcome, affected areas, exclusions, dependencies and decisions still needed. Split work that cannot be reviewed independently.
- Give observable acceptance criteria and a way to verify each one, including what should happen on denial or interruption when relevant.
- Identify data read, stored or sent and the permission required. For UI changes, specify keyboard, screen reader and translation expectations. Say when an area is unaffected.

For example: **Given** a draft awaiting approval, **when** Orsetto restarts, **then** the same draft is available for review and no destination file has been written. Verify with a temporary folder and invented notes.

## Verify a change

From the repository root, use Python 3.12 or 3.13 in an isolated environment. Install the checker dependencies once with `python -m pip install --only-binary=:all: -r .github/scripts/requirements.txt`. Stage only the files you intend to submit, then run:

```text
python .github/scripts/check_repository.py
git diff --cached --check
```

The checker reads working copies of tracked files, including newly staged paths. It checks contributor metadata, issue forms, the pull request template, logo assets and local file links in public Markdown. It does not fetch remote URLs. Preview changed Markdown and forms, and check changed external links manually.

For changes to the disposable desktop prototype, also run `dotnet test --configuration Release` from `prototypes/Desktop.Tests` with an SDK that supports .NET 10. Run desktop checks separately and record the platforms and accessibility tools actually exercised.
The repeatable fake-client lane and separately authorized native-evaluation
boundary are documented in
[model evaluation lanes](specifications/model-evaluation-lanes.md).

The bounded structural foundation has separate
[solution build commands](specifications/foundation-solution.md). It requires
a stable .NET 10 SDK and does not promote the disposable harness or establish
production support. Run its restore, Release build and tests separately from
the prototype.

The [three-OS solution checks](specifications/solution-ci.md) will run the same
headless commands on unprivileged hosted runners. They will not download models,
use secrets or establish desktop UI support on those platforms.

## Submit a pull request

Work on a short-lived branch from `main`. Link the issue, not just the epic, and map each acceptance criterion to a result. Include the exact commands or manual steps used and note anything not exercised. Keep unrelated edits out.

Use synthetic fixtures. Remove private paths, prompts, file contents, credentials and identifying details from examples, screenshots and logs. Keep ignored material out of the change. Read the [agent guide](AGENTS.md) for the planned desktop boundaries.

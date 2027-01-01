---
applyTo: "**/tests/**,**/Tests/**,**/*.Tests/**,**/*Tests.cs,**/*Test.cs"
---

# Testing Orsetto

- Test the issue's observable outcome. For a bug, capture the failing scenario before the fix. Keep setup deterministic with synthetic documents, a temporary workspace and no network or user profile access.
- Substitute a controllable `IChatClient` for normal tests. Cover streaming cancellation and local model unavailability without downloading a model. Keep real device checks explicit and opt-in.
- For persistence, reopen a temporary SQLite database after an interrupted transition. Verify the draft survives, approval is not inferred and a completed write is not repeated.
- Exercise permission denial, changed targets and cancellation. Assert both the reported state and absence of unintended file changes or sensitive diagnostics.
- Test view model commands without a window. Record separate desktop checks for focus, keyboard access, assistive technology, translations and scaling, naming each platform actually exercised.

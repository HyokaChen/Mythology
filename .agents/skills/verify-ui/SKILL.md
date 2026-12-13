---
name: verify-ui
description: >-
  Drive the real surface before claiming a UI or behavior change works. Use when a
  change touches the TUI, the Desktop app, session startup, slash commands, tool
  output shown in the UI, or any behavior that only exists at runtime. Runs the
  repo's scripts, captures the real terminal/app, and reports what was observed
  instead of what the code suggests. Build success is not verification.
user-invocable: true
---

# Verify UI

Every claim in the final report must be something you actually observed. `dotnet build` passing says the code compiles, not that the feature works.

## Pick the surface

| Change | Drive this |
|---|---|
| TUI layout, keys, slash commands, session start | `dotnet run --project src/Host` in a real terminal |
| Desktop window, dialogs, startup, brief | `dotnet run --project src/Desktop` |
| Prompt/tool text only | the tool test project that owns it; no UI drive needed |

## TUI

1. Run the guarded suite first: `bash scripts/tui-test-guard.sh`. It fails when the test host dies mid-run (exit ≥128) or a late `Dispatcher.Post` throws — both otherwise look like flaky passes.
2. For a visual check, capture a real session:

```bash
script -q /tmp/myth-tui.txt dotnet run --project src/Host
```

3. Decode the capture (grid, unset-background cells, suspicious sequences):

```bash
python3 scripts/analyze_tui_capture.py /tmp/myth-tui.txt
```


## Desktop

1. `./scripts/test-desktop.sh` — wraps `dotnet test` and shuts down build servers.
2. Launch the app, perform the action, and look at the window. For startup behavior, restart the app rather than reloading a view.

## Rules

- Do not fake the surface: no injecting messages, mutating app state, or editing the page to make a step look done.
- When the runtime cannot be driven (headless environment, no display), say exactly that and what you tried; do not upgrade a code reading into a runtime claim.
- Keep commands here reproducible: if a new startup/verification recipe is needed, add it to `scripts/` and reference it, do not retype it per session.
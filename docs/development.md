# Build and verification

The companion targets Windows x64. Use 64-bit PowerShell, Go 1.22 or later and the .NET Framework C# compiler that ships with Windows 10. Python 3.11+ is required for tests and optional chat commands. FFmpeg is only used to regenerate the demo.

Run the following commands from a clean checkout.

```powershell
.\build.ps1
.\build.ps1 -Test
.\build.ps1 -Demo
```

The first command builds the two programs, the downloadable `dist\Codex-Context-Toggle-Setup.exe` and its SHA-256 file. The other commands rebuild before testing or rendering. Share only the installer and its matching checksum. **Never upload the entire dist folder.** Test directories contain local runtime paths and synthetic sessions.

The installer uses the registered x64 Store package to identify the official runtime. It compares that executable with copies under `%LOCALAPPDATA%\OpenAI\Codex\bin`. After an app update the adapter looks for a matching cached binary when its desktop parent comes from a different package directory.

## What the tests exercise

Run the tests from a normal Windows account that has opened the Store version of Codex at least once. The test installer uses a unique directory under `dist` and a process-only copy of the launcher setting. It checks conflicting overrides, extracted binaries, CLI startup, uninstall and changes made by another program.

The native menu test exercises Windows popup dismissal at 100%, 125%, 150% and 200% scaling, including repeat clicks, replayed presses, outside clicks and Escape. Go tests cover ordering, queue handoffs, stalled checks, interrupted turns, restoration and forwarding during reload.

The integration test runs the official CLI against a loopback-only mock Responses provider in a separate Codex home. It supplies synthetic messages and model limits. It clicks the form handler, checks that three idle switches produce no model calls, and measures the effective window on later turns. It also checks two native queued submissions, a send immediately after a click, busy turns, two-chat isolation, the shrink guard, retained history, the active permission profile and the optional plugin. The suite runs against both the release layout and the pre-release layout under `$CODEX_HOME/context-switch/bin`. The latter retains the original state directory. These tests do not cover every desktop update, focus transition or live model billing.

## Switching protocol

1. The desktop client starts the adapter. Direct CLI commands pass through. For a standard-input/output app server, the adapter starts the official CLI, forwards messages and observes thread life cycle and usage events.
2. The widget submits a local request bound to the chat ID, loaded instance and model. The adapter ignores requests from an older instance. It waits for idle and checks the most recent token count against both the projected effective window and compaction threshold, reserving 16,000 tokens.
3. Codex can start a queued submission immediately after a turn completes. The adapter gives this handoff priority, checks the native queue with a one-item limit, then verifies that the thread is idle. If work starts during these checks the switch stays pending. A nonempty queue can return one submission in memory. The adapter never writes its contents to disk or calls queue mutations on its own.
4. The adapter unsubscribes and resumes the same ID with per-thread overrides. It restores settings and compares the model, provider, sandbox, approval settings and other fields. During this private reload it suppresses transient unload events for that thread. Same-thread input is forwarded once in arrival order. The queue and idle checks share a 900 ms deadline. Reload operations share four seconds, with up to 1.5 seconds for an emergency reattachment. The adapter does not force compaction or send a follow-up prompt.
5. The next normal token-usage event supplies confirmation. Another connected client may prevent the original thread from unloading. In that case, or if the runtime ignores the requested size, the widget may report a mismatch. If settings cannot be confirmed, stop work in the affected chat and reopen Codex to check its permissions.

## Optional chat plugin

The graphical toggle works without this plugin. Install the Windows companion first. To add chat commands to Codex, use a CLI with plugin support and Python 3.11+ on PATH.

```powershell
codex plugin marketplace add https://github.com/bbckfy/Codex-Context-Toggle.git
codex plugin add context-switch@codex-context-toggle
```

After reopening Codex, select **上下文管理** and request status, enable or disable. The plugin needs permission to write a request under the current user's Codex home. Only an explicit request to change global defaults invokes `global-on` or `global-off`. The global-on command requests 1,000,000 tokens with a 900,000 compaction threshold. Global-off removes those two overrides. Such edits preserve a full configuration backup in `$CODEX_HOME/context-switch-backups`. Keep it private.

Remove the optional component separately if desired.

```powershell
codex plugin remove context-switch@codex-context-toggle
codex plugin marketplace remove codex-context-toggle
```

When reporting a bug, include Windows build, Codex version, widget state and a short reproduction. Use invented chat titles and redact account information. Never paste full configuration files, environment dumps or raw conversation logs.

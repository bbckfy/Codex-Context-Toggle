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

The integration test runs the installed CLI against a loopback-only mock Responses provider in a separate Codex home. It supplies synthetic messages and model limits. It clicks the real form handler, checks that three idle switches produce no model calls, and measures the effective window on later turns. It also checks busy turns, two-chat isolation, the shrink guard, retained history, the active permission profile and the optional plugin. These tests do not cover every desktop update, UI focus transitions or live model billing.

## Switching protocol

1. The desktop client starts the adapter. Direct CLI commands pass through. For a standard-input/output app server, the adapter starts the official CLI, forwards messages and observes thread life cycle and usage events.
2. The widget submits a local request bound to the chat ID, loaded instance and model. The adapter ignores requests from an older instance. It waits for idle and checks the most recent token count against both the projected effective window and compaction threshold, reserving 16,000 tokens.
3. At the turn boundary the adapter checks the thread, unsubscribes and resumes the same ID with per-thread overrides. It attempts to restore settings and compares the model, provider, sandbox, approval settings and other fields. It does not force compaction or send a follow-up prompt.
4. The next normal token-usage event supplies confirmation. Another connected client may prevent the original thread from unloading. In that case, or if the runtime ignores the requested size, the widget may report a mismatch. If settings cannot be confirmed, stop work in the affected chat and reopen Codex to check its permissions.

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

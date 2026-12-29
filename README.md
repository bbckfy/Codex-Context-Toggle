# Codex Context Toggle

[简体中文](README.zh-CN.md) · [Download for Windows x64](https://github.com/bbckfy/Codex-Context-Toggle/releases/latest/download/Codex-Context-Toggle-Setup.exe) · [Releases and checksums](https://github.com/bbckfy/Codex-Context-Toggle/releases/latest)

Switch a single Codex Desktop chat between its model's default and extended context windows. Click the floating switch, keep the same conversation, and check the measured window on your next normal reply. The click itself sends no prompt.

![The actual Windows control goes from 258.4K to Pending, then to 828.4K after the next reply.](docs/toggle.gif)

*Illustration rendered with the widget and synthetic data. Your model sets the limits.*

## Quick start

1. Open the x64 Microsoft Store version of Codex Desktop once, then quit it completely.
2. Download **Codex-Context-Toggle-Setup.exe** from [Releases](https://github.com/bbckfy/Codex-Context-Toggle/releases/latest). Review the [installation details](#what-setup-changes), then run Setup and confirm. The build is unsigned. You can compare its SHA-256 with `SHA256SUMS.txt` or [build from source](docs/development.md).
3. Open Codex and bring a local chat to the foreground. The switch appears near the upper right. If it says **No data**, wait for a normal reply to establish usage.
4. **Check the title under the switch.** It follows the most recently used loaded chat, which can differ from the tab you are looking at. Click the title to pin a chat. Then click the switch.

Click the arrow again, click outside the menu or press Esc to dismiss it. Drag the six dots to move the widget. Right-click to change language, reset its position or hide it. Click the green tray icon to bring it back. The widget doesn't require Python or a separate account.

## What a click does

| State | What happens |
| --- | --- |
| Applying | The adapter checks that the thread is idle and reloads it with the new budget. |
| ON next / OFF next | A reply or a queued message takes priority. Click again to cancel the change while it waits. |
| Pending | The application service accepted a reload. The next normal turn supplies the measured window. |
| Number | The widget shows the most recent effective window reported by Codex. |
| Too full | Recent usage plus 16,000 tokens would reach the smaller budget or compaction threshold. The change is skipped. |
| Mismatch | The measured value differs from the requested value. Hover for details. |
| Restart | An older adapter is still running. Fully quit Codex, including its tray process, and reopen it. |
| Delayed / Retry | The adapter has yet to acknowledge the request or could not confirm that the thread was idle. Hover for details. |

**Messages take priority.** Submissions already in the Codex queue may run with the previous budget. The switch waits until the queue drains and the thread is idle. To use the requested budget on your next message, wait for **Pending** before sending it. A click never sends, retries or deletes a chat message. An interrupted or failed turn cancels a waiting change.

The adapter uses the local model catalog. Extended mode requests up to the smaller of the model maximum and one million tokens. Default mode requests the model's nominal default. Both set a thread-local compaction threshold at 90% of the requested window. Codex determines actual compaction and capacity.

For example, a model reporting 272,000 default, 872,000 maximum and 95% usable gives **258,400** and **828,400** usable tokens. The switch cannot unlock capacity beyond the model's limit. Restarting the app or unloading a chat may reset its budget.

## What Setup changes

This is an **experimental, independent Windows companion**. It relies on a launcher override and application-service behavior that can change with Codex updates.

- Setup detects the registered Store package and checks the SHA-256 of a locally cached Codex runtime against the packaged executable. It ships no OpenAI binaries.
- It installs in `%LOCALAPPDATA%\Programs\CodexContextToggle` and sets the current user's `CODEX_CLI_PATH` to the adapter. Setup refuses conflicting overrides. The adapter forwards desktop communication to the official local CLI and starts the widget.
- **The adapter can see desktop messages in memory.** It does not log their bodies, open a network listener or send analytics. Codex continues to use its normal network connections.
- State under `$CODEX_HOME/context-toggle` includes thread IDs, model names, usage counts, requests and widget preferences. Pre-release installations under `$CODEX_HOME/context-switch/bin` retain their original `context-switch` state folder. The widget reads titles from the local session index. By default `CODEX_HOME` is `%USERPROFILE%\.codex`.
- The switch leaves global context settings alone. An [optional chat plugin](docs/development.md#optional-chat-plugin) also supports explicitly requested global edits. Its backups may contain private settings. Keep them local.

## Removal and troubleshooting

Fully quit Codex and wait for the tray icon to exit. Run the **same Setup program again** and confirm removal. It clears the launcher override only if the current value still points to this installation. It leaves preferences, chat history and any separately installed plugin in place. To upgrade, remove the previous version and run the new Setup.

If Codex fails to start after an update, uninstall the companion first. Launch the official app on its own once to refresh its cached runtime. Retry setup only with a compatible build. If Setup is unavailable, use Windows **Environment Variables** to remove the user variable `CODEX_CLI_PATH` only if it points to this tool's `ContextSwitch.exe`.

**Tested** on Windows 10 x64 with desktop package 26.1218.14179.0 and CLI 0.180.0-alpha.5.1. Release tests use an isolated installation, the local official runtime and a loopback provider with synthetic turns. Other builds, Windows 11 and multi-client sessions remain unverified. The widget targets local desktop chats. It does not control remote, temporary or child sessions reliably.

## Development and credits

[Build, test, and inspect the protocol](docs/development.md) · [Report a bug](https://github.com/bbckfy/Codex-Context-Toggle/issues)

This work draws on the idle reload approach in [Fandy-ust's Context Manager](https://github.com/Fandy-ust/codex-context-control). See [NOTICE](NOTICE) and [third-party licenses](third_party). Distributed under the [MIT License](LICENSE). This community project is unaffiliated with OpenAI.

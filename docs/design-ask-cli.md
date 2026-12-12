# `hotline ask`

Item L (1.1). The Windows console host and MSIX alias run one turn through an API or local connection without
opening the GUI or saving Hotline history. Installed-alias hand checks are pending.

**Contents** [Delivery](#delivery) · [Command](#command) · [Host wiring](#host-wiring) · [Release checks](#release-checks)

## Delivery

| Choice | Decision and evidence |
|---|---|
| Separate console executable | Ship `Hotline.Cli.exe` in the same MSIX for x64 and ARM64. Add `uap5:Extension` for `windows.appExecutionAlias` under the existing `App` application, with `Executable="Hotline.Cli.exe"`, `EntryPoint="Windows.FullTrustApplication"`, and a `uap5:AppExecutionAlias` using `desktop4:Subsystem="console"` and alias `hotline.exe`. Preserve the caller's working directory, standard handles and exit status. [Manifest](../src/Hotline.App/Package.appxmanifest#L25), [extension schema](https://learn.microsoft.com/en-us/uwp/schemas/appxpackage/uapmanifestschema/element-uap5-extension), [alias schema](https://learn.microsoft.com/en-us/uwp/schemas/appxpackage/uapmanifestschema/element-uap5-appexecutionalias) |
| Console mode in `Hotline.exe` | Reuses the binary but couples shell behavior to a `WinExe`. It would need to detect command mode before `FindOrRegisterForKey("hotline-main")` and `Application.Start`, and handle console attachment and shell waiting. Redirected activation exits with 0 and hands control to the GUI. The separate executable has its own console entry point and creates no window, tray icon or panel. [Project](../src/Hotline.App/Hotline.App.csproj#L3), [entry point](../src/Hotline.App/Program.cs#L15) |
| Run locally in the console process | Use Core backends and read a settings snapshot per invocation. A named pipe to the GUI would add peer authentication, stream and cancellation framing, and a dependency on the running app. `hotline://` and `hotline-action://` keep their existing routes through `ActivationRouter` and `ActivationPlanner`. [GUI router](../src/Hotline.App/ActivationRouter.cs#L18), [Core planner](../src/Hotline.Core/Activation/ActivationPlanner.cs#L32) |

The application declares `desktop4:SupportsMultipleInstances="true"` for the console alias. The GUI still redirects
its activations through the `hotline-main` instance key. [GUI entry point](../src/Hotline.App/Program.cs#L16)

## Command

`hotline ask [--connection <name>] [--model <id>] [--file <path>]... [--json] [--no-stream] [--] <prompt...>`

| Input or output | Contract |
|---|---|
| Prompt | Options precede the first prompt word. `--` permits a leading dash. Join prompt arguments with spaces. A nonblank prompt is required, including with a pipe. `hotline --help` and `hotline ask --help` print the parser's usage and exit 0. |
| Connection and model | Use `chat.defaultConnection`, which the panel writes when its connection changes. A missing or stale default requires an explicit choice. `--connection` matches a unique display name, case-insensitively. `--model` overrides only this turn. [Provider selection](../src/Hotline.App/Chat/ProviderBar.cs#L196), [Core selection](../src/Hotline.Core/Backends/ConnectionSelection.cs#L8) |
| Attachments | Read local UTF-8 `--file` inputs in order, then nonempty redirected stdin as `stdin.txt`. Use `AttachmentFactory`, `AttachmentTray` and `DraftPolicy` for validation. The existing limits are ten attachments and 200 KiB per text attachment. Oversized files fail. Cut stdin at a UTF-8 character boundary and warn on stderr. Image normalization stays in the App. [Limits](../src/Hotline.Core/Chat/Attachments.cs#L6), [image intake](../src/Hotline.App/Chat/AttachmentPanel.cs#L206) |
| Stdout | Flush answer deltas in order. Omit terminal control characters except LF and tab. `--no-stream` buffers stdout through completion. `--json` implies buffering and emits one object plus a newline, e.g. `{"connection":"Local model","model":"model-id","answer":"text"}`. `model` is null if the connection leaves it to the backend. |
| Stderr | Write statuses, truncation warnings, usage errors and backend errors here. An error or cancellation can leave partial streamed stdout. A backend reset after streaming starts fails with a `--no-stream` hint. Buffered modes discard superseded text and publish only on success. |
| Exit status | `0` success or help. `1` backend, attachment, configuration or I/O error. `2` invalid arguments or unknown/ambiguous connection name when profiles exist. `3` Ctrl+C. `4` no configured profiles, or no valid default when no name was supplied. |
| History and tools | No Hotline history and no `--save` in 1.1. Support API and local backends. Reject Claude Code, Codex and agy before launch. Force chat-only and disable `approveAllTools` regardless of the profile. Supply no MCP host or approval UI. A turn that requires tool approval cannot proceed with the tool. [Backend catalog](../src/Hotline.Core/Backends/BackendCatalog.cs#L33), [tool gating](../src/Hotline.Core/Backends/Api/ToolLoop.cs#L15) |

## Host wiring

1. Parse with `AskArguments.Parse` and handle help or usage before loading settings. Pass redirected UTF-8 stdin as a cancellable `TextReader`, and UTF-8 stdout and stderr as writers. Route `Console.CancelKeyPress` to the runner's token and return its exit code. Verify cancellation during a stalled pipe read as well as during a turn.
2. Call `SettingsStore.Load` under `HotlinePaths.DataDirectory` and pass `settings.Chat`. Use read-only prompt and memory reads as in `ChatServices`. Skip GUI startup, legacy migration, starter files, settings writes and history. [Read path](../src/Hotline.Core/Settings/SettingsStore.cs#L59), [GUI startup](../src/Hotline.App/App.Configuration.cs#L29), [backend composition](../src/Hotline.App/ChatServices.cs#L39)
3. Compose `BackendFactory.Create` with the shared API HTTP client and `PasswordVaultSecretStore` adapter. Read the existing `Hotline` resource and connection key under the same Windows user and full-trust package. Keep keys in Credential Locker. Require HTTPS or loopback HTTP, including for keyless endpoints, and disable HTTP redirects. Write answer text only. Never open or execute model output. [Vault adapter](../src/Hotline.Windows/PasswordVaultSecretStore.cs#L8), [Credential Locker access](https://learn.microsoft.com/en-us/uwp/api/windows.security.credentials.passwordvault), [HTTP client](../src/Hotline.Core/Backends/BackendCatalog.cs#L26)

## Release checks

- Test the installed alias in Git Bash, PowerShell and `cmd`, with the GUI closed and open. Verify a relative file, UTF-8 pipes, Ctrl+C, the exit status, same-user Locker lookup and no settings or history writes.
- CLI-specific diagnostics are in English. CLI and Guide localization are deferred.
- Owner decisions for later slices: add `--save` or image files, and whether any vendor CLI should be supported in chat-only mode.

## Glossary

- **MSIX** Windows app package.
- **MCP** Model Context Protocol, used by Hotline's tool host.

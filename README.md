# Hotline

[![Get it from the Microsoft Store](https://img.shields.io/badge/Microsoft_Store-Get_Hotline_AI-0078d4)](https://apps.microsoft.com/detail/9PMW5CR6G3BC)
[![Latest release](https://img.shields.io/github/v/release/PMARC14/Hotline?label=GitHub%20release)](https://github.com/PMARC14/Hotline/releases/latest)
[![Sponsor on GitHub](https://img.shields.io/badge/Sponsor-GitHub-ea4aaa?logo=githubsponsors&logoColor=white)](https://github.com/sponsors/PMARC14)
[![Support on Ko-fi](https://img.shields.io/badge/Support-Ko--fi-ff5e5b?logo=kofi&logoColor=white)](https://ko-fi.com/pmarc14)

**You are stuck with the key—might as well use it. Hotline turns the Windows Copilot key into a fast, native AI chat panel that talks to the AI *you* choose.**

Hotline works with the AI tools you already have (Claude Code, OpenAI Codex CLI, or Antigravity CLI and their sign-ins), any API key you bring, or a local model server, and keeps every setting in plain files.

<p align="center">
  <img src="docs/images/panel.png" width="500" alt="The Hotline panel answering a question with a formula, code, and a table">
</p>

<p align="center">
  <a href="https://apps.microsoft.com/detail/9PMW5CR6G3BC"><img src="https://get.microsoft.com/images/en-us%20dark.svg" width="200" alt="Get Hotline AI from the Microsoft Store"></a>
</p>

<p align="center">Free. See <a href="#install">Install</a> for other ways.</p>

> Windows 11 22H2 or later (x64 or ARM64). Apache-2.0.

## Contents

[Features](#features) · [Install](#install) · [Copilot key setup](#copilot-key-setup) · [Quick start](#quick-start) · [From a terminal](#from-a-terminal) · [What leaves your PC](#what-leaves-your-pc) · [Translations](#translations) · [Development](#development) · [Support and license](#support-and-license) · [Glossary](#glossary)

More docs: [Configuration](docs/configuration.md) · [Privacy](PRIVACY.md) · [Testing](docs/TESTING.md) · [Releasing](docs/RELEASING.md) · [Development handoff](docs/HANDOFF.md)

## Features

- **The Copilot key:** a short press opens and closes the panel, a long press starts a new chat or voice input (both configurable), plus an optional extra hotkey.
- **Your choice of AI:** Claude Code, OpenAI Codex CLI, and Antigravity CLI (`agy`) with their sign-ins; Anthropic, Gemini, and OpenAI-compatible APIs; and local OpenAI-style servers (llama.cpp, LM Studio, vLLM). Switch effort, model, and connection from the bar.
- **Local models:** LM Studio and llama.cpp presets in **Settings › AI connections**; Hotline finds servers on this PC (loopback only) and reads their context size.
- **Usage limits:** an optional bar item shows the 5-hour and weekly limits of Claude Code, Codex, and agy, or an API key's rate limits, without spending a model turn.
- **Plugins:** optional local programs that add meters or text, each off until you turn it on. Two samples install from **Settings › Plugins**; see [samples/plugins](samples/plugins/README.md).
- **Native and light:** WinUI 3 with acrylic or mica, no embedded web view.
- **17 languages:** follows Windows or **Settings › General** ([Translations](#translations)).
- **Rich answers:** Markdown, tables, code with Copy, math, inline SVG, and single-drag selection.
- **Screens and files:** capture a window, the screen, or a region; paste or drop images, text, Word, Excel, PowerPoint, and PDF files; offline OCR reads image text for models without vision.
- **Selected text:** attached automatically through UI Automation, without touching your clipboard. Click to Do and other apps can send text or images too.
- **Quick actions and memory:** `/` commands (`/bullets`, `/explain`, `/fix`, `/formal`, `/reply`, `/shorter`, `/summarize`, `/translate`, or your own `actions\*.md`) and `/remember`.
- **Voice:** set the long press to **Voice input**, hold the key, and talk.
- **Edit and regenerate:** change and resend a message, or ask for a new answer; an optional meter shows how full the model's context is.
- **History and Continue in:** searchable Recent chats (`🕘`, `Ctrl+↑`, `/resume`); CLI chats resume in their own history; **Continue in** opens a chat in a terminal, Open WebUI, llama.cpp, LM Studio, or any URL or app.
- **Tools and notifications:** MCP servers (`mcp.json`) and Windows agent connectors for API connections, each tool asking first; Windows notifications when background answers finish.
- **Your panel, your way:** Alt-drag to move and resize, pin, grow up or down, editable button rows and [panel shortcuts](docs/configuration.md#panel-shortcuts), light, dark, and high-contrast themes, open and close sounds, and Backup export and import (never API keys).
- **Accessible:** works with the keyboard alone and with screen readers, which read each finished answer aloud.

| Quick actions with `/` | Questions about selected text |
|---|---|
| <img src="docs/images/quick-actions.png" width="400" alt="The list of quick actions that opens when you type a slash"> | <img src="docs/images/selected-text.png" width="400" alt="The Hotline panel summarizing text selected in another app in three bullets"> |

<p align="center">
  <img src="docs/images/settings.png" width="640" alt="The AI connections page in Hotline settings, listing Claude Code, Codex, Gemini, the Claude API, and LM Studio">
</p>

## Install

**From the Microsoft Store (recommended):**

<a href="https://apps.microsoft.com/detail/9PMW5CR6G3BC"><img src="https://get.microsoft.com/images/en-us%20dark.svg" width="200" alt="Get Hotline AI from the Microsoft Store"></a>

Or run `winget install 9PMW5CR6G3BC`. Store builds are signed by Microsoft and update automatically; a new version can reach GitHub first.

**From GitHub Releases:** download the `.msixbundle` from [Releases](https://github.com/PMARC14/Hotline/releases) and open it, or download `Hotline.appinstaller` for automatic updates. GitHub releases are self-signed, so Windows refuses them until you trust `Hotline.cer` once in an administrator PowerShell:

```powershell
Import-Certificate -FilePath .\Hotline.cer -CertStoreLocation Cert:\LocalMachine\TrustedPeople
```

**From source:** install the [.NET SDK 10.0.401 or later](https://dotnet.microsoft.com/download), then:

```bash
git clone https://github.com/PMARC14/Hotline
cd Hotline
scripts/dev-cert.sh   # once: creates and trusts a self-signed dev certificate (UAC)
scripts/install.sh    # builds, signs, installs, and starts Hotline in the tray
```

On first open, Hotline asks which AI to use (installed CLIs, local servers it finds, or an API key); nothing runs or is sent until you choose.

## Copilot key setup

Windows lets only signed MSIX packages claim the Copilot key. Start Hotline once after installing, then:

1. Open the Windows setting from **Settings › General › Open Copilot key settings** in Hotline (or the first-run card), or open **Settings › Bluetooth & devices › Keyboard** in Windows (on older builds, **Settings › Personalization › Text input › Customize Copilot key on keyboard**).
2. Select **Custom** › **Hotline**. Windows' **Right Ctrl**, **Context menu**, and **Search** choices don't reach Hotline.

If the key doesn't open Hotline:

- Check that Hotline is still selected in Windows Settings. Organizations can lock the key with the `SetCopilotHardwareKey` policy.
- Without a Copilot key, or on an unpackaged build, set an extra hotkey (`activation.fallbackHotkey`, for example `Ctrl+Alt+H`) in **Settings › General**, or use the tray icon.

## Quick start

| Connection | Requirements |
|---|---|
| Claude Code | [Claude Code](https://claude.com/claude-code) installed and signed in (run `claude` once) |
| OpenAI Codex | [Codex CLI](https://github.com/openai/codex) installed and signed in (`npm install -g @openai/codex`, `codex login`) |
| Antigravity (`agy`) | [Antigravity CLI](https://antigravity.google/cli) installed and signed in (run `agy` once) |
| Anthropic, Gemini, OpenAI-compatible | An API key in **Settings › AI connections › Add connection** |
| Local | An OpenAI-style server running, for example `llama-server` on `http://127.0.0.1:8080` |

- **Message box:** `Enter` sends, `Shift+Enter` adds a line, `Ctrl+↑` in an empty box reopens the last chat, `Esc` stops a streaming answer or hides the panel, and `Ctrl+N` starts a new chat.
- **Quick actions and attachments:** type `/` for actions; use `+` or `Ctrl+V` for files and captures; select `📌` to keep the panel open while you drag files in.
- **Attachments:** text, images, Office files, and PDFs, up to 10 per message. A PDF goes to the model whole where the connection reads PDFs, and as page images or OCR text where it doesn't. Limits and per-connection details: [configuration.md › Attachments](docs/configuration.md#attachments).

Every file, setting, `agy` permission, and MCP option is in [docs/configuration.md](docs/configuration.md).

## From a terminal

With the MSIX installed, run `hotline ask "Explain this error"` in Git Bash, PowerShell, or cmd. It uses your default API or local connection (`--connection "Name"` picks another), attaches text or PDF files with `--file`, attaches piped input, and prints `--json` on request. It works with the panel open or closed and saves no history. Run `hotline ask --help` for all options; [configuration.md › hotline ask](docs/configuration.md#hotline-ask) has the details and exit codes.

## What leaves your PC

Hotline has no server and collects no analytics. When you send, your message goes only to **the AI connection you chose**, with its attachments, selected text, system prompt, `memory.md`, earlier turns, and tool results. Config, history, and memory stay in `%USERPROFILE%\.hotline`; API keys stay in Windows Credential Locker and travel over HTTPS (HTTP only to localhost). OCR runs on your PC; voice uses Windows' online speech recognition. Plugins you turn on may reach the network. Full details: [PRIVACY.md](PRIVACY.md).

## Translations

English is the source; the other 16 languages are machine-drafted, and right-to-left languages aren't shipped yet. Fixes by pull request are welcome.

- **Where strings live:** `src/Hotline.Core/Text/Localization/Strings.resx` (English) and `Strings.<tag>.resx`; `src/Hotline.App/Strings/<tag>/Resources.resw` (`AppDescription` and the Store package language); and `store/listings/<tag>.md`.
- **Keep intact:** every `{0}`, `{1}`, and `{1:g}` placeholder, `\n` line breaks, product, file, and key names (`Hotline`, `agy`, `/remember`, `mcp.json`, `settings.json`, `Ctrl+Alt+H`), and Windows' own settings wording.
- **Test:** `dotnet test --project tests/Hotline.Core.Tests/Hotline.Core.Tests.csproj` checks that every language has every key, matching placeholders, and valid format strings.
- **To add a language:**
  1. Copy `Strings.resx` to `Strings.<tag>.resx` and translate every `<value>`.
  2. Add `src/Hotline.App/Strings/<tag>/Resources.resw` with `AppDescription`.
  3. Add the tag to `Languages.Supported` (`src/Hotline.Core/Text/Localization/Languages.cs`) and to `general.language` in [configuration.md](docs/configuration.md); optionally add `store/listings/<tag>.md`.
  4. Check the layout with `scripts/pseudo-loc.sh` (sets `"general": { "language": "qps-ploc" }`; undo with `--remove`).

## Development

- **Code:** `src/Hotline.Core` (UI-free logic, unit-tested), `src/Hotline.App` (WinUI 3), and `src/Hotline.Cli` (`hotline ask`).
- **CI and releases:** pull requests and pushes to `main` build and test; code merges to `main` publish a prerelease ([RELEASING.md](docs/RELEASING.md)).

## Support and license

Free and open source, with no ads or tracking. Support development through [GitHub Sponsors](https://github.com/sponsors/PMARC14) or [Ko-fi](https://ko-fi.com/pmarc14) (also in **Settings › About**).

Apache-2.0. See [LICENSE](LICENSE) and [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

## Glossary

- **Connection:** one configured AI: a CLI (Claude Code, Codex, agy), an API key, or a local server.
- **CLI:** a command-line AI tool Hotline drives with its own sign-in.
- **MCP:** Model Context Protocol, the standard for tool servers that models can call.
- **MSIX:** the Windows app package format; Windows needs it to give an app the Copilot key.
- **OCR:** reading text out of an image, done on your PC.

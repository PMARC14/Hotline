# Microsoft Store listing: Hotline AI

Copy each field into Partner Center › your app › the submission › **Store listings** › English. The other languages'
text is in `store/listings/<language>.md` (model-drafted; paste each into that language's listing, see step 4 below). Limits are Partner
Center's. Images: `scripts/make-store-art.sh` (poster, box art, logos) and `scripts/make-store-media.sh` (screenshots
and trailer, captured from the installed app); output in `artifacts/store/`. Per-language images:
`scripts/make-store-panels.sh` (captures each language's panels; turns on diagnostics.testLinks temporarily) and then
`scripts/make-store-localized.sh` (headless, no screen): `artifacts/store/<lang>/screenshot-1..4.png`, `poster-1440x2160.png` and
`boxart-2160x2160.png` for English and the 16 languages, with each language's captions, tagline and a panel in that language
(the demo conversation is interface text). The logos have no text and are shared. For the English panel alone,
`scripts/make-store-media.sh --no-video` is enough.

The English **Short description** and **Description** match Partner Center, with translations in `store/listings/<language>.md`.

---

## Submission guide: a listing update in Partner Center, entered from scratch (Store version 0.7.N.0)

Do these in order. "Paste" means copy the text from the section of this file with the same name. Easier: run
`python scripts/make-store-text.py` and open `artifacts/store/listing.html`: pick the language, and every Partner Center box
is its own text box in Partner Center's order (each product feature, caption and search term separately, without numbers;
wrapped lines rejoined). Click a box (Ctrl+A stays inside it) or press its Copy button. Nothing here is submitted until
you press **Submit to the Store** at the end. The Store version is the Hotline version with `.0` added (0.7.18 becomes 0.7.18.0);
below, 0.7.N.0 stands for the bundle you built, and it must be higher than the last version in Partner Center (it shows it on the
Packages page). The text fields are filled anew from the sections below. The 0.7 update is the first with a trailer and super hero
art, and its screenshots are new: upload all of them from `artifacts/store/` as the rows below say.

### 1. Start the update

1. Partner Center › Apps and games › **Hotline AI** › **Start update**.
2. **Pricing and availability**: no change (free).
3. **Properties**: check against *Properties (suggested)* below. Change the category, the system requirements or the Generative AI
   notes only if they differ.
4. **Age ratings**: no change unless the questionnaire asks something new.

### 2. Packages

1. Get the bundle: GitHub › Actions › **Store** › **Run workflow** with the version in three parts (the newest prerelease tag without `v`, for
   example `0.7.18`, no `.0`) and *Submit* off, then download the artifact `hotline-store-0.7.18.0` (it holds `HotlineAI_0.7.18.0_Store.msixbundle`, one file for
   x64 and ARM64). See [RELEASING.md](../docs/RELEASING.md).
2. **Packages** page: remove the old package, drag in the new `.msixbundle`, wait for validation (a few minutes). The version must
   read 0.7.N.0 (Store versions end in `.0`).
3. **Notes for certification** (the free-text box under **Submission options**, near the end): paste the Generative AI text from
   *Properties* below, plus: "Needs the user's own Claude/Codex/Gemini sign-in or API key to chat. To test without an account, add a connection of
   type 'Local model' or use any OpenAI-compatible API key."

### 3. Store listing: English (United States)

| Field in Partner Center | What to do |
|---|---|
| Product name | **Product name** (Hotline AI). |
| Description | **Description**. |
| What's new in this version | **What's new in this version**. |
| Product features | The 20 **Product features**, one per box, without the "1." to "20." numbers. |
| Short description (under *Supplemental fields*) | **Short description**. |
| Short title | **Short title**. |
| Screenshots (Desktop) | Replace them with `artifacts/store/en/screenshot-1..4.png` in that order; set each caption from **Screenshot captions**. |
| Trailer | Upload `artifacts/store/video/trailer.mp4` with the thumbnail `trailer-thumbnail.png`; title and details under **Trailer**. |
| Store logos and images | Poster (2:3) `artifacts/store/en/poster-1440x2160.png`, box art (1:1) `boxart-2160x2160.png`, and **16:9 Super hero art** `hero-3840x2160.png` (the logo alone; without it the trailer isn't shown at the top of the listing). New ones: `scripts/make-store-art.sh`. |
| Keywords | **Search terms**: one comma-separated term per box (7 terms, at most 40 characters each, 21 words in all). |
| Copyright and trademark info | **Copyright and trademark info**. |
| Additional license terms | **Additional license terms** (Apache 2.0; the Fluent Emoji artwork's MIT license is in the copyright line). |
| Developed by | **Developed by** (PMARC14). |
| Privacy policy, Website, Support | **Links**. |
| Voice title | Leave empty (Xbox only). |

### 4. The other languages (one listing per package language)

The Store listing languages are the ones the package declares: English (United States) plus the 16 below, which come from the
`src/Hotline.App/Strings/<tag>/` folders ([Translations](../README.md#translations)). There is no separate "additional languages"
section any more (that was for region-specific listings, and it was removed): every language in the package list gets its own
listing, and Partner Center asks for all of them before you can submit. Open each language from the **Store listings** page and
paste, from `store/listings/<file>`, the **Description**, **What's new**, **Product features**, **Screenshot captions**,
**Search terms** and **Short description** (each file has them, in the order Partner Center asks for them, as sections in the same order, with these English headings;
only the text under them is translated), set the product name to `Hotline AI`, and upload that language's pictures from `artifacts/store/<lang>/`
(`screenshot-1..4.png`, `poster-1440x2160.png`, `boxart-2160x2160.png`). Each language's listing also has
**Copyright and trademark info**, **Additional license terms** and **Developed by**: paste them from the end of that language's
file (the same English text in every language; a field left empty shows nothing in that language, it isn't filled from
English). Logos and the short title are entered once. If a language's page asks for its own trailer or Super hero art, use
the English files: the trailer has no speech or text besides the logo cards, and the hero art is the logo alone.

| Partner Center language | File |
|---|---|
| Chinese (Simplified) | `zh-Hans.md` |
| Chinese (Traditional) | `zh-Hant.md` |
| Dutch | `nl.md` |
| French | `fr.md` |
| German | `de.md` |
| Hindi | `hi.md` |
| Indonesian | `id.md` |
| Italian | `it.md` |
| Japanese | `ja.md` |
| Korean | `ko.md` |
| Polish | `pl.md` |
| Portuguese (Brazil) | `pt-BR.md` |
| Spanish | `es.md` |
| Turkish | `tr.md` |
| Ukrainian | `uk.md` |
| Vietnamese | `vi.md` |

Notes: a language left "Not started" blocks submission. To drop a language, remove it from the package (its `Strings/<tag>` folder and
`Languages.Supported`), not from the page. No regional variants are needed: the Store shows a user the listing of their language
whatever their region (after it is live, check the Spanish page from a Latin American setting). The translations are
model-drafted; a native speaker should skim them. Pictures per language (screenshots with translated captions and a translated
panel, poster and box art): `scripts/make-store-panels.sh` then `scripts/make-store-localized.sh`, output in
`artifacts/store/<lang>/`; upload them on that language's listing (the logos are shared).

### 5. Submit

1. Re-read the English page once (Description, What's new, 20 features, short description) and open one other language.
2. **Submit to the Store**. Certification usually takes a few days. The update goes live when it passes.
3. After it is live: open the Store page on this PC, install it, check that Settings > About shows the version (0.7.N), and check the Spanish
   page from another region.

---

## Short title

Hotline

## Product name

Hotline AI

## Description (up to 10,000 characters)

You're stuck with the Copilot key, so you might as well use it. Hotline AI turns it into a fast, native AI chat panel
that talks to the AI you choose.

Press the key and a panel opens on the monitor you're working on, ready to type. Ask a question, get a streamed answer,
press the key again and it's gone. No browser tab, no account with us.

USE THE AI YOU ALREADY HAVE
• Claude Code: uses your installed Claude Code and its sign-in, so your Claude plan works with no API key.
• OpenAI Codex CLI: uses your installed Codex and its sign-in, so your ChatGPT plan works with no API key.
• Antigravity CLI (agy): Gemini with your Google sign-in.
• Your own API key: Anthropic, Google Gemini, OpenAI and other OpenAI-compatible services such as OpenRouter.
• Local models: any OpenAI-style server on your PC (for example llama.cpp or LM Studio), so nothing leaves your
  computer.
Pick the model, the provider and how hard it should think straight from the panel's bar.

BRING CONTEXT WITH YOU
• Text you had selected in another app is attached automatically when you press the key, and you can remove it before
  sending.
• Capture the window you were in, the whole screen or a region you drag out; paste or drop images and files.
• Models that can't see images get the text in your screenshot instead, read on your PC with Windows' own OCR.

MADE FOR QUICK JOBS
• Quick actions: type / for translate, summarize, fix or explain, or write your own as simple text files.
• Memory: "/remember I prefer metric units" and every chat knows it, whichever AI you use.
• Voice: hold the key and talk; let go to stop.
• Recent chats are one click away, in a searchable list (Ctrl+H); pin the ones you keep and export any as Markdown.
• Edit and resend a message or regenerate an answer; a meter shows how full the model's context is.
• Click to Do and Windows actions: send text or an image to Hotline AI from other apps.
• Continue in: take the chat to a terminal, Open WebUI, the llama.cpp web UI, LM Studio or your own target when you
  need more room.
• Shortcuts for the bar's buttons while the panel has focus: new chat, recent chats, Settings, pin, captures and the
  pickers. Your own buttons can have one too. They need Ctrl, Alt or Win, so typing is never touched.
• A Windows notification tells you when an answer finishes while you're elsewhere.

NATIVE, LIGHT AND YOURS
• Built with WinUI 3: fast to open, follows your light or dark theme, no embedded browser. Native on x64 and ARM64.
• Rich answers: headings, lists, tables, code with a Copy button, math and simple drawings.
• It opens on the monitor under your mouse. Hold Alt to move or resize it; pin it, and choose whether the chat grows up or
  down.
• Accessible: works with Narrator and other screen readers, which read each finished answer aloud, plus contrast themes and
  the keyboard alone.
• Everything is a plain file you can edit: settings, connections, prompts, the buttons in the bar.
• Arrange the bar your way: drag buttons between rows in Settings, add your own buttons with your own pictures, and
  keep less-used ones in a More menu.
• Settings > Backup moves your setup to another PC. API keys are never exported, and a file Hotline replaces is backed
  up first.
• Settings > Advanced makes a support bundle for a bug report, with names, paths and keys removed.
• Tools, carefully: API connections can use tools from your MCP servers; anything that changes something asks you
  first.

PRIVATE BY DESIGN
Hotline AI has no server and collects nothing: no account, no analytics, no ads. Your messages go only to the AI
service you choose, under that service's terms. API keys stay in Windows Credential Locker; history, settings and
memory stay on your PC. Free and open source.

No Copilot key? Set any shortcut you like, for example Ctrl+Alt+H.

Hotline AI is an independent app and isn't affiliated with or endorsed by Microsoft, Anthropic, Google or OpenAI. Using
Claude Code, Codex, the Antigravity CLI or an AI API requires your own account with that service.

## What's new in this version

<!-- 0.7 Store update (2026-12-09), about 1,120 of 1,500 characters. For 1.0: add a sentence for local-model presets (item I)
and retranslate the changed sentences. -->

Edit and resend a message, regenerate an answer, and search, pin and export chats as Markdown. A meter shows how full the model's context is. The first run helps you pick an AI you already have or add an API key. It opens on the monitor under your mouse; move, resize and pin it, across monitors with different scaling. Arrange the button rows in Settings, add your own buttons and a More menu, and give every bar command a shortcut. Continue a chat in a terminal, Open WebUI, llama.cpp or LM Studio. Settings > Backup exports and imports your setup, never API keys. Settings > Advanced makes a support bundle for bug reports, with names, paths and keys removed. Narrator and other screen readers now read notices and each finished answer (Ctrl+Shift+A reads it again). Safer: API keys go only over https or to this PC, "Always allow" for MCP tools can be revoked, server secrets can live in Credential Locker, and every file Hotline replaces is backed up first. This update moves settings and button rows to a new, lasting file format once; your connections are kept and the old files are saved in the backups folder.

## Product features (up to 20; 200 characters each)

1. Opens from the Copilot key (or any shortcut) on the monitor under your mouse, ready to type
2. Works with your Claude Code, ChatGPT (Codex CLI) or Gemini (Antigravity CLI) sign-in: no API key needed
3. Bring your own key: Anthropic, Google Gemini, OpenAI and OpenAI-compatible APIs
4. Local models: any OpenAI-style server on your PC, so the chat stays on your computer
5. Pick the model, provider and thinking effort from the panel
6. Selected text from the app you came from is attached automatically
7. Capture a window, the screen or a region; paste or drop images and files
8. Text in screenshots is read on your PC (OCR) for models that can't see images
9. Quick actions: /translate, /summarize, /fix, /explain and more, or your own text files
10. Memory that every chat sees, whichever AI you use
11. Push-to-talk voice input using Windows' online speech recognition
12. Send text or images from Click to Do and other apps; continue chats in a terminal, Open WebUI, llama.cpp or LM Studio
13. Rich answers: tables, code with Copy, math and drawings; edit, regenerate, search, pin and export chats
14. Native WinUI 3 on x64 and ARM64; light, dark and contrast themes, your accent colour; Narrator reads each answer
15. Drag and drop button rows in Settings; custom buttons with your own pictures, a More menu and separate picker widths
16. Optional MCP tools for API connections; changes ask first unless you've allowed them
17. No Hotline account, analytics or ads; API keys stay in Windows Credential Locker; free and open source
18. Editable settings, connections, prompts and toolbar.json; bad values warn and fall back, backups protect your edits
19. Settings > Backup exports and imports settings, bar, MCP, sounds, connections, quick actions and prompts; never API keys
20. In-panel shortcuts for the bar's buttons, your own included; move, pin and resize the panel, with pixel or percent widths and a wider chat option

## Screenshot captions (200 characters each; same text as on the images)

1. Press the Copilot key: ask anything, answers stream in.
2. Selected text comes along with your question.
3. Quick actions with /: translate, summarize, fix, explain.
4. Use the AI you already have, and set everything your way.

## Trailer

Title (255 characters at most; the same in every language):

Hotline AI: your AI on the Copilot key

- **Files:** `artifacts/store/video/trailer.mp4` with the thumbnail `artifacts/store/video/trailer-thumbnail.png` (PNG,
  1920x1080, the title card). Made by `scripts/make-store-media.sh`.
- **What it shows (38 s, no speech, no captions needed):** the title card; a question answered with a formula, code and a
  table; the `/` quick-actions menu; selected text summarized; Settings; the end card "Free and open source · Microsoft
  Store".
- **Encoding (Partner Center's MP4 rules):** H.264 High, 1920x1080, 30 fps, 2 B-frames, closed GOP of 15, fast start, no edit
  lists, and a silent AAC-LC stereo track (48 kHz, 384 kbps). A file without an audio track stalled during upload.
- **Shown at the top of the listing** only together with the 16:9 Super hero art (**Store logos and images** above).
- **Longer tour (for 1.0, not uploaded now):** `artifacts/store/video/tour.mp4` (86 s, English captions burned in, from
  `scripts/make-store-tour.sh`); title "Hotline AI tour: every feature in 90 seconds".

## Search terms (up to 7; 40 characters each, at most 21 words in all; 7 keywords of up to 3 words = 21 words. Adds Codex, assistant, LLM and shortcut to the earlier seven)

AI chat assistant, Copilot key shortcut, Claude Code integration, Codex Antigravity CLI, Anthropic OpenAI API key, OpenRouter compatible, Local LLM llama.cpp

## Short description (shown near the top; keep it under ~270 characters)

You're stuck with the Copilot key, so use it: a fast, native AI chat panel for the AI you already have (Claude, Codex, Gemini), your own API key or a local model. No account with us. Arrange the bar and take the chat to another app.

## Copyright and trademark info

© 2026 PMARC14. Hotline AI is licensed under the Apache License 2.0. Includes Microsoft Fluent Emoji artwork © Microsoft Corporation, used under the MIT License.

## Additional license terms

Apache License 2.0: https://github.com/PMARC14/Hotline/blob/main/LICENSE

## Developed by

PMARC14

## Links (Properties / Store listing)

- Privacy policy: https://github.com/PMARC14/Hotline/blob/main/PRIVACY.md
- Website: https://github.com/PMARC14/Hotline
- Support: https://github.com/PMARC14/Hotline/issues

## Properties (suggested)

- Category: Productivity (subcategory: none, or "Personal assistant" if offered)
- Personal information: Yes (sends what you type, attach or say to the AI service you choose; see the privacy
  policy). Payments/purchases: No in-app purchases; optional donation links in Settings > About.
- Generative AI: Yes. Notes for certification: "Hotline AI is a client for AI services the user configures with their
  own account or key; it hosts no model. Each answer has a ⋯ menu with 'Report this answer', which opens the
  provider's report page (Anthropic, Google or OpenAI). Content filtering is done by the chosen provider; local models run on
  the user's PC. Problems with Hotline itself: github.com/PMARC14/Hotline/issues. To test without an account, add a
  connection of type 'Local model' or use any OpenAI-compatible API key."
- System requirements: Windows 11 22H2 or later; x64 or ARM64. A Copilot key is optional (any shortcut works).
- Age rating: answer the questionnaire honestly; it has unrestricted AI-generated text through third-party services.

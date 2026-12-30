# Working on Hotline

Working rules for Hotline. Start with `docs/HANDOFF.md` (state, next work, new-PC setup, hard-won facts). Every durable note lives in tracked
docs; `docs/local/` (git-ignored) holds only scratch files (agent briefs, review diffs). Secrets never go in git:
HANDOFF › New PC lists them.

## Rules

- **Branches:** never commit to `main` directly. Branch from `origin/main`, push as you go, merge through a PR.
- **Commits:** author as the owner's GitHub noreply identity (`pmarc14`, as in `git log`); no co-author trailer or generated-by footer
  unless asked on that item. This overrides any tool's default attribution.
- **No @mentions:** never write `@PMARC14`, `@claude`, or any other @mention in commits, PR titles or bodies, comments,
  or release notes unless the owner asks on that item. `release.yml` removes them from the generated notes.
- **No release for docs:** a change to only docs, images in `docs/`, Store text, or `.github/` must not publish a prerelease. Keep
  `paths-ignore` in `release.yml` covering such files, and keep app changes out of docs PRs.
- **Tests:** TDD in `src/Hotline.Core`; run `dotnet test --project tests/Hotline.Core.Tests/Hotline.Core.Tests.csproj`, then
  `bash scripts/ci-local.sh --repeat 3` before a PR. No smoke tests on the owner's PC. Automated mouse or key input only
  through `tests/input/focus.ps1`, and only when the owner agrees to that run; other app changes get hand-check steps in
  `docs/TESTING.md`.
- **Testing on the owner's PC:** leave the panel and windows closed afterwards; never send keystrokes, use the clipboard or
  open visible windows without asking. Prefer `hotline://selftest` (off-screen).
- **Settings are files** under `%USERPROFILE%\.hotline`, applied live; never overwrite one without a backup set.
- **Security:** API keys only in Credential Locker and only over https or loopback; dangerous CLI flags only through
  `approveAllTools`; sanitize anything from a model before opening it outside Hotline.
- **Claude API work:** load the `claude-api` skill first; the Anthropic backend uses the official C# SDK.
- **Reviews:** big or risky changes get one adversarial review by another vendor's model (one pass per PR series; none for
  small changes). Verify every finding against the code and fix the real ones with a test.
- **Public repo:** no personal details (names, emails, machine paths, private folders) in tracked files; those go in
  `docs/local/`.

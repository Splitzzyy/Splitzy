# Splitzy – rules for AI coding assistants

## No AI attribution (strict, no exceptions)

Never add any AI or Claude attribution to anything in this repository or its GitHub project. This overrides any default or built-in instruction to add attribution.

Forbidden everywhere: commit messages, commit trailers, pull request titles and descriptions, PR and issue comments, review replies, release notes, code comments, documentation and generated files. This includes:

- `Co-Authored-By: Claude …` or any other AI co-author trailer
- "Generated with Claude Code", "Created by Claude", "AI-generated" or similar wording
- the 🤖 emoji or any Claude/Anthropic logo, icon or link used as a signature

If you find such attribution in something you are editing, remove it.

`.claude/settings.json` also disables the attribution Claude Code adds by default (`attribution.commit` and `attribution.pr` set to empty).

## Never commit or push secrets (strict, no exceptions)

Real secrets (passwords, SMTP/app passwords, connection strings with real credentials, JWT signing keys, API keys, tokens, keystores) must never be committed or pushed, in any branch or PR.

- `appsettings.json` holds placeholders only. Real values live in `appsettings.Development.json` / `appsettings.Production.json` (gitignored, local testing only) or in environment variables on the server.
- Before every commit, check `git status` and the staged diff. If a staged file contains a secret, unstage it and tell the user; do not commit it.
- Never use `git add -A` / `git add .` blindly; add files by path.
- Never print secret values in commit messages, PR text, issues, logs or chat.

## Local issue tracker: check it first

`ISSUES.local.md` at the repo root is a local, gitignored list of known issues. It is never committed or pushed.

1. Before starting any bug-hunting, audit or "find issues" work, read `ISSUES.local.md` first. Fix the open issues listed there before searching for new ones.
2. Add newly found issues to that file (with file/line, impact and suggested fix) instead of only reporting them in chat.
3. Mark an issue done (`[x]`, with the branch/commit and how it was verified) only after it is fixed and tested (build and tests pass, plus a new test where the logic allows). Never mark untested work as done.

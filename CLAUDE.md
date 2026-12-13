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

## Tests are required (strict)

- Every change ships with test cases that cover it: a test that fails without the change and passes with it (for a bug fix, reproduce the bug first).
- Before committing, run the whole suite and make sure **all** tests pass: `dotnet test backend/spllitzy-dotnet-tests` for the backend (also run the UI/Android checks when those change).
- Never commit with failing, skipped or deleted tests to get green. If an existing test breaks because behaviour changed on purpose, update it and say why.
- An issue in `ISSUES.local.md` is marked done only after this passes.

## Coding guidelines

Behavioral guidelines to reduce common LLM coding mistakes.

**Tradeoff:** These guidelines bias toward caution over speed. For trivial tasks, use judgment.

### 1. Think Before Coding

**Don't assume. Don't hide confusion. Surface tradeoffs.**

Before implementing:
- State your assumptions explicitly. If uncertain, ask.
- If multiple interpretations exist, present them - don't pick silently.
- If a simpler approach exists, say so. Push back when warranted.
- If something is unclear, stop. Name what's confusing. Ask.

### 2. Simplicity First

**Minimum code that solves the problem. Nothing speculative.**

- No features beyond what was asked.
- No abstractions for single-use code.
- No "flexibility" or "configurability" that wasn't requested.
- No error handling for impossible scenarios.
- If you write 200 lines and it could be 50, rewrite it.

Ask yourself: "Would a senior engineer say this is overcomplicated?" If yes, simplify.

### 3. Surgical Changes

**Touch only what you must. Clean up only your own mess.**

When editing existing code:
- Don't "improve" adjacent code, comments, or formatting.
- Don't refactor things that aren't broken.
- Match existing style, even if you'd do it differently.
- If you notice unrelated dead code, mention it - don't delete it.

When your changes create orphans:
- Remove imports/variables/functions that YOUR changes made unused.
- Don't remove pre-existing dead code unless asked.

The test: Every changed line should trace directly to the user's request.

### 4. Goal-Driven Execution

**Define success criteria. Loop until verified.**

Transform tasks into verifiable goals:
- "Add validation" → "Write tests for invalid inputs, then make them pass"
- "Fix the bug" → "Write a test that reproduces it, then make it pass"
- "Refactor X" → "Ensure tests pass before and after"

For multi-step tasks, state a brief plan:
```
1. [Step] → verify: [check]
2. [Step] → verify: [check]
3. [Step] → verify: [check]
```

Strong success criteria let you loop independently. Weak criteria ("make it work") require constant clarification.

**These guidelines are working if:** fewer unnecessary changes in diffs, fewer rewrites due to overcomplication, and clarifying questions come before implementation rather than after mistakes.

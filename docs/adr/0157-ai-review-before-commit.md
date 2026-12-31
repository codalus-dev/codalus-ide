# 0157. AI review before commit

- **Status:** accepted (2026-12-25; D87 settled by the maintainer)
- **Date:** 2026-12-25
- **Deciders:** maintainer
- **Builds on:** ADR 0097 (the agent picked in AI Chat answers the IDE's AI features), ADR 0151 (agent rules), ADR 0155 (API compatibility)

## Context

A change, the user's or an agent's, is reviewed after it's pushed, in the pull request. What the IDE knows about it by then (its diagnostics, failing tests, breaking API changes) isn't in the review, and a mistake is in the history already.

## Decision

**On demand, with a setting for every commit.** *Review Changes with AI* reviews what Commit would take; *Review with AI* on a comparison reviews a branch or a commit. `ai.review.beforeCommit`, off by default, reviews each commit made from Git Changes: with no comments the commit goes on, with comments (or when the review fails) the user says whether to commit, and Cancel is the default. A change that was reviewed already isn't sent again. The commits agents make through the IDE's tools aren't reviewed: they have their own approval.

**Answered by whoever answers the IDE's AI actions** (ADR 0097): the provider's model, or the external agent picked in AI Chat, through `AiService`, with its exclusions, redaction and log. A restricted folder isn't reviewed.

**Lines are numbered in what's sent.** Models count badly in `@@` headers, so each line of the diff carries its number in the new file. The answer is a JSON list (file, line, severity, comment), read leniently; a comment on a line or a file that isn't in the change is dropped. A comment keeps its line's text and follows it while the file is edited; when the line itself changes, the comment leaves the diff.

**What the IDE knows goes along**: errors and warnings of the changed files, the tests that failed in the last run, the breaking changes Compare API with Released Version listed. Nothing is built or run for it. The repository's rules that hold for the changed files go too: the `AGENTS.md` files, or one other agent's, as they mostly say the same.

**In a document, and in the diffs.** The list is a document tab, worst first. The same comments are rows above their lines in the diffs of the change. Fix with AI works as it does for an error: the file opens and the fix is shown to apply. It never edits the index or a commit.

**Many at once** (2026-12-28, the maintainer's choice of one preview for all). *Fix All*, or *Fix Selected* with several comments selected, asks for each comment's fix as Fix with AI does: a request each, on the file with the fixes before it, so that fixes near each other build on one another; up to three files at a time. The files aren't opened, and nothing changes until one window with every change is applied. Stopping drops what came; when AI fails half-way, what came until then is shown. One request for a whole file would be cheaper, but one bad answer would lose every fix in it.

**Bounded.** At most 8 requests of 48,000 characters; what's left out is named.

## Consequences

- A review costs up to 8 requests, and with the setting on every commit waits for it.
- After a fix, the change is a new one: with the setting on, the commit reviews it again.
- Diagnostics are the ones the IDE has: files that were never opened or built have none.

## Alternatives

- **A git `pre-commit` hook**: would run for the command line too, but it can't show comments, and edits the user's repository.
- **An agent with tools that explores the repository**: finds more, takes minutes, and only external agents could do it. AI Chat does that when asked.
- **Comments only in the diffs**: nothing shows which files have them.

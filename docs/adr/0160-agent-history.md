# 0160. Agent History: from a line to the prompt that wrote it

- **Status:** accepted (2026-12-27; the maintainer's answers, D85 (1) to (3): prompts, steps and changes are kept, not the agent's own words; a session stays while a commit has its changes, the others 90 days; a commit is linked privately, on this computer, and a line in its message is a setting, off by default).
- **Date:** 2026-12-27
- **Deciders:** maintainer
- **Builds on:** ADR 0144 (agent turns and their checkpoints), ADR 0095 (AI Console), ADR 0158 (the Agents window)

## Context

Why a line changed is known while the agent's session is open. Afterwards the conversation is in a CLI's own files, if anywhere, Agent Changes forgets its checkpoints after 30 days, and nothing leads from a commit to what was asked.

## Decision

**A session is kept turn by turn**, when each turn ends: the prompt, the steps the CLI's hooks or AI Chat report (files read and changed, commands, tools), and the text of the changed files before and after. Prompts and commands are redacted, and excluded files are left out, as everywhere in AI. The agent's own words aren't kept: they are the CLI's, long, and say less than the prompt and the change do.

**Where.** In the user's state folder, per workspace: a JSON file per session, and the texts in a Git object store of their own, so the same text is kept once and nothing shows in the user's repository.

**Its own store, not Agent Changes'.** Agent Changes' checkpoints cover the whole workspace, are capped by size and expire. A session keeps only the files a turn changed and has to outlive them. The changes come from those checkpoints when the turn ends; for a task of the Agents window they come from its worktree against its base.

**A commit is linked by its lines.** Each turn has a hash of every line it added that says something (not blank, not a lone brace, whitespace aside). When a repository's HEAD moves, the new commits' added lines are compared with them: a commit has a turn's change to a file when it has at least half of the lines, or three. It doesn't matter who commits, and nothing is written to the commit or to a Git note, which can be pushed by accident. An amended or rebased commit is a new one with the same lines, so it's found again, and links to commits that no branch has any more are dropped.

**Blame goes by line too.** Of a commit's turns, a line belongs to the last one that added it; a blank line or a brace belongs to its neighbor's. A line of the same commit that no turn added isn't marked.

**In the commit only when asked.** `ai.history.commitLine` adds a trailer, `Agent-Session: <id> (<agent>)`, to commits made in the IDE. It names the session and holds nothing of it.

## Consequences

- A line's blame, a commit's details and a command lead to the prompt, on the computer where the agent ran. A colleague sees nothing, or the trailer.
- Matching lines can be wrong: a line that somebody typed exactly as the agent did in the same file and commit counts as the agent's, and a change rewritten before the commit isn't linked.
- With Agent Changes off there are no changes to match: sessions have prompts and steps only.
- The history isn't part of what the IDE sends to a model.

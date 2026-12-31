# 0158. Parallel agents: tasks in worktrees of their own

- **Status:** accepted (2026-12-26; the maintainer's answers, D82 (3) and (4): one Agents window, a window of its own for a task on request; a finished task is merged as one commit whose message can be edited, beside a pull request and discard). The worktree's place and the limit are the roadmap's recommendations, not asked: beside the repository, and a setting, 3 by default.
- **Date:** 2026-12-26
- **Deciders:** maintainer
- **Builds on:** ADR 0079 (external agents and their gate), ADR 0095 (AI Console), ADR 0144 (agent turns' hooks), ADR 0157 (review of changes)

## Context

An agent works for minutes at a time, and a second one in the same folder edits over the first. Git has worktrees for this, and the IDE lists them, but starting an agent in one, following it and bringing its work back are a dozen commands by hand.

## Decision

**A task** is a prompt, an agent with a CLI (ADR 0095), a branch and a worktree. New Task asks for the prompt, the agent and the base branch (the current one), then makes the branch `agent/<name>` at the base's commit and its worktree at `<repository>-worktrees/<name>`, a folder beside the repository, never inside it: inside, the solution's globs, the file watcher and `git status` would all read it. `<name>` comes from the prompt's first words. Uncommitted changes of the current folder aren't in the task, and New Task says so when there are any.

**The agent** is the CLI AI Console would start, in the worktree, under the same gate (AI on, the agent in the user's settings, a trusted folder, not a remote window). The worktree needs no trust of its own: it holds a commit of the repository the user trusted. The IDE's tools aren't given to it: they act on the window's own folder, so a task's agent would read and change the wrong copy. Its hooks are, for its state. At most `ai.tasks.maxRunning` (3) run at once; the others wait their turn as **Queued**.

**States:** Queued, Working, Waiting for you, Ready, Failed, Stopped. A CLI with hooks says when it works, asks and ends; for the others a prompt begins work and the terminal gone quiet can't tell a question from an answer, so they show Working until their CLI ends, or until the user marks the task ready.

**The Agents window** has the tasks on one side, the selected one's console and changes on the other. The changes are the worktree against the commit the task started from, uncommitted and untracked files included, computed with an index of Codalus's own, so the agent's index is never touched. Open in New Window opens the worktree in a window of its own to build, run or debug.

**Finishing.** All three stop the agent first.
- **Merge** puts the work on the current branch as one commit. The message is suggested from the task's title and prompt and can be edited. What the agent left uncommitted is committed on the task's branch first, so nothing is lost if the merge isn't finished. A merge is tried before anything changes (`git merge-tree`): with conflicts, the window names the files and offers to ask the agent to bring the base in, or to merge here and resolve in the merge editor. Staged changes or an operation in progress refuse the merge, since the commit would take them in. Hooks and signing run as for any commit.
- **Pull request** opens the IDE's Create Pull Request for the branch, which is pushed when the user creates it.
- **Discard** removes the worktree and its branch, after asking, with the number of files that go.

After a merge the worktree and its branch are removed, unless the user keeps them. A squash leaves the branch unmerged in git's eyes, so it is deleted by force, and only when it still is at the commit that was merged.

**Kept:** the tasks are in the user's state (`<state>/agent-tasks.json`), by repository, never in the repository. A task whose worktree is gone is dropped from the list. After a restart a task that was running is Stopped, and Resume continues its conversation where the CLI can.

## Consequences

- Several agents work at once while the user goes on in their own folder, and what comes back is one reviewed commit.
- Each worktree needs its own restore and build: disk and time. Nothing is built for a task until its agent or the user does.
- Files Git doesn't track (local settings, `.env`) aren't in a new worktree, so an agent's tests may need them. `TODO(issue)`: a list of files to copy.
- Not in this version: tasks in remote windows, the IDE's tools for a task's agent, turns (ADR 0144) per task outside its own window.

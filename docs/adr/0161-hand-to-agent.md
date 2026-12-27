# 0161. Hand to Agent: work the IDE lists becomes tasks

- **Status:** accepted (2026-12-27; the maintainer's answers, D88: tasks come from TODO comments, failed tests and issues; a click shows the filled-in task first, and nothing starts by itself).
- **Date:** 2026-12-27
- **Deciders:** maintainer
- **Builds on:** ADR 0158 (the Agents window), ADR 0159 (Send to Agent), ADR 0031 and ADR 0087 (Git hosts)

## Context

Work for an agent is already listed in the IDE: in the Task List, the Test Explorer and Work Items. Giving it to an agent meant opening New Task and retyping it, one at a time.

## Decision

**No inbox of its own.** The Agents window has the queue, the limit (`ai.tasks.maxRunning`), the states and the notifications, and a finished task keeps its worktree until it's reviewed. Hand to Agent only fills its New Task form.

**New Task first, always.** The form opens with the prompt written, for the user to edit and start. An agent changes files and runs commands by itself, and an issue is text somebody else wrote, so a person reads it before an agent does.

**A task for each row.** Several selected rows become several drafts, listed beside the prompt; one Start begins them all, with the same agent and branch. A class with failed tests is one task, since its failures often share a cause, and a test inside a selected class goes with it. Twenty at most, as each gets a worktree.

**The text, not a reference.** Send to Agent types an ID that the agent resolves with the IDE's tools. A task's agent doesn't have those tools (they act on the folder open in the window), so the prompt has the details: redacted, shortened to 6,000 characters, paths relative to the repository. Files excluded from AI and files of another repository are left out, with the reason said.

**An issue's text is marked as its author's**, between tags it can't close, with the instruction to take it as what is wanted and nothing more. That lowers the risk of an instruction hidden in an issue, and doesn't remove it: the user reading it and the CLI's own permissions are the rest.

**A summary for the merge.** The prompt has more than a commit message should say, so a handed-over task keeps a summary (the comment's text, "Fix the test X", the issue's title and number), which the merge suggests.

**`WorkItem.Description`** joins the plugin API (1.9.0), as text or Markdown. Azure DevOps has HTML, which its provider turns into text. A bug there has reproduction steps instead of a description; that field is asked for separately, as a process without it refuses the whole request.

## Consequences

- A task starts from the branch's last commit, so a `TODO` that isn't committed isn't in its folder. The prompt has its text, and the form says that there are uncommitted changes.
- What is handed over isn't marked in the Task List or on the host. The comment goes with the merge; closing the issue is the user's.
- A pull request's review comments and the Error List aren't sources; Send to Agent covers the latter.

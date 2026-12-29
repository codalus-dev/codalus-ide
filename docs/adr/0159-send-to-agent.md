# 0159. Send to Agent: a problem from any window, by reference

- **Status:** accepted (2026-12-26; the maintainer's answers, D83 (1) and (2): a reference for an agent with the IDE's tools and the text for one without, and every window in the first version). The prompts per kind are the roadmap's recommendation, not asked.
- **Date:** 2026-12-26
- **Deciders:** maintainer
- **Builds on:** ADR 0079 (external agents and their gate), ADR 0095 (AI Console and its references)

## Context

AI Console takes a reference to a file or a selection. The IDE knows much more about a problem than its file: an exception's stack and variables, a test's output, a request's SQL, a profile's hot path. The user copied it by hand, with the secrets in it.

## Decision

**Send to Agent** is an entry of each window's own menu (the Error List, Test Explorer, Call Stack, Requests, Find Results, the Output window, a conflicted file in Git Changes), a button of the exception helper, a request's details and a profiling report, and a command (`ai.sendToAgent`, Tools > AI and the palette) that acts on the window with the focus: in the editor, what the debugger stopped at, else the problem on the caret's line.

**It types, and never sends.** The prompt goes into the selected console of AI Console, or a new one of the default agent, for the user to edit. Each kind has a question of its own ("Find out why this fails, and fix it:"), in English like the IDE's other prompts. It waits until the console is shown at its size, so the text isn't laid out for another width.

**By reference.** The IDE keeps the problem as it was when it was sent, since the agent may ask when the debugger has moved on or the test ran again. A CLI with the IDE's tools (ADR 0095: Claude, Codex, GitHub Copilot, goose) gets the problem's title and an ID, and reads the rest with a tool, `get_context`. The prompt stays short, and the details don't pass through the terminal. The newest 50 are kept, in memory only, and forgotten when another folder is opened.

**As text** for a CLI without the tools, up to 6,000 characters: a paste when the CLI takes one, otherwise a single line, because a line break would send half of it. With no CLI connected, AI Chat's box gets the text.

**The same boundary.** What is kept has passed AI's exclusions and redaction already: an error in an excluded file or a conflict in one isn't sent, and the status bar says why; Find Results leaves such files out and says how many; a stop shows no source of one. The entries show only while AI assistance is on.

## Consequences

- One action takes a failed test, an exception or a slow request to the agent with what the IDE knows about it.
- An agent asked long after the IDE restarted finds nothing under an old ID; the tool says so and names the newest.
- A task's agent (ADR 0158) hasn't the IDE's tools, and Send to Agent goes to AI Console, not to a task. The task inbox (M95) is where a problem becomes a task.
- A new window with problems adds an entry with `SendToAgentActions.Item` and what it sends in `ShellHost.SendToAgent.cs`.

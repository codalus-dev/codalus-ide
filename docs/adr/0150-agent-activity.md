# 0150. What a running agent is doing: marks, Follow Agent, its plan and its state

- **Status:** accepted (2026-12-23; the maintainer's answers, D84: the files an agent reads and the files it changes are marked; Follow Agent is off by default; the plan shows beside the console or chat)
- **Date:** 2026-12-23
- **Deciders:** maintainer
- **Builds on:** ADR 0144 (agent turns and the consoles' hooks), ADR 0095 (AI Console), ADR 0079 (external agents), ADR 0008 (the change peek and its marks)

## Context

While an agent works, its terminal or chat scrolls by. Agent Changes (ADR 0144) says what a turn changed once it has ended; until then the IDE shows nothing of which files the agent reads or changes, what it plans, or that it stopped to ask something, which is easily missed with the console behind another window.

What an agent does is known from different places. ACP agents and agent mode report each tool call to the IDE. AI Console's CLIs run by themselves: Claude's has hooks around every tool, the others none. The files on the disk change whoever writes them.

## Decision

**One picture of the running agents** (`AgentActivity`, `Codalus.Workbench/Ai/Activity`): from a turn's begin to its end (ADR 0144's turns, also with Agent Changes off), the files it read and changed, what it does now, whether it waits for the user, and its plan. It only keeps what it's told, and a report of an agent with no turn running is dropped. The sources:

- **Claude's hooks**, in the settings file the console already gives for its run only: `PreToolUse`, `PostToolUse`, `PostToolUseFailure`, `TaskCreated`, `TaskCompleted` and `Notification`. They're asynchronous, so Claude never waits for them. The hook's process (`codalus agent-turn … tool`) cuts the input down before it sends it on the console's own pipe (`$turn/tool`): a path, a command with its secrets replaced, the to-do list; never a file's text. Hooks of tools that run side by side come in any order, so a finished tool ends only what it began.
- **AI Chat's tool calls**: an external agent's ACP kinds, locations and diffs, and agent mode's own tools.
- **The IDE's tools** a CLI calls: a file read through them is read by the agent.
- **The disk**: when the repository's files change while an agent runs, the turn's checkpoint is compared with them. This finds what a command the agent ran changed, and all the changes of the CLIs without hooks.

**Marks**: an eye on a file a running agent read, a pencil on one it changed (which wins), in Solution Explorer (on a collapsed folder or project for what's inside it) and on the document's tab. They go when the turn ends: Agent Changes and the editor's own marks have what's left to review. Lines an agent changes in an open editor light up for about two seconds; only the lines that differ, so a file written whole doesn't light whole.

**Follow Agent** (`ai.followAgent`, off by default: files opening by themselves is a surprise unless asked for) opens the file the agent is on in the preview tab, at the line it reads or changes, without taking the focus from the console. It waits until five seconds after the last key or click in an editor, as the user is working there; when it does replace the editor that had the focus, the focus goes along, or keys would go nowhere.

**The plan**, an ACP agent's or a CLI's to-do list, is a checklist: beside the terminal in AI Console when the window is wide enough, and above the prompt in AI Chat.

**The status bar** has an item for each running agent with what it does, and *is waiting for you* when it asks for a permission or an answer. Clicking it shows its console or chat. No hook says that the user answered, so a key that answers (not an arrow) typed in the console ends the waiting.

## Consequences

- The IDE says live what an agent does, without a model call and without reading its conversation.
- How much shows depends on the agent. The CLIs without hooks show their changes only in a Git repository with Agent Changes on, a moment after they're made, and what they read only through the IDE's tools.
- A CLI's plan shows only when its model keeps a to-do list; Claude's newer models often work without one.
- Claude runs a short process for each tool call and result. They run beside it, so its work isn't slowed.
- Not yet: the marks in remote windows, where agents don't run.

## Amendment 2026-12-28: the changes of a file Follow Agent opens

Lines lit only when the text of an open editor changed, so a file Follow Agent opened after its change showed nothing lit, and stood at its first line when the agent hadn't said where it changed it. Now the file it opens (or brings in front of another tab) is compared with its text as the user last saw it while following, else with the turn's checkpoint: the lines that differ light up, and the editor goes to the change nearest after the line the agent said, else to the first one. A file the checkpoints leave out has nothing to compare with, and only opens at the line the agent said. The editor doesn't scroll when the user has started to use one meanwhile.

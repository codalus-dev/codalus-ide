# 0151. Agent rules: one AGENTS.md, generated from the solution and checked against the disk

- **Status:** accepted (2026-12-23; the maintainer's answers, D86: every agent's rules files are listed and checked; the first `AGENTS.md` comes from the solution, with an agent's pass optional; `AGENTS.md` is the one source, and other files import it only where an agent wouldn't read it)
- **Date:** 2026-12-23
- **Deciders:** maintainer
- **Builds on:** ADR 0095 (AI Console), ADR 0092 (the IDE's tools), ADR 0062 (what may go to a model), ADR 0144 (agent turns)

## Context

Coding agents read a project's rules from Markdown files in the repository, and each from its own: `AGENTS.md` (Codex, OpenCode, goose), `CLAUDE.md` and `.claude/rules` (Claude), `GEMINI.md` (Gemini CLI), `.github/copilot-instructions.md` and `.github/instructions` (GitHub Copilot, which reads the others too). A new repository has none, a repository with two has two that drift apart, and nothing says when a rule names a script that was renamed: the agent runs it and fails, or works around it.

Claude reads `AGENTS.md` by itself since its version 2.1.277, but only where there's no `CLAUDE.md`; `.claude/rules` doesn't count as one. Gemini CLI reads `GEMINI.md` unless its settings say otherwise. Both import a file with a line `@path`.

## Decision

**The files** (`AgentRulesFiles`, `Codalus.Workbench/Ai/Rules`) are those above, from the repository's root down (the solution's folder outside a repository, and never a home folder that is itself one). Build output, packages, folders starting with a dot and other repositories' checkouts inside this one are skipped. Skills and commands aren't rules and aren't listed. Solution Explorer has them under **Agent Rules**, a node after the solution like Scratches, only while there are any.

**The checks** (`AgentRulesCheck`) compare what a file names with the disk: links, imports, paths in backticks, and in commands the projects, solutions, scripts and npm scripts. A wrong warning costs more than a missed one, so a path counts as the repository's only when its first folder exists; patterns, placeholders, output paths, and commands that change the folder first are left alone. A path in the text is a message, not a warning, as it may be one to make. The fifth check is about the files themselves: a `CLAUDE.md` that hides the `AGENTS.md` beside it. They're diagnostics in the IDE's own store, so the editor and the Error List show them as any other, with the open editors' text. No Markdown language server is involved.

**The first `AGENTS.md`** (`AgentRulesGenerator`) is written by the IDE, not by a model: the project system knows the commands, projects and conventions exactly, it works with AI off, and nothing is sent. It's short, in English as agents' rules are, and opens unsaved: a command never writes a file the user hasn't seen, and never changes one that's there. What only people know is theirs to write; an agent can help, as an ordinary turn in AI Console whose request the user sends.

**One source**: only the files whose agent would miss `AGENTS.md` get an import, after asking: a `CLAUDE.md` that doesn't have it, and `GEMINI.md` when Gemini CLI is connected or the file is there. No copies, which drift, and no symbolic links, which Windows and some tools don't take.

**`get_project_rules`** gives an agent the rules that hold for a path, from the root down, for the agents that read only some of the files. Files excluded from AI are left out and not named.

## Consequences

- Rules break in the editor when the code changes, not in an agent's run.
- The files are listed again only when a folder's own rules files change; the checks run again after any change on the disk, off the UI thread, every few seconds at most during a build.
- Which files each agent reads changes with the agents: `AgentRulesFiles.KindOf` and `AgentRulesPointers` are the two places to update.
- The build host's watcher doesn't look above the solution's folder or in `.claude`: files changed there by another program are seen at the next change the IDE sees.
- Not yet: remote windows, and other tools' rules files (Cursor's, Windsurf's).

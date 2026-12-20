# 0141. Fix all occurrences

- **Status:** accepted (2026-12-20, [#829](https://github.com/codalus-dev/codalus-ide/issues/829); the maintainer's answers to the design questions)
- **Date:** 2026-12-20
- **Deciders:** maintainer
- **Builds on:** [ADR 0018](0018-editing-refactoring-ui-and-analysis.md) (the quick actions, their preview and Code Cleanup's Fix All in one document)

## Context

A quick action fixed only the occurrence at the caret. Roslyn's code fix providers can fix every occurrence of their diagnostic through their Fix All provider, in a scope: the containing member or type, the document, the project or the solution. The classic IDE offers the scopes as links under a fix's preview, other IDEs as a submenu. Code Cleanup (ADR 0018) already used Fix All, in one document, for the diagnostic ids it is set up for. M3b's checkpoint left Fix All as a gap. The quick actions are a flat palette, and every fix is previewed in the shell's dialog before it applies.

## Decisions

1. **The scope is picked in the preview**, not in the quick actions' list: a fix that can fix all has an **Apply to:** combo box above its changes, with **This occurrence** and the scopes its Fix All provider supports, narrowest first. The list keeps one row per fix (a row per scope would make it several times longer). A combo box, not a segmented control or radio buttons: up to six choices, whose names run long in some languages.
2. **All five of Roslyn's scopes**, each where the provider supports it (`GetSupportedFixAllScopes`); its `Custom` scope isn't offered. A fix without an equivalence key offers none, as in the classic IDE: the key is how a Fix All provider tells the fix apart from the provider's others.
3. **The preview opens on This occurrence** from the quick actions, as before, so nothing slow or wide happens unasked; **Fix All Occurrences…** (Edit → Refactor, the palette, no key of its own) opens it on **Document**, asking which fix first when the caret has several.
4. **The preview is computed when a scope is picked**, once per scope while the dialog is open. Picking another cancels the one running (the request's cancellation reaches the host). Apply and Enter wait until the picked scope's preview is ready, and stay off when it has nothing to fix or failed (the message says which). The shell's dialog got this as a general ability (`DialogRequest.Scope`): a list of scopes, the selected one, and a function that previews a scope with progress. The dialog keeps the preview's size in every state, so picking a scope doesn't resize it.
5. **Two requests** (`codalus/fixAllScopes`, `codalus/fixAll`), alongside `codalus/codeActionOptions`, rather than more data in a listed action: the client doesn't read an action's `data`, which is the server's. Progress is LSP's `$/progress` on a `workDoneToken` the request carries, with the files checked and their total beside the percentage, for the client to say in its words.
6. **The host checks the scope's files first**, then hands Roslyn's Fix All provider what it found (a `FixAllContext.DiagnosticProvider` over the results). That gives progress by file, each file once (a multi-targeted project's file is in every target's project, and fixing each copy would edit the file twice) and each occurrence once: a project that enforces code style in build (`EnforceCodeStyleInBuild`) references the SDK's code-style analyzers, which report the IDE's own rules again, and Roslyn's fixer fails on a node it has already fixed. What it writes is formatted with the editor's indentation where the `.editorconfig` doesn't set it, as one fix is (#830). Files over the live analysis's 10,000-line limit get Roslyn's IDE analyzers too: Fix All is asked for, cancellable and shows its progress, so its cost is acceptable and nothing in scope is missed.
7. **The host keeps its last four lists of actions**, not only the last: a preview stays open while the hover's Fix or an AI agent lists actions, and its fix must still be found. A fix the host no longer has (more lists came, or the host restarted) gets no scope's preview: the preview says the fix is out of date and to open the quick actions again, rather than that there is nothing to fix.
8. **Files that aren't open are changed on disk**, as Rename changes them, and the preview says how many there are and that Undo can't take that back. A preview over its 3,000-line cap counts the files it doesn't show.

## Consequences

- A solution-wide Fix All runs every analyzer on every file of the language in the solution: on a large solution it takes a while, shown as files checked, and can be cancelled.
- Fixes from the projects' analyzer packages get Fix All when their providers have one; ESLint's fixes, Suppress, Configure severity and AI's actions don't.
- Plugins' language servers could offer the same requests later; the dialog's scopes are the shell's, not C#'s.

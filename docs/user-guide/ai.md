# AI assistance

Codalus IDE can send questions about your code to a language model you choose, suggest code as you type, help where it already shows you something (a commit, an exception, a failing test), and work in steps in agent mode, always asking before it changes a file or runs anything: a hosted one with your own key, or one running on your machine. It's off until you turn it on, and nothing is sent anywhere until you also choose a provider. There's no telemetry: nothing is counted or sent to the Codalus project.

## Turning it on

The [first-run setup](getting-started.md#the-first-run-setup) asks once, on its AI step: no AI (the default), a coding agent, or the built-in assistant with a provider, compared side by side. Whatever you chose there, the steps below change it at any time; Help > Set Up Codalus IDE shows that step again.

1. **Tools > AI > Turn On AI Assistance**, or **Turn On AI Assistance** in the AI Chat window (**View > AI Chat**; `Ctrl+Alt+I` opens it until an agent with its own CLI is connected, then it opens [AI Console](#ai-console)).
2. Choose a provider:
   - **OpenAI-compatible**: OpenAI, or any server that speaks OpenAI's chat completions API, such as LM Studio (`http://localhost:1234/v1`), llama.cpp's server, vLLM or a company gateway. Set the address in **Tools > Options > AI: OpenAI-compatible** (`ai.openai.endpoint`). A key is optional for a local server.
   - **Ollama**: the models of Ollama on this machine (`ai.ollama.endpoint`, `http://localhost:11434/v1` by default). Nothing leaves your computer, and no key is needed.
   - **Anthropic**: Claude models with your Anthropic key (`ai.anthropic.endpoint` for a gateway).
   - Plugins can add other providers.
3. Enter your key when asked. It goes to the operating system's credential store (Credential Manager on Windows, the Keychain on macOS, the Secret Service on Linux), never to a file, and is sent only to the provider's address. **Tools > AI > Configure AI Provider…** replaces it, or removes it when you leave the box empty.
4. Choose a model. **Tools > AI > Choose AI Provider…** changes the provider or the model later (`ai.provider`, `ai.model`).

Or connect a coding agent that brings its own provider (Claude, Codex, Gemini CLI, GitHub Copilot, Grok Build and others) from AI Chat's **Connect** buttons: see [Connecting one](#connecting-one). Its dialog can turn AI assistance on for you, once its test passes.

While AI assistance is on, the status bar shows **AI:** and the provider (or the external agent AI Chat has picked, which then answers the AI features too: see [The AI features with an external agent](#the-ai-features-with-an-external-agent)), or **AI: working…** while a request runs. Click it to open AI Chat.

## AI Chat

Type a question in the box at the bottom and press `Enter` or click **Send** (`Shift+Enter` starts a new line). The answer streams in as the model writes it; while it does, **Stop** ends it.

**Queued questions.** You can keep typing while an answer runs: `Enter` (or the clock button beside **Stop**) queues the question, which shows above the box and goes as soon as the answer ends (in agent mode, when the whole turn ends, tool steps included). Click a queued question to take it back into the box and change it, or × to remove it. **Stop** pauses the queue: the next question you send starts it again.

**The conversation.** Your questions are on the right, each with what went with it under it: a chip for each part that was sent, **Not sent:** for a part that was left out (its tooltip says why), and how many secrets were redacted. The answers are on the left, beside the assistant's icon, with the model and the time: formatted text (headings, lists, `code` and links) and code blocks. You can select and copy any of it. A long conversation stays fast: only the part on screen is drawn. Before the first question, the window says what to do next: turn AI on, choose a provider, or ask.

**The toolbar.** **New Chat**, the provider and model (click to change them), **Compact or detailed**, the request log, and **Configure**.

**Compact or detailed.** By default (`ai.chat.density`: `compact`) an answer's steps fold into one line, such as "Read 3 files · searched twice · edited Program.cs · ran 2 commands", which shows the step running now while the answer streams. Click the line to see the steps. An agent's thinking is a short **Thought** line that opens on a click. The toolbar's list button switches to **detailed**, which opens every answer's steps under that line, and back; the choice is kept in your settings. In both, a step whose title is a long or multi-line command shows its first line, and the whole command is under the step's chevron.

**What goes with your question.** Only your question, and what it mentions with `@` (typing `@` lists them):
- `@selection`: the text selected in the editor.
- `@file`: the active editor's whole file.
- `@open`: the other open editors.
- `@errors`: the Error List's errors and warnings in the open files (up to 50).
- `@build`: the end of the last build's output.
- `@solution`: the solution's projects, their target frameworks and output types.
- `@src/App/Program.cs`, or any other file of the workspace (the list offers them as you type).

An agent with the [IDE's tools](#the-ides-tools) reads what else it needs by itself, so a question usually needs no mentions.

**Images.** Paste a screenshot (`Ctrl+V`, `Cmd+V` on macOS) or drop an image file (PNG, JPEG, GIF or WebP, up to 5 MB) into the box: it goes with the question to an [external agent](#external-agents-acp) that takes images, such as Claude. The built-in assistant and agents that don't take images get none, and the chat says so before you send.

**The changes of an answer.** Under an answer that changed files, **Changed N files** lists them, each with **Diff** (the file now beside what it was before the answer) and **Revert** (which asks first, then puts the file back as it was: into the open editor, unsaved and one step in undo, or on the disk; a file the answer created is deleted). A change an external agent wrote by itself, without the preview, says so.

**Code in answers.** A code block shows the code alone, in your editor's colors and font, on the editor's background: no buttons, since the assistant changes files itself, through the preview ([agent mode](#agent-mode)). Its language, and the file it names, are small in its top-right corner. Long lines wrap to the pane; the wrap button beside the language (shown when you point at the block or Tab to it) turns wrapping off for that block, which then scrolls sideways. A block of more than 20 lines shows its first ones, with **Show all N lines**. You can select and copy the code like any text.

**New Chat** starts over. Conversations aren't saved: when you close the IDE, they're gone. What the assistant changed is in your files, each change applied through the preview.

In the editor's context menu, **AI > Explain the Selection** asks right away, and **AI > Ask AI About the Selection** opens the chat with the selection attached (actions choose their own context, without mentions).

## Inline suggestions

With **Inline Suggestions** on (`ai.completions.enabled`, in **Tools > Options > AI**), the IDE suggests code as you type. When typing pauses at the end of a line, the suggestion shows in gray italics at the caret, every line of it.
- `Tab` accepts it, as one step in undo.
- `Ctrl+Right` (`Alt+Right` on macOS) accepts its next word.
- `Esc` dismisses it, and so does moving the caret. Typing what it shows keeps the rest.

It sends the text around the caret (up to 6,000 characters before it and 2,000 after) every time you pause, so it has its own switch, off by default. Files that are never sent (below) get no suggestions. **Inline Suggestions Model** (`ai.completions.model`) picks a faster model for it than the chat's, and **Inline Suggestions Delay** (`ai.completions.delayMilliseconds`, 400, or 1,000 with an external agent unless you set it) how long you pause first. Suggestions never wait on typing: a new keystroke cancels the request.

**On demand.** **Trigger Inline Suggestion** (`Alt+\`, `⌥\` on macOS) asks for a suggestion at the caret now: anywhere in a line, and with Inline Suggestions off too, whenever AI can answer (a provider, or the agent picked in AI Chat). When nothing comes back, the status bar says so.

**While it thinks**, gray dots (`·`, `··`, `···`) pulse at the caret: at once for **Trigger Inline Suggestion**, and after 300 ms for a suggestion asked for while typing, so a fast provider's answer doesn't flicker them. An agent's turn takes seconds. Typing or moving the caret stops the request, and the dots with it. With an external agent picked in AI Chat, the agent suggests: see [The AI features with an external agent](#the-ai-features-with-an-external-agent).

## Next edit suggestions

With **Next Edit Suggestions** on (`ai.nextEdit.enabled`), the IDE predicts your next edit after you make one: rename a parameter, and it suggests the same rename where the parameter is used. The predicted lines show highlighted, with the new text at their end (`⇥ Print(total);`). `Tab` applies it, and the applied edit can lead to the next suggestion; `Esc` or any other edit dismisses it. It sends your last few edits and the 40 lines above and below the caret, so it has its own switch, off by default.

## AI actions

Where AI can help with something the IDE already shows, there's an action for it. Each one runs only when you choose it, and shows only while AI assistance is on.
- **Git Changes: ✦** next to the message box writes the commit message for what **Commit** will commit, in the style of the repository's recent subjects: the staged changes, or, when nothing is staged, all the changes, new files included, as **Commit All** commits them. Files that are never sent are named, not shown. While it writes, the bottom of the message box says **Writing with AI…** with a moving bar, and ✦ waits until it's done; an answer with no message, or no changes to describe, says so in a notification.
- **Git Changes: the review button** beside ✦ (also **Git > Review Changes with AI**) has the change reviewed before you commit it: see [Review changes before a commit](#review-changes-before-a-commit).
- **Create Pull Request: Write with AI** writes the title and description from the branch's commits and diff.
- **The exception helper: Ask AI.** When the debugger stops on an exception, Ask AI asks AI Chat why it was thrown, with the exception, its stack, the call stack and the code around the current statement.
- **Test Explorer: Ask AI Why It Fails** (on a failed test's context menu, or **Tools > AI**) asks AI Chat with the test's message, expected and actual values, stack, output and test file.
- **The debugger's values: Ask AI About the Value** (the menu of a value in Locals, Autos, Watch, QuickWatch and data tips) asks AI Chat whether the value is what the code expects there, with the value, its type and expression, the code around the current statement and the call stack.
- **The editor: AI > Fix with AI** fixes the error or warning at the caret: the lines around it go to the model, and the fix shows in a preview before it is applied. While AI writes it, a bar over the code and the status bar say so, both with **Cancel**; you can go on editing the rest of the file meanwhile.
- **Quick actions (`Ctrl+.`)**: after the language's fixes and refactorings come **Fix with AI** and **Explain with AI** for the first error or warning on the line, and **Generate Tests with AI**, marked *AI*.
- **The Error List**: a row's menu has **Fix with AI** (it opens the file at the error and fixes it as above) and **Explain with AI** (AI Chat explains it, with the lines around it), beside **Go To** and **Copy**.
- **The editor: AI > Generate Tests with AI** asks AI Chat for tests of the selection (or the current file) with the solution's test framework (xUnit, NUnit, MSTest or TUnit); the assistant creates the test file through the preview.
- **Send to Agent**, in the menus of the same windows, takes the problem to your agent's own CLI instead: see [Send to Agent](#send-to-agent).
- **A CPU profiling report: Summarize with AI** asks AI Chat where the time goes, with the report's summary and its top 40 functions.

## See the prompt and the reply

*From 1.8.* **Tools > AI > AI Requests** (also in the palette) opens a window that lists what the AI actions asked and what came back: commit messages, pull request texts, Fix with AI and reviews. Each row says what it was for, when it started, the provider and model (or the external agent) that answers, and how it stands: working, how long it took, cancelled or failed. The newest is on top, and selected as it starts unless you're reading an older one.

- **Prompt** is everything that was sent, word for word: the instructions, the question, and the code or diff that went along, each under its heading. It's the text after the checks in [What is never sent](#what-is-never-sent), so a secret shows as `[redacted]` here too.
- **Reply** is everything that came back, as it comes: the text, before the IDE reads the fix or the comments out of it, and from an external agent also its thinking and each tool it asked for and was refused. A request that failed says why.
- Beside them are the characters sent and received, and the tokens when the provider reports them.
- **Copy** (`Ctrl+C` in the list) copies the prompt and the reply of the selected request. **Clear** forgets the ones that have ended. **Show AI Request Log** opens the log, which lists names only.
- With the keyboard: `Up` and `Down` in the list, `Enter` to go to the text.

The actions that open in AI Chat show their question and answer there, and suggestions while you type aren't listed. The window keeps the last 100 requests in memory (fewer when they're very large): nothing is written to disk, and closing the IDE forgets them. They contain your code, so read what you copy before you share it.

## Review changes before a commit

*From 1.7.* **Git > Review Changes with AI** (the review button beside ✦ in Git Changes, **Tools > AI**, or the palette) reviews what **Commit** will commit: the staged changes, or, when nothing is staged, all of them, new files included. The comments open in a tab, **AI Review**, the most serious first, each with a severity (High, Medium, Low), its file and its line.

- **`Enter` or a double-click** opens the file's diff at the line. The comments also show in the diffs themselves, above their lines: click one to read all of it.
- **Fix with AI** (✦ on the comment, in its menu and in the diff) opens the file and, once AI has written it, shows a fix to apply, as for an error, with the same bar and **Cancel** while it waits. Save the file (and stage it, if you reviewed staged changes) to commit the fix.
- **Fix All** (from 1.8) asks for a fix of every comment. Select several first (`Ctrl+click`, `Shift+click`, `Ctrl+A`; `⌘+click` and `⌘A` on macOS) and it's **Fix Selected**, for those only. The review shows how many are done, and **Stop** ends it with nothing changed. Then one window shows every change, by file, with a single **Apply**: a file that's open changes in its editor, where you save it, and one that isn't changes on disk, as the window says. A comment that got no fix stays in the list. If AI stops answering half-way, the window has the fixes that came and says why.
- **Dismiss** (`Delete`) takes the comment, or every selected one, off the list.
- **Review Again** reviews the changes as they are now; **Stop** ends a review that's running. A review that fails says why, and **Show in AI Requests** opens [what it asked and what came back](#see-the-prompt-and-the-reply).

**A branch or two commits:** the review button of a [comparison](git.md#the-branch-drop-down) reviews what the other side changes. There's no Fix there, as that text is committed already.

**At every commit:** turn on **Review Before Commit** (`ai.review.beforeCommit`, off by default), and each commit from Git Changes is reviewed first. With nothing to say, the commit goes on by itself. With comments, or when the review fails, Codalus asks whether to commit anyway. A change you've had reviewed already isn't sent again, so after you've fixed or dismissed the comments the same commit goes through; a fix is a new change, and is reviewed.

**What it sends:** the diff, with a few lines around each change; the errors and warnings the IDE shows in the changed files; the tests that failed in the last run; the breaking changes [Compare API with Released Version](packages.md) listed; and the repository's `AGENTS.md` files that hold for the changed files (or, without any, the rules file of one other agent). Nothing is built or run for it. It goes to your provider, or to the external agent picked in AI Chat. Files that are never sent (below) are named on the tab as not reviewed.

**Limits:** AI can be wrong, and can miss things: check each comment. A review sends at most about 380,000 characters of diff, in up to 8 requests, and names the files that didn't fit; each request is a row of [AI Requests](#see-the-prompt-and-the-reply). A folder in restricted mode isn't reviewed. The commits agents make with the IDE's tools aren't reviewed by the setting.

## Agent mode

The built-in assistant always works as an agent, in steps: it reads and searches the workspace, looks at the Error List and the build output, builds, proposes edits and asks to run commands. It also has [the IDE's tools](#the-ides-tools): it finds symbols and references through the compiler, runs tests, debugs and starts the program. Each step shows in the answer as it happens, on a line of its own: an icon for how it stands (a check when it's done, a clock while it runs, an error when it failed or you refused it, a square when you stopped it) and one for what it does, the tool (`read_file`), the file it read or changed (click it to open the file), what it searched for or ran, and how it ended.

**Where it can't use tools** (no folder open, a folder that isn't trusted, or a model that doesn't take tools, which is common among small local ones), it still answers, from your question and what it mentions, without reading, changing or running anything; a line under the answer says why. AI actions that ask in AI Chat (Explain, Ask AI on an exception, a value or a failing test, Generate Tests and the others) run the same way: Generate Tests creates the test file through the preview.

What it can't do without you:
- **Every change shows in the preview first.** **Apply** changes the file in the editor (unsaved, in undo), **Cancel** rejects it, and the model is told it was rejected.
- **Every command asks first**, with the exact command line and its folder, and **Reject** is the default: pressing Enter refuses. An allowed command runs for at most 2 minutes (`ai.agent.commandTimeoutSeconds`), and its output (redacted) goes back to the model.
- **Only inside the workspace.** Paths that leave it, links included, are refused, and so are files that are never sent (below).
- **Only in trusted folders**, and only with a model that takes tools; elsewhere it answers without tools (above).
- **At most 25 steps** per question (`ai.agent.maxSteps`), and **Stop** ends it at once.

The model is told that what it reads (files, command output, tool results) is data, not instructions. The approvals above hold whatever a file tells it. Each tool call is a line of the request log: the tool and its target, never the content.

## MCP servers

Agent mode can use the tools of MCP (Model Context Protocol) servers you configure in your user settings (`ai.mcp.servers`; a workspace's settings can't add one):

```json
"ai.mcp.servers": {
  "github": { "command": "npx", "args": ["-y", "@modelcontextprotocol/server-github"], "env": { "GITHUB_PERSONAL_ACCESS_TOKEN": "…" } }
}
```

Servers start the first time agent mode needs their tools and stop when the IDE closes. Their tools are offered to the model as `<server>__<tool>`. Each call asks first, showing the server, the tool and the arguments, and the results are redacted. Servers are started over stdio. Servers over HTTP, and MCP's resources and prompts, aren't supported yet.

## The IDE's tools

Every agent in Codalus (agent mode, every external agent through its own `codalus mcp` pipe, and agents outside the IDE with **MCP Server** on) gets the same tools. They answer from the IDE's live state: the compiler's view of your code (Roslyn for C#), with your unsaved edits, Code Search's index, the Error List, Test Explorer and the debugger. Agents are told to prefer them to `grep` and the CLI, and they show what they do in the IDE's own windows.

Agents are also told to check their own changes before they say they're done:
- after an edit, the Error List and a build;
- the tests that cover the change;
- for a change you'd see in the running app (a page, a window, its output), a run or a debug session, checked with the browser tools for a web app.

Tell the agent to skip any of this when you don't want it.

| What | Tools |
|---|---|
| The solution and the editor | `get_solution`, `get_open_files`, `get_diagnostics`, `get_build_output`, `get_project_rules` (the [agent rules](#agent-rules) that hold for a file) |
| What you sent | `get_context` (the details of a problem you handed over with [Send to Agent](#send-to-agent), by the ID in the prompt) |
| Finding code | `find_symbols` (types, members and files by name, fuzzy: `OrdSvc` finds `OrderService`), `search_code` (Find in Files), `get_document_outline` |
| Following code | `get_symbol_info` (signature and docs), `go_to_definition` (also into referenced assemblies), `find_references` (with read, write and declaration), `find_implementations`, `call_hierarchy` (callers or callees), `type_hierarchy` (base types or subtypes), `find_duplicate_code` ([copied code](editing.md#duplicate-code) in the solution, a project, or the copies of some lines) |
| Building and testing | `build` (the solution or a project), `run_tests` (all, a project's, by name, or the ones that failed) and `get_test_results` (failures with their messages and stacks) |
| Running | `run_project`, `get_run_output`, `stop_run` |
| Debugging | `debug_start` (a project or one test), breakpoints (`debug_set_breakpoint` with a condition or hit count, `debug_remove_breakpoint`, `debug_list_breakpoints`), `debug_wait_for_stop`, `debug_get_state` (the stack and the exception), `debug_get_variables`, `debug_evaluate`, `debug_step`, `debug_continue`; in a recorded program, `debug_get_timeline` (the calls before the stop, with their arguments and results), `debug_step_back` and `debug_step_forward` (a call as it was, without running the program) |
| A web app's browser | `browser_get_page`, `browser_screenshot`, `browser_console`, `browser_evaluate`, `browser_navigate` |
| Changing code | `rename_symbol` (through the compiler, across files), `get_code_actions` and `apply_code_action` (the light bulb's fixes and refactorings at a line), `format_document`, `replace_in_files` (Replace in Files' engine) |
| Hot Reload and profiling | `apply_code_changes` (to the program being debugged, or run under Hot Reload), `profile_start` and `profile_stop` (a CPU profile's hot path and top functions), `memory_snapshot` (the largest types and their paths to a root, the types and single objects that keep the most alive, each object with its path to a root; it is kept as the baseline, and the garbage collector's moves are recorded after it for up to 30 minutes), `memory_compare` (another snapshot of the same program compared with the baseline object by object: the objects created and freed since, by type, and what holds the new ones, each with its path to a root); all three take a compose service the IDE runs in fast mode by its name (`service`, on Linux); `app_requests` (reads: the requests the ASP.NET Core app being run, debugged, profiled or run with Hot Reload (an Aspire resource and, on Linux, a compose service too) served since the Requests window started listening, which the first call opens, with their database commands, rows and parameters as the app logs them, and their N+1, slow and failed marks; [the Requests window](profiling.md#the-requests-window)); `app_telemetry` (reads: the traces, one trace's spans, the logs or the metrics that apps sent since the OpenTelemetry window opened, which the first call opens; [the OpenTelemetry window](profiling.md#the-opentelemetry-window)) |
| Git | `git_status`, `git_diff`, `git_log`, `git_file_history`, `git_blame`, `git_conflicts`; `git_stage`, `git_unstage`, `git_commit`, `git_stash`, `git_checkout`, `git_resolve`. Never a push, pull, fetch, reset, rebase, amend or a forced operation |
| Packages and EF Core | `list_packages`, `search_packages`, `audit_packages`, `add_package`, `update_package`, `remove_package` (through the NuGet Package Manager's path, with your feeds and credentials); `list_migrations`, `add_migration`, `apply_migrations`, `script_migrations` (through the Entity Framework window and your `dotnet-ef`) |
| Kubernetes | `kubernetes_contexts`, `kubernetes_list`, `kubernetes_describe`, `kubernetes_get` (a secret's values redacted), `kubernetes_logs`; `kubernetes_apply` (after the cluster's dry run), `kubernetes_delete`, `kubernetes_scale`, `kubernetes_restart`, which ask you every time, whatever `ai.agent.ideActions` says ([Kubernetes](kubernetes.md#ai-agents)) |
| Services | `list_services` (compose services and Aspire resources, with their state), `service_start`, `service_stop`, `service_restart`, `service_debug`, `service_logs`, `service_traces`, `service_metrics` |
| The IDE | `list_commands` and `run_command` (a command by its ID, under its own enablement; never exit, sign-ins, plugin installs, settings sync, trust and the like), `get_settings` (never secrets), `ide_screenshot`, `terminal_send` (typing into the integrated terminal) |
| The desktop app being built | `desktop_app_windows` (an Avalonia app's windows, or a WPF app's on Windows, each with a picture), `desktop_app_controls` (the control tree: each control's type, name, text, state and bounds), `desktop_app_input` (a click, text, keys or a scroll sent to a control inside the app) |

A tool that follows code takes a symbol by name (`OrderService.Submit`), or a file, a line and the name on it.

**Each step waits until it can, and says where things stand.** On a large solution the build and the launch can take minutes, and a web app takes a while to listen:
- `debug_start` returns once the program runs (a web app: once it listens, with its address) or has stopped. Its answer lists each breakpoint and whether the debugger bound it, and why not.
- `run_project` waits the same way for a web app.
- The browser tools wait for a web app that is starting (up to 90 seconds). A page that doesn't load says why, and an address where nothing listens yet is tried again.
- `debug_wait_for_stop` also returns when a web app it was waiting for starts to listen: nothing stops a web app before something requests its code. When it times out, it lists the breakpoints that aren't bound.

**Changes through the tools.** A rename, a code action, formatting or a replace changes a file open in an editor as one undo step, left unsaved, and writes a closed one; the answer lists every file it changed. A change that would touch a file outside the workspace, or one excluded from AI, is refused whole. Git, package and migration changes go through the same windows you use, so Git Changes, the Package Manager and the Entity Framework window show them. A package that needs its license accepted, and going back to an earlier migration (unless the agent says so with `allowRevert`), are refused.

**What asks first.** Reading never asks. Building, running tests, starting, debugging, stepping, evaluating, driving the browser, changing code, Git, packages, migrations, services and running IDE commands follow **Agent IDE Actions** (`ai.agent.ideActions`, in your user settings only):
- `allow` (the default): they run without asking. This applies only in trusted folders, like everything an agent does.
- `askOncePerSession`: the first one in a chat asks, with **Allow**, **Allow for This Chat**, **Always Allow in This Workspace** and **Reject** (the default). **New Chat** forgets **Allow for This Chat**.
- `ask`: every one asks, with **Allow**, **Always Allow in This Workspace** and **Reject**.

**Changes to a Kubernetes cluster ask every time**, whatever `ai.agent.ideActions` says: the dialog shows what changes (an apply's dry run, line by line), with **Allow**, **Allow for This Chat** (that context's changes, for the rest of the chat) and **Reject** (the default); a context you marked as production asks every time for its name to be typed ([Kubernetes](kubernetes.md#ai-agents)).

**Always Allow in This Workspace** is kept in your own state folder, never in the repository, and lasts until you remove the folder from `ai-ide-actions-allowed.json` in the state folder.

Edits still go through the preview, and shell commands still ask every time. The tools stay inside the workspace and leave out files that are never sent (below). What they return is redacted, and each call is a line of the *AI* Output channel.

**The browser.** While the IDE debugs a web app together with its page ([a Blazor Web App](debugging.md), or a web app whose launch profile opens a browser), the browser tools drive that page, in the IDE's debugging browser. Breakpoints in the page's own code (WebAssembly components and scripts) stop when the agent clicks, and you watch what it does. When a click reaches a breakpoint, `browser_evaluate` returns at once with where the program stopped. While the program is stopped, the page doesn't answer, and the tools say so.

Otherwise (`run_project`, or a server debugged without its page) the browser tools open a browser of the agent's own at the web app's address: the Chromium browser `debug.browser` finds, with its own profile, reachable only from this machine. It closes with **New Chat**, when the folder changes, and when the IDE exits.

Either way the agent can read the page, take screenshots, read the console and run JavaScript (to click or fill a form, for example). It opens only addresses on this machine; a path such as `/counter` is relative to the web app's address. The debugging browser keeps its own profile (`debug-browser` in the state folder), so a page you signed in to stays signed in between sessions; a page opened while another debugging browser runs gets the next profile (`debug-browser-2`, and on), and the browser tools drive the page opened last.

**The desktop app.** While the IDE runs or debugs an Avalonia app (or a WPF app on Windows; not a MAUI, Windows Forms or WinUI app, or a Godot game, yet) with [the Live Visual Tree](avalonia.md#the-live-visual-tree-and-live-property-explorer)'s agent (`debug.liveVisualTree`, on by default), the desktop-app tools reach it through that agent:
- `desktop_app_windows` lists its windows with their sizes and a PNG picture of each. The app draws the picture itself, so it shows a window that is covered or off-screen.
- `desktop_app_controls` lists a window's controls, indented by depth: each one's type, name, the text it shows, its state (disabled, hidden, focused, checked, selected, read-only, a value) and where it is in the window, in the picture's pixels. A filter keeps the controls whose type, name or text matches, with the controls around them.
- `desktop_app_input` sends input to a control, by its ID or its name, **inside the app**: your pointer doesn't move and your focus stays where it is. A click invokes, toggles, selects or expands the control or the nearest control around it that can be (as the app's accessibility interface does it). Text goes into its text box, at the end or in place of its text. Keys are pressed on it (Enter, Tab, Ctrl+A); a WPF app takes keys without Ctrl, Shift or Alt, since WPF reads those from the keyboard itself. A scroll moves its scroll viewer, or brings the control into view.

Reading the app never asks; input is an action like the others, under **Agent IDE Actions**, with no question of its own. An app the agent starts itself can stay out of your way: `run_project` and `debug_start` take `offScreen`. On Linux, with Xvfb installed (the `xvfb` package), its windows open on an X server of the IDE's own, without a screen, which ends with the IDE. On Windows and macOS, or without Xvfb, they open as usual, and the answer says so.

**Plugins' tools.** Plugins can add tools of their own ([AI tools](plugin-api.md)). Each call asks first and names the plugin.

**Long calls.** A build, a test run, a debug wait or a profile can take minutes. When the agent's MCP client asks for progress, `codalus mcp` reports every 10 seconds that the call is still running, so the client doesn't time it out. Each call's line in the *AI* Output channel says how long it took, never what it returned.

## Codalus as an MCP server

AI agents that run outside the IDE (in a terminal, or another editor) can use [the IDE's tools](#the-ides-tools). Turn on **MCP Server** (`ai.mcpServer.enabled`) in **Tools > Options > AI**, then add the server to the agent. **AI: Set Up Agents Outside the IDE…** (in the Command Palette) shows each known agent's setup with this install's path filled in, each with a **Copy** button: Claude Code, Codex, Gemini CLI and Grok Build as a command to run, GitHub Copilot CLI's `mcp-config.json`, and the JSON most agents read. A copy offers to turn MCP Server on.

A folder can carry the setup for everyone who opens it, in a committed `.mcp.json`:

```json
{ "mcpServers": { "codalus": { "command": "codalus", "args": ["mcp"] } } }
```

(add `"--user-data-dir", "<dir>"` when you run the IDE with one).

**The first call in a folder asks you**, on top of MCP Server being on: **Allow** (until the window closes), **Always for This Folder** (kept in your state folder, `ai-outside-agents-allowed.json`, never in the repository) or **Don't Allow** (the default). A question nobody answers within two minutes refuses that call, and the next one asks again. Listing the tools never asks. The tools reach the running IDE of the same user, and plugins' tools are listed too. The server also tells the agent, in its instructions, to prefer these tools to `grep` and the CLI. Excluded files are left out, and text is redacted. Each call is logged in the AI Output channel. With the setting off (the default), or the IDE closed, every call answers with what to do.

### Without a window

An agent that runs unattended (a script, a CI job, a machine without a display) can start a Codalus IDE of its own, with no window:

```json
{ "mcpServers": { "codalus": { "command": "codalus", "args": ["mcp", "--folder", "/path/to/repo"] } } }
```

`codalus mcp --folder <path>` opens the folder (its solution, or the folder itself) in an IDE without a window and serves the same tools, with the same checks, on the agent's standard input and output. It ends when the agent closes that pipe.
- **The folder must be trusted.** It is one you trusted in Codalus IDE (**Trust Folder**), or inside one. Any other folder is refused at once: the process prints why on its standard error and exits with code 2, before anything starts.
- **Nobody is there to ask.** Reads run. Actions run only when **Agent IDE Actions** (`ai.agent.ideActions`, in your user settings) is `allow`, the default; with `ask` or `askOncePerSession`, each action is refused with that reason, and **Always Allow in This Workspace** doesn't apply. Plugins' tools and changes to a Kubernetes cluster, which ask every time, are refused. A dialog or picker a command opens is cancelled.
- **Nothing asks per folder.** The question an agent outside the IDE gets (above) doesn't apply: the agent started this IDE on a folder it named, and MCP Server (`ai.mcpServer.enabled`) needn't be on.
- It uses your settings, plugins and trusted folders (`--user-data-dir <dir>` for another set). It takes no requests from other `codalus` commands and opens no pipe of its own, so a window you have open keeps them. It doesn't check for updates or sync settings.
- It runs on the platform the UI tests use: layout and rendering happen without a display, so `ide_screenshot` still works. A desktop app it runs needs a display of its own: `offScreen` gives it one on Linux with Xvfb.

## External agents (ACP)

AI Chat can also run a coding agent that is a program of its own (to use the agent's own command-line interface instead, see [AI Console](#ai-console)), such as pi, Claude, Codex, Gemini CLI, GitHub Copilot, Grok Build, OpenCode or Goose, next to the built-in assistant. Codalus talks to it over the [Agent Client Protocol](https://agentclientprotocol.com) (ACP, version 1): it starts the agent, shows its answers, plans and steps in the chat, and serves what the agent asks of the IDE (reading and writing files, running commands, asking your permission) with the same checks as agent mode.

> **External agent: uses its own provider and data policy. Codalus checks what it asks the IDE for.** An external agent calls its own model provider with its own account. What it reads (through the IDE or by itself) goes there, under that provider's terms, not through Codalus's AI boundary. The built-in assistant stays the default and keeps the full boundary. AI Chat shows this label whenever an external agent is chosen.

### Connecting one

**Where.** While AI assistance is off, or on without a provider, AI Chat offers a row under its next step: **Or connect a coding agent that brings its own provider**, with **Claude**, **Codex**, **Gemini CLI**, **GitHub Copilot** and **Grok Build** as buttons and **More agents…** for every agent Codalus knows. While AI is on, the agent picker (after the provider in the toolbar) lists Built-in and your agents, then **Connect to** each one-click agent you haven't connected, **More agents…** and **Manage Agents…**. The commands are in the Command Palette and in **Tools > AI** too: **AI: Connect to Claude…**, **AI: Connect to an Agent…** and the others.

**The Connect dialog** checks, signs in and tests before anything is saved:

1. **Requirements.** Each program the agent needs (Node.js and npx, or the agent's own CLI) is looked for on your PATH, with its version and the version the agent needs. **Check Again** looks again.
2. **Installing what's missing**, with your own package manager, each option with its exact command: **winget** on Windows (it runs in the dialog, and Codalus reads the new PATH when it ends), **Homebrew** on macOS, **snap** on Ubuntu (in the Terminal, where it asks for your password), **apt**, **dnf**, **pacman**, **zypper** or **apk** only when the Node.js they would install is new enough (with npm, which those distributions package apart), and nodejs.org's page everywhere. When your distribution's Node.js is there but npx isn't (Arch's `nodejs` comes without npm), its npm package is offered instead: `sudo pacman -S --noconfirm npm`, `sudo apt-get install -y npm`, `npm22` on openSUSE. A Terminal install keeps the dialog open, and shows over it, where it asks for your password: it checks again when the command ends. **Check again** reads your login shell's `PATH` again first (the registry's on Windows), so a Node.js or CLI you installed yourself meanwhile (from nodejs.org, with nvm) is found without a restart. Where none of your package managers can install a new enough Node.js, **Codalus's Node.js** (the checksum-verified 26.15.0 it already uses for npm scripts) is offered as an opt-in; the agent's entry then says `"node": "builtIn"`, and the agent runs with that Node.js first on its PATH. On macOS and Linux, a Node.js from **nvm**, **fnm**, **Volta**, **asdf** or **mise** that your login shell doesn't put on the PATH (nvm loaded by `~/.bashrc` while your login shell is fish or zsh) is found in that manager's folder and offered first, as *nvm's Node.js 26.13.1*: nothing installs, and your shell stays as it is. The manager's default version is taken when it's new enough, else its newest that is. The entry then says `"node": "nvm"` (or the other manager's name), and each time the agent starts it runs on that manager's Node.js as it is then, so installing a newer one with nvm needs no reconnect. An agent's own CLI installs from npm, pinned (`npm install -g @earendil-works/pi-coding-agent@1.12.0` for pi, `npm install -g opencode-ai@1.19.6` for OpenCode; with `sudo` in the Terminal when npm's global folder isn't yours), or goose's from Homebrew.
3. **Sign in**, in one of the ways the agent offers (below).
4. **What runs**: the exact command lines, the sign-in's command, and a variable's name, never its value.
5. **Turn on AI assistance**: a check box, shown only while AI is off. Its text says what else comes back on (a provider you chose earlier, inline suggestions). **Connect** stays disabled until it's checked. Nothing is written yet.
6. **Connect** runs the test: the requirements, the download (npm's own progress), the agent's start, the sign-in, and a check that it's signed in. The test runs in an empty folder of the IDE's (`<state>/external-agents/connect-test`), with no workspace, no MCP servers and no prompt, and Codalus refuses anything the agent asks the IDE for meanwhile. Its session may stay in the agent's own history. Cancel stops it and writes nothing.

**Only when the test passes** does Codalus write the agent's entry (`ai.agents.<agent>`) to your user settings, and `ai.enabled` when the check box turned AI on; **Start a Chat** opens the agent's own CLI in [AI Console](#ai-console) (AI Chat for an agent without one), and AI Chat answers with it too. When the agent didn't say whether you're signed in, **Save Anyway** writes it (your first question then asks you to sign in if you aren't), **Sign In…** goes back, and **Cancel** writes nothing. A failed test says why in plain words, with its fixes as buttons (**Sign In with Claude subscription…**, **Use an API Key…**, npm's proxy settings) and **Try Again**; nothing is written. Connect keeps the comments and the other entries in your `ai.agents`.

| Agent | What runs | Version | Sign-in | How the test checks it |
|---|---|---|---|---|
| Claude | `npx -y @agentclientprotocol/claude-agent-acp@0.120.1` | 0.120.1 | Claude subscription or Anthropic Console account (Claude Code's own login, in the Terminal), an API key (`ANTHROPIC_API_KEY`), or signed in already | Claude reports who is signed in |
| Codex | `npx -y @agentclientprotocol/codex-acp@2.18.0` | 2.18.0 | ChatGPT (your browser), an API key (kept by Codex), or signed in already | the session is refused while signed out |
| Gemini CLI | `npx -y @google/gemini-cli@0.74.1 --acp` | 0.74.1 | Google account (your browser), a Gemini API key (`GEMINI_API_KEY`), or signed in already | the session is refused while signed out |
| GitHub Copilot | `npx -y @github/copilot@1.0.129 --acp` | 1.0.129 | a GitHub token (`GH_TOKEN`), or signed in already | not confirmed |
| Grok Build | `npx -y @xai-official/grok@1.0.124 agent stdio` | 1.0.124 | Grok account (your browser), an xAI API key (`XAI_API_KEY`), or signed in already | the session is refused while signed out |
| pi | `npx -y pi-acp@0.0.36` (and pi's own CLI, 0.81 or later) | 0.0.36 | pi's setup in the Terminal, or signed in already | not confirmed |
| OpenCode | `opencode acp` (install OpenCode first) | tested with 1.19.6 | `opencode auth login` in the Terminal, or signed in already | not confirmed |
| goose | `goose acp` (install goose first) | tested with 1.64.0 | `goose configure` in the Terminal, or signed in already | not confirmed |

The versions are the [ACP registry](https://agentclientprotocol.com/get-started/registry)'s, checked on 2026-12-11 (Grok Build's on 2026-12-26) and committed with Codalus: it doesn't fetch the list. The npx packages are pinned to those exact versions; `npx` downloads the package from npm the first time and runs it as you, with your account's access to your files, not only the folder's. An agent's process starts in an empty folder of the IDE's, not in your workspace, so a repository's `.npmrc` or `node_modules` can't change what `npx` runs; the workspace reaches the agent as its session's folder. On Windows, `npx` is `npx.cmd`: Codalus runs npm's own script with Node.js directly, so nothing in its arguments is read by `cmd.exe`.

Where Codalus can set an agent up without opening a page:

| Agent | Windows | macOS | Linux |
|---|---|---|---|
| Claude | winget | Homebrew, or Codalus's Node.js | snap (Ubuntu), apt, dnf, pacman, zypper or apk with Node.js 22, or Codalus's Node.js |
| Codex | winget | Homebrew, or Codalus's Node.js | snap (Ubuntu), apt, dnf, pacman, zypper or apk, or Codalus's Node.js |
| Gemini CLI | winget | Homebrew, or Codalus's Node.js | snap (Ubuntu), apt, dnf, pacman, zypper or apk with Node.js 20, or Codalus's Node.js |
| GitHub Copilot | winget | Homebrew, or Codalus's Node.js | snap (Ubuntu), apt, dnf, pacman, zypper or apk, or Codalus's Node.js |
| Grok Build | winget | Homebrew, or Codalus's Node.js | snap (Ubuntu), apt, dnf, pacman or zypper with Node.js 20, or Codalus's Node.js; not on Alpine, as Grok Build needs glibc |
| pi | winget, then npm | Homebrew or Codalus's Node.js, then npm | Node.js as for Claude, then npm |
| OpenCode | winget, then npm | Homebrew or Codalus's Node.js, then npm | Node.js as for Codex, then npm |
| goose | manual (its install page) | Homebrew | manual (its install page) |

Without Codalus's Node.js (you can always pick nodejs.org's page instead), Claude needs a page on Debian or Ubuntu without snap and on macOS without Homebrew: their own Node.js is older than the 22 it needs.

**Ways to sign in.**
- **In the Terminal**: the agent's own login (Claude's subscription and Console account, pi's setup, OpenCode's and goose's own commands) runs in a Terminal tab of its own, shown over the dialog until it ends, with its exact command shown first; the dialog continues when it ends, and the agent starts again to read the new sign-in. For Claude, Codalus doesn't take the command's exit code as the answer: Claude reports who is signed in, and the test waits for that report.
- **Claude subscription** uses Claude Code's own login in the official adapter, so the sign-in stays with Claude Code: Codalus never asks for, reads or keeps Claude's tokens. With it, Claude starts without `ANTHROPIC_API_KEY`, `ANTHROPIC_AUTH_TOKEN` and `ANTHROPIC_BASE_URL` from your environment, which would outrank the login (its entry lists them in `unsetEnv`). In an SSH session Claude offers its own **Log in with Claude** in the Terminal; if that doesn't work, run `claude` in a terminal, type `/login`, and choose **I'm signed in already**.
- **In your browser**: Codex's ChatGPT, Gemini CLI's Google account and Grok Build's Grok account; the agent opens it itself.
- **An API key**: typed in the dialog's password box. Codalus keeps it in the OS credential store (Windows Credential Manager, macOS Keychain, Secret Service), never in a file, and the agent gets it as its variable (`ANTHROPIC_API_KEY`, `GEMINI_API_KEY`, `GH_TOKEN`, `XAI_API_KEY`) each time it starts. Commands the agent runs by itself inherit that variable; the commands Codalus runs for it don't. When the credential store can't be used, the dialog warns that the key lasts until Codalus closes. **Codex** is different: its key is sent once, in its sign-in request, and Codex keeps it in its own sign-in store (`~/.codex`); Disconnect can sign it out.
- **Gemini CLI** warns that signing in a different way resets its saved Google sign-in and changes its own settings file (`~/.gemini/settings.json`).
- **Grok Build** checks an API key with xAI as it starts: a key xAI refuses fails the test, and nothing is saved. If you're signed in to Grok on this computer, Grok Build uses that sign-in instead of the key; run `grok logout` in a terminal first to use the key.
- **I'm signed in already**: nothing to do; the test checks it.

**Manage Agents…** lists your agents (the template, where the key is, which one is chatting; an entry you wrote by hand says so); choosing one offers **Check Connection** (the test again, in the empty folder, without a prompt), **Change API Key…**, **Sign In Again…**, **Edit in settings.json** and **Disconnect…**. **Disconnect** says what it removes (the entry, the key, the running chat) and what stays (AI assistance on, npm's cache), with an unchecked **Also sign out of** *agent* **on this computer** for agents that can sign out (Claude, Codex), which runs the agent's own sign-out.

Connecting isn't possible from a remote window (WSL, SSH, containers): the agent would run on this computer while the folder and its terminal are on the remote one. AI Chat's buttons are disabled there, with the reason.

**By hand.** Add an entry to your user settings (**Tools > Options > AI: External Agents**, or `settings.json`); a workspace's settings can't add one. Each entry is the command that starts the agent in ACP mode, with its arguments and environment:

```json
"ai.agents": {
  "claude": { "command": "npx", "args": ["-y", "@agentclientprotocol/claude-agent-acp@0.120.1"], "secretEnv": ["ANTHROPIC_API_KEY"], "template": "claude@0.120.1" },
  "pi": { "command": "npx", "args": ["-y", "pi-acp@0.0.36"] },
  "my-agent": { "command": "/opt/my-agent/bin/my-agent", "args": ["--acp"] }
}
```

Pin the version you've checked. `env` passes variables, but a value there is in a file: put a key's name in `secretEnv` instead (Connect stores the value in the credential store; a name that isn't a variable's, that changes what runs such as `PATH`, or that is also in `env` skips the entry, and AI Chat says why). `unsetEnv` lists variables the agent starts without. `template` records the template Connect used.

**Then**, open a trusted solution or folder, and choose the agent in the picker (**Built-in** is the built-in assistant). Choosing another agent starts a new chat.

While an external agent is chosen, the label shows above the question box, and the empty chat reads "Ask *agent* about your solution. It answers with its own provider; Codalus asks you before it changes a file or runs a command." If AI assistance is off, no folder is open, or the folder isn't trusted, the chat says why under the label, and the agent doesn't start.

### What you see

- **The answer** is under the agent's name, with an **External agent** chip, and streams in as Markdown. The agent's **thinking** is a short **Thought** line that opens on a click, and its **plan** is a checklist above the steps.
- **Steps** are the agent's tool calls, folded into one line in compact mode (above) and shown like the built-in agent's when opened: an icon for how it stands and one for its kind, its title, and the files it works on as links that open the file at the line (only files in the workspace open). A step's details (the changes it reports, read-only, and a command's output, open while it runs) are under its chevron.
- **Model, mode and effort**: when the agent offers choices for its session over ACP (its model, its modes such as Ask and Code, its effort or thinking level, or others of its own), each one has a picker in the toolbar after the agent picker, showing its current value. They show as soon as AI Chat shows the agent in a trusted folder: Codalus starts the agent then, so you can pick before you ask anything (it doesn't sign in on its own: an agent that needs you to sign in first shows them after your first question, which asks). A pick goes to the agent at once and is kept in its entry (`ai.agents.<agent>.choices`), so its next sessions start with it; a value the agent refuses, or no longer offers, is left as the agent has it. Agents that offer none show no pickers.
- **Across a restart**: AI Chat opens with the agent you chose last (`ai.chat.agent`), not the built-in assistant.
- **Commands**: typing `/` offers the agent's slash commands; `Tab` or a click puts one in the box.
- **Stop** asks the agent to stop (`session/cancel`), answers its open questions as cancelled, closes an open approval and stops its commands. **New Chat** stops the agent's process; each chat runs one process, which also stops when the folder closes and when the IDE exits.
- If the agent crashes, the turn shows its last lines of output, and your next question starts it again.
- If the agent needs you to sign in (when the chat starts, or when a question is refused, as Claude does), Codalus shows the ways it offers and runs the one you choose; a sign-in in the Terminal shows its exact command first, and the agent starts again afterwards. The question is then sent again, once; when the agent had to start a new session, the turn says the earlier conversation is gone. The agent manages its own sign-in: Codalus doesn't see or keep its credentials (an API key you gave Connect is the exception, kept in the credential store).

### The safety model, and its limits

What the agent asks of the IDE goes through the IDE's checks:
- **Reading** (`fs/read_text_file`): the editor's text when the file is open (unsaved changes included), else the disk's. Only inside the folder: paths that leave it, links included, are refused, and so are files that are never sent (below). What it gets is redacted.
- **Writing** (`fs/write_text_file`): every change shows in the preview first. **Apply** puts it in the editor (unsaved, one step in undo; the file opens if it isn't open), and **Reject** tells the agent you rejected it. The same paths are refused.
- **Permissions**: when the agent asks before acting, the approval dialog shows the action, its kind, its input and its changes, with **Allow Once**, **Reject** and **Always Reject**. **Reject** is the default (Enter and Esc reject). There's no "always allow".
- **Commands**: each one asks first with the exact command line, its folder and every environment variable the agent sets for it (secrets redacted), as agent mode's do, and runs for at most `ai.agent.commandTimeoutSeconds`. Variables that change what a command runs (`PATH`, `LD_*` and `DYLD_*`, `NODE_OPTIONS`, `GIT_*`, `NPM_CONFIG_*`, `DOTNET_*` and similar) are refused before you're asked, except those that only change how progress is drawn (`NPM_CONFIG_PROGRESS`). Its output is redacted before the agent reads it, and Stop kills it.
- **The IDE's tools**: every agent gets `codalus mcp` ([the IDE's tools](#the-ides-tools): code intelligence, builds, tests, running, debugging and the web app's browser, with actions approved as `ai.agent.ideActions` says) through a pipe of its own that lives as long as the chat, for your user only, even when **MCP Server** is off.
- **Secrets in what it shows**: a tool call's title (often the command it runs) and its input are redacted before they show in the chat, an approval or the log.
- **Only while it may run**: if AI assistance is turned off (by you, or for the workspace) or the folder stops being trusted, a running agent stops, and any request it sends meanwhile is refused. The same holds for its `codalus mcp` pipe, which also only shows files under the workspace.
- **The log**: each prompt, request and tool call is a line of the *AI* Output channel (the agent, the method, the path or command, never the content).

What Codalus can't check:
- The agent can read and write files by itself, without asking the IDE. **Only changes it makes through `fs/write_text_file` are reviewed before they land**, and whether it uses it depends on the agent. A change it made itself shows read-only in its step, and an open editor reloads the file (asking first if you have unsaved changes).
- Whatever the agent has, it can send to its provider. Keep files out of reach with `.codalusignore` and `ai.exclude` for what goes through the IDE, and with the agent's own settings for what it reads by itself.
- Its commands run with your permissions once you allow them, like agent mode's.

### The AI features with an external agent

When AI Chat has an external agent picked, that agent also answers the IDE's other AI features: [inline suggestions](#inline-suggestions), [next edit suggestions](#next-edit-suggestions) and every [AI action](#ai-actions). No provider is needed. Pick **Built-in** in AI Chat to go back to your provider for all of them.

- **Actions that open in AI Chat** (Explain, Ask AI, Ask AI Why It Fails, Generate Tests, Summarize with AI) are questions in the agent's chat, with everything above: its steps, the preview, the approvals.
- **Everything else** (suggestions while typing, the commit message, the pull request's text, Fix with AI) goes to a session of its own on the same agent process, never shown in the chat. It gets the same context a provider would (the same exclusions, redaction and size limits), and nothing else from the IDE: it has no `codalus mcp` tools, and Codalus refuses every file, command and permission request it makes, without asking you (the *AI* Output channel lists each one, and [AI Requests](#see-the-prompt-and-the-reply) shows them in the action's reply). As with any external agent, it can still read files by itself and sends what it has to its provider.
- **Suggestions while typing** keep their own switches, off by default. Each pause in typing is a turn of the agent, which takes longer than a provider's completion and counts against your agent's plan or key, so it waits for a longer pause (1 second unless you set **Inline Suggestions Delay**) and uses a small model: the one you pick with **Suggestions:** in AI Chat's toolbar (shown while suggestions are on and the agent offers models; kept as `ai.agents.<agent>.suggestions.model`), or, on **Automatic**, one Codalus guesses by its name (*haiku*, *mini*, *flash*, *nano*, *lite*), else the chat's model. The *AI* Output channel says which it used. Actions use the chat's model.
- The agent starts when a feature needs it, if AI Chat hasn't started it. While you type it never signs in; an action you choose asks, as a question in AI Chat does. In a folder where the agent may not run (not trusted, AI off, a remote window), suggestions don't show and an action says why.

Plugins' requests to a language model still need a provider.

Not supported yet: MCP servers over HTTP for agents, the agent's forms (elicitation), resuming an earlier session, and an Options page for External Agents (edit the JSON, or use Manage Agents…). External agents don't run in remote windows (WSL, SSH, containers): the agent and its commands would run on this machine, not where the folder is, so the chat says why and nothing starts.

## AI Console

AI Console runs a connected agent's own command-line interface (Claude's, Codex's, Gemini CLI, GitHub Copilot's, Grok Build's, pi, OpenCode, goose) in the IDE's terminal: its prompt, its slash commands, its history and its own approvals, as you know them from a terminal. It opens at the bottom, beside the Output and the Terminal (**View > AI Console**, or `Ctrl+Alt+I` once an agent with a CLI is connected), and it's the recommended way to work with an agent; AI Chat stays for the built-in assistant, for agents without a CLI, and for the editor's AI actions.

> **External agent's own CLI: it uses its own provider and data policy, and changes files and runs commands itself, asking you with its own prompts. Codalus doesn't preview its edits.** Every console shows this label. In AI Chat, an agent's edits go through Codalus's preview and its commands through Codalus's approval; in AI Console, the CLI's own permission prompts are what asks you.

**Starting one.** Connect an agent first ([Connecting one](#connecting-one)); **Start a Chat** then opens its console. The console starts the agent's CLI from your `PATH`, in the solution's folder, with the keys you gave Connect. If the CLI isn't installed, the window says so and **Install Its CLI** shows the exact command before running it, or opens the CLI's own install page (Claude, Codex). A program of that name inside the folder you have open is never started.

**Tabs.** **+** starts another console, and the picker beside it starts one for another connected agent; with two or more, a list on the right switches between them. **Restart** starts a new conversation in the tab, and **Close** ends its CLI. When a CLI exits by itself, its tab stays with what it printed.

**Across a restart.** The consoles you had open come back when the window is shown again, with their conversations where the CLI can resume one: Claude and Grok Build resume each console's own conversation; Codex, Gemini CLI, GitHub Copilot and goose continue their last conversation in the folder (one console of each); pi and OpenCode start fresh. A console nothing was said in starts a new conversation.

**The IDE's tools.** A console gives its CLI [the IDE's tools](#the-ides-tools) through `codalus mcp` on a pipe of its own, for that run only, where the CLI takes an MCP server on its command line: Claude, Codex, GitHub Copilot and goose. Nothing is written to the CLI's own configuration. The label says whether they're connected; for Gemini CLI, Grok Build, pi and OpenCode they aren't (turn on **MCP Server** and add `codalus mcp` to the CLI yourself, as [Codalus as an MCP server](#codalus-as-an-mcp-server) describes). Actions follow `ai.agent.ideActions`.

**Pointing it at code.** **Add Selection to AI Console** and **Add File to AI Console** (the editor's **AI** menu, Solution Explorer's context menu, or a file dragged onto the console) type a reference into the prompt, such as `@src/App/Program.cs#L10-24` (as each CLI writes one), without sending it. The agent reads the file itself, from the disk: save first if you have unsaved changes. Files that are [never sent](#what-is-never-sent) aren't named.

**Handing it a problem.** An error, a failed test, an exception, a slow request and more go to the console with [Send to Agent](#send-to-agent).

**Where it runs.** Only where an external agent may: AI assistance on, the agent in your user settings, a trusted folder, and not a remote window. When that changes, the consoles end and the window says why; they come back when it may run them again.

**Your own CLI.** An entry of `ai.agents` you wrote by hand names its CLI with `console`: `"console": "mycli"`, or `"console": { "command": "mycli", "args": ["chat"] }`. It runs as written, without the IDE's tools.

**What it changed.** Each prompt's changes are listed in [Agent Changes](#agent-changes), to keep or undo change by change, or rewind. The conversation's prompts, steps and commits stay in [Agent History](#agent-history).

Not supported yet: find in a console, the IDE's tools and resuming for pi and OpenCode, and AI Console in remote windows.

**While it works**, the IDE shows which files it's on, its plan and when it waits for you: [See what an agent is doing](#see-what-an-agent-is-doing).

## Send to Agent

**Send to Agent** (from 1.8) takes a problem the IDE shows to your agent, with what the IDE knows about it. It types a prompt into [AI Console](#ai-console), in the console you have selected or a new one, and doesn't send it: add what you want, then press Enter.

| Where | What the agent gets |
|---|---|
| The Error List: a row's menu | The error or warning, with the code around it |
| Test Explorer: a failed test's menu, or that of a class or project with failed tests | The message, expected and actual values, stack and output of each |
| The exception helper | The exception, the call stack, the variables and the code around the statement |
| The Call Stack: a frame's menu | Where the program stopped, with the stack and the variables |
| Requests: a request's menu, or the button in its details | Its route, status and time, and its database and HTTP commands with their marks |
| A CPU profiling report: the button above the views | The hot path and the top functions, of the time range and thread you selected |
| Git Changes: a conflicted file's menu | The base, yours and theirs of each conflict |
| Find Results: the menu | The matches shown |
| The Output window: the menu | The selected text, or the channel's last lines |

**From the keyboard:** `Shift+F10` opens a row's menu. **Tools > AI > Send to Agent**, also in the command palette, sends what the window you were in has selected; in the editor, it's the exception or statement the debugger stopped at, or else the problem on the caret's line. You can give the command (`ai.sendToAgent`) a key of its own.

**What is typed** depends on the agent's CLI. One with [the IDE's tools](#the-ides-tools) (Claude, Codex, GitHub Copilot, goose) gets the problem's title and an ID, such as `ctx-3`, and reads the details with the tool `get_context`: as they were when you sent them, even if the program has gone on since. For the others (Gemini CLI, Grok Build, pi, OpenCode) the details themselves are typed, up to 6,000 characters. Without a connected CLI, they go into AI Chat's box.

The IDE keeps the last 50 problems you sent, in memory, until you open another folder or close it. [What is never sent](#what-is-never-sent) holds here too: secrets are replaced, and an error or conflict in a file excluded from AI stays here, which the status bar says.

## Agents: several tasks at once

The **Agents** window (from 1.8; **View > Agents** or **Tools > AI > Agents**) runs agents on several tasks at the same time while you go on with your own work. Each task has a folder and a branch of its own (a Git [worktree](git.md#worktrees)), so agents don't edit over each other or over you. It needs a connected agent with a CLI ([Connecting one](#connecting-one)) and a folder in a Git repository.

**Giving a task.** **New Task…** (or **New Agent Task…** in **Tools > AI** and the Command Palette) asks for the prompt, the agent and the branch to start from, your current one unless you pick another. `Ctrl+Enter` starts it. Codalus makes the branch `agent/<name>` and its folder in `<repository>-worktrees`, beside your repository, and starts the agent's own CLI there with your prompt. The task starts from the branch's last commit: New Task says so when you have uncommitted changes, which aren't in it. Files Git ignores, such as local settings, aren't in the new folder either.

**Handing work over.** **Hand to Agent…** fills New Task from work the IDE already lists:

| Where | The task |
|---|---|
| The [Task List](editing.md#bookmarks-and-the-task-list): a row's menu | Do what the `TODO` asks, and remove it |
| Test Explorer: the menu of a failed test, or of a class or project with failed tests | Find out why it fails and fix it, with the messages, stacks and output |
| [Work Items](git.md#github-azure-devops-and-gitlab): a row's menu, or the toolbar | Make the change the issue asks for, with its description |
| The editor: **Tools > AI > Hand to Agent…** or the Command Palette | The `TODO` on the caret's line |

Nothing starts yet: read the prompt, change what you want, then **Start**. Select several rows to hand them over together. Each is a task of its own, listed beside the prompt, where `Delete` leaves the selected one out; **Start 3 Tasks** starts them all, with the same agent and branch. You can hand over more while the form is open, up to 20 at once. The merge's suggested message is then the `TODO`, the test or the issue's title and number, not the whole prompt.

An issue's description is somebody else's text, and the prompt tells the agent so. Read it before you start the task, above all in a public repository. Secrets are replaced, a long text is shortened, and a `TODO` in a file excluded from AI isn't handed over. The descriptions come from GitHub, GitLab and Azure DevOps (for a bug, its reproduction steps).

[Send to Agent](#send-to-agent) is the other way round: it brings a problem to the agent you're talking to, in your own folder.

**Following it.** The list says where each task is, and the status bar how many agents work and wait for you:

| State | Meaning |
|---|---|
| Queued | Waits for its turn: at most 3 tasks work at once (`ai.tasks.maxRunning`) |
| Working | Its agent is at work |
| Waiting for you | It asks for a permission or an answer: answer in its console |
| Ready | The agent is done, and its changes are for you to review |
| Failed | The CLI ended with an error, which its console shows |
| Stopped | You stopped it, or the IDE was closed. **Resume** goes on with its conversation, where the CLI can |

The selected task shows its console, where you can also write to the agent, and the files it changed: double-click a file for its diff against the commit the task started from. When a task needs you, fails or is ready while you're elsewhere, a notification says so, and **Show** goes to it. Claude reports its state by itself; for the other CLIs a task stays **Working** until the CLI ends or you choose **Mark as Ready**.

**Open in New Window** opens the task's folder in a window of its own, to build, run, test or debug what the agent did.

**Finishing it:**

- **Merge…** brings the work to your current branch as one commit, whose message is suggested and yours to edit. The task's folder and branch are then deleted, unless you clear the check box. If the same lines changed on your branch, the window lists the files that conflict before anything is touched: **Ask Claude to Resolve Them** (or your task's agent) has the agent merge your branch into the task, and **Merge and Resolve Here** leaves the conflicts to you, in Git Changes and the merge editor. Commit or unstage your staged changes first: a merge would take them in. If a file the work changes has uncommitted changes of yours, the merge stops before it touches anything and names the files: commit or stash them, then merge again.
- **Create Pull Request…** opens the [pull request](git.md) form for the task's branch, and pushes the branch when you create it.
- **Discard…** deletes the folder, the branch and everything the agent did there, after asking.

> **Each task is an external agent's own CLI: it uses its own provider and data policy, and changes files and runs commands itself, asking you in its console.** It runs only where AI Console may: AI assistance on, the agent in your user settings, a trusted folder.

**Limits.** A task's agent doesn't get [the IDE's tools](#the-ides-tools), which act on the folder open in the window. Its turns aren't in [Agent Changes](#agent-changes): the task's changes are in its own list, and its prompts are in [Agent History](#agent-history). Tasks don't run in remote windows (WSL, SSH, containers). Each folder needs its own restore and build, which takes disk space and time.

## See what an agent is doing

While an agent works, in [AI Console](#ai-console) or in AI Chat, the IDE shows what it does:

- **Its files.** In Solution Explorer and on the document tabs, an eye marks a file the agent has read in this turn and a pencil one it has changed. A collapsed folder or project has the mark of what's inside it. The marks go when the turn ends; what it changed is then in [Agent Changes](#agent-changes).
- **The lines it changes** light up for a moment in the editors you have open, and in a file Follow Agent opens.
- **Follow Agent** (the eye button in AI Console and AI Chat, **Tools > AI > Follow Agent**, or `ai.followAgent`; off by default) opens the file the agent reads or changes in the preview tab, at the line it's on, with the lines it changed lit: those changed since you last saw the file, or since the turn began. (With Agent Changes off, a file you haven't seen in this turn opens at the line the agent says, with nothing lit.) Your keyboard stays in the console. While you type or click in an editor it leaves the editors alone, until five seconds after.
- **Its plan**: the agent's plan or to-do list, with what's done and what it's on, beside the terminal in AI Console (when the window is wide enough) and above the prompt in AI Chat. It shows when the agent keeps one; Claude's newer models often work without a to-do list.
- **The status bar** names each running agent and what it does (*Claude: reading Program.cs*), and says *Claude is waiting for you* when it asks for a permission or an answer. Click it, or use **AI: Show the Running Agent** in the Command Palette, to go to its console or chat.

How much is known depends on the agent. Claude in AI Console says each step through hooks that Codalus gives it for that run only: they send the IDE paths, commands (with secrets replaced) and the to-do list, never a file's text, and Claude doesn't wait for them. Agents in AI Chat report their steps themselves. The other CLIs in AI Console report nothing: the files they change are marked a moment later, in a Git repository with Agent Changes on, and the files they read only when they use [the IDE's tools](#the-ides-tools).

## Agent rules

Agents read a project's rules from files in the repository: `AGENTS.md` (Codex, GitHub Copilot, Grok Build, OpenCode, goose, and Claude where it has no file of its own), `CLAUDE.md`, `CLAUDE.local.md` and `.claude/rules` (Claude, and Grok Build too), `GEMINI.md` (Gemini CLI), and `.github/copilot-instructions.md` and `.github/instructions` (GitHub Copilot). Codalus lists them, checks them and writes the first one. None of this needs AI assistance to be on, and nothing is sent anywhere.

**The Agent Rules node** in Solution Explorer, after the solution, lists every such file of the repository (or of the solution's folder, outside one), nested ones too. It shows while there are any.

**Generate Agent Rules (AGENTS.md)** (**Tools > AI**, the solution's and the node's context menus, or the palette) writes an `AGENTS.md` from what the IDE knows of the solution and opens it for you to check, not saved yet (the checks below already run on it):

- the commands to build, test, run and format, and `package.json`'s scripts;
- the projects, with what each is;
- the conventions of `.editorconfig`, `Directory.Build.props` and `Directory.Packages.props`: indentation, namespaces, nullable, warnings as errors, analyzers, central package versions.

Write what the code doesn't show under **Rules**, and save it. An `AGENTS.md` that's there already is only opened, never changed.

**One source for every agent.** Once `AGENTS.md` is saved, Codalus offers to import it where an agent wouldn't read it by itself: a line `@AGENTS.md` at the top of your `CLAUDE.md`, and a `GEMINI.md` when you have connected Gemini CLI. **Tools > AI > Import AGENTS.md Where Needed** does the same at any time.

**Refine Agent Rules with an Agent** (offered after saving, with a CLI connected to [AI Console](#ai-console)) types a request about `AGENTS.md` into the console, for you to change and send with `Enter`. The agent then reads the code and adds what the solution doesn't say; its changes are in [Agent Changes](#agent-changes) like any others.

**Problems in the rules** show in the editor and the Error List as you type, since an agent believes what it's told:

| Code | What it says |
|---|---|
| `AGR001` | A link's file doesn't exist |
| `AGR002` | An `@path` import's file doesn't exist |
| `AGR003` | A path in backticks doesn't exist, though its first folder does (a message: it may be one to make) |
| `AGR004` | A command names a project, solution, script or npm script that doesn't exist |
| `AGR005` | Claude reads this file instead of the `AGENTS.md` beside it |

What isn't clearly a path of the repository (a branch, a pattern, a placeholder) is left alone. `ai.rules.check` turns the checks off.

An agent reads the rules that hold for a file through the IDE's tool `get_project_rules`, without the files you [exclude from AI](#what-is-never-sent).

Not supported yet: Agent Rules in remote windows. Other tools' rules files (Cursor's, Windsurf's) aren't listed.

## Agent Changes

Agent Changes records what each agent turn changed, so you can review it change by change, keep or undo each one, and go back to before any turn. A turn is one prompt and the work the agent does to answer it: in [AI Console](#ai-console), and in AI Chat with an external agent or in [agent mode](#agent-mode). **Tools > AI > Agent Changes** lists the turns, newest first, each with its agent, prompt, time and the files it changed; a turn still running says *working…*.

**Reviewing a turn.** Double-click a file (or select it and press `Enter`) to open its changes: a diff of the file before the turn and as the agent left it. Each change has **Keep** and **Undo** in its margin, on its context menu and for the selected lines, and **Keep File** and **Undo File** are on the diff's toolbar. A kept change stays in the file and leaves the review; an undone change leaves the file. **Keep** and **Undo** on the window's toolbar act on the selected file, or on every file of the selected turn. A reviewed file is greyed.

**In the editor.** A file with changes still to review shows them where they are: a purple mark beside each change in the editor's margin, over the Git marks, and a bar over the text that says which agent changed the file and how many changes are left. Click a mark (or put the caret on the change and use **Peek Agent Change** in the Command Palette) to open the change under its line with **Keep Lines** and **Undo Lines**, for the change or the selected lines. The bar has the previous and next change, **Keep All**, **Undo All** and **Review**, which opens the file's diff. In the Command Palette they are **Next Agent Change**, **Previous Agent Change**, **Keep All Agent Changes in File** and **Undo All Agent Changes in File**. The marks follow your edits, and a line you rewrote since is yours, not marked. A file changed by several turns shows the newest turn's changes first, then the one before once those are reviewed.

**Undo keeps your own edits.** Undo merges three ways: what the agent left, the file as it is now (your unsaved edits included), and what it was before. Your later edits to the same file stay. When they overlap the agent's change, the merge editor opens with the version before the turn (incoming) and yours (current) side by side; closing it gives up and changes nothing. A file that can't be merged line by line (one that isn't UTF-8 text, or that one side created or deleted) asks whether to put it back whole. A file open in an editor changes in the editor, as one step **Edit > Undo** takes back, and is saved if it had no unsaved changes.

**Rewind.** **Rewind** puts every file the agents changed since the selected turn back to how it was before it, merging your own edits in the same way, after asking. The rewind is listed as a turn of its own, so it can be undone or rewound too. It waits while a turn is running.

**How turns are seen.** Claude's CLI says when a turn begins and ends (its hooks, given for that run only), and Codex's when one ends; for the other CLIs a turn begins when you press `Enter` on a prompt in the console and ends at the next prompt or when the CLI exits, so your own edits in between count in it. In AI Chat a turn is one answer. A turn that changed nothing isn't listed.

**Where it's kept.** Each turn's checkpoints, before and after it, are kept in a Git folder of Codalus's own in your state folder, never in your repository: nothing shows in your history, branches or stashes. Build output (`bin/`, `obj/`, `.vs/`, `node_modules/`, `TestResults/`), files your `.gitignore` ignores, files that hold secrets by their name and `ai.exclude`'s files aren't in them ([What is never sent](#what-is-never-sent)). Turns are kept 30 days (`ai.turns.keepDays`), and the oldest go first when a workspace's checkpoints pass 1,024 MB (`ai.turns.maxSizeMB`). **Clear** (the window's toolbar) forgets every turn and deletes its checkpoints, after asking. Turn it off with **Agent Changes** (`ai.turns.enabled`) in **Tools > Options > AI**.

**Where it works.** Where agents can run: AI assistance on, a trusted folder, not a remote window. The window says why when it doesn't.

Not supported yet: Agent Changes in remote windows, and rewinding the conversation (only the files go back).

## Agent History

**Agent History** (from 1.8; **View > Other Windows > Agent History**, also **Tools > AI** and the Command Palette) keeps what you asked agents and what they did, after the console is closed, so you can find out weeks later why a line is the way it is. It has the sessions of [AI Console](#ai-console), of AI Chat's external agents and [agent mode](#agent-mode), and of the [Agents window](#agents-several-tasks-at-once)'s tasks, for the folder or solution you have open.

**A session** is one conversation. Select one to see each prompt with the files it changed and its steps (the files the agent read and changed, the commands it ran), and below them the commits that have its changes. A check mark in the list says that a commit does. **Search** finds sessions by the words of a prompt, a file or a command.

- **Enter** or a double-click on a file opens what that prompt changed in it, before and after; on a commit, the [commit's details](git.md#history); on the steps, the steps. `Shift+F10` or a right-click also has **Open File** and **Copy**.
- **Resume** goes on with the conversation in AI Console, for the CLIs that can (Claude and Grok Build).
- **Delete Session** (`Delete`) and **Delete All Sessions…** ask first. Your files and commits stay as they are.

**From a line or a commit to its prompt:**

- [Blame](git.md#in-the-editor) shows an agent icon on the lines an agent wrote. The tooltip has the prompt, and a click opens it.
- **Show Agent Session for Line** (right-click in the editor > Git, or the Command Palette) does it for the caret's line, committed or not.
- A commit's details list its **Agent Sessions** beside its message.

**How a commit is linked.** Codalus compares the lines a commit adds with the lines agents wrote, whoever commits: you in the IDE or in a terminal, or the agent. The link is kept on this computer only and nothing is added to the commit. It's found again after an amend or a rebase. To have the session named in the commit itself, turn on **Agent History: Name the Session in Commit Messages** (`ai.history.commitLine`): commits you make in the IDE that have an agent's changes get a line such as `Agent-Session: 7f3a19c2b4d0 (Claude)`, which everybody who reads the history sees.

**What is kept.** The prompts, the steps and the text of the changed files before and after each prompt; never the agent's own words. Secrets are replaced with `[redacted]` in prompts and commands, and files that are [never sent](#what-is-never-sent) aren't kept. Everything is in your own state folder on this computer, not in your repository. A session stays as long as a commit has its changes; the others are deleted after 90 days (`ai.history.keepDays`). Turn it off with **Agent History** (`ai.history.enabled`) in **Tools > Options > AI**.

**Limits.** The changed files come from [Agent Changes](#agent-changes), so with that turned off a session has its prompts and steps, but no files and no commits (a task of the Agents window has them either way). At most 200 files are kept for a prompt, and no text over 1 MB. A CLI that doesn't report its steps, any but Claude's, shows fewer of them. A prompt still running when you close the IDE isn't kept. Codalus can't resume a task's session from here: use the Agents window. Remote windows (WSL, SSH, containers) keep no sessions.

## What is never sent

AI assistance has one gate that every request goes through:
- **Files your repository ignores**: whatever `.gitignore` (the repository's, nested ones, and `.git/info/exclude`) excludes.
- **Files a `.codalusignore` excludes**: same syntax as `.gitignore`, at the workspace's root or in any folder below. Use it for files that are in the repository but shouldn't reach a model.
- **Files named in the `ai.exclude` setting**: `.gitignore` patterns relative to the workspace, for example `secrets/` or `**/*.local.json`.
- **Files that hold secrets by their name**: `.env` and `.env.*`, `*.pfx`, `*.p12`, `*.key`, `*.pem`, SSH keys (`id_rsa`…), `secrets.json`, `*.snk`, `*.publishsettings`, `.npmrc`, `.netrc`, `.git-credentials`, `*.keystore`, `*.jks`.
- **Secrets inside what is sent**: private key blocks, token shapes (GitHub, GitLab, OpenAI, Anthropic, AWS, Slack, Google, JSON web tokens), and the values of password, secret, token and key settings and connection-string parts are replaced with `[redacted]`. This is pattern matching, so it can miss a secret in an unusual shape: keep such files out with `.codalusignore` or `ai.exclude`.
- **Files of a folder you haven't trusted** (restricted mode): chat works with what you type, the Error List and the build output only.

**Size.** Up to 120,000 characters of context go with a question (`ai.chat.maxContextCharacters`). A longer file is cut, and the chat says so.

**The request log.** **Tools > AI > Show AI Request Log** (or **Request Log** in AI Chat) opens the *AI* Output channel: each request's time, provider, model and size, which context went with it and which didn't, the redactions, and the tokens the provider reported. It lists names, never the content, and it stays on your machine. To read what an AI action sent, word for word, open [AI Requests](#see-the-prompt-and-the-reply).

## Turning it off

- **Everywhere:** turn off **Enable AI Assistance** (`ai.enabled`) in **Tools > Options > AI**.
- **For one workspace:** **Tools > AI > Turn AI Off or On for This Workspace** writes `"ai.enabled": false` to the workspace's `.codalus/settings.json`. Commit it to keep AI off for everyone who opens the repository. A workspace's settings can turn AI off, never on: a repository you clone can't turn it on for you.

## Settings

| Setting | Default | What it does |
|---|---|---|
| `ai.enabled` | `false` | AI assistance on or off (a workspace can only turn it off) |
| `ai.provider` | empty | The provider: `openai`, `ollama`, `anthropic`, or a plugin's |
| `ai.model` | empty | The model; empty is the provider's first |
| `ai.exclude` | `[]` | `.gitignore` patterns of files never sent |
| `ai.chat.maxContextCharacters` | `120000` | The most context sent with a question |
| `ai.completions.enabled` | `false` | Inline suggestions |
| `ai.completions.model` | empty | Their model; empty is the chat's |
| `ai.completions.delayMilliseconds` | `400` | The pause before a suggestion is asked for (1,000 with an external agent, unless set) |
| `ai.nextEdit.enabled` | `false` | Next edit suggestions |
| `ai.agent.maxSteps` | `25` | The most tool calls agent mode makes for one question |
| `ai.agent.commandTimeoutSeconds` | `120` | How long an allowed command may run |
| `ai.agent.ideActions` | `allow` | How the agents' IDE actions are approved: `allow`, `askOncePerSession` or `ask` (user settings only) |
| `ai.chat.density` | `compact` | `compact` folds each answer's steps into a line; `detailed` shows every step |
| `ai.mcp.servers` | `{}` | MCP servers whose tools agent mode may use (user settings only) |
| `ai.mcpServer.enabled` | `false` | Let `codalus mcp` reach the IDE's tools (external agents' own pipes don't need it) |
| `ai.agents` | `{}` | External ACP agents AI Chat can run: `{ "name": { "command", "args", "env", "secretEnv", "unsetEnv", "choices", "suggestions", "console" } }` (user settings only; **AI: Connect to an Agent…** writes it, AI Chat's pickers write `choices` and `suggestions.model`, and `console` names the agent's own CLI for AI Console) |
| `ai.chat.agent` | `""` | Who answers in AI Chat, and in the AI features: empty for the built-in assistant (your provider), or an agent of `ai.agents` (the picker writes it) |
| `ai.console.agent` | `""` | The agent whose CLI a new AI Console starts (AI Console writes it) |
| `ai.followAgent` | `false` | [Follow Agent](#see-what-an-agent-is-doing): open the file a running agent reads or changes (user settings only) |
| `ai.rules.check` | `true` | [Agent rules](#agent-rules): show what they name and isn't there in the editor and the Error List |
| `ai.tasks.maxRunning` | `3` | How many tasks of the [Agents window](#agents-several-tasks-at-once) work at the same time; the others wait in the queue |
| `ai.turns.enabled` | `true` | [Agent Changes](#agent-changes): a checkpoint before and after each agent turn |
| `ai.turns.keepDays` | `30` | How many days a turn and its checkpoints are kept (user settings only) |
| `ai.turns.maxSizeMB` | `1024` | The most disk space a workspace's checkpoints take; past it the oldest turns go first (user settings only) |
| `ai.history.enabled` | `true` | [Agent History](#agent-history): keep each agent session, its prompts, steps and changes, on this computer |
| `ai.history.keepDays` | `90` | How many days a session is kept when no commit has its changes |
| `ai.history.commitLine` | `false` | Name the agent sessions in the message of the commits you make in the IDE |
| `ai.openai.endpoint` | `https://api.openai.com/v1` | The OpenAI-compatible server |
| `ai.ollama.endpoint` | `http://localhost:11434/v1` | Ollama's address |
| `ai.anthropic.endpoint` | `https://api.anthropic.com` | Anthropic's API, or a gateway |
| `ai.anthropic.maxOutputTokens` | `16000` | The longest answer from Anthropic |

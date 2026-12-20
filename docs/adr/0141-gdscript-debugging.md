# 0141. GDScript debugging, the live scene tree, Hot Reload and tests over Godot's remote debugger protocol

- **Status:** accepted (2026-12-20; the maintainer's answers, D69: a game with C# and GDScript is debugged in both, always, in one session; four pull requests, M77a to M77d)
- **Date:** 2026-12-20
- **Deciders:** maintainer
- **Builds on:** ADR 0121 (Godot games and the GDScript host), ADR 0027 (a web app's server and page in one session), ADR 0140 (workloads)

## Context

M71 (ADR 0121) runs a Godot game with the Godot the user installed and debugs its C#: Godot loads CoreCLR for the game's assembly, and the .NET debugger attaches to it. A game's GDScript ran without a debugger: `F5` on a GDScript-only game said so and ran it.

Godot's editor debugs GDScript through its **remote debugger**: the editor listens on a TCP port, the game connects to it when it starts with `--remote-debug tcp://host:port`, and the two exchange messages. Each message is a 4-byte little-endian length and a Variant (Godot's own binary encoding) holding `[name, thread id, data]`. The game sends `debug_enter` when a thread stops (a breakpoint, a step, a script error), then answers the editor's `get_stack_dump`, `get_stack_frame_vars`, `evaluate`, `step`, `next`, `out` and `continue` from a loop on the stopped thread; breakpoints are `breakpoint [res path, line, set]`, and `--breakpoints res://a.gd:12,…` sets them before the first frame. The scene debugger's messages (`scene:inspect_object`, `scene:set_object_property`) work inside the stop too. None of this is a documented contract: it is the editor's, read from Godot 4.8's source (`core/debugger/`, `scene/debugger/`, `modules/gdscript/`).

## Decision

**GDScript's debugger is a debug adapter in the GDScript host.** `codalus-gdscripthost --dap --port <n>` listens on `127.0.0.1:<n>` for one game and serves the Debug Adapter Protocol on its standard streams (the Mono adapter's `DapServer`, shared). It is in the Godot workload with the language server; nothing new is installed.

- **The protocol** (`Debugging/GodotVariant.cs`, `GodotDebugPeer.cs`): the Variant encoding of Godot 4 (every type, packed arrays, typed containers, the newer `NodePath` form, objects as ids), the framing, at most 8 MiB a message.
- **The session** (`GodotDebugSession.cs`): a stop is the thread `debug_enter` names; Godot's breakpoints and steps send it with the text "Breakpoint" and can go on, a script error can't and is an exception stop with its message. Frames come from `get_stack_dump`, their `res://` paths turned into the game's files. Each frame has Locals, Members and Globals, read once per frame; an object's children are the scene debugger's inspection of it (its script's members first, then its constants and its properties, groups left out). Evaluate is Godot's (`evaluate [expression, frame]`). A member or an object's property can be changed (`scene:set_object_property`); a local can't, as in Godot's editor. Breakpoints in the game's `.gd` files are Godot's, with the session's own conditions, hit counts and log points (`AppliesBreakpointBehaviors` is false); other files' are unverified.
- **Launch** starts Godot itself, its output the Debug Console's; **attach** waits for a game another debugger started, and the game's end is that debugger's.

**A Godot game under the debugger** (`LaunchPlan.Godot`, set by `RunService.GodotPlanAsync`): `DebugService` picks a free loopback port, starts GDScript's debugger on it before the game (Godot tries to connect for about 3 seconds, then runs without it), and starts Godot with `--remote-debug` and the game's enabled GDScript breakpoints in `--breakpoints`, so those in `_ready` are hit.

- **A game with C#** is the .NET debugger's launch, as before, wrapped in a group of two (`CompoundDebugAdapter` with `GroupSlots`, as a web app's server and page are, ADR 0027): once the .NET side is configured, GDScript's debugger joins with an attach, the session's breakpoints are replayed to it, and both languages' stops, threads and frames are the session's. The game's exit, which the .NET debugger reports, ends the group.
- **A game without C#** is GDScript's debugger's own launch. `F5` on a GDScript-only game debugs it now; the Godot workload is asked for first when it isn't here.
- Without the GDScript host (a build without it, the workload not downloaded), a game with C# is debugged as before and the Debug Console says GDScript isn't; a game without C# can't start under the debugger and says where to get the workload.

**The running game's scene tree and Hot Reload (M77b)** come from the same connection: GDScript's debugger is the game's live agent, so a game in C#, in GDScript or in both has them while it's debugged.

- The shell opens a live session that waits for its agent (`LiveSession.Listen`) and gives its port and token to the adapter (`livePort`, `liveToken`); the adapter connects to it once the game has connected, and answers the Live Visual Tree's line protocol (the one the Avalonia, WPF, MAUI and Windows agents speak) from Godot's scene debugger: the tree from `scene:request_scene_tree`, a node's properties from `scene:inspect_object` (its script's members and constants first, under its script's file), changes through `scene:set_object_property` with the text read as a GDScript value of the property's type, the selection shown with `scene:inspect_objects`, picking through `scene:runtime_node_select_*`, and a node's scene and path in it for **Go to Scene** (the Live Visual Tree's Go to XAML, renamed for a game).
- **Hot Reload on save** is the agent's `reload`: a `.gd` file with Godot's `reload_scripts` (a script that doesn't parse isn't sent, since Godot stops the game at a parse error and keeps the old code anyway; the status bar says where the error is); a resource or shader with `scene:reload_cached_files`; a scene with `scene:reload_cached_files` for later instances, and for the instances running now, the differences between the text the game loaded and the saved text sent as Godot's live-edit messages (`scene:live_*`, as Godot's editor does for a scene it plays). What live editing can't do (the scene's root, a node's type, a property back to its default, an embedded resource, a signal connection) is a warning in the Error List with an offer to restart. `debug.hotReload` turns it off; C# keeps .NET's Hot Reload while debugging, so a game's two languages apply together on save.
- It is only for a debugged game: `Ctrl+F5` runs the game without GDScript's debugger, and Start with Hot Reload still says it isn't available (Godot runs the game, not `dotnet watch`).

**Tests (M77c).** A game's GdUnit4 and GUT tests are found by the GDScript host in the source (`codalus/godotTests`: a script whose base chain reaches `GdUnitTestSuite` or `GutTest`, its `test_` functions), so they show before Godot runs and follow a save. A built-in test controller in the Workbench, not a plugin, runs them: the plugin API's debugger starts only .NET programs, and Debug Test needs GDScript's. Each framework's own command-line runner runs in headless Godot (`GdUnitCmdTool.gd`, `gut_cmdln.gd`), once per framework and game, with the picked suites and tests; the JUnit XML it writes gives the results (GdUnit4's `res://…:line`, GUT's "at line N"), a parameterized GdUnit4 test's cases folded into one. Debug runs the same plan under this adapter. The framework is the game's, in `addons`: Codalus installs none.

## Consequences

- One `F5` debugs both languages of a game, with the same breakpoints, Call Stack, Threads, Locals, Watch and Immediate windows.
- Godot's protocol can change in a minor release: the host follows Godot 4.x, as its GDScript port does (D63); the tests run the real Godot `eng/get-godot.sh` gets.
- The live scene tree and Hot Reload (M77b) and Debug Test for GdUnit4 and GUT (M77c) reuse this adapter's connection to the game.
- Godot's tests depend on their frameworks' command lines and JUnit files: GdUnit4 7 and GUT 9 are what the recorded results come from, and a framework that changes its report changes what the Test Explorer reads.
- A scene's live edits are computed from the scene files, not read back from the game: a node the game's code moved or renamed since it loaded isn't found, and Godot ignores the edit (the Error List shows what couldn't be applied only for what the files say).

## Alternatives considered

- **Godot's editor's own debug adapter** (Godot 4's editor serves DAP, on port 6006 by default, for other editors): it needs Godot's editor running with the project open, beside the IDE, and it debugs GDScript only; a game with C# would be two debuggers on one process with nothing joining them.
- **GDScript debugging only for games without C#**: the maintainer's answer was both, always (D69).

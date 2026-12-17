---
name: qa
description: The QA pass on a feature or a change users can see, before calling it done: look at it in the running app, use it as a user would, try to break it, and judge the experience. Use after implementing a new feature, a new or changed window, document, dialog, command, setting or workflow, a UI fix, or a plugin API surface the IDE draws, before pushing or opening its pull request; also when asked to "QA", "test it by hand", "try it out", "dogfood" or "check how it looks". Not for a change no user can see (a refactor, a test, CI), unless it touched a view.
---

Tests prove what you thought of. QA finds what you didn't: the button that sits 3 px lower than its neighbors, the
dialog that loses its text in German, the command nobody finds, the error that says what broke but not what to do, the
second click that runs it twice. A feature isn't done until it has been seen, used and attacked in the real app, and
what that found is fixed.

Do the pass as a user who has never seen the feature and doesn't know its code: start from the menus, not from the
command's id.

## 0. Run the real app

On Linux (this container, WSL, a Linux machine), `eng/qa.sh` runs the IDE on a virtual display and gives you one
action per call and a screenshot to look at:

```bash
dotnet build src/Codalus.Shell
bash eng/qa.sh start samples/Testing                 # a copy of the fixture, trusted and opened; prints the start shot
bash eng/qa.sh key ctrl+shift+p                       # one action per call
bash eng/qa.sh type "run all tests"
bash eng/qa.sh shot palette                           # prints .work/qa/shots/palette.png: Read it
bash eng/qa.sh click 412 230                          # screen pixels, as in the shot
bash eng/qa.sh log                                    # the app's output and the IDE's log
bash eng/qa.sh stop
```

`bash eng/qa.sh` with no command lists the rest (`hover` for tooltips, `drag`, `scroll`, `resize`, `--theme`,
`--locale`, `--scale`, `--first-run`, `--setting`, `--keep`, and `--plugin-dir` for a plugin you're working on, loaded from its build folder). Read every shot you take, at full size; crop to look closer at a
detail (`ffmpeg -i in.png -vf crop=w:h:x:y out.png`). Use a fixture from `samples/` that has what the feature needs, or
make a small one in the session's folder: never the maintainer's own projects, whose names must not reach a screenshot,
a commit or a pull request (CLAUDE.md).

On Windows or macOS, run the app yourself (`dotnet run --project src/Codalus.Shell -- --user-data-dir .work/qa-ud`)
and look at it with the tools you have there. A surface the smoke test's gallery photographs can also be checked in
every theme from its pictures (`docs/ui-guidelines.md`, The gallery). Where you can't run the app on a platform the
feature depends on, say so: that part of the pass is open, not passed.

## 1. Look at it

Take a shot of every state the feature has and look at each one before you use it further:

- **Its states**: empty, loading, with data, with a lot of data (a long list, a deep tree), with long names that must
  trim, and the error state. Each empty and error state names a next step (the checklist).
- **Themes**: at least Harbor Dark, Harbor Light, a High contrast variant and Classic Blue (`--theme`); colors that come
  from a literal instead of a token show up as the one surface that didn't switch.
- **Sizes**: the window narrowed (`resize`) and a tool window at its narrowest (280 px) and widest; text trims with an
  ellipsis and a tooltip, toolbars fold, nothing overlaps or wraps under something else.
- **Scale and language**: `--scale 2`, and `--locale qps-ploc` (the pseudo-language: strings grow by a third and are
  accented, so text cut off and text that isn't localized, still plain English, both show) and one real translation
  (`--locale de`, whose words are long).
- **Against its neighbors**: put it next to an existing surface of the same kind (a tool window next to the Solution
  Explorer, a dialog next to New Project, a page of Options next to another) and compare row heights, padding,
  fonts, icon sizes and colors, button kinds and order, header and empty-state wording. It should look like it was
  always there.

Then go through `docs/ui-guidelines.md`'s checklist line by line for the surfaces it added or changed. `PolishTests` and
`UxPassTests` catch some of it automatically; your eyes catch the rest (alignment, balance, a wrong icon, a color that
is right by token but wrong for its meaning).

## 2. Use it as a user

- **Find it**: from the menus, the command palette (by the words a user would type, not the command's name), a
  context menu where one would be expected, the toolbar, the shortcut shown in its menu item. If you can only reach it
  by knowing it's there, that's a finding.
- **Do the job end to end**, the way the user guide page you wrote says, step by step and literally: where the page
  and the app disagree, one of them is wrong.
- **With the keyboard only**: Tab reaches every control in reading order, focus is visible, Enter and Escape do what a
  dialog's default and cancel buttons do, and focus lands somewhere sensible after each action.
- **Undo and back out**: Cancel, Escape, Ctrl+Z and closing the window or document mid-way leave nothing half done.
- **Live changes**: switch the theme, change the feature's setting and the UI language while it's open; restart the
  IDE (`bash eng/qa.sh start --keep`) and check that what should persist did, and nothing that shouldn't.

## 3. Try to break it

Spend real effort here, as someone who wants it to fail. Pick what applies:

- **Input**: empty, whitespace only, very long, Unicode (accents, CJK, emoji, right-to-left), characters a path or a
  command line treats specially (spaces, quotes, `&`, `$`, `;`, `%`), a name that already exists, a reserved name.
- **Files and paths**: a path with spaces and non-ASCII characters, a very long path, a read-only or locked file, a file
  changed, renamed or deleted on disk while it's open, a folder that isn't trusted, nothing open at all.
- **Timing**: click twice fast, press the shortcut while it's still running, cancel at every stage, start it during a
  build, a restore or a debug session, close the document or the window while it works, resize while it lays out.
- **The machine**: the CLI it needs missing from `PATH` (git, docker, an SDK), a host process that crashes or hangs
  (the supervisor must recover and say so), no network, a slow answer.
- **Scale**: the large fixtures (`dotnet run --project benchmarks/Codalus.Benchmarks.FixtureGen -- all samples`), a
  thousand rows, a huge file: the UI thread must never stall and long work shows progress and can be cancelled.
- **Other ways in**: a remote folder, the plugin API, multiple windows, multi-select, the same action from the menu,
  the palette and the shortcut.

After the session, read `bash eng/qa.sh log` and `.work/qa/ud/logs` (and its `crashes/` folder) for exceptions,
warnings and stalls that the screen didn't show.

## 4. Judge the experience

Ask of every screen and step, and write down what fails:

- **Consistent**: the same words as the menus and the classic IDE (`docs/ui-guidelines.md`: product terms, sentence
  case, title-case command names), the same control for the same job, the same place a user of the classic IDE would
  look, the same behavior as its siblings (a list's Delete, F2, double-click, context menu).
- **Easy**: the default does the right thing with no setup; nothing asks for what the IDE can find out itself; every
  dead end (empty, error, missing tool) says what to do next and offers it as a button or a link; a destructive
  action shows what it will do and can be cancelled.
- **Top quality**: it responds at once (feedback within 100 ms, progress past a second), nothing flickers, jumps or
  reflows as it loads, text is aligned and nothing is cut off, messages are specific ("`dotnet` 8.0.400 doesn't support
  net11.0: install the .NET 11 SDK", not "Build failed"), and nothing looks unfinished. If you would hesitate to put
  the screenshot on the website, it isn't done.

## 5. Fix, prove, look again

- Fix what you found in the same change; a finding that has to wait gets a `TODO(issue)` and goes into the next
  checkpoint summary (CLAUDE.md), and is listed as open in your report.
- A bug QA found gets a test that fails without the fix: a headless UI test in `tests/Codalus.Shell.Tests`, a line in
  `PolishTests` or `UxPassTests` for a kind of layout or keyboard mistake any view could make, or a smoke step
  (`SmokeTest`) when only the shipped app shows it.
- A surface that is new to users gets photographed for review: the gallery for a tool window, document or dialog,
  and the website's screenshots when it's a headline (CLAUDE.md, Website).
- Run the parts of the pass the fix touched again, and take the shots again.

## 6. Report it

In your reply and in the pull request, a **QA** section:

- what you ran it on (platform, themes, languages, scales, window sizes, fixtures), and what you didn't: the other
  platforms are left to the nightly unless they were checked, and say which (CLAUDE.md, Platform validation);
- what you tried, in a line each (the main flow, keyboard only, the attacks from step 3);
- what you found and how each was fixed, or that it's open with its issue;
- the key screenshots, sent to the user (they show only the samples, never the maintainer's projects).

Don't call the pass clean when a step was skipped: name what wasn't done.

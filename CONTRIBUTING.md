# Contributing

Thanks for your interest in Codalus IDE. The MVP (milestones M0–M7) is done, and later work follows the [roadmap](docs/roadmap.md). These guidelines describe how changes get in.

## Ground rules

- **License.** Contributions are accepted under the MIT license. You certify that you have the right to submit them (the [Developer Certificate of Origin](https://developercertificate.org/)); sign off your commits with `git commit -s`. The rule is for outside contributions: the maintainer's own commits don't carry a sign-off (the maintainer's choice of 2026-11-27).
- **Dependencies.** Every new dependency must use an OSI-approved license compatible with MIT. Check the license before adding a package, and record it in `THIRD-PARTY-NOTICES.md` in the same change. If a license is ambiguous, ask in the issue before opening a pull request.
- **No Microsoft-proprietary components.** That rules out vsdbg, the C# Dev Kit, and the classic IDE's branding or logos in the product. Windows-only UI technologies (WinForms, WPF, WinUI) are out of scope.
- **No telemetry that is on by default.** Crash reports stay on the user's machine and are opt-in. A process the IDE starts for itself (a host, `dotnet watch`, a build) goes through `ToolTelemetry` (`Codalus.Platform`, ADR 0098), so the tools' own telemetry is off; analyzer [CDL0009](#cdl0009) fails the build on a new process start that doesn't, unless it says why.
- **Performance budgets are enforced** (`benchmarks/budgets.json`, ADR 0002). A change that regresses a budget needs a justification in its description.
- **Conduct.** Everyone taking part follows the [Code of Conduct](CODE_OF_CONDUCT.md). Report security problems privately, as described in [SECURITY.md](SECURITY.md).

## Workflow

1. Open an issue first for anything bigger than a small fix, so the approach can be agreed on before you write code.
2. For significant decisions, write an ADR (`docs/adr/NNNN-title.md`, from `0000-template.md`) before the code.
3. Fork, branch, and open a pull request against `develop`. CI builds and tests on Windows, macOS and Linux for every pull request; it must be green.
4. Keep changes covered by tests: unit tests, integration tests against the `samples/` fixtures, and headless UI tests where the UI stack allows them.
5. Never block the UI thread. All I/O and analysis is asynchronous and cancellable, and long operations report progress.
6. No silent stubs. If you defer something, leave a `TODO(issue)` that names the tracking issue.
7. The plugin API (`Codalus.Plugins.Abstractions`) is a public contract: changes follow the versioning policy of ADR 0003 and ADR 0058 and go into the changelog in `docs/plugins.md`.

## Building

See the README and `CLAUDE.md` for commands. `eng/get-netcoredbg.sh` fetches the debugger for the debugging tests, and git must be on the `PATH` for the Git tests.

The scripts in `eng/` turn off the telemetry of the tools a build runs (`eng/telemetry-optout.sh`: the .NET SDK's, Avalonia's build task's, Microsoft.Testing.Platform's and `dotnet-svcutil`'s). For a build outside them, set the same variables first:

```bash
. eng/telemetry-optout.sh
```

On Windows (PowerShell): `$env:DOTNET_CLI_TELEMETRY_OPTOUT=1; $env:AVALONIA_TELEMETRY_OPTOUT=1; $env:TESTINGPLATFORM_TELEMETRY_OPTOUT=1; $env:DOTNET_SVCUTIL_TELEMETRY_OPTOUT=1`.

## Code style

`.editorconfig` is authoritative, and builds treat warnings as errors. C# uses file-scoped namespaces, `_camelCase` private fields, `s_camelCase` private statics, and `CancellationToken` on every async API. The shell must stay Native-AOT clean: use compiled bindings and source-generated JSON.

## Architecture rules

Some of `CLAUDE.md`'s architecture rules are Roslyn analyzers (`src/Codalus.Analyzers`, ADR 0139): every C# project under `src/` and `tests/` gets them through `Directory.Build.props`, in the build (where warnings are errors) and in the editor. Most hold in `src/` only; CDL0001 and CDL0008 hold in `tests/` too.

Code that breaks a rule on purpose says why where it does, with `[SuppressMessage("Codalus.Architecture", "CDL000N", Justification = "…")]` on the method (not on a `partial` type, which would cover its other files): a reviewer reads the reason next to the code. Don't add the rule to `NoWarn` or an `.editorconfig`.

### CDL0001

**End a process tree with `ProcessTree.Kill`.** `Process.Kill(entireProcessTree: true)` (or any value that may be `true`) outside `ProcessTree`. On macOS .NET's own walk reads every process's task information and blocks for minutes while ReportCrash holds a crashed process's. Call `ProcessTree.Kill(process)` (`Codalus.Platform`). Holds in `tests/` too.

### CDL0002

**Never block the UI thread.** In code that runs on the UI thread (a view or a control, a view model, `ShellHost`, or a type nested in one): a task's `Result`, `Wait()`, `Task.WaitAll`/`WaitAny`, `GetAwaiter().GetResult()` and `Thread.Sleep`; and an `async void` method that isn't an event handler (`(object sender, …)`) or an override. Await instead, or run the work in `Task.Run`; a fire-and-forget call is `_ = DoAsync()`. Not reported: a function handed to `Task.Run`, `Task.Factory.StartNew`, the thread pool, a thread or `ContinueWith`, and the result of a task the method already awaited or checked (`IsCompleted`…). The rule doesn't follow calls: a helper elsewhere that waits isn't seen, and neither is an `async` lambda passed as an `Action`.

### CDL0003

**Workbench events reach views through `Ui.Post`.** A handler of a `Codalus.Workbench` event (raised on any thread) that touches an Avalonia object (one of Avalonia's own members on a control, a window or a visual) outside a function handed to `Ui.Post`, `Ui.RunAsync` or the dispatcher. The handler is the lambda subscribed with `+=` or a method of the same project; what it calls isn't followed, and a view model's properties that a binding reads aren't Avalonia's. Wrap the handler's body in `Ui.Post(() => …)`.

### CDL0004

**UI text is localized.** A string literal with a letter that reaches the screen from code: a control's `Text`, `Header`, `Content`, `Title`, `Watermark` or `PlaceholderText`, `ToolTip.SetTip`, `AutomationProperties.SetName`, a notification's message and buttons (`NotificationService.Info`, `Warning`, `Error`, `Show`), the status bar's `ShowMessage`; through `?:`, `??`, `+`, interpolation and `string.Format`. Take the text from `Localizer.Get` or `Localizer.Format` with its key and its English ([Translating](docs/translating.md)). A value that's the same in every language (SQL's `NULL`, a key name in a format) is a `[SuppressMessage]` with that reason. Views' XAML is `LocalizationCatalogTests`' scan.

### CDL0005

**The shell stays Native-AOT clean.** In an assembly that is `IsAotCompatible` or `PublishAot`: `Type.GetType(string)`, member lookups by name (`GetMethod`, `GetProperty`, `GetField`, `GetMembers`, `InvokeMember`…), `Activator.CreateInstance` but its generic parameterless form, and `Assembly.Load*`. The trimmer can't keep what these name at run time. Use compiled bindings, a registry of types, source-generated JSON, or `[DynamicallyAccessedMembers]` where a type is known at compile time.

### CDL0006

**Secrets go only to the OS credential store through `SecretStorage`.** The stores' native functions (the Credential Manager's `Cred*`, the Security framework's, libsecret's) imported outside `Codalus.Platform.Credentials`; that namespace's types used outside `SecretStorage` (the composition root's `new SecretStorage(CredentialStore.Create())` is the exception); a value named as a secret (`password`, `token`, `secret`, `apiKey`, `privateKey`) written to a file with `File.Write*` or `File.Append*`. Keep secrets in `SecretStorage`, and settings without them.

### CDL0007

**Only `AiService` sends workspace content to a model.** `LanguageModelService.ChatAsync` outside `AiService`, and a plugin provider's `LanguageModelProvider.ChatAsync` outside the plugin host's transport. `AiService` applies the exclusions, the redaction, the preview and the approvals first: ask it. External agents over ACP call their own provider (ADR 0079, 0095, 0097) and aren't these calls.

### CDL0008

**Never run managed code in a forked child.** `fork`, `vfork` or `forkpty` imported with `[DllImport]` or `[LibraryImport]`. A forked child of a .NET process has one thread and the runtime's locks as the other threads left them. Start processes with `posix_spawn` (the terminal uses `openpty` and `posix_spawn`). Holds in `tests/` too.

### CDL0009

**Processes the IDE starts get the tools' telemetry opt-outs.** A file that starts a process (`new ProcessStartInfo`, `new ProcessLaunchInfo`, `ProcessLaunchInfo.FromPath`, `new PtyStartInfo`) and applies none of the opt-outs: `ToolTelemetry`, `ProcessLaunchInfo.Host` or `ToolTelemetryOptOut` (ADR 0098). A start of the user's own program or tool (git, ssh, the terminal, their tasks, an external agent) isn't the IDE's: suppress it with the reason.

## Translating

Translations need no build: [Translating Codalus IDE](docs/translating.md) explains the catalogues, how a translation comes as a pull request, and the checks it passes. When you change UI text, run the shell tests with `CODALUS_UPDATE_LOCALIZATION=1` and commit the regenerated `en.json`.

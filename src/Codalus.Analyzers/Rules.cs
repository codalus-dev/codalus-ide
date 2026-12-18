using Microsoft.CodeAnalysis;

namespace Codalus.Analyzers;

/// <summary>The rules (M75, ADR 0139): CLAUDE.md's architecture rules, each with its id and where it applies.</summary>
internal static class Rules
{
    private const string Category = "Codalus.Architecture";

    private static DiagnosticDescriptor Rule(string id, string title, string message, string description) =>
        new(id, title, message, Category, DiagnosticSeverity.Warning, isEnabledByDefault: true, description, helpLinkUri: $"https://github.com/codalus-dev/codalus-ide/blob/develop/CONTRIBUTING.md#{id.ToLowerInvariant()}");

    public static readonly DiagnosticDescriptor ProcessTreeKill = Rule(
        "CDL0001",
        "End a process tree with ProcessTree.Kill",
        "Process.Kill(entireProcessTree: true): end the tree with ProcessTree.Kill",
        ".NET's tree walk reads every process's task information on macOS, which blocks for minutes while ReportCrash holds a crashed process's. ProcessTree.Kill (Codalus.Platform) ends the tree without it.");

    public static readonly DiagnosticDescriptor AotReflection = Rule(
        "CDL0005",
        "The shell stays Native-AOT clean",
        "'{0}' looks a type or a member up at run time: the Native AOT shell can't keep what it names",
        "The shell is compiled ahead of time and trimmed: compiled bindings, reflection-free view location and source-generated JSON. An assembly that is AOT-compatible doesn't load assemblies, create instances of types named at run time or look members up by name.");

    public static readonly DiagnosticDescriptor CredentialStore = Rule(
        "CDL0006",
        "Secrets go only to the OS credential store through SecretStorage",
        "{0}: secrets go through SecretStorage",
        "SecretStorage is the one way to the OS credential store (the Keychain, the Secret Service, the Credential Manager). Code outside it doesn't call the stores, and doesn't write a value named as a secret to settings or a file.");

    public static readonly DiagnosticDescriptor ModelRequest = Rule(
        "CDL0007",
        "Only AiService sends workspace content to a model",
        "'{0}' sends a request to a language model: only AiService does",
        "AiService applies the exclusions, the redaction, the preview and the approvals before anything reaches a model. Other code asks AiService.");

    public static readonly DiagnosticDescriptor Fork = Rule(
        "CDL0008",
        "Never run managed code in a forked child",
        "'{0}' forks: managed code can't run in a forked child; start the process with posix_spawn",
        "A forked child of a .NET process has one thread and the runtime's locks in whatever state the other threads left them. The terminal uses openpty and posix_spawn, not forkpty.");

    public static readonly DiagnosticDescriptor ToolTelemetry = Rule(
        "CDL0009",
        "Processes the IDE starts get the tools' telemetry opt-outs",
        "'{0}' starts a process without the tools' telemetry opt-outs (ToolTelemetry, ProcessLaunchInfo.Host or ToolTelemetryOptOut)",
        "Every host and tool the IDE starts gets the .NET SDK's, Avalonia's, Microsoft.Testing.Platform's and dotnet-svcutil's telemetry opt-outs (M59, ADR 0098). The user's own programs and tools are the exception: say so with [SuppressMessage] and the reason.");

    public static readonly DiagnosticDescriptor UiThreadBlocking = Rule(
        "CDL0002",
        "Never block the UI thread",
        "'{0}' on the UI thread: await it, or run the work elsewhere",
        "Code of views, controls, view models and ShellHost runs on the UI thread, where a wait freezes the window: await instead of Result, Wait() or GetAwaiter().GetResult(), and don't Thread.Sleep. An async void method that isn't an event handler loses its exceptions: return a Task.");

    public static readonly DiagnosticDescriptor UiPost = Rule(
        "CDL0003",
        "Workbench events reach views through Ui.Post",
        "'{0}' in a handler of '{1}', which is raised on any thread: touch the control inside Ui.Post",
        "Workbench services raise their events on any thread, and an Avalonia object may only be touched on the UI thread. A handler that changes the UI does it in Ui.Post (or Ui.RunAsync).");

    public static readonly DiagnosticDescriptor UiText = Rule(
        "CDL0004",
        "UI text is localized",
        "'{0}' goes to {1} as written: take it from Localizer.Get or Localizer.Format",
        "Codalus ships in nine languages. Text the user reads comes from the catalogue (Localizer.Get or Localizer.Format with its key and its English, docs/translating.md), never from a literal.");
}

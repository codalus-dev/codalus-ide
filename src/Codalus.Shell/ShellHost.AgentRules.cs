using System.Text;
using System.Text.Json;
using Codalus.LanguageServices.Protocol;
using Codalus.Projects.Protocol;
using Codalus.Shell.Editor;
using Codalus.Shell.Infrastructure;
using Codalus.Workbench.Ai.Acp;
using Codalus.Workbench.Ai.Cli;
using Codalus.Workbench.Ai.Ide;
using Codalus.Workbench.Ai.Rules;
using Codalus.Workbench.Localization;
using Codalus.Workbench.Notifications;
using Codalus.Workbench.Projects;

namespace Codalus.Shell;

/// <summary>
/// The rules agents read (M93, ADR 0151): the Agent Rules node lists every agent's files, what they name and isn't there
/// shows as problems in the editor and the Error List, Generate Agent Rules writes a first <c>AGENTS.md</c> from the
/// solution, and the files of agents that wouldn't read it get a line that imports it. Everything is read and written
/// here, on this computer: nothing goes to a model, but for an agent the user asks to refine the rules.
/// </summary>
public sealed partial class ShellHost
{
    /// <summary>Whether rules files are checked (on by default).</summary>
    public const string CheckAgentRulesSetting = Codalus.Workbench.Ai.AiSettings.CheckRulesSetting;

    /// <summary>The diagnostics store's source for the rules' problems.</summary>
    internal const string AgentRulesSource = "agent.rules";

    /// <summary>The most characters <c>get_project_rules</c> returns.</summary>
    private const int MaxRulesText = 60_000;

    private readonly HashSet<string> _agentRulesWithProblems = new(SolutionPaths.Comparer);
    private UiDebouncer _agentRulesChanged = null!;
    private bool _readingAgentRules;
    private bool _agentRulesListed;

    // The folders changed on the disk since the last reading: the files are listed again only when one's own rules files
    // aren't those listed, as a build changes many folders.
    private readonly HashSet<string> _agentRulesFolders = new(SolutionPaths.Comparer);

    // An AGENTS.md made here and not saved yet: what comes next is offered once it is.
    private string? _generatedRules;
    private Notification? _agentRulesOffer;

    /// <summary>The folder the rules are of: the repository's root, or the solution's folder outside one; null in a remote window.</summary>
    public string? AgentRulesRoot { get; private set; }

    /// <summary>Every agent's rules files under <see cref="AgentRulesRoot"/>, as last listed.</summary>
    public IReadOnlyList<AgentRulesFile> AgentRules { get; private set; } = [];

    private void InitializeAgentRules()
    {
        _agentRulesChanged = Debouncer(() => _ = ReadAgentRulesAsync(), TimeSpan.FromMilliseconds(400), TimeSpan.FromSeconds(3));
        Solutions.SolutionChanged += (_, _) => Ui.Post(() =>
        {
            _agentRulesListed = false;
            _agentRulesChanged.Request();
        });
        Solutions.FilesChanged += (_, changes) => Ui.Post(() =>
        {
            _agentRulesListed &= !changes.Rescan;
            _agentRulesFolders.UnionWith(changes.Directories);
            _agentRulesChanged.Request(); // a path a rule names may have come or gone
        });
        AgentActivity.FileTouched += (_, e) => OnAgentRulesFile(e.Path); // the watcher doesn't look above the solution, nor in .claude
        Workbench.Settings.Changed += (_, e) =>
        {
            if (e.Affects(CheckAgentRulesSetting))
            {
                _agentRulesChanged.Request();
            }
        };
    }

    /// <summary>Whether the rules files of a changed folder aren't the ones listed.</summary>
    private static bool HasOtherAgentRules(string root, IReadOnlyList<AgentRulesFile> known, string directory)
    {
        try
        {
            var there = Directory.Exists(directory) ? Directory.EnumerateFiles(directory, "*.md").Where(f => AgentRulesFiles.KindOf(root, f) is not null).ToHashSet(SolutionPaths.Comparer) : [];
            return !there.SetEquals(known.Select(f => f.Path).Where(p => SolutionPaths.Comparer.Equals(Path.GetDirectoryName(p), Path.TrimEndingDirectorySeparator(directory))));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>A file was edited, saved or touched by an agent: the rules are read again when it's one of them.</summary>
    private void OnAgentRulesFile(string path)
    {
        if (AgentRulesRoot is { } root && path.EndsWith(".md", StringComparison.OrdinalIgnoreCase) && AgentRulesFiles.KindOf(root, path) is not null)
        {
            Ui.Post(() =>
            {
                _agentRulesListed &= AgentRules.Any(f => SolutionPaths.Comparer.Equals(f.Path, path)) == File.Exists(path);
                _agentRulesChanged.Request();
                if (_generatedRules is { } generated && SolutionPaths.Comparer.Equals(generated, path) && File.Exists(path))
                {
                    _generatedRules = null;
                    _ = OfferAfterGeneratingAsync();
                }
            });
        }
    }

    /// <summary>Lists the rules files (when they may have changed) and checks them, off the UI thread.</summary>
    private async Task ReadAgentRulesAsync()
    {
        if (_readingAgentRules)
        {
            _agentRulesChanged.Request();
            return;
        }

        _readingAgentRules = true;
        try
        {
            var folder = Workbench.Context.GetValue("remoteConnected") is true ? null : Solutions.Solution?.Directory;
            var list = !_agentRulesListed;
            _agentRulesListed = true;
            var (known, knownRoot) = (AgentRules, AgentRulesRoot);
            string[] changedFolders = [.. _agentRulesFolders];
            _agentRulesFolders.Clear();
            var checks = Workbench.Settings.GetBoolean(CheckAgentRulesSetting, true);
            var edited = EditedAgentRules();
            var (root, files, problems) = await Task.Run(() =>
            {
                if (folder is null)
                {
                    return (null, [], []);
                }

                var root = AgentRulesFiles.RootOf(folder);
                var files = list || !SolutionPaths.Comparer.Equals(root, knownRoot) || changedFolders.Any(d => HasOtherAgentRules(root, known, d)) ? AgentRulesFiles.Find(root, _lifetime.Token) : known;
                var problems = new List<(string Path, Diagnostic[] Items)>();
                foreach (var file in checks ? files : [])
                {
                    if ((edited.GetValueOrDefault(file.Path) ?? ReadRules(file.Path)) is { } text)
                    {
                        problems.Add((file.Path, [.. AgentRulesCheck.Check(file, text, root, files).Select(ToDiagnostic)]));
                    }
                }

                // One that isn't on the disk yet (Generate Agent Rules, before its first save): checked as the others are,
                // and listed in Solution Explorer once it's saved.
                AgentRulesFile[] unsaved = checks
                    ? [.. edited.Keys.Where(path => !files.Any(f => SolutionPaths.Comparer.Equals(f.Path, path))).Select(path => AgentRulesFiles.At(root, path)).OfType<AgentRulesFile>()] : [];
                foreach (var file in unsaved)
                {
                    problems.Add((file.Path, [.. AgentRulesCheck.Check(file, edited[file.Path], root, [.. files, .. unsaved]).Select(ToDiagnostic)]));
                }

                return (Root: (string?)root, Files: files, Problems: problems);
            }, _lifetime.Token).ConfigureAwait(true);

            if (!SolutionPaths.Comparer.Equals(folder, Solutions.Solution?.Directory))
            {
                return; // another solution since: its own reading is on its way
            }

            var changed = !AgentRules.SequenceEqual(files);
            (AgentRulesRoot, AgentRules) = (root, files);
            if (changed)
            {
                Explorer?.OnAgentRulesChanged();
            }

            foreach (var path in _agentRulesWithProblems.Except(problems.Where(p => p.Items.Length > 0).Select(p => p.Path), SolutionPaths.Comparer).ToList())
            {
                Languages.Diagnostics.Set(path, AgentRulesSource, null, []);
                _agentRulesWithProblems.Remove(path);
            }

            foreach (var (path, items) in problems.Where(p => p.Items.Length > 0))
            {
                Languages.Diagnostics.Set(path, AgentRulesSource, null, items);
                _agentRulesWithProblems.Add(path);
            }
        }
        catch (OperationCanceledException)
        {
            // The IDE is closing.
        }
        finally
        {
            _readingAgentRules = false;
        }
    }

    /// <summary>The Markdown files open with unsaved changes: they're checked as edited.</summary>
    private Dictionary<string, string> EditedAgentRules() =>
        _models.Values.Where(m => m.IsModified && m.Path.EndsWith(".md", StringComparison.OrdinalIgnoreCase)).ToDictionary(m => m.Path, m => m.Text.Text, SolutionPaths.Comparer);

    private static string? ReadRules(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static Diagnostic ToDiagnostic(AgentRulesProblem problem)
    {
        var (code, message) = problem.Kind switch
        {
            AgentRulesProblemKind.Link => ("AGR001", Localizer.Format("msg.agentRules.link", "This link's file doesn't exist: {0}", problem.Name)),
            AgentRulesProblemKind.Import => ("AGR002", Localizer.Format("msg.agentRules.import", "This import's file doesn't exist, so the agent reads nothing for it: {0}", problem.Name)),
            AgentRulesProblemKind.Path => ("AGR003", Localizer.Format("msg.agentRules.path", "Agents are told about a path that doesn't exist: {0}", problem.Name)),
            AgentRulesProblemKind.Command => ("AGR004", Localizer.Format("msg.agentRules.command", "This command names something that doesn't exist: {0}", problem.Name)),
            _ => ("AGR005", Localizer.Format("msg.agentRules.hidden", "Claude reads this file instead of {0}. To have it read both, import it with a line that says @{0}, or use Tools › AI › Import AGENTS.md Where Needed.", problem.Name)),
        };

        // A path in the text may be one to make: less sure than what a link, an import or a command needs.
        var severity = problem.Kind == AgentRulesProblemKind.Path ? DiagnosticSeverity.Information : DiagnosticSeverity.Warning;
        var start = new Position(problem.Line, problem.Column);
        return new Diagnostic(new LanguageServices.Protocol.Range(start, start with { Character = problem.Column + Math.Max(1, problem.Length) }), severity, code, "agent rules", message);
    }

    // ------------------------------------------------------------------ writing them

    /// <summary>
    /// Generate Agent Rules: a first <c>AGENTS.md</c> from the solution, open in the editor and not saved, for the user to
    /// check. One that's there already is only opened.
    /// </summary>
    public async Task GenerateAgentRulesAsync()
    {
        if (Solutions.Solution is not { } solution)
        {
            return;
        }

        DismissAgentRulesOffer();
        var facts = AgentRulesFactsOf(solution);
        var (root, text) = await Task.Run(() =>
        {
            var root = AgentRulesFiles.RootOf(solution.Directory);
            return (root, AgentRulesGenerator.Generate((facts with { Root = root }).WithFiles()));
        }, _lifetime.Token).ConfigureAwait(true);
        var path = Path.Combine(root, AgentRulesFiles.AgentsFile);
        if (File.Exists(path))
        {
            await OpenFileAsync(path).ConfigureAwait(true);
            ShowMessage(Localizer.Get("msg.agentRules.alreadyThere", "AGENTS.md is there already: it's opened as it is."));
            _ = OfferAgentRulesPointersAsync(); // the command has ended: it doesn't wait for an answer
            return;
        }

        if (_models.ContainsKey(path))
        {
            await OpenFileAsync(path).ConfigureAwait(true); // made a moment ago and not saved
            return;
        }

        if (await OpenFileAsync(path, preview: false, at: null, initialContent: string.Empty).ConfigureAwait(true) is not { } view)
        {
            return;
        }

        view.Model.Text.Insert(0, text); // a change, so closing the tab asks to save it
        _generatedRules = path;
        ShowMessage(Solutions.Progress is { Completed: false }
            ? Localizer.Get("msg.agentRules.generatedLoading", "AGENTS.md is written from the projects loaded so far. Check it, then save it.")
            : Localizer.Get("msg.agentRules.generated", "AGENTS.md is written from the solution. Check it, then save it."));
    }

    private AgentRulesFacts AgentRulesFactsOf(SolutionInfo solution)
    {
        var projects = Solutions.Projects.Values.OrderBy(p => p.IsTestProject).ThenBy(p => p.Path, StringComparer.OrdinalIgnoreCase)
            .Select(p => new AgentRulesProject(p.Name, p.Path, AgentRulesProject.KindOf(p), p.TargetFrameworks, p.IsTestProject,
                p.IsAspireHost || p.OutputType is "Exe" or "WinExe" or "AppContainerExe")).ToList();
        return new AgentRulesFacts(solution.IsFolder ? Path.GetFileName(Path.TrimEndingDirectorySeparator(solution.Directory)) : Path.GetFileNameWithoutExtension(solution.Path), solution.Directory,
            solution.IsFolder || !SolutionTree.IsSolutionFile(solution.Path) ? null : solution.Path, projects)
        {
            StartupProject = Runs.StartupProject,
        };
    }

    /// <summary>A generated <c>AGENTS.md</c> was saved: the imports other agents need first, then the agent that could go on with it.</summary>
    private async Task OfferAfterGeneratingAsync()
    {
        await OfferAgentRulesPointersAsync().ConfigureAwait(true);
        if (Workbench.Context.GetValue("aiConsoleAvailable") is not true)
        {
            return;
        }

        var refine = Localizer.Get("msg.agentRules.refine", "Refine with an Agent");
        _agentRulesOffer = Workbench.Notifications.Show(NotificationSeverity.Info,
            Localizer.Get("msg.agentRules.saved", "AGENTS.md is saved. An agent in AI Console can read the code and add what the solution doesn't say."),
            [refine, Localizer.Get("msg.agentRules.notNow", "Not Now")]);
        if (await _agentRulesOffer.Result.ConfigureAwait(true) == refine)
        {
            await RefineAgentRulesAsync().ConfigureAwait(true);
        }
    }

    private bool UsesGemini => ExternalAgents.Configured.Any(a => AcpAgentTemplates.FromTag(a.Value.Template)?.Id == "gemini" || a.Key.Equals("gemini", StringComparison.OrdinalIgnoreCase));

    /// <summary>The files that must import <c>AGENTS.md</c> for their agent to read it, by what's on the disk now.</summary>
    private Task<IReadOnlyList<AgentRulesPointer>> MissingAgentRulesPointersAsync()
    {
        var (folder, gemini) = (Solutions.Solution?.Directory, UsesGemini);
        return Task.Run<IReadOnlyList<AgentRulesPointer>>(() =>
        {
            var root = folder is null ? null : AgentRulesFiles.RootOf(folder);
            return root is null || !File.Exists(Path.Combine(root, AgentRulesFiles.AgentsFile)) ? [] : AgentRulesPointers.Missing(root, AgentRulesFiles.Find(root, _lifetime.Token), gemini);
        }, _lifetime.Token);
    }

    /// <summary>Offers the imports that are missing, and waits for the answer.</summary>
    private async Task OfferAgentRulesPointersAsync()
    {
        var missing = await MissingAgentRulesPointersAsync().ConfigureAwait(true);
        if (missing.Count == 0)
        {
            return;
        }

        DismissAgentRulesOffer();
        var add = Localizer.Get("msg.agentRules.addImport", "Import It");
        _agentRulesOffer = Workbench.Notifications.Show(NotificationSeverity.Info,
            missing.All(m => m.Creates) ? Localizer.Get("msg.agentRules.geminiMissing", "Gemini CLI reads GEMINI.md, not AGENTS.md. Add a GEMINI.md that imports it?")
                : Localizer.Format("msg.agentRules.pointersMissing", "{0} doesn't bring in AGENTS.md, so its agent doesn't follow it. Add a line that imports it?", string.Join(", ", missing.Select(m => Path.GetFileName(m.Path)))),
            [add, Localizer.Get("msg.agentRules.notNow", "Not Now")]);
        if (await _agentRulesOffer.Result.ConfigureAwait(true) == add)
        {
            await AddAgentRulesPointersAsync().ConfigureAwait(true);
        }
    }

    private async Task OfferToGenerateAsync()
    {
        DismissAgentRulesOffer();
        var generate = Localizer.Get("msg.agentRules.generateIt", "Generate It");
        _agentRulesOffer = Workbench.Notifications.Show(NotificationSeverity.Info, Localizer.Get("msg.agentRules.noAgentsFile", "There's no AGENTS.md to import yet. Generate one from the solution?"),
            [generate, Localizer.Get("msg.agentRules.notNow", "Not Now")]);
        if (await _agentRulesOffer.Result.ConfigureAwait(true) == generate)
        {
            await GenerateAgentRulesAsync().ConfigureAwait(true);
        }
    }

    /// <summary>The offer still open is answered by its command, run from a menu.</summary>
    private void DismissAgentRulesOffer()
    {
        if (_agentRulesOffer is { } offer)
        {
            _agentRulesOffer = null;
            Workbench.Notifications.Dismiss(offer);
        }
    }

    /// <summary>Import AGENTS.md Where Needed: a line in <c>CLAUDE.md</c> or <c>GEMINI.md</c>, through the editor, saved unless it had changes of the user's.</summary>
    public async Task AddAgentRulesPointersAsync()
    {
        if (Solutions.Solution is not { } solution)
        {
            return;
        }

        if (!File.Exists(Path.Combine(await Task.Run(() => AgentRulesFiles.RootOf(solution.Directory)).ConfigureAwait(true), AgentRulesFiles.AgentsFile)))
        {
            _ = OfferToGenerateAsync();
            return;
        }

        DismissAgentRulesOffer();
        var missing = await MissingAgentRulesPointersAsync().ConfigureAwait(true);
        if (missing.Count == 0)
        {
            ShowMessage(Localizer.Get("msg.agentRules.noPointersNeeded", "Every agent's files here bring in AGENTS.md already."));
            return;
        }

        foreach (var pointer in missing)
        {
            var modified = _models.GetValueOrDefault(pointer.Path)?.IsModified == true;
            if (await OpenFileAsync(pointer.Path, preview: false, at: null, initialContent: pointer.Creates ? string.Empty : null, textEditor: true).ConfigureAwait(true) is not { } view)
            {
                continue; // it said why
            }

            var text = view.Model.Text;
            if (!text.Text.StartsWith(pointer.Import, StringComparison.Ordinal))
            {
                var added = AgentRulesPointers.Add(text.Text, pointer.Import);
                text.Insert(0, added[..^text.TextLength]);
            }

            if (!modified)
            {
                await SaveAsync(view.Model).ConfigureAwait(true);
            }
        }

        _agentRulesListed = false;
        _agentRulesChanged.Request();
    }

    /// <summary>
    /// Refine Agent Rules: types a request about <c>AGENTS.md</c> into AI Console's prompt, without sending it: the user
    /// reads it, changes it and presses Enter. The agent's changes are then an agent turn like any other (ADR 0144).
    /// </summary>
    public async Task RefineAgentRulesAsync()
    {
        if (Solutions.Solution is not { } solution)
        {
            return;
        }

        var path = Path.Combine(await Task.Run(() => AgentRulesFiles.RootOf(solution.Directory)).ConfigureAwait(true), AgentRulesFiles.AgentsFile);
        if (_models.GetValueOrDefault(path) is { IsModified: true } model && !await SaveAsync(model).ConfigureAwait(true))
        {
            return;
        }

        if (!File.Exists(path))
        {
            await GenerateAgentRulesAsync().ConfigureAwait(true);
            return;
        }

        DismissAgentRulesOffer();

        // In English, as the rules are; on one line, since a new line would send it.
        await AddToAiConsoleAsync(path, null, null, reference =>
            $"Improve the rules for coding agents in {reference}. Read the code first, then add only what an agent can't see at once: how the parts fit together, conventions the code follows, what must not be done, how changes are tested. Keep it under 200 lines, check that every command works, and don't repeat what is there. ").ConfigureAwait(true);
    }

    // ------------------------------------------------------------------ for agents

    /// <summary><c>get_project_rules</c>: the rules for the whole project, or those that hold for a file, from the root down to it.</summary>
    private async Task<string> ProjectRulesTextAsync(JsonElement args, string? root, CancellationToken cancellationToken)
    {
        if (root is null)
        {
            throw new IdeToolException("No solution or folder is open.");
        }

        if (Workbench.Context.GetValue("remoteConnected") is true)
        {
            throw new IdeToolException("The project is on a remote machine: read its AGENTS.md there.");
        }

        var path = OptionalPath(args, "path", root);
        var edited = EditedAgentRules();
        var (top, files) = await Task.Run(() =>
        {
            var top = AgentRulesFiles.RootOf(root);
            return (top, AgentRulesFiles.Find(top, cancellationToken));
        }, cancellationToken).ConfigureAwait(true);
        var target = path ?? top;
        bool Holds(AgentRulesFile file) => SolutionPaths.Comparer.Equals(file.Scope, Path.TrimEndingDirectorySeparator(target)) || Codalus.Workbench.FileSystem.FileSystems.IsUnder(target, file.Scope);

        var sb = new StringBuilder();
        var others = new List<string>();
        foreach (var file in files)
        {
            if (await IsExcludedAsync(file.Path, root, cancellationToken).ConfigureAwait(true))
            {
                continue; // not even named: the user keeps it from AI
            }

            if (!Holds(file))
            {
                others.Add(file.RelativePath);
                continue;
            }

            var text = edited.GetValueOrDefault(file.Path) ?? await Task.Run(() => ReadRules(file.Path), cancellationToken).ConfigureAwait(true);
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            if (sb.Length + text.Length > MaxRulesText)
            {
                others.Add(file.RelativePath);
                continue;
            }

            sb.Append("=== ").AppendLine(file.RelativePath).AppendLine(text.Trim()).AppendLine();
        }

        if (sb.Length == 0)
        {
            sb.AppendLine(path is null ? "This project has no rules files at its root." : "No rules files hold for that path.");
        }

        if (others.Count > 0)
        {
            sb.AppendLine("Other rules files, for the files in their folders (ask with a path in one, or read them):");
            others.ForEach(o => sb.Append("- ").AppendLine(o));
        }

        return sb.ToString().TrimEnd();
    }
}

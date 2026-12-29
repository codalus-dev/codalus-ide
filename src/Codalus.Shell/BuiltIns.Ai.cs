using Codalus.Shell.ViewModels;
using Codalus.Workbench.Commands;
using Codalus.Workbench.Context;
using Codalus.Workbench.Menus;
using Codalus.Workbench.ToolWindows;

namespace Codalus.Shell;

/// <summary>
/// AI assistance (M28a, ADR 0062): the AI Chat window, AI Console (an agent's own CLI in a terminal, ADR 0095), their
/// commands, menus and key binding. The key opens AI Console when an agent with a CLI is connected, else AI Chat.
/// </summary>
internal static partial class BuiltIns
{
    public const string ToolsAiMenu = "menuBar/tools/ai";
    public const string EditorAiMenu = "editor/context/ai";

    public const string AiKeybindings =
        """
        [
          { "key": "primary+alt+i", "command": "ai.console.show" },
          { "key": "alt+\\", "command": "ai.triggerInlineSuggestion", "when": "editorTextFocus" }
        ]
        """;

    public static IEnumerable<ToolWindowDescriptor> AiToolWindows()
    {
        yield return new ToolWindowDescriptor(AiChatViewModel.ToolWindowId, "AI Chat", ToolWindowLocation.Right, ToolWindowKind.BuiltIn, ContributionSource.Shell) { Icon = "sparkle" };
        yield return new ToolWindowDescriptor(AiConsoleViewModel.ToolWindowId, "AI Console", ToolWindowLocation.Bottom, ToolWindowKind.BuiltIn, ContributionSource.Shell) { Icon = "bot" };
        yield return new ToolWindowDescriptor(AgentChangesViewModel.ToolWindowId, "Agent Changes", ToolWindowLocation.Right, ToolWindowKind.BuiltIn, ContributionSource.Shell) { Icon = "history" };
        yield return new ToolWindowDescriptor(AgentHistoryViewModel.ToolWindowId, "Agent History", ToolWindowLocation.Bottom, ToolWindowKind.BuiltIn, ContributionSource.Shell) { Icon = "agent-history" };
        yield return new ToolWindowDescriptor(AgentTasksViewModel.ToolWindowId, "Agents", ToolWindowLocation.Bottom, ToolWindowKind.BuiltIn, ContributionSource.Shell) { Icon = "agents" };
        yield return new ToolWindowDescriptor(AiRequestsViewModel.ToolWindowId, "AI Requests", ToolWindowLocation.Bottom, ToolWindowKind.BuiltIn, ContributionSource.Shell) { Icon = "sparkle" };
    }

    public static void RegisterAiCommands(ShellHost shell)
    {
        var commands = shell.Workbench.Commands;
        void Add(string id, string title, Func<Task> handler, string? enablement = null) =>
            commands.Register(
                new CommandDescriptor(id, title, ContributionSource.Shell) { Category = "AI", Enablement = WhenClause.Parse(enablement) },
                async (_, _) =>
                {
                    await Infrastructure.Ui.RunAsync(handler).ConfigureAwait(false);
                    return null;
                });
        Task Sync(Action action)
        {
            action();
            return Task.CompletedTask;
        }

        Add("ai.chat.show", "AI Chat", () => Sync(shell.ShowAiChat));
        Add("ai.mcpServer.setup", "Set Up Agents Outside the IDE…", shell.ShowMcpSetupAsync);

        // AI Console (ADR 0095). Its Show is the AI key's command: AI Chat instead while no agent with a CLI is connected.
        Add("ai.console.show", "AI Console", () => Sync(shell.ShowAiConsoleOrChat));
        Add("ai.console.new", "New AI Console", () => shell.NewAiConsoleAsync(null), "aiConsoleAvailable");
        Add("ai.console.restart", "Restart the AI Console", () => shell.AiConsole.Selected is { } tab ? shell.RestartAiConsoleAsync(tab) : Task.CompletedTask, "aiConsoleAvailable");
        Add("ai.console.close", "Close the AI Console", () => Sync(() =>
        {
            if (shell.AiConsole.Selected is { } tab)
            {
                shell.KillAiConsole(tab);
            }
        }), "aiConsoleAvailable");
        Add("ai.console.addSelection", "Add Selection to AI Console", shell.AddSelectionToAiConsoleAsync, "aiConsoleAvailable && activeDocumentKind == textFile");
        commands.Register(
            new CommandDescriptor("ai.console.addFile", "Add File to AI Console", ContributionSource.Shell) { Category = "AI", Enablement = WhenClause.Parse("aiConsoleAvailable") },
            async (args, _) =>
            {
                var path = args.Count > 0 && args[0].ValueKind == System.Text.Json.JsonValueKind.String ? args[0].GetString() : null;
                await Infrastructure.Ui.RunAsync(() => shell.AddFileToAiConsoleAsync(path)).ConfigureAwait(false);
                return null;
            });
        // The rules agents read (M93, ADR 0151).
        const string Local = "solutionOpen && !remoteConnected";
        Add("ai.rules.generate", "Generate Agent Rules (AGENTS.md)", shell.GenerateAgentRulesAsync, Local);
        Add("ai.rules.import", "Import AGENTS.md Where Needed", shell.AddAgentRulesPointersAsync, Local);
        Add("ai.rules.refine", "Refine Agent Rules with an Agent", shell.RefineAgentRulesAsync, Local + " && aiConsoleAvailable");
        // Agent Changes (M88, ADR 0144): each agent turn's files, reviewed in a diff with Keep and Undo.
        // Agents' tasks in worktrees of their own (M89, ADR 0158).
        Add("ai.tasks.show", "Agents", () => Sync(shell.ShowAgentTasks));
        Add("ai.tasks.new", "New Agent Task…", shell.NewAgentTaskAsync, "aiConsoleAvailable && gitRepository");
        // The task inbox (M95, ADR 0161): the focused window's TODO, failed tests or issue as new tasks.
        Add("ai.tasks.handOver", "Hand to Agent…", () => shell.HandToAgentAsync(null), "canHandToAgent");

        Add("ai.turns.show", "Agent Changes", () => Sync(shell.ShowAgentChanges));
        // Agent History (M92, ADR 0160): the sessions once they end, and the one that wrote a line.
        Add("ai.history.show", "Agent History", () => Sync(shell.ShowAgentHistory));
        Add("ai.history.showForLine", "Show Agent Session for Line", shell.ShowAgentSessionAtCaretAsync, "gitRepository && activeDocumentKind == textFile && agentSessions");
        Add("ai.turns.clear", "Clear Agent Changes…", shell.ClearAgentTurnsAsync, "aiEnabled");
        const string Review = "activeDocumentKind == diff && diffTurnReview";
        Add("ai.turns.keepChange", "Keep Change", () => shell.OnDiffAsync(view => view.ApplyToChangeAsync(DiffAction.Keep)), Review);
        Add("ai.turns.undoChange", "Undo Change", () => shell.OnDiffAsync(view => view.ApplyToChangeAsync(DiffAction.UndoTurn)), Review);
        Add("ai.turns.keepFile", "Keep File", () => shell.OnDiffAsync(view => view.WholeTurnFileAsync(DiffAction.Keep)), Review);
        Add("ai.turns.undoFile", "Undo File", () => shell.OnDiffAsync(view => view.WholeTurnFileAsync(DiffAction.UndoTurn)), Review);
        // The editor's agent changes (M88b): its bar's buttons, from the keyboard and the palette.
        const string InEditor = "activeDocumentKind == textFile && editorAgentChanges";
        Add("ai.turns.nextEditorChange", "Next Agent Change", () => Sync(() => shell.GoToActiveEditorAgentChange(1)), InEditor);
        Add("ai.turns.previousEditorChange", "Previous Agent Change", () => Sync(() => shell.GoToActiveEditorAgentChange(-1)), InEditor);
        Add("ai.turns.peekEditorChange", "Peek Agent Change", () => Sync(shell.PeekActiveEditorAgentChange), InEditor);
        Add("ai.turns.keepEditorFile", "Keep All Agent Changes in File", () => shell.ActiveEditorAgentFileAsync(keep: true), InEditor);
        Add("ai.turns.undoEditorFile", "Undo All Agent Changes in File", () => shell.ActiveEditorAgentFileAsync(keep: false), InEditor);
        // What running agents do (M91): Follow Agent, and the status bar's agents.
        Add("ai.followAgent", "Follow Agent", shell.ToggleFollowAgentAsync);
        commands.Register(
            new CommandDescriptor("ai.agents.showRunning", "Show the Running Agent", ContributionSource.Shell) { Category = "AI", Enablement = WhenClause.Parse("agentRunning") },
            async (args, _) =>
            {
                var source = args.Count > 0 && args[0].ValueKind == System.Text.Json.JsonValueKind.String ? args[0].GetString() : null;
                await Infrastructure.Ui.RunAsync(() => shell.ShowRunningAgent(source)).ConfigureAwait(false);
                return null;
            });
        Add("ai.enable", "Turn On AI Assistance", shell.TurnOnAiAsync, "!aiEnabled");
        Add("ai.chooseProvider", "Choose AI Provider…", shell.ChooseAiProviderAsync, "aiEnabled");
        Add("ai.configureProvider", "Configure AI Provider…", shell.ConfigureAiProviderAsync, "aiEnabled");
        Add("ai.toggleForWorkspace", "Turn AI Off or On for This Workspace", shell.TurnOffAiForWorkspaceAsync, "solutionOpen");
        Add("ai.requests.show", "AI Requests", () => Sync(shell.ShowAiRequests));
        Add("ai.showLog", "Show AI Request Log", () => Sync(shell.ShowAiLog));
        Add("ai.askAboutSelection", "Ask AI About the Selection", () => Sync(() => shell.AskAi(string.Empty)), "aiEnabled && editorHasSelection");
        Add("ai.explainSelection", "Explain the Selection", () => Sync(() => shell.AskAiNow("Explain what this code does.")), "aiEnabled && editorHasSelection");
        Add("ai.fixDiagnostic", "Fix with AI", shell.FixDiagnosticWithAiAsync, "aiEnabled && activeDocumentKind == textFile");
        Add("ai.triggerInlineSuggestion", "Trigger Inline Suggestion", () => shell.ActiveEditor?.Controller?.InlineSuggestions.TriggerAsync() ?? Task.CompletedTask, "aiEnabled && activeDocumentKind == textFile");
        Add("ai.generateTests", "Generate Tests with AI", shell.GenerateTestsWithAiAsync, "aiEnabled && activeDocumentKind == textFile");
        Add("ai.generateCommitMessage", "Write the Commit Message with AI", shell.GenerateCommitMessageAsync, "aiEnabled && gitRepository");
        Add("ai.reviewChanges", "Review Changes with AI", shell.ReviewChangesWithAiAsync, "aiEnabled && gitRepository");
        Add("ai.explainTest", "Ask AI Why the Test Fails", shell.ExplainTestWithAiAsync, "aiEnabled && testExplorerSelection");

        // Send to Agent (M90): what the focused pane has selected, or a conflicted file (Git Changes' menu gives its path).
        commands.Register(
            new CommandDescriptor("ai.sendToAgent", "Send to Agent", ContributionSource.Shell) { Category = "AI", Enablement = WhenClause.Parse("canSendToAgent") },
            async (args, _) =>
            {
                var path = args.Count > 0 && args[0].ValueKind == System.Text.Json.JsonValueKind.String ? args[0].GetString() : null;
                await Infrastructure.Ui.RunAsync(() => shell.SendToAgentAsync(path is null ? null : GitChangesViewModel.ToolWindowId, path)).ConfigureAwait(false);
                return null;
            });

        // External agents from templates (D43, ADR 0083): offered while AI is off too (Connect can turn it on).
        Add("ai.agents.connect", "Connect to an Agent…", () => shell.ConnectExternalAgentAsync());
        foreach (var template in Workbench.Ai.Acp.AcpAgentTemplates.All)
        {
            var id = template.Id;
            commands.Register(
                new CommandDescriptor("ai.agents.connect." + id, ConnectTitle(id, template.Name), ContributionSource.Shell) { Category = "AI" },
                async (_, _) =>
                {
                    await Infrastructure.Ui.RunAsync(() => shell.ConnectExternalAgentAsync(id)).ConfigureAwait(false);
                    return null;
                });
        }

        Add("ai.agents.manage", "Manage Agents…", shell.ManageExternalAgentsAsync, "externalAgentsConfigured");
        Add("ai.agents.check", "Check an Agent's Connection…", () => shell.CheckExternalAgentAsync(), "externalAgentsConfigured");
        Add("ai.agents.disconnect", "Disconnect an Agent…", () => shell.DisconnectExternalAgentAsync(), "externalAgentsConfigured");
    }

    /// <summary>A template's Connect command title, written out for the catalogue (each is a key of its own).</summary>
    private static string ConnectTitle(string id, string name) => id switch
    {
        "claude" => "Connect to Claude…",
        "codex" => "Connect to Codex…",
        "gemini" => "Connect to Gemini CLI…",
        "copilot" => "Connect to GitHub Copilot…",
        "grok" => "Connect to Grok Build…",
        "pi" => "Connect to pi…",
        "opencode" => "Connect to OpenCode…",
        "goose" => "Connect to goose…",
        _ => "Connect to " + name + "…",
    };

    public static void RegisterAiMenus(MenuRegistry menus)
    {
        var shell = ContributionSource.Shell;
        var order = 0;
        MenuItemRule Item(string location, string command, string group, string? when = null, string? title = null) =>
            new(location, command, shell) { Group = group, Order = ++order, When = WhenClause.Parse(when), Title = title };
        var tools = MenuLocations.MenuBar("tools");
        var view = MenuLocations.MenuBar("view");
        menus.Add(
        [
            Item(view, "ai.console.show", "view") with { Order = 85 },
            Item(view, "ai.chat.show", "view") with { Order = 86 },
            Item(view, "ai.tasks.show", "view") with { Order = 87 },
            MenuItemRule.ForSubmenu(tools, ToolsAiMenu, "AI", shell) with { Group = "1-data", Order = 50 },
            Item(ToolsAiMenu, "ai.console.show", "1-chat"),
            Item(ToolsAiMenu, "ai.console.new", "1-chat", "aiConsoleAvailable"),
            Item(ToolsAiMenu, "ai.tasks.show", "1-chat"),
            Item(ToolsAiMenu, "ai.tasks.new", "1-chat", "aiConsoleAvailable && gitRepository"),
            Item(ToolsAiMenu, "ai.chat.show", "1-chat"),
            Item(ToolsAiMenu, "ai.turns.show", "1-chat"),
            Item(ToolsAiMenu, "ai.history.show", "1-chat"),
            Item(ToolsAiMenu, "ai.followAgent", "1-chat") with { Checked = WhenClause.Parse("followAgent") },
            Item(ToolsAiMenu, "ai.generateCommitMessage", "1-chat", "aiEnabled"),
            Item(ToolsAiMenu, "ai.reviewChanges", "1-chat", "aiEnabled"),
            Item(ToolsAiMenu, "ai.explainTest", "1-chat", "aiEnabled"),
            Item(ToolsAiMenu, "ai.sendToAgent", "1-chat", "canSendToAgent"),
            Item(ToolsAiMenu, "ai.tasks.handOver", "1-chat", "canHandToAgent"),
            Item(ToolsAiMenu, "ai.rules.generate", "1-rules", "solutionOpen"),
            Item(ToolsAiMenu, "ai.rules.import", "1-rules", "solutionOpen"),
            Item(ToolsAiMenu, "ai.rules.refine", "1-rules", "aiConsoleAvailable && solutionOpen"),
            Item(Views.SolutionExplorerView.ContextMenuLocation, "ai.rules.generate", "4-solution", "explorerItemKind == solution || explorerItemKind == agentrules") with { Order = 50 },
            Item(Views.SolutionExplorerView.ContextMenuLocation, "ai.rules.import", "4-solution", "explorerItemKind == agentrules") with { Order = 51 },
            Item(Views.SolutionExplorerView.ContextMenuLocation, "ai.rules.refine", "4-solution", "explorerItemKind == agentrules && aiConsoleAvailable") with { Order = 52 },
            Item(ToolsAiMenu, "ai.enable", "2-setup", "!aiEnabled"),
            Item(ToolsAiMenu, "ai.chooseProvider", "2-setup", "aiEnabled"),
            Item(ToolsAiMenu, "ai.configureProvider", "2-setup", "aiEnabled"),
            Item(ToolsAiMenu, "ai.agents.connect.claude", "2-setup"),
            Item(ToolsAiMenu, "ai.agents.connect", "2-setup"),
            Item(ToolsAiMenu, "ai.agents.manage", "2-setup", "externalAgentsConfigured"),
            Item(ToolsAiMenu, "ai.toggleForWorkspace", "3-privacy"),
            Item(ToolsAiMenu, "ai.requests.show", "3-privacy"),
            Item(ToolsAiMenu, "ai.showLog", "3-privacy"),
            MenuItemRule.ForSubmenu(MenuLocations.EditorContext, EditorAiMenu, "AI", shell) with { Group = "5-send", Order = 100, When = WhenClause.Parse("aiEnabled") },
            Item(EditorAiMenu, "ai.explainSelection", "1-ask", "editorHasSelection"),
            Item(EditorAiMenu, "ai.askAboutSelection", "1-ask", "editorHasSelection"),
            Item(EditorAiMenu, "ai.fixDiagnostic", "2-act"),
            Item(EditorAiMenu, "ai.generateTests", "2-act"),
            Item(EditorAiMenu, "ai.console.addSelection", "3-chat", "aiConsoleAvailable"),
            Item(EditorAiMenu, "ai.console.addFile", "3-chat", "aiConsoleAvailable"),
            Item(EditorAiMenu, "ai.chat.show", "3-chat"),
            Item(Views.SolutionExplorerView.ContextMenuLocation, "ai.console.addFile", "5-path", "aiConsoleAvailable && (explorerItemKind == file || explorerItemKind == folder || explorerItemKind == project)") with { Order = 4 },
        ]);
    }
}

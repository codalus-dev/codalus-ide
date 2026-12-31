using Codalus.Workbench.Commands;
using Codalus.Workbench.Settings;

namespace Codalus.Workbench.Ai;

/// <summary>AI assistance's settings (ADR 0062), registered by the shell (and by tests that use <see cref="AiService"/>).</summary>
public static class AiSettings
{
    /// <summary>Whether the rules files agents read are checked for what isn't there (M93).</summary>
    public const string CheckRulesSetting = "ai.rules.check";

    /// <summary>Whether Git Changes reviews each commit with AI before making it (M94).</summary>
    public const string ReviewBeforeCommitSetting = "ai.review.beforeCommit";

    public static IReadOnlyList<SettingDescriptor> Descriptors(ContributionSource source) =>
    [
        SettingDescriptor.Create(AiService.EnabledSetting, "false", SettingType.Boolean, source) with
        {
            Title = "Enable AI Assistance",
            Category = "AI",
            Description = "Turn on AI assistance: the AI Chat window and the AI commands. Off by default; nothing is sent anywhere until you also choose a provider. A workspace's settings can turn it off there, never on.",
            Order = 1,
        },
        SettingDescriptor.Create(AiService.ProviderSetting, "\"\"", SettingType.String, source) with
        {
            Title = "Provider",
            Category = "AI",
            Description = "The language model provider requests go to (a provider plugin's id: openai, ollama, anthropic, or a third-party plugin's). Empty: none, and nothing is sent.",
            Scope = SettingScope.User,
            Order = 2,
        },
        SettingDescriptor.Create(AiService.ModelSetting, "\"\"", SettingType.String, source) with
        {
            Title = "Model",
            Category = "AI",
            Description = "The provider's model to use. Empty: the provider's first model.",
            Scope = SettingScope.User,
            Order = 3,
        },
        SettingDescriptor.Create(AiService.ExcludeSetting, "[]", SettingType.StringArray, source) with
        {
            Title = "Exclude",
            Category = "AI",
            Description = "Files never sent to a language model, as .gitignore patterns relative to the workspace (for example secrets/ or **/*.local.json). Files that .gitignore or a .codalusignore excludes, and files that hold secrets by name (.env, *.pfx, *.key, secrets.json…), are never sent either.",
            Order = 4,
        },
        SettingDescriptor.Create(AiService.MaxContextSetting, "120000", SettingType.Integer, source) with
        {
            Title = "Context Size Limit",
            Category = "AI",
            Description = "The most characters of context (selection, files, errors, build output) sent with a question. What goes over is cut, and the chat says so.",
            Minimum = 1000,
            Scope = SettingScope.User,
            Order = 5,
        },
        SettingDescriptor.Create(ReviewBeforeCommitSetting, "false", SettingType.Boolean, source) with
        {
            Title = "Review Before Commit",
            Category = "AI",
            Description = "Review the changes with AI each time you commit from Git Changes, before the commit is made. When the review has comments, Codalus shows them and asks whether to commit anyway. Each review sends the changes to the provider (or the external agent picked in AI Chat).",
            Order = 6,
        },
        SettingDescriptor.Create(AiCompletions.EnabledSetting, "false", SettingType.Boolean, source) with
        {
            Title = "Inline Suggestions",
            Category = "AI",
            Description = "Suggest code as you type, shown in gray at the caret: Tab accepts, Ctrl+Right accepts a word, Esc dismisses. It sends the text around the caret to the provider (or the external agent picked in AI Chat) as you type, so it has its own switch, off by default.",
            Order = 10,
        },
        SettingDescriptor.Create(AiCompletions.ModelSetting, "\"\"", SettingType.String, source) with
        {
            Title = "Inline Suggestions Model",
            Category = "AI",
            Description = "The provider's model for inline suggestions, when it should be a faster one than the chat's. Empty: the chat's model. An external agent uses the model picked with Suggestions: in AI Chat instead.",
            Scope = SettingScope.User,
            Order = 11,
        },
        SettingDescriptor.Create(AiCompletions.DelaySetting, "400", SettingType.Integer, source) with
        {
            Title = "Inline Suggestions Delay",
            Category = "AI",
            Description = "How long typing pauses, in milliseconds, before a suggestion is asked for. Unset: 400, or 1000 with an external agent.",
            Minimum = 100,
            Maximum = 5000,
            Scope = SettingScope.User,
            Order = 12,
        },
        SettingDescriptor.Create(AiNextEdit.EnabledSetting, "false", SettingType.Boolean, source) with
        {
            Title = "Next Edit Suggestions",
            Category = "AI",
            Description = "After you edit, suggest the next edit nearby (the same rename further down, a matching change): the lines show highlighted with the new text beside them, Tab applies it, Esc dismisses it. It sends your recent edits and the lines around the caret, so it has its own switch, off by default.",
            Order = 13,
        },
        SettingDescriptor.Create("ai.agent.maxSteps", "25", SettingType.Integer, source) with
        {
            Title = "Agent Step Limit",
            Category = "AI",
            Description = "The most tool calls agent mode makes for one question before it stops and summarizes.",
            Minimum = 1,
            Maximum = 200,
            Scope = SettingScope.User,
            Order = 20,
        },
        SettingDescriptor.Create("ai.agent.commandTimeoutSeconds", "120", SettingType.Integer, source) with
        {
            Title = "Agent Command Timeout",
            Category = "AI",
            Description = "How long, in seconds, a command the agent runs (after you allow it) may take before it is stopped.",
            Minimum = 5,
            Maximum = 3600,
            Scope = SettingScope.User,
            Order = 21,
        },
        SettingDescriptor.Create(Ide.IdeTools.ActionsSetting, "\"allow\"", SettingType.String, source) with
        {
            Title = "Agent IDE Actions",
            Category = "AI",
            Description = "How an agent's IDE actions are approved: building, running tests, running or debugging the program, and driving the web app's browser (AI Chat's agents and codalus mcp). Reading code and the IDE's state never asks; edits always go through the preview and shell commands always ask. Read from your user settings only.",
            Enum = ["allow", "askOncePerSession", "ask"],
            EnumDescriptions =
            [
                "Run actions without asking (trusted folders only).",
                "Ask at the first action of a chat, with Allow for This Chat and Always Allow in This Workspace; then run the rest of that chat's actions.",
                "Ask before every action, with Always Allow in This Workspace.",
            ],
            Scope = SettingScope.User,
            Order = 22,
        },
        SettingDescriptor.Create(AiChat.DensitySetting, "\"compact\"", SettingType.String, source) with
        {
            Title = "AI Chat Density",
            Category = "AI",
            Description = "How AI Chat shows an agent's work: compact folds each answer's steps into one summary line and its thinking into a short line (each opens on a click); detailed shows every step.",
            Enum = ["compact", "detailed"],
            EnumDescriptions =
            [
                "One summary line per answer for its steps, and a short line for its thinking.",
                "Every step, with its details, and the thinking.",
            ],
            Scope = SettingScope.User,
            Order = 26,
        },
        SettingDescriptor.Create(Mcp.McpServers.ServersSetting, "{}", SettingType.Object, source) with
        {
            Title = "MCP Servers",
            Category = "AI",
            Description = "MCP servers whose tools agent mode may use, each call after you allow it: { \"name\": { \"command\": \"…\", \"args\": [\"…\"], \"env\": { } } }. Read from your user settings only.",
            Scope = SettingScope.User,
            Order = 22,
        },
        SettingDescriptor.Create(Acp.AcpAgents.AgentsSetting, "{}", SettingType.Object, source) with
        {
            Title = "External Agents",
            Category = "AI",
            Description = "External coding agents AI Chat can run over the Agent Client Protocol (ACP), each your own CLI. AI: Connect to an Agent… sets one up, tests it and writes its entry here; by hand: { \"name\": { \"command\": \"…\", \"args\": [\"…\"], \"env\": { }, \"secretEnv\": [\"NAME\"], \"console\": \"…\" } }, where secretEnv names variables whose values Connect keeps in the OS credential store, never in this file, and console names the agent's own CLI for AI Console. They use their own provider and data policy; Codalus checks what they ask the IDE for. They run only while AI assistance is on, in trusted folders. Read from your user settings only.",
            Scope = SettingScope.User,
            Order = 24,
        },
        SettingDescriptor.Create(Acp.AcpAgents.ChatAgentSetting, "\"\"", SettingType.String, source) with
        {
            Title = "AI Chat Agent",
            Category = "AI",
            Description = "Who answers in AI Chat: empty for the built-in assistant, or the name of an agent of External Agents (ai.agents). AI Chat's picker writes it, so the chat opens with the agent you chose last.",
            Scope = SettingScope.User,
            Order = 25,
        },
        SettingDescriptor.Create(Cli.AgentClis.ConsoleAgentSetting, "\"\"", SettingType.String, source) with
        {
            Title = "AI Console Agent",
            Category = "AI",
            Description = "The agent whose own CLI a new AI Console starts: the name of an agent of External Agents (ai.agents). AI Console writes it, so the next console starts the agent you chose last.",
            Scope = SettingScope.User,
            Order = 27,
        },
        SettingDescriptor.Create("ai.mcpServer.enabled", "false", SettingType.Boolean, source) with
        {
            Title = "MCP Server",
            Category = "AI",
            Description = "Let AI agents that run outside the IDE reach it through `codalus mcp` (an MCP server over stdio): the IDE's tools for code intelligence (symbols, references, callers, the Error List), code changes, builds, tests, running, debugging, Git, packages and services; actions follow Agent IDE Actions. The first call in a folder asks you (Allow, Always for This Folder, Don't Allow). AI › Set Up Agents Outside the IDE… shows each agent's setup with a Copy button. For your user only; off by default.",
            Scope = SettingScope.User,
            Order = 23,
        },
        SettingDescriptor.Create("ai.followAgent", "false", SettingType.Boolean, source) with
        {
            Title = "Follow Agent",
            Category = "AI",
            Description = "Open the file a running agent reads or changes, in the preview tab, while it works in AI Console or AI Chat. The keyboard focus stays where it is, and it waits while you type in an editor. Also on AI Console's and AI Chat's toolbars and in Tools → AI.",
            Scope = SettingScope.User,
            Order = 26,
        },
        SettingDescriptor.Create(Tasks.AgentTasks.MaxRunningSetting, "3", SettingType.Integer, source) with
        {
            Title = "Agents: Tasks at Once",
            Category = "AI",
            Description = "How many tasks of the Agents window work at the same time. The others wait in the queue and start by themselves as tasks finish.",
            Scope = SettingScope.User,
            Order = 32,
        },
        SettingDescriptor.Create(CheckRulesSetting, "true", SettingType.Boolean, source) with
        {
            Title = "Check Agent Rules",
            Category = "AI",
            Description = "Check the files agents take their rules from (AGENTS.md, CLAUDE.md, GEMINI.md, GitHub Copilot's instructions, .claude/rules) for links, imports, paths and commands that name what isn't there, and show them in the editor and the Error List. Nothing is sent anywhere.",
            Order = 31,
        },
        SettingDescriptor.Create(Turns.AgentTurns.EnabledSetting, "true", SettingType.Boolean, source) with
        {
            Title = "Agent Changes",
            Category = "AI",
            Description = "Record each agent turn (AI Console's CLIs, AI Chat's agents and agent mode) with a checkpoint before and after it, so View → Other Windows → Agent Changes can show what it changed, keep or undo each change, and rewind to before any turn. The checkpoints are kept in your own state folder, never in the repository.",
            Order = 28,
        },
        SettingDescriptor.Create(Turns.AgentTurns.KeepDaysSetting, "30", SettingType.Integer, source) with
        {
            Title = "Agent Changes: Days Kept",
            Category = "AI",
            Description = "How many days an agent turn and its checkpoints are kept.",
            Scope = SettingScope.User,
            Order = 29,
        },
        SettingDescriptor.Create(Turns.AgentTurns.MaxSizeSetting, "1024", SettingType.Integer, source) with
        {
            Title = "Agent Changes: Most Disk Space (MB)",
            Category = "AI",
            Description = "The most disk space a workspace's agent checkpoints take, in megabytes: past it, the oldest turns go first.",
            Scope = SettingScope.User,
            Order = 30,
        },
        SettingDescriptor.Create(History.AgentHistory.EnabledSetting, "true", SettingType.Boolean, source) with
        {
            Title = "Agent History",
            Category = "AI",
            Description = "Keep each agent session (AI Console, AI Chat's agents and agent mode, the Agents window) once its turns end: its prompts, the files it read and changed and the commands it ran, never the agent's own words. View → Other Windows → Agent History lists them, and a line's blame and a commit's details open the one that wrote them. Secrets are replaced, and everything stays in your own state folder on this computer.",
            Order = 33,
        },
        SettingDescriptor.Create(History.AgentHistory.KeepDaysSetting, "90", SettingType.Integer, source) with
        {
            Title = "Agent History: Days Kept",
            Category = "AI",
            Description = "How many days an agent session is kept when no commit has its changes. One whose changes were committed stays as long as the commit does.",
            Scope = SettingScope.User,
            Order = 34,
        },
        SettingDescriptor.Create(History.AgentHistory.CommitLineSetting, "false", SettingType.Boolean, source) with
        {
            Title = "Agent History: Name the Session in Commit Messages",
            Category = "AI",
            Description = "Add a line to the message of each commit you make in the IDE that has an agent's changes, such as \"Agent-Session: 7f3a19c2b4d0 (Claude)\". Everyone who reads the history sees it. Without it, commits are linked to their sessions on this computer only.",
            Order = 35,
        },
    ];
}

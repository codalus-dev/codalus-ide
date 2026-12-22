using System.Text.Json;
using Codalus.Shell.Views;
using Codalus.Workbench.Commands;
using Codalus.Workbench.Context;
using Codalus.Workbench.Menus;

namespace Codalus.Shell;

/// <summary>Scratch files' commands, menus and key binding (M85, ADR 0145).</summary>
internal static partial class BuiltIns
{
    public const string ScratchesKeybindings = """
        [
          { "key": "primary+alt+shift+insert", "command": "scratches.new" }
        ]
        """;

    public static void RegisterScratchesCommands(ShellHost shell)
    {
        var commands = shell.Workbench.Commands;
        void Add(string id, string title, Func<string?, Task> handler, string? enablement = null, bool palette = true) =>
            commands.Register(
                new CommandDescriptor(id, title, ContributionSource.Shell)
                {
                    Category = "Scratches",
                    Enablement = WhenClause.Parse(enablement),
                    ShowInPalette = palette,
                },
                async (args, _) =>
                {
                    // An optional path (the scratch), or a language id for New Scratch File.
                    var argument = args.Count > 0 && args[0].ValueKind == JsonValueKind.String ? args[0].GetString() : null;
                    await Infrastructure.Ui.RunAsync(() => handler(argument)).ConfigureAwait(false);
                    return null;
                });

        Add("scratches.new", "New Scratch File…", language => shell.NewScratchFileAsync(language), "!remoteConnected");
        Add("scratches.run", "Run Scratch", path => shell.RunScratchCommandAsync(path, debug: false), "activeDocumentIsScratch || explorerItemKind == scratch");
        Add("scratches.debug", "Debug Scratch", path => shell.RunScratchCommandAsync(path, debug: true), "activeDocumentIsScratch || explorerItemKind == scratch");
        Add("scratches.copyToProject", "Copy to Project…", path => shell.CopyScratchToProjectAsync(path), "(activeDocumentIsScratch || explorerItemKind == scratch) && solutionOpen");
        Add("scratches.revealFolder", "Open Scratches Folder", _ =>
        {
            shell.RevealScratches();
            return Task.CompletedTask;
        });
    }

    public static void RegisterScratchesMenus(MenuRegistry menus)
    {
        var shell = ContributionSource.Shell;
        MenuItemRule Item(string location, string command, string group, int order = 0, string? when = null, string? title = null) =>
            new(location, command, shell) { Group = group, Order = order, When = WhenClause.Parse(when), Title = title };

        const string scratch = "explorerItemKind == scratch";
        const string scratchCSharp = "explorerItemKind == scratch && explorerItemName =~ /(?i)\\.cs$/";
        menus.Add(
        [
            Item(FileNewMenu, "scratches.new", "2-scratch", 0, title: "Scratch File…"),
            Item(SolutionExplorerView.ContextMenuLocation, "scratches.new", "1-scratches", 0, "explorerItemKind == scratches", "New Scratch File…"),
            Item(SolutionExplorerView.ContextMenuLocation, "scratches.run", "1-run", 0, scratchCSharp),
            Item(SolutionExplorerView.ContextMenuLocation, "scratches.debug", "1-run", 1, scratchCSharp),
            Item(SolutionExplorerView.ContextMenuLocation, "scratches.copyToProject", "2-copy", 0, scratch),
            // Rename (F2), Delete (Del), Copy Path and Open Containing Folder are Solution Explorer's own, for scratches too.
            Item(SolutionExplorerView.ContextMenuLocation, "explorer.rename", "3-edit", 0, scratch),
            Item(SolutionExplorerView.ContextMenuLocation, "explorer.delete", "3-edit", 1, scratch),
            Item(SolutionExplorerView.ContextMenuLocation, "explorer.copyPath", "5-path", 1, scratch + " || explorerItemKind == scratches"),
            Item(SolutionExplorerView.ContextMenuLocation, "explorer.reveal", "5-path", 2, scratch + " || explorerItemKind == scratches"),
            Item(MenuLocations.EditorContext, "scratches.run", "0-scratch", 0, "activeDocumentIsScratch && editorLanguageId == csharp"),
            Item(MenuLocations.EditorContext, "scratches.debug", "0-scratch", 1, "activeDocumentIsScratch && editorLanguageId == csharp"),
            Item(MenuLocations.EditorContext, "scratches.copyToProject", "0-scratch", 2, "activeDocumentIsScratch && solutionOpen"),
        ]);
    }
}

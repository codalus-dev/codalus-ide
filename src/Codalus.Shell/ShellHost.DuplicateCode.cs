using System.Globalization;
using System.Text.Json;
using Codalus.LanguageServices.Protocol;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Ai.Ide;
using Codalus.Shell.Editor;
using Codalus.Workbench.Localization;
using TextFiles = Codalus.Shell.Editor.TextFiles;

namespace Codalus.Shell;

/// <summary>What Find Duplicate Code looks at: everything, the active file's project, or what is selected in the editor.</summary>
public enum DuplicateCodeScope
{
    Solution,
    Project,
    Selection,
}

/// <summary>Analyze → Find Duplicate Code (M86, ADR 0165): the search, the comparison of two places and Extract Method across them.</summary>
public sealed partial class ShellHost
{
    public DuplicateCodeViewModel DuplicateCode { get; private set; } = null!;

    /// <summary>Searches and shows the results in the Duplicate Code window.</summary>
    public Task FindDuplicateCodeAsync(DuplicateCodeScope scope)
    {
        TextDocumentIdentifier? document = null;
        Codalus.LanguageServices.Protocol.Range? range = null;
        string? of = null;
        if (scope != DuplicateCodeScope.Solution)
        {
            if (ActiveEditor is not { Model: { LanguageId: CSharpLanguageId or VisualBasicLanguageId } model, Controller.Editor: { } editor })
            {
                StatusBar.ShowMessage(Localizer.Get("msg.duplicateCode.openAFile", "Open a C# or Visual Basic file first: the search is in its project."), TimeSpan.FromSeconds(5));
                return Task.CompletedTask;
            }

            document = new TextDocumentIdentifier(model.Uri);
            of = Path.GetFileName(model.Path);
            if (scope == DuplicateCodeScope.Selection)
            {
                if (editor.SelectionLength == 0)
                {
                    StatusBar.ShowMessage(Localizer.Get("msg.duplicateCode.selectCode", "Select the code to find copies of first."), TimeSpan.FromSeconds(5));
                    return Task.CompletedTask;
                }

                range = new(model.PositionAt(editor.SelectionStart), model.PositionAt(editor.SelectionStart + editor.SelectionLength));
                of = $"{of}:{range.Start.Line + 1}–{range.End.Line + 1}";
            }
            else if (ProjectOf(model.Path) is { } project)
            {
                of = Path.GetFileNameWithoutExtension(project);
            }
        }

        Layout.ShowToolWindow(DuplicateCodeViewModel.ToolWindowId, focus: false);
        return DuplicateCode.FindAsync(new DuplicateCodeSearch(scope, document, range, of));
    }

    internal Task<DuplicateCodeResult?> DuplicateCodeAsync(DuplicateCodeParams p, CancellationToken cancellationToken) =>
        Languages.RunningClient(CSharpLanguageId) is { } client ? client.DuplicateCodeAsync(p, cancellationToken) : Task.FromResult<DuplicateCodeResult?>(null);

    internal Task OpenDuplicateAsync(DuplicateCodePlace place) => OpenLocationWithHistoryAsync(place.Location);

    /// <summary>Two places of a group side by side.</summary>
    internal Task CompareDuplicatesAsync(DuplicateCodePlace left, DuplicateCodePlace right)
    {
        static string PathOf(DuplicateCodePlace place) => DuplicateCodeViewModel.PathOf(place) ?? place.Location.Uri;
        static string Title(DuplicateCodePlace place) => string.Create(CultureInfo.InvariantCulture, $"{DuplicateCodeViewModel.MemberOf(place)}:{place.Location.Range.Start.Line + 1}");
        return OpenTextDiffAsync(PathOf(right), Title(left), DuplicateCodeViewModel.Unindented(left), Title(right), DuplicateCodeViewModel.Unindented(right), PathOf(left));
    }

    /// <summary>
    /// Extract Method for a place, which the group's others call too where they do the same: asks for the name, shows what
    /// changes, and applies it as one undo step. True: the code changed.
    /// </summary>
    internal async Task<bool> ExtractDuplicateAsync(DuplicateCodePlace place, IReadOnlyList<DuplicateCodePlace> others)
    {
        var title = Localizer.Get("msg.duplicateCode.extractTitle", "Extract Method");
        if (Languages.RunningClient(CSharpLanguageId) is not { } client || DocumentUris.ToPath(place.Location.Uri) is not { } path)
        {
            return false;
        }

        DuplicateCodePlace[] places = [place, .. others];
        foreach (var file in places.Select(p => DocumentUris.ToPath(p.Location.Uri)).OfType<string>().Distinct(SolutionPaths.Comparer))
        {
            var text = OpenTextOf(file) ?? (File.Exists(file) ? (await TextFiles.ReadAsync(file, _lifetime.Token).ConfigureAwait(true)).Text : string.Empty);
            var document = new AvaloniaEdit.Document.TextDocument(text);
            if (places.Any(p => SolutionPaths.Comparer.Equals(DocumentUris.ToPath(p.Location.Uri), file) && TextAt(document, p.Location.Range) != p.Text))
            {
                await Dialogs.ShowAsync(new DialogRequest(title, Localizer.Format("msg.duplicateCode.changed", "{0} changed since the search. Find the duplicate code again, then extract the method.", Path.GetFileName(file)), [Localizer.Get("msg.duplicateCode.ok", "OK")])
                {
                    Icon = "duplicate",
                }).ConfigureAwait(true);
                return false;
            }
        }

        await OpenDuplicateAsync(place).ConfigureAwait(true); // the code that changes is in view, and Undo takes it back
        var options = FormattingOptionsFor(path);
        ExtractDuplicateParams Ask(string? name) => new([.. places.Select(p => p.Location)], name, options);
        var result = await client.ExtractDuplicateAsync(Ask(null), _lifetime.Token).ConfigureAwait(true);
        if (result?.Edit is null)
        {
            await Dialogs.ShowAsync(new DialogRequest(title, Localizer.Get("msg.duplicateCode.cannotExtract",
                "This code can't be a method by itself: it isn't in a type, or it leaves the code around it (a return on one path, a break, a yield), or sets more than a method can give back. Try another place of the group, or compare them and change the code by hand."), [Localizer.Get("msg.duplicateCode.ok", "OK")])
            {
                Icon = "duplicate",
                Context = DuplicateCodeViewModel.Name(place),
            }).ConfigureAwait(true);
            return false;
        }

        var next = Localizer.Get("msg.duplicateCode.preview", "Preview Changes");
        var cancel = Localizer.Get("msg.refactoring.cancel", "Cancel");
        var name = result.Name;
        var taken = false;
        while (true)
        {
            var called = result.Places.Count(s => s == ExtractDuplicateStates.Replaced);
            var message = called == places.Length
                ? Localizer.Format("msg.duplicateCode.extractAll", "Makes the code a method of {0}, called in each of the {1} places. Its name:", result.Type, called)
                : called == 1 ? Localizer.Format("msg.duplicateCode.extractOne", "Makes the code a method of {0}, called only in this place: no other place can call it, so the duplicate stays. Its name:", result.Type)
                : Localizer.Format("msg.duplicateCode.extractSome", "Makes the code a method of {0}, called in {1} of the {2} places. Its name:", result.Type, called, places.Length);
            if (taken)
            {
                message = Localizer.Format("msg.duplicateCode.nameTaken", "{0} already has a member called {1}.", result.Type, name) + " " + message;
            }

            var answer = await Dialogs.ShowAsync(new DialogRequest(title, message, [next, cancel])
            {
                Icon = "duplicate",
                Context = DuplicateCodeViewModel.Name(place),
                Input = name,
                InputSelection = (0, name.Length),
                Validate = text => IsIdentifier(text) ? null : Localizer.Get("msg.duplicateCode.notAName", "Not a valid method name."),
                Details = called == places.Length ? null : [.. places.Zip(result.Places).Where(p => p.Second != ExtractDuplicateStates.Replaced)
                    .Select(p => new DetailLine($"{DuplicateCodeViewModel.Name(p.First)}: {Why(p.Second)}", "note"))],
            }).ConfigureAwait(true);
            if (answer.Button != next || answer.Input is not { } typed)
            {
                return false;
            }

            name = typed;
            var named = await client.ExtractDuplicateAsync(Ask(name), _lifetime.Token).ConfigureAwait(true);
            if (named?.Edit is not { } edit)
            {
                return false;
            }

            result = named;
            taken = named.NameTaken;
            if (taken)
            {
                continue;
            }

            var preview = await FixAllPreviewAsync(edit).ConfigureAwait(true);
            var apply = Localizer.Get("msg.refactoring.apply", "Apply");
            var choice = await Dialogs.ShowAsync(new DialogRequest(title, preview.Message, [apply, cancel])
            {
                Icon = "duplicate",
                Context = $"{result.Type}.{name}",
                Details = preview.Details,
            }).ConfigureAwait(true);
            return choice.Button == apply && await ApplyWorkspaceEditAsync(edit).ConfigureAwait(true);
        }
    }

    private static string Why(string state) => state switch
    {
        ExtractDuplicateStates.OtherType => Localizer.Get("msg.duplicateCode.whyOtherType", "in another type or file, so it stays as it is"),
        ExtractDuplicateStates.Different => Localizer.Get("msg.duplicateCode.whyDifferent", "does something else (another value, member or statement), so it stays as it is"),
        _ => Localizer.Get("msg.duplicateCode.whyUnsupported", "can't be a call by itself, so it stays as it is"),
    };

    private static string? TextAt(AvaloniaEdit.Document.TextDocument document, Codalus.LanguageServices.Protocol.Range range)
    {
        if (range.End.Line >= document.LineCount)
        {
            return null;
        }

        var start = document.GetLineByNumber(range.Start.Line + 1).Offset + range.Start.Character;
        var end = document.GetLineByNumber(range.End.Line + 1).Offset + range.End.Character;
        return start <= end && end <= document.TextLength ? document.GetText(start, end - start) : null;
    }

    // ------------------------------------------------------------------ the agents' tool

    /// <summary><c>find_duplicate_code</c>: the groups as text. A place outside the workspace or in an excluded file is left out, and a group with it when one place is left.</summary>
    private async Task<string> DuplicateCodeTextAsync(JsonElement args, string? root, CancellationToken cancellationToken)
    {
        TextDocumentIdentifier? document = null;
        Codalus.LanguageServices.Protocol.Range? range = null;
        if (Str(args, "path") is { Length: > 0 })
        {
            document = new TextDocumentIdentifier(DocumentUris.FromPath(RequiredPath(args, "path", root)));
            if (Int(args, "line") is { } line)
            {
                var end = Math.Max(line, Int(args, "endLine") ?? line);
                range = new(new Position(Math.Max(line, 1) - 1, 0), new Position(Math.Max(end, 1), 0)); // whole lines
            }
        }

        var minimum = Int(args, "minimumStatements") ?? 6;
        var limit = Math.Clamp(Int(args, "limit") ?? 30, 1, 200);
        if (await DuplicateCodeAsync(new DuplicateCodeParams(document, range, minimum, Bool(args, "smallEdits") ?? true ? DuplicateCodeViewModel.SmallEditsSimilarity : 1), cancellationToken).ConfigureAwait(true) is not { } result)
        {
            throw new IdeToolException("The C# language service isn't running: open a solution first.");
        }

        var groups = new List<string>();
        foreach (var group in result.Groups)
        {
            var places = new List<string>();
            foreach (var place in group.Places)
            {
                if (DocumentUris.ToPath(place.Location.Uri) is { } path && IsInWorkspace(path, root) && !await IsExcludedAsync(path, root, cancellationToken).ConfigureAwait(true))
                {
                    places.Add(string.Create(CultureInfo.InvariantCulture, $"  {Relative(path, root)}:{place.Location.Range.Start.Line + 1}-{place.Location.Range.End.Line + 1} {(place.Member.Length > 0 ? place.Member : "(top-level statements)")}"));
                }
            }

            if (places.Count > 1)
            {
                var alike = group.Kind switch
                {
                    DuplicateCodeKinds.Exact => "the same",
                    DuplicateCodeKinds.Renamed => "the same but for names or values",
                    _ => string.Create(CultureInfo.InvariantCulture, $"{Math.Floor(group.Similarity * 100)}% the same"),
                };
                groups.Add(string.Create(CultureInfo.InvariantCulture, $"{group.Statements} statements, {alike}:\n{string.Join('\n', places)}"));
            }
        }

        return groups.Count == 0 ? $"No duplicate code ({result.Files} files read)."
            : string.Create(CultureInfo.InvariantCulture, $"Groups of duplicate code: {groups.Count}, the most copied first{(groups.Count > limit ? $" (the first {limit} listed)" : "")}\n") + string.Join('\n', groups.Take(limit));
    }
}

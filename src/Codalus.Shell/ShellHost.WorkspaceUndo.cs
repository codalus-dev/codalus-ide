using Codalus.LanguageServices.Protocol;
using Codalus.Shell.Editor;
using Codalus.Workbench.Localization;

namespace Codalus.Shell;

/// <summary>One file of a <see cref="WorkspaceTransaction"/>: its text before and after, null where it didn't exist.</summary>
/// <param name="Path">Where the file was before the edit.</param>
/// <param name="FinalPath">Where it is after the edit (the same unless the edit renamed it).</param>
public sealed record WorkspaceFileChange(string Path, string FinalPath, string? Before, string? After, TextFileFormat Format);

/// <summary>
/// An applied workspace edit that undoes and redoes as one step in every file it changed, open or closed, created,
/// renamed or deleted (D71). The Class Designer keeps them on its undo stack; refactorings can too.
/// </summary>
public sealed class WorkspaceTransaction(string title, IReadOnlyList<WorkspaceFileChange> files)
{
    public string Title { get; } = title;

    public IReadOnlyList<WorkspaceFileChange> Files { get; } = files;
}

public sealed partial class ShellHost
{
    /// <summary>
    /// Applies a workspace edit as <see cref="ApplyWorkspaceEditAsync"/> does, and returns what it did to each file so
    /// <see cref="UndoWorkspaceTransactionAsync"/> can put it back; null when it couldn't be applied.
    /// </summary>
    public async Task<WorkspaceTransaction?> ApplyWorkspaceTransactionAsync(string title, WorkspaceEdit edit)
    {
        var renames = new Dictionary<string, string>(SolutionPaths.Comparer);
        foreach (var operation in edit.ResourceOperations)
        {
            if (operation.Kind == ResourceOperationKinds.Rename && DocumentUris.ToPath(operation.Uri) is { } from && operation.NewUri is { } to && DocumentUris.ToPath(to) is { } toPath)
            {
                renames[from] = toPath;
            }
        }

        var paths = edit.DocumentChanges.Select(c => DocumentUris.ToPath(c.TextDocument.Uri))
            .Concat(edit.ResourceOperations.Select(o => DocumentUris.ToPath(o.Uri)))
            .OfType<string>()
            .Distinct(SolutionPaths.Comparer)
            .ToList();
        var before = new List<(string Path, string? Text, TextFileFormat Format)>();
        foreach (var path in paths)
        {
            var (text, format) = await CurrentTextAsync(path).ConfigureAwait(true);
            before.Add((path, text, format));
        }

        if (!await ApplyWorkspaceEditAsync(edit, quiet: true).ConfigureAwait(true))
        {
            return null;
        }

        var files = new List<WorkspaceFileChange>();
        foreach (var (path, text, format) in before)
        {
            var finalPath = renames.GetValueOrDefault(path, path);
            var (after, afterFormat) = await CurrentTextAsync(finalPath).ConfigureAwait(true);
            files.Add(new WorkspaceFileChange(path, finalPath, text, after, text is null ? afterFormat : format));
        }

        return new WorkspaceTransaction(title, files);
    }

    /// <summary>
    /// Undoes (or redoes) a transaction in every file, as one step. Refused, changing nothing, when a file has changed
    /// since (the user is told which); open files change in the editor and stay unsaved, closed ones on disk.
    /// </summary>
    public async Task<bool> UndoWorkspaceTransactionAsync(WorkspaceTransaction transaction, bool redo = false)
    {
        // Every file must be as the transaction left it (or, to redo, as it found it).
        var changed = new List<string>();
        foreach (var file in transaction.Files)
        {
            var (path, expected) = redo ? (file.Path, file.Before) : (file.FinalPath, file.After);
            var (text, _) = await CurrentTextAsync(path).ConfigureAwait(true);
            if (!string.Equals(text, expected, StringComparison.Ordinal))
            {
                changed.Add(Path.GetFileName(path));
            }
        }

        if (changed.Count > 0)
        {
            Workbench.Notifications.Warning(redo
                ? Localizer.Format("msg.workspaceUndo.cantRedo", "{0} can't be redone: these files have changed since: {1}", transaction.Title, string.Join(", ", changed))
                : Localizer.Format("msg.workspaceUndo.cantUndo", "{0} can't be undone: these files have changed since: {1}", transaction.Title, string.Join(", ", changed)));
            return false;
        }

        var failed = new List<string>();
        try
        {
            if (redo)
            {
                // The texts where the files were, then the renames, as the edit did it.
                foreach (var file in transaction.Files)
                {
                    await SetFileTextAsync(file.Path, file.After, file.Format).ConfigureAwait(true);
                }

                foreach (var file in transaction.Files.Where(f => f.FinalPath != f.Path && f.After is not null))
                {
                    await MoveFileAsync(file.Path, file.FinalPath).ConfigureAwait(true);
                }
            }
            else
            {
                foreach (var file in transaction.Files.Where(f => f.FinalPath != f.Path && f.After is not null))
                {
                    await MoveFileAsync(file.FinalPath, file.Path).ConfigureAwait(true);
                }

                foreach (var file in transaction.Files)
                {
                    await SetFileTextAsync(file.Path, file.Before, file.Format).ConfigureAwait(true);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Rpc.JsonRpcRemoteException or Rpc.JsonRpcConnectionLostException)
        {
            failed.Add(ex.Message);
        }

        if (failed.Count > 0)
        {
            Workbench.Notifications.Warning(Localizer.Format("msg.workspaceUndo.failed", "{0} was only partly undone: {1}", transaction.Title, string.Join(", ", failed)));
            return false;
        }

        return true;
    }

    /// <summary>A file's text: the editor's when it's open, else the disk's; null when it doesn't exist.</summary>
    internal async Task<(string? Text, TextFileFormat Format)> CurrentTextAsync(string path)
    {
        if (_models.TryGetValue(path, out var model))
        {
            return (model.Text.Text, model.Format);
        }

        if (!File.Exists(path))
        {
            return (null, TextFileFormat.Default);
        }

        var (text, format) = await TextFiles.ReadAsync(path, CancellationToken.None).ConfigureAwait(true);
        return (text, format);
    }

    /// <summary>
    /// Puts a file's text back: into the editor's buffer as one undo step when it's open (only the lines that differ, so
    /// the caret stays), else on disk in its format; null deletes the file (closing its editor).
    /// </summary>
    private async Task SetFileTextAsync(string path, string? text, TextFileFormat format)
    {
        if (text is null)
        {
            if (Editors.FirstOrDefault(e => SolutionPaths.Comparer.Equals(e.Model.Path, path)) is { } open)
            {
                open.Model.Text.UndoStack.MarkAsOriginalFile(); // nothing to save: the file goes
                Layout.CloseDocument(open);
            }

            if (Solutions.IsOpen && File.Exists(path))
            {
                await Solutions.DeleteAsync([path], CancellationToken.None).ConfigureAwait(true);
            }

            if (File.Exists(path))
            {
                File.Delete(path);
            }

            return;
        }

        if (_models.TryGetValue(path, out var model))
        {
            var current = model.Text.Text;
            if (!string.Equals(current, text, StringComparison.Ordinal))
            {
                var (offset, removed, inserted) = DifferingSpan(current, text);
                model.Text.Replace(offset, removed, text.Substring(offset, inserted));
            }

            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await TextFiles.WriteAsync(path, text, format, CancellationToken.None).ConfigureAwait(true);
    }

    /// <summary>Renames a file as the edit's own renames are done (project items follow); an open editor follows it.</summary>
    private Task MoveFileAsync(string from, string to) =>
        ApplyResourceOperationAsync(new ResourceOperation(ResourceOperationKinds.Rename, DocumentUris.FromPath(from), DocumentUris.FromPath(to)), from);

    /// <summary>The span of <paramref name="before"/> that differs from <paramref name="after"/>: its offset, its length, and the length it has in <paramref name="after"/>.</summary>
    internal static (int Offset, int Removed, int Inserted) DifferingSpan(string before, string after)
    {
        var prefix = 0;
        var limit = Math.Min(before.Length, after.Length);
        while (prefix < limit && before[prefix] == after[prefix])
        {
            prefix++;
        }

        var suffix = 0;
        while (suffix < limit - prefix && before[before.Length - 1 - suffix] == after[after.Length - 1 - suffix])
        {
            suffix++;
        }

        return (prefix, before.Length - prefix - suffix, after.Length - prefix - suffix);
    }
}

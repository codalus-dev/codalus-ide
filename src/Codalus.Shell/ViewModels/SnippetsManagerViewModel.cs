using System.Collections.ObjectModel;
using System.Windows.Input;
using Codalus.Shell.Infrastructure;
using Codalus.Workbench.Localization;
using Codalus.Workbench.Snippets;

namespace Codalus.Shell.ViewModels;

/// <summary>A snippet in the Code Snippets Manager, with its check box: unchecked, it's turned off (#692).</summary>
public sealed class SnippetRowViewModel(Snippet snippet, bool isEnabled, Action<SnippetRowViewModel, bool>? toggled = null) : ObservableObject
{
    private bool _isEnabled = isEnabled;

    public Snippet Snippet { get; } = snippet;

    public string Name => Snippet.Name;

    public string Prefixes => string.Join(", ", Snippet.Prefixes);

    /// <summary>Where it comes from: built in, yours, or a plugin's id.</summary>
    public string Source => Snippet.Source switch
    {
        "builtin" => Localizer.Get("msg.snippetsManager.sourceBuiltIn", "Built in"),
        "user" => Localizer.Get("msg.snippetsManager.sourceYours", "Yours"),
        var plugin => plugin,
    };

    public string Description => Snippet.Description ?? string.Empty;

    public bool IsUser => Snippet.Source == "user";

    /// <summary>Offered in completion, Insert Snippet and Surround With; unchecking turns it off in the user's settings.</summary>
    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (SetField(ref _isEnabled, value))
            {
                OnPropertyChanged(nameof(AccessibleName));
                OnPropertyChanged(nameof(RowOpacity));
                toggled?.Invoke(this, value);
            }
        }
    }

    /// <summary>Shows the state the registry has (a change from elsewhere), without writing it back.</summary>
    internal void Show(bool enabled)
    {
        if (SetField(ref _isEnabled, enabled, nameof(IsEnabled)))
        {
            OnPropertyChanged(nameof(AccessibleName));
            OnPropertyChanged(nameof(RowOpacity));
        }
    }

    /// <summary>A snippet turned off is dimmed.</summary>
    public double RowOpacity => _isEnabled ? 1 : 0.6;

    public string AccessibleName => _isEnabled
        ? $"{Name} ({Prefixes}), {Source}"
        : Localizer.Format("msg.snippetsManager.accessibleOff", "{0} ({1}), {2}, off", Name, Prefixes, Source);
}

/// <summary>
/// Tools → Code Snippets Manager (deferred from M12b): every language's snippets, built in, from plugins and yours (yours
/// replace others of the same name), with their prefixes and bodies; open your snippet file for the language, import
/// the classic IDE's <c>.snippet</c> files, copy a snippet to yours to change it, and remove one of yours. Each row's check
/// box turns a snippet off or on, and one above them the completion list's snippets (#692).
/// </summary>
public sealed class SnippetsManagerViewModel : ObservableObject, ILoadable
{
    private readonly ShellHost _shell;
    private string _language = string.Empty;
    private string _search = string.Empty;
    private SnippetRowViewModel? _selected;
    private string? _status;

    public SnippetsManagerViewModel(ShellHost shell, string? language)
    {
        _shell = shell;
        _language = language ?? string.Empty;
        OpenUserSnippetsCommand = new RelayCommand(() => _ = _shell.OpenUserSnippetsAsync(Language.Length > 0 && Language != "*" ? Language : null), () => Language.Length > 0);
        ImportCommand = new RelayCommand(() => _ = ImportAsync());
        CopyToUserCommand = new RelayCommand(() => CopyToUser(), () => _selected is { IsUser: false });
        RemoveCommand = new RelayCommand(() => _ = RemoveAsync(), () => _selected is { IsUser: true });
        shell.Workbench.Snippets.Changed += (_, _) => Ui.Post(Refresh);
        shell.Workbench.Settings.Changed += (_, e) =>
        {
            if (e.Affects(Editor.EditorOptions.SnippetSuggestionsKey))
            {
                Ui.Post(() => OnPropertyChanged(nameof(SnippetSuggestions)));
            }
        };
    }

    /// <summary>The completion list offers snippets (<c>editor.snippetSuggestions</c>); Insert Snippet and Surround With do either way.</summary>
    public bool SnippetSuggestions
    {
        get => _shell.SnippetSuggestions;
        set
        {
            if (value != _shell.SnippetSuggestions)
            {
                _ = _shell.SetSnippetSuggestionsAsync(value);
            }
        }
    }

    public ObservableCollection<string> Languages { get; } = [];

    public ObservableCollection<SnippetRowViewModel> Snippets { get; } = [];

    public ICommand OpenUserSnippetsCommand { get; }

    public ICommand ImportCommand { get; }

    public ICommand CopyToUserCommand { get; }

    public ICommand RemoveCommand { get; }

    public string Language
    {
        get => _language;
        set
        {
            if (SetField(ref _language, value ?? string.Empty))
            {
                Refresh();
            }
        }
    }

    public string Search
    {
        get => _search;
        set
        {
            if (SetField(ref _search, value ?? string.Empty))
            {
                Refresh();
            }
        }
    }

    public SnippetRowViewModel? Selected
    {
        get => _selected;
        set
        {
            if (SetField(ref _selected, value))
            {
                OnPropertyChanged(nameof(Body));
                OnPropertyChanged(nameof(HasSelection));
                ((RelayCommand)CopyToUserCommand).RaiseCanExecuteChanged();
                ((RelayCommand)RemoveCommand).RaiseCanExecuteChanged();
            }
        }
    }

    public bool HasSelection => _selected is not null;

    /// <summary>The selected snippet's body, as written.</summary>
    public string Body => _selected?.Snippet.Body ?? string.Empty;

    public string? Status
    {
        get => _status;
        private set => SetField(ref _status, value);
    }

    public Task LoadAsync()
    {
        Refresh();
        return Task.CompletedTask;
    }

    private void Refresh()
    {
        var languages = _shell.Workbench.Snippets.Languages();
        if (!languages.SequenceEqual(Languages))
        {
            Languages.Clear();
            foreach (var language in languages)
            {
                Languages.Add(language);
            }
        }

        if (_language.Length == 0 || !Languages.Contains(_language))
        {
            _language = Languages.Contains("csharp") ? "csharp" : Languages.FirstOrDefault() ?? string.Empty;
            OnPropertyChanged(nameof(Language));
        }

        var registry = _shell.Workbench.Snippets;
        var snippets = registry.For(_language, includeDisabled: true).Where(Matches).ToList();
        if (snippets.SequenceEqual(Snippets.Select(s => s.Snippet)))
        {
            // Only which are turned off changed (a check box, the settings file): the rows stay, with their focus.
            foreach (var row in Snippets)
            {
                row.Show(!registry.IsDisabled(row.Snippet));
            }
        }
        else
        {
            var selected = _selected?.Name;
            Snippets.Clear();
            foreach (var snippet in snippets)
            {
                Snippets.Add(new SnippetRowViewModel(snippet, !registry.IsDisabled(snippet), (row, enabled) => _ = _shell.SetSnippetEnabledAsync(row.Snippet, enabled)));
            }

            Selected = Snippets.FirstOrDefault(s => s.Name == selected) ?? Snippets.FirstOrDefault();
        }

        ((RelayCommand)OpenUserSnippetsCommand).RaiseCanExecuteChanged();
        var count = Snippets.Count == 1 ? Localizer.Get("msg.snippetsManager.oneSnippet", "1 snippet") : Localizer.Format("msg.snippetsManager.snippetCount", "{0} snippets", Snippets.Count);
        var off = Snippets.Count(s => !s.IsEnabled);
        Status = off == 0 ? count : Localizer.Format("msg.snippetsManager.countAndOff", "{0}, {1} turned off", count, off);
    }

    /// <summary>Turns the selected snippet off, or on again (Space on its row).</summary>
    public void ToggleSelected()
    {
        if (_selected is { } row)
        {
            row.IsEnabled = !row.IsEnabled;
        }
    }

    private bool Matches(Snippet snippet) =>
        _search.Trim() is not { Length: > 0 } query
        || snippet.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
        || snippet.Prefixes.Any(p => p.Contains(query, StringComparison.OrdinalIgnoreCase))
        || snippet.Description?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;

    private async Task ImportAsync()
    {
        await _shell.ImportVisualStudioSnippetsAsync().ConfigureAwait(true);
        Refresh();
    }

    /// <summary>Copies the selected snippet into your snippet file for its language, where you can change it.</summary>
    public void CopyToUser()
    {
        if (_selected?.Snippet is not { } snippet)
        {
            return;
        }

        _shell.ImportSnippets([snippet with { Source = "user", Language = snippet.Language == "*" ? _language : snippet.Language }]);
        Status = Localizer.Format("msg.snippetsManager.copiedToYourSnippets", "Copied '{0}' to your snippets; yours replaces it.", snippet.Name);
    }

    /// <summary>Removes the selected snippet of yours (after asking).</summary>
    public async Task RemoveAsync()
    {
        if (_selected is not { IsUser: true, Snippet: var snippet })
        {
            return;
        }

        if (!await _shell.Dialogs.ConfirmAsync(Localizer.Get("msg.snippetsManager.removeSnippet", "Remove Snippet"), Localizer.Format("msg.snippetsManager.removeYourSnippet", "Remove your snippet '{0}'?", snippet.Name), Localizer.Get("msg.snippetsManager.remove", "Remove"), danger: true).ConfigureAwait(true))
        {
            return;
        }

        _shell.RemoveUserSnippet(snippet);
        Status = Localizer.Format("msg.snippetsManager.removedSnippet", "Removed '{0}'.", snippet.Name);
    }
}

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Codalus.LanguageServices.Host.Features;
using Codalus.LanguageServices.Protocol;
using Codalus.Rpc;
using Codalus.Workbench.Localization.Internal;
using Microsoft.CodeAnalysis;

namespace Codalus.LanguageServices.Host;

/// <summary>
/// The language host's side of the protocol (docs/protocol.md): LSP for C# plus the <c>codalus/</c> project
/// extensions. Notifications (edits, project updates) are applied in arrival order, and each request reads the
/// solution as it is when the request arrives, so it observes every earlier edit.
/// </summary>
internal sealed class LanguageServer : IAsyncDisposable
{
    private readonly JsonRpcConnection _connection;
    private readonly WorkspaceManager _workspace = new();
    private readonly CompletionFeature _completion = new();
    private readonly Razor.RazorFeatures _razor;
    private readonly CodeActionsFeature _codeActions;
    private readonly CodeCleanupFeature _cleanup;
    private readonly HotReloadFeature _hotReload;
    private readonly ExpressionCompilerFeature _expressions;
    private readonly DiagnosticsService _diagnostics;
    private readonly AnalysisSolution _analysis;
    private readonly Xaml.XamlDiagnostics _xamlDiagnostics;
    private readonly Godot.GodotChecks _godot;
    private readonly TaskCompletionSource _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _stopping = new();
    private readonly LoadingWarmUp _loadingWarmUp;

    public LanguageServer(JsonRpcConnection connection)
    {
        _connection = connection;
        _razor = new Razor.RazorFeatures(_completion, message => Log(MessageType.Log, message));
        _analysis = new AnalysisSolution(_workspace, message => Log(MessageType.Log, message));
        _loadingWarmUp = new LoadingWarmUp(_workspace, _stopping.Token, message => Log(MessageType.Log, message));
        _diagnostics = new DiagnosticsService(_workspace, _analysis, p => Notify(Methods.PublishDiagnostics, p, ProtocolJsonContext.Default.PublishDiagnosticsParams), message => Log(MessageType.Warning, message));
        _xamlDiagnostics = new Xaml.XamlDiagnostics(_workspace, p => Notify(Methods.PublishDiagnostics, p, ProtocolJsonContext.Default.PublishDiagnosticsParams), message => Log(MessageType.Warning, message));
        _codeActions = new CodeActionsFeature(_diagnostics, message => Log(MessageType.Log, message));

        // A Godot game's open C# is checked again when its scenes or settings change (ADR 0121).
        _godot = new Godot.GodotChecks(_workspace, _diagnostics, Godot.GodotGames.Shared);
        Godot.GodotGames.Shared.Log += message => Log(MessageType.Log, message);
        _cleanup = new CodeCleanupFeature(_diagnostics, message => Log(MessageType.Log, message));
        _hotReload = new HotReloadFeature(() => _workspace.CurrentSolution, () => _workspace.Loading);
        _expressions = new ExpressionCompilerFeature(() => _workspace.CurrentSolution, _workspace.DescribeProject, _workspace.MiscellaneousProjectId,
            project => _workspace.Loading || _workspace.IsIncomplete(project));
        // Ready only once the solution has loaded: a pass over the projects that arrived so far is not the whole solution.
        _diagnostics.BackgroundPassCompleted += (projects, documents, complete) =>
            _ = Notify(Methods.WorkspaceStatus, new WorkspaceStatusParams(complete ? WorkspaceStates.Ready : WorkspaceStates.Loading, projects, documents), ProtocolJsonContext.Default.WorkspaceStatusParams);
        _workspace.Log += (_, message) => Log(MessageType.Warning, message);
        _connection.Slow += (_, message) => Log(MessageType.Warning, message);
        // A notification that fails (a projects/update among them) left the workspace as it was without a word: said
        // now, in the Language Services channel.
        _connection.HandlerFailed += (_, ex) => Log(MessageType.Error, "A notification failed: " + ex);
        _workspace.FilesReloaded += (_, paths) => FilesReloaded(paths);
        _workspace.AnalyzersReloaded += (_, _) => ProjectsChanged();
    }

    /// <summary>
    /// Closed files changed on disk: the background pass, and the open documents checked again, since a file they don't
    /// show can change what they report (an <c>.editorconfig</c>'s severities and options, an additional file, a type in
    /// another file); until now they waited for an edit.
    /// </summary>
    private void FilesReloaded(IReadOnlyList<string> paths)
    {
        _ = Notify(Methods.FilesReloaded, new FilesReloadedParams([.. paths.Select(DocumentUris.FromPath)]), ProtocolJsonContext.Default.FilesReloadedParams);
        foreach (var path in _workspace.OpenPaths)
        {
            _diagnostics.DocumentChanged(path);
        }

        _xamlDiagnostics.OthersChanged();
        _diagnostics.ScheduleBackground();
    }

    public Task ExitRequested => _exit.Task;

    public void Register()
    {
        var json = ProtocolJsonContext.Default;
        _connection.OnRequest(Methods.Initialize, json.InitializeParams, json.InitializeResult, (p, _) =>
        {
            if (p.InitializationOptions is { ValueKind: JsonValueKind.Object } options)
            {
                ApplySettings(options);
            }

            // A client that asks for syntactic tokens again (the shell's editor) takes them for a file's first colors.
            _coldWait = p.Capabilities is { ValueKind: JsonValueKind.Object } capabilities
                && capabilities.TryGetProperty("experimental", out var experimental) && experimental.ValueKind == JsonValueKind.Object
                && experimental.TryGetProperty("codalusSyntacticTokens", out var wait) && wait.TryGetInt32(out var milliseconds) && milliseconds >= 0
                    ? TimeSpan.FromMilliseconds(milliseconds)
                    : null;

            var version = typeof(LanguageServer).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

            return Task.FromResult(new InitializeResult(
                new ServerCapabilities
                {
                    CompletionProvider = CompletionFeature.Options,
                    HoverProvider = true,
                    SignatureHelpProvider = SignatureHelpFeature.Options,
                    DefinitionProvider = true,
                    ImplementationProvider = true,
                    DocumentHighlightProvider = true,
                    FoldingRangeProvider = true,
                    SemanticTokensProvider = SemanticTokensFeature.Options,
                    ReferencesProvider = true,
                    RenameProvider = true,
                    CodeActionProvider = true,
                    DocumentFormattingProvider = true,
                    DocumentRangeFormattingProvider = true,
                    DocumentOnTypeFormattingProvider = FormattingFeature.OnTypeOptions,
                    WorkspaceSymbolProvider = true,
                    DocumentSymbolProvider = true,
                    CallHierarchyProvider = true,
                    TypeHierarchyProvider = true,
                    InlayHintProvider = true,
                    InlineValueProvider = true,
                    CodeLensProvider = new CodeLensOptions(ResolveProvider: true),
                    SelectionRangeProvider = true,
                },
                new ServerInfo("codalus-lshost", version)));
        });
        _connection.OnNotification(Methods.Initialized, json.EmptyObject, _ => { });
        _connection.OnRequest(Methods.Shutdown, async (_, _) =>
        {
            // The reference assemblies the last pass left for the next session, within the shutdown's time.
            await _diagnostics.FlushReferencesAsync(TimeSpan.FromSeconds(1.5)).ConfigureAwait(false);
            return (JsonElement?)null;
        });
        _connection.OnNotification(Methods.Exit, json.EmptyObject, _ => _exit.TrySetResult());
        _connection.OnNotification(Methods.DidChangeConfiguration, json.DidChangeConfigurationParams, p =>
        {
            if (p.Settings is { ValueKind: JsonValueKind.Object } settings)
            {
                ApplySettings(settings);
                _diagnostics.ScheduleBackground();
            }
        });

        // ------------------------------------------------------------ documents and projects

        _connection.OnNotification(Methods.DidOpen, json.DidOpenTextDocumentParams, p =>
        {
            if (DocumentUris.ToPath(p.TextDocument.Uri) is { } path)
            {
                _workspace.Open(path, p.TextDocument.Text, p.TextDocument.Version);
                _diagnostics.DocumentOpened(path);
                XamlChanged(path);
            }
        });
        _connection.OnNotification(Methods.DidChange, json.DidChangeTextDocumentParams, p =>
        {
            if (DocumentUris.ToPath(p.TextDocument.Uri) is { } path && _workspace.Change(path, p.TextDocument.Version, p.ContentChanges))
            {
                _analysis.DocumentChanged(path);
                _diagnostics.DocumentChanged(path);
                XamlChanged(path);
            }
        });
        _connection.OnNotification(Methods.DidClose, json.DidCloseTextDocumentParams, p =>
        {
            if (DocumentUris.ToPath(p.TextDocument.Uri) is { } path)
            {
                _workspace.Close(path);
                _diagnostics.DocumentClosed(path);
                if (Xaml.XamlContext.IsXaml(path))
                {
                    _xamlDiagnostics.DocumentClosed(path);
                }
            }
        });
        _connection.OnNotification(Methods.DidSave, json.DidSaveTextDocumentParams, _ => { });
        _connection.OnNotification(Methods.ProjectsUpdate, json.ProjectsUpdateParams, p =>
        {
            var loadingChanged = p.Loading is { } loading && _workspace.SetLoading(loading);
            if (p.Projects.Length > 0)
            {
                _workspace.UpdateProjects(p.Projects);
                _loadingWarmUp.ProjectsChanged(); // their files parsed while the rest loads
            }

            if (p.Projects.Length > 0 || loadingChanged)
            {
                ProjectsChanged();
            }
        });
        _connection.OnNotification(Methods.ProjectsRemove, json.ProjectsRemoveParams, p =>
        {
            _workspace.RemoveProjects(p.Paths);
            ProjectsChanged();
        });

        // Done before the next message is read: a debug session that starts after its build takes its Hot Reload
        // baseline with the generators of that build.
        _connection.OnNotification(Methods.ProjectsBuilt, json.ProjectsBuiltParams, _ => _workspace.RefreshAnalyzers());

        // ------------------------------------------------------------ features

        OnPosition(Methods.Completion, json.CompletionParams, json.CompletionList, p => (p.TextDocument, p.Position),
            async (document, offset, p, ct) => await _completion.CompleteAsync(document, offset, p.Context, ct).ConfigureAwait(false), new CompletionList(false, []),
            (mapping, offset, p, ct) => _razor.CompleteAsync(mapping, offset, p.Context, ct),
            async (xaml, offset, _, ct) => await Xaml.XamlCompletion.CompleteAsync(xaml, offset, _completion, ct).ConfigureAwait(false), Semantics.Analysis);
        _connection.OnRequest(Methods.CompletionResolve, json.CompletionItem, json.CompletionItem, (item, ct) => _completion.ResolveAsync(item, ct));
        OnPosition(Methods.Hover, json.TextDocumentPositionParams, json.Hover, p => (p.TextDocument, p.Position),
            (document, offset, _, ct) => HoverFeature.HoverAsync(document, offset, ct), null,
            (mapping, offset, _, ct) => _razor.HoverAsync(mapping, offset, ct),
            (xaml, offset, _, ct) => Xaml.XamlNavigation.HoverAsync(xaml, offset, ct), Semantics.Analysis);
        OnPosition(Methods.SignatureHelp, json.SignatureHelpParams, json.SignatureHelp, p => (p.TextDocument, p.Position),
            (document, offset, _, ct) => SignatureHelpFeature.SignatureHelpAsync(document, offset, ct), null,
            (mapping, offset, _, ct) => mapping.ToGenerated(offset) is { } generated ? SignatureHelpFeature.SignatureHelpAsync(generated.Document, generated.Offset, ct) : Task.FromResult<SignatureHelp?>(null),
            semantics: Semantics.Analysis);
        OnPosition(Methods.Definition, json.TextDocumentPositionParams, json.LocationArray, p => (p.TextDocument, p.Position),
            async (document, offset, _, ct) => await NavigationFeature.DefinitionAsync(document, offset, ct).ConfigureAwait(false), [],
            async (mapping, offset, _, ct) => await _razor.DefinitionAsync(mapping, offset, ct).ConfigureAwait(false),
            async (xaml, offset, _, ct) => await Xaml.XamlNavigation.DefinitionAsync(xaml, offset, ct).ConfigureAwait(false));
        OnPosition(Methods.Implementation, json.TextDocumentPositionParams, json.LocationArray, p => (p.TextDocument, p.Position),
            async (document, offset, _, ct) => await NavigationFeature.ImplementationAsync(document, offset, ct).ConfigureAwait(false), []);
        OnPosition(Methods.DocumentHighlight, json.TextDocumentPositionParams, json.DocumentHighlightArray, p => (p.TextDocument, p.Position),
            async (document, offset, _, ct) => await NavigationFeature.HighlightsAsync(document, offset, ct).ConfigureAwait(false), [],
            async (mapping, offset, _, ct) => await _razor.HighlightsAsync(mapping, offset, ct).ConfigureAwait(false), semantics: Semantics.Analysis);
        OnDocument(Methods.FoldingRange, json.FoldingRangeParams, json.FoldingRangeArray, p => p.TextDocument,
            async (document, _, ct) => await FoldingFeature.FoldingRangesAsync(document, ct).ConfigureAwait(false), [],
            (xaml, _, _) => Task.FromResult<FoldingRange[]?>(Xaml.XamlAnalysis.Folding(xaml)));
        OnDocument(Methods.SemanticTokensFull, json.SemanticTokensParams, json.SemanticTokens, p => p.TextDocument,
            async (document, _, ct) => await SemanticTokensFeature.TokensAsync(document, null, ct).ConfigureAwait(false), new SemanticTokens([]),
            razor: async (mapping, _, ct) => await Razor.RazorClassifier.TokensAsync(mapping, null, ct).ConfigureAwait(false), semantics: Semantics.Analysis,
            cold: (document, _, ct) => SemanticTokensFeature.SyntacticAsync(document, null, ct), answered: t => t.Data.Length > 0);
        OnDocument(Methods.SemanticTokensRange, json.SemanticTokensRangeParams, json.SemanticTokens, p => p.TextDocument,
            async (document, p, ct) => await SemanticTokensFeature.TokensAsync(document, p.Range, ct).ConfigureAwait(false), new SemanticTokens([]),
            razor: async (mapping, p, ct) => await Razor.RazorClassifier.TokensAsync(mapping, p.Range, ct).ConfigureAwait(false), semantics: Semantics.Analysis,
            cold: (document, p, ct) => SemanticTokensFeature.SyntacticAsync(document, p.Range, ct), answered: t => t.Data.Length > 0);
        OnDocument(Methods.DocumentOptions, json.DocumentOptionsParams, json.DocumentOptions, p => p.TextDocument,
            DocumentOptionsAsync, new DocumentOptions(null, null, null, null));
        OnPosition(Methods.References, json.ReferenceParams, json.LocationArray, p => (p.TextDocument, p.Position),
            async (document, offset, p, ct) => await ReferencesFeature.ReferencesAsync(document, offset, p.Context.IncludeDeclaration, ct).ConfigureAwait(false), [],
            async (mapping, offset, p, ct) => mapping.ToGenerated(offset) is { } generated
                ? await ReferencesFeature.ReferencesAsync(generated.Document, generated.Offset, p.Context.IncludeDeclaration, ct).ConfigureAwait(false)
                : []);
        OnPosition(Methods.PrepareRename, json.TextDocumentPositionParams, json.PrepareRenameResult, p => (p.TextDocument, p.Position),
            (document, offset, _, ct) => RenameFeature.PrepareAsync(document, offset, ct), null,
            razor: (mapping, offset, _, ct) => Razor.RazorRename.PrepareAsync(mapping, offset, ct),
            xaml:(xaml, offset, _, ct) => Xaml.XamlRename.PrepareAsync(xaml, offset, ct));
        OnPosition(Methods.Rename, json.RenameParams, json.WorkspaceEdit, p => (p.TextDocument, p.Position),
            (document, offset, p, ct) => RenameFeature.RenameAsync(document, offset, p.NewName, _workspace.Version, ct), null,
            razor: (mapping, offset, p, ct) => Razor.RazorRename.RenameAsync(mapping, offset, p.NewName, _workspace.Version, ct),
            xaml:(xaml, offset, p, ct) => Xaml.XamlRename.RenameAsync(xaml, offset, p.NewName, _workspace.Version, ct));
        OnDocument(Methods.CodeAction, json.CodeActionParams, json.CodeActionArray, p => p.TextDocument, async (document, p, ct) =>
        {
            var text = await document.GetTextAsync(ct).ConfigureAwait(false);
            return await _codeActions.ActionsAsync(document, Positions.ToSpan(text, p.Range), p.Options, ct).ConfigureAwait(false);
        }, [], async (xaml, p, ct) => await Xaml.XamlCodeActions.ActionsAsync(xaml, p.Range, _workspace.Version, ct).ConfigureAwait(false));
        _connection.OnRequest(Methods.CodeActionResolve, json.CodeAction, json.CodeAction, (action, ct) => _codeActions.ResolveAsync(action, _workspace.Version, ct));
        _connection.OnRequest(Methods.CodeActionOptions, json.CodeActionOptionsParams, json.CodeActionOptions, (p, _) => Task.FromResult(_codeActions.Options(p.Action)!));
        _connection.OnRequest(Methods.FixAllScopes, json.CodeActionOptionsParams, json.FixAllScopesResult, (p, _) => Task.FromResult(_codeActions.ScopesOf(p.Action)!));
        _connection.OnRequest(Methods.FixAll, json.FixAllParams, json.WorkspaceEdit,
            async (p, ct) => (await _codeActions.FixAllAsync(p.Action, p.Scope, _workspace.Version, ProgressOn(p.WorkDoneToken), ct).ConfigureAwait(false))!);
        OnDocument(Methods.Formatting, json.DocumentFormattingParams, json.TextEditArray, p => p.TextDocument,
            async (document, p, ct) => await FormattingFeature.FormatAsync(document, null, p.Options, ct).ConfigureAwait(false), [],
            (xaml, p, _) => Task.FromResult<TextEdit[]?>(Xaml.XamlAnalysis.Format(xaml, null, p.Options)));
        OnDocument(Methods.RangeFormatting, json.DocumentRangeFormattingParams, json.TextEditArray, p => p.TextDocument, async (document, p, ct) =>
        {
            var text = await document.GetTextAsync(ct).ConfigureAwait(false);
            return await FormattingFeature.FormatAsync(document, Positions.ToSpan(text, p.Range), p.Options, ct).ConfigureAwait(false);
        }, [], (xaml, p, _) => Task.FromResult<TextEdit[]?>(Xaml.XamlAnalysis.Format(xaml, p.Range, p.Options)));
        OnPosition(Methods.OnTypeFormatting, json.DocumentOnTypeFormattingParams, json.TextEditArray, p => (p.TextDocument, p.Position),
            async (document, offset, p, ct) => await FormattingFeature.OnTypeAsync(document, offset, p.Ch, p.Options, ct).ConfigureAwait(false), []);
        _connection.OnRequest(Methods.WorkspaceSymbol, json.WorkspaceSymbolParams, json.SymbolInformationArray, (p, ct) =>
            WorkspaceSymbolsFeature.SearchAsync(_workspace.CurrentSolution, _workspace.MiscellaneousProjectId, p.Query, ct));
        _connection.OnRequest(Methods.SymbolIndex, json.SymbolIndexParams, json.SymbolIndexResult, (p, ct) =>
            SymbolIndexFeature.IndexAsync(_workspace.CurrentSolution, _workspace.MiscellaneousProjectId, p.Uris, ct));
        _connection.OnRequest(Methods.ExternalSymbols, json.ExternalSymbolsParams, json.SymbolInformationArray, (p, ct) =>
            SymbolIndexFeature.ExternalAsync(_workspace.CurrentSolution, _workspace.MiscellaneousProjectId, p.Query, p.Limit, ct));
        _connection.OnRequest(Methods.DecompileModule, json.DecompileModuleParams, json.DecompileModuleResult, (p, ct) => Task.Run(() => ModuleDecompiler.Decompile(p, ct), ct));
        _connection.OnRequest(Methods.MetadataText, json.MetadataTextParams, json.MetadataText, (p, _) => Task.FromResult(MetadataFeature.Text(p.TextDocument.Uri)!));
        OnDocument(Methods.SourceGeneratedText, json.SourceGeneratedTextParams, json.SourceGeneratedText, p => p.TextDocument,
            (document, _, ct) => GeneratedTextAsync(document, ct), null);
        _connection.OnRequest(Methods.GeneratedDocuments, json.GeneratedDocumentsParams, json.GeneratedDocumentsResult, GeneratedDocumentsAsync);
        _connection.OnRequest(Methods.Browse, json.BrowseParams, json.BrowseResult, async (p, ct) =>
            ProjectOf(p.Project) is { } project ? await ObjectBrowserFeature.BrowseAsync(project, p, ct).ConfigureAwait(false) : new BrowseResult([]));
        _connection.OnRequest(Methods.BrowseDescribe, json.BrowseDescribeParams, json.BrowseDescription, async (p, ct) =>
            ProjectOf(p.Project) is { } project ? await ObjectBrowserFeature.DescribeAsync(project, p.Id, ct).ConfigureAwait(false) : null);
        _connection.OnRequest(Methods.ApiSymbols, json.ApiSymbolsParams, json.ApiSymbolsResult, async (p, ct) =>
            ProjectOf(p.Project) is { } project ? await ApiSymbolsFeature.DescribeAsync(project, p, ct).ConfigureAwait(false) : new ApiSymbolsResult([]));
        _connection.OnRequest(Methods.ApiReleasedDefinition, json.ApiSymbolsParams, json.Location, async (p, ct) =>
            (ProjectOf(p.Project) is { } project ? await ApiSymbolsFeature.LocateReleasedAsync(project, p, ct).ConfigureAwait(false) : null)!);
        _connection.OnRequest(Methods.TestCandidates, json.TestCandidatesParams, json.TestCandidatesResult, (p, ct) =>
            TestCandidatesFeature.FindAsync(_workspace.CurrentSolution, p.TextDocuments, _workspace.Loading, ct));
        _connection.OnRequest(Methods.TypeOutline, json.TypeOutlineParams, json.TypeOutline, async (p, ct) =>
            (await TypeOutlineFeature.OutlineAsync(_workspace.CurrentSolution, p.TextDocument.Uri, p.Position, ct).ConfigureAwait(false))!);

        // ------------------------------------------------------------ M12: structure, hierarchies, inline information

        OnDocument(Methods.DocumentSymbol, json.DocumentSymbolParams, json.DocumentSymbolArray, p => p.TextDocument,
            async (document, _, ct) => await DocumentSymbolsFeature.SymbolsAsync(document, ct).ConfigureAwait(false), [],
            (xaml, _, _) => Task.FromResult<DocumentSymbol[]?>(Xaml.XamlAnalysis.Symbols(xaml)),
            outside: (path, _, ct) => Task.FromResult(WorkspaceManager.IsVisualBasic(path) && VisualBasicPart.IsAvailable && _workspace.OpenText(path) is { } text
                ? DocumentSymbolsFeature.VisualBasicSymbols(text, ct)
                : null));
        OnPosition(Methods.PrepareCallHierarchy, json.TextDocumentPositionParams, json.CallHierarchyItemArray, p => (p.TextDocument, p.Position),
            async (document, offset, _, ct) => await HierarchyFeature.PrepareCallsAsync(document, offset, ct).ConfigureAwait(false), []);
        _connection.OnRequest(Methods.CallHierarchyIncomingCalls, json.CallHierarchyCallsParams, json.CallHierarchyIncomingCallArray, (p, ct) =>
            HierarchyFeature.IncomingAsync(_workspace.CurrentSolution, p.Item, ct));
        _connection.OnRequest(Methods.CallHierarchyOutgoingCalls, json.CallHierarchyCallsParams, json.CallHierarchyOutgoingCallArray, (p, ct) =>
            HierarchyFeature.OutgoingAsync(_workspace.CurrentSolution, p.Item, ct));
        OnPosition(Methods.PrepareTypeHierarchy, json.TextDocumentPositionParams, json.TypeHierarchyItemArray, p => (p.TextDocument, p.Position),
            async (document, offset, _, ct) => await HierarchyFeature.PrepareTypesAsync(document, offset, ct).ConfigureAwait(false), []);
        _connection.OnRequest(Methods.TypeHierarchySupertypes, json.TypeHierarchyParams, json.TypeHierarchyItemArray, (p, ct) =>
            HierarchyFeature.SupertypesAsync(_workspace.CurrentSolution, p.Item, ct));
        _connection.OnRequest(Methods.TypeHierarchySubtypes, json.TypeHierarchyParams, json.TypeHierarchyItemArray, (p, ct) =>
            HierarchyFeature.SubtypesAsync(_workspace.CurrentSolution, p.Item, ct));
        OnPosition(Methods.GoToBase, json.TextDocumentPositionParams, json.LocationArray, p => (p.TextDocument, p.Position),
            async (document, offset, _, ct) => await HierarchyFeature.BaseAsync(document, offset, ct).ConfigureAwait(false), []);
        OnDocument(Methods.InheritanceMargin, json.InheritanceMarginParams, json.InheritanceMarginItemArray, p => p.TextDocument, async (document, p, ct) =>
        {
            var text = await document.GetTextAsync(ct).ConfigureAwait(false);
            return await HierarchyFeature.MarginAsync(document, Positions.ToSpan(text, p.Range), ct).ConfigureAwait(false);
        }, []);
        OnPosition(Methods.SymbolInfo, json.TextDocumentPositionParams, json.SymbolDetails, p => (p.TextDocument, p.Position),
            (document, offset, _, ct) => HierarchyFeature.InfoAsync(document, offset, ct), null);
        OnPosition(Methods.CodeThatWontRun, json.TextDocumentPositionParams, json.RangeArray, p => (p.TextDocument, p.Position),
            async (document, offset, _, ct) => await CodeThatWontRunFeature.LinesAsync(document, offset, ct).ConfigureAwait(false), [], semantics: Semantics.Analysis);
        OnDocument(Methods.InlineValue, json.InlineValueParams, json.InlineValueArray, p => p.TextDocument, async (document, p, ct) =>
        {
            var text = await document.GetTextAsync(ct).ConfigureAwait(false);
            return await InlineValuesFeature.ValuesAsync(document, Positions.ToSpan(text, p.Range), Positions.ToSpan(text, p.Context.StoppedLocation), ct).ConfigureAwait(false);
        }, [], semantics: Semantics.Analysis);
        OnDocument(Methods.InlayHint, json.InlayHintParams, json.InlayHintArray, p => p.TextDocument, async (document, p, ct) =>
        {
            var text = await document.GetTextAsync(ct).ConfigureAwait(false);
            return await InlayHintsFeature.HintsAsync(document, Positions.ToSpan(text, p.Range), ct).ConfigureAwait(false);
        }, [], semantics: Semantics.Analysis);
        OnDocument(Methods.CodeLens, json.CodeLensParams, json.CodeLensArray, p => p.TextDocument,
            async (document, _, ct) => await CodeLensFeature.LensesAsync(document, ct).ConfigureAwait(false), []);
        // No count while the solution loads: the projects that use a symbol may not be here yet, and every lens said "0
        // references" for the first seconds after a solution opened. Without a command, a lens is asked for again: the
        // status that follows each update of the projects says when.
        _connection.OnRequest(Methods.CodeLensResolve, json.CodeLens, json.CodeLens, (lens, ct) =>
            _workspace.Loading ? Task.FromResult(lens) : CodeLensFeature.ResolveAsync(_workspace.CurrentSolution, lens, ct, _workspace.FindAsync));
        OnDocument(Methods.SelectionRange, json.SelectionRangeParams, json.SelectionRangeArray, p => p.TextDocument,
            async (document, p, ct) => await EditingFeatures.SelectionRangesAsync(document, p.Positions, ct).ConfigureAwait(false), []);
        OnDocument(Methods.CodeCleanup, json.CodeCleanupParams, json.WorkspaceEdit, p => p.TextDocument,
            (document, p, ct) => _cleanup.CleanUpAsync(document, p, _workspace.Version, ct), null);
        OnDocument(Methods.PasteImports, json.PasteImportsParams, json.WorkspaceEdit, p => p.TextDocument, async (document, p, ct) =>
        {
            var text = await document.GetTextAsync(ct).ConfigureAwait(false);
            return await PasteImportsFeature.AddAsync(document, Positions.ToSpan(text, p.Range), p.Namespaces ?? [], _workspace.Version, message => Log(MessageType.Log, message), ct).ConfigureAwait(false);
        }, null);
        OnPosition(Methods.DocCommentTemplate, json.TextDocumentPositionParams, json.DocCommentTemplate, p => (p.TextDocument, p.Position),
            async (document, _, p, ct) => await EditingFeatures.TemplateAsync(document, p.Position, ct).ConfigureAwait(false), null);
        OnPosition(Methods.ReferenceItems, json.TextDocumentPositionParams, json.ReferenceItemsResult, p => (p.TextDocument, p.Position),
            (document, offset, _, ct) => ReferenceItemsFeature.ReferencesAsync(document, offset, ct), null);
        OnPosition(Methods.SyntaxTree, json.SyntaxTreeParams, json.SyntaxTreeResult, p => (p.TextDocument, p.Position),
            (document, offset, _, ct) => SyntaxVisualizerFeature.TreeAsync(document, offset, ct), null);
        _connection.OnRequest(Methods.CodeMetrics, json.CodeMetricsParams, json.CodeMetricsResult, async (p, ct) =>
        {
            var solution = _workspace.CurrentSolution;
            ProjectId? project = null;
            if (p.TextDocument is { } identifier)
            {
                if (await _workspace.FindAsync(solution, identifier.Uri, ct).ConfigureAwait(false) is not { } document)
                {
                    return new CodeMetricsResult([]);
                }

                project = document.Project.Id;
            }

            return await CodeMetricsFeature.MetricsAsync(solution, project, _workspace.MiscellaneousProjectId, ct).ConfigureAwait(false);
        });
        _connection.OnRequest(Methods.DuplicateCode, json.DuplicateCodeParams, json.DuplicateCodeResult, async (p, ct) =>
        {
            var solution = _workspace.CurrentSolution;
            var scope = p.TextDocument is { } identifier ? await _workspace.FindAsync(solution, identifier.Uri, ct).ConfigureAwait(false) : null;
            return p.TextDocument is not null && scope is null
                ? new DuplicateCodeResult([], 0)
                : await Features.DuplicateCode.DuplicateCodeFeature.FindAsync(solution, scope, p, _workspace.MiscellaneousProjectId, ct).ConfigureAwait(false);
        });
        _connection.OnRequest(Methods.ExtractDuplicate, json.ExtractDuplicateParams, json.ExtractDuplicateResult, async (p, ct) =>
            p.Places.Length > 0 && await _workspace.FindAsync(_workspace.CurrentSolution, p.Places[0].Uri, ct).ConfigureAwait(false) is { } document
                ? await Features.DuplicateCode.ExtractDuplicateFeature.ExtractAsync(document, p, _workspace.Version, ct).ConfigureAwait(false)
                : null);
        // Code maps (M78a): their graphs, and the layout of code maps, layer diagrams and class diagrams.
        _connection.OnRequest(Methods.CodeMap, json.CodeMapParams, json.CodeMapResult, (p, ct) => CodeMapFeature.MapAsync(_workspace.CurrentSolution, p, ct));
        _connection.OnRequest(Methods.GraphLayout, json.GraphLayoutParams, json.GraphLayoutResult, GraphLayoutFeature.LayoutAsync);
        _connection.OnRequest(Methods.LayerValidation, json.LayerValidationParams, json.LayerValidationResult, (p, ct) => LayerValidationFeature.RunAsync(_workspace.CurrentSolution, p, ct));
        _connection.OnRequest(Methods.ClassDiagram, json.ClassDiagramParams, json.ClassDiagramResult, (p, ct) => ClassDiagramFeature.RunAsync(_workspace.CurrentSolution, p, ct));
        _connection.OnRequest(Methods.ClassDiagramEdit, json.ClassDiagramEditParams, json.ClassDiagramEditResult, (p, ct) => ClassDiagramEditFeature.RunAsync(_workspace.CurrentSolution, p, _workspace.Version, ct));
        _connection.OnRequest(Methods.HotReloadStart, json.HotReloadStartParams, json.Boolean, _hotReload.StartAsync);
        _connection.OnRequest(Methods.HotReloadUpdate, json.HotReloadSessionParams, json.HotReloadUpdateResult, _hotReload.UpdateAsync);
        _connection.OnRequest(Methods.HotReloadCommit, json.HotReloadSessionParams, json.Boolean, (p, _) => Task.FromResult(_hotReload.Commit(p)));
        _connection.OnRequest(Methods.HotReloadDiscard, json.HotReloadSessionParams, json.Boolean, (p, _) => Task.FromResult(_hotReload.Discard(p)));
        _connection.OnRequest(Methods.HotReloadEnd, json.HotReloadSessionParams, json.Boolean, (p, _) => Task.FromResult(_hotReload.End(p.Session)));
        _connection.OnRequest(Methods.CompileExpression, json.CompileExpressionParams, json.CompileExpressionResult, _expressions.CompileAsync);
        _connection.OnRequest(Methods.AspNetEndpoints, json.AspNetEndpointsParams, json.AspNetEndpointsResult,
            (p, ct) => AspNetEndpointsFeature.FindAsync(_workspace.CurrentSolution, p.Project, ct));
        _connection.OnRequest(Methods.ImpactedTests, json.ImpactedTestsParams, json.ImpactedTestsResult,
            (p, ct) => ImpactedTestsFeature.FindAsync(_workspace.CurrentSolution, p, ct));
        _connection.OnRequest(Methods.EfContexts, json.EfContextsParams, json.EfDiscoveredContextsResult,
            (p, ct) => EntityFrameworkFeature.FindAsync(_workspace.CurrentSolution, p.Project, ct));
        // The Windows Forms designer (M41a, ADR 0073): read InitializeComponent, write the designer's changes, the Toolbox's project components.
        _connection.OnRequest(Methods.WinFormsRead, json.WinFormsReadParams, json.WinFormsReadResult, (p, ct) =>
            DocumentUris.ToPath(p.TextDocument.Uri) is { } path
                ? WinForms.WinFormsFeature.ReadAsync(_workspace.CurrentSolution, path, _workspace.OpenText, ct, p.ResourceFiles)
                : Task.FromResult(new WinFormsReadResult(null, null, false, null, Localizer.Get("winforms.designer.filesOnDisk", "The designer opens files on disk."), null)));
        _connection.OnRequest(Methods.WinFormsEdit, json.WinFormsEditParams, json.WinFormsEditResult, (p, ct) =>
            WinForms.WinFormsFeature.EditAsync(_workspace.CurrentSolution, p, _workspace.OpenText, _workspace.Version, ct));
        _connection.OnRequest(Methods.WinFormsToolbox, json.WinFormsToolboxParams, json.WinFormsToolboxResult, (p, ct) =>
            WinForms.WinFormsFeature.ToolboxAsync(_workspace.CurrentSolution, p.Project, ct, p.Assemblies));
        OnDocument(Methods.XamlLogicalTree, json.XamlLogicalTreeParams, json.XamlLogicalTreeResult, p => p.TextDocument,
            (_, _, _) => Task.FromResult<XamlLogicalTreeResult?>(null), new XamlLogicalTreeResult([]),
            (xaml, _, _) => Task.FromResult<XamlLogicalTreeResult?>(new XamlLogicalTreeResult(Xaml.XamlAnalysis.LogicalTree(xaml))));
    }

    private void ApplySettings(JsonElement settings)
    {
        if (settings.TryGetProperty("analysisScope", out var scope)
            && scope.GetString() is DiagnosticsService.ScopeSolution or DiagnosticsService.ScopeOpenDocuments or DiagnosticsService.ScopeCurrentProject)
        {
            _diagnostics.AnalysisScope = scope.GetString()!;
        }

        if (settings.TryGetProperty("analysisProject", out var project))
        {
            _diagnostics.AnalysisProject = project.ValueKind == JsonValueKind.String && project.GetString() is { Length: > 0 } path ? Path.GetFullPath(path) : null;
        }

        if (settings.TryGetProperty("sourceLink", out var sourceLink))
        {
            PdbSources.AllowSourceLink = sourceLink.ValueKind == JsonValueKind.True || sourceLink.GetString() == "true";
        }

        // The editor's indentation for C# and Visual Basic, which the analyzers read where the .editorconfig doesn't set
        // it (#830): the open documents' diagnostics again, as Roslyn's formatting analyzer (IDE0055) changes with it.
        if (_diagnostics.SetEditorIndentation(EditorIndentation(settings)))
        {
            foreach (var path in _workspace.OpenPaths)
            {
                _diagnostics.DocumentChanged(path);
            }
        }

        // The language of code messages (#688): the open documents' diagnostics in the new one, and the background
        // pass's (whose results are kept per language); lightbulbs, hovers and completion use it from their next request.
        if (HostLocalization.Apply(settings))
        {
            foreach (var path in _workspace.OpenPaths)
            {
                _diagnostics.DocumentChanged(path);
            }

            _xamlDiagnostics.OthersChanged();
        }
    }

    /// <summary>
    /// <c>csharp.tabSize</c> and <c>csharp.insertSpaces</c> (<c>vb.…</c> for Visual Basic) in the settings, by Roslyn's
    /// language name; a language without both isn't there.
    /// </summary>
    internal static Dictionary<string, FormattingOptions> EditorIndentation(JsonElement settings)
    {
        var indentation = new Dictionary<string, FormattingOptions>(StringComparer.Ordinal);
        foreach (var (id, language) in new[] { ("csharp", LanguageNames.CSharp), ("vb", LanguageNames.VisualBasic) })
        {
            if (settings.TryGetProperty(id + ".tabSize", out var size) && Number(size) is > 0 and var tabSize
                && settings.TryGetProperty(id + ".insertSpaces", out var spaces) && Boolean(spaces) is { } insertSpaces)
            {
                indentation[language] = new FormattingOptions(tabSize, insertSpaces);
            }
        }

        return indentation;

        // The shell sends strings; JSON's own numbers and booleans are taken too.
        static int? Number(JsonElement value) => value.ValueKind switch
        {
            JsonValueKind.Number => value.TryGetInt32(out var number) ? number : null,
            JsonValueKind.String => int.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null,
            _ => null,
        };

        static bool? Boolean(JsonElement value) => value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String => value.GetString() switch { "true" => true, "false" => false, _ => null },
            _ => null,
        };
    }

    private void ProjectsChanged()
    {
        _hotReload.ProjectsChanged();
        _ = Notify(Methods.GeneratedDocumentsChanged, new GeneratedDocumentsChangedParams(), ProtocolJsonContext.Default.GeneratedDocumentsChangedParams);
        _ = Notify(Methods.WorkspaceStatus, new WorkspaceStatusParams(WorkspaceStates.Loading, _workspace.ProjectCount, 0), ProtocolJsonContext.Default.WorkspaceStatusParams);

        // Open documents may have moved between projects, or their references changed.
        foreach (var path in _workspace.OpenPaths)
        {
            _diagnostics.DocumentChanged(path);
        }

        _diagnostics.ScheduleBackground(_workspace.Loading ? null : TimeSpan.FromMilliseconds(200));
        _xamlDiagnostics.OthersChanged();
    }

    private readonly HashSet<string> _xamlExplained = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Says once per file and state why a XAML file has no type information (not an additional file of a project, or neither Avalonia, MAUI nor WPF in its references).</summary>
    private void ExplainXaml(Xaml.XamlContext context, Solution solution)
    {
        string? reason = context.Project is null
            ? $"isn't an additional file of a loaded project ({solution.Projects.Count()} projects, {solution.Projects.Sum(p => p.AdditionalDocuments.Count(d => d.FilePath is { } f && Xaml.XamlContext.IsXaml(f)))} XAML additional files)"
            : context.Types is { HasDialect: false }
                ? $"is in {context.Project.Name}, whose compilation has neither Avalonia, .NET MAUI nor WPF ({context.Project.MetadataReferences.Count} references, {context.Project.MetadataReferences.Count(r => r.Display?.Contains("Avalonia", StringComparison.OrdinalIgnoreCase) == true || r.Display?.Contains("Maui", StringComparison.OrdinalIgnoreCase) == true || r.Display?.Contains("PresentationFramework", StringComparison.OrdinalIgnoreCase) == true)} of them)"
                : null;
        lock (_xamlExplained)
        {
            if (reason is null ? !_xamlExplained.Remove(context.Path) : !_xamlExplained.Add(context.Path))
            {
                return;
            }
        }

        Log(MessageType.Log, reason is null ? $"XAML: {Path.GetFileName(context.Path)} has its project's types now." : $"XAML: {Path.GetFileName(context.Path)} {reason}.");
    }

    /// <summary>An open XAML file changed (its own diagnostics), or another file did (theirs follow C#).</summary>
    private void XamlChanged(string path)
    {
        if (Xaml.XamlContext.IsXaml(path))
        {
            _xamlDiagnostics.DocumentChanged(path);
        }
        else
        {
            _xamlDiagnostics.OthersChanged(path);
        }
    }

    /// <summary>
    /// A request about a position in a document. The solution is read when the request arrives. In a Razor file, the
    /// request goes to <paramref name="razor"/> (ADR 0023) with the file's mapping to its generated C#.
    /// </summary>
    private void OnPosition<TParams, TResult>(
        string method,
        JsonTypeInfo<TParams> paramsInfo,
        JsonTypeInfo<TResult> resultInfo,
        Func<TParams, (TextDocumentIdentifier Document, Position Position)> where,
        Func<Document, int, TParams, CancellationToken, Task<TResult?>> handler,
        TResult? empty,
        Func<Razor.RazorMapping, int, TParams, CancellationToken, Task<TResult?>>? razor = null,
        Func<Xaml.XamlContext, int, TParams, CancellationToken, Task<TResult?>>? xaml = null,
        Semantics semantics = Semantics.Workspace)
    {
        _connection.OnRequest(method, paramsInfo, resultInfo, async (p, ct) =>
        {
            var (identifier, position) = where(p);
            var solution = await SolutionForAsync(identifier, semantics, ct).ConfigureAwait(false);
            if (DocumentUris.ToPath(identifier.Uri) is { } xamlPath && Xaml.XamlContext.IsXaml(xamlPath))
            {
                // Avalonia XAML (ADR 0047): its own features, never C#'s on a Miscellaneous File.
                var context = xaml is null ? null : await Xaml.XamlContext.CreateAsync(solution, xamlPath, _workspace.OpenText(xamlPath), ct).ConfigureAwait(false);
                if (context is not null)
                {
                    ExplainXaml(context, solution);
                }

                return context is not null ? await xaml!(context, context.OffsetOf(position), p, ct).ConfigureAwait(false) ?? empty! : empty!;
            }

            if (razor is not null && DocumentUris.ToPath(identifier.Uri) is { } path && Razor.RazorFiles.IsRazor(path))
            {
                return await Razor.RazorMapping.CreateAsync(solution, path, ct).ConfigureAwait(false) is { } mapping
                    ? await razor(mapping, Positions.ToOffset(mapping.RazorText, position), p, ct).ConfigureAwait(false) ?? empty!
                    : empty!;
            }

            if (await _workspace.FindAsync(solution, identifier.Uri, ct).ConfigureAwait(false) is not { } document)
            {
                return empty!;
            }


            var text = await document.GetTextAsync(ct).ConfigureAwait(false);
            return await handler(document, Positions.ToOffset(text, position), p, ct).ConfigureAwait(false) ?? empty!;
        });
    }

    private void OnDocument<TParams, TResult>(
        string method,
        JsonTypeInfo<TParams> paramsInfo,
        JsonTypeInfo<TResult> resultInfo,
        Func<TParams, TextDocumentIdentifier> where,
        Func<Document, TParams, CancellationToken, Task<TResult?>> handler,
        TResult? empty,
        Func<Xaml.XamlContext, TParams, CancellationToken, Task<TResult?>>? xaml = null,
        Func<Razor.RazorMapping, TParams, CancellationToken, Task<TResult?>>? razor = null,
        Semantics semantics = Semantics.Workspace,
        Func<string, TParams, CancellationToken, Task<TResult?>>? outside = null,
        Func<Document, TParams, CancellationToken, Task<TResult?>>? cold = null,
        Func<TResult, bool>? answered = null)
    {
        // The full answer a cold request answered from the syntax while it kept computing, by file: the request after it
        // (the client's at once, M66) takes it when it asks for the same range of the same text, instead of computing it
        // again beside it (the request's token source is disposed with its answer, not cancelled, so it runs on).
        var computing = cold is null ? null : new System.Collections.Concurrent.ConcurrentDictionary<string, (TParams Params, VersionStamp Text, Task<TResult> Full)>(Paths.Comparer);
        _connection.OnRequest(method, paramsInfo, resultInfo, async (p, ct) =>
        {
            if (cold is null || _coldWait is not { } coldWait || DocumentUris.ToPath(where(p).Uri) is not { } path || !path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                return await AnswerAsync(p, ct).ConfigureAwait(false);
            }

            // A C# file's first answer (its colors): what its syntax gives when the full answer, which needs the
            // project's compilation, isn't there within a moment of the open, and the one after waits for the full answer.
            path = Path.GetFullPath(path);
            if (_coldAnswers.TryAdd(path, ColdAnswer.Partial))
            {
                var full = s_holdColdFull is { } hold ? HeldAsync(hold, p, ct) : AnswerAsync(p, ct);
                var quick = await Task.WhenAny(full, Task.Delay(coldWait, CancellationToken.None)).ConfigureAwait(false) == full && full.IsCompletedSuccessfully;
                if (quick && answered!(full.Result))
                {
                    _coldAnswers[path] = ColdAnswer.Full;
                    return full.Result;
                }

                // The syntax's answer, unless the full one lands first: on a fast machine it comes soon after the wait, and
                // the syntax's (a parse of its own) would then hold it back by its time and the client's next request
                // (CI's same-runner A/B, run 45531093514: full colors 5 to 7% later on Linux).
                var syntactic = SyntacticAsync(p, ct);
                if (await Task.WhenAny(full, syntactic).ConfigureAwait(false) == full && full.IsCompletedSuccessfully && answered!(full.Result))
                {
                    _ = syntactic.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
                    _coldAnswers[path] = ColdAnswer.Full;
                    return full.Result;
                }

                if (await syntactic.ConfigureAwait(false) is ({ } partial, var text))
                {
                    _ = full.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
                    computing![path] = (p, text, full);
                    return partial;
                }

                _coldAnswers.TryRemove(path, out _);
                var result = await full.ConfigureAwait(false);
                if (answered!(result))
                {
                    _coldAnswers[path] = ColdAnswer.Full;
                }

                return result;
            }

            var answer = await FullAsync(path, p, ct).ConfigureAwait(false);
            if (answered!(answer))
            {
                _coldAnswers[path] = ColdAnswer.Full;
            }

            return answer;
        });

        // The cold request's full answer, held back (CODALUS_LSHOST_HOLD_COLD_FULL_MS, tests only).
        async Task<TResult> HeldAsync(TimeSpan hold, TParams p, CancellationToken ct)
        {
            await Task.Delay(hold, CancellationToken.None).ConfigureAwait(false);
            return await AnswerAsync(p, ct).ConfigureAwait(false);
        }

        // The answer from the syntax alone, with the version of the text it is for; null where there is none.
        async Task<(TResult? Partial, VersionStamp Text)> SyntacticAsync(TParams p, CancellationToken ct)
        {
            if (await _workspace.FindAsync(_workspace.CurrentSolution, where(p).Uri, ct).ConfigureAwait(false) is not { } document)
            {
                return (default, default);
            }

            var text = await document.GetTextVersionAsync(ct).ConfigureAwait(false);
            return (await cold!(document, p, ct).ConfigureAwait(false), text);
        }

        // The cold request's full answer when this request asks for the same range of the same text, else a new one.
        async Task<TResult> FullAsync(string path, TParams p, CancellationToken ct)
        {
            if (computing!.TryRemove(path, out var earlier) && !earlier.Full.IsFaulted && !earlier.Full.IsCanceled
                && EqualityComparer<TParams>.Default.Equals(earlier.Params, p)
                && await _workspace.FindAsync(_workspace.CurrentSolution, where(p).Uri, ct).ConfigureAwait(false) is { } current
                && await current.GetTextVersionAsync(ct).ConfigureAwait(false) == earlier.Text)
            {
                Interlocked.Increment(ref _reusedColdAnswers);
                return await earlier.Full.WaitAsync(ct).ConfigureAwait(false);
            }

            return await AnswerAsync(p, ct).ConfigureAwait(false);
        }

        async Task<TResult> AnswerAsync(TParams p, CancellationToken ct)
        {
            var solution = await SolutionForAsync(where(p), semantics, ct).ConfigureAwait(false);
            if (DocumentUris.ToPath(where(p).Uri) is { } xamlPath && Xaml.XamlContext.IsXaml(xamlPath))
            {
                return xaml is not null && await Xaml.XamlContext.CreateAsync(solution, xamlPath, _workspace.OpenText(xamlPath), ct).ConfigureAwait(false) is { } context
                    ? await xaml(context, p, ct).ConfigureAwait(false) ?? empty!
                    : empty!;
            }

            // A Razor file (ADR 0023) with its mapping to the generated C#; outside a project, nothing (its grammar colors it).
            if (razor is not null && DocumentUris.ToPath(where(p).Uri) is { } razorPath && Razor.RazorFiles.IsRazor(razorPath))
            {
                return await Razor.RazorMapping.CreateAsync(solution, razorPath, ct).ConfigureAwait(false) is { } mapping
                    ? await razor(mapping, p, ct).ConfigureAwait(false) ?? empty!
                    : empty!;
            }

            if (await _workspace.FindAsync(solution, where(p).Uri, ct).ConfigureAwait(false) is { } document)
            {
                return await handler(document, p, ct).ConfigureAwait(false) ?? empty!;
            }

            // A file no loaded project has, and not in Miscellaneous Files (Visual Basic): read on its own where a feature can.
            return outside is not null && DocumentUris.ToPath(where(p).Uri) is { } outsidePath
                ? await outside(outsidePath, p, ct).ConfigureAwait(false) ?? empty!
                : empty!;
        }
    }

    /// <summary>
    /// How long a C# file's first token request waits for the full answer before it answers from the syntax: the
    /// client's <c>codalusSyntacticTokens</c> capability; null (other clients), never.
    /// </summary>
    private TimeSpan? _coldWait;

    /// <summary>
    /// Tests only: how long a C# file's first request holds its full answer back, so that the syntax's answer comes
    /// first. The two race (3d8232ae), and a full answer that landed first failed the tests of the syntax's answer
    /// (macOS CI, run 45702937714).
    /// </summary>
    private static readonly TimeSpan? s_holdColdFull =
        int.TryParse(Environment.GetEnvironmentVariable("CODALUS_LSHOST_HOLD_COLD_FULL_MS"), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var hold)
            ? TimeSpan.FromMilliseconds(hold)
            : null;

    /// <summary>How many requests took the full answer a cold request had kept computing (tests).</summary>
    internal int ReusedColdAnswers => Volatile.Read(ref _reusedColdAnswers);

    private int _reusedColdAnswers;

    /// <summary>Each C# file's token answers so far: a partial one (the next waits for the full answer), or a full one.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, ColdAnswer> _coldAnswers = new(Paths.Comparer);

    private enum ColdAnswer
    {
        Partial,
        Full,
    }

    /// <summary>Which solution a request reads (M34c).</summary>
    private enum Semantics
    {
        /// <summary>The workspace's: navigation and refactoring, whose symbols must be the projects' sources.</summary>
        Workspace,

        /// <summary>The <see cref="AnalysisSolution"/> while the document's references haven't compiled: the document's own semantics.</summary>
        Analysis,

    }

    private async ValueTask<Solution> SolutionForAsync(TextDocumentIdentifier identifier, Semantics semantics, CancellationToken cancellationToken) =>
        semantics != Semantics.Workspace && DocumentUris.ToPath(identifier.Uri) is { } path && !Xaml.XamlContext.IsXaml(path)
            ? await _analysis.ForDocumentAsync(Path.GetFullPath(path), cancellationToken).ConfigureAwait(false)
            : _workspace.CurrentSolution;

    private static async Task<DocumentOptions?> DocumentOptionsAsync(Document document, DocumentOptionsParams parameters, CancellationToken cancellationToken)
    {
        var tree = await document.GetSyntaxTreeAsync(cancellationToken).ConfigureAwait(false);
        if (tree is null)
        {
            return null;
        }

        // What the .editorconfig doesn't set stays null: the editor's settings apply (#788).
        var options = document.Project.AnalyzerOptions.AnalyzerConfigOptionsProvider.GetOptions(tree);
        var (insertSpaces, tabSize, indentSize) = FormattingFeature.EditorConfigIndentation(options);
        string? newLine = options.TryGetValue("end_of_line", out var eol) ? eol.ToLowerInvariant() switch
        {
            "lf" => "\n",
            "crlf" => "\r\n",
            "cr" => "\r",
            _ => null,
        } : null;
        return new DocumentOptions(insertSpaces, tabSize, indentSize, newLine);
    }

    /// <summary>The workspace's project of a project file (the active target framework's).</summary>
    private Project? ProjectOf(string projectPath)
    {
        var full = Path.GetFullPath(projectPath);
        return _workspace.CurrentSolution.Projects.FirstOrDefault(p => p.FilePath is { } file && Paths.Comparer.Equals(Path.GetFullPath(file), full));
    }

    /// <summary>A project's source-generated files, of the target framework it's loaded for or the one its inputs are for, by generator.</summary>
    private async Task<GeneratedDocumentsResult> GeneratedDocumentsAsync(GeneratedDocumentsParams parameters, CancellationToken cancellationToken)
    {
        if ((parameters.Inputs is { } inputs ? await _workspace.FrameworkProjectAsync(inputs, cancellationToken).ConfigureAwait(false) : ProjectOf(parameters.Project)) is not { } project)
        {
            return new GeneratedDocumentsResult([]);
        }

        // The virtual path is <base>/<generator assembly>/<generator type>/<hint name>.
        var documents = await project.GetSourceGeneratedDocumentsAsync(cancellationToken).ConfigureAwait(false);
        return new GeneratedDocumentsResult([.. documents
            .Select(d => (Document: d, Type: Path.GetDirectoryName(d.FilePath) is { } typeFolder ? typeFolder : null))
            .Select(d => new GeneratedDocumentInfo(
                WorkspaceManager.UriOf(d.Document),
                d.Document.HintName,
                d.Type is null ? string.Empty : Path.GetFileName(Path.GetDirectoryName(d.Type)) ?? string.Empty,
                d.Type is null ? string.Empty : Path.GetFileName(d.Type)))
            .OrderBy(d => d.Assembly, StringComparer.OrdinalIgnoreCase).ThenBy(d => d.HintName, StringComparer.OrdinalIgnoreCase)]);
    }

    private async Task<SourceGeneratedText?> GeneratedTextAsync(Document document, CancellationToken cancellationToken)
    {
        if (document is not SourceGeneratedDocument generated)
        {
            return null;
        }

        // The virtual path is <base>/<generator assembly>/<generator type>/<hint name>.
        var text = await generated.GetTextAsync(cancellationToken).ConfigureAwait(false);
        var generator = Path.GetFileName(Path.GetDirectoryName(generated.FilePath)) ?? string.Empty;
        return new SourceGeneratedText(text.ToString(), generated.HintName, generator, document.Project.FilePath, _workspace.FrameworkOf(document.Project));
    }

    /// <summary>
    /// Reports "done of total" on a request's work done token with <c>$/progress</c> (Fix All's files checked), once per
    /// percent; null without a token.
    /// </summary>
    private Action<int, int>? ProgressOn(string? token)
    {
        if (token is null)
        {
            return null;
        }

        var gate = new Lock();
        var last = -1;
        return (done, total) =>
        {
            var percentage = total == 0 ? 100 : (int)(done * 100L / total);
            lock (gate)
            {
                if (percentage == last && done != total)
                {
                    return;
                }

                last = percentage;
            }

            _ = Notify(Methods.Progress, new ProgressParams(token, new WorkDoneProgress("report") { Percentage = percentage, Done = done, Total = total }), ProtocolJsonContext.Default.ProgressParams);
        };
    }

    private Task Notify<T>(string method, T parameters, JsonTypeInfo<T> info)
    {
        try
        {
            return _connection.NotifyAsync(method, parameters, info, CancellationToken.None);
        }
        catch (Exception ex) when (ex is JsonRpcConnectionLostException or ObjectDisposedException)
        {
            return Task.CompletedTask;
        }
    }

    private void Log(int type, string message)
    {
        Console.Error.WriteLine(message);
        _ = Notify(Methods.LogMessage, new LogMessageParams(type, message), ProtocolJsonContext.Default.LogMessageParams);
    }

    /// <summary>The loading warm-up (tests).</summary>
    internal LoadingWarmUp LoadingWarmUp => _loadingWarmUp;

    public ValueTask DisposeAsync()
    {
        _stopping.Cancel();
        _stopping.Dispose();
        _diagnostics.Dispose();
        _xamlDiagnostics.Dispose();
        _godot.Dispose();
        _workspace.Dispose();
        return ValueTask.CompletedTask;
    }
}

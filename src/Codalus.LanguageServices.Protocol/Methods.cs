namespace Codalus.LanguageServices.Protocol;

/// <summary>
/// JSON-RPC method names: LSP 3.17 where it has a message, and <c>codalus/</c> extensions (docs/protocol.md) where it
/// doesn't.
/// </summary>
public static class Methods
{
    public const string Initialize = "initialize";
    public const string Initialized = "initialized";
    public const string Shutdown = "shutdown";
    public const string Exit = "exit";

    public const string DidOpen = "textDocument/didOpen";
    public const string DidChange = "textDocument/didChange";
    public const string DidClose = "textDocument/didClose";
    public const string DidSave = "textDocument/didSave";
    public const string DidChangeConfiguration = "workspace/didChangeConfiguration";

    public const string Completion = "textDocument/completion";
    public const string CompletionResolve = "completionItem/resolve";
    public const string Hover = "textDocument/hover";
    public const string SignatureHelp = "textDocument/signatureHelp";
    public const string Definition = "textDocument/definition";
    public const string Implementation = "textDocument/implementation";
    public const string DocumentHighlight = "textDocument/documentHighlight";
    public const string FoldingRange = "textDocument/foldingRange";
    public const string SemanticTokensFull = "textDocument/semanticTokens/full";
    public const string SemanticTokensRange = "textDocument/semanticTokens/range";
    public const string References = "textDocument/references";
    public const string PrepareRename = "textDocument/prepareRename";
    public const string Rename = "textDocument/rename";
    public const string CodeAction = "textDocument/codeAction";
    public const string CodeActionResolve = "codeAction/resolve";
    public const string Formatting = "textDocument/formatting";
    public const string RangeFormatting = "textDocument/rangeFormatting";
    public const string OnTypeFormatting = "textDocument/onTypeFormatting";
    public const string WorkspaceSymbol = "workspace/symbol";
    public const string DocumentSymbol = "textDocument/documentSymbol";
    public const string PrepareCallHierarchy = "textDocument/prepareCallHierarchy";
    public const string CallHierarchyIncomingCalls = "callHierarchy/incomingCalls";
    public const string CallHierarchyOutgoingCalls = "callHierarchy/outgoingCalls";
    public const string PrepareTypeHierarchy = "textDocument/prepareTypeHierarchy";
    public const string TypeHierarchySupertypes = "typeHierarchy/supertypes";
    public const string TypeHierarchySubtypes = "typeHierarchy/subtypes";
    public const string InlayHint = "textDocument/inlayHint";
    public const string InlineValue = "textDocument/inlineValue";
    public const string CodeLens = "textDocument/codeLens";
    public const string CodeLensResolve = "codeLens/resolve";
    public const string SelectionRange = "textDocument/selectionRange";

    // server → client
    public const string PublishDiagnostics = "textDocument/publishDiagnostics";
    public const string LogMessage = "window/logMessage";

    // Codalus extensions
    public const string ProjectsUpdate = "codalus/projects/update";
    public const string ProjectsRemove = "codalus/projects/remove";
    public const string DocumentOptions = "codalus/documentOptions";
    public const string SourceGeneratedText = "codalus/sourceGeneratedText";
    public const string GeneratedDocuments = "codalus/generatedDocuments";
    public const string Browse = "codalus/browse";
    public const string BrowseDescribe = "codalus/browse/describe";
    /// <summary>How symbols are declared in a released assembly and in the project's source (M84).</summary>
    public const string ApiSymbols = "codalus/api/symbols";

    /// <summary>Where a symbol is declared in a released assembly: a read-only <c>codalus-metadata</c> document (M84).</summary>
    public const string ApiReleasedDefinition = "codalus/api/releasedDefinition";
    public const string MetadataText = "codalus/metadataText";

    /// <summary>A module decompiled whole into a portable PDB that embeds the decompiled text, for the debugger (M68a).</summary>
    public const string DecompileModule = "codalus/decompileModule";
    public const string WorkspaceStatus = "codalus/workspaceStatus";
    public const string TestCandidates = "codalus/testCandidates";

    /// <summary>Client → server: a build ended, so analyzers and source generators the solution builds may be there or new (#943).</summary>
    public const string ProjectsBuilt = "codalus/projects/built";

    /// <summary>Server → client: projects or their generators changed, so <see cref="GeneratedDocuments"/> may answer otherwise.</summary>
    public const string GeneratedDocumentsChanged = "codalus/generatedDocumentsChanged";

    /// <summary>Server → client: closed files changed on disk and were read again (<see cref="FilesReloadedParams"/>).</summary>
    public const string FilesReloaded = "codalus/filesReloaded";

    /// <summary>A Godot workspace's GdUnit4 and GUT test suites, from the GDScript host (M77c).</summary>
    public const string GodotTests = "codalus/godotTests";
    public const string TypeOutline = "codalus/typeOutline";
    public const string SymbolIndex = "codalus/symbolIndex";
    public const string ExternalSymbols = "codalus/externalSymbols";
    public const string ReferenceItems = "codalus/references";
    public const string GoToBase = "codalus/base";
    public const string InheritanceMargin = "codalus/inheritanceMargin";
    public const string SymbolInfo = "codalus/symbolInfo";
    public const string DocCommentTemplate = "codalus/docCommentTemplate";
    public const string CodeCleanup = "codalus/codeCleanup";
    public const string PasteImports = "codalus/pasteImports";
    public const string CodeActionOptions = "codalus/codeActionOptions";

    /// <summary>The Fix All scopes a listed code fix supports (#829).</summary>
    public const string FixAllScopes = "codalus/fixAllScopes";

    /// <summary>A listed code fix applied to every occurrence in a scope (#829): its <c>WorkspaceEdit</c>.</summary>
    public const string FixAll = "codalus/fixAll";

    /// <summary>LSP's work done progress, reported on the token a request carries (<c>codalus/fixAll</c>).</summary>
    public const string Progress = "$/progress";
    public const string SyntaxTree = "codalus/syntaxTree";
    public const string CodeMetrics = "codalus/codeMetrics";

    /// <summary>Copied code: the solution's, a project's, or the copies of a selection (M86).</summary>
    public const string DuplicateCode = "codalus/duplicateCode";

    /// <summary>One place of copied code made a method that the places that do the same call: its <c>WorkspaceEdit</c> (M86).</summary>
    public const string ExtractDuplicate = "codalus/extractDuplicate";

    /// <summary>A code map's nodes and links: the solution's assemblies, a node's children, symbols, related symbols (M78a).</summary>
    public const string CodeMap = "codalus/codeMap";

    /// <summary>A layered layout of a graph with nested groups, with routed links (M78a, MSAGL).</summary>
    public const string GraphLayout = "codalus/graphLayout";

    /// <summary>M78b: a layer diagram checked against the solution's code, or the dependencies between its layers.</summary>
    public const string LayerValidation = "codalus/layerValidation";

    /// <summary>M78c: the types a class diagram draws, with their members, bases and interfaces.</summary>
    public const string ClassDiagram = "codalus/classDiagram";

    /// <summary>M78c: a change to the code made from a class diagram, as a workspace edit.</summary>
    public const string ClassDiagramEdit = "codalus/classDiagramEdit";

    /// <summary>ASP.NET Core endpoints in the solution: minimal API routes and controller actions (M15a).</summary>
    public const string AspNetEndpoints = "codalus/aspnet/endpoints";

    /// <summary>The tests an edit reaches through the call graph (M74a, continuous testing).</summary>
    public const string ImpactedTests = "codalus/tests/impacted";

    /// <summary>EF Core DbContext types in the solution, with their provider and connection name (M27a).</summary>
    public const string EfContexts = "codalus/ef/contexts";

    /// <summary>Client → SQL server notification: a SQL document's dialect and schema (M27b).</summary>
    public const string SqlContext = "codalus/sql/context";

    /// <summary>An Avalonia XAML file's logical tree, for the previewer's selection (M19a, ADR 0047).</summary>
    public const string XamlLogicalTree = "codalus/xaml/logicalTree";

    /// <summary>A form's or user control's designer model, read from InitializeComponent (M41a, ADR 0073).</summary>
    public const string WinFormsRead = "codalus/winforms/read";

    /// <summary>The Windows Forms designer's changes as minimal text edits of the designer file (M41a, ADR 0073).</summary>
    public const string WinFormsEdit = "codalus/winforms/edit";

    /// <summary>A project's own components and controls, for the Toolbox (M41a, ADR 0073).</summary>
    public const string WinFormsToolbox = "codalus/winforms/toolbox";

    /// <summary>
    /// Hot Reload while debugging (M55, ADR 0086): a session of Roslyn's Edit and Continue service for a debugged
    /// program, from the build it runs. <see cref="HotReloadUpdate"/> gives the edits since as deltas (or rude edits);
    /// <see cref="HotReloadCommit"/> after the debugger applied them, <see cref="HotReloadDiscard"/> when it didn't.
    /// </summary>
    public const string HotReloadStart = "codalus/hotReload/start";

    public const string HotReloadUpdate = "codalus/hotReload/update";

    public const string HotReloadCommit = "codalus/hotReload/commit";

    public const string HotReloadDiscard = "codalus/hotReload/discard";

    public const string HotReloadEnd = "codalus/hotReload/end";

    /// <summary>
    /// Compiles a debugger expression against the place a frame is stopped at (M58, ADR 0094): what the Codalus
    /// debugger's own evaluator doesn't read (lambdas, LINQ, Visual Basic).
    /// </summary>
    public const string CompileExpression = "codalus/debug/compileExpression";

    /// <summary>The lines of the stopped method the program can't reach any more from a stop (M67b): <c>Range[]</c>, whole lines.</summary>
    public const string CodeThatWontRun = "codalus/debug/codeThatWontRun";
}

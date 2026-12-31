namespace Codalus.LanguageServices.Protocol;

// Codalus extensions to LSP (docs/protocol.md). LSP has no project model: the shell sends the language host what the
// build host's design-time builds produced (ADR 0005).

/// <summary>
/// One project as the compiler sees it. <see cref="Arguments"/> is the compiler command line from the design-time
/// build (sources relative to the project directory). A reference to another project's <see cref="OutputPath"/> or
/// <see cref="OutputRefPath"/>, or to the assembly of a project in <see cref="ProjectReferences"/> (built for another
/// target framework than the one loaded), becomes a project reference.
/// </summary>
public sealed record ProjectData(
    string Path,
    string Name,
    string Language,
    string TargetFramework,
    string[] Arguments,
    string? OutputPath,
    string? OutputRefPath,
    string[]? ProjectReferences = null);

/// <summary>
/// Adds or replaces projects (keyed by <see cref="ProjectData.Path"/>). <see cref="Loading"/>, when set, says whether
/// the solution is still loading (design-time builds still to come): the host then holds back semantic diagnostics that
/// missing projects would make false (M34b). An update may carry no projects, only that state.
/// </summary>
public sealed record ProjectsUpdateParams(ProjectData[] Projects)
{
    public bool? Loading { get; init; }
}

public sealed record ProjectsRemoveParams(string[] Paths);

/// <summary>A build ended (<see cref="Methods.ProjectsBuilt"/>).</summary>
public sealed record ProjectsBuiltParams;

/// <summary>What the source generators wrote may have changed (<see cref="Methods.GeneratedDocumentsChanged"/>).</summary>
public sealed record GeneratedDocumentsChangedParams;

public sealed record DocumentOptionsParams(TextDocumentIdentifier TextDocument);

/// <summary>
/// Editor options for a document, from <c>.editorconfig</c>. Each is null when the <c>.editorconfig</c> doesn't set it
/// (or there's none), so the editor uses the user's settings (<c>editor.insertSpaces</c>, <c>editor.tabSize</c>, #788).
/// </summary>
public sealed record DocumentOptions(bool? InsertSpaces, int? TabSize, int? IndentSize, string? NewLine);

/// <summary>The text of a source-generated document (URIs with the <c>codalus-generated</c> scheme).</summary>
public sealed record SourceGeneratedTextParams(TextDocumentIdentifier TextDocument);

/// <param name="Project">The project file whose generator made it.</param>
/// <param name="TargetFramework">The target framework of the project it was made for.</param>
public sealed record SourceGeneratedText(string Text, string HintName, string GeneratorName, string? Project = null, string? TargetFramework = null);

/// <summary>
/// <c>codalus/generatedDocuments</c>: the source-generated files of a project (by its project file).
/// <see cref="Inputs"/>, when set, is the project as the compiler sees it for another of its target frameworks than the
/// one loaded: the files its generators write there (#943). They have URIs of their own, which the document requests take
/// while the host runs and the project is loaded.
/// </summary>
public sealed record GeneratedDocumentsParams(string Project, ProjectData? Inputs = null);

/// <summary>
/// One generated file: its <c>codalus-generated</c> URI (its text through <c>codalus/sourceGeneratedText</c>), hint
/// name, and the generator's assembly (its file name without the extension, as the Solution Explorer lists analyzers)
/// and type.
/// </summary>
public sealed record GeneratedDocumentInfo(string Uri, string HintName, string Assembly, string Generator);

public sealed record GeneratedDocumentsResult(GeneratedDocumentInfo[] Documents);

/// <summary>
/// <c>codalus/browse</c> (Class View and the Object Browser): the children of <see cref="Parent"/> in a project (its
/// project file), or the roots: the namespaces of its source, or with <see cref="References"/> the assemblies it compiles
/// against. With <see cref="Query"/>, the types and members whose names contain it instead, as a flat list.
/// </summary>
public sealed record BrowseParams(string Project, string? Parent, bool References)
{
    public string? Query { get; init; }
}

/// <summary>
/// An item: <see cref="Id"/> names it in later requests (a documentation comment id, <c>A:assembly</c>, or
/// <c>A:assembly|N:namespace</c>), <see cref="Kind"/> is an LSP symbol kind (an assembly is a package).
/// </summary>
public sealed record BrowseItem(string Id, string Name, int Kind, bool HasChildren)
{
    /// <summary>A member's signature; in search results, the containing symbol.</summary>
    public string? Detail { get; init; }

    /// <summary>Declared in the project's source (else in a referenced assembly).</summary>
    public bool IsSource { get; init; }
}

public sealed record BrowseResult(BrowseItem[] Items);

public sealed record BrowseDescribeParams(string Project, string Id);

/// <summary>An item's declaration, where it is (in source, or a read-only <c>codalus-metadata</c> document) and its summary.</summary>
public sealed record BrowseDescription(string Declaration, Location? Location)
{
    public string? Summary { get; init; }

    /// <summary>"Member of Namespace.Type".</summary>
    public string? Container { get; init; }

    public string? Assembly { get; init; }
}

/// <summary>
/// <c>codalus/api/symbols</c> (M84): the symbols that <see cref="Ids"/> (documentation ids) name in a project and in
/// <see cref="Baseline"/>, a released assembly of it. <c>codalus/api/releasedDefinition</c> takes the same with one id.
/// </summary>
public sealed record ApiSymbolsParams(string Project, string Baseline, string[] Ids);

/// <summary><see cref="Name"/> has a member's parameter types (<c>Ship(string)</c>), <see cref="Kind"/> is an LSP symbol kind. A declaration is null on the side that doesn't have the symbol.</summary>
public sealed record ApiSymbol(string Id, string Name, string? ContainingType, int Kind)
{
    public string? Namespace { get; init; }

    /// <summary><c>public void Ship(string to)</c>, as released.</summary>
    public string? Released { get; init; }

    /// <summary>As the project declares it now.</summary>
    public string? Current { get; init; }
}

public sealed record ApiSymbolsResult(ApiSymbol[] Symbols);

/// <summary>
/// The source of a type from a referenced assembly (URIs with the <c>codalus-metadata</c> scheme): the original source
/// when the assembly's PDB embeds it or Source Link can fetch it, otherwise decompiled C#.
/// </summary>
public sealed record MetadataTextParams(TextDocumentIdentifier TextDocument);

/// <summary><see cref="Origin"/> is one of <see cref="MetadataOrigins"/>; <see cref="SourcePath"/> is the original file's path when known.</summary>
public sealed record MetadataText(string Text, string AssemblyName, string TypeName)
{
    public string? Origin { get; init; }

    public string? SourcePath { get; init; }
}

/// <summary>
/// <c>codalus/decompileModule</c> (M68a): <see cref="Module"/> decompiled whole into C#, written as a portable PDB at
/// <see cref="Pdb"/> whose documents embed the decompiled text and whose sequence points map the module's IL to it.
/// The debugger reads it as the module's symbols. A PDB already at <see cref="Pdb"/> is kept (it's named by the
/// module's identity).
/// </summary>
public sealed record DecompileModuleParams(string Module, string Pdb);

/// <summary>The PDB written (or kept: <see cref="Kept"/>), its number of documents, and how long the decompiler took.</summary>
public sealed record DecompileModuleResult(string Pdb, bool Kept, int Documents, long Milliseconds);

public static class MetadataOrigins
{
    public const string Decompiled = "decompiled";

    /// <summary>Embedded in the assembly's portable PDB.</summary>
    public const string Embedded = "embedded";

    /// <summary>Downloaded through the PDB's Source Link map (setting <c>navigation.sourceLink</c>).</summary>
    public const string SourceLink = "sourceLink";
}

public static class WorkspaceStates
{
    /// <summary>Projects are being loaded or the first compilation pass is running.</summary>
    public const string Loading = "loading";

    /// <summary>Every known project has been compiled once and its diagnostics published.</summary>
    public const string Ready = "ready";
}

/// <summary>Server → client: progress of loading projects (status bar, benchmarks).</summary>
public sealed record WorkspaceStatusParams(string State, int Projects, int Documents);

/// <summary>Server → client: closed files of loaded projects that changed on disk (a branch switched, an agent's edit), read again.</summary>
public sealed record FilesReloadedParams(string[] Uris);

/// <summary>
/// Finds tests in source (ADR 0010): methods and classes with known test attributes, from syntax, so it works before
/// design-time builds, and once the solution has loaded also inherited tests and those whose attribute derives from a
/// framework's under another name. Documents the host knows use their current text (unsaved edits); others are read from disk.
/// </summary>
public sealed record TestCandidatesParams(TextDocumentIdentifier[] TextDocuments);

public static class TestCandidateKinds
{
    public const string Class = "class";
    public const string Method = "method";
}

/// <summary>
/// A test class or method found in source. <see cref="Type"/> is the managed type name the runners report
/// (<c>Namespace.Outer+Inner</c>, with <c>`1</c> for generic types); <see cref="Name"/> is the method name (for
/// classes, the type's simple name). <see cref="Range"/> covers the declaration, <see cref="SelectionRange"/> its name.
/// <see cref="Parameterized"/> marks theories and data-driven tests, whose cases only a runner can list.
/// </summary>
public sealed record TestCandidate(
    string Kind,
    string Name,
    string Type,
    string? Namespace,
    Range Range,
    Range SelectionRange,
    bool Parameterized)
{
    /// <summary>
    /// The file that declares the test when it isn't the scanned one (inherited from a class there); the ranges are in it.
    /// A test inherited from an assembly has none, and its class's range.
    /// </summary>
    public string? Uri { get; init; }
}

/// <summary>
/// The tests of one document. <see cref="DependsOn"/> are the other source files they come from (base classes, attribute
/// classes), as URIs: when one changes, this document's tests may have too.
/// </summary>
public sealed record DocumentTestCandidates(string Uri, TestCandidate[] Candidates)
{
    public string[]? DependsOn { get; init; }
}

public sealed record TestCandidatesResult(DocumentTestCandidates[] Documents);

/// <summary>
/// <c>codalus/godotTests</c> (M77c): the GDScript test suites of the workspace's Godot projects. <see cref="Frameworks"/>
/// are the frameworks the project has in its <c>addons</c> folder (<c>gdunit4</c>, <c>gut</c>).
/// </summary>
public sealed record GodotTestsResult(GodotTestProject[] Projects);

public sealed record GodotTestProject(string Root, string[] Frameworks, GodotTestSuite[] Suites);

/// <summary>A script that extends GdUnit4's <c>GdUnitTestSuite</c> or GUT's <c>GutTest</c>, itself or through its bases.</summary>
public sealed record GodotTestSuite(string Uri, string ResPath, string Name, string Framework, Range Range, GodotTestCase[] Tests);

/// <summary>A suite's <c>test_</c> function; <see cref="Range"/> is its name.</summary>
public sealed record GodotTestCase(string Name, Range Range);

/// <summary>The type around a position (<c>codalus/typeOutline</c>), for Create Unit Tests.</summary>
public sealed record TypeOutlineParams(TextDocumentIdentifier TextDocument, Position Position);

public sealed record ParameterOutline(string Name, string Type);

/// <summary>A public or internal method; <see cref="Line"/> is its name's zero-based line.</summary>
public sealed record MethodOutline(string Name, string ReturnType, ParameterOutline[] Parameters, bool IsStatic, bool IsAsync, int Line);

/// <summary>
/// A class, record or struct: <see cref="NestedName"/> is <c>Outer.Inner</c> within <see cref="Namespace"/>;
/// <see cref="SelectedMethod"/> is the method the position is in.
/// </summary>
public sealed record TypeOutline(
    string Name,
    string? Namespace,
    string NestedName,
    bool IsStatic,
    bool HasParameterlessConstructor,
    MethodOutline[] Methods,
    string? SelectedMethod);

// ------------------------------------------------------------------ M47 Code Search

/// <summary>
/// Code Search's index (<c>codalus/symbolIndex</c>, ADR 0078): the declarations of the documents in <see cref="Uris"/>,
/// or of every document of the solution when it is null.
/// </summary>
public sealed record SymbolIndexParams(string[]? Uris = null);

/// <summary>
/// A type or member declared in a document: <see cref="Kind"/> is an LSP symbol kind; <see cref="Container"/> is the
/// containing type for a member and the namespace for a type; the position is the name's (zero-based).
/// </summary>
public sealed record IndexedSymbol(string Name, int Kind, int Line, int Character)
{
    public string? Container { get; init; }
}

/// <summary>A document's declarations; <see cref="Project"/> is the project's name.</summary>
public sealed record IndexedDocument(string Uri, string Project, IndexedSymbol[] Symbols);

public sealed record SymbolIndexResult(IndexedDocument[] Documents);

/// <summary>
/// Types of the assemblies the solution references that match <see cref="Query"/> (<c>codalus/externalSymbols</c>,
/// Code Search's "include external items"), at most <see cref="Limit"/>.
/// </summary>
public sealed record ExternalSymbolsParams(string Query, int Limit = 50);

// ------------------------------------------------------------------ M12 navigation extensions

public static class ReferenceItemKinds
{
    public const string Declaration = "declaration";
    public const string Read = "read";
    public const string Write = "write";

    /// <summary>A use that is neither a read nor a write: <c>nameof</c>, a type name, an attribute.</summary>
    public const string Reference = "reference";
}

/// <summary>
/// A reference with what Find All References shows besides its location (<c>codalus/references</c>): how the symbol is
/// used (<see cref="ReferenceItemKinds"/>), the member and project containing it, and its line's text.
/// </summary>
public sealed record ReferenceItem(Location Location, string Kind, string? ContainingMember, string? Project, string LineText)
{
    /// <summary>
    /// The definition the reference is to, as the References window's Definition groups show it
    /// (<c>Shape.Shape(double)</c>): the symbol searched for, or one Find All References cascaded to (an override, a
    /// constructor, an accessor).
    /// </summary>
    public string? Definition { get; init; }

    /// <summary>The definition's LSP symbol kind (its icon).</summary>
    public int? DefinitionKind { get; init; }

    /// <summary>The type containing the reference (<c>App.Program</c>); null at the top level of a namespace.</summary>
    public string? ContainingType { get; init; }

    /// <summary>
    /// Where the reference's name starts in <see cref="LineText"/> (the line trimmed), for its highlight; null when the
    /// server doesn't say.
    /// </summary>
    public int? TextStart { get; init; }
}

public sealed record ReferenceItemsResult(string SymbolName, ReferenceItem[] Items);

public static class InheritanceRelations
{
    public const string Implements = "implements";
    public const string ImplementedBy = "implementedBy";
    public const string Overrides = "overrides";
    public const string OverriddenBy = "overriddenBy";
    public const string Inherits = "inherits";
    public const string InheritedBy = "inheritedBy";
}

public sealed record InheritanceMarginParams(TextDocumentIdentifier TextDocument, Range Range);

/// <summary>A base or derived symbol of a margin entry; <see cref="Location"/> is null for symbols without source.</summary>
public sealed record InheritanceTarget(string Relation, string DisplayName, Location? Location);

/// <summary>A type or member declared on <see cref="Line"/> (zero-based) that has bases or derived symbols.</summary>
public sealed record InheritanceMarginItem(int Line, string DisplayName, string[] Relations, InheritanceTarget[] Targets);

/// <summary>
/// About the symbol at a position (<c>codalus/symbolInfo</c>): F1 help and the Code Definition window's title.
/// <see cref="HelpUrl"/> is the API reference page for framework symbols, or the package's project URL.
/// </summary>
public sealed record SymbolDetails(string DisplayName, string Kind, string? DocumentationId, string? AssemblyName, bool InSource, string? HelpUrl);

// ------------------------------------------------------------------ M12b editing extensions

/// <summary><c>codalus/docCommentTemplate</c>: typing <c>///</c> above a member; the edit completes the comment.</summary>
public sealed record DocCommentTemplate(TextEdit Edit, Position Caret);

/// <summary>
/// <c>codalus/codeCleanup</c> (M12b): the fixes to apply to the whole document (diagnostic ids; null: the default
/// profile), then sorting usings and formatting (both on unless false). The result is a <see cref="WorkspaceEdit"/>.
/// <see cref="Options"/> is the editor's indentation, which formatting follows where the <c>.editorconfig</c> doesn't
/// set it, as <c>textDocument/formatting</c>'s.
/// </summary>
public sealed record CodeCleanupParams(TextDocumentIdentifier TextDocument, string[]? Fixes, bool? SortUsings, bool? Format)
{
    public FormattingOptions? Options { get; init; }
}

/// <summary>
/// <c>codalus/pasteImports</c>: the usings (VB: Imports) that the code just pasted at <see cref="Range"/> needs, as a
/// workspace edit, or null. <see cref="Namespaces"/> are the ones the code was copied under, preferred when a name has
/// several candidates.
/// </summary>
public sealed record PasteImportsParams(TextDocumentIdentifier TextDocument, Range Range, string[]? Namespaces);

/// <summary>A choice of a refactoring's options dialog: a member, a parameter or a flag.</summary>
public sealed record OptionItem(string Id, string Label, bool Checked)
{
    public string? Detail { get; init; }
}

/// <summary>
/// <c>codalus/codeActionOptions</c> (M12b, ADR 0018): what a refactoring needs to ask before it runs (Generate
/// Constructor's members, Extract Interface's name and members, Change Signature's parameters). The client shows a
/// dialog and resolves the action with the answers in its data (<see cref="CodeActionChoices"/>).
/// </summary>
public sealed record CodeActionOptions(string Title, OptionItem[] Items)
{
    /// <summary>A name to enter (the interface name…), with its label; null: none.</summary>
    public string? NameLabel { get; init; }

    public string? Name { get; init; }

    /// <summary>The items can be reordered (Change Signature).</summary>
    public bool Reorderable { get; init; }

    /// <summary>A short text above the items.</summary>
    public string? Message { get; init; }
}

public sealed record CodeActionOptionsParams(CodeAction Action);

/// <summary>The answers: the entered name and the checked items' ids in their order.</summary>
public sealed record CodeActionChoices(string? Name, string[] Selected)
{
    /// <summary>The action with these answers added to its data (<c>choices</c>), ready for <c>codeAction/resolve</c>.</summary>
    public CodeAction AttachTo(CodeAction action)
    {
        var data = action.Data is { ValueKind: System.Text.Json.JsonValueKind.Object } existing
            ? System.Text.Json.Nodes.JsonNode.Parse(existing.GetRawText())!.AsObject()
            : new System.Text.Json.Nodes.JsonObject();
        data["choices"] = System.Text.Json.Nodes.JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(this, ProtocolJsonContext.Default.CodeActionChoices));
        using var document = System.Text.Json.JsonDocument.Parse(data.ToJsonString());
        return action with { Data = document.RootElement.Clone() };
    }
}


/// <summary>
/// Fix All's scopes (#829), as <c>codalus/fixAllScopes</c> names them, widest last. The client adds "this occurrence",
/// which is the listed action resolved as it is.
/// </summary>
public static class FixAllScopes
{
    public const string ContainingMember = "containingMember";
    public const string ContainingType = "containingType";
    public const string Document = "document";
    public const string Project = "project";
    public const string Solution = "solution";
}

/// <summary><c>codalus/fixAllScopes</c>' answer: the scopes the listed fix can be applied in (<see cref="FixAllScopes"/>), narrowest first.</summary>
public sealed record FixAllScopesResult(string[] Scopes);

/// <summary>
/// <c>codalus/fixAll</c>: the listed fix <paramref name="Action"/> applied to every occurrence of its diagnostic in
/// <paramref name="Scope"/>. Progress (the files checked) is reported on <see cref="WorkDoneToken"/> with <c>$/progress</c>.
/// </summary>
public sealed record FixAllParams(CodeAction Action, string Scope)
{
    public string? WorkDoneToken { get; init; }
}

/// <summary><c>$/progress</c>: LSP's work done progress on a token (only <c>report</c> is sent).</summary>
public sealed record ProgressParams(string Token, WorkDoneProgress Value);

/// <summary>A work done progress report: <c>kind</c> is <c>begin</c>, <c>report</c> or <c>end</c>.</summary>
public sealed record WorkDoneProgress(string Kind)
{
    public string? Message { get; init; }

    /// <summary>0 to 100, or null when how far it is isn't known.</summary>
    public int? Percentage { get; init; }

    /// <summary>Codalus: how many items (files) are done of <see cref="Total"/>, for the client to say in its words.</summary>
    public int? Done { get; init; }

    public int? Total { get; init; }
}

// ------------------------------------------------------------------ M12b analysis extensions

/// <summary>
/// <c>codalus/syntaxTree</c> (M12b, the Syntax Visualizer): the document's syntax tree around a position, and what the
/// compiler knows about the node there.
/// </summary>
public sealed record SyntaxTreeParams(TextDocumentIdentifier TextDocument, Position Position);

/// <summary>
/// A node, token or trivia (<see cref="Category"/>: <c>node</c>, <c>token</c>, <c>trivia</c>). Large trees are cut off
/// away from the position: <see cref="Truncated"/> nodes have children that were not sent.
/// </summary>
public sealed record SyntaxNodeItem(string Kind, string Category, Range Range, SyntaxNodeItem[] Children)
{
    /// <summary>The token or trivia text (shortened).</summary>
    public string? Text { get; init; }

    public bool Truncated { get; init; }

    /// <summary>On the path from the root to the innermost item at the position.</summary>
    public bool OnPath { get; init; }
}

/// <summary>An operation of the <c>IOperation</c> tree.</summary>
public sealed record OperationItem(string Kind, string? Type, string Syntax, OperationItem[] Children);

/// <summary>The semantic information about the innermost node at the position.</summary>
public sealed record SyntaxSemantics(string NodeKind)
{
    public string? Symbol { get; init; }

    public string? SymbolKind { get; init; }

    public string? Type { get; init; }

    public string? ConvertedType { get; init; }

    public string? Conversion { get; init; }

    public string? ConstantValue { get; init; }

    public OperationItem? Operation { get; init; }
}

public sealed record SyntaxTreeResult(SyntaxNodeItem Root, SyntaxSemantics? Semantics);

/// <summary>
/// <c>codalus/codeMetrics</c> (M12b): metrics for the project of a document, or for every project when it is null.
/// </summary>
public sealed record CodeMetricsParams(TextDocumentIdentifier? TextDocument);

/// <summary>
/// The metrics of a project, namespace, type or member (<see cref="Kind"/>), as the classic IDE's Code Metrics reports them:
/// the maintainability index (0–100), the cyclomatic complexity, the depth of inheritance, the class coupling, and the
/// lines of source and executable code.
/// </summary>
public sealed record CodeMetricsItem(string Name, string Kind, int MaintainabilityIndex, int CyclomaticComplexity, int DepthOfInheritance, int ClassCoupling, int SourceLines, int ExecutableLines, CodeMetricsItem[] Children)
{
    public Location? Location { get; init; }
}

public sealed record CodeMetricsResult(CodeMetricsItem[] Projects);

/// <summary>
/// <c>codalus/duplicateCode</c> (M86): the copied code of the solution, of the project of <see cref="TextDocument"/>, or,
/// with a <see cref="Range"/> in it, the copies of what is selected there, anywhere in the solution.
/// </summary>
/// <param name="TextDocument">A document of the project; null for the solution.</param>
/// <param name="Range">What is selected in the document.</param>
/// <param name="MinimumStatements">The smallest copy reported.</param>
/// <param name="MinimumSimilarity">The part of the statements that must be the same (0.5 to 1); 1 leaves out copies whose statements differ.</param>
public sealed record DuplicateCodeParams(TextDocumentIdentifier? TextDocument, Range? Range, int MinimumStatements, double MinimumSimilarity);

/// <summary>How a group's places differ (<see cref="DuplicateCodeGroup.Kind"/>).</summary>
public static class DuplicateCodeKinds
{
    /// <summary>The same code.</summary>
    public const string Exact = "exact";

    /// <summary>Other variable names or literals.</summary>
    public const string Renamed = "renamed";

    /// <summary>Statements added, removed or changed.</summary>
    public const string Similar = "similar";
}

/// <summary>One place of copied code: whole statements in <see cref="Member"/> (<c>Order.Total</c>, empty for top-level statements), with their <see cref="Text"/> when it was found.</summary>
public sealed record DuplicateCodePlace(Location Location, string Project, string Member, int Lines, string Text);

/// <summary>Code that occurs in several places. <see cref="Similarity"/>: the part of the statements that are the same, 0 to 1.</summary>
public sealed record DuplicateCodeGroup(string Kind, double Similarity, int Statements, DuplicateCodePlace[] Places);

/// <summary>The groups, the most copied code first, and how many files were read.</summary>
public sealed record DuplicateCodeResult(DuplicateCodeGroup[] Groups, int Files);

/// <summary>
/// <c>codalus/extractDuplicate</c> (M86): the code of the first of <see cref="Places"/> moved into a method called
/// <see cref="Name"/> (null: a name the host picks), and called there and at the others that do the same.
/// </summary>
public sealed record ExtractDuplicateParams(Location[] Places, string? Name, FormattingOptions? Options);

/// <summary>What comes of each place (<see cref="ExtractDuplicateResult.Places"/>).</summary>
public static class ExtractDuplicateStates
{
    /// <summary>It calls the method.</summary>
    public const string Replaced = "replaced";

    /// <summary>In another type or file, which the method isn't written for.</summary>
    public const string OtherType = "otherType";

    /// <summary>It does something else: another literal, member, type or statement.</summary>
    public const string Different = "different";

    /// <summary>Its code can't be a method by itself.</summary>
    public const string Unsupported = "unsupported";
}

/// <summary>The edit (null: the first place can't be extracted), the method's name and type, the state of each place, and whether the type has a member of that name already.</summary>
public sealed record ExtractDuplicateResult(WorkspaceEdit? Edit, string Name, string Type, string[] Places, bool NameTaken);

/// <summary>
/// <c>codalus/graphLayout</c> (M78a): a layered layout of a graph with nested groups, for code maps, layer diagrams and
/// class diagrams (MSAGL, in this host: the shell is Native AOT and MSAGL isn't trim-safe). <see cref="Direction"/> is
/// <see cref="TopToBottom"/>, <see cref="BottomToTop"/>, <see cref="LeftToRight"/> or <see cref="RightToLeft"/>: the
/// way links point from layer to layer.
/// </summary>
public sealed record GraphLayoutParams(GraphLayoutNode[] Nodes, GraphLayoutLink[] Links, string Direction)
{
    public const string TopToBottom = "TopToBottom";
    public const string BottomToTop = "BottomToTop";
    public const string LeftToRight = "LeftToRight";
    public const string RightToLeft = "RightToLeft";
}

/// <summary>
/// A node to place. <see cref="Parent"/> is the id of the group that encloses it (an expanded group), or null at the
/// top. A node that is some node's parent is a group: its size is computed, padded around its children, with a header
/// band of <see cref="Height"/> at the top, and <see cref="Width"/> and <see cref="Height"/> are its header's minimum size.
/// </summary>
public sealed record GraphLayoutNode(string Id, double Width, double Height, string? Parent);

public sealed record GraphLayoutLink(string Source, string Target);

public sealed record GraphPoint(double X, double Y);

/// <summary>A placed node: its top-left corner and size, in the input's units; never negative.</summary>
public sealed record GraphLayoutNodeResult(string Id, double X, double Y, double Width, double Height);

/// <summary>
/// A routed link: <see cref="Index"/> into <see cref="GraphLayoutParams.Links"/>, and a polyline from the source's
/// boundary to the target's (at least two points; the arrowhead goes at the last one). A link to an unknown node has none.
/// </summary>
public sealed record GraphLayoutLinkResult(int Index, GraphPoint[] Points);

/// <summary>The placed nodes, the routed links, and the size of the whole drawing.</summary>
public sealed record GraphLayoutResult(GraphLayoutNodeResult[] Nodes, GraphLayoutLinkResult[] Links, double Width, double Height);

/// <summary>
/// <c>codalus/codeMap</c> (M78a): the nodes and links of a code map (a dependency graph, as the classic IDE's Code Map
/// draws it). <see cref="Request"/>:
/// <list type="bullet">
/// <item><see cref="Solution"/>: the projects and the external assemblies they use, with their references;</item>
/// <item><see cref="Expand"/> (<see cref="NodeId"/>): a node's children, and the links from each of them;</item>
/// <item><see cref="SymbolsRequest"/> (<see cref="Symbols"/>): the symbols at positions (a file's types at 0,0 or outside
/// any type) with their ancestors;</item>
/// <item><see cref="Related"/> (<see cref="NodeId"/>, <see cref="Relation"/>): the nodes related to one, with their
/// ancestors and the links.</item>
/// </list>
/// </summary>
public sealed record CodeMapParams(string Request, string? NodeId, CodeMapSymbol[]? Symbols, string? Relation)
{
    public const string Solution = "solution";
    public const string Expand = "expand";
    public const string SymbolsRequest = "symbols";
    public const string Related = "related";

    public const string Calls = "calls";
    public const string Callers = "callers";
    public const string Base = "base";
    public const string Derived = "derived";
    public const string References = "references";
    public const string Fields = "fields";
    public const string Members = "members";
    public const string ContainingType = "containingType";
}

/// <summary>A position in a document: the symbol there, or the file's types (0,0, or outside any type).</summary>
public sealed record CodeMapSymbol(TextDocumentIdentifier TextDocument, Position Position);

/// <summary>
/// A node of a code map. <see cref="Id"/> is stable, so a saved map can be expanded again: an assembly's name
/// (<c>App.Core</c>), a namespace (<c>App.Core|N:App.Core.Models</c>; the global namespace is <c>App.Core|N:</c>), a type
/// or a member (<c>App.Core|</c> and its documentation comment id). <see cref="Parent"/> is the id of the node it nests
/// in (namespaces in assemblies, types in namespaces, nested types and members in types); <see cref="Category"/> is
/// <c>Assembly</c>, <c>Namespace</c>, <c>Class</c>, <c>Interface</c>, <c>Struct</c>, <c>Enum</c>, <c>Delegate</c>,
/// <c>Record</c>, <c>Module</c>, <c>Method</c>, <c>Property</c>, <c>Field</c>, <c>Event</c>, <c>Constructor</c> or
/// <c>Operator</c>. <see cref="Uri"/> and <see cref="Range"/> are the declaration's first place in source (null for
/// metadata); <see cref="External"/> is true for what isn't in the solution.
/// </summary>
public sealed record CodeMapNode(string Id, string Label, string Category, string? Parent, bool HasChildren, string? Uri, Range? Range, string? Accessibility, bool External);

/// <summary>
/// A dependency. <see cref="Category"/> is <c>Calls</c>, <c>InheritsFrom</c>, <c>Implements</c> or <c>References</c>.
/// <see cref="TargetPath"/> is the target's ancestor chain from its assembly down to the target itself, so the shell can
/// draw the link to the deepest node of it that the map shows; <see cref="Count"/> is how many uses it rolls up.
/// </summary>
public sealed record CodeMapLink(string Source, string Target, string Category, string[] TargetPath, int Count);

public sealed record CodeMapResult(CodeMapNode[] Nodes, CodeMapLink[] Links);

/// <summary>
/// <c>codalus/layerValidation</c> (M78b): a layer diagram (<see cref="Diagram"/>, the <c>.layerdiagram</c>'s text, at
/// <see cref="Path"/>) checked against every C# and Visual Basic project of the solution, with the same rules as the
/// Codalus.DependencyValidation analyzer (<see cref="Validate"/>), or the dependencies the code has between the layers
/// (<see cref="Dependencies"/>), for Generate Dependencies.
/// </summary>
public sealed record LayerValidationParams(string Diagram, string Path, string Mode)
{
    public const string Validate = "validate";
    public const string Dependencies = "dependencies";
}

/// <summary>
/// What validation found: its rule (<c>DV0001</c> …), message and place (null for one on the diagram itself), and for a
/// dependency the ids of the layers of the code that uses (<see cref="FromLayers"/>) and of the code used (<see cref="ToLayers"/>).
/// </summary>
public sealed record LayerViolation(string Rule, string Message, string? Uri, Range? Range, string[] FromLayers, string[] ToLayers);

/// <summary>How many uses the code in one layer makes of the code in another.</summary>
public sealed record LayerDependencyCount(string From, string To, int Count);

/// <summary><see cref="Error"/>: why the diagram couldn't be checked (it can't be read).</summary>
public sealed record LayerValidationResult(LayerViolation[] Violations, LayerDependencyCount[] Dependencies, string? Error);

/// <summary>
/// <c>codalus/classDiagram</c> (M78c): the types a class diagram draws, as the code has them. <see cref="Request"/>:
/// <list type="bullet">
/// <item><see cref="Types"/> (<see cref="Names"/>): the types of these full names (<c>Contoso.Shapes.Circle</c>, a nested
/// type's containing types before it, generic parameters in angle brackets), as a <c>.cd</c> file names them;</item>
/// <item><see cref="SymbolsRequest"/> (<see cref="Symbols"/>): the type at each position, or a file's types (0,0, or
/// outside any type);</item>
/// <item><see cref="ProjectRequest"/> (<see cref="Project"/>, a project file's path): the project's types.</item>
/// </list>
/// The last two answer only the names (<see cref="ClassDiagramResult.Names"/>), the first the types.
/// </summary>
public sealed record ClassDiagramParams(string Request, string[]? Names = null, CodeMapSymbol[]? Symbols = null, string? Project = null)
{
    public const string Types = "types";
    public const string SymbolsRequest = "symbols";
    public const string ProjectRequest = "project";
}

/// <summary>
/// A type as a class diagram draws it. <see cref="Name"/> is its full name, as a <c>.cd</c> file writes it;
/// <see cref="Label"/> its name in its language (<c>Repository&lt;T&gt;</c>, <c>Repository(Of T)</c>). <see cref="Kind"/>
/// is the <c>.cd</c> element: <c>Class</c> (records and modules too), <c>Interface</c>, <c>Struct</c>, <c>Enum</c> or
/// <c>Delegate</c>; <see cref="Keyword"/> what the shape's header says under the name (<c>Class</c>, <c>Abstract
/// Class</c>, <c>Static Class</c>, <c>Record</c>, <c>Module</c>…). <see cref="BaseType"/> and <see cref="Interfaces"/>
/// are full names (no base for <c>object</c>, <c>ValueType</c>, <c>Enum</c>); <see cref="Project"/> is the project
/// file's path and <see cref="FileName"/> the file relative to its folder. <see cref="IsSource"/> is false for a type
/// only in metadata (drawn read-only); <see cref="Language"/> is <c>C#</c> or <c>Visual Basic</c>.
/// </summary>
public sealed record ClassDiagramType(
    string Name,
    string Label,
    string Kind,
    string Keyword,
    string Accessibility,
    string? BaseType,
    string[] Interfaces,
    ClassDiagramMember[] Members,
    string? Uri,
    Range? Range,
    string? Project,
    string? FileName,
    string Language,
    bool IsSource,
    string? Summary,
    string? Signature);

/// <summary>
/// A member of a <see cref="ClassDiagramType"/>. <see cref="Id"/> is its documentation comment id; <see cref="Kind"/> is
/// <c>Field</c>, <c>Property</c>, <c>Method</c>, <c>Event</c>, <c>Constructor</c>, <c>Destructor</c>, <c>Operator</c>,
/// <c>Value</c> (an enum's) or <c>NestedType</c>; <see cref="Type"/> its type, or a method's return type, in its
/// language (empty for none); <see cref="Parameters"/> a method's parameters as written (<c>double scale</c>), else empty.
/// <see cref="Association"/> is the full name of the solution's type a field or property holds, for an association line;
/// <see cref="CollectionItem"/> the one its collection holds.
/// </summary>
public sealed record ClassDiagramMember(
    string Id,
    string Name,
    string Kind,
    string Type,
    string Parameters,
    string Accessibility,
    bool IsStatic,
    bool IsAbstract,
    string? Summary,
    string? Association,
    string? CollectionItem,
    string? Uri,
    Range? Range);

/// <summary>The types found (<see cref="Missing"/>: the names asked for that the solution doesn't have), or the names a request found.</summary>
public sealed record ClassDiagramResult(ClassDiagramType[] Types, string[] Missing, string[] Names);

/// <summary>
/// <c>codalus/classDiagramEdit</c> (M78c): one change to the code made from a class diagram, in C# or Visual Basic
/// alike (Roslyn's <c>SyntaxGenerator</c>), answered as a <see cref="WorkspaceEdit"/> the shell applies as one undo.
/// <see cref="Edit"/>, and what each reads:
/// <list type="bullet">
/// <item><see cref="AddMember"/>: <see cref="TypeName"/>, <see cref="Kind"/> (<c>Method</c>, <c>Property</c>,
/// <c>Field</c>, <c>Event</c>, <c>Constructor</c>, <c>Value</c>), <see cref="Name"/>, <see cref="Type"/> (in the type's
/// language; empty: the language's default), <see cref="Accessibility"/>;</item>
/// <item><see cref="Rename"/>: <see cref="TypeName"/> or <see cref="MemberId"/>, <see cref="Name"/> (every reference too);</item>
/// <item><see cref="SetType"/>: <see cref="MemberId"/>, <see cref="Type"/>;</item>
/// <item><see cref="SetAccessibility"/>: <see cref="TypeName"/> or <see cref="MemberId"/>, <see cref="Accessibility"/>
/// (<c>public</c>, <c>internal</c>, <c>protected</c>, <c>protected internal</c>, <c>private protected</c>, <c>private</c>);</item>
/// <item><see cref="SetSummary"/>: <see cref="TypeName"/> or <see cref="MemberId"/>, <see cref="Text"/> (its <c>summary</c> doc comment; empty removes it);</item>
/// <item><see cref="Delete"/>: <see cref="TypeName"/> (the type's declarations) or <see cref="MemberId"/>;</item>
/// <item><see cref="SetBase"/>: <see cref="TypeName"/>, <see cref="Type"/> (the base's full name; null removes it);</item>
/// <item><see cref="AddInterface"/>, <see cref="RemoveInterface"/>: <see cref="TypeName"/>, <see cref="Type"/> (the interface's full name);</item>
/// <item><see cref="NewType"/>: <see cref="Kind"/> (<c>Class</c>, <c>AbstractClass</c>, <c>Interface</c>, <c>Struct</c>,
/// <c>Record</c>, <c>Enum</c>, <c>Delegate</c>, <c>Module</c>), <see cref="Name"/>, <see cref="Accessibility"/>,
/// <see cref="Project"/> (its file's path), <see cref="File"/> (a new file's path, or an existing one's to add it to),
/// <see cref="Namespace"/> (null: the project's root namespace and the file's folders).</item>
/// </list>
/// <see cref="Options"/> are the editor's, for the code written (as a code action's).
/// </summary>
public sealed record ClassDiagramEditParams(
    string Edit,
    string? TypeName = null,
    string? MemberId = null,
    string? Name = null,
    string? Type = null,
    string? Accessibility = null,
    string? Text = null,
    string? Kind = null,
    string? Project = null,
    string? File = null,
    string? Namespace = null,
    FormattingOptions? Options = null)
{
    public const string AddMember = "addMember";
    public const string Rename = "rename";
    public const string SetType = "setType";
    public const string SetAccessibility = "setAccessibility";
    public const string SetSummary = "setSummary";
    public const string Delete = "delete";
    public const string SetBase = "setBase";
    public const string AddInterface = "addInterface";
    public const string RemoveInterface = "removeInterface";
    public const string NewType = "newType";
}

/// <summary>
/// The change (null when there's none to make), or why it can't be made (<see cref="Error"/>, for the user); <see cref="Result"/>
/// is the new or renamed member's id, or the new or renamed type's full name.
/// </summary>
public sealed record ClassDiagramEditResult(WorkspaceEdit? Edit, string? Error, string? Result);

/// <summary><c>codalus/aspnet/endpoints</c>: every project's endpoints, or one project's (by the path of its project file).</summary>
public sealed record AspNetEndpointsParams(string? Project = null);

/// <summary>
/// An endpoint. <see cref="HttpMethod"/> is <c>GET</c>, <c>POST</c>… or <c>*</c> (any). <see cref="Route"/> is the
/// full route template with group and controller prefixes; <see cref="Kind"/> is <c>minimal</c> or <c>controller</c>.
/// <see cref="Location"/> is the handler (a method, or the lambda).
/// </summary>
public sealed record AspNetEndpoint(string HttpMethod, string Route, string Handler, string Kind, string Project, string ProjectPath, Location Location);

public sealed record AspNetEndpointsResult(AspNetEndpoint[] Endpoints);

/// <summary><c>codalus/tests/impacted</c> (M74a, ADR 0138): the saved documents' changed lines (0-based, inclusive).</summary>
public sealed record ImpactedTestsParams(ImpactedTestsChange[] Changes);

public sealed record ImpactedTestsChange(string Uri, Range[] Ranges);

/// <summary>
/// The test methods the changed members reach, directly or through callers, overrides and interface members; or
/// <see cref="Unbounded"/> with why, when the analysis can't bound them (a change outside a type, a file that isn't C#,
/// too much to search). <see cref="Searched"/>: how many symbols the search visited.
/// </summary>
public sealed record ImpactedTestsResult(ImpactedTest[] Tests, bool Unbounded, string? Reason, int Searched);

/// <summary>A test method: its document and the range of its name, and <c>Namespace.Type.Method</c>.</summary>
public sealed record ImpactedTest(string Uri, Range Range, string Name);

/// <summary><c>codalus/ef/contexts</c> (M27a, ADR 0036): the DbContext types of every project, or of one.</summary>
public sealed record EfContextsParams(string? Project = null);

/// <summary>
/// A class deriving from EF Core's <c>DbContext</c>, found with the semantic model without building or running anything.
/// <see cref="Provider"/> is the EF Core provider package its configuration uses (from <c>UseSqlite</c>,
/// <c>UseSqlServer</c>, <c>UseNpgsql</c>… in <c>OnConfiguring</c> or an <c>AddDbContext&lt;T&gt;</c> call anywhere in the
/// solution, or Aspire's <c>Add…DbContext&lt;T&gt;</c>); <see cref="ConnectionName"/> is the configuration name given to
/// <c>GetConnectionString</c> (or Aspire's connection name). <see cref="Entities"/> are the types of its <c>DbSet</c>s.
/// </summary>
public sealed record EfDiscoveredContext(
    string Project,
    string Name,
    string FullName,
    Location Location,
    string? Provider,
    string? ConnectionName,
    string[] Entities,
    bool HasDesignTimeFactory);

public sealed record EfDiscoveredContextsResult(EfDiscoveredContext[] Contexts);

/// <summary>
/// <c>codalus/sql/context</c> (M27b, ADR 0038), client → SQL server notification: a SQL document's dialect
/// (<c>sqlserver</c>, <c>postgresql</c>, <c>mysql</c>, <c>sqlite</c> or <c>sql</c> when it has no connection) and the
/// connection's schema, for completion and hover. Sent when the editor's connection or its schema changes.
/// </summary>
public sealed record SqlContextParams(string Uri, string Dialect, string? DefaultSchema, SqlSchemaObject[] Objects);

/// <summary>A table, view, procedure or function (<see cref="Kind"/>) of the connection's database.</summary>
public sealed record SqlSchemaObject(string? Schema, string Name, string Kind, SqlSchemaColumn[] Columns);

public sealed record SqlSchemaColumn(string Name, string Type, bool IsKey, bool Nullable);

/// <summary><c>codalus/xaml/logicalTree</c> (M19a, ADR 0047): an <c>.axaml</c> file's controls as the previewer's logical tree.</summary>
public sealed record XamlLogicalTreeParams(TextDocumentIdentifier TextDocument);

/// <summary>
/// A control the XAML declares: <see cref="Type"/> is the type's name (the root's <c>x:Class</c> name, which is what
/// runs), <see cref="Name"/> its <c>x:Name</c>, <see cref="Range"/> the element from its start tag to its end tag,
/// <see cref="Tag"/> its start tag, and <see cref="Children"/> its logical children (through content properties, not templates, styles or resources).
/// </summary>
public sealed record XamlLogicalNode(string Type, string? Name, Range Range, Range Tag, XamlLogicalNode[] Children);

public sealed record XamlLogicalTreeResult(XamlLogicalNode[] Nodes);

/// <summary>
/// <c>codalus/winforms/read</c> (M41a, ADR 0073): a form's or user control's designer model, from its code file
/// (<c>MainForm.cs</c>) or its designer file (<c>MainForm.Designer.cs</c>).
/// </summary>
public sealed record WinFormsReadParams(TextDocumentIdentifier TextDocument)
{
    /// <summary>The form's <c>.resx</c> files as the designer has them (M41b), which win over the files on disk.</summary>
    public DesignerFileText[]? ResourceFiles { get; init; }
}

/// <summary>A file's text as the client has it, unsaved (M41b): a form's <c>.resx</c> file the designer edits.</summary>
public sealed record DesignerFileText(string Path, string Text);

/// <summary>
/// The designer files of a class (<see cref="CodeFile"/> and <see cref="DesignerFile"/>) and, when InitializeComponent
/// can be read, its <see cref="Model"/>. Otherwise <see cref="Problem"/> says why, at <see cref="ProblemLine"/>
/// (zero-based) of the designer file when it's a statement: the file opens as code, as the classic IDE does.
/// <see cref="IsDesignable"/> is false when the class isn't a form, a user control or another control.
/// </summary>
public sealed record WinFormsReadResult(string? CodeFile, string? DesignerFile, bool IsDesignable, DesignerModel? Model, string? Problem, int? ProblemLine)
{
    /// <summary>The <c>.resx</c> next to the code file, if any.</summary>
    public string? ResourceFile { get; init; }

    /// <summary>The project the file belongs to.</summary>
    public string? Project { get; init; }

    /// <summary>The class's full name (<c>WinFormsApp.MainForm</c>), whose compiled resources <c>resources</c> reads.</summary>
    public string? ClassFullName { get; init; }

    /// <summary>The form is localizable (M41b): its default <c>.resx</c> says <c>$this.Localizable</c>, so its localizable properties are written there.</summary>
    public bool IsLocalizable { get; init; }

    /// <summary>The cultures the form has resources for besides the default (<c>fr</c> for <c>MainForm.fr.resx</c>), sorted.</summary>
    public string[] Cultures { get; init; } = [];

    /// <summary>The non-visual components in the order of their tray locations (the <c>.resx</c>'s <c>TrayLocation</c> metadata), for the component tray.</summary>
    public string[] TrayOrder { get; init; } = [];

    /// <summary>
    /// Read without all of the project's types (#76): from Miscellaneous Files (the C# host doesn't have the project
    /// yet), from a compilation without Windows Forms (before the restore), or with types named by their syntax. The
    /// designer reads the form again once the C# service has loaded the projects.
    /// </summary>
    public bool IsPartial { get; init; }
}

/// <summary>The kinds of <see cref="DesignerEdit"/>.</summary>
public static class DesignerEditKinds
{
    /// <summary>Sets <see cref="DesignerEdit.Property"/> of <see cref="DesignerEdit.Component"/> to <see cref="DesignerEdit.Value"/>, or removes its assignment when the value is null (the default).</summary>
    public const string SetProperty = "setProperty";

    /// <summary>Adds a component: its field, creation, section with <see cref="DesignerEdit.Properties"/>, and its <c>Controls.Add</c> in <see cref="DesignerEdit.Parent"/>.</summary>
    public const string AddComponent = "addComponent";

    /// <summary>Removes a component and every statement about it.</summary>
    public const string RemoveComponent = "removeComponent";

    /// <summary>Renames a component (<see cref="DesignerEdit.NewName"/>): its field, statements, section, <c>Name</c>, and its uses in the class.</summary>
    public const string RenameComponent = "renameComponent";

    /// <summary>Moves a control to another parent (<see cref="DesignerEdit.Parent"/>, <see cref="DesignerEdit.ParentPath"/>, <see cref="DesignerEdit.Cell"/>, <see cref="DesignerEdit.Index"/>).</summary>
    public const string SetParent = "setParent";

    /// <summary>Hooks <see cref="DesignerEdit.Event"/> to <see cref="DesignerEdit.Handler"/>, generating the handler in the code file when it doesn't exist.</summary>
    public const string AddEvent = "addEvent";

    /// <summary>Unhooks <see cref="DesignerEdit.Event"/> (the handler method stays, as in the classic IDE).</summary>
    public const string RemoveEvent = "removeEvent";

    /// <summary>
    /// Moves a control's <c>Controls.Add</c> to <see cref="DesignerEdit.Index"/> among its parent's (M41b): the z-order,
    /// front first, and a tab page's position, as the classic IDE writes them. The statement's text moves as it is.
    /// </summary>
    public const string SetChildIndex = "setChildIndex";

    /// <summary>
    /// Sets an extender property (M41b): <c>provider.SetProperty(component, value)</c> (<see cref="DesignerEdit.Provider"/>,
    /// <see cref="DesignerEdit.Property"/>) in the extended component's section, or removes it when the value is null.
    /// </summary>
    public const string SetExtender = "setExtender";

    /// <summary>
    /// Writes a collection (M41b): <see cref="DesignerEdit.Items"/> as <c>component.Property.AddRange(new Type[] { … })</c>
    /// (<see cref="DesignerEdit.Method"/> <c>AddRange</c>, <see cref="DesignerEdit.Type"/> the element type), one
    /// <c>Add(item)</c> each (<c>Add</c>), or <c>Images.SetKeyName(i, key)</c> each (<c>SetKeyName</c>), in place of the
    /// statements that filled it; no items, no statement.
    /// </summary>
    public const string SetCollection = "setCollection";

    /// <summary>Declares a local object (M41b): <c>Type name = value;</c> before the components are created (a <c>ListViewItem</c>).</summary>
    public const string AddLocal = "addLocal";

    /// <summary>
    /// Binds <see cref="DesignerEdit.Property"/> (M41b): <c>component.DataBindings.Add(value)</c> with the binding as
    /// <see cref="DesignerEdit.Value"/> (<c>new Binding("Text", bindingSource1, "Name", true)</c>), replacing the
    /// property's binding, or removing it when the value is null.
    /// </summary>
    public const string SetDataBinding = "setDataBinding";

    /// <summary>
    /// Sets or removes a key of the form's <c>.resx</c> for <see cref="DesignerEdit.Culture"/> (M41b):
    /// <see cref="DesignerEdit.Key"/>, <see cref="DesignerEdit.Resource"/>, <see cref="DesignerEdit.Metadata"/>.
    /// </summary>
    public const string SetResource = "setResource";

    /// <summary>
    /// Adds (<see cref="DesignerEdit.Localized"/> true) or removes <c>resources.ApplyResources(component, "name")</c>,
    /// the first statement of a localizable form's component's section (M41b).
    /// </summary>
    public const string SetLocalized = "setLocalized";
}

/// <summary>
/// A change the designer makes. <see cref="Component"/> is a name, empty for the root. <see cref="Parent"/> is the
/// parent control's name (empty for the root), <see cref="ParentPath"/> a sub-control holding its children
/// (<c>Panel1</c> of a <c>SplitContainer</c>), <see cref="Cell"/> a <c>TableLayoutPanel</c>'s column and row, and
/// <see cref="Index"/> the position in the parent's <c>Controls</c> (0, the front, is where new controls go).
/// </summary>
public sealed record DesignerEdit
{
    public required string Kind { get; init; }

    public string Component { get; init; } = string.Empty;

    public string? Property { get; init; }

    public DesignerValue? Value { get; init; }

    public string? Type { get; init; }

    public DesignerValue[]? CreationArguments { get; init; }

    public string? Parent { get; init; }

    public string? ParentPath { get; init; }

    public int[]? Cell { get; init; }

    public int? Index { get; init; }

    /// <summary>The new component's properties in the order they are written (the writer sorts them as the classic IDE does).</summary>
    public DesignerPropertyValue[]? Properties { get; init; }

    /// <summary>The new component implements <c>ISupportInitialize</c> (BeginInit and EndInit around the statements).</summary>
    public bool SupportsInitialize { get; init; }

    public string? NewName { get; init; }

    public string? Event { get; init; }

    public string? Handler { get; init; }

    /// <summary>The event's delegate type (<c>System.EventHandler</c>), when the caller knows it; else the C# host finds it.</summary>
    public string? DelegateType { get; init; }

    /// <summary>The handler's parameters as <c>Type name</c> pairs (<c>System.Object sender</c>), when the caller knows them.</summary>
    public string[]? HandlerParameters { get; init; }

    /// <summary>An extender property's provider (<c>toolTip1</c>).</summary>
    public string? Provider { get; init; }

    /// <summary>How a collection is written: <c>AddRange</c>, <c>Add</c> or <c>SetKeyName</c>.</summary>
    public string? Method { get; init; }

    public DesignerValue[]? Items { get; init; }

    /// <summary>
    /// #461: what <see cref="DesignerEditKinds.SetCollection"/> writes just before the collection's statement: the
    /// properties of the locals its items are, and their own collections (a DevExpress <c>GridLevelNode</c>'s
    /// <c>RelationName</c> and <c>Nodes.AddRange</c>), as the classic IDE writes them in the owner's section.
    /// </summary>
    public DesignerStatement[]? Statements { get; init; }

    /// <summary>A <c>.resx</c> key.</summary>
    public string? Key { get; init; }

    /// <summary>The <c>.resx</c>'s culture: empty or null for the default one.</summary>
    public string? Culture { get; init; }

    public DesignerResource? Resource { get; init; }

    public bool Metadata { get; init; }

    public bool? Localized { get; init; }
}

/// <summary><c>codalus/winforms/edit</c>: <see cref="Edits"/> applied in order to the designer file at <see cref="Version"/>.</summary>
public sealed record WinFormsEditParams(TextDocumentIdentifier TextDocument, DesignerEdit[] Edits)
{
    public int? Version { get; init; }

    /// <summary>The form's <c>.resx</c> files as the designer has them (M41b), which win over the files on disk.</summary>
    public DesignerFileText[]? ResourceFiles { get; init; }
}

/// <summary>
/// The edit to apply (minimal text edits of the designer file, and of the code file for a new event handler; a rename
/// also reaches the class's other uses), the model after it, and where a new or existing event handler is.
/// <see cref="Error"/> says why nothing could be done.
/// </summary>
public sealed record WinFormsEditResult(WorkspaceEdit Edit, DesignerModel? Model, string? Error)
{
    public Location? Handler { get; init; }
}

/// <summary>
/// <c>codalus/winforms/toolbox</c>: the components a project and the projects it references declare, and (#454) those
/// of the assemblies it references (its packages'), for the Toolbox; then (#460) those of <see cref="Assemblies"/>, the
/// assemblies the user chose in Choose Toolbox Items that the project doesn't reference (paths).
/// </summary>
public sealed record WinFormsToolboxParams(string Project)
{
    public string[] Assemblies { get; init; } = [];
}

/// <summary>
/// A component for the Toolbox: its full type name, its display name, and its group: the project that declares it, else
/// the package its assembly comes from (the assembly's name outside a package).
/// </summary>
public sealed record WinFormsToolboxItem(string Type, string Name, string Project, bool IsControl)
{
    public string? Description { get; init; }

    /// <summary>
    /// The Toolbox tab its <c>[ToolboxTabName]</c> names (#460; a control library's, "DX.26.1: Common Controls"): the
    /// Toolbox groups it there instead of under <see cref="Project"/>.
    /// </summary>
    public string? Tab { get; init; }

    /// <summary>
    /// The picture its <c>[ToolboxBitmap]</c> names (#460), as its assembly embeds it (a <c>.bmp</c>, <c>.png</c> or
    /// <c>.ico</c>), base64; null when it has none the host could read.
    /// </summary>
    public string? Bitmap { get; init; }

    /// <summary>The assembly it comes from, for an item of one of the request's <see cref="WinFormsToolboxParams.Assemblies"/> (a path).</summary>
    public string? Assembly { get; init; }
}

public sealed record WinFormsToolboxResult(WinFormsToolboxItem[] Items);

/// <summary>
/// Starts a Hot Reload session (M55) named <see cref="Session"/> for the debugged program built from
/// <see cref="Projects"/> (project file paths; empty: every project), with the runtime's <see cref="Capabilities"/> (Roslyn's names).
/// </summary>
public sealed record HotReloadStartParams(string Session, string[] Projects, string[] Capabilities)
{
    /// <summary>
    /// The folder the program's build went to instead of each project's usual output, relative to the project's own
    /// (M68d: <c>bin/Debug/codalus-device</c>, F5's build for an iPhone or Mac Catalyst, which builds the projects it
    /// references there too): the baseline is each project's assembly found there and the PDB beside it. Null: the
    /// projects' outputs.
    /// </summary>
    public string? OutputFolder { get; init; }
}

/// <summary>
/// <c>codalus/debug/compileExpression</c> (M58): <see cref="Expression"/> as the user wrote it, to compile where a
/// frame is stopped: <see cref="Line"/> and <see cref="Column"/> (1-based; column 0: the line's start) of
/// <see cref="SourcePath"/>, in the project that built <see cref="ModulePath"/>.
/// </summary>
public sealed record CompileExpressionParams(string Expression, string SourcePath, int Line, int Column = 0, string? ModulePath = null);

/// <summary>
/// The compiled expression: an assembly whose static method <see cref="MethodName"/> of <see cref="TypeName"/> returns
/// the expression's value as an object (null for one without a value). <see cref="Parameters"/> are what the debugger
/// passes it, in order, each an expression its own evaluator reads: <see cref="This"/>, a local's or a parameter's
/// name, or <c>this.Name</c>. The method is generic over the frame's <see cref="TypeParameters"/> type parameters (the
/// types' first, as the runtime orders a frame's type arguments). <see cref="Errors"/> instead when it doesn't compile.
/// </summary>
public sealed record CompileExpressionResult(byte[]? Assembly, string? TypeName, string? MethodName, string[] Parameters, int TypeParameters, string[] Errors)
{
    public const string This = "this";
}

/// <summary>
/// Names a Hot Reload session (update, commit, discard, end). An update made while the program is stopped carries
/// <see cref="ActiveStatements"/> (M58): where each thread's frames are, so the frames in an edited method can go on in
/// its new version, and an edit they can't follow is a rude edit. Null while the program runs.
/// </summary>
public sealed record HotReloadSessionParams(string Session, HotReloadActiveStatement[]? ActiveStatements = null);

/// <summary>
/// A statement a stopped thread's frame is at: the method (its module's MVID, its token and the version the frame runs),
/// the IL offset, and the statement's span in <see cref="Document"/> as the program's symbols have it (1-based).
/// <see cref="Leaf"/>: the thread's innermost frame; <see cref="UpToDate"/>: the method's newest version.
/// </summary>
public sealed record HotReloadActiveStatement(Guid ModuleId, int MethodToken, int MethodVersion, int IlOffset, string Document, int StartLine, int StartColumn, int EndLine, int EndColumn, bool Leaf, bool UpToDate)
{
    /// <summary>The frame is in the middle of the statement: Roslyn refuses an edit of it.</summary>
    public bool PartiallyExecuted { get; init; }
}

/// <summary>
/// Where an active statement is after the edit (M58): the frame at <see cref="IlOffset"/> of the method's version goes
/// on at the statement that starts at <see cref="StartLine"/> and <see cref="StartColumn"/> (1-based) in the new one.
/// </summary>
public sealed record HotReloadActiveStatementUpdate(int MethodToken, int MethodVersion, int IlOffset, int StartLine, int StartColumn);

/// <summary>
/// The edits since the session's start or its last commit. <see cref="Status"/>: <c>none</c> (nothing to apply),
/// <c>ready</c> (<see cref="Updates"/> to apply, rude edits that need <see cref="ProjectsToRestart"/> restarted, or only
/// <see cref="NotRunning"/>), or <c>blocked</c> (<see cref="Errors"/>: the code doesn't compile). <see cref="RudeEdits"/>
/// are those in the session's running projects and the projects they reference.
/// </summary>
public sealed record HotReloadUpdateResult(string Status, HotReloadModuleUpdate[] Updates, HotReloadDiagnostic[] RudeEdits, HotReloadDiagnostic[] Errors, string[] ProjectsToRestart)
{
    /// <summary>
    /// Rude edits in projects no running project references: Roslyn restarts nothing for them, and a commit takes them as
    /// the next build's (it rebuilds those projects in dotnet watch's terms).
    /// </summary>
    public HotReloadDiagnostic[] NotRunning { get; init; } = [];

    public const string None = "none";
    public const string Ready = "ready";
    public const string Blocked = "blocked";
}

/// <summary>One module's deltas (its MVID; base64 in JSON), from <see cref="Project"/>.</summary>
public sealed record HotReloadModuleUpdate(Guid ModuleId, string Project, byte[] MetadataDelta, byte[] IlDelta, byte[] PdbDelta, int[] UpdatedTypes)
{
    /// <summary>Where the active statements of the module's edited methods are in their new versions (M58); empty for an edit made while the program runs.</summary>
    public HotReloadActiveStatementUpdate[] ActiveStatements { get; init; } = [];
}

/// <summary>A rude edit or an error: Roslyn's id (<c>ENC0004</c>, <c>CS1002</c>), its message, and where.</summary>
public sealed record HotReloadDiagnostic(string Id, string Message, Location? Location)
{
    /// <summary>
    /// For a rude edit in a source generator's document, which nobody edits: its lines around the edit in the session's
    /// baseline and now, and how the project's inputs changed since (a rude edit no edit made, macOS CI, run 45872232919).
    /// </summary>
    public string? Detail { get; init; }
}

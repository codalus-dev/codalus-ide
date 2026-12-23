using Codalus.DependencyValidation;
using Codalus.LanguageServices.Protocol;
using Codalus.Projects.Protocol;
using Codalus.Rpc;
using Codalus.Shell.ViewModels;
using Codalus.Shell.Views;
using Codalus.Workbench.CodeMaps;
using Codalus.Workbench.Localization;
using Codalus.Workbench.Projects;

namespace Codalus.Shell;

/// <summary>
/// Layer diagrams (M78b, ADR 0142): <c>.layerdiagram</c> documents, Add to Layer Diagram from Solution Explorer and
/// Class View, Validate (<c>codalus/layerValidation</c> in the C# language host) and Add Dependency Validation, which
/// makes every build check the diagram with the <c>Codalus.DependencyValidation</c> analyzer.
/// </summary>
public sealed partial class ShellHost
{
    /// <summary>The analyzer's package, and the version Add Dependency Validation installs (its project's own).</summary>
    public const string DependencyValidationPackage = "Codalus.DependencyValidation";

    public const string DependencyValidationVersion = "1.0.0";

    private LayerDiagramHost? _layerDiagramHost;

    private LayerDiagramHost LayerDiagrams => _layerDiagramHost ??= new LayerDiagramHost(this);

    /// <summary>Opens a <c>.layerdiagram</c> file as a layer diagram.</summary>
    public LayerDiagramDocument OpenLayerDiagram(string path, bool preview = false, bool activate = true)
    {
        path = Path.GetFullPath(path);
        if (Layout.FindDocument<LayerDiagramDocument>(LayerDiagramDocument.IdFor(path)) is { } open)
        {
            Layout.OpenDocument(open, preview, focus: !preview, activate);
            return open;
        }

        var document = NewLayerDiagram(path);
        Layout.OpenDocument(document, preview, focus: !preview, activate);
        _ = document.LoadAsync();
        return document;
    }

    /// <summary>Architecture ▸ New Layer Diagram: an empty, untitled diagram.</summary>
    public LayerDiagramDocument NewEmptyLayerDiagram()
    {
        var document = NewLayerDiagram(null);
        Layout.OpenDocument(document, focus: true);
        return document;
    }

    /// <summary>The layer diagram Add to Layer Diagram and Validate act on: the active one, else the last one opened.</summary>
    internal LayerDiagramDocument? CurrentLayerDiagram =>
        Layout.ActiveDocument as LayerDiagramDocument ?? Layout.Documents.OfType<LayerDiagramDocument>().LastOrDefault();

    /// <summary>Architecture ▸ Validate Layer Diagram.</summary>
    public async Task ValidateLayerDiagramAsync()
    {
        if (CurrentLayerDiagram is not { } document)
        {
            ShowMessage(Localizer.Get("msg.layerDiagram.openOneToValidate", "Open a layer diagram to validate the code against it."));
            return;
        }

        Layout.OpenDocument(document, focus: true);
        await document.ValidateAsync().ConfigureAwait(true);
    }

    /// <summary>
    /// Add to Layer Diagram: the project selected in Solution Explorer, or the namespace or type selected in Class View,
    /// linked to the selected layer of the current diagram while that layer has no code yet, else to a new layer named
    /// after it (a new diagram when none is open).
    /// </summary>
    public void AddToLayerDiagram()
    {
        var focused = Workbench.Context.GetValue("focusedView") as string ?? LastFocusedView;
        var reference = focused == SymbolBrowserViewModel.ClassViewId
            ? ClassViewReference(ClassView.SelectedChain())
            : Explorer.Selected?.Node is { Kind: ExplorerNodeKind.Project, ProjectPath: { } project } && IsRoslynProject(project) ? ProjectReference(project) : null;
        if (reference is null)
        {
            ShowMessage(Localizer.Get("msg.layerDiagram.nothingToAdd", "Select a project in Solution Explorer, or a project, namespace or type in Class View, to add it to a layer diagram."));
            return;
        }

        var document = CurrentLayerDiagram ?? NewEmptyLayerDiagram();
        Layout.OpenDocument(document, focus: true);
        document.AddLink(reference(document.Path));
    }

    private static bool IsRoslynProject(string project) =>
        project.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) || project.EndsWith(".vbproj", StringComparison.OrdinalIgnoreCase);

    /// <summary>A link to a project, with its file relative to the diagram (as the classic IDE writes it).</summary>
    private static Func<string?, LayerReference> ProjectReference(string project) => diagram =>
    {
        var name = Path.GetFileNameWithoutExtension(project);
        var file = diagram is null ? project : Path.GetRelativePath(Path.GetDirectoryName(diagram)!, project);
        return LayerReference.Create(name, "CodeSchema_Project", ArtifactId.ForAssembly(name), file);
    };

    /// <summary>
    /// Class View's item as a link: a project's node, a namespace (<c>N:</c>, of an assembly with <c>A:name|N:</c>) or a
    /// type (<c>T:</c>, nested in the types above it); null for a member or an assembly of metadata.
    /// </summary>
    internal static Func<string?, LayerReference>? ClassViewReference(IReadOnlyList<SymbolBrowserNode> chain)
    {
        if (chain.Count == 0)
        {
            return null;
        }

        var node = chain[^1];
        if (node.Id is null)
        {
            return chain.Count == 1 && !node.IsPlaceholder ? ProjectReference(node.Project) : null;
        }

        var (assembly, id) = SplitAssembly(node.Id);
        assembly ??= Path.GetFileNameWithoutExtension(node.Project);
        if (id.StartsWith("N:", StringComparison.Ordinal))
        {
            var ns = id[2..];
            return _ => LayerReference.Create(ns, "CodeSchema_Namespace", ArtifactId.ForNamespace(assembly, ns));
        }

        if (!id.StartsWith("T:", StringComparison.Ordinal))
        {
            return null;
        }

        // The namespace is the nearest namespace item above it; the rest of the name is its types, outermost first.
        var namespaceId = chain.Take(chain.Count - 1).Select(n => n.Id is null ? null : SplitAssembly(n.Id).Id).LastOrDefault(i => i?.StartsWith("N:", StringComparison.Ordinal) == true);
        var space = namespaceId?[2..] ?? string.Empty;
        var full = id[2..];
        var type = space.Length > 0 && full.StartsWith(space + ".", StringComparison.Ordinal) ? full[(space.Length + 1)..] : full;
        var category = node.Icon switch
        {
            "symbol-interface" => "CodeSchema_Interface",
            "symbol-struct" => "CodeSchema_Struct",
            "symbol-enum" => "CodeSchema_Enum",
            "symbol-delegate" => "CodeSchema_Delegate",
            _ => "CodeSchema_Class",
        };
        var display = space.Length > 0 ? space + "." + type : type;
        return _ => LayerReference.Create(display, category, ArtifactId.ForType(assembly, space, type.Replace('.', '+')));

        static (string? Assembly, string Id) SplitAssembly(string id) =>
            id.StartsWith("A:", StringComparison.Ordinal) && id.IndexOf('|', StringComparison.Ordinal) is var bar and > 0
                ? (id[2..bar], id[(bar + 1)..])
                : (null, id);
    }

    /// <summary>
    /// Add Dependency Validation: the analyzer's package and the diagram (an <c>AdditionalFiles</c> item) in each C# and
    /// Visual Basic project whose code the diagram links (every one when a link names no project), so their builds
    /// report what breaks it, as warnings.
    /// </summary>
    internal async Task AddDependencyValidationAsync(LayerDiagramDocument document)
    {
        if (!RequireTrustedSolution(Localizer.Get("msg.layerDiagram.dependencyValidationFeature", "Dependency validation")))
        {
            return;
        }

        if (document.Path is null || document.IsModified)
        {
            try
            {
                await document.SaveAsync().ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }

        var diagram = document.Path!;
        var targets = ValidationTargets(document.Diagram, [.. Solutions.Projects.Values]);
        if (targets.Count == 0)
        {
            ShowMessage(Localizer.Get("msg.layerDiagram.noProjectsToValidate", "None of the solution's C# or Visual Basic projects is linked to the diagram. Link a project, namespace or type to a layer first."));
            return;
        }

        if (!await Dialogs.ConfirmAsync(
                Localizer.Get("msg.layerDiagram.addDependencyValidation", "Add Dependency Validation"),
                Localizer.Format("msg.layerDiagram.addDependencyValidationTo", "Add the {0} package and {1} to {2}? Their builds then report code that breaks the diagram, as warnings.", DependencyValidationPackage, Path.GetFileName(diagram), string.Join(", ", targets.Select(t => t.Name))),
                Localizer.Get("msg.layerDiagram.add", "Add")).ConfigureAwait(true))
        {
            return;
        }

        try
        {
            await Packages.InstallAsync([.. targets.Select(t => new PackageEditTarget(t.Path))], DependencyValidationPackage, DependencyValidationVersion, versionOverride: false, developmentDependency: true, CancellationToken.None).ConfigureAwait(true);
            foreach (var project in targets)
            {
                await ProjectItems.SetAsync(project.Path, diagram, "AdditionalFiles", null, CancellationToken.None).ConfigureAwait(true);
            }

            StatusBar.ShowMessage(Localizer.Format("msg.layerDiagram.validationAdded", "Dependency validation was added to {0}.", string.Join(", ", targets.Select(t => t.Name))), TimeSpan.FromSeconds(6));
        }
        catch (Exception ex) when (ex is JsonRpcRemoteException or InvalidOperationException or JsonRpcConnectionLostException or IOException)
        {
            Workbench.Notifications.Error(Localizer.Format("msg.layerDiagram.validationNotAdded", "Dependency validation couldn't be added: {0}", ex.Message));
        }
    }

    /// <summary>
    /// The C# and Visual Basic projects Add Dependency Validation adds the analyzer to: those whose assembly a layer's link
    /// names, or all of them when a link names none (a namespace or type of any assembly). None when nothing is linked.
    /// </summary>
    internal static List<ProjectInfo> ValidationTargets(LayerDiagram diagram, IReadOnlyList<ProjectInfo> projects)
    {
        var code = projects.Where(p => IsRoslynProject(p.Path)).ToList();
        var links = diagram.AllLayers.SelectMany(l => l.References).Select(r => r.Artifact).OfType<ArtifactId>().Where(a => a.Kind != ArtifactKind.Other).ToList();
        if (links.Count == 0)
        {
            return [];
        }

        var named = links.Where(a => a.Assembly is not null).Select(a => a.Assembly!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return links.Any(a => a.Assembly is null) ? code : [.. code.Where(p => named.Contains(Path.GetFileNameWithoutExtension(p.Path)))];
    }

    private LayerDiagramDocument NewLayerDiagram(string? path)
    {
        var document = new LayerDiagramDocument(path, LayerDiagrams, PickLayerDiagramPathAsync)
        {
            AddValidation = AddDependencyValidationAsync,
        };
        document.CloseRequested += (_, _) => _ = ConfirmCloseAsync(document);
        document.SavedAs += (_, saved) => _ = AddCodeMapToSolutionAsync(saved);
        return document;
    }

    private Task<string?> PickLayerDiagramPathAsync(string suggestedName) =>
        Window?.SaveFileAsync(Localizer.Get("msg.layerDiagram.saveAs", "Save Layer Diagram As"), suggestedName, Localizer.Get("msg.layerDiagram.fileType", "Layer Diagram"), ["*.layerdiagram"], CodeMapFolder)
            ?? Task.FromResult<string?>(null);

    /// <summary>What a layer diagram asks of the C# language host, in the protocol's records.</summary>
    private sealed class LayerDiagramHost(ShellHost shell) : ILayerDiagramHost
    {
        public async Task<LayerValidationAnswer?> ValidateAsync(string diagram, string path, string mode, CancellationToken cancellationToken)
        {
            if (shell.Languages.RunningClient(CSharpLanguageId) is not { } client)
            {
                return null;
            }

            if (await client.LayerValidationAsync(new LayerValidationParams(diagram, path, mode), cancellationToken).ConfigureAwait(true) is not { } result)
            {
                return null;
            }

            return new LayerValidationAnswer(
                [.. result.Violations.Select(v => new LayerViolationItem(v.Rule, v.Message, v.Uri, v.Range?.Start.Line ?? 0, v.Range?.Start.Character ?? 0, v.FromLayers, v.ToLayers))],
                [.. result.Dependencies.Select(d => new LayerDependencyItem(d.From, d.To, d.Count))],
                result.Error);
        }

        public Task<LayoutResult?> LayoutAsync(LayoutRequest request, CancellationToken cancellationToken) => shell.CodeMaps.LayoutAsync(request, cancellationToken);

        public void Open(string uri, int line, int character)
        {
            if (DocumentUris.ToPath(uri) is { } path)
            {
                _ = shell.OpenFileAsync(path, preview: false, new Position(line, character));
            }
        }
    }
}

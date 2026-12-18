using Codalus.GDScript.Host.Semantics;
using Codalus.LanguageServices.Protocol;
using Codalus.Workbench.Localization.Internal;
using SymbolKind = Codalus.GDScript.Host.Semantics.SymbolKind;

namespace Codalus.GDScript.Host.Features;

/// <summary>
/// Quick Info: the declaration of the name under the caret and its documentation — the class reference's for the
/// engine's (with the Godot version it comes from), the doc comment (<c>##</c>) for the script's own. Also annotations
/// (<c>@export</c>) and node paths (<c>$Player</c>: the scene's node and its type).
/// </summary>
internal static class HoverFeature
{
    public static Hover? Hover(ScriptAnalysis script, int offset)
    {
        var text = script.Text;
        if (new Binder(script).At(offset) is { } bound)
        {
            return Of(bound.Symbol, text.RangeOf(bound.Start, bound.End));
        }

        if (script.Tree is null)
        {
            return null;
        }

        // Annotations sit before what they annotate, outside its extent: looked for among all of them.
        var path = Syntax.PathTo(script.Tree, offset);
        var annotation = Syntax.Descendants(script.Tree).Select(d => d.Node).OfType<AnnotationNode>()
            .FirstOrDefault(a => Syntax.HasOffsets(a) && a.StartOffset <= offset && offset <= a.StartOffset + a.Name.Length);
        if (annotation is not null && Resolver.Api.FindAnnotation(annotation.Name) is { } info)
        {
            return Of(new Symbol { Kind = SymbolKind.GlobalFunction, Name = info.Name, Api = info }, text.RangeOf(annotation.StartOffset, annotation.StartOffset + annotation.Name.Length));
        }

        if (path[^1] is GetNodeNode getNode)
        {
            foreach (var (scenePath, scene, owner) in script.Project.NodesWithScript(script))
            {
                if (scene.Resolve(owner, getNode.FullPath) is { } node)
                {
                    var type = TreeTypes.SceneNodeType(script.Project, node, 0)?.DisplayName ?? node.Type ?? "Node";
                    var markdown = $"```gdscript\n{getNode.FullPath.TrimStart('%')}: {type}\n```\n\n"
                                   + Localizer.Format("gdscript.hover.sceneNode", "Node {0} of {1}.", node.Path, script.Project.ToResPath(scenePath));
                    return new Hover(MarkupContent.Markdown(markdown), text.RangeOf(getNode.StartOffset, getNode.EndOffset));
                }
            }
        }

        return null;
    }

    public static Hover Of(Symbol symbol, LanguageServices.Protocol.Range range)
    {
        var markdown = $"```gdscript\n{Describe.Signature(symbol)}\n```";
        var documentation = Describe.Documentation(symbol);
        if (documentation.Length > 0)
        {
            markdown += "\n\n" + documentation;
        }

        return new Hover(MarkupContent.Markdown(markdown), range);
    }
}

using Codalus.GDScript.Api;
using Codalus.GDScript.Host.Project;
using Codalus.GDScript.Host.Semantics;
using Codalus.LanguageServices.Protocol;
using Codalus.Workbench.Localization.Internal;
using LspCompletionItemKind = Codalus.LanguageServices.Protocol.CompletionItemKind;
using SymbolKind = Codalus.GDScript.Host.Semantics.SymbolKind;

namespace Codalus.GDScript.Host.Features;

/// <summary>One completion: the item sent, and the symbol <c>completionItem/resolve</c> describes (null for a keyword, a path…).</summary>
internal sealed record Completion(CompletionItem Item, Symbol? Symbol);

/// <summary>
/// Completion as Godot's editor offers it: the script is parsed with the cursor marked (<see cref="ScriptAnalysis.ForCompletion"/>)
/// and the parser's <see cref="CompletionContext"/> says what is completed: a member after a dot, a type, a base class,
/// an annotation, a method to override, a name in scope (locals, members, the project's and the engine's globals,
/// keywords). In a string: node paths (<c>get_node("</c>, <c>$"</c>), input actions (<c>Input.is_action_pressed("</c>),
/// resource paths (<c>preload("</c>, <c>load("</c>, <c>extends "</c>). After <c>$</c> or <c>%</c>: node paths.
/// </summary>
internal static class CompletionFeature
{
    private const string LocalGroup = "0";
    private const string MemberGroup = "1";
    private const string ProjectGroup = "2";
    private const string EngineGroup = "3";
    private const string KeywordGroup = "4";

    private static readonly string[] s_nodeMethods = ["get_node", "get_node_or_null", "has_node", "find_child"];

    private static readonly string[] s_actionMethods =
    [
        "is_action_pressed", "is_action_just_pressed", "is_action_released", "is_action_just_released", "get_action_strength",
        "get_action_raw_strength", "get_axis", "get_vector", "action_press", "action_release", "is_action",
        "has_action", "action_get_events", "action_erase_events", "action_set_deadzone",
    ];

    private static readonly string[] s_resourceMethods = ["preload", "load", "ResourceLoader.load", "ResourceLoader.exists", "change_scene_to_file"];

    public static (CompletionList List, List<Completion> Items) Complete(GodotProject project, string path, SourceText text, int offset, CancellationToken cancellationToken)
    {
        var source = text.Text;
        offset = Math.Clamp(offset, 0, source.Length);
        var place = Lexical.PlaceAt(source, offset);
        if (place.InComment)
        {
            return (new CompletionList(false, []) { InCommentOrString = true }, []);
        }

        var items = new List<Completion>();
        if (place.InString)
        {
            var before = Lexical.Before(source, place.StringStart - 1);
            var range = text.RangeOf(place.StringStart, offset);
            var script = project.Script(path);
            if (EndsWithCall(before, s_nodeMethods) || before.EndsWith('$') || before.EndsWith('%'))
            {
                NodePaths(project, script, items, before.EndsWith('%'), quoted: false);
            }
            else if (EndsWithCall(before, s_actionMethods))
            {
                InputActions(project, items, quoted: false);
            }
            else if (EndsWithCall(before, s_resourceMethods) || before.EndsWith("extends", StringComparison.Ordinal))
            {
                ResourcePaths(project, path, items, quoted: false, scriptsOnly: before.EndsWith("extends", StringComparison.Ordinal));
            }

            return (new CompletionList(false, [.. items.Select(i => i.Item)]) { ItemDefaults = new CompletionItemDefaults(range), InCommentOrString = items.Count == 0 }, items);
        }

        // `$Path/To` and `%Unique`, before a parse: the path is the word, slashes included.
        var pathStart = offset;
        while (pathStart > 0 && (Lexical.IsIdentifierChar(source[pathStart - 1]) || source[pathStart - 1] is '/' or '.'))
        {
            pathStart--;
        }

        if (pathStart > 0 && source[pathStart - 1] is '$' or '%' && (pathStart < 2 || !Lexical.IsIdentifierChar(source[pathStart - 2])))
        {
            NodePaths(project, project.Script(path), items, source[pathStart - 1] == '%', quoted: false);
            return (new CompletionList(false, [.. items.Select(i => i.Item)]) { ItemDefaults = new CompletionItemDefaults(text.RangeOf(pathStart, offset)) }, items);
        }

        var wordStart = Lexical.WordStart(source, offset);
        var analysis = ScriptAnalysis.ForCompletion(project, path, text, offset);
        cancellationToken.ThrowIfCancellationRequested();
        var context = analysis.CompletionContext;
        var resolver = new Resolver(analysis);
        switch (context.Type)
        {
            case CompletionType.Attribute or CompletionType.AttributeMethod when BaseOf(context.Node) is { } @base:
                Members(resolver, analysis.TypeOf(@base), items, methodsOnly: false);
                break;
            case CompletionType.BuiltInTypeConstantOrStaticMethod:
                if (Resolver.Api.Find(Variant.GetTypeName(context.BuiltinType)) is { } builtin)
                {
                    Members(resolver, new EngineType(builtin, IsMeta: true), items, methodsOnly: false);
                }

                break;
            case CompletionType.SuperMethod when context.CurrentClass is { } current:
                if (resolver.BaseOf(analysis, current) is { } baseType)
                {
                    Members(resolver, baseType, items, methodsOnly: true);
                }

                break;
            case CompletionType.TypeName or CompletionType.TypeNameOrVoid or CompletionType.PropertyDeclarationOrType:
                Types(resolver, analysis, context.CurrentClass, items, inherit: false);
                if (context.Type == CompletionType.TypeNameOrVoid)
                {
                    items.Add(Keyword("void"));
                }

                break;
            case CompletionType.TypeAttribute when context.Node is TypeNode type && context.TypeChainIndex > 0:
                TypeMembers(resolver, analysis, context.CurrentClass, type.TypeChain.Take(context.TypeChainIndex).Select(t => t.Name).ToList(), items);
                break;
            case CompletionType.InheritType:
                Types(resolver, analysis, context.CurrentClass, items, inherit: true);
                break;
            case CompletionType.Annotation:
                foreach (var annotation in Resolver.Api.GDScript.Annotations)
                {
                    items.Add(Item(annotation.Name.TrimStart('@'), LspCompletionItemKind.Keyword, EngineGroup, new Symbol { Kind = SymbolKind.GlobalFunction, Name = annotation.Name, Api = annotation }));
                }

                break;
            case CompletionType.OverrideMethod when context.CurrentClass is { } overriding:
                Overridable(resolver, analysis, overriding, items);
                break;
            case CompletionType.GetNode:
                NodePaths(project, analysis, items, unique: false, quoted: false);
                break;
            case CompletionType.ResourcePath:
                ResourcePaths(project, path, items, quoted: true, scriptsOnly: false);
                break;
            case CompletionType.PropertyDeclaration:
                items.Add(Keyword("get"));
                items.Add(Keyword("set"));
                break;
            default:
                if (context.Type == CompletionType.None && context.Node is LiteralNode)
                {
                    break; // a number being typed
                }

                // Nothing typed after `var a: ` or `-> `: the parser has no token to mark there, the text tells.
                if (context.Type == CompletionType.None && IsTypePosition(Lexical.Before(source, wordStart)))
                {
                    Types(resolver, analysis, analysis.ClassAt(offset), items, inherit: false);
                    if (Lexical.Before(source, wordStart).EndsWith("->", StringComparison.Ordinal))
                    {
                        items.Add(Keyword("void"));
                    }

                    break;
                }

                if (context.Type == CompletionType.CallArguments && context.Call.Call is CallNode call)
                {
                    if (s_nodeMethods.Contains(call.FunctionName))
                    {
                        NodePaths(project, analysis, items, unique: false, quoted: true);
                    }
                    else if (s_actionMethods.Contains(call.FunctionName))
                    {
                        InputActions(project, items, quoted: true);
                    }
                }

                InScope(resolver, analysis, context, offset, items);
                break;
        }

        var list = new CompletionList(false, [.. items.Select(i => i.Item)])
        {
            ItemDefaults = new CompletionItemDefaults(text.RangeOf(wordStart, offset)),
            InCommentOrString = false,
        };
        return (list, items);
    }

    /// <summary>The item with its documentation, for <c>completionItem/resolve</c>.</summary>
    public static CompletionItem Resolve(CompletionItem item, Symbol? symbol) => symbol is null ? item : item with
    {
        Detail = Describe.Signature(symbol),
        Documentation = MarkupContent.Markdown(Describe.Documentation(symbol)),
    };

    private static bool IsTypePosition(string before)
    {
        if (before.EndsWith("->", StringComparison.Ordinal) || before.EndsWith(" as", StringComparison.Ordinal) || before.EndsWith(" is", StringComparison.Ordinal))
        {
            return true;
        }

        if (!before.EndsWith(':'))
        {
            return false;
        }

        var line = before.TrimStart();
        return line.StartsWith("var ", StringComparison.Ordinal) || line.StartsWith("const ", StringComparison.Ordinal)
            || line.StartsWith("static var ", StringComparison.Ordinal) || line.StartsWith('@')
            || ((line.StartsWith("func ", StringComparison.Ordinal) || line.StartsWith("static func ", StringComparison.Ordinal) || line.StartsWith("signal ", StringComparison.Ordinal))
                && line.Count(c => c == '(') > line.Count(c => c == ')'));
    }

    private static bool EndsWithCall(string before, string[] methods)
    {
        if (!before.EndsWith('('))
        {
            return false;
        }

        var callee = before[..^1].TrimEnd();
        return methods.Any(m => callee.EndsWith(m, StringComparison.Ordinal) && (callee.Length == m.Length || !Lexical.IsIdentifierChar(callee[^(m.Length + 1)])));
    }

    // The parser marks the attribute (IsAttribute) only once it has read the name after the dot.
    private static ExpressionNode? BaseOf(Node? node) => (node as SubscriptNode)?.Base;

    private static void Members(Resolver resolver, GDType? type, List<Completion> items, bool methodsOnly)
    {
        if (type is null)
        {
            return;
        }

        foreach (var member in resolver.Members(type))
        {
            if (methodsOnly && member.Kind is not (SymbolKind.Function or SymbolKind.EngineMethod))
            {
                continue;
            }

            items.Add(Item(member, MemberGroup));
        }

        if (type is ScriptType { IsMeta: true } or EngineType { IsMeta: true, Class.Kind: ClassKind.Object })
        {
            items.Add(Item("new", LspCompletionItemKind.Constructor, MemberGroup, null));
        }
    }

    private static void InScope(Resolver resolver, ScriptAnalysis analysis, CompletionContext context, int offset, List<Completion> items)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var suite = context.CurrentSuite;
        var @class = context.CurrentClass;
        if (suite is null && @class is null && analysis.Tree is { } tree)
        {
            var path = Syntax.PathTo(tree, offset);
            suite = path.OfType<SuiteNode>().LastOrDefault();
            @class = path.OfType<ClassNode>().LastOrDefault() ?? tree;
        }

        foreach (var local in resolver.LocalsInScope(offset, suite).Where(l => seen.Add(l.Name)))
        {
            items.Add(Item(local, LocalGroup));
        }

        for (var c = @class ?? analysis.Tree; c is not null; c = c.Outer)
        {
            foreach (var member in resolver.Members(new ScriptType(analysis, c)).Where(m => seen.Add(m.Name)))
            {
                items.Add(Item(member, MemberGroup));
            }
        }

        foreach (var global in resolver.Globals().Where(g => seen.Add(g.Name)))
        {
            items.Add(Item(global, global.IsEngine ? EngineGroup : ProjectGroup));
        }

        foreach (var keyword in Lexical.Keywords.Where(seen.Add))
        {
            items.Add(Keyword(keyword));
        }
    }

    private static void Types(Resolver resolver, ScriptAnalysis analysis, ClassNode? context, List<Completion> items, bool inherit)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var c = context ?? analysis.Tree; c is not null; c = c.Outer)
        {
            foreach (var member in Resolver.OwnMembers(analysis, c).Where(m => m.Kind is SymbolKind.InnerClass || (!inherit && m.Kind == SymbolKind.Enum)))
            {
                if (seen.Add(member.Name))
                {
                    items.Add(Item(member, MemberGroup));
                }
            }
        }

        foreach (var global in resolver.Globals())
        {
            var fits = global.Kind switch
            {
                SymbolKind.ScriptClass or SymbolKind.EngineClass or SymbolKind.Singleton => true,
                SymbolKind.BuiltInType or SymbolKind.GlobalEnum => !inherit,
                _ => false,
            };
            if (fits && seen.Add(global.Name))
            {
                items.Add(Item(global, global.IsEngine ? EngineGroup : ProjectGroup));
            }
        }
    }

    private static void TypeMembers(Resolver resolver, ScriptAnalysis analysis, ClassNode? context, List<string> chain, List<Completion> items)
    {
        var type = resolver.TypeName(analysis, chain[0], context);
        foreach (var name in chain.Skip(1))
        {
            type = type is null ? null : Binder.SymbolOf(type, name) is { } symbol ? new TreeTypes(analysis).TypeOfSymbol(symbol) : null;
        }

        switch (type)
        {
            case ScriptType script:
                foreach (var member in Resolver.OwnMembers(script.Script, script.Class).Where(m => m.Kind is SymbolKind.InnerClass or SymbolKind.Enum))
                {
                    items.Add(Item(member, MemberGroup));
                }

                break;
            case EngineType engine:
                foreach (var @enum in engine.Class.SelfAndBases().SelectMany(c => c.Enums))
                {
                    items.Add(Item(new Symbol { Kind = SymbolKind.EngineEnum, Name = @enum.Name, Api = @enum }, EngineGroup));
                }

                break;
        }
    }

    private static void Overridable(Resolver resolver, ScriptAnalysis analysis, ClassNode @class, List<Completion> items)
    {
        if (resolver.BaseOf(analysis, @class) is not { } baseType)
        {
            return;
        }

        foreach (var member in resolver.Members(baseType))
        {
            var fits = member switch
            {
                { Kind: SymbolKind.Function } => true,
                { Kind: SymbolKind.EngineMethod, Api: ApiMethod method } => method.IsVirtual,
                _ => false,
            };
            if (fits)
            {
                items.Add(Item(member, MemberGroup));
            }
        }
    }

    private static void NodePaths(GodotProject project, ScriptAnalysis? script, List<Completion> items, bool unique, bool quoted)
    {
        if (script is null)
        {
            return;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (scenePath, scene, owner) in project.NodesWithScript(script))
        {
            foreach (var node in scene.Nodes)
            {
                var label = unique ? node.IsUnique ? node.Name : null : SceneFile.RelativePath(owner, node);
                if (label is null || !seen.Add(label))
                {
                    continue;
                }

                var insert = quoted ? $"\"{(unique ? "%" : string.Empty)}{label}\"" : label;
                var item = new CompletionItem(label)
                {
                    Kind = LspCompletionItemKind.Reference,
                    Detail = node.Type ?? (node.Instance is { } instance ? instance : null),
                    Documentation = MarkupContent.Markdown(Localizer.Format("gdscript.completion.node", "Node of {0}.", project.ToResPath(scenePath))),
                    InsertText = insert,
                    FilterText = quoted ? insert : null,
                    SortText = "0" + label,
                };
                items.Add(new Completion(item, null));
            }
        }
    }

    private static void InputActions(GodotProject project, List<Completion> items, bool quoted)
    {
        foreach (var action in project.Settings.InputActions)
        {
            var insert = quoted ? $"\"{action.Name}\"" : action.Name;
            items.Add(new Completion(
                new CompletionItem(action.Name)
                {
                    Kind = LspCompletionItemKind.Value,
                    Detail = Localizer.Get("gdscript.completion.inputAction", "Input action"),
                    InsertText = insert,
                    FilterText = quoted ? insert : null,
                    SortText = (action.Line is null ? "1" : "0") + action.Name,
                },
                null));
        }
    }

    private static void ResourcePaths(GodotProject project, string path, List<Completion> items, bool quoted, bool scriptsOnly)
    {
        if (project.IsLoose)
        {
            return;
        }

        var index = project.Index;
        IEnumerable<string> files = scriptsOnly ? index.Scripts : index.Scripts.Concat(index.Scenes).Concat(index.Resources);
        foreach (var file in files.Where(f => !Paths.Same(f, path) && !IsProjectFile(f)))
        {
            var res = project.ToResPath(file);
            var insert = quoted ? $"\"{res}\"" : res;
            items.Add(new Completion(
                new CompletionItem(res)
                {
                    Kind = LspCompletionItemKind.File,
                    Detail = Localizer.Get("gdscript.completion.resource", "Resource"),
                    InsertText = insert,
                    FilterText = quoted ? insert : null,
                    SortText = res,
                },
                null));
        }
    }

    // Godot's own files aren't loaded: the project's settings, the .uid and .import beside resources.
    private static bool IsProjectFile(string path) =>
        Path.GetFileName(path).Equals("project.godot", StringComparison.OrdinalIgnoreCase)
        || Path.GetExtension(path).ToLowerInvariant() is ".uid" or ".import";

    private static Completion Keyword(string keyword) =>
        new(new CompletionItem(keyword) { Kind = LspCompletionItemKind.Keyword, SortText = KeywordGroup + keyword }, null);

    private static Completion Item(Symbol symbol, string group) => Item(symbol.Name, KindOf(symbol.Kind), group, symbol);

    private static Completion Item(string label, int kind, string group, Symbol? symbol) =>
        new(new CompletionItem(label) { Kind = kind, SortText = group + label }, symbol);

    public static int KindOf(SymbolKind kind) => kind switch
    {
        SymbolKind.LocalVariable or SymbolKind.Parameter or SymbolKind.Iterator or SymbolKind.PatternBind => LspCompletionItemKind.Variable,
        SymbolKind.LocalConstant or SymbolKind.Constant or SymbolKind.GlobalConstant or SymbolKind.EngineConstant => LspCompletionItemKind.Constant,
        SymbolKind.EnumValue => LspCompletionItemKind.EnumMember,
        SymbolKind.Variable => LspCompletionItemKind.Field,
        SymbolKind.EngineProperty => LspCompletionItemKind.Property,
        SymbolKind.Function or SymbolKind.EngineMethod => LspCompletionItemKind.Method,
        SymbolKind.GlobalFunction => LspCompletionItemKind.Function,
        SymbolKind.Signal or SymbolKind.EngineSignal => LspCompletionItemKind.Event,
        SymbolKind.Enum or SymbolKind.EngineEnum or SymbolKind.GlobalEnum => LspCompletionItemKind.Enum,
        SymbolKind.BuiltInType => LspCompletionItemKind.Struct,
        SymbolKind.Autoload => LspCompletionItemKind.Module,
        _ => LspCompletionItemKind.Class,
    };
}

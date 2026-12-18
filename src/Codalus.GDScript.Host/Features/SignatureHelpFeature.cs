using Codalus.GDScript.Api;
using Codalus.GDScript.Host.Project;
using Codalus.GDScript.Host.Semantics;
using Codalus.LanguageServices.Protocol;
using SymbolKind = Codalus.GDScript.Host.Semantics.SymbolKind;

namespace Codalus.GDScript.Host.Features;

/// <summary>
/// Signature help for the call the caret is in, found as Godot's editor finds it (the parser's completion call and
/// argument): engine methods, global functions, built-in types' constructors, annotations, the script's own functions
/// (<c>.new()</c> shows <c>_init</c>).
/// </summary>
internal static class SignatureHelpFeature
{
    public static SignatureHelp? Help(GodotProject project, string path, SourceText text, int offset)
    {
        if (Lexical.PlaceAt(text.Text, offset).InComment)
        {
            return null;
        }

        var analysis = ScriptAnalysis.ForCompletion(project, path, text, offset);
        var call = analysis.CompletionContext.Call;
        var argument = ArgumentAt(text.Text, offset) ?? Math.Max(0, call.Argument);
        var signatures = call.Call switch
        {
            CallNode node => Signatures(analysis, node),
            AnnotationNode annotation when Resolver.Api.FindAnnotation(annotation.Name) is { } info => [Engine(info.Name, info.Parameters, info.IsVararg, null, info.Description)],
            PreloadNode => Resolver.Api.FindGlobalFunction("preload") is { } preload ? [Engine(preload)] : [],
            _ => [],
        };
        if (signatures.Count == 0)
        {
            return null;
        }

        // The first overload (constructors have several) that takes the argument the caret is on.
        var active = signatures.FindIndex(s => s.Parameters.Length > argument);
        return new SignatureHelp([.. signatures], Math.Max(0, active), argument);
    }

    private static List<SignatureInformation> Signatures(ScriptAnalysis analysis, CallNode call)
    {
        var resolver = new Resolver(analysis);
        var binder = new Binder(analysis);
        Symbol? symbol = null;
        switch (call.Callee)
        {
            case null when call.IsSuper:
                // super(...): the base class's constructor.
                if (analysis.ClassAt(call.StartOffset) is { } @class && resolver.BaseOf(analysis, @class) is { } baseType)
                {
                    symbol = resolver.Member(baseType, "_init");
                }

                break;
            case IdentifierNode identifier:
                symbol = binder.Bind(identifier)?.Symbol;
                break;
            case SubscriptNode { IsAttribute: true, Attribute: { } attribute } subscript:
                if (attribute.Name == "new" && subscript.Base is { } @base && analysis.TypeOf(@base) is { IsMeta: true } meta)
                {
                    symbol = meta is ScriptType script ? resolver.MemberInHierarchy(new ScriptType(script.Script, script.Class), "_init") : null;
                    if (symbol is null)
                    {
                        return [new SignatureInformation($"{meta.DisplayName}.new()", null, [])];
                    }
                }
                else
                {
                    symbol = binder.Bind(attribute)?.Symbol;
                }

                break;
        }

        return symbol switch
        {
            { Api: ApiMethod method } => [Engine(method)],
            { Api: ClassInfo { IsBuiltIn: true } builtin } => [.. builtin.Constructors.Select(c => Engine(builtin.Name, c.Parameters, false, null, c.Description))],
            { Api: ApiSignal signal } => [Engine(signal.Name, signal.Parameters, false, null, signal.Description)],
            { Node: FunctionNode function, Script: { } script } => [Script(script, function, symbol)],
            { Node: SignalNode signal, Script: { } script } => [Script(script, signal, symbol)],
            _ => [],
        };
    }

    /// <summary>
    /// Which argument the caret is in: the commas before it, at the depth of the parenthesis it's in (the parser marks
    /// an argument only once it has begun). Null when no parenthesis is open before it on the lines above.
    /// </summary>
    internal static int? ArgumentAt(string text, int offset)
    {
        var depth = 0;
        var open = -1;
        for (var i = Math.Min(offset, text.Length) - 1; i >= 0 && open < 0; i--)
        {
            switch (text[i])
            {
                case ')' or ']' or '}':
                    depth++;
                    break;
                case '(' or '[' or '{' when depth > 0:
                    depth--;
                    break;
                case '(':
                    open = i;
                    break;
                case '[' or '{':
                    return null;
            }
        }

        if (open < 0)
        {
            return null;
        }

        var argument = 0;
        var nested = 0;
        for (var i = open + 1; i < offset; i++)
        {
            var c = text[i];
            if (c is '"' or '\'')
            {
                i++;
                while (i < offset && text[i] != c)
                {
                    i += text[i] == '\\' ? 2 : 1;
                }

                continue;
            }

            if (c is '(' or '[' or '{')
            {
                nested++;
            }
            else if (c is ')' or ']' or '}')
            {
                nested--;
            }
            else if (c == ',' && nested == 0)
            {
                argument++;
            }
        }

        return argument;
    }

    private static SignatureInformation Engine(ApiMethod method) =>
        Engine(method.Name, method.Parameters, method.IsVararg, method.ReturnType.IsVoid ? "void" : method.ReturnType.DisplayName, method.Description);

    private static SignatureInformation Engine(string name, IReadOnlyList<ApiParameter> parameters, bool vararg, string? returnType, string? description)
    {
        var labels = parameters.Select(p => p.ToString()).ToList();
        if (vararg)
        {
            labels.Add("...");
        }

        var label = $"{name}({string.Join(", ", labels)})" + (returnType is null ? string.Empty : " -> " + returnType);
        return new SignatureInformation(
            label,
            description is { Length: > 0 } ? MarkupContent.Markdown(description) : null,
            [.. labels.Select(l => new ParameterInformation(l, null))]);
    }

    private static SignatureInformation Script(ScriptAnalysis script, Node declaration, Symbol symbol)
    {
        var parameters = declaration switch
        {
            FunctionNode f => f.Parameters,
            SignalNode s => s.Parameters,
            _ => [],
        };
        var labels = parameters.Where(Syntax.HasOffsets).Select(p => script.Text.Text[p.StartOffset..p.EndOffset].ReplaceLineEndings(" ")).ToList();
        if (declaration is FunctionNode { RestParameter: { } rest } && Syntax.HasOffsets(rest))
        {
            labels.Add("..." + script.Text.Text[rest.StartOffset..rest.EndOffset]);
        }

        var returnType = declaration is FunctionNode { ReturnType: { } type } && Syntax.HasOffsets(type) ? " -> " + Describe.TypeText(script, type) : string.Empty;
        var documentation = Describe.Documentation(symbol);
        return new SignatureInformation(
            $"{symbol.Name}({string.Join(", ", labels)}){returnType}",
            documentation.Length > 0 ? MarkupContent.Markdown(documentation) : null,
            [.. labels.Select(l => new ParameterInformation(l, null))]);
    }
}

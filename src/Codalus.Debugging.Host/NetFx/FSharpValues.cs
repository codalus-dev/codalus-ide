using System.Reflection.Metadata;
using System.Text;

namespace Codalus.Debugging.Host.NetFx;

/// <summary>
/// F#'s own values as F# writes them (M97): a list as <c>[1; 2]</c>, an option as <c>Some 1</c>, a record as
/// <c>{ Name = "Tea"; Price = 4 }</c>, a union's case as <c>Circle 2</c>, a tuple as <c>("tea", 3)</c>. Read from the
/// values' fields, so nothing of the program runs, and cut after a few elements and levels.
/// </summary>
internal sealed class FSharpValues(ClrTypeSystem types)
{
    private const int MaxElements = 10;
    private const int MaxDepth = 4;
    private const int MaxText = 200;
    private const string Cut = "…";

    private const string List = "Microsoft.FSharp.Collections.FSharpList`1";
    private const string Option = "Microsoft.FSharp.Core.FSharpOption`1";
    private const string ValueOption = "Microsoft.FSharp.Core.FSharpValueOption`1";
    private const string Tuple = "System.Tuple`";

    private enum Shape
    {
        Other,
        Record,
        Union,
    }

    private readonly Dictionary<(ClrModuleInfo Module, int Token), Shape> _shapes = [];

    /// <summary>Whether a null of a type is a value F# has a name for: an option's <c>None</c>.</summary>
    public string? Null(IClrValue value) => types.FullName(value.Type) == Option ? "None" : null;

    /// <summary>The value as F# writes it; null for one that isn't F#'s.</summary>
    public string? Format(IClrValue value)
    {
        if (!IsOwn(value))
        {
            return null;
        }

        var text = Write(value, 0);
        return text.Length > MaxText ? text[..MaxText] + Cut : text;
    }

    private bool IsOwn(IClrValue value)
    {
        var name = types.FullName(value.Type);
        return name is List or Option or ValueOption || name.StartsWith(Tuple, StringComparison.Ordinal) || Case(value) is not null || ShapeOf(value.Type) == Shape.Record;
    }

    private string Write(IClrValue? value, int depth)
    {
        if (value is not { Kind: ClrValueKind.Object } || !IsOwn(value))
        {
            return types.Format(value);
        }

        if (depth == MaxDepth)
        {
            return Cut;
        }

        var name = types.FullName(value.Type);
        switch (name)
        {
            case List:
                return WriteList(value, depth);
            case Option:
                return "Some " + Argument(types.Field(value, "value"), depth);
            case ValueOption:
                return types.Field(value, "_tag") is { Primitive: 1 } ? "ValueSome " + Argument(types.Field(value, "item"), depth) : "ValueNone";
        }

        if (name.StartsWith(Tuple, StringComparison.Ordinal))
        {
            return "(" + string.Join(", ", Fields(value).Select(f => Write(f.Value, depth + 1))) + ")";
        }

        if (Case(value) is { } unionCase)
        {
            var fields = Fields(value).Where(f => f.Name != "_tag").ToList();
            if (value.IsValueType)
            {
                // A struct has the fields of every case: this one's are what its maker takes.
                var maker = types.Definition(value.Type) is { } d && types.Info(d.Module) is { } info ? info.Methods(d.Token).FirstOrDefault(m => m.IsStatic && m.Name == "New" + unionCase) : null;
                fields = [.. fields.Where(f => maker?.ParameterNames.Any(p => p.TrimStart('_') == f.Name.TrimStart('_')) == true)];
            }

            return fields.Count switch
            {
                0 => unionCase,
                1 => unionCase + " " + Argument(fields[0].Value, depth),
                _ => unionCase + " (" + string.Join(", ", fields.Select(f => Write(f.Value, depth + 1))) + ")",
            };
        }

        return "{ " + string.Join("; ", Fields(value).Select(f => f.Name.TrimEnd('@') + " = " + Write(f.Value, depth + 1))) + " }";
    }

    /// <summary>A case's one value: in parentheses when it is a case with a value itself, <c>Some (Circle 1)</c>, or a negative number.</summary>
    private string Argument(IClrValue? value, int depth)
    {
        var text = Write(value, depth + 1);
        return text.StartsWith('-') || (text.Contains(' ', StringComparison.Ordinal) && char.IsLetter(text[0])) ? "(" + text + ")" : text;
    }

    private string WriteList(IClrValue list, int depth)
    {
        var result = new StringBuilder("[");
        var count = 0;
        var length = 0;
        for (var node = list; types.Field(node, "tail") is { Kind: ClrValueKind.Object } tail; node = tail)
        {
            if (count == MaxElements || length > MaxText)
            {
                result.Append("; " + Cut);
                break;
            }

            var element = Write(types.Field(node, "head"), depth + 1);
            result.Append(count++ == 0 ? string.Empty : "; ").Append(element);
            length += element.Length;
        }

        return result.Append(']').ToString();
    }

    /// <summary>The instance fields of a value, its type's own and the ones it inherits (a case's base has none), as declared.</summary>
    private IEnumerable<(string Name, IClrValue? Value)> Fields(IClrValue value)
    {
        foreach (var (module, token, info) in types.Chain(value.Type))
        {
            foreach (var field in info.Fields(token).Where(f => !f.IsStatic))
            {
                yield return (field.Name, value.Field(module, token, field.Token));
            }
        }
    }

    /// <summary>
    /// The case of a union a value is, or null. A case is a class nested in the union's (<c>Shape+Circle</c>, one without
    /// values <c>Shape+_Empty</c>); in a struct, or a union of many plain cases, a number whose names are the constants of
    /// the nested <c>Tags</c>; and in a union with one case the union itself, whose maker has its name (<c>NewId</c>).
    /// </summary>
    private string? Case(IClrValue value)
    {
        if (types.Definition(value.Type) is not { } definition || types.Info(definition.Module) is not { } info)
        {
            return null;
        }

        var name = info.TypeFullName(definition.Token);
        if (name.LastIndexOf('+') is var plus and > 0 && info.FindType(name[..plus]) is var outer and not 0 && ShapeOf(info, outer) == Shape.Union
            && info.BaseType(definition.Token)?.FullName == name[..plus])
        {
            var nested = name[(plus + 1)..];
            return (nested.IndexOf('`', StringComparison.Ordinal) is var tick and > 0 ? nested[..tick] : nested).TrimStart('_');
        }

        if (ShapeOf(info, definition.Token) != Shape.Union)
        {
            return null;
        }

        var arity = name.IndexOf('`', StringComparison.Ordinal);
        if (types.Field(value, "_tag") is { Primitive: int tag } && (info.FindType(name + "+Tags") is var tags and not 0 || (arity > 0 && (tags = info.FindType(name[..arity] + "+Tags")) != 0)))
        {
            return info.Fields(tags).FirstOrDefault(f => f.IsLiteral && f.Constant is int constant && constant == tag)?.Name;
        }

        return info.Methods(definition.Token).FirstOrDefault(m => m.IsStatic && m.Name.StartsWith("New", StringComparison.Ordinal) && m.Name.Length > 3)?.Name[3..];
    }

    private Shape ShapeOf(ClrType type) => types.Definition(type) is { } definition && types.Info(definition.Module) is { } info ? ShapeOf(info, definition.Token) : Shape.Other;

    private Shape ShapeOf(ClrModuleInfo info, int token)
    {
        if (!_shapes.TryGetValue((info, token), out var shape))
        {
            try
            {
                shape = FSharpTypeNames.Mapping(info, token) switch { 1 => Shape.Union, 2 => Shape.Record, _ => Shape.Other };
            }
            catch (BadImageFormatException)
            {
                shape = Shape.Other;
            }

            _shapes[(info, token)] = shape;
        }

        return shape;
    }
}

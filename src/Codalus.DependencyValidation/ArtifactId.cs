using System;
using System.Collections.Generic;
using System.Text;

namespace Codalus.DependencyValidation;

/// <summary>What a layer's link points at.</summary>
public enum ArtifactKind
{
    /// <summary>A link validation doesn't understand (a file, a web page, a member): kept as it was written.</summary>
    Other,

    /// <summary>An assembly, or the project that builds it.</summary>
    Assembly,

    Namespace,

    Type,
}

/// <summary>
/// A link's code element, read from the classic IDE's DGML ids: <c>(Assembly=App.Core)</c>,
/// <c>(Assembly="$(SolutionDir)/App.Core/App.Core.csproj")</c>, <c>(Assembly=App.Core Namespace=App.Core.Orders)</c>,
/// <c>(Assembly=App.Core Namespace=App.Core.Orders Type=Order)</c>, a nested type as
/// <c>Type=(Name=Line ParentType=Order)</c>. Keys may be separated by spaces or commas; a value may be quoted.
/// </summary>
public sealed class ArtifactId
{
    private ArtifactId(ArtifactKind kind, string? assembly, string? ns, string? type)
    {
        Kind = kind;
        Assembly = assembly;
        Namespace = ns;
        Type = type;
    }

    private static readonly string[] s_extensions = [".csproj", ".vbproj", ".fsproj", ".dll", ".exe"];

    public ArtifactKind Kind { get; }

    /// <summary>The assembly's name (a project's or an assembly file's name without its extension), or null.</summary>
    public string? Assembly { get; }

    /// <summary>The namespace's full name; empty for the global namespace.</summary>
    public string? Namespace { get; }

    /// <summary>The type's name within its namespace, nested types after a <c>+</c>: <c>Order+Line</c>.</summary>
    public string? Type { get; }

    /// <summary>The type's full name, as <c>ITypeSymbol.ToDisplayString</c> writes it with <c>+</c> for nesting.</summary>
    public string? FullTypeName => Type is null ? null : string.IsNullOrEmpty(Namespace) ? Type : Namespace + "." + Type;

    public static ArtifactId ForAssembly(string assembly) => new(ArtifactKind.Assembly, assembly, null, null);

    public static ArtifactId ForNamespace(string? assembly, string ns) => new(ArtifactKind.Namespace, assembly, ns, null);

    public static ArtifactId ForType(string? assembly, string ns, string type) => new(ArtifactKind.Type, assembly, ns, type);

    /// <summary>Reads a DGML id; null when it names nothing validation understands (a file, a member, a web page).</summary>
    public static ArtifactId? Parse(string? id)
    {
        if (id is null || ReadGroup(id, 0, out _) is not { } pairs)
        {
            return null;
        }

        if (pairs.ContainsKey("Member"))
        {
            return null;
        }

        var assembly = pairs.TryGetValue("Assembly", out var a) ? AssemblyName(a) : null;
        pairs.TryGetValue("Namespace", out var ns);
        if (pairs.TryGetValue("Type", out var type))
        {
            return new ArtifactId(ArtifactKind.Type, assembly, ns ?? string.Empty, TypeName(type));
        }

        if (ns is not null)
        {
            return new ArtifactId(ArtifactKind.Namespace, assembly, ns, null);
        }

        return assembly is { Length: > 0 } && pairs.Count == 1 ? new ArtifactId(ArtifactKind.Assembly, assembly, null, null) : null;
    }

    /// <summary>The DGML id the classic IDE writes for this element (an assembly by its name).</summary>
    public string ToDgmlId()
    {
        var text = new StringBuilder("(");
        if (Assembly is not null)
        {
            text.Append("Assembly=").Append(Quote(Assembly));
        }

        if (Namespace is not null)
        {
            text.Append(text.Length > 1 ? " " : string.Empty).Append("Namespace=").Append(Quote(Namespace));
        }

        if (Type is not null)
        {
            text.Append(" Type=").Append(TypeId(Type));
        }

        return text.Append(')').ToString();

        static string TypeId(string type)
        {
            var plus = type.LastIndexOf('+');
            return plus < 0 ? Quote(type) : "(Name=" + Quote(type.Substring(plus + 1)) + " ParentType=" + TypeId(type.Substring(0, plus)) + ")";
        }
    }

    public override string ToString() => ToDgmlId();

    private static string Quote(string value)
    {
        foreach (var c in value)
        {
            if (char.IsWhiteSpace(c) || c is '(' or ')' or '=' or ',' or '"')
            {
                return "\"" + value.Replace("\"", "\\\"") + "\"";
            }
        }

        return value;
    }

    // An assembly is named by its name, a project file or an assembly file (a path or a URI, with $(…) tokens).
    private static string AssemblyName(string value)
    {
        var name = value.Replace('\\', '/');
        var slash = name.LastIndexOf('/');
        if (slash >= 0)
        {
            name = name.Substring(slash + 1);
        }

        foreach (var extension in s_extensions)
        {
            if (name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            {
                return name.Substring(0, name.Length - extension.Length);
            }
        }

        return name;
    }

    // Type=Order, or Type=(Name=Line ParentType=Order), or a generic's Type=(Name=Box GenericParameterCount=1).
    private static string TypeName(string value)
    {
        if (!value.StartsWith("(", StringComparison.Ordinal) || ReadGroup(value, 0, out _) is not { } pairs)
        {
            return value;
        }

        var name = pairs.TryGetValue("Name", out var n) ? n : string.Empty;
        if (pairs.TryGetValue("GenericParameterCount", out var arity) && arity != "0")
        {
            name += "`" + arity;
        }

        return pairs.TryGetValue("ParentType", out var parent) ? TypeName(parent) + "+" + name : name;
    }

    // "(Key=Value Key=(…) Key="quoted")": the pairs of one group; a nested group's value is its text, parentheses included.
    private static Dictionary<string, string>? ReadGroup(string text, int start, out int end)
    {
        end = start;
        var i = start;
        while (i < text.Length && char.IsWhiteSpace(text[i]))
        {
            i++;
        }

        if (i >= text.Length || text[i] != '(')
        {
            return null;
        }

        i++;
        var pairs = new Dictionary<string, string>(StringComparer.Ordinal);
        while (true)
        {
            while (i < text.Length && (char.IsWhiteSpace(text[i]) || text[i] == ','))
            {
                i++;
            }

            if (i >= text.Length)
            {
                return null;
            }

            if (text[i] == ')')
            {
                end = i + 1;
                return pairs;
            }

            var keyStart = i;
            while (i < text.Length && text[i] != '=' && text[i] != ')' && !char.IsWhiteSpace(text[i]))
            {
                i++;
            }

            var key = text.Substring(keyStart, i - keyStart);
            if (i >= text.Length || text[i] != '=')
            {
                // A bare alias such as @1 (an index into the graph's IdentifierAliases): not resolvable here.
                pairs[key] = string.Empty;
                continue;
            }

            i++;
            string value;
            if (i < text.Length && text[i] == '"')
            {
                var builder = new StringBuilder();
                i++;
                while (i < text.Length && text[i] != '"')
                {
                    if (text[i] == '\\' && i + 1 < text.Length)
                    {
                        i++;
                    }

                    builder.Append(text[i]);
                    i++;
                }

                i++;
                value = builder.ToString();
            }
            else if (i < text.Length && text[i] == '(')
            {
                if (ReadGroup(text, i, out var groupEnd) is null)
                {
                    return null;
                }

                value = text.Substring(i, groupEnd - i);
                i = groupEnd;
            }
            else
            {
                var valueStart = i;
                while (i < text.Length && text[i] != ')' && text[i] != ',' && !char.IsWhiteSpace(text[i]))
                {
                    i++;
                }

                value = text.Substring(valueStart, i - valueStart);
            }

            pairs[key] = value;
        }
    }
}

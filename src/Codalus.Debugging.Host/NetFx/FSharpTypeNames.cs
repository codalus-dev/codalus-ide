using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;

namespace Codalus.Debugging.Host.NetFx;

/// <summary>
/// Writes a metadata type as F# source names it (M97), for the parameters of a compiled expression:
/// <c>FSharpList`1&lt;Shape></c> is <c>Microsoft.FSharp.Collections.list&lt;FsLibrary.Shapes.Shape></c>, a function type
/// <c>(int -> bool)</c>, a module whose class has a suffix its own name. Null for what F# source can't write (a type the
/// compiler made, a pointer to one).
/// </summary>
internal sealed class FSharpTypeNames(ClrTypeSystem types, ClrModuleInfo info, IReadOnlyList<string> typeParameters, IReadOnlyList<string> methodParameters) : ISignatureTypeProvider<string?, object?>
{
    private const string Function = "->";

    /// <summary>FSharp.Core's types whose metadata names aren't their F# ones.</summary>
    private static readonly Dictionary<string, string> s_core = new(StringComparer.Ordinal)
    {
        ["Microsoft.FSharp.Collections.FSharpList`1"] = "Microsoft.FSharp.Collections.list",
        ["Microsoft.FSharp.Collections.FSharpMap`2"] = "Microsoft.FSharp.Collections.Map",
        ["Microsoft.FSharp.Collections.FSharpSet`1"] = "Microsoft.FSharp.Collections.Set",
        ["Microsoft.FSharp.Core.FSharpOption`1"] = "Microsoft.FSharp.Core.option",
        ["Microsoft.FSharp.Core.FSharpValueOption`1"] = "Microsoft.FSharp.Core.voption",
        ["Microsoft.FSharp.Core.FSharpResult`2"] = "Microsoft.FSharp.Core.Result",
        ["Microsoft.FSharp.Core.FSharpRef`1"] = "Microsoft.FSharp.Core.Ref",
        ["Microsoft.FSharp.Core.FSharpFunc`2"] = Function,
        ["Microsoft.FSharp.Core.Unit"] = "Microsoft.FSharp.Core.unit",
        ["Microsoft.FSharp.Control.FSharpAsync`1"] = "Microsoft.FSharp.Control.Async",
        ["Microsoft.FSharp.Control.FSharpMailboxProcessor`1"] = "Microsoft.FSharp.Control.MailboxProcessor",
        ["Microsoft.FSharp.Control.FSharpEvent`1"] = "Microsoft.FSharp.Control.Event",
        ["Microsoft.FSharp.Control.FSharpHandler`1"] = "Microsoft.FSharp.Control.Handler",
        ["Microsoft.FSharp.Core.FSharpChoice`2"] = "Microsoft.FSharp.Core.Choice",
        ["Microsoft.FSharp.Core.FSharpChoice`3"] = "Microsoft.FSharp.Core.Choice",
        ["Microsoft.FSharp.Core.FSharpChoice`4"] = "Microsoft.FSharp.Core.Choice",
        ["Microsoft.FSharp.Quotations.FSharpExpr"] = "Microsoft.FSharp.Quotations.Expr",
        ["Microsoft.FSharp.Quotations.FSharpExpr`1"] = "Microsoft.FSharp.Quotations.Expr",
        ["Microsoft.FSharp.Quotations.FSharpVar"] = "Microsoft.FSharp.Quotations.Var",
    };

    /// <summary>A name as F# source writes it: between double backticks when it isn't an identifier, or is a keyword.</summary>
    public static string Quote(string name) =>
        name.Length > 0 && (char.IsLetter(name[0]) || name[0] == '_') && name.All(c => char.IsLetterOrDigit(c) || c is '_' or '\'') && !s_keywords.Contains(name) ? name : "``" + name + "``";

    private static readonly HashSet<string> s_keywords = new(StringComparer.Ordinal)
    {
        "abstract", "and", "as", "assert", "base", "begin", "class", "default", "delegate", "do", "done", "downcast", "downto", "elif", "else", "end", "exception", "extern",
        "false", "finally", "fixed", "for", "fun", "function", "global", "if", "in", "inherit", "inline", "interface", "internal", "lazy", "let", "match", "member", "module",
        "mutable", "namespace", "new", "null", "of", "open", "or", "override", "private", "public", "rec", "return", "sig", "static", "struct", "then", "to", "true", "try",
        "type", "upcast", "use", "val", "void", "when", "while", "with", "yield", "const", "mod", "land", "lor", "lxor", "lsl", "lsr", "asr", "component", "constraint",
        "include", "parallel", "process", "protected", "pure", "sealed", "tailcall", "trait", "virtual",
    };

    /// <summary>A type of a module by its own name in F#, with the modules and namespace around it: what <c>open</c> and a type annotation take, without type arguments.</summary>
    public static string? SourceName(ClrModuleInfo info, int typeToken)
    {
        var metadata = info.Metadata;
        var parts = new Stack<string>();
        for (var handle = (TypeDefinitionHandle)MetadataTokens.EntityHandle(typeToken); ;)
        {
            var type = metadata.GetTypeDefinition(handle);
            var name = WithoutArity(metadata.GetString(type.Name));
            if (name.Contains('<', StringComparison.Ordinal) || name.Contains('@', StringComparison.Ordinal) || name.Contains('$', StringComparison.Ordinal))
            {
                return null; // made by the compiler
            }

            if (name.EndsWith("Module", StringComparison.Ordinal) && HasModuleSuffix(info, type))
            {
                name = name[..^"Module".Length];
            }

            parts.Push(Quote(name));
            if (type.GetDeclaringType() is { IsNil: false } outer)
            {
                handle = outer;
                continue;
            }

            var ns = metadata.GetString(type.Namespace);
            foreach (var part in ns.Split('.', StringSplitOptions.RemoveEmptyEntries).Reverse())
            {
                parts.Push(Quote(part));
            }

            return "global." + string.Join('.', parts);
        }
    }

    /// <summary>Whether a type is an F# module.</summary>
    public static bool IsModule(ClrModuleInfo info, int typeToken) => Mapping(info, typeToken) == 7;

    /// <summary>What an F# type is (<c>CompilationMapping</c>'s <c>SourceConstructFlags</c>: 1 a union, 2 a record, 7 a module); null for a type that isn't F#'s.</summary>
    public static int? Mapping(ClrModuleInfo info, int typeToken) =>
        Flags(info, info.Metadata.GetTypeDefinition((TypeDefinitionHandle)MetadataTokens.EntityHandle(typeToken)), "Microsoft.FSharp.Core.CompilationMappingAttribute") & 31;

    private static bool HasModuleSuffix(ClrModuleInfo info, TypeDefinition type) => Flags(info, type, "Microsoft.FSharp.Core.CompilationRepresentationAttribute") is { } flags && (flags & 4) != 0;

    /// <summary>The flags an attribute with one enum argument was given.</summary>
    private static int? Flags(ClrModuleInfo info, TypeDefinition type, string attribute)
    {
        foreach (var handle in type.GetCustomAttributes())
        {
            var custom = info.Metadata.GetCustomAttribute(handle);
            if (info.AttributeTypeName(custom) == attribute && info.Metadata.GetBlobReader(custom.Value) is { Length: >= 6 } value)
            {
                value.ReadUInt16(); // the prolog
                return value.ReadInt32();
            }
        }

        return null;
    }

    private static string WithoutArity(string name) => name.IndexOf('`', StringComparison.Ordinal) is var tick and > 0 ? name[..tick] : name;

    public string? GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode switch
    {
        PrimitiveTypeCode.Boolean => "bool",
        PrimitiveTypeCode.Byte => "byte",
        PrimitiveTypeCode.SByte => "sbyte",
        PrimitiveTypeCode.Char => "char",
        PrimitiveTypeCode.Int16 => "int16",
        PrimitiveTypeCode.UInt16 => "uint16",
        PrimitiveTypeCode.Int32 => "int",
        PrimitiveTypeCode.UInt32 => "uint32",
        PrimitiveTypeCode.Int64 => "int64",
        PrimitiveTypeCode.UInt64 => "uint64",
        PrimitiveTypeCode.Single => "float32",
        PrimitiveTypeCode.Double => "float",
        PrimitiveTypeCode.IntPtr => "nativeint",
        PrimitiveTypeCode.UIntPtr => "unativeint",
        PrimitiveTypeCode.Object => "obj",
        PrimitiveTypeCode.String => "string",
        PrimitiveTypeCode.Void => "unit",
        _ => null,
    };

    public string? GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) =>
        Core(info.TypeFullName(MetadataTokens.GetToken(handle))) ?? SourceName(info, MetadataTokens.GetToken(handle));

    public string? GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind)
    {
        if (info.NameOf(handle) is not { } name)
        {
            return null;
        }

        if (Core(name.FullName) is { } core)
        {
            return core;
        }

        // Its own metadata says what F# calls the modules around it; without it, the names as they are.
        if (types.FindType(name.FullName) is var (module, token) && types.Info(module) is { } definition)
        {
            return SourceName(definition, token);
        }

        return "global." + string.Join('.', name.FullName.Split('.', '+').Select(part => Quote(WithoutArity(part))));
    }

    private static string? Core(string fullName) => s_core.GetValueOrDefault(fullName);

    public string? GetTypeFromSpecification(MetadataReader reader, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind) =>
        reader.GetTypeSpecification(handle).DecodeSignature(this, genericContext);

    public string? GetSZArrayType(string? elementType) => elementType is null ? null : "(" + elementType + ")[]";

    public string? GetArrayType(string? elementType, ArrayShape shape) => elementType is null ? null : "(" + elementType + ")[" + new string(',', Math.Max(0, shape.Rank - 1)) + "]";

    /// <summary>The value a reference is to: the debugger passes what it reads.</summary>
    public string? GetByReferenceType(string? elementType) => elementType;

    public string? GetPointerType(string? elementType) => elementType is null ? null : "nativeptr<" + elementType + ">";

    public string? GetGenericInstantiation(string? genericType, ImmutableArray<string?> typeArguments) =>
        genericType is null || typeArguments.Any(a => a is null) ? null
            : genericType == Function ? "(" + typeArguments[0] + " -> " + typeArguments[1] + ")"
            : genericType + "<" + string.Join(", ", typeArguments) + ">";

    public string? GetGenericTypeParameter(object? genericContext, int index) => index < typeParameters.Count ? typeParameters[index] : null;

    public string? GetGenericMethodParameter(object? genericContext, int index) => index < methodParameters.Count ? methodParameters[index] : null;

    public string? GetFunctionPointerType(MethodSignature<string?> signature) => null;

    public string? GetModifiedType(string? modifier, string? unmodifiedType, bool isRequired) => unmodifiedType;

    public string? GetPinnedType(string? elementType) => elementType;
}

namespace Codalus.GDScript.Api;

/// <summary>What an <see cref="ApiType"/> names.</summary>
public enum ApiTypeKind
{
    /// <summary>A built-in type or a class, by name (<c>int</c>, <c>Vector2</c>, <c>Node</c>, <c>Array</c>).</summary>
    Plain,

    /// <summary>No value: a method that returns nothing.</summary>
    Void,

    /// <summary>Any value (<c>Variant</c>).</summary>
    Variant,

    /// <summary>An enum's value: an <c>int</c> named after <see cref="ApiType.EnumName"/>.</summary>
    Enum,

    /// <summary>A bitfield's flags: an <c>int</c> named after <see cref="ApiType.EnumName"/>.</summary>
    Bitfield,

    /// <summary>An <c>Array</c> of <see cref="ApiType.ElementType"/>.</summary>
    TypedArray,

    /// <summary>A <c>Dictionary</c> of <see cref="ApiType.KeyType"/> to <see cref="ApiType.ElementType"/>.</summary>
    TypedDictionary,

    /// <summary>A native pointer of the GDExtension interface (<c>AudioFrame*</c>), not usable from GDScript.</summary>
    NativePointer,
}

/// <summary>
/// A type as Godot's class reference writes it: <c>int</c>, <c>Node</c>, <c>Array[Node]</c>, an enum
/// (<c>enum::Node.ProcessMode</c>, <c>enum::Error</c>) or a bitfield (<c>bitfield::KeyModifierMask</c>).
/// </summary>
public sealed class ApiType
{
    private ApiType(string text, ApiTypeKind kind, string name, string? enumName, ApiType? elementType, ApiType? keyType)
    {
        Text = text;
        Kind = kind;
        Name = name;
        EnumName = enumName;
        ElementType = elementType;
        KeyType = keyType;
    }

    /// <summary>The type as the API file writes it.</summary>
    public string Text { get; }

    /// <summary>What it names.</summary>
    public ApiTypeKind Kind { get; }

    /// <summary>
    /// The built-in type or class it is a value of: <c>int</c> for an enum or a bitfield, <c>Array</c> and
    /// <c>Dictionary</c> for typed collections, <c>void</c>, <c>Variant</c>, else the name itself.
    /// </summary>
    public string Name { get; }

    /// <summary>For an enum or a bitfield, its name: <c>Node.ProcessMode</c>, or a global one such as <c>Error</c>
    /// or <c>Variant.Type</c> (<see cref="GodotApi.FindEnumByName"/>).</summary>
    public string? EnumName { get; }

    /// <summary>A typed array's element type, a typed dictionary's value type.</summary>
    public ApiType? ElementType { get; }

    /// <summary>A typed dictionary's key type.</summary>
    public ApiType? KeyType { get; }

    /// <summary>Whether it's an enum or a bitfield.</summary>
    public bool IsEnum => Kind is ApiTypeKind.Enum or ApiTypeKind.Bitfield;

    /// <summary>Whether it's nothing (a method that returns no value).</summary>
    public bool IsVoid => Kind == ApiTypeKind.Void;

    /// <summary>Whether it's any value.</summary>
    public bool IsVariant => Kind == ApiTypeKind.Variant;

    /// <summary>The type as GDScript writes it: <c>Node.ProcessMode</c>, <c>Array[Node]</c>, <c>int</c>.</summary>
    public string DisplayName => EnumName ?? Text;

    /// <inheritdoc/>
    public override string ToString() => DisplayName;

    /// <summary>Reads a type as the API file writes it.</summary>
    public static ApiType Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.StartsWith("enum::", StringComparison.Ordinal))
            return new ApiType(text, ApiTypeKind.Enum, "int", text["enum::".Length..], null, null);
        if (text.StartsWith("bitfield::", StringComparison.Ordinal))
            return new ApiType(text, ApiTypeKind.Bitfield, "int", text["bitfield::".Length..], null, null);
        if (text.Length == 0 || text == "void")
            return new ApiType("void", ApiTypeKind.Void, "void", null, null, null);
        if (text == "Variant")
            return new ApiType(text, ApiTypeKind.Variant, text, null, null, null);
        if (text.EndsWith('*'))
            return new ApiType(text, ApiTypeKind.NativePointer, text, null, null, null);

        int open = text.IndexOf('[', StringComparison.Ordinal);
        if (open > 0 && text.EndsWith(']'))
        {
            string container = text[..open];
            string inner = text[(open + 1)..^1];
            if (container == "Array")
                return new ApiType(text, ApiTypeKind.TypedArray, container, null, Parse(inner.Trim()), null);
            if (container == "Dictionary")
            {
                int comma = SplitPoint(inner);
                if (comma > 0)
                    return new ApiType(text, ApiTypeKind.TypedDictionary, container, null,
                        Parse(inner[(comma + 1)..].Trim()), Parse(inner[..comma].Trim()));
            }
        }
        return new ApiType(text, ApiTypeKind.Plain, text, null, null, null);
    }

    // The comma between a dictionary's key and value types, outside any nested brackets.
    private static int SplitPoint(string inner)
    {
        int depth = 0;
        for (int i = 0; i < inner.Length; i++)
        {
            switch (inner[i])
            {
                case '[': depth++; break;
                case ']': depth--; break;
                case ',' when depth == 0: return i;
            }
        }
        return -1;
    }
}

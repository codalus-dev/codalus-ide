using System.Text.Json;

namespace Codalus.GDScript.Api;

/// <summary>
/// Reads the API file <c>eng/godot-api.py</c> writes, by hand with <see cref="Utf8JsonReader"/> (no reflection, so
/// Native AOT and trimming are safe). Its keys and shape are described at the top of that script.
/// </summary>
internal static class GodotApiReader
{
    private static readonly ApiParameter[] s_noParameters = [];

    public static GodotApi Read(ReadOnlySpan<byte> json)
    {
        var reader = new Utf8JsonReader(json, new JsonReaderOptions { MaxDepth = 16 });
        var types = new Dictionary<string, ApiType>(StringComparer.Ordinal);
        string version = "", tag = "", docs = "";
        var classes = new List<ClassInfo>();

        reader.Read();
        Expect(ref reader, JsonTokenType.StartObject);
        while (NextProperty(ref reader, out string key))
        {
            switch (key)
            {
                case "v": version = reader.GetString() ?? ""; break;
                case "tag": tag = reader.GetString() ?? ""; break;
                case "docs": docs = reader.GetString() ?? ""; break;
                case "c":
                    Expect(ref reader, JsonTokenType.StartArray);
                    while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                        classes.Add(ReadClass(ref reader, types));
                    break;
                default: reader.Skip(); break;
            }
        }

        var api = new GodotApi(version, tag, docs, classes);
        foreach (ClassInfo c in classes)
        {
            if (c.Inherits is not null)
                c.Base = api.Find(c.Inherits);
        }
        foreach (ClassInfo c in classes)
        {
            // A property a class restates with another default has no description of its own.
            foreach (ApiProperty p in c.Properties)
            {
                if (p.Description is null && p.Overrides is not null)
                    p.Description = c.Base?.FindProperty(p.Name)?.Description;
            }
        }
        return api;
    }

    private static ClassInfo ReadClass(ref Utf8JsonReader reader, Dictionary<string, ApiType> types)
    {
        Expect(ref reader, JsonTokenType.StartObject);
        string name = "";
        string? inherits = null;
        ClassKind kind = ClassKind.Object;
        bool singleton = false, editor = false;
        Doc doc = default;
        var methods = new List<ApiMethod>();
        var properties = new List<ApiProperty>();
        var signals = new List<ApiSignal>();
        var constants = new List<ApiConstant>();
        var enums = new List<ApiEnumeration>();
        var operators = new List<ApiOperator>();
        var constructors = new List<(IReadOnlyList<ApiParameter> Parameters, Doc Doc)>();
        var annotations = new List<ApiAnnotation>();

        while (NextProperty(ref reader, out string key))
        {
            switch (key)
            {
                case "n": name = reader.GetString() ?? ""; break;
                case "i": inherits = reader.GetString(); break;
                case "k":
                    kind = reader.GetString() switch
                    {
                        "b" => ClassKind.BuiltIn,
                        "g" => ClassKind.Global,
                        "v" => ClassKind.Variant,
                        _ => ClassKind.Object,
                    };
                    break;
                case "s": singleton = reader.GetInt32() != 0; break;
                case "ed": editor = reader.GetInt32() != 0; break;
                case "m":
                    ReadArray(ref reader, methods, types, ReadMethod);
                    break;
                case "p":
                    ReadArray(ref reader, properties, types, ReadProperty);
                    break;
                case "sg":
                    ReadArray(ref reader, signals, types, ReadSignal);
                    break;
                case "cs":
                    ReadArray(ref reader, constants, types, static (ref r, _) => ReadConstant(ref r));
                    break;
                case "en":
                    ReadArray(ref reader, enums, types, static (ref r, _) => ReadEnum(ref r));
                    break;
                case "op":
                    ReadArray(ref reader, operators, types, ReadOperator);
                    break;
                case "ct":
                    ReadArray(ref reader, constructors, types, ReadConstructor);
                    break;
                case "an":
                    ReadArray(ref reader, annotations, types, ReadAnnotation);
                    break;
                default:
                    if (!doc.Read(key, ref reader))
                        reader.Skip();
                    break;
            }
        }

        AddAccessors(methods, properties, types);
        var c = new ClassInfo(name, inherits, kind) { IsSingleton = singleton, IsEditorOnly = editor };
        doc.ApplyTo(c);
        var apiConstructors = new List<ApiConstructor>(constructors.Count);
        foreach ((IReadOnlyList<ApiParameter> parameters, Doc constructorDoc) in constructors)
        {
            var k = new ApiConstructor(name, parameters);
            constructorDoc.ApplyTo(k);
            apiConstructors.Add(k);
        }

        // Every constant, its enums' values after the plain ones.
        var allConstants = new List<ApiConstant>(constants);
        foreach (ApiEnumeration e in enums)
        {
            foreach (ApiConstant value in e.Values)
                value.Enum = e;
            allConstants.AddRange(e.Values);
        }

        c.Methods = methods;
        c.Properties = properties;
        c.Signals = signals;
        c.Constants = allConstants;
        c.Enums = enums;
        c.Operators = operators;
        c.Constructors = apiConstructors;
        c.Annotations = annotations;
        foreach (ApiMember member in methods.Concat<ApiMember>(properties).Concat(signals).Concat(allConstants)
                     .Concat(enums).Concat(operators).Concat(apiConstructors).Concat(annotations))
            member.DeclaringClass = c;
        c.Index();
        return c;
    }

    // Godot's class reference leaves out a property's plain setter and getter (`set_name(value)`, `get_name()`), which
    // ClassDB has and scripts call: add them back as methods. An accessor that several properties share takes their
    // index as well and is documented when it's public, so it isn't made up here.
    private static void AddAccessors(List<ApiMethod> methods, List<ApiProperty> properties, Dictionary<string, ApiType> types)
    {
        var shared = properties.Where(p => p.Overrides is null)
            .SelectMany(p => new[] { p.Setter, p.Getter })
            .OfType<string>()
            .GroupBy(n => n, StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToHashSet(StringComparer.Ordinal);
        var existing = methods.Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
        foreach (ApiProperty property in properties)
        {
            if (property.Overrides is not null)
                continue;
            if (property.Setter is { Length: > 0 } setter && !shared.Contains(setter) && existing.Add(setter))
            {
                methods.Add(new ApiMethod(setter, Type(types, "void"), [new ApiParameter("value", property.Type, null)], null)
                {
                    Description = property.Description,
                    Deprecated = property.Deprecated,
                    Experimental = property.Experimental,
                });
            }
            if (property.Getter is { Length: > 0 } getter && !shared.Contains(getter) && existing.Add(getter))
            {
                methods.Add(new ApiMethod(getter, property.Type, s_noParameters, "const")
                {
                    Description = property.Description,
                    Deprecated = property.Deprecated,
                    Experimental = property.Experimental,
                });
            }
        }
    }

    private static ApiMethod ReadMethod(ref Utf8JsonReader reader, Dictionary<string, ApiType> types)
    {
        string name = "";
        string? qualifiers = null;
        ApiType returnType = Type(types, "void");
        IReadOnlyList<ApiParameter> parameters = s_noParameters;
        Doc doc = default;
        while (NextProperty(ref reader, out string key))
        {
            switch (key)
            {
                case "n": name = reader.GetString() ?? ""; break;
                case "r": returnType = Type(types, reader.GetString()); break;
                case "a": parameters = ReadParameters(ref reader, types); break;
                case "q": qualifiers = reader.GetString(); break;
                default:
                    if (!doc.Read(key, ref reader))
                        reader.Skip();
                    break;
            }
        }
        var m = new ApiMethod(name, returnType, parameters, qualifiers);
        doc.ApplyTo(m);
        return m;
    }

    private static ApiProperty ReadProperty(ref Utf8JsonReader reader, Dictionary<string, ApiType> types)
    {
        string name = "";
        ApiType type = Type(types, "Variant");
        string? setter = null, getter = null, defaultValue = null, overrides = null;
        Doc doc = default;
        while (NextProperty(ref reader, out string key))
        {
            switch (key)
            {
                case "n": name = reader.GetString() ?? ""; break;
                case "t": type = Type(types, reader.GetString()); break;
                case "s": setter = reader.GetString(); break;
                case "g": getter = reader.GetString(); break;
                case "v": defaultValue = reader.GetString(); break;
                case "ov": overrides = reader.GetString(); break;
                default:
                    if (!doc.Read(key, ref reader))
                        reader.Skip();
                    break;
            }
        }
        var p = new ApiProperty(name, type, setter, getter, defaultValue, overrides);
        doc.ApplyTo(p);
        return p;
    }

    private static ApiSignal ReadSignal(ref Utf8JsonReader reader, Dictionary<string, ApiType> types)
    {
        string name = "";
        IReadOnlyList<ApiParameter> parameters = s_noParameters;
        Doc doc = default;
        while (NextProperty(ref reader, out string key))
        {
            switch (key)
            {
                case "n": name = reader.GetString() ?? ""; break;
                case "a": parameters = ReadParameters(ref reader, types); break;
                default:
                    if (!doc.Read(key, ref reader))
                        reader.Skip();
                    break;
            }
        }
        var s = new ApiSignal(name, parameters);
        doc.ApplyTo(s);
        return s;
    }

    private static ApiConstant ReadConstant(ref Utf8JsonReader reader)
    {
        string name = "", value = "";
        Doc doc = default;
        while (NextProperty(ref reader, out string key))
        {
            switch (key)
            {
                case "n": name = reader.GetString() ?? ""; break;
                case "v": value = reader.GetString() ?? ""; break;
                default:
                    if (!doc.Read(key, ref reader))
                        reader.Skip();
                    break;
            }
        }
        var k = new ApiConstant(name, value);
        doc.ApplyTo(k);
        return k;
    }

    private static ApiEnumeration ReadEnum(ref Utf8JsonReader reader)
    {
        string name = "";
        bool bitfield = false;
        var values = new List<ApiConstant>();
        while (NextProperty(ref reader, out string key))
        {
            switch (key)
            {
                case "n": name = reader.GetString() ?? ""; break;
                case "bf": bitfield = reader.GetInt32() != 0; break;
                case "cs":
                    Expect(ref reader, JsonTokenType.StartArray);
                    while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                    {
                        Expect(ref reader, JsonTokenType.StartObject);
                        values.Add(ReadConstant(ref reader));
                    }
                    break;
                default: reader.Skip(); break;
            }
        }
        return new ApiEnumeration(name, bitfield, values);
    }

    private static ApiOperator ReadOperator(ref Utf8JsonReader reader, Dictionary<string, ApiType> types)
    {
        string op = "";
        ApiType? right = null;
        ApiType returnType = Type(types, "Variant");
        Doc doc = default;
        while (NextProperty(ref reader, out string key))
        {
            switch (key)
            {
                case "o": op = reader.GetString() ?? ""; break;
                case "r": right = Type(types, reader.GetString()); break;
                case "t": returnType = Type(types, reader.GetString()); break;
                default:
                    if (!doc.Read(key, ref reader))
                        reader.Skip();
                    break;
            }
        }
        var o = new ApiOperator(op, right, returnType);
        doc.ApplyTo(o);
        return o;
    }

    private static (IReadOnlyList<ApiParameter>, Doc) ReadConstructor(ref Utf8JsonReader reader, Dictionary<string, ApiType> types)
    {
        IReadOnlyList<ApiParameter> parameters = s_noParameters;
        Doc doc = default;
        while (NextProperty(ref reader, out string key))
        {
            if (key == "a")
                parameters = ReadParameters(ref reader, types);
            else if (!doc.Read(key, ref reader))
                reader.Skip();
        }
        return (parameters, doc);
    }

    private static ApiAnnotation ReadAnnotation(ref Utf8JsonReader reader, Dictionary<string, ApiType> types)
    {
        string name = "";
        string? qualifiers = null;
        IReadOnlyList<ApiParameter> parameters = s_noParameters;
        Doc doc = default;
        while (NextProperty(ref reader, out string key))
        {
            switch (key)
            {
                case "n": name = reader.GetString() ?? ""; break;
                case "a": parameters = ReadParameters(ref reader, types); break;
                case "q": qualifiers = reader.GetString(); break;
                default:
                    if (!doc.Read(key, ref reader))
                        reader.Skip();
                    break;
            }
        }
        var a = new ApiAnnotation(name, parameters, qualifiers);
        doc.ApplyTo(a);
        return a;
    }

    private static ApiParameter[] ReadParameters(ref Utf8JsonReader reader, Dictionary<string, ApiType> types)
    {
        Expect(ref reader, JsonTokenType.StartArray);
        var parameters = new List<ApiParameter>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            Expect(ref reader, JsonTokenType.StartObject);
            string name = "";
            string? defaultValue = null;
            ApiType type = Type(types, "Variant");
            while (NextProperty(ref reader, out string key))
            {
                switch (key)
                {
                    case "n": name = reader.GetString() ?? ""; break;
                    case "t": type = Type(types, reader.GetString()); break;
                    case "v": defaultValue = reader.GetString(); break;
                    default: reader.Skip(); break;
                }
            }
            parameters.Add(new ApiParameter(name, type, defaultValue));
        }
        return [.. parameters];
    }

    private delegate T ItemReader<T>(ref Utf8JsonReader reader, Dictionary<string, ApiType> types);

    private static void ReadArray<T>(ref Utf8JsonReader reader, List<T> into, Dictionary<string, ApiType> types, ItemReader<T> read)
    {
        Expect(ref reader, JsonTokenType.StartArray);
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            Expect(ref reader, JsonTokenType.StartObject);
            into.Add(read(ref reader, types));
        }
    }

    // Moves to the next property's value; false at the end of the object.
    private static bool NextProperty(ref Utf8JsonReader reader, out string key)
    {
        if (!reader.Read() || reader.TokenType == JsonTokenType.EndObject)
        {
            key = "";
            return false;
        }
        Expect(ref reader, JsonTokenType.PropertyName);
        key = reader.GetString() ?? "";
        reader.Read();
        return true;
    }

    private static void Expect(ref Utf8JsonReader reader, JsonTokenType token)
    {
        if (reader.TokenType != token)
            throw new InvalidDataException($"The Godot API file is malformed: {token} expected at byte {reader.TokenStartIndex}, found {reader.TokenType}.");
    }

    // One ApiType a distinct text: the file names about 1,200.
    private static ApiType Type(Dictionary<string, ApiType> types, string? text)
    {
        text ??= "Variant";
        if (!types.TryGetValue(text, out ApiType? type))
        {
            type = ApiType.Parse(text);
            types.Add(text, type);
        }
        return type;
    }

    // The description and notes every member may carry.
    private struct Doc
    {
        private string? _description, _deprecated, _experimental;

        public bool Read(string key, ref Utf8JsonReader reader)
        {
            switch (key)
            {
                case "d": _description = reader.GetString(); return true;
                case "dep": _deprecated = reader.GetString(); return true;
                case "exp": _experimental = reader.GetString(); return true;
                default: return false;
            }
        }

        public readonly void ApplyTo(ApiMember member)
        {
            member.Description = _description;
            member.Deprecated = _deprecated;
            member.Experimental = _experimental;
        }
    }
}

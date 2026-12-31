using System.Diagnostics;
using System.Globalization;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.RegularExpressions;
using Codalus.Platform;
using Mono.Cecil;
using AssemblyDefinition = Mono.Cecil.AssemblyDefinition;
using CustomAttribute = Mono.Cecil.CustomAttribute;
using MethodDefinition = System.Reflection.Metadata.MethodDefinition;
using TypeReference = Mono.Cecil.TypeReference;

namespace Codalus.Debugging.Host.NetFx;

/// <summary>Where an F# expression is compiled (M97): the frame's module and method, its source line, and the modules the program has loaded.</summary>
/// <param name="Types">The program's modules and their types.</param>
/// <param name="Module">The frame's module.</param>
/// <param name="MethodToken">The frame's method.</param>
/// <param name="IlOffset">Where in the method the frame is.</param>
/// <param name="CodeVersion">The version of the method the frame runs.</param>
/// <param name="Document">The source file, as the symbols name it.</param>
/// <param name="Line">The statement's line (1-based).</param>
internal sealed record FSharpFrame(ClrTypeSystem Types, IClrModule Module, int MethodToken, int IlOffset, int CodeVersion, string Document, int Line);

/// <summary>A compiled F# expression, as <c>codalus/compileExpression</c> answers for C#; or why it isn't one.</summary>
internal sealed record FSharpExpression(byte[]? Assembly, string[] Parameters, int TypeParameters, string? Error)
{
    public const string ModuleName = "CodalusExpression";
    public const string MethodName = "Evaluate";
}

/// <summary>
/// Compiles the F# expressions the debugger doesn't read by itself (M97, ADR 0168) with the F# compiler of the .NET SDK
/// that is beside the program's runtime: one <c>fsc</c> process for each, about half a second, and nothing to download.
/// The expression becomes the function <c>Evaluate</c> of a small library, which takes what the expression names of the
/// frame as parameters, with the types the module's metadata gives them, under the <c>open</c>s of the source file up to
/// the line the program is stopped at.
/// <para>
/// What the program keeps to itself: <c>internal</c> names are reached through copies of the program's assemblies that
/// name the library a friend (the compiler reads those, the program has its own), and the library says
/// <c>IgnoresAccessChecksTo</c>, which the runtime honors. A module's <c>private</c> function or value, which F# doesn't
/// let any other assembly name, is called through reflection by a function of the same name.
/// </para>
/// </summary>
internal sealed partial class FSharpExpressionCompiler(TextWriter log) : IDisposable
{
    /// <summary>How long a compiler may take before it's ended: the first one of a session reads every reference from disk.</summary>
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);

    private readonly Dictionary<Guid, string> _friends = [];
    private readonly Dictionary<string, bool> _managed = new(StringComparer.Ordinal);
    private string? _folder;
    private int _count;

    public void Dispose()
    {
        try
        {
            if (_folder is not null)
            {
                Directory.Delete(_folder, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    public FSharpExpression Compile(FSharpFrame frame, string expression)
    {
        static FSharpExpression Failed(string error) => new(null, [], 0, error);
        if (frame.Types.Info(frame.Module) is not { } info)
        {
            return Failed("The frame's module can't be read, so the expression can't be compiled.");
        }

        if (Compiler(frame.Types) is not var (dotnet, compiler))
        {
            return Failed("This expression needs the F# compiler, and no .NET SDK was found on the machine the program runs on.");
        }

        var names = Names(expression);
        var typeParameters = TypeParameters(info, frame.MethodToken);
        var variables = Variables(frame, info, typeParameters, names);
        if (variables.FirstOrDefault(v => v.Type is null) is { Name: { } unnamed })
        {
            return Failed($"'{unnamed}' has a type that F# source can't name, so an expression with it can't be compiled.");
        }

        try
        {
            _folder ??= Directory.CreateTempSubdirectory("codalus-fsharp-").FullName;
            var scope = Scope(frame, info);
            var references = References(frame.Types, info);
            var hidden = new List<string>();
            var constraints = Constraints(frame.Types, info, frame.MethodToken, typeParameters);
            var access = Access(frame.Types.Modules.Select(m => m.Info.AssemblyName).Where(n => n != FSharpExpression.ModuleName).Distinct(StringComparer.Ordinal));
            while (true)
            {
                var source = Source(expression, scope, typeParameters, constraints, variables, hidden);
                var (assembly, errors) = Run(dotnet, compiler, access, source, references, IsDesktop(frame.Types));
                if (assembly is not null)
                {
                    return Generics(assembly) == typeParameters.Count
                        ? new FSharpExpression(assembly, [.. variables.Select(v => v.Read)], typeParameters.Count, null)
                        : Failed("The expression fixes a type parameter of the frame's function, so it can't be run here.");
                }

                // The file's own module can't be opened when it asks for its full name; and a private function isn't
                // there for the compiler. Each is put right once, then the errors are the expression's.
                if (scope.RemoveAll(open => errors.Any(e => e.Contains("RequireQualifiedAccess", StringComparison.Ordinal) && e.Contains('\'' + open.Split('.')[^1].Trim('`') + '\'', StringComparison.Ordinal))) > 0)
                {
                    continue;
                }

                // F#'s own constraints aren't in the metadata: what the function's type parameters can do shows here.
                var asked = errors.Select(e => ConstraintPattern().Match(e)).Where(m => m.Success && typeParameters.Contains(m.Groups["parameter"].Value)).Select(m => m.Groups["constraint"].Value)
                    .Where(c => !constraints.Contains(c)).Distinct(StringComparer.Ordinal).ToList();
                if (asked.Count > 0)
                {
                    constraints.AddRange(asked);
                    continue;
                }

                if (Hidden(frame, info, names.Where(n => errors.Any(e => e.Contains('\'' + n + '\'', StringComparison.Ordinal))), variables, hidden) is { Count: > 0 } found)
                {
                    hidden.AddRange(found);
                    continue;
                }

                return Failed(errors.Count == 0 ? "The F# compiler ended without a result." : string.Join(" ", errors));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or TimeoutException or BadImageFormatException)
        {
            log.WriteLine("The F# expression couldn't be compiled: " + ex.Message);
            return Failed("The expression couldn't be compiled: " + ex.Message);
        }
    }

    // ------------------------------------------------------------------ what the expression takes

    private sealed record Variable(string Name, string Read, string? Type);

    /// <summary>The names an expression says on their own: not a member's (after a dot) and not in a string.</summary>
    internal static HashSet<string> Names(string expression) =>
        [.. NamePattern().Matches(expression).Where(m => m.Groups["name"].Success).Select(m => m.Groups["name"].Value.Trim('`'))];

    // Strings, characters and comments first, so nothing in them is a name.
    [GeneratedRegex("""\"\"\".*?\"\"\"|@"(?:[^"]|"")*"|"(?:[^"\\]|\\.)*"|'(?:[^'\\]|\\.)'|\(\*(?!\)).*?\*\)|//[^\n]*|(?<![\w`'.])(?<name>``.+?``|[\p{L}_][\w']*)|\.\s*(?:``.+?``|[\p{L}_][\w']*)""", RegexOptions.Singleline)]
    private static partial Regex NamePattern();

    /// <summary>The frame's type parameters as F# names, the types' first, as the runtime orders its type arguments.</summary>
    private static List<string> TypeParameters(ClrModuleInfo info, int methodToken)
    {
        var metadata = info.Metadata;
        var method = metadata.GetMethodDefinition((MethodDefinitionHandle)MetadataTokens.EntityHandle(methodToken));
        var result = new List<string>();
        foreach (var handle in metadata.GetTypeDefinition(method.GetDeclaringType()).GetGenericParameters().Concat(method.GetGenericParameters()))
        {
            var name = "'" + metadata.GetString(metadata.GetGenericParameter(handle).Name);
            while (result.Contains(name))
            {
                name += "'";
            }

            result.Add(name);
        }

        return result;
    }

    /// <summary>The constraints the metadata has for the frame's type parameters, so an expression can do with them what the function does.</summary>
    private static List<string> Constraints(ClrTypeSystem types, ClrModuleInfo info, int methodToken, List<string> typeParameters)
    {
        var metadata = info.Metadata;
        var method = metadata.GetMethodDefinition((MethodDefinitionHandle)MetadataTokens.EntityHandle(methodToken));
        var ofType = metadata.GetTypeDefinition(method.GetDeclaringType()).GetGenericParameters();
        var provider = new FSharpTypeNames(types, info, [.. typeParameters.Take(ofType.Count)], [.. typeParameters.Skip(ofType.Count)]);
        var result = new List<string>();
        foreach (var (handle, name) in ofType.Concat(method.GetGenericParameters()).Zip(typeParameters))
        {
            var parameter = metadata.GetGenericParameter(handle);
            var attributes = parameter.Attributes;
            var value = (attributes & System.Reflection.GenericParameterAttributes.NotNullableValueTypeConstraint) != 0;
            if (value)
            {
                result.Add(name + ": struct");
            }
            else if ((attributes & System.Reflection.GenericParameterAttributes.ReferenceTypeConstraint) != 0)
            {
                result.Add(name + ": not struct");
            }

            if (!value && (attributes & System.Reflection.GenericParameterAttributes.DefaultConstructorConstraint) != 0)
            {
                result.Add(name + ": (new: unit -> " + name + ")");
            }

            foreach (var constraint in parameter.GetConstraints().Select(c => metadata.GetGenericParameterConstraint(c).Type))
            {
                var type = constraint.Kind switch
                {
                    HandleKind.TypeDefinition => provider.GetTypeFromDefinition(metadata, (TypeDefinitionHandle)constraint, 0),
                    HandleKind.TypeReference => provider.GetTypeFromReference(metadata, (TypeReferenceHandle)constraint, 0),
                    HandleKind.TypeSpecification => provider.GetTypeFromSpecification(metadata, null, (TypeSpecificationHandle)constraint, 0),
                    _ => null,
                };
                if (type is not (null or "global.System.ValueType"))
                {
                    result.Add(name + " :> " + type);
                }
            }
        }

        return result;
    }

    [GeneratedRegex(@"'when (?<constraint>(?<parameter>'[\w']+?): (?:equality|comparison))'")]
    private static partial Regex ConstraintPattern();

    /// <summary>
    /// What the expression names of the frame: its parameters and locals, and in a closure or a task's state machine the
    /// variables it holds in fields; the method's own name for <c>this</c> (<c>member order.Total</c>) is the object.
    /// </summary>
    private static List<Variable> Variables(FSharpFrame frame, ClrModuleInfo info, List<string> typeParameters, HashSet<string> names)
    {
        var metadata = info.Metadata;
        var method = metadata.GetMethodDefinition((MethodDefinitionHandle)MetadataTokens.EntityHandle(frame.MethodToken));
        var declaring = method.GetDeclaringType();
        var ofType = metadata.GetTypeDefinition(declaring).GetGenericParameters().Count;
        var provider = new FSharpTypeNames(frame.Types, info, [.. typeParameters.Take(ofType)], [.. typeParameters.Skip(ofType)]);
        var result = new List<Variable>();
        void Add(string name, string read, Func<string?> type)
        {
            if (names.Contains(name) && result.All(v => v.Name != name))
            {
                result.Add(new Variable(name, read, type()));
            }
        }

        // The innermost first: a local hides a parameter of the same name.
        if (info.LocalSignature(frame.MethodToken) is { } signature)
        {
            var locals = signature.DecodeLocalSignature(provider, null);
            foreach (var (slot, name) in info.Locals(frame.MethodToken, frame.IlOffset, frame.CodeVersion).Where(l => l.Slot < locals.Length))
            {
                Add(name, name, () => locals[slot]);
            }
        }

        var parameters = method.DecodeSignature(provider, null).ParameterTypes;
        var parameterNames = info.Method(frame.MethodToken).ParameterNames;
        for (var i = 0; i < parameters.Length; i++)
        {
            var type = parameters[i];
            Add(parameterNames[i], parameterNames[i], () => type);
        }

        if ((method.Attributes & System.Reflection.MethodAttributes.Static) == 0)
        {
            foreach (var handle in metadata.GetTypeDefinition(declaring).GetFields())
            {
                var field = metadata.GetFieldDefinition(handle);
                var name = metadata.GetString(field.Name);
                if ((field.Attributes & System.Reflection.FieldAttributes.Static) == 0 && NetFxDebugSession.HoistedName(name) is { } shown)
                {
                    Add(shown, "this." + shown, () => field.DecodeSignature(provider, null));
                }
            }

            if (FSharpTypeNames.SourceName(info, MetadataTokens.GetToken(declaring)) is { } self && SelfName(frame.Document, frame.Line) is { } selfName)
            {
                Add(selfName, "this", () => ofType == 0 ? self : self + "<" + string.Join(", ", typeParameters.Take(ofType)) + ">");
            }
        }

        return result;
    }

    /// <summary>What the member around a line calls its object: <c>order</c> in <c>member order.Total</c>; null outside a member, or for a name nothing can say (<c>_</c>).</summary>
    internal static string? SelfName(string document, int line)
    {
        var lines = Lines(document);
        for (var i = Math.Min(line, lines.Length) - 1; i >= 0; i--)
        {
            if (MemberPattern().Match(lines[i]) is { Success: true } match)
            {
                return match.Groups["self"].Value is { Length: > 0 } self && self.Trim('_').Length > 0 ? self : null;
            }

            if (TypePattern().IsMatch(lines[i]))
            {
                return null;
            }
        }

        return null;
    }

    [GeneratedRegex(@"^\s*(?:member|override|default)\s+(?:(?:inline|private|internal|public)\s+)*(?:(?<self>[\p{L}_][\w']*)\s*\.)?")]
    private static partial Regex MemberPattern();

    [GeneratedRegex(@"^\s*(?:type|and|module|namespace)\s")]
    private static partial Regex TypePattern();

    private static string[] Lines(string document)
    {
        try
        {
            return File.Exists(document) ? File.ReadAllLines(document) : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    // ------------------------------------------------------------------ where it is

    /// <summary>
    /// The names to open, in the source's order: the namespace or module the file declares (its own name's module when it
    /// declares none), its <c>open</c>s above the line, and the modules around the function.
    /// </summary>
    private static List<string> Scope(FSharpFrame frame, ClrModuleInfo info)
    {
        var lines = Lines(frame.Document);
        var result = new List<string>();
        var declared = false;
        foreach (var line in lines.Take(frame.Line))
        {
            if (DeclarationPattern().Match(line) is { Success: true } declaration)
            {
                declared = true;
                if (declaration.Groups["name"].Value.Trim() is not "global" and var name)
                {
                    result.Add(name);
                }
            }
            else if (OpenPattern().Match(line) is { Success: true } open)
            {
                result.Add(open.Groups["name"].Value.Trim());
            }
        }

        if (!declared && Path.GetFileNameWithoutExtension(frame.Document) is { Length: > 0 } file)
        {
            var implicitModule = char.ToUpperInvariant(file[0]) + file[1..];
            if (info.FindType(implicitModule) != 0 || info.FindType(implicitModule + "Module") != 0)
            {
                result.Insert(0, "global." + FSharpTypeNames.Quote(implicitModule));
            }
        }

        result.AddRange(Modules(info, frame.MethodToken).Select(m => FSharpTypeNames.SourceName(info, m)).OfType<string>().Reverse());
        return [.. result.Distinct(StringComparer.Ordinal)];
    }

    /// <summary>
    /// The modules around a frame's function, innermost first. The program's top-level code runs in a class of the
    /// compiler's: the file's module is found by its name.
    /// </summary>
    internal static List<int> Modules(FSharpFrame frame, ClrModuleInfo info)
    {
        if (Modules(info, frame.MethodToken) is { Count: > 0 } around)
        {
            return around;
        }

        var opened = Scope(frame, info);
        return [.. info.Metadata.TypeDefinitions.Select(h => MetadataTokens.GetToken(h)).Where(t => FSharpTypeNames.IsModule(info, t)
            && FSharpTypeNames.SourceName(info, t) is { } name && opened.Any(open => name == open || name == "global." + open))];
    }

    /// <summary>The modules around a method, innermost first (its closures and types left out).</summary>
    private static List<int> Modules(ClrModuleInfo info, int methodToken)
    {
        var result = new List<int>();
        for (var type = (TypeDefinitionHandle)MetadataTokens.EntityHandle(info.DeclaringType(methodToken)); !type.IsNil; type = info.Metadata.GetTypeDefinition(type).GetDeclaringType())
        {
            if (MetadataTokens.GetToken(type) is var token && FSharpTypeNames.IsModule(info, token))
            {
                result.Add(token);
            }
        }

        return result;
    }

    [GeneratedRegex(@"^(?:\[<.*?>\]\s*)?(?:namespace(?:\s+rec)?|module(?:\s+(?:rec|public|internal|private))*)\s+(?<name>[^=(/]+?)\s*(?://.*)?$")]
    private static partial Regex DeclarationPattern();

    [GeneratedRegex(@"^\s*open\s+(?<name>[^/]+?)\s*(?://.*)?$")]
    private static partial Regex OpenPattern();

    // ------------------------------------------------------------------ private functions and values

    /// <summary>
    /// The functions and values of the modules around the frame that the compiler didn't find: private ones. Each is
    /// written again as a function of the same name and type that calls it by its metadata token.
    /// </summary>
    private static List<string> Hidden(FSharpFrame frame, ClrModuleInfo info, IEnumerable<string> names, List<Variable> variables, List<string> known)
    {
        var modules = Modules(frame, info);
        var provider = new FSharpTypeNames(frame.Types, info, [], []);
        var result = new List<string>();
        foreach (var name in names.Where(n => variables.All(v => v.Name != n)).Distinct(StringComparer.Ordinal))
        {
            foreach (var module in modules)
            {
                if (Wrapper(info, module, name, provider) is { } wrapper)
                {
                    if (!known.Contains(wrapper))
                    {
                        result.Add(wrapper);
                    }

                    break;
                }
            }
        }

        return result;
    }

    private static string? Wrapper(ClrModuleInfo info, int module, string name, FSharpTypeNames provider)
    {
        var metadata = info.Metadata;
        foreach (var handle in metadata.GetTypeDefinition((TypeDefinitionHandle)MetadataTokens.EntityHandle(module)).GetMethods())
        {
            var method = metadata.GetMethodDefinition(handle);
            var methodName = metadata.GetString(method.Name);
            var value = methodName == "get_" + name;
            if ((methodName != name && !value) || (method.Attributes & System.Reflection.MethodAttributes.Static) == 0 || method.GetGenericParameters().Count > 0)
            {
                continue;
            }

            var signature = method.DecodeSignature(provider, null);
            if (signature.ReturnType is not { } returns || signature.ParameterTypes.Any(p => p is null))
            {
                return null;
            }

            var parameters = signature.ParameterTypes.Select((type, i) => $"(a{i}: {type})").ToList();
            var groups = value ? [] : Groups(info, method, parameters.Count);
            var written = new StringBuilder("let ").Append(FSharpTypeNames.Quote(name));
            var next = 0;
            foreach (var count in groups)
            {
                written.Append(" (").AppendJoin(", ", parameters.Skip(next).Take(count).Select(p => p[1..^1])).Append(')');
                next += count;
            }

            var call = $"__call \"{info.Mvid:N}\" 0x{MetadataTokens.GetToken(handle):x8} [| {string.Join("; ", parameters.Select((_, i) => $"box a{i}"))} |]";
            written.Append(" : ").Append(returns).Append(" = ").Append(returns is "unit" or "Microsoft.FSharp.Core.unit" ? $"{call} |> ignore" : $"unbox ({call})");
            return written.ToString();
        }

        return null;
    }

    /// <summary>How a function takes its arguments: <c>CompilationArgumentCounts</c> for a curried one (<c>f (a, b) c</c> is 2, 1), else all at once.</summary>
    private static List<int> Groups(ClrModuleInfo info, MethodDefinition method, int parameters)
    {
        foreach (var handle in method.GetCustomAttributes())
        {
            var attribute = info.Metadata.GetCustomAttribute(handle);
            if (info.AttributeTypeName(attribute) == "Microsoft.FSharp.Core.CompilationArgumentCountsAttribute" && info.Metadata.GetBlobReader(attribute.Value) is { Length: >= 6 } value)
            {
                value.ReadUInt16(); // the prolog
                var counts = new List<int>();
                for (var count = value.ReadInt32(); count > 0; count--)
                {
                    counts.Add(value.ReadInt32());
                }

                if (counts.Sum() == parameters)
                {
                    return counts;
                }
            }
        }

        return [parameters];
    }

    // ------------------------------------------------------------------ the source and the compiler

    /// <summary>The attribute the runtime honors, and the library's use of it for every assembly of the program.</summary>
    private static string Access(IEnumerable<string> assemblies)
    {
        var source = new StringBuilder();
        source.AppendLine("namespace System.Runtime.CompilerServices");
        source.AppendLine("[<System.AttributeUsage(System.AttributeTargets.Assembly, AllowMultiple = true)>]");
        source.AppendLine("type internal IgnoresAccessChecksToAttribute(assemblyName: string) =");
        source.AppendLine("    inherit System.Attribute()");
        source.AppendLine("    member _.AssemblyName = assemblyName");
        source.AppendLine("module internal Access =");
        foreach (var assembly in assemblies)
        {
            source.Append("    [<assembly: IgnoresAccessChecksTo(@\"").Append(assembly.Replace("\"", "\"\"", StringComparison.Ordinal)).AppendLine("\")>]");
        }

        source.AppendLine("    do ()");
        return source.ToString();
    }

    private static string Source(string expression, List<string> opens, List<string> typeParameters, List<string> constraints, List<Variable> variables, List<string> hidden)
    {
        var source = new StringBuilder();
        source.Append("module internal ").AppendLine(FSharpExpression.ModuleName);
        foreach (var open in opens)
        {
            source.Append("open ").AppendLine(open);
        }

        if (hidden.Count > 0)
        {
            source.AppendLine("let private __call (mvid: string) (token: int) (arguments: obj[]) : obj =");
            source.AppendLine("    let modules = System.AppDomain.CurrentDomain.GetAssemblies() |> Seq.filter (fun a -> not a.IsDynamic) |> Seq.map (fun a -> a.ManifestModule)");
            source.AppendLine("    let owner = modules |> Seq.find (fun m -> m.ModuleVersionId = System.Guid mvid)");
            source.AppendLine("    try owner.ResolveMethod(token).Invoke(null, arguments)");
            source.AppendLine("    with :? System.Reflection.TargetInvocationException as e when not (isNull e.InnerException) -> raise e.InnerException");
            foreach (var wrapper in hidden)
            {
                source.AppendLine(wrapper);
            }
        }

        source.Append("let ").Append(FSharpExpression.MethodName);
        if (typeParameters.Count > 0)
        {
            source.Append('<').AppendJoin(", ", typeParameters);
            if (constraints.Count > 0)
            {
                source.Append(" when ").AppendJoin(" and ", constraints);
            }

            source.Append('>');
        }

        // A tuple as a function's only parameter is compiled as a parameter for each of its parts: it comes as an object.
        source.Append(" (").AppendJoin(", ", variables.Select(v => FSharpTypeNames.Quote(v.Name) + ": " + (IsTuple(v) ? "obj" : v.Type))).AppendLine(") : obj =");
        foreach (var tuple in variables.Where(IsTuple))
        {
            source.Append("    let ").Append(FSharpTypeNames.Quote(tuple.Name)).Append(" : ").Append(tuple.Type).Append(" = unbox ").AppendLine(FSharpTypeNames.Quote(tuple.Name));
        }

        source.AppendLine("    box (");
        foreach (var line in expression.ReplaceLineEndings("\n").Split('\n'))
        {
            source.Append("        ").AppendLine(line);
        }

        source.AppendLine("        )");
        return source.ToString();
    }

    private static bool IsTuple(Variable variable) => variable.Type!.StartsWith("global.System.Tuple<", StringComparison.Ordinal);

    private (byte[]? Assembly, List<string> Errors) Run(string dotnet, string compiler, string access, string source, List<string> references, bool desktop)
    {
        var folder = Path.Combine(_folder!, (++_count).ToString(CultureInfo.InvariantCulture));
        Directory.CreateDirectory(folder);
        var output = Path.Combine(folder, FSharpExpression.ModuleName + ".dll");
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        File.WriteAllText(Path.Combine(folder, "Access.fs"), access, utf8);
        File.WriteAllText(Path.Combine(folder, "Expression.fs"), source, utf8);
        string[] options =
        [
            "--nologo", "--target:library", "--noframework", "--simpleresolution", "--targetprofile:" + (desktop ? "mscorlib" : "netcore"), "--langversion:preview",
            "--debug-", "--optimize-", "--crossoptimize-", "--nowin32manifest", "--nointerfacedata", "--nooptimizationdata", "--warn:0", "--preferreduilang:en-US", "--utf8output",
            "-o:" + output, .. references.Select(r => "-r:" + r), "Access.fs", "Expression.fs",
        ];
        // An argument a line, as it is: quotes around a path with spaces ("C:\Program Files") would be read as part of it.
        File.WriteAllLines(Path.Combine(folder, "expression.rsp"), options, utf8);
        var (exit, text) = RunCompiler(dotnet, compiler, folder);
        var assembly = exit == 0 && File.Exists(output) ? File.ReadAllBytes(output) : null;
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left for the session's end.
        }

        var errors = assembly is null ? Errors(text) : [];
        if (assembly is null && errors.Count == 0)
        {
            log.WriteLine($"The F# compiler ended with {exit}:\n{text}"); // its errors are the answer; anything else is said here
        }

        return (assembly, errors);
    }

    /// <summary>The compiler's errors, each as <c>FS0039: The value … is not defined</c>, a message of several lines as one.</summary>
    internal static List<string> Errors(string output)
    {
        var result = new List<string>();
        var inError = false;
        foreach (var line in output.ReplaceLineEndings("\n").Split('\n'))
        {
            if (ErrorPattern().Match(line) is { Success: true } match)
            {
                inError = match.Groups["kind"].Value == "error";
                if (inError)
                {
                    result.Add(match.Groups["code"].Value + ": " + match.Groups["text"].Value.Trim());
                }
            }
            else if (inError && line.Trim() is { Length: > 0 } more)
            {
                result[^1] += " " + more;
            }
        }

        return [.. result.Distinct(StringComparer.Ordinal)];
    }

    [GeneratedRegex(@"^(?:.*?\(\d+,\d+\): |\w* ?)(?<kind>error|warning) (?<code>FS\d+): (?<text>.*)$")]
    private static partial Regex ErrorPattern();

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Codalus.Architecture", "CDL0009", Justification = "The F# compiler's own program, which has no telemetry")]
    private static (int Exit, string Output) RunCompiler(string dotnet, string compiler, string folder)
    {
        var start = new ProcessStartInfo(dotnet, ["exec", compiler, "@expression.rsp"])
        {
            WorkingDirectory = folder,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.Environment.Remove("DOTNET_STARTUP_HOOKS");
        using var process = Process.Start(start) ?? throw new IOException("The F# compiler didn't start.");
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(s_timeout))
        {
            ProcessTree.Kill(process);
            throw new TimeoutException($"the F# compiler didn't end within {s_timeout.TotalSeconds:0} seconds.");
        }

        return (process.ExitCode, output.GetAwaiter().GetResult() + "\n" + error.GetAwaiter().GetResult());
    }

    private static int Generics(byte[] assembly)
    {
        using var pe = new PEReader(System.Collections.Immutable.ImmutableArray.Create(assembly));
        var metadata = pe.GetMetadataReader();
        return metadata.MethodDefinitions.Select(metadata.GetMethodDefinition).First(m => metadata.GetString(m.Name) == FSharpExpression.MethodName
            && metadata.GetString(metadata.GetTypeDefinition(m.GetDeclaringType()).Name) == FSharpExpression.ModuleName).GetGenericParameters().Count;
    }

    // ------------------------------------------------------------------ the references

    private static bool IsDesktop(ClrTypeSystem types) => types.CoreLibrary?.Info.AssemblyName == "mscorlib";

    /// <summary>
    /// What the expression can use: the assemblies the program has loaded, those beside them it hasn't loaded yet, and
    /// the runtime's own. The program's (those with symbols) are copies that name the expression's library a friend.
    /// </summary>
    private List<string> References(ClrTypeSystem types, ClrModuleInfo frame)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var folders = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (_, info) in types.Modules)
        {
            if (info.AssemblyName == FSharpExpression.ModuleName || !File.Exists(info.Path))
            {
                continue;
            }

            var own = (info.Pdb is not null || ReferenceEquals(info, frame)) && info.AssemblyName != "FSharp.Core";
            result.TryAdd(info.AssemblyName, own ? Friend(info) : info.Path);
            if (Path.GetDirectoryName(info.Path) is { } folder && (own || ReferenceEquals(info, types.CoreLibrary?.Info)))
            {
                folders.Add(folder);
            }
        }

        foreach (var file in folders.SelectMany(f => Directory.EnumerateFiles(f, "*.dll")))
        {
            if (!result.ContainsKey(Path.GetFileNameWithoutExtension(file)) && IsManaged(file))
            {
                result.Add(Path.GetFileNameWithoutExtension(file), file);
            }
        }

        return [.. result.Values];
    }

    private bool IsManaged(string file)
    {
        if (!_managed.TryGetValue(file, out var managed))
        {
            try
            {
                using var pe = new PEReader(File.OpenRead(file));
                managed = pe.HasMetadata && pe.GetMetadataReader().IsAssembly;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException)
            {
                managed = false;
            }

            _managed[file] = managed;
        }

        return managed;
    }

    /// <summary>A copy of an assembly of the program that says <c>InternalsVisibleTo</c> the expression's library: only the compiler reads it. The assembly itself where one can't be written.</summary>
    private string Friend(ClrModuleInfo info)
    {
        if (_friends.TryGetValue(info.Mvid, out var known))
        {
            return known;
        }

        var result = info.Path;
        try
        {
            using var assembly = AssemblyDefinition.ReadAssembly(info.Path, new ReaderParameters { AssemblyResolver = new NoResolver() });
            var module = assembly.MainModule;
            var constructor = new MethodReference(".ctor", module.TypeSystem.Void, new TypeReference("System.Runtime.CompilerServices", "InternalsVisibleToAttribute", module, module.TypeSystem.CoreLibrary)) { HasThis = true };
            constructor.Parameters.Add(new ParameterDefinition(module.TypeSystem.String));
            var attribute = new CustomAttribute(constructor);
            attribute.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.String, FSharpExpression.ModuleName));
            assembly.CustomAttributes.Add(attribute);
            var folder = Path.Combine(_folder!, "friends", info.Mvid.ToString("N"));
            Directory.CreateDirectory(folder);
            var copy = Path.Combine(folder, Path.GetFileName(info.Path));
            assembly.Write(copy);
            result = copy;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or AssemblyResolutionException or NotSupportedException or ArgumentException or InvalidOperationException)
        {
            log.WriteLine($"{info.AssemblyName}'s internal names can't be used in F# expressions: {ex.Message}");
        }

        _friends[info.Mvid] = result;
        return result;
    }

    /// <summary>Nothing outside the assembly is needed to copy it, so nothing is looked for.</summary>
    private sealed class NoResolver : IAssemblyResolver
    {
        public AssemblyDefinition Resolve(AssemblyNameReference name) => throw new AssemblyResolutionException(name);

        public AssemblyDefinition Resolve(AssemblyNameReference name, ReaderParameters parameters) => throw new AssemblyResolutionException(name);

        public void Dispose()
        {
        }
    }

    // ------------------------------------------------------------------ the SDK

    /// <summary>The newest SDK's F# compiler, and the <c>dotnet</c> that runs it: beside the program's own runtime, else where .NET is installed.</summary>
    private static (string Dotnet, string Compiler)? Compiler(ClrTypeSystem types)
    {
        var name = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        IEnumerable<string?> roots =
        [
            // <root>/shared/Microsoft.NETCore.App/<version>/System.Private.CoreLib.dll
            Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(types.CoreLibrary?.Info.Path)))),
            Environment.GetEnvironmentVariable("DOTNET_ROOT"),
            .. (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).Select(p => Path.Combine(p, name)).Where(File.Exists)
                .Select(f => Path.GetDirectoryName(RealPath.Resolve(f))),
            OperatingSystem.IsWindows() ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet") : "/usr/local/share/dotnet",
            "/usr/share/dotnet",
            "/usr/lib/dotnet",
            Path.Combine(home, ".dotnet"),
        ];
        foreach (var root in roots.Where(r => !string.IsNullOrEmpty(r)).Distinct(StringComparer.Ordinal))
        {
            var sdks = Path.Combine(root!, "sdk");
            var host = Path.Combine(root!, name);
            if (!File.Exists(host) || !Directory.Exists(sdks))
            {
                continue;
            }

            var compiler = Directory.EnumerateDirectories(sdks)
                .Select(folder => (Compiler: Path.Combine(folder, "FSharp", "fsc.dll"), Version: Version.TryParse(Path.GetFileName(folder).Split('-')[0], out var version) ? version : null))
                .Where(sdk => sdk.Version is not null && File.Exists(sdk.Compiler)).OrderByDescending(sdk => sdk.Version).Select(sdk => sdk.Compiler).FirstOrDefault();
            if (compiler is not null)
            {
                return (host, compiler);
            }
        }

        return null;
    }
}

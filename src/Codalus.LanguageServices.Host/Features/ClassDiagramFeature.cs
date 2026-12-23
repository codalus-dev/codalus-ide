using System.Runtime.CompilerServices;
using System.Text;
using System.Xml.Linq;
using Codalus.LanguageServices.Protocol;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using CS = Microsoft.CodeAnalysis.CSharp;
using CSSyntax = Microsoft.CodeAnalysis.CSharp.Syntax;
using VB = Microsoft.CodeAnalysis.VisualBasic;
using VBSyntax = Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace Codalus.LanguageServices.Host.Features;

/// <summary>
/// <c>codalus/classDiagram</c> (M78c, ADR 0142): the types a class diagram draws, read from the symbols, so C# and
/// Visual Basic alike: their members (no accessors, no compiler-made ones), base type and interfaces, and for a field or
/// property of a type in the solution the association a diagram can draw to it. A <c>.cd</c> file names a type by its
/// namespace, its containing types and its name, a generic type's parameters in angle brackets
/// (<c>Contoso.Repository&lt;T&gt;</c>), which <see cref="FullName"/> writes and <see cref="Resolve"/> reads.
/// </summary>
internal static class ClassDiagramFeature
{
    private static readonly SymbolDisplayFormat s_label = new(
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameOnly,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes | SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers);

    private static readonly SymbolDisplayFormat s_type = new(
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypes,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    private static readonly SymbolDisplayFormat s_parameter = new(
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypes,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        parameterOptions: SymbolDisplayParameterOptions.IncludeType | SymbolDisplayParameterOptions.IncludeName | SymbolDisplayParameterOptions.IncludeParamsRefOut,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    public static async Task<ClassDiagramResult> RunAsync(Solution solution, ClassDiagramParams p, CancellationToken cancellationToken)
    {
        switch (p.Request)
        {
            case ClassDiagramParams.Types:
            {
                var types = new List<ClassDiagramType>();
                var missing = new List<string>();
                foreach (var name in p.Names ?? [])
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (await ResolveAsync(solution, name, cancellationToken).ConfigureAwait(false) is { } type)
                    {
                        types.Add(await DescribeAsync(solution, type, cancellationToken).ConfigureAwait(false));
                    }
                    else
                    {
                        missing.Add(name);
                    }
                }

                return new ClassDiagramResult([.. types], [.. missing], []);
            }

            case ClassDiagramParams.SymbolsRequest:
                return new ClassDiagramResult([], [], [.. (await TypesAtAsync(solution, p.Symbols ?? [], cancellationToken).ConfigureAwait(false)).Select(FullName).Distinct(StringComparer.Ordinal)]);
            case ClassDiagramParams.ProjectRequest:
                return new ClassDiagramResult([], [], [.. (await ProjectTypesAsync(solution, p.Project, cancellationToken).ConfigureAwait(false)).Select(FullName).Distinct(StringComparer.Ordinal)]);
            default:
                return new ClassDiagramResult([], [], []);
        }
    }

    // ------------------------------------------------------------------ names

    /// <summary>A type's name as a <c>.cd</c> file writes it: namespace, containing types and name, with its type parameters.</summary>
    public static string FullName(INamedTypeSymbol type)
    {
        var builder = new StringBuilder();
        if (type.ContainingType is { } containing)
        {
            builder.Append(FullName(containing)).Append('.');
        }
        else if (type.ContainingNamespace is { IsGlobalNamespace: false } ns)
        {
            builder.Append(ns.ToDisplayString()).Append('.');
        }

        builder.Append(type.Name);
        if (type.TypeParameters.Length > 0)
        {
            builder.Append('<').Append(string.Join(", ", type.TypeParameters.Select(t => t.Name))).Append('>');
        }

        return builder.ToString();
    }

    /// <summary>
    /// The type named <paramref name="name"/> (<see cref="FullName"/>'s form), the solution's own before one only in
    /// metadata; null when there's none.
    /// </summary>
    public static async Task<INamedTypeSymbol?> ResolveAsync(Solution solution, string name, CancellationToken cancellationToken)
    {
        var candidates = MetadataNames(name).ToList();
        INamedTypeSymbol? fromMetadata = null;
        foreach (var project in Projects(solution))
        {
            if (await project.GetCompilationAsync(cancellationToken).ConfigureAwait(false) is not { } compilation)
            {
                continue;
            }

            foreach (var candidate in candidates)
            {
                if (compilation.Assembly.GetTypeByMetadataName(candidate) is { } own)
                {
                    return own;
                }

                fromMetadata ??= compilation.GetTypeByMetadataName(candidate);
            }
        }

        return fromMetadata;
    }

    /// <summary>
    /// The metadata names <paramref name="name"/> may stand for: generic parameters become a backtick and their count,
    /// and any of the dots may separate a containing type from its nested one (<c>+</c>), the last dots tried first.
    /// </summary>
    internal static IEnumerable<string> MetadataNames(string name)
    {
        var parts = new List<string>();
        var depth = 0;
        var start = 0;
        for (var i = 0; i < name.Length; i++)
        {
            switch (name[i])
            {
                case '<':
                    depth++;
                    break;
                case '>':
                    depth--;
                    break;
                case '.' when depth == 0:
                    parts.Add(name[start..i]);
                    start = i + 1;
                    break;
            }
        }

        parts.Add(name[start..]);
        var simple = parts.Select(Simple).ToList();

        // The namespace is the first k parts, the types the rest: k from all but one down to none.
        for (var types = 1; types <= simple.Count; types++)
        {
            var ns = string.Join('.', simple.Take(simple.Count - types));
            var nested = string.Join('+', simple.Skip(simple.Count - types));
            yield return ns.Length == 0 ? nested : ns + "." + nested;
        }

        static string Simple(string part)
        {
            var open = part.IndexOf('<', StringComparison.Ordinal);
            if (open < 0)
            {
                return part.Trim();
            }

            var count = 1;
            var depth = 0;
            foreach (var c in part[(open + 1)..])
            {
                switch (c)
                {
                    case '<':
                        depth++;
                        break;
                    case '>':
                        depth--;
                        break;
                    case ',' when depth == 0:
                        count++;
                        break;
                }
            }

            return part[..open].Trim() + "`" + count;
        }
    }

    private static IEnumerable<Project> Projects(Solution solution) =>
        solution.Projects.Where(p => p.Language is LanguageNames.CSharp or LanguageNames.VisualBasic && !WorkspaceManager.IsMiscellaneous(p))
            .GroupBy(p => p.FilePath ?? p.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.First());

    // ------------------------------------------------------------------ finding types

    private static async Task<List<INamedTypeSymbol>> TypesAtAsync(Solution solution, CodeMapSymbol[] positions, CancellationToken cancellationToken)
    {
        var found = new List<INamedTypeSymbol>();
        foreach (var at in positions)
        {
            if (at?.TextDocument?.Uri is not { } uri
                || await WorkspaceManager.FindDocumentAsync(solution, uri, cancellationToken).ConfigureAwait(false) is not { } document
                || WorkspaceManager.IsMiscellaneous(document.Project)
                || await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false) is not { } model
                || await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false) is not { } root)
            {
                continue;
            }

            var text = await document.GetTextAsync(cancellationToken).ConfigureAwait(false);
            var declarations = root.DescendantNodes(n => !IsMemberBody(n)).Where(IsTypeDeclaration).ToList();
            INamedTypeSymbol? atPosition = null;
            if (at.Position is not (null or { Line: 0, Character: 0 }))
            {
                var offset = Positions.ToOffset(text, at.Position);
                atPosition = declarations.Where(d => d.Span.Contains(offset)).OrderBy(d => d.Span.Length).Select(d => model.GetDeclaredSymbol(d, cancellationToken)).OfType<INamedTypeSymbol>().FirstOrDefault()
                    ?? (await NavigationFeature.SymbolAtAsync(document, offset, cancellationToken).ConfigureAwait(false) as INamedTypeSymbol)?.OriginalDefinition;
            }

            if (atPosition is not null)
            {
                found.Add(atPosition);
                continue;
            }

            found.AddRange(declarations.Select(d => model.GetDeclaredSymbol(d, cancellationToken)).OfType<INamedTypeSymbol>().Where(t => t.ContainingType is null && !t.IsImplicitlyDeclared && Shown(t)));
        }

        return found;
    }

    private static async Task<List<INamedTypeSymbol>> ProjectTypesAsync(Solution solution, string? projectPath, CancellationToken cancellationToken)
    {
        var project = Projects(solution).FirstOrDefault(p => string.Equals(p.FilePath, projectPath, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase));
        if (project is null || await project.GetCompilationAsync(cancellationToken).ConfigureAwait(false) is not { } compilation)
        {
            return [];
        }

        var types = new List<INamedTypeSymbol>();
        void Walk(INamespaceSymbol ns)
        {
            foreach (var type in ns.GetTypeMembers().Where(t => !t.IsImplicitlyDeclared && Shown(t) && t.Locations.Any(l => l.IsInSource && project.GetDocument(l.SourceTree!) is { } d && !IsGenerated(d))))
            {
                types.Add(type);
            }

            foreach (var inner in ns.GetNamespaceMembers())
            {
                Walk(inner);
            }
        }

        Walk(compilation.Assembly.GlobalNamespace);
        return [.. types.OrderBy(FullName, StringComparer.OrdinalIgnoreCase)];
    }

    private static bool IsGenerated(Document document) =>
        document.FilePath is { } path && (path.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".g.vb", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".designer.cs", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".designer.vb", StringComparison.OrdinalIgnoreCase)
            || path.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));

    /// <summary>A type a diagram shows: not one the compiler names (top-level statements' <c>Program</c> is one it writes).</summary>
    private static bool Shown(INamedTypeSymbol type) => !type.Name.StartsWith('<') && type.CanBeReferencedByName;

    // Visual Basic's syntax is named only in methods of its own (VisualBasicPart: the workload may not be here).
    private static bool IsTypeDeclaration(SyntaxNode node) => node.Language == LanguageNames.VisualBasic
        ? IsVisualBasicTypeDeclaration(node)
        : node is CSSyntax.BaseTypeDeclarationSyntax or CSSyntax.DelegateDeclarationSyntax;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool IsVisualBasicTypeDeclaration(SyntaxNode node) => node is VBSyntax.TypeBlockSyntax or VBSyntax.EnumBlockSyntax or VBSyntax.DelegateStatementSyntax;

    private static bool IsMemberBody(SyntaxNode node) => node.Language == LanguageNames.VisualBasic
        ? IsVisualBasicMemberBody(node)
        : node is CSSyntax.BlockSyntax or CSSyntax.ArrowExpressionClauseSyntax;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool IsVisualBasicMemberBody(SyntaxNode node) => node is VBSyntax.MethodBlockBaseSyntax;

    // ------------------------------------------------------------------ describing a type

    public static async Task<ClassDiagramType> DescribeAsync(Solution solution, INamedTypeSymbol type, CancellationToken cancellationToken)
    {
        var source = type.Locations.FirstOrDefault(l => l.IsInSource && solution.GetDocument(l.SourceTree!) is { } d && !IsGenerated(d))
            ?? type.Locations.FirstOrDefault(l => l.IsInSource);
        var document = source?.SourceTree is { } tree ? solution.GetDocument(tree) : null;
        var language = (document?.Project.Language ?? type.Language) == LanguageNames.VisualBasic ? "Visual Basic" : "C#";
        var (uri, range) = await PlaceAsync(source, cancellationToken).ConfigureAwait(false);
        var project = document?.Project.FilePath;
        var fileName = project is not null && document?.FilePath is { } file ? Path.GetRelativePath(Path.GetDirectoryName(project)!, file).Replace('/', '\\') : null;

        var members = new List<ClassDiagramMember>();
        foreach (var member in type.GetMembers())
        {
            if (await MemberAsync(solution, type, member, cancellationToken).ConfigureAwait(false) is { } shown)
            {
                members.Add(shown);
            }
        }

        string? signature = null;
        if (type.DelegateInvokeMethod is { } invoke)
        {
            signature = "(" + string.Join(", ", invoke.Parameters.Select(p => p.ToDisplayString(s_parameter))) + ")" + (invoke.ReturnsVoid ? string.Empty : " : " + invoke.ReturnType.ToDisplayString(s_type));
        }

        return new ClassDiagramType(
            FullName(type),
            type.ToDisplayString(s_label),
            type.TypeKind switch
            {
                TypeKind.Interface => "Interface",
                TypeKind.Struct => "Struct",
                TypeKind.Enum => "Enum",
                TypeKind.Delegate => "Delegate",
                _ => "Class",
            },
            Keyword(type),
            AccessibilityName(type.DeclaredAccessibility),
            type.TypeKind == TypeKind.Class && type.BaseType is { SpecialType: not SpecialType.System_Object } baseType ? FullName(baseType.OriginalDefinition) : null,
            [.. type.Interfaces.Select(i => FullName(i.OriginalDefinition))],
            [.. members],
            uri,
            range,
            project,
            fileName,
            language,
            source is not null,
            Summary(type),
            signature);
    }

    /// <summary>What the shape's header says the type is; the shell words it in the type's language.</summary>
    private static string Keyword(INamedTypeSymbol type) => type.TypeKind switch
    {
        TypeKind.Interface => "interface",
        TypeKind.Enum => "enum",
        TypeKind.Delegate => "delegate",
        TypeKind.Struct => type.IsRecord ? "recordStruct" : "struct",
        TypeKind.Module => "module",
        _ when type.IsRecord => type.IsAbstract ? "abstractRecord" : "record",
        _ when type.IsStatic => "staticClass",
        _ when type.IsAbstract => "abstractClass",
        _ when type.IsSealed => "sealedClass",
        _ => "class",
    };

    private static async Task<ClassDiagramMember?> MemberAsync(Solution solution, INamedTypeSymbol type, ISymbol member, CancellationToken cancellationToken)
    {
        if (member.IsImplicitlyDeclared || member is INamedTypeSymbol { Name: [] or ['<', ..] })
        {
            return null;
        }

        string kind;
        var typeText = string.Empty;
        var parameters = string.Empty;
        ITypeSymbol? held = null;
        var name = member.Name;
        switch (member)
        {
            case IFieldSymbol { AssociatedSymbol: not null }:
                return null;
            case IFieldSymbol field when type.TypeKind == TypeKind.Enum:
                kind = "Value";
                typeText = field.HasConstantValue && field.ConstantValue is { } value ? Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty : string.Empty;
                break;
            case IFieldSymbol field:
                kind = "Field";
                typeText = field.Type.ToDisplayString(s_type);
                held = field.Type;
                break;
            case IPropertySymbol property:
                kind = "Property";
                typeText = property.Type.ToDisplayString(s_type);
                held = property.Type;
                if (property.IsIndexer)
                {
                    name = type.Language == LanguageNames.VisualBasic ? property.Name : "this";
                    parameters = string.Join(", ", property.Parameters.Select(p => p.ToDisplayString(s_parameter)));
                }

                break;
            case IEventSymbol @event:
                kind = "Event";
                typeText = @event.Type.ToDisplayString(s_type);
                break;
            case IMethodSymbol method:
                switch (method.MethodKind)
                {
                    case MethodKind.Constructor or MethodKind.StaticConstructor:
                        kind = "Constructor";
                        name = type.Name;
                        break;
                    case MethodKind.Destructor:
                        kind = "Destructor";
                        name = type.Language == LanguageNames.VisualBasic ? "Finalize" : "~" + type.Name;
                        break;
                    case MethodKind.UserDefinedOperator or MethodKind.Conversion:
                        kind = "Operator";
                        break;
                    case MethodKind.Ordinary:
                        kind = "Method";
                        break;
                    default:
                        return null;
                }

                typeText = method.ReturnsVoid || kind is "Constructor" or "Destructor" ? string.Empty : method.ReturnType.ToDisplayString(s_type);
                parameters = string.Join(", ", method.Parameters.Select(p => p.ToDisplayString(s_parameter)));
                break;
            case INamedTypeSymbol nested:
                kind = "NestedType";
                name = nested.ToDisplayString(s_label);
                break;
            default:
                return null;
        }

        var (uri, range) = await PlaceAsync(member.Locations.FirstOrDefault(l => l.IsInSource), cancellationToken).ConfigureAwait(false);
        string? association = null;
        string? collectionItem = null;
        if (held is not null)
        {
            if (IsSolutionType(solution, held))
            {
                association = FullName(((INamedTypeSymbol)held).OriginalDefinition);
            }
            else if (ItemType(held) is { } item && IsSolutionType(solution, item))
            {
                collectionItem = FullName(((INamedTypeSymbol)item).OriginalDefinition);
            }
        }

        return new ClassDiagramMember(
            member.GetDocumentationCommentId() ?? member.Name,
            name,
            kind,
            typeText,
            parameters,
            AccessibilityName(member.DeclaredAccessibility),
            member.IsStatic && type.TypeKind != TypeKind.Module,
            member.IsAbstract && type.TypeKind != TypeKind.Interface,
            Summary(member),
            association,
            collectionItem,
            uri,
            range);
    }

    private static bool IsSolutionType(Solution solution, ITypeSymbol type) =>
        type is INamedTypeSymbol { SpecialType: SpecialType.None, TypeKind: not TypeKind.Error } named && named.OriginalDefinition.Locations.Any(l => l.IsInSource && solution.GetDocument(l.SourceTree!) is not null);

    /// <summary>The item type of an array or a collection (one of the generic <c>IEnumerable&lt;T&gt;</c> it is), or null; never a string's characters.</summary>
    private static ITypeSymbol? ItemType(ITypeSymbol type) => type switch
    {
        IArrayTypeSymbol array => array.ElementType,
        { SpecialType: SpecialType.System_String } => null,
        INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Collections_Generic_IEnumerable_T } enumerable => enumerable.TypeArguments[0],
        _ => type.AllInterfaces.FirstOrDefault(i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T)?.TypeArguments[0],
    };

    private static async Task<(string? Uri, Protocol.Range? Range)> PlaceAsync(Microsoft.CodeAnalysis.Location? location, CancellationToken cancellationToken)
    {
        if (location?.SourceTree is not { FilePath: { Length: > 0 } path } tree)
        {
            return (null, null);
        }

        var text = await tree.GetTextAsync(cancellationToken).ConfigureAwait(false);
        return (DocumentUris.FromPath(path), Positions.ToRange(text, location.SourceSpan));
    }

    private static string? Summary(ISymbol symbol)
    {
        if (symbol.GetDocumentationCommentXml() is not { Length: > 0 } xml)
        {
            return null;
        }

        try
        {
            var summary = XElement.Parse(xml).Element("summary");
            if (summary is null)
            {
                return null;
            }

            var text = string.Concat(summary.Nodes().Select(n => n switch
            {
                XText t => t.Value,
                XElement { Name.LocalName: "see" or "seealso" } e => (e.Attribute("cref")?.Value is { } cref ? CrefName(cref) : e.Attribute("langword")?.Value) ?? e.Value,
                XElement e => e.Value,
                _ => string.Empty,
            }));
            return string.Join(' ', text.Split((char[])[' ', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries));
        }
        catch (System.Xml.XmlException)
        {
            return null;
        }
    }

    /// <summary>A <c>cref</c>'s name as a summary reads: <c>M:App.Shapes.IShape.Area(System.Int32)</c> is <c>Area</c>.</summary>
    private static string CrefName(string cref)
    {
        var name = cref[(cref.IndexOf(':', StringComparison.Ordinal) + 1)..];
        var paren = name.IndexOf('(', StringComparison.Ordinal);
        if (paren >= 0)
        {
            name = name[..paren];
        }

        return name[(name.LastIndexOf('.') + 1)..].Split('`')[0];
    }

    /// <summary>An accessibility as the protocol writes it (C#'s words; the shell words it in the type's language).</summary>
    public static string AccessibilityName(Accessibility accessibility) => accessibility switch
    {
        Accessibility.Public => "public",
        Accessibility.Internal => "internal",
        Accessibility.Protected => "protected",
        Accessibility.ProtectedOrInternal => "protected internal",
        Accessibility.ProtectedAndInternal => "private protected",
        Accessibility.Private => "private",
        _ => string.Empty,
    };

    public static Accessibility? ParseAccessibility(string? name) => name switch
    {
        "public" => Accessibility.Public,
        "internal" => Accessibility.Internal,
        "protected" => Accessibility.Protected,
        "protected internal" => Accessibility.ProtectedOrInternal,
        "private protected" => Accessibility.ProtectedAndInternal,
        "private" => Accessibility.Private,
        _ => null,
    };

    /// <summary>Whether <paramref name="name"/> is an identifier in <paramref name="language"/> (a keyword isn't, unless escaped).</summary>
    public static bool IsIdentifier(string language, string name) => language == LanguageNames.VisualBasic
        ? IsVisualBasicIdentifier(name)
        : CS.SyntaxFacts.IsValidIdentifier(name) && CS.SyntaxFacts.GetKeywordKind(name) == CS.SyntaxKind.None;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool IsVisualBasicIdentifier(string name) => VB.SyntaxFacts.IsValidIdentifier(name) && VB.SyntaxFacts.GetKeywordKind(name) == VB.SyntaxKind.None;

    /// <summary>A type as typed, parsed in <paramref name="language"/>; null when it isn't one.</summary>
    public static SyntaxNode? ParseType(string language, string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var parsed = language == LanguageNames.VisualBasic ? ParseVisualBasicType(text.Trim()) : CS.SyntaxFactory.ParseTypeName(text.Trim());
        return parsed.ContainsDiagnostics || parsed.FullSpan.Length != text.Trim().Length ? null : parsed;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1859", Justification = "A Visual Basic type in its signature would be loaded by its C# callers (VisualBasicPart).")]
    private static SyntaxNode ParseVisualBasicType(string text) => VB.SyntaxFactory.ParseTypeName(text);

    internal static SourceText? TextOf(SyntaxTree tree) => tree.TryGetText(out var text) ? text : null;
}

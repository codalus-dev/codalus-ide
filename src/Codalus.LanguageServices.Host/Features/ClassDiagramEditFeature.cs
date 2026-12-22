using System.Runtime.CompilerServices;
using System.Net;
using System.Text;
using Codalus.LanguageServices.Protocol;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Editing;
using Microsoft.CodeAnalysis.Formatting;
using Microsoft.CodeAnalysis.Rename;
using Microsoft.CodeAnalysis.Simplification;
using Microsoft.CodeAnalysis.Text;
using CS = Microsoft.CodeAnalysis.CSharp;
using CSSyntax = Microsoft.CodeAnalysis.CSharp.Syntax;
using VB = Microsoft.CodeAnalysis.VisualBasic;
using VBSyntax = Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace Codalus.LanguageServices.Host.Features;

/// <summary>
/// <c>codalus/classDiagramEdit</c> (M78c, ADR 0142): the class diagram's edits, made to the code with Roslyn's
/// <see cref="SyntaxGenerator"/>, which writes C# and Visual Basic alike, and <see cref="Renamer"/>; only parsing a typed
/// type, a summary's comment, a record and a file-scoped namespace are each language's own. The answer is the
/// <see cref="WorkspaceEdit"/> between the solution and the changed one, the changed code formatted as a code fix's is,
/// or why the edit can't be made, in words for the user.
/// </summary>
internal static class ClassDiagramEditFeature
{
    public static async Task<ClassDiagramEditResult> RunAsync(Solution solution, ClassDiagramEditParams p, Func<string, int?> versionOf, CancellationToken cancellationToken)
    {
        try
        {
            var (changed, result) = p.Edit switch
            {
                ClassDiagramEditParams.AddMember => await AddMemberAsync(solution, p, cancellationToken).ConfigureAwait(false),
                ClassDiagramEditParams.Rename => await RenameAsync(solution, p, cancellationToken).ConfigureAwait(false),
                ClassDiagramEditParams.SetType => await SetTypeAsync(solution, p, cancellationToken).ConfigureAwait(false),
                ClassDiagramEditParams.SetAccessibility => await SetAccessibilityAsync(solution, p, cancellationToken).ConfigureAwait(false),
                ClassDiagramEditParams.SetSummary => await SetSummaryAsync(solution, p, cancellationToken).ConfigureAwait(false),
                ClassDiagramEditParams.Delete => await DeleteAsync(solution, p, cancellationToken).ConfigureAwait(false),
                ClassDiagramEditParams.SetBase => await SetBaseAsync(solution, p, cancellationToken).ConfigureAwait(false),
                ClassDiagramEditParams.AddInterface => await AddInterfaceAsync(solution, p, cancellationToken).ConfigureAwait(false),
                ClassDiagramEditParams.RemoveInterface => await RemoveInterfaceAsync(solution, p, cancellationToken).ConfigureAwait(false),
                ClassDiagramEditParams.NewType => await NewTypeAsync(solution, p, cancellationToken).ConfigureAwait(false),
                _ => throw new EditException($"The edit {p.Edit} isn't one the class diagram makes."),
            };

            if (ReferenceEquals(changed, solution))
            {
                return new ClassDiagramEditResult(null, null, result);
            }

            changed = await FormattingFeature.FormatChangesAsync(solution, changed, p.Options, cancellationToken).ConfigureAwait(false);
            return new ClassDiagramEditResult(await WorkspaceEdits.ComputeAsync(solution, changed, versionOf, cancellationToken).ConfigureAwait(false), null, result);
        }
        catch (EditException ex)
        {
            return new ClassDiagramEditResult(null, ex.Message, null);
        }
    }

    /// <summary>Why an edit can't be made, for the user.</summary>
    private sealed class EditException(string message) : Exception(message);

    // ------------------------------------------------------------------ finding what's edited

    private static async Task<INamedTypeSymbol> TypeAsync(Solution solution, string? name, CancellationToken cancellationToken)
    {
        if (name is null || await ClassDiagramFeature.ResolveAsync(solution, name, cancellationToken).ConfigureAwait(false) is not { } type)
        {
            throw new EditException($"The type {name} isn't in the solution any more.");
        }

        if (!type.Locations.Any(l => l.IsInSource && solution.GetDocument(l.SourceTree!) is not null))
        {
            throw new EditException($"{type.Name} is only in a referenced assembly: its code can't be changed here.");
        }

        return type;
    }

    private static async Task<ISymbol> MemberAsync(Solution solution, string? typeName, string? id, CancellationToken cancellationToken)
    {
        var type = await TypeAsync(solution, typeName, cancellationToken).ConfigureAwait(false);
        return type.GetMembers().FirstOrDefault(m => string.Equals(m.GetDocumentationCommentId(), id, StringComparison.Ordinal))
            ?? throw new EditException("The member isn't in the code any more: the diagram will show it as it is now.");
    }

    /// <summary>The symbol an edit is about: the member named by <see cref="ClassDiagramEditParams.MemberId"/>, else the type.</summary>
    private static async Task<ISymbol> SymbolAsync(Solution solution, ClassDiagramEditParams p, CancellationToken cancellationToken) =>
        p.MemberId is { Length: > 0 }
            ? await MemberAsync(solution, p.TypeName, p.MemberId, cancellationToken).ConfigureAwait(false)
            : await TypeAsync(solution, p.TypeName, cancellationToken).ConfigureAwait(false);

    /// <summary>The symbol's declarations in source, each with its document (a partial type's are several).</summary>
    private static async Task<List<(Document Document, SyntaxNode Declaration)>> DeclarationsAsync(Solution solution, ISymbol symbol, CancellationToken cancellationToken)
    {
        var found = new List<(Document, SyntaxNode)>();
        foreach (var reference in symbol.DeclaringSyntaxReferences)
        {
            if (solution.GetDocument(reference.SyntaxTree) is not { } document)
            {
                continue;
            }

            var node = await reference.GetSyntaxAsync(cancellationToken).ConfigureAwait(false);
            var generator = SyntaxGenerator.GetGenerator(document);
            found.Add((document, generator.GetDeclaration(node) ?? node));
        }

        return found.Count > 0 ? found : throw new EditException($"{symbol.Name} has no code in the solution to change.");
    }

    /// <summary>The declaration of the type that new members go to: the one in the file named after it, else the first.</summary>
    private static async Task<(Document Document, SyntaxNode Declaration)> MainDeclarationAsync(Solution solution, INamedTypeSymbol type, CancellationToken cancellationToken)
    {
        var declarations = await DeclarationsAsync(solution, type, cancellationToken).ConfigureAwait(false);
        return declarations.FirstOrDefault(d => string.Equals(Path.GetFileNameWithoutExtension(d.Document.FilePath), type.Name, StringComparison.OrdinalIgnoreCase))
            is { Document: not null } named ? named : declarations[0];
    }

    private static async Task<Solution> ReplaceAsync(Document document, SyntaxNode old, SyntaxNode replacement, CancellationToken cancellationToken)
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false) ?? throw new EditException("The file can't be read.");
        return document.WithSyntaxRoot(root.ReplaceNode(old, replacement)).Project.Solution;
    }

    private static string Language(Document document) => document.Project.Language;

    private static string LanguageName(string language) => language == LanguageNames.VisualBasic ? "Visual Basic" : "C#";

    private static void CheckName(string language, string? name)
    {
        if (name is null || !ClassDiagramFeature.IsIdentifier(language, name))
        {
            throw new EditException($"{name} isn't a name {LanguageName(language)} allows.");
        }
    }

    private static SyntaxNode Type(string language, string? text)
    {
        var type = ClassDiagramFeature.ParseType(language, text ?? string.Empty) ?? throw new EditException($"{text} isn't a type in {LanguageName(language)}.");
        return type.WithTrailingTrivia(language == LanguageNames.VisualBasic ? VisualBasicEdits.ElasticSpace() : CS.SyntaxFactory.ElasticSpace)
            .WithAdditionalAnnotations(Simplifier.Annotation, Formatter.Annotation);
    }

    // ------------------------------------------------------------------ the edits

    private static async Task<(Solution, string?)> AddMemberAsync(Solution solution, ClassDiagramEditParams p, CancellationToken cancellationToken)
    {
        var type = await TypeAsync(solution, p.TypeName, cancellationToken).ConfigureAwait(false);
        var (document, declaration) = await MainDeclarationAsync(solution, type, cancellationToken).ConfigureAwait(false);
        var language = Language(document);
        var generator = SyntaxGenerator.GetGenerator(document);
        var kind = p.Kind ?? "Method";
        var name = kind == "Constructor" ? type.Name : p.Name;
        CheckName(language, name);
        if (kind != "Constructor" && type.GetMembers(name!).Any(m => !m.IsImplicitlyDeclared && (kind != "Method" || m is not IMethodSymbol)))
        {
            throw new EditException($"{type.Name} already has a member named {name}.");
        }

        var vb = language == LanguageNames.VisualBasic;
        var accessibility = ClassDiagramFeature.ParseAccessibility(p.Accessibility)
            ?? (kind == "Field" ? Accessibility.Private : Accessibility.Public);
        SyntaxNode NotImplemented() => generator.ThrowStatement(generator.ObjectCreationExpression(generator.DottedName("System.NotImplementedException")).WithAdditionalAnnotations(Simplifier.Annotation));
        var typeText = p.Type is { Length: > 0 } ? p.Type : kind == "Event" ? "System.EventHandler" : null;
        if (!vb && kind is "Property" or "Field" or "Event" && typeText is { Length: > 0 } && !typeText.EndsWith('?')
            && await IsNullableReferenceAsync(document, declaration, typeText, cancellationToken).ConfigureAwait(false))
        {
            // A new property, field or event the designer adds must add no warning: with nullable reference types on, one of a
            // reference type can hold null (CS8618 otherwise; QA: an Association added `IShape IShape { get; set; }`).
            typeText += "?";
        }

        SyntaxNode TypeOr(string fallback) => Type(language, typeText is { Length: > 0 } t ? t : fallback);
        var member = kind switch
        {
            "Method" => generator.MethodDeclaration(name!, returnType: p.Type is { Length: > 0 } and not ("void" or "Void") ? Type(language, p.Type) : null, accessibility: accessibility, statements: [NotImplemented()]),
            "Property" => AutoProperty(language, generator, name!, TypeOr(vb ? "Integer" : "int"), accessibility),
            "Field" => generator.FieldDeclaration(name!, TypeOr(vb ? "Integer" : "int"), accessibility),
            "Event" => generator.EventDeclaration(name!, TypeOr("System.EventHandler"), accessibility),
            "Constructor" => generator.ConstructorDeclaration(type.Name, accessibility: accessibility),
            "Value" when type.TypeKind == TypeKind.Enum => generator.EnumMember(name!),
            _ => throw new EditException($"A {kind} can't be added to {type.Name}."),
        };

        if (generator.GetMembers(declaration).Count > 0 && kind != "Value")
        {
            // A blank line from the member before it, as code is written (the formatter keeps members as they come).
            var text = await document.GetTextAsync(cancellationToken).ConfigureAwait(false);
            var newLine = text.ToString().Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            member = member.WithLeadingTrivia(member.GetLeadingTrivia().Insert(0, vb ? VisualBasicEdits.EndOfLine(newLine) : CS.SyntaxFactory.EndOfLine(newLine)));
        }

        var changed = await ReplaceAsync(document, declaration, generator.AddMembers(declaration, member.WithAdditionalAnnotations(Formatter.Annotation)), cancellationToken).ConfigureAwait(false);
        changed = await SimplifyAsync(changed, document.Id, cancellationToken).ConfigureAwait(false);

        var after = await ClassDiagramFeature.ResolveAsync(changed, ClassDiagramFeature.FullName(type), cancellationToken).ConfigureAwait(false);
        var added = after?.GetMembers(kind == "Constructor" ? ".ctor" : name!).Where(m => !m.IsImplicitlyDeclared).LastOrDefault();
        return (changed, added?.GetDocumentationCommentId());
    }

    /// <summary>Whether <paramref name="typeText"/> names a reference type where nullable annotations are on (C#).</summary>
    private static async Task<bool> IsNullableReferenceAsync(Document document, SyntaxNode declaration, string typeText, CancellationToken cancellationToken)
    {
        if (ClassDiagramFeature.ParseType(LanguageNames.CSharp, typeText) is not CSSyntax.TypeSyntax syntax
            || await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false) is not { } model)
        {
            return false;
        }

        var position = declaration is CSSyntax.TypeDeclarationSyntax { OpenBraceToken.IsMissing: false } typeDeclaration
            ? typeDeclaration.OpenBraceToken.Span.End
            : declaration.SpanStart;
        if (!model.GetNullableContext(position).AnnotationsEnabled())
        {
            return false;
        }

        var bound = model.GetSpeculativeTypeInfo(position, syntax, SpeculativeBindingOption.BindAsTypeOrNamespace).Type;
        return bound is { IsReferenceType: true } and not ITypeParameterSymbol;
    }

    /// <summary>An auto-implemented property (<c>{ get; set; }</c>; Visual Basic's <c>Property X As T</c>).</summary>
    private static SyntaxNode AutoProperty(string language, SyntaxGenerator generator, string name, SyntaxNode type, Accessibility accessibility)
    {
        if (language == LanguageNames.VisualBasic)
        {
            return generator.WithAccessibility(VisualBasicEdits.AutoProperty(name, type), accessibility);
        }

        var property = CS.SyntaxFactory.PropertyDeclaration((CSSyntax.TypeSyntax)type, name)
            .WithAccessorList(CS.SyntaxFactory.AccessorList(CS.SyntaxFactory.List([
                CS.SyntaxFactory.AccessorDeclaration(CS.SyntaxKind.GetAccessorDeclaration).WithSemicolonToken(CS.SyntaxFactory.Token(CS.SyntaxKind.SemicolonToken)),
                CS.SyntaxFactory.AccessorDeclaration(CS.SyntaxKind.SetAccessorDeclaration).WithSemicolonToken(CS.SyntaxFactory.Token(CS.SyntaxKind.SemicolonToken)),
            ])));
        return generator.WithAccessibility(property, accessibility);
    }

    private static async Task<Solution> SimplifyAsync(Solution solution, DocumentId id, CancellationToken cancellationToken)
    {
        var document = solution.GetDocument(id)!;
        document = await ImportAdder.AddImportsAsync(document, Simplifier.AddImportsAnnotation, cancellationToken: cancellationToken).ConfigureAwait(false);
        document = await Simplifier.ReduceAsync(document, Simplifier.Annotation, cancellationToken: cancellationToken).ConfigureAwait(false);
        document = await Formatter.FormatAsync(document, Formatter.Annotation, cancellationToken: cancellationToken).ConfigureAwait(false);
        return document.Project.Solution;
    }

    private static async Task<(Solution, string?)> RenameAsync(Solution solution, ClassDiagramEditParams p, CancellationToken cancellationToken)
    {
        var symbol = await SymbolAsync(solution, p, cancellationToken).ConfigureAwait(false);
        if (symbol is IMethodSymbol { MethodKind: MethodKind.Constructor or MethodKind.StaticConstructor or MethodKind.Destructor })
        {
            throw new EditException("A constructor is named after its type: rename the type.");
        }

        CheckName(symbol.Language, p.Name);
        if (string.Equals(symbol.Name, p.Name, StringComparison.Ordinal))
        {
            return (solution, symbol is INamedTypeSymbol same ? ClassDiagramFeature.FullName(same) : symbol.GetDocumentationCommentId());
        }

        var container = symbol.ContainingType;
        if (container is not null && container.GetMembers(p.Name!).Any(m => !m.IsImplicitlyDeclared && !(m is IMethodSymbol && symbol is IMethodSymbol)))
        {
            throw new EditException($"{container.Name} already has a member named {p.Name}.");
        }

        // A type's file follows it only when it's named after it (Circle.cs, not Shapes.cs), as in the classic IDE.
        var renameFile = symbol is INamedTypeSymbol named && named.DeclaringSyntaxReferences.Any(r => string.Equals(Path.GetFileNameWithoutExtension(r.SyntaxTree.FilePath), named.Name, StringComparison.OrdinalIgnoreCase));
        var changed = await Renamer.RenameSymbolAsync(solution, symbol, new SymbolRenameOptions(RenameFile: renameFile), p.Name!, cancellationToken).ConfigureAwait(false);
        if (symbol is INamedTypeSymbol type)
        {
            var renamed = ClassDiagramFeature.FullName(type);
            var cut = renamed.LastIndexOf(type.Name, StringComparison.Ordinal);
            return (changed, renamed[..cut] + p.Name + renamed[(cut + type.Name.Length)..]);
        }

        var owner = await ClassDiagramFeature.ResolveAsync(changed, ClassDiagramFeature.FullName(container!), cancellationToken).ConfigureAwait(false);
        return (changed, owner?.GetMembers(p.Name!).FirstOrDefault(m => m.Kind == symbol.Kind)?.GetDocumentationCommentId());
    }

    private static async Task<(Solution, string?)> SetTypeAsync(Solution solution, ClassDiagramEditParams p, CancellationToken cancellationToken)
    {
        var symbol = await MemberAsync(solution, p.TypeName, p.MemberId, cancellationToken).ConfigureAwait(false);
        if (symbol is not (IFieldSymbol or IPropertySymbol or IEventSymbol or IMethodSymbol { MethodKind: MethodKind.Ordinary }))
        {
            throw new EditException($"{symbol.Name} has no type to change.");
        }

        var changed = solution;
        foreach (var (document, declaration) in await DeclarationsAsync(solution, symbol, cancellationToken).ConfigureAwait(false))
        {
            var current = changed.GetDocument(document.Id)!;
            var generator = SyntaxGenerator.GetGenerator(current);
            var node = (await current.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false))!.FindNode(declaration.Span, getInnermostNodeForTie: false);
            node = generator.GetDeclaration(node) ?? node;
            var language = Language(current);
            var type = symbol is IMethodSymbol && p.Type is null or "" or "void" or "Void" ? null : Type(language, p.Type);
            SyntaxNode replacement;
            if (type is null)
            {
                // A method that returns nothing: C#'s void; in Visual Basic a Sub.
                replacement = language == LanguageNames.VisualBasic
                    ? VisualBasicEdits.AsSub(node)
                    : generator.WithType(node, CS.SyntaxFactory.PredefinedType(CS.SyntaxFactory.Token(CS.SyntaxKind.VoidKeyword)).WithTrailingTrivia(CS.SyntaxFactory.ElasticSpace));
            }
            else
            {
                replacement = generator.WithType(node, type).WithAdditionalAnnotations(Formatter.Annotation);
            }

            changed = await ReplaceAsync(current, node, replacement.WithAdditionalAnnotations(Formatter.Annotation), cancellationToken).ConfigureAwait(false);
            changed = await SimplifyAsync(changed, document.Id, cancellationToken).ConfigureAwait(false);
        }

        var owner = await ClassDiagramFeature.ResolveAsync(changed, ClassDiagramFeature.FullName(symbol.ContainingType), cancellationToken).ConfigureAwait(false);
        return (changed, owner?.GetMembers(symbol.Name).FirstOrDefault(m => m.Kind == symbol.Kind)?.GetDocumentationCommentId());
    }

    private static async Task<(Solution, string?)> SetAccessibilityAsync(Solution solution, ClassDiagramEditParams p, CancellationToken cancellationToken)
    {
        var symbol = await SymbolAsync(solution, p, cancellationToken).ConfigureAwait(false);
        var accessibility = ClassDiagramFeature.ParseAccessibility(p.Accessibility) ?? throw new EditException($"{p.Accessibility} isn't an access level.");
        if (symbol.ContainingType is { TypeKind: TypeKind.Interface or TypeKind.Enum })
        {
            throw new EditException($"The members of {symbol.ContainingType.Name} have its access level.");
        }

        var changed = solution;
        var first = true;
        foreach (var (document, declaration) in await DeclarationsAsync(solution, symbol, cancellationToken).ConfigureAwait(false))
        {
            var current = changed.GetDocument(document.Id)!;
            var generator = SyntaxGenerator.GetGenerator(current);
            var node = (await current.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false))!.FindNode(declaration.Span, getInnermostNodeForTie: false);
            node = generator.GetDeclaration(node) ?? node;

            // A partial type's other parts change only where they say an access level.
            if (first || generator.GetAccessibility(node) != Accessibility.NotApplicable)
            {
                changed = await ReplaceAsync(current, node, generator.WithAccessibility(node, accessibility).WithAdditionalAnnotations(Formatter.Annotation), cancellationToken).ConfigureAwait(false);
                changed = await SimplifyAsync(changed, document.Id, cancellationToken).ConfigureAwait(false);
            }

            first = false;
        }

        return (changed, symbol is INamedTypeSymbol type ? ClassDiagramFeature.FullName(type) : symbol.GetDocumentationCommentId());
    }

    private static async Task<(Solution, string?)> SetSummaryAsync(Solution solution, ClassDiagramEditParams p, CancellationToken cancellationToken)
    {
        var symbol = await SymbolAsync(solution, p, cancellationToken).ConfigureAwait(false);
        var (document, declaration) = (await DeclarationsAsync(solution, symbol, cancellationToken).ConfigureAwait(false))[0];
        var text = await document.GetTextAsync(cancellationToken).ConfigureAwait(false);
        var vb = Language(document) == LanguageNames.VisualBasic;
        var prefix = vb ? "'''" : "///";

        // The doc comment's lines, and the line the declaration (its attributes first) starts on.
        var firstToken = declaration.GetFirstToken();
        var comment = firstToken.LeadingTrivia.FirstOrDefault(t => t.HasStructure && t.RawKind == (vb ? VisualBasicEdits.DocumentationCommentKind() : (int)CS.SyntaxKind.SingleLineDocumentationCommentTrivia));
        var declarationLine = text.Lines.GetLineFromPosition(firstToken.SpanStart);
        var indent = declarationLine.ToString()[..(firstToken.SpanStart - declarationLine.Start)];
        var newline = declarationLine.EndIncludingLineBreak > declarationLine.End ? text.ToString(TextSpan.FromBounds(declarationLine.End, declarationLine.EndIncludingLineBreak)) : Environment.NewLine;
        var summary = (p.Text ?? string.Empty).Trim();
        var lines = new StringBuilder();
        if (summary.Length > 0)
        {
            lines.Append(indent).Append(prefix).Append(" <summary>").Append(newline);
            foreach (var line in summary.Split('\n').Select(l => l.TrimEnd('\r')))
            {
                lines.Append(indent).Append(prefix).Append(' ').Append(WebUtility.HtmlEncode(line).Replace("&#39;", "'", StringComparison.Ordinal).Replace("&quot;", "\"", StringComparison.Ordinal)).Append(newline);
            }

            lines.Append(indent).Append(prefix).Append(" </summary>").Append(newline);
        }

        TextChange change;
        if (comment.RawKind != 0)
        {
            // The <summary> element's lines are replaced; the comment's other elements stay.
            var first = text.Lines.GetLineFromPosition(comment.FullSpan.Start).LineNumber;
            var last = text.Lines.GetLineFromPosition(Math.Max(comment.FullSpan.Start, comment.FullSpan.End - 1)).LineNumber;
            int? open = null;
            int? close = null;
            for (var i = first; i <= last; i++)
            {
                var content = text.Lines[i].ToString();
                if (open is null && content.Contains("<summary", StringComparison.Ordinal))
                {
                    open = i;
                }

                if (open is not null && content.Contains("</summary>", StringComparison.Ordinal))
                {
                    close = i;
                    break;
                }
            }

            change = open is { } o && close is { } c
                ? new TextChange(TextSpan.FromBounds(text.Lines[o].Start, text.Lines[c].EndIncludingLineBreak), lines.ToString())
                : new TextChange(new TextSpan(text.Lines[first].Start, 0), lines.ToString());
        }
        else
        {
            change = new TextChange(new TextSpan(declarationLine.Start, 0), lines.ToString());
        }

        return (document.WithText(text.WithChanges(change)).Project.Solution, symbol is INamedTypeSymbol type ? ClassDiagramFeature.FullName(type) : symbol.GetDocumentationCommentId());
    }

    private static async Task<(Solution, string?)> DeleteAsync(Solution solution, ClassDiagramEditParams p, CancellationToken cancellationToken)
    {
        var symbol = await SymbolAsync(solution, p, cancellationToken).ConfigureAwait(false);
        var changed = solution;
        foreach (var group in (await DeclarationsAsync(solution, symbol, cancellationToken).ConfigureAwait(false)).GroupBy(d => d.Document.Id))
        {
            var document = changed.GetDocument(group.Key)!;
            var generator = SyntaxGenerator.GetGenerator(document);
            var root = (await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false))!;
            var nodes = group.Select(d => root.FindNode(d.Declaration.Span, getInnermostNodeForTie: false)).Select(n => generator.GetDeclaration(n) ?? n).ToList();
            var newRoot = generator.RemoveNodes(root, nodes);

            // A file left with no type at all (only its imports and an empty namespace) goes too.
            if (symbol is INamedTypeSymbol && !newRoot.DescendantNodes().Any(n => n.Language == LanguageNames.VisualBasic
                    ? VisualBasicEdits.IsFileContent(n)
                    : n is CSSyntax.MemberDeclarationSyntax and not CSSyntax.BaseNamespaceDeclarationSyntax))
            {
                changed = changed.RemoveDocument(document.Id);
                continue;
            }

            changed = document.WithSyntaxRoot(newRoot).Project.Solution;
        }

        return (changed, null);
    }

    private static async Task<(Solution, string?)> SetBaseAsync(Solution solution, ClassDiagramEditParams p, CancellationToken cancellationToken)
    {
        var type = await TypeAsync(solution, p.TypeName, cancellationToken).ConfigureAwait(false);
        if (type.TypeKind != TypeKind.Class)
        {
            throw new EditException($"Only a class has a base class; {type.Name} can implement interfaces.");
        }

        INamedTypeSymbol? newBase = null;
        if (p.Type is { Length: > 0 } baseName)
        {
            newBase = await ClassDiagramFeature.ResolveAsync(solution, baseName, cancellationToken).ConfigureAwait(false) ?? throw new EditException($"The type {baseName} isn't in the solution.");
            if (newBase.TypeKind == TypeKind.Interface)
            {
                return await AddInterfaceAsync(solution, p, cancellationToken).ConfigureAwait(false);
            }

            if (newBase.TypeKind != TypeKind.Class || newBase.IsSealed || newBase.IsStatic)
            {
                throw new EditException($"{type.Name} can't inherit from {newBase.Name}: only a class that isn't sealed or static can be a base class.");
            }

            for (var t = newBase; t is not null; t = t.BaseType)
            {
                if (SymbolEqualityComparer.Default.Equals(t.OriginalDefinition, type.OriginalDefinition))
                {
                    throw new EditException($"{type.Name} can't inherit from {newBase.Name}, which already inherits from it.");
                }
            }
        }

        var changed = solution;
        var declarations = await DeclarationsAsync(solution, type, cancellationToken).ConfigureAwait(false);
        var withBase = false;
        foreach (var (document, declaration) in declarations)
        {
            var current = changed.GetDocument(document.Id)!;
            var model = (await current.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false))!;
            var root = (await current.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false))!;
            var node = root.FindNode(declaration.Span, getInnermostNodeForTie: false);
            var generator = SyntaxGenerator.GetGenerator(current);
            node = generator.GetDeclaration(node) ?? node;
            var oldBase = generator.GetBaseAndInterfaceTypes(node).FirstOrDefault(b => model.GetTypeInfo(TypeOf(b), cancellationToken).Type is { TypeKind: TypeKind.Class or TypeKind.Error });
            if (oldBase is not null)
            {
                withBase = true;
                var replaced = generator.RemoveNode(node, oldBase)!;
                if (newBase is not null)
                {
                    replaced = generator.AddBaseType(replaced, TypeExpression(generator, newBase));
                }

                changed = await ReplaceAsync(current, node, replaced.WithAdditionalAnnotations(Formatter.Annotation), cancellationToken).ConfigureAwait(false);
                changed = await SimplifyAsync(changed, document.Id, cancellationToken).ConfigureAwait(false);
            }
        }

        if (!withBase && newBase is not null)
        {
            var (document, declaration) = await MainDeclarationAsync(solution, type, cancellationToken).ConfigureAwait(false);
            var generator = SyntaxGenerator.GetGenerator(document);
            changed = await ReplaceAsync(document, declaration, generator.AddBaseType(declaration, TypeExpression(generator, newBase)).WithAdditionalAnnotations(Formatter.Annotation), cancellationToken).ConfigureAwait(false);
            changed = await SimplifyAsync(changed, document.Id, cancellationToken).ConfigureAwait(false);
        }

        return (changed, ClassDiagramFeature.FullName(type));
    }

    private static async Task<(Solution, string?)> AddInterfaceAsync(Solution solution, ClassDiagramEditParams p, CancellationToken cancellationToken)
    {
        var type = await TypeAsync(solution, p.TypeName, cancellationToken).ConfigureAwait(false);
        var @interface = p.Type is { Length: > 0 } name ? await ClassDiagramFeature.ResolveAsync(solution, name, cancellationToken).ConfigureAwait(false) : null;
        if (@interface is not { TypeKind: TypeKind.Interface })
        {
            throw new EditException($"{p.Type} isn't an interface in the solution.");
        }

        if (type.TypeKind is TypeKind.Enum or TypeKind.Delegate)
        {
            throw new EditException($"{type.Name} can't implement an interface.");
        }

        if (type.Interfaces.Any(i => SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, @interface)) || SymbolEqualityComparer.Default.Equals(type, @interface))
        {
            return (solution, ClassDiagramFeature.FullName(type));
        }

        var (document, declaration) = await MainDeclarationAsync(solution, type, cancellationToken).ConfigureAwait(false);
        var generator = SyntaxGenerator.GetGenerator(document);
        var expression = TypeExpression(generator, @interface);
        var replaced = type.TypeKind == TypeKind.Interface ? generator.AddBaseType(declaration, expression) : generator.AddInterfaceType(declaration, expression);
        var changed = await ReplaceAsync(document, declaration, replaced.WithAdditionalAnnotations(Formatter.Annotation), cancellationToken).ConfigureAwait(false);
        changed = await SimplifyAsync(changed, document.Id, cancellationToken).ConfigureAwait(false);
        return (changed, ClassDiagramFeature.FullName(type));
    }

    private static async Task<(Solution, string?)> RemoveInterfaceAsync(Solution solution, ClassDiagramEditParams p, CancellationToken cancellationToken)
    {
        var type = await TypeAsync(solution, p.TypeName, cancellationToken).ConfigureAwait(false);
        var @interface = p.Type is { Length: > 0 } name ? await ClassDiagramFeature.ResolveAsync(solution, name, cancellationToken).ConfigureAwait(false) : null;
        var changed = solution;
        foreach (var (document, declaration) in await DeclarationsAsync(solution, type, cancellationToken).ConfigureAwait(false))
        {
            var current = changed.GetDocument(document.Id)!;
            var model = (await current.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false))!;
            var root = (await current.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false))!;
            var generator = SyntaxGenerator.GetGenerator(current);
            var node = root.FindNode(declaration.Span, getInnermostNodeForTie: false);
            node = generator.GetDeclaration(node) ?? node;
            var entry = generator.GetBaseAndInterfaceTypes(node).FirstOrDefault(b => model.GetTypeInfo(TypeOf(b), cancellationToken).Type?.OriginalDefinition is { } t && SymbolEqualityComparer.Default.Equals(t, @interface));
            if (entry is not null)
            {
                changed = await ReplaceAsync(current, node, generator.RemoveNode(node, entry)!.WithAdditionalAnnotations(Formatter.Annotation), cancellationToken).ConfigureAwait(false);
                changed = await SimplifyAsync(changed, document.Id, cancellationToken).ConfigureAwait(false);
            }
        }

        return (changed, ClassDiagramFeature.FullName(type));
    }

    /// <summary>The type in a base list's entry (C#'s <c>SimpleBaseType</c> holds it; Visual Basic's entries are types).</summary>
    private static SyntaxNode TypeOf(SyntaxNode entry) => entry is CSSyntax.BaseTypeSyntax baseType ? baseType.Type : entry;

    private static SyntaxNode TypeExpression(SyntaxGenerator generator, INamedTypeSymbol type) =>
        generator.TypeExpression(type).WithAdditionalAnnotations(Simplifier.Annotation, Simplifier.AddImportsAnnotation);

    private static async Task<(Solution, string?)> NewTypeAsync(Solution solution, ClassDiagramEditParams p, CancellationToken cancellationToken)
    {
        var project = solution.Projects.FirstOrDefault(x => string.Equals(x.FilePath, p.Project, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase) && !WorkspaceManager.IsMiscellaneous(x))
            ?? throw new EditException("The project isn't loaded: build the solution, then try again.");
        var language = project.Language;
        var vb = language == LanguageNames.VisualBasic;
        CheckName(language, p.Name);
        var kind = p.Kind ?? "Class";
        if (p.File is not { Length: > 0 } file)
        {
            throw new EditException("Name the file the type goes in.");
        }

        var projectFolder = Path.GetDirectoryName(project.FilePath!)!;
        var folders = Path.GetRelativePath(projectFolder, Path.GetDirectoryName(Path.GetFullPath(file))!).Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries).Where(f => f != ".").ToList();
        if (folders.FirstOrDefault() == "..")
        {
            throw new EditException("The file must be in the project's folder.");
        }

        var ns = p.Namespace ?? (vb
            ? string.Join('.', folders.Select(Sanitize))
            : string.Join('.', new[] { project.DefaultNamespace ?? project.AssemblyName }.Concat(folders.Select(Sanitize)).Where(s => s is { Length: > 0 })));
        var fullName = (vb && project.DefaultNamespace is { Length: > 0 } root ? root + "." : string.Empty) + (ns.Length > 0 ? ns + "." : string.Empty) + p.Name;
        if (await ClassDiagramFeature.ResolveAsync(solution, fullName, cancellationToken).ConfigureAwait(false) is { } existing && existing.Locations.Any(l => l.IsInSource))
        {
            throw new EditException($"{fullName} is already a type in the solution.");
        }

        var generator = SyntaxGenerator.GetGenerator(project);
        var accessibility = ClassDiagramFeature.ParseAccessibility(p.Accessibility) ?? Accessibility.Public;
        var declaration = kind switch
        {
            "Class" => generator.ClassDeclaration(p.Name!, accessibility: accessibility),
            "AbstractClass" => generator.ClassDeclaration(p.Name!, accessibility: accessibility, modifiers: DeclarationModifiers.Abstract),
            "Interface" => generator.InterfaceDeclaration(p.Name!, accessibility: accessibility),
            "Struct" => generator.StructDeclaration(p.Name!, accessibility: accessibility),
            "Enum" => generator.EnumDeclaration(p.Name!, accessibility: accessibility),
            "Delegate" => generator.DelegateDeclaration(p.Name!, accessibility: accessibility),
            "Module" when vb => VisualBasicEdits.Module(p.Name!, accessibility),
            "Module" => generator.ClassDeclaration(p.Name!, accessibility: accessibility, modifiers: DeclarationModifiers.Static),
            "Record" when !vb => generator.WithAccessibility(CS.SyntaxFactory.RecordDeclaration(CS.SyntaxFactory.Token(CS.SyntaxKind.RecordKeyword), p.Name!)
                .WithOpenBraceToken(CS.SyntaxFactory.Token(CS.SyntaxKind.OpenBraceToken)).WithCloseBraceToken(CS.SyntaxFactory.Token(CS.SyntaxKind.CloseBraceToken)), accessibility),
            "Record" => throw new EditException("Visual Basic has no records: add a class."),
            _ => throw new EditException($"A {kind} isn't a type the class diagram adds."),
        };
        declaration = declaration.WithAdditionalAnnotations(Formatter.Annotation);

        var existingDocument = project.Documents.FirstOrDefault(d => string.Equals(d.FilePath, Path.GetFullPath(file), OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase));
        Solution changed;
        DocumentId id;
        if (existingDocument is not null)
        {
            // Into the file's first namespace, else at its end.
            var fileRoot = (await existingDocument.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false))!;
            var target = fileRoot.DescendantNodes().FirstOrDefault(n => n.Language == LanguageNames.VisualBasic ? VisualBasicEdits.IsNamespace(n) : n is CSSyntax.BaseNamespaceDeclarationSyntax) ?? fileRoot;
            var editor = SyntaxGenerator.GetGenerator(existingDocument);
            changed = existingDocument.WithSyntaxRoot(fileRoot.ReplaceNode(target, editor.AddMembers(target, declaration))).Project.Solution;
            id = existingDocument.Id;
        }
        else
        {
            if (File.Exists(file))
            {
                throw new EditException($"{Path.GetFileName(file)} is already a file there: add the type to it, or name another file.");
            }

            SyntaxNode unit;
            if (vb)
            {
                unit = generator.CompilationUnit(ns.Length > 0 ? generator.NamespaceDeclaration(ns, declaration) : declaration);
            }
            else if (await FileScopedAsync(project, cancellationToken).ConfigureAwait(false))
            {
                unit = CS.SyntaxFactory.CompilationUnit().AddMembers(
                    CS.SyntaxFactory.FileScopedNamespaceDeclaration(CS.SyntaxFactory.ParseName(ns)).AddMembers((CSSyntax.MemberDeclarationSyntax)declaration));
            }
            else
            {
                unit = generator.CompilationUnit(generator.NamespaceDeclaration(ns, declaration));
            }

            id = DocumentId.CreateNewId(project.Id);
            var sample = project.Documents.FirstOrDefault() is { } other ? await other.GetTextAsync(cancellationToken).ConfigureAwait(false) : null;
            var eol = sample is not null && sample.Lines.Count > 1 && !sample.ToString().Contains("\r\n", StringComparison.Ordinal) ? "\n" : "\r\n";
            changed = solution.AddDocument(id, Path.GetFileName(file), unit.NormalizeWhitespace(eol: eol).ToFullString(), folders, Path.GetFullPath(file));
        }

        changed = await SimplifyAsync(changed, id, cancellationToken).ConfigureAwait(false);
        var document = changed.GetDocument(id)!;
        document = await Formatter.FormatAsync(document, cancellationToken: cancellationToken).ConfigureAwait(false);
        var text = await document.GetTextAsync(cancellationToken).ConfigureAwait(false);
        if (existingDocument is null && !text.ToString().EndsWith('\n'))
        {
            document = document.WithText(SourceText.From(text + Environment.NewLine, text.Encoding));
        }

        return (document.Project.Solution, fullName);

        static string Sanitize(string folder) => new([.. folder.Select(c => char.IsLetterOrDigit(c) || c == '_' ? c : '_')]);
    }

    /// <summary>Whether the project's C# files use file-scoped namespaces (most of those that have a namespace; a project with none, when its C# allows them).</summary>
    private static async Task<bool> FileScopedAsync(Project project, CancellationToken cancellationToken)
    {
        if (project.ParseOptions is CS.CSharpParseOptions { LanguageVersion: < CS.LanguageVersion.CSharp10 })
        {
            return false;
        }

        var scoped = 0;
        var blocks = 0;
        foreach (var document in project.Documents.Take(50))
        {
            if (await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false) is { } root)
            {
                scoped += root.ChildNodes().OfType<CSSyntax.FileScopedNamespaceDeclarationSyntax>().Count();
                blocks += root.ChildNodes().OfType<CSSyntax.NamespaceDeclarationSyntax>().Count();
            }
        }

        return scoped >= blocks;
    }

    /// <summary>
    /// The edits' Visual Basic syntax, in methods of their own whose signatures name only Roslyn's common types: the
    /// Visual Basic workload may not be here (VisualBasicPart), and C#'s edits mustn't need it.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1859", Justification = "A Visual Basic type in its signature would be loaded by its C# callers (VisualBasicPart).")]
    private static class VisualBasicEdits
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static SyntaxTrivia ElasticSpace() => VB.SyntaxFactory.ElasticSpace;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static SyntaxTrivia EndOfLine(string newLine) => VB.SyntaxFactory.EndOfLine(newLine);

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static int DocumentationCommentKind() => (int)VB.SyntaxKind.DocumentationCommentTrivia;

        /// <summary><c>Property X As T</c>.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static SyntaxNode AutoProperty(string name, SyntaxNode type) =>
            VB.SyntaxFactory.PropertyStatement(name).WithAsClause(VB.SyntaxFactory.SimpleAsClause((VBSyntax.TypeSyntax)type));

        /// <summary>A Function as a Sub: its keywords and its As clause go. Another member stays as it is.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static SyntaxNode AsSub(SyntaxNode node)
        {
            if (node is not VBSyntax.MethodBlockSyntax block || block.Kind() == VB.SyntaxKind.SubBlock)
            {
                return node;
            }

            var statement = block.SubOrFunctionStatement;
            var sub = VB.SyntaxFactory.SubStatement(statement.AttributeLists, statement.Modifiers, statement.Identifier, statement.TypeParameterList, statement.ParameterList, null, statement.HandlesClause, statement.ImplementsClause)
                .WithLeadingTrivia(statement.GetLeadingTrivia())
                .WithTrailingTrivia(statement.GetTrailingTrivia());
            return VB.SyntaxFactory.SubBlock(sub, block.Statements, VB.SyntaxFactory.EndSubStatement().WithTriviaFrom(block.EndSubOrFunctionStatement));
        }

        /// <summary>A node that keeps its file: a type, a member or a statement, not imports, namespaces and options.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static bool IsFileContent(SyntaxNode n) =>
            n is VBSyntax.TypeBlockSyntax or VBSyntax.EnumBlockSyntax or VBSyntax.DelegateStatementSyntax or VBSyntax.MethodBlockBaseSyntax
                or VBSyntax.StatementSyntax and not (VBSyntax.ImportsStatementSyntax or VBSyntax.NamespaceBlockSyntax or VBSyntax.NamespaceStatementSyntax or VBSyntax.EndBlockStatementSyntax or VBSyntax.OptionStatementSyntax);

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static bool IsNamespace(SyntaxNode n) => n is VBSyntax.NamespaceBlockSyntax;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static SyntaxNode Module(string name, Accessibility accessibility) =>
            VB.SyntaxFactory.ModuleBlock(VB.SyntaxFactory.ModuleStatement(name).WithModifiers(VB.SyntaxFactory.TokenList(VB.SyntaxFactory.Token(accessibility == Accessibility.Public ? VB.SyntaxKind.PublicKeyword : VB.SyntaxKind.FriendKeyword))));
    }
}

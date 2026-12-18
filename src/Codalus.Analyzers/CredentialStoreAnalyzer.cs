using System;
using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Codalus.Analyzers;

/// <summary>
/// CDL0006, in src/: the OS credential stores (the Credential Manager's <c>Cred*</c>, the Security framework's and
/// libsecret's functions) imported outside <c>Codalus.Platform.Credentials</c>; that namespace's stores used outside
/// <c>SecretStorage</c> (but the store <c>CredentialStore.Create()</c> hands to its constructor); a value named as a secret
/// (a password, a token, a secret, an API or private key) written to a file.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class CredentialStoreAnalyzer : DiagnosticAnalyzer
{
    private const string Credentials = "Codalus.Platform.Credentials";

    private static readonly Regex s_secretName = new("(password|passwd|secret|token|apikey|api_key|privatekey|private_key)s?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly ImmutableHashSet<string> s_fileWrites = ImmutableHashSet.Create(
        "WriteAllText", "WriteAllTextAsync", "WriteAllBytes", "WriteAllBytesAsync", "WriteAllLines", "WriteAllLinesAsync",
        "AppendAllText", "AppendAllTextAsync", "AppendAllLines", "AppendAllLinesAsync");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Rules.CredentialStore);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSymbolAction(AnalyzeImport, SymbolKind.Method);
        context.RegisterOperationAction(AnalyzeUse, OperationKind.Invocation, OperationKind.ObjectCreation, OperationKind.PropertyReference, OperationKind.MethodReference);
    }

    private static void AnalyzeImport(SymbolAnalysisContext context)
    {
        var method = (IMethodSymbol)context.Symbol;
        if (NativeImports.Of(method) is not { } import || InCredentials(method.ContainingType) || Scope.IsTests(context.Options, method.Locations[0].SourceTree!))
        {
            return;
        }

        var library = import.Library.Replace('\\', '/');
        var store =
            (library.IndexOf("advapi32", StringComparison.OrdinalIgnoreCase) >= 0 && import.EntryPoint.StartsWith("Cred", StringComparison.Ordinal))
            || library.IndexOf("Security.framework", StringComparison.Ordinal) >= 0
            || library.IndexOf("libsecret", StringComparison.Ordinal) >= 0;
        if (store)
        {
            context.ReportDiagnostic(Diagnostic.Create(Rules.CredentialStore, method.Locations[0], "The OS credential store's " + import.EntryPoint));
        }
    }

    private static void AnalyzeUse(OperationAnalysisContext context)
    {
        var operation = context.Operation;
        if (Scope.IsTests(context.Options, operation.Syntax.SyntaxTree) || InCredentials(context.ContainingSymbol as INamedTypeSymbol ?? context.ContainingSymbol.ContainingType))
        {
            return;
        }

        var member = operation switch
        {
            IInvocationOperation invocation => invocation.TargetMethod,
            IObjectCreationOperation creation => creation.Constructor,
            IPropertyReferenceOperation property => property.Property,
            IMethodReferenceOperation reference => (ISymbol)reference.Method,
            _ => null,
        };
        if (member is null)
        {
            return;
        }

        if (operation is IInvocationOperation write && member is IMethodSymbol method && s_fileWrites.Contains(method.Name) && Scope.Is(method.ContainingType, "File", "System.IO"))
        {
            foreach (var argument in write.Arguments)
            {
                if (argument.Parameter?.Name is "contents" or "bytes" && SecretName(argument.Value) is { } name)
                {
                    context.ReportDiagnostic(Diagnostic.Create(Rules.CredentialStore, argument.Syntax.GetLocation(), $"'{name}' written to a file"));
                }
            }

            return;
        }

        if (!InCredentials(member.ContainingType)
            || Scope.IsInside(context.ContainingSymbol, t => Scope.Is(t, "SecretStorage", "Codalus.Workbench.Secrets")))
        {
            return;
        }

        // The composition root hands the platform's store to SecretStorage: new SecretStorage(CredentialStore.Create(), …).
        if (operation is IInvocationOperation { TargetMethod.Name: "Create" } create && Scope.Is(member.ContainingType, "CredentialStore", Credentials)
            && create.Parent is IArgumentOperation { Parent: IObjectCreationOperation owner } && Scope.Is(owner.Type, "SecretStorage", "Codalus.Workbench.Secrets"))
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(Rules.CredentialStore, operation.Syntax.GetLocation(), $"'{member.ContainingType.Name}.{member.Name}' reaches the OS credential store"));
    }

    private static bool InCredentials(INamedTypeSymbol? type) =>
        type is not null && (type.ContainingNamespace?.ToDisplayString() is { } ns && (ns == Credentials || ns.StartsWith(Credentials + ".", StringComparison.Ordinal)));

    /// <summary>The name of a local, parameter, field or property named as a secret that <paramref name="value"/> reads.</summary>
    private static string? SecretName(IOperation value)
    {
        while (value is IConversionOperation conversion)
        {
            value = conversion.Operand;
        }

        var name = value switch
        {
            ILocalReferenceOperation local => local.Local.Name,
            IParameterReferenceOperation parameter => parameter.Parameter.Name,
            IFieldReferenceOperation field => field.Field.Name,
            IPropertyReferenceOperation property => property.Property.Name,
            _ => null,
        };
        return name is not null && s_secretName.IsMatch(name.TrimStart('_')) ? name : null;
    }
}

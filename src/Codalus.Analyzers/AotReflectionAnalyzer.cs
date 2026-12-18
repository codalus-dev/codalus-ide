using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Codalus.Analyzers;

/// <summary>
/// CDL0005: in an AOT-compatible or AOT-published assembly of src/ (the shell and what it compiles in), reflection the trim
/// and AOT analyzers let through: <c>Type.GetType(string)</c>, <c>Activator.CreateInstance</c> but its generic
/// <c>new()</c> form, <c>Assembly.Load</c>, and member lookups by name.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class AotReflectionAnalyzer : DiagnosticAnalyzer
{
    private static readonly ImmutableHashSet<string> s_typeLookups = ImmutableHashSet.Create(
        "GetMethod", "GetMethods", "GetProperty", "GetProperties", "GetField", "GetFields", "GetMember", "GetMembers",
        "GetEvent", "GetEvents", "GetNestedType", "GetNestedTypes", "InvokeMember", "GetInterface");

    private static readonly ImmutableHashSet<string> s_assemblyLoads = ImmutableHashSet.Create("Load", "LoadFrom", "LoadFile", "UnsafeLoadFrom", "LoadWithPartialName");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Rules.AotReflection);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (!Scope.Property(start.Options, "IsAotCompatible") && !Scope.Property(start.Options, "PublishAot"))
            {
                return;
            }

            start.RegisterOperationAction(Analyze, OperationKind.Invocation);
        });
    }

    private static void Analyze(OperationAnalysisContext context)
    {
        if (Scope.IsTests(context.Options, context.Operation.Syntax.SyntaxTree))
        {
            return;
        }

        var method = ((IInvocationOperation)context.Operation).TargetMethod;
        var type = method.ContainingType;
        var reported =
            (Scope.Is(type, "Type", "System") && ((method.Name == "GetType" && method.IsStatic && method.Parameters.Length > 0) || s_typeLookups.Contains(method.Name)))
            || (Scope.Is(type, "TypeInfo", "System.Reflection") && (s_typeLookups.Contains(method.Name) || method.Name.StartsWith("GetDeclared", System.StringComparison.Ordinal)))
            || (Scope.Is(type, "Activator", "System") && method.Name.StartsWith("Create", System.StringComparison.Ordinal) && !(method.IsGenericMethod && method.Parameters.Length == 0))
            || (Scope.Is(type, "Assembly", "System.Reflection") && s_assemblyLoads.Contains(method.Name))
            || (Scope.Is(type, "AppDomain", "System") && method.Name is "Load" or "CreateInstance" or "CreateInstanceAndUnwrap" or "CreateInstanceFrom" or "CreateInstanceFromAndUnwrap");
        if (reported)
        {
            context.ReportDiagnostic(Diagnostic.Create(Rules.AotReflection, context.Operation.Syntax.GetLocation(), type!.Name + "." + method.Name));
        }
    }
}

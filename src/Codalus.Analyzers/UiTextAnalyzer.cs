using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Codalus.Analyzers;

/// <summary>
/// CDL0004, in src/: text in a string literal that reaches the UI from code without the localizer: a control's
/// <c>Text</c>, <c>Header</c>, <c>Content</c>, <c>Title</c>, <c>Watermark</c> or <c>PlaceholderText</c>, a tool tip
/// (<c>ToolTip.SetTip</c>), an automation name, a notification's message and its buttons
/// (<c>NotificationService.Info</c>, <c>Warning</c>, <c>Error</c>, <c>Show</c>), and the status bar's message
/// (<c>ShowMessage</c>). A literal counts when it has a letter; text the localizer gives (<c>Localizer.Get</c>,
/// <c>Format</c>) or any other call makes doesn't. XAML stays <c>LocalizationCatalogTests</c>'.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class UiTextAnalyzer : DiagnosticAnalyzer
{
    private static readonly ImmutableHashSet<string> s_textProperties = ImmutableHashSet.Create("Text", "Header", "Content", "Title", "Watermark", "PlaceholderText");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Rules.UiText);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterOperationAction(AnalyzeAssignment, OperationKind.SimpleAssignment);
        context.RegisterOperationAction(AnalyzeCall, OperationKind.Invocation);
    }

    private static void AnalyzeAssignment(OperationAnalysisContext context)
    {
        var assignment = (ISimpleAssignmentOperation)context.Operation;
        if (assignment.Target is IPropertyReferenceOperation { Property: var property } && s_textProperties.Contains(property.Name)
            && UiCode.IsAvaloniaObject(property.ContainingType) && UiCode.IsAvaloniaMember(property)
            && !Scope.IsTests(context.Options, assignment.Syntax.SyntaxTree))
        {
            Report(context, assignment.Value, property.ContainingType.Name + "." + property.Name);
        }
    }

    private static void AnalyzeCall(OperationAnalysisContext context)
    {
        var invocation = (IInvocationOperation)context.Operation;
        var method = invocation.TargetMethod;
        var where = method.Name switch
        {
            "SetTip" when Scope.Is(method.ContainingType, "ToolTip", "Avalonia.Controls") => "ToolTip.SetTip",
            "SetName" when Scope.Is(method.ContainingType, "AutomationProperties", "Avalonia.Automation") => "AutomationProperties.SetName",
            "Info" or "Warning" or "Error" or "Show" when Scope.Is(method.ContainingType, "NotificationService", "Codalus.Workbench.Notifications") => "a notification",
            "ShowMessage" when method.ContainingNamespace?.ToDisplayString() is { } ns && ns.StartsWith("Codalus.", StringComparison.Ordinal) => "the status bar",
            _ => null,
        };
        if (where is null || Scope.IsTests(context.Options, invocation.Syntax.SyntaxTree))
        {
            return;
        }

        foreach (var argument in invocation.Arguments)
        {
            if (argument.Parameter?.Name is "value" or "message" or "actions" or "text" && argument.Parameter.Type is { } type
                && (type.SpecialType == SpecialType.System_String || type.SpecialType == SpecialType.System_Object || type is IArrayTypeSymbol { ElementType.SpecialType: SpecialType.System_String }))
            {
                Report(context, argument.Value, where);
            }
        }
    }

    private static void Report(OperationAnalysisContext context, IOperation value, string where)
    {
        foreach (var (text, location) in Texts(value))
        {
            context.ReportDiagnostic(Diagnostic.Create(Rules.UiText, location, text.Length > 40 ? text.Substring(0, 40) + "…" : text, where));
        }
    }

    /// <summary>The literal text with a letter that <paramref name="value"/> puts on the screen as it is.</summary>
    private static IEnumerable<(string Text, Location Location)> Texts(IOperation value)
    {
        switch (value)
        {
            case ILiteralOperation { ConstantValue: { HasValue: true, Value: string text } } when text.Any(char.IsLetter):
                yield return (text, value.Syntax.GetLocation());
                break;
            case IInterpolatedStringOperation interpolated:
                foreach (var part in interpolated.Parts.OfType<IInterpolatedStringTextOperation>())
                {
                    if (part.Text.ConstantValue is { HasValue: true, Value: string piece } && piece.Any(char.IsLetter))
                    {
                        yield return (piece, part.Syntax.GetLocation());
                    }
                }

                break;
            case IConversionOperation conversion:
                foreach (var text in Texts(conversion.Operand))
                {
                    yield return text;
                }

                break;
            case IConditionalOperation conditional:
                foreach (var text in Texts(conditional.WhenTrue).Concat(conditional.WhenFalse is { } whenFalse ? Texts(whenFalse) : []))
                {
                    yield return text;
                }

                break;
            case ICoalesceOperation coalesce:
                foreach (var text in Texts(coalesce.Value).Concat(Texts(coalesce.WhenNull)))
                {
                    yield return text;
                }

                break;
            case IBinaryOperation { OperatorKind: BinaryOperatorKind.Add } concatenation:
                foreach (var text in Texts(concatenation.LeftOperand).Concat(Texts(concatenation.RightOperand)))
                {
                    yield return text;
                }

                break;
            case IArrayCreationOperation { Initializer: { } initializer }:
                foreach (var text in initializer.ElementValues.SelectMany(Texts))
                {
                    yield return text;
                }

                break;
            case IInvocationOperation { TargetMethod: { Name: "Format" or "Concat" or "Join", ContainingType.SpecialType: SpecialType.System_String } } format:
                foreach (var text in format.Arguments.SelectMany(argument => Texts(argument.Value)))
                {
                    yield return text;
                }

                break;
        }
    }
}

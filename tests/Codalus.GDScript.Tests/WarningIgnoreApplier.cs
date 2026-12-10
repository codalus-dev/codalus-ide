namespace Codalus.GDScript.Tests;

/// <summary>
/// Applies the <c>@warning_ignore</c> annotations of a parsed script the way Godot's analyzer does (it resolves each
/// member's and statement's annotations, then applies them), then the parser's pending warnings. The parser-only
/// tests need it, as Godot's parser leaves both to the analyzer.
/// </summary>
internal static class WarningIgnoreApplier
{
    public static void Apply(GDScriptParser parser)
    {
        var head = parser.GetTree();
        if (head != null)
        {
            ApplyAnnotations(parser, head, null);
            WalkClass(parser, head);
        }
        parser.ApplyPendingWarnings();
    }

    private static void ApplyAnnotations(GDScriptParser parser, Node target, ClassNode? @class)
    {
        foreach (var annotation in target.Annotations)
        {
            if (annotation.Name != "@warning_ignore" || annotation.IsApplied)
            {
                continue;
            }
            // The analyzer reduces each argument to a constant; the test scripts give string literals.
            annotation.ResolvedArguments.Clear();
            foreach (var argument in annotation.Arguments)
            {
                if (argument is LiteralNode literal)
                {
                    annotation.ResolvedArguments.Add(literal.Value);
                }
            }
            annotation.Apply(parser, target, @class);
        }
    }

    private static void WalkClass(GDScriptParser parser, ClassNode @class)
    {
        foreach (var member in @class.Members)
        {
            switch (member.Type)
            {
                case ClassNode.Member.MemberType.Class:
                    ApplyAnnotations(parser, member.MClass, @class);
                    WalkClass(parser, member.MClass);
                    break;
                case ClassNode.Member.MemberType.Variable:
                case ClassNode.Member.MemberType.Constant:
                case ClassNode.Member.MemberType.Signal:
                case ClassNode.Member.MemberType.Function:
                case ClassNode.Member.MemberType.Enum:
                {
                    var node = member.GetSourceNode()!;
                    ApplyAnnotations(parser, node, @class);
                    Walk(parser, node);
                    break;
                }
                default:
                    break;
            }
        }
    }

    private static void Walk(GDScriptParser parser, Node? node)
    {
        switch (node)
        {
            case null:
                return;
            case SuiteNode suite:
                foreach (var statement in suite.Statements)
                {
                    ApplyAnnotations(parser, statement, null);
                    Walk(parser, statement);
                }
                break;
            case FunctionNode function:
                foreach (var parameter in function.Parameters)
                {
                    Walk(parser, parameter.Initializer);
                }
                Walk(parser, function.Body);
                break;
            case VariableNode variable:
                Walk(parser, variable.Initializer);
                Walk(parser, variable.Getter);
                Walk(parser, variable.Setter);
                break;
            case AssignableNode assignable:
                Walk(parser, assignable.Initializer);
                break;
            case EnumNode @enum:
                foreach (var value in @enum.Values)
                {
                    Walk(parser, value.CustomValue);
                }
                break;
            case IfNode @if:
                Walk(parser, @if.Condition);
                Walk(parser, @if.TrueBlock);
                Walk(parser, @if.FalseBlock);
                break;
            case ForNode @for:
                Walk(parser, @for.List);
                Walk(parser, @for.Loop);
                break;
            case WhileNode @while:
                Walk(parser, @while.Condition);
                Walk(parser, @while.Loop);
                break;
            case MatchNode match:
                Walk(parser, match.Test);
                foreach (var branch in match.Branches)
                {
                    ApplyAnnotations(parser, branch, null);
                    foreach (var pattern in branch.Patterns)
                    {
                        Walk(parser, pattern);
                    }
                    Walk(parser, branch.GuardBody);
                    Walk(parser, branch.Block);
                }
                break;
            case PatternNode pattern:
                Walk(parser, pattern.Expression);
                foreach (var element in pattern.Array)
                {
                    Walk(parser, element);
                }
                foreach (var pair in pattern.Dictionary)
                {
                    Walk(parser, pair.Key);
                    Walk(parser, pair.ValuePattern);
                }
                break;
            case ReturnNode @return:
                Walk(parser, @return.ReturnValue);
                break;
            case AssertNode assert:
                Walk(parser, assert.Condition);
                Walk(parser, assert.Message);
                break;
            case ArrayNode array:
                foreach (var element in array.Elements)
                {
                    Walk(parser, element);
                }
                break;
            case DictionaryNode dictionary:
                foreach (var pair in dictionary.Elements)
                {
                    Walk(parser, pair.Key);
                    Walk(parser, pair.Value);
                }
                break;
            case AssignmentNode assignment:
                Walk(parser, assignment.Assignee);
                Walk(parser, assignment.AssignedValue);
                break;
            case AwaitNode await:
                Walk(parser, await.ToAwait);
                break;
            case BinaryOpNode binary:
                Walk(parser, binary.LeftOperand);
                Walk(parser, binary.RightOperand);
                break;
            case UnaryOpNode unary:
                Walk(parser, unary.Operand);
                break;
            case TernaryOpNode ternary:
                Walk(parser, ternary.Condition);
                Walk(parser, ternary.TrueExpr);
                Walk(parser, ternary.FalseExpr);
                break;
            case CallNode call:
                Walk(parser, call.Callee);
                foreach (var argument in call.Arguments)
                {
                    Walk(parser, argument);
                }
                break;
            case CastNode cast:
                Walk(parser, cast.Operand);
                break;
            case TypeTestNode typeTest:
                Walk(parser, typeTest.Operand);
                break;
            case SubscriptNode subscript:
                Walk(parser, subscript.Base);
                if (!subscript.IsAttribute)
                {
                    Walk(parser, subscript.Index);
                }
                break;
            case LambdaNode lambda:
                Walk(parser, lambda.Function);
                break;
            case PreloadNode preload:
                Walk(parser, preload.Path);
                break;
            default:
                break;
        }
    }
}

namespace Codalus.GDScript.Host.Semantics;

/// <summary>Walks the parser's syntax tree: every node's children, and the nodes at an offset.</summary>
internal static class Syntax
{
    /// <summary>A node's children: its annotations, names, types, expressions, statements and members.</summary>
    public static IEnumerable<Node> Children(Node node)
    {
        foreach (var annotation in node.Annotations)
        {
            yield return annotation;
        }

        switch (node)
        {
            case ClassNode c:
                if (c.Identifier is { } className)
                {
                    yield return className;
                }

                foreach (var extends in c.Extends)
                {
                    yield return extends;
                }

                foreach (var member in c.Members)
                {
                    switch (member.Type)
                    {
                        case ClassNode.Member.MemberType.Class:
                        case ClassNode.Member.MemberType.Constant:
                        case ClassNode.Member.MemberType.Function:
                        case ClassNode.Member.MemberType.Signal:
                        case ClassNode.Member.MemberType.Variable:
                        case ClassNode.Member.MemberType.Enum:
                            yield return member.GetSourceNode()!;
                            break;
                        case ClassNode.Member.MemberType.EnumValue:
                            if (member.EnumValue.Identifier is { } value)
                            {
                                yield return value;
                            }

                            if (member.EnumValue.CustomValue is { } custom)
                            {
                                yield return custom;
                            }

                            break;
                    }
                }

                break;
            case AnnotationNode annotation:
                foreach (var argument in annotation.Arguments)
                {
                    yield return argument;
                }

                break;
            case VariableNode variable:
                foreach (var child in Assignable(variable))
                {
                    yield return child;
                }

                if (variable.Getter is { } getter)
                {
                    yield return getter;
                }

                if (variable.Setter is { } setter)
                {
                    yield return setter;
                }

                if (variable.GetterPointer is { } getterName)
                {
                    yield return getterName;
                }

                if (variable.SetterPointer is { } setterName)
                {
                    yield return setterName;
                }

                break;
            case AssignableNode assignable:
                foreach (var child in Assignable(assignable))
                {
                    yield return child;
                }

                break;
            case FunctionNode function:
                if (function.Identifier is { } functionName)
                {
                    yield return functionName;
                }

                foreach (var parameter in function.Parameters)
                {
                    yield return parameter;
                }

                if (function.RestParameter is { } rest)
                {
                    yield return rest;
                }

                if (function.ReturnType is { } returnType)
                {
                    yield return returnType;
                }

                if (function.Body is { } body)
                {
                    yield return body;
                }

                break;
            case SignalNode signal:
                if (signal.Identifier is { } signalName)
                {
                    yield return signalName;
                }

                foreach (var parameter in signal.Parameters)
                {
                    yield return parameter;
                }

                break;
            case EnumNode @enum:
                if (@enum.Identifier is { } enumName)
                {
                    yield return enumName;
                }

                foreach (var value in @enum.Values)
                {
                    if (value.Identifier is { } valueName)
                    {
                        yield return valueName;
                    }

                    if (value.CustomValue is { } custom)
                    {
                        yield return custom;
                    }
                }

                break;
            case SuiteNode suite:
                foreach (var statement in suite.Statements)
                {
                    yield return statement;
                }

                break;
            case IfNode @if:
                foreach (var child in Present(@if.Condition, @if.TrueBlock, @if.FalseBlock))
                {
                    yield return child;
                }

                break;
            case ForNode @for:
                foreach (var child in Present(@for.Variable, @for.DatatypeSpecifier, @for.List, @for.Loop))
                {
                    yield return child;
                }

                break;
            case WhileNode @while:
                foreach (var child in Present(@while.Condition, @while.Loop))
                {
                    yield return child;
                }

                break;
            case MatchNode match:
                if (match.Test is { } test)
                {
                    yield return test;
                }

                foreach (var branch in match.Branches)
                {
                    yield return branch;
                }

                break;
            case MatchBranchNode branch:
                foreach (var pattern in branch.Patterns)
                {
                    yield return pattern;
                }

                foreach (var child in Present(branch.GuardBody, branch.Block))
                {
                    yield return child;
                }

                break;
            case PatternNode pattern:
                if (pattern.Expression is { } expression)
                {
                    yield return expression;
                }

                foreach (var element in pattern.Array)
                {
                    yield return element;
                }

                foreach (var pair in pattern.Dictionary)
                {
                    foreach (var child in Present(pair.Key, pair.ValuePattern))
                    {
                        yield return child;
                    }
                }

                break;
            case ReturnNode @return:
                if (@return.ReturnValue is { } returned)
                {
                    yield return returned;
                }

                break;
            case AssertNode assert:
                foreach (var child in Present(assert.Condition, assert.Message))
                {
                    yield return child;
                }

                break;
            case ArrayNode array:
                foreach (var element in array.Elements)
                {
                    yield return element;
                }

                break;
            case DictionaryNode dictionary:
                foreach (var pair in dictionary.Elements)
                {
                    yield return pair.Key;
                    yield return pair.Value;
                }

                break;
            case AssignmentNode assignment:
                foreach (var child in Present(assignment.Assignee, assignment.AssignedValue))
                {
                    yield return child;
                }

                break;
            case AwaitNode @await:
                if (@await.ToAwait is { } awaited)
                {
                    yield return awaited;
                }

                break;
            case BinaryOpNode binary:
                foreach (var child in Present(binary.LeftOperand, binary.RightOperand))
                {
                    yield return child;
                }

                break;
            case UnaryOpNode unary:
                if (unary.Operand is { } operand)
                {
                    yield return operand;
                }

                break;
            case TernaryOpNode ternary:
                foreach (var child in Present(ternary.Condition, ternary.TrueExpr, ternary.FalseExpr))
                {
                    yield return child;
                }

                break;
            case CallNode call:
                if (call.Callee is { } callee)
                {
                    yield return callee;
                }

                foreach (var argument in call.Arguments)
                {
                    yield return argument;
                }

                break;
            case CastNode cast:
                foreach (var child in Present(cast.Operand, cast.CastType))
                {
                    yield return child;
                }

                break;
            case TypeTestNode typeTest:
                foreach (var child in Present(typeTest.Operand, typeTest.TestType))
                {
                    yield return child;
                }

                break;
            case SubscriptNode subscript:
                foreach (var child in Present(subscript.Base, subscript.Index))
                {
                    yield return child;
                }

                break;
            case LambdaNode lambda:
                if (lambda.Function is { } lambdaFunction)
                {
                    yield return lambdaFunction;
                }

                break;
            case PreloadNode preload:
                if (preload.Path is { } preloadPath)
                {
                    yield return preloadPath;
                }

                break;
            case TypeNode type:
                foreach (var name in type.TypeChain)
                {
                    yield return name;
                }

                foreach (var container in type.ContainerTypes)
                {
                    yield return container;
                }

                break;
        }
    }

    /// <summary>Every node under <paramref name="root"/> (itself first), each with its parent.</summary>
    public static IEnumerable<(Node Node, Node? Parent)> Descendants(Node root)
    {
        var stack = new Stack<(Node, Node?)>();
        var seen = new HashSet<Node>(ReferenceEqualityComparer.Instance);
        stack.Push((root, null));
        while (stack.Count > 0)
        {
            var (node, parent) = stack.Pop();
            if (!seen.Add(node))
            {
                continue;
            }

            yield return (node, parent);
            foreach (var child in Children(node).Reverse())
            {
                stack.Push((child, node));
            }
        }
    }

    /// <summary>
    /// The nodes that contain <paramref name="offset"/>, from <paramref name="root"/> to the innermost (an offset at a
    /// node's end counts, so the caret just after a name is on it). Nodes the parser made while recovering from an error
    /// have no offsets: their children are looked at.
    /// </summary>
    public static List<Node> PathTo(Node root, int offset)
    {
        var path = new List<Node> { root };
        var current = root;
        while (true)
        {
            Node? next = null;
            foreach (var child in Children(current))
            {
                if (Contains(child, offset) || (!HasOffsets(child) && ContainsDeep(child, offset)))
                {
                    // The first child the offset is inside of wins over one it only ends (a.|b: the attribute).
                    if (next is null || (offset < child.EndOffset && offset == next.EndOffset))
                    {
                        next = child;
                    }
                }
            }

            if (next is null)
            {
                return path;
            }

            path.Add(next);
            current = next;
        }
    }

    public static bool HasOffsets(Node node) => node.StartOffset >= 0 && node.EndOffset >= node.StartOffset;

    public static bool Contains(Node node, int offset) => HasOffsets(node) && node.StartOffset <= offset && offset <= node.EndOffset;

    private static bool ContainsDeep(Node node, int offset) => Children(node).Any(c => Contains(c, offset) || (!HasOffsets(c) && ContainsDeep(c, offset)));

    private static IEnumerable<Node> Assignable(AssignableNode node) => Present(node.Identifier, node.DatatypeSpecifier, node.Initializer);

    private static IEnumerable<Node> Present(params Node?[] nodes)
    {
        foreach (var node in nodes)
        {
            if (node is not null)
            {
                yield return node;
            }
        }
    }
}

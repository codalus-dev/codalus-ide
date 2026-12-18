namespace Codalus.GDScript;

/// <summary>Walks a GDScript syntax tree: a node's children in source order, and every node under a root.</summary>
public static class GDScriptTree
{
    /// <summary>A node's direct children (annotations first), in source order where the tree keeps it.</summary>
    public static IEnumerable<Node> Children(Node node)
    {
        ArgumentNullException.ThrowIfNull(node);
        var children = new List<Node?>();
        children.AddRange(node.Annotations);
        switch (node)
        {
            case ClassNode c:
                children.AddRange(c.Extends);
                foreach (var member in c.Members)
                {
                    switch (member.Type)
                    {
                        case ClassNode.Member.MemberType.EnumValue:
                            children.Add(member.EnumValue.Identifier);
                            children.Add(member.EnumValue.CustomValue);
                            break;
                        case ClassNode.Member.MemberType.Undefined:
                            break;
                        case ClassNode.Member.MemberType.Group:
                            children.Add(member.Annotation);
                            break;
                        default:
                            children.Add(member.GetSourceNode());
                            break;
                    }
                }
                break;
            case AnnotationNode a:
                children.AddRange(a.Arguments);
                break;
            case ArrayNode a:
                children.AddRange(a.Elements);
                break;
            case AssertNode a:
                children.Add(a.Condition);
                children.Add(a.Message);
                break;
            case AssignmentNode a:
                children.Add(a.Assignee);
                children.Add(a.AssignedValue);
                break;
            case AwaitNode a:
                children.Add(a.ToAwait);
                break;
            case BinaryOpNode b:
                children.Add(b.LeftOperand);
                children.Add(b.RightOperand);
                break;
            case CallNode c:
                children.Add(c.Callee);
                children.AddRange(c.Arguments);
                break;
            case CastNode c:
                children.Add(c.Operand);
                children.Add(c.CastType);
                break;
            case DictionaryNode d:
                foreach (var pair in d.Elements)
                {
                    children.Add(pair.Key);
                    children.Add(pair.Value);
                }
                break;
            case EnumNode e:
                children.Add(e.Identifier);
                foreach (var value in e.Values)
                {
                    children.Add(value.Identifier);
                    children.Add(value.CustomValue);
                }
                break;
            case ForNode f:
                children.Add(f.Variable);
                children.Add(f.DatatypeSpecifier);
                children.Add(f.List);
                children.Add(f.Loop);
                break;
            case FunctionNode f:
                children.Add(f.Identifier);
                children.AddRange(f.Parameters);
                children.Add(f.RestParameter);
                children.Add(f.ReturnType);
                children.Add(f.Body);
                break;
            case IfNode i:
                children.Add(i.Condition);
                children.Add(i.TrueBlock);
                children.Add(i.FalseBlock);
                break;
            case LambdaNode l:
                children.Add(l.Function);
                break;
            case MatchNode m:
                children.Add(m.Test);
                children.AddRange(m.Branches);
                break;
            case MatchBranchNode b:
                children.AddRange(b.Patterns);
                children.Add(b.GuardBody);
                children.Add(b.Block);
                break;
            case PatternNode p:
                children.Add(p.Expression);
                children.AddRange(p.Array);
                foreach (var pair in p.Dictionary)
                {
                    children.Add(pair.Key);
                    children.Add(pair.ValuePattern);
                }
                break;
            case PreloadNode p:
                children.Add(p.Path);
                break;
            case ReturnNode r:
                children.Add(r.ReturnValue);
                break;
            case SignalNode s:
                children.Add(s.Identifier);
                children.AddRange(s.Parameters);
                break;
            case SubscriptNode s:
                children.Add(s.Base);
                children.Add(s.Index);
                break;
            case SuiteNode s:
                children.AddRange(s.Statements);
                break;
            case TernaryOpNode t:
                children.Add(t.TrueExpr);
                children.Add(t.Condition);
                children.Add(t.FalseExpr);
                break;
            case TypeNode t:
                children.AddRange(t.TypeChain);
                children.AddRange(t.ContainerTypes);
                break;
            case TypeTestNode t:
                children.Add(t.Operand);
                children.Add(t.TestType);
                break;
            case UnaryOpNode u:
                children.Add(u.Operand);
                break;
            case VariableNode v:
                children.Add(v.Identifier);
                children.Add(v.DatatypeSpecifier);
                children.Add(v.Initializer);
                children.Add(v.GetterPointer);
                children.Add(v.SetterPointer);
                children.Add(v.Getter);
                children.Add(v.Setter);
                break;
            case AssignableNode a: // Constants and parameters.
                children.Add(a.Identifier);
                children.Add(a.DatatypeSpecifier);
                children.Add(a.Initializer);
                break;
        }
        foreach (var child in children)
        {
            if (child != null)
            {
                yield return child;
            }
        }
    }

    /// <summary>Every node under <paramref name="root"/> (itself included), each once, parents before children.</summary>
    public static IEnumerable<Node> Descendants(Node root)
    {
        ArgumentNullException.ThrowIfNull(root);
        var seen = new HashSet<Node>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<Node>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (!seen.Add(node))
            {
                continue;
            }
            yield return node;
            var children = Children(node).ToList();
            for (var i = children.Count - 1; i >= 0; i--)
            {
                stack.Push(children[i]);
            }
        }
    }

    /// <summary>
    /// The innermost nodes whose span holds the UTF-16 <paramref name="offset"/> (an offset at a node's end counts, so a
    /// caret right after an identifier finds it), from the root down.
    /// </summary>
    public static IReadOnlyList<Node> PathAt(Node root, int offset)
    {
        ArgumentNullException.ThrowIfNull(root);
        var path = new List<Node>();
        var seen = new HashSet<Node>(ReferenceEqualityComparer.Instance);
        var current = root;
        while (seen.Add(current))
        {
            path.Add(current);
            Node? next = null;
            foreach (var child in Children(current))
            {
                if (Contains(child, offset) && (next == null || Span(child) <= Span(next)))
                {
                    next = child;
                }
            }
            if (next == null)
            {
                break;
            }
            current = next;
        }
        return path;
    }

    private static bool Contains(Node node, int offset) =>
        node.StartOffset >= 0 && node.EndOffset >= node.StartOffset && offset >= node.StartOffset && offset <= node.EndOffset;

    private static int Span(Node node) => node.EndOffset - node.StartOffset;
}

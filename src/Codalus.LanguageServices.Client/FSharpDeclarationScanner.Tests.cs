using System.Text;
using Codalus.LanguageServices.Protocol;
using Range = Codalus.LanguageServices.Protocol.Range;

namespace Codalus.LanguageServices.Client;

/// <summary>
/// The tests of an F# file, from its text (M96, ADR 0153): xUnit's, NUnit's and MSTest's functions and members by their
/// attributes, and Expecto's from the test lists of its <c>[&lt;Tests&gt;]</c> values. They have the type and method names
/// the runners report, so a test found here is the one a run answers for:
/// <list type="bullet">
/// <item>a function of a module is a method of the module's type (<c>Contoso.ShapesTests</c>, <c>Contoso.Outer+Inner</c>;
/// <c>…Module</c> when a type beside it has its name);</item>
/// <item>an Expecto test's lists are its type and its name the method, joined with dots and split at the last one, as the
/// full name its adapter reports is (<c>Shapes.Inner</c>, <c>adds</c>). A test in no list has no type, and a name that isn't a plain
/// string isn't known: those show after a build.</item>
/// </list>
/// </summary>
public static partial class FSharpDeclarationScanner
{
    private static readonly HashSet<string> s_testAttributes = new(StringComparer.Ordinal)
    {
        "Test", "TestCase", "TestCaseSource", "Theory", "Fact", "TestMethod", "DataTestMethod", "Property",
    };

    private static readonly HashSet<string> s_parameterizedAttributes = new(StringComparer.Ordinal)
    {
        "Theory", "TestCase", "TestCaseSource", "DataTestMethod", "DataRow", "DynamicData", "InlineData", "MemberData", "ClassData",
    };

    private static readonly HashSet<string> s_expectoAttributes = new(StringComparer.Ordinal) { "Tests", "PTests", "FTests" };

    /// <summary>Expecto's functions that make a test of a name and a body (each also with <c>p</c> and <c>f</c> before it: pending, focused).</summary>
    private static readonly HashSet<string> s_expectoTests = new(StringComparer.Ordinal)
    {
        "test", "testCase", "testAsync", "testCaseAsync", "testTask", "testCaseTask", "testProperty", "testPropertyWithConfig",
    };

    /// <summary>A module or type (or the file's namespace): what a test in it is named after.</summary>
    private sealed record Scope(int Column, string Name, bool IsNamespace, Range Range, Range Selection)
    {
        public bool Listed { get; set; }
    }

    /// <summary>The tests of an F# source file, each class before its methods, in the order of the file.</summary>
    public static IReadOnlyList<TestCandidate> Tests(string text, string path)
    {
        // Most files have no test: a look for the attributes' names first.
        if (!text.Contains("[<", StringComparison.Ordinal)
            || !(s_testAttributes.Any(a => text.Contains(a, StringComparison.Ordinal)) || text.Contains("Tests", StringComparison.Ordinal)))
        {
            return [];
        }

        var tokens = new Lexer(text, script: false).All();
        var lines = new LineMap(text);
        var found = new List<TestCandidate>();
        var scopes = new Stack<Scope>();
        var attributes = new List<string>();
        var types = TypeNames(text, tokens);
        var afterType = false; // the last declaration was a type: an "and" continues its group
        var typeColumn = 0;
        var column = 0;
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.First)
            {
                column = token.Column;
                while (scopes.TryPeek(out var top) && !top.IsNamespace && top.Column >= column)
                {
                    scopes.Pop();
                }
            }

            if (IsPunct(text, token, '[') && i + 1 < tokens.Count && IsPunct(text, tokens[i + 1], '<') && tokens[i + 1].Start == token.Start + 1)
            {
                i = Attributes(text, tokens, i + 2, attributes);
                continue;
            }

            switch (token.Kind == Kind.Word ? text.AsSpan(token.Start, token.Length) : default)
            {
                case "namespace" when token.First:
                {
                    var (name, next) = DottedName(text, tokens, SkipWords(text, tokens, i + 1));
                    scopes.Clear();
                    scopes.Push(new Scope(-1, name is "global" ? string.Empty : name, true, default!, default!));
                    i = next - 1;
                    attributes.Clear();
                    afterType = false;
                    continue;
                }

                case "module":
                {
                    var start = SkipWords(text, tokens, i + 1);
                    var (name, next) = DottedName(text, tokens, start);
                    if (name.Length == 0)
                    {
                        break;
                    }

                    var nested = next < tokens.Count && IsPunct(text, tokens[next], '=');
                    if (nested && next + 1 < tokens.Count && !tokens[next + 1].First && tokens[next + 1].Kind == Kind.Word && text.AsSpan(tokens[next + 1].Start, tokens[next + 1].Length) is not "begin")
                    {
                        i = next; // an abbreviation: module L = List
                        attributes.Clear();
                        continue;
                    }

                    var container = scopes.TryPeek(out var outer) ? outer.Name : string.Empty;
                    if (attributes.Contains("CompilationRepresentation") || types.Contains((container, name)))
                    {
                        name += "Module";
                    }

                    // A file's own module isn't indented; a nested one's body is.
                    scopes.Push(new Scope(nested ? column : -1, Qualify(scopes, name), false, lines.Range(token, tokens[next - 1]), lines.Range(tokens[start], tokens[next - 1])));
                    i = next - 1;
                    attributes.Clear();
                    afterType = false;
                    continue;
                }

                case "type":
                case "and" when afterType:
                {
                    var start = SkipWords(text, tokens, i + 1);
                    while (start + 1 < tokens.Count && IsPunct(text, tokens[start], '[') && IsPunct(text, tokens[start + 1], '<'))
                    {
                        start = SkipWords(text, tokens, Attributes(text, tokens, start + 2, attributes) + 1); // type [<TestClass>] Name
                    }

                    if (start < tokens.Count && tokens[start].Kind is Kind.Word or Kind.Quoted)
                    {
                        scopes.Push(new Scope(column, Qualify(scopes, Unquoted(text, tokens[start]) + Arity(text, tokens, start + 1)), false, lines.Range(token, tokens[start]), lines.Range(tokens[start], tokens[start])));
                        i = start;
                    }

                    attributes.Clear();
                    afterType = true;
                    typeColumn = column;
                    continue;
                }

                case "let" or "member" or "override" or "default" or "and":
                {
                    afterType &= column > typeColumn; // a type's own let or member: its group goes on
                    if (attributes.Count > 0 && Head(text, tokens, i + 1) is { } head)
                    {
                        var at = tokens.FindIndex(i, t => t.Start == head);
                        if (attributes.Exists(s_testAttributes.Contains) && at >= 0)
                        {
                            Method(token, tokens[at]);
                        }
                        else if (attributes.Exists(s_expectoAttributes.Contains) && at >= 0)
                        {
                            Expecto(text, tokens, at + 1, column, lines, found);
                        }
                    }

                    attributes.Clear();
                    continue;
                }

                case "static" or "abstract" or "inline" or "private" or "internal" or "public" or "async":
                    continue; // between an attribute and what it's on
            }

            attributes.Clear();
        }

        return found;

        void Method(Token keyword, Token name)
        {
            // A file with no module of its own is one named after the file (the last file of a program).
            var scope = scopes.TryPeek(out var top) && !top.IsNamespace ? top
                : top is null ? new Scope(-1, FileModule(path), false, lines.Range(keyword, keyword), lines.Range(keyword, keyword)) : null;
            if (scope is null)
            {
                return; // a function straight in a namespace: not F#
            }

            if (top is null)
            {
                scopes.Push(scope);
            }

            if (!scope.Listed)
            {
                scope.Listed = true;
                var simple = scope.Name[(scope.Name.LastIndexOfAny(['.', '+']) + 1)..];
                found.Add(new TestCandidate(TestCandidateKinds.Class, simple, scope.Name, NamespaceOf(scope.Name), scope.Range, scope.Selection, false));
            }

            found.Add(new TestCandidate(TestCandidateKinds.Method, Unquoted(text, name), scope.Name, NamespaceOf(scope.Name), lines.Range(keyword, name), lines.Range(name, name),
                attributes.Exists(s_parameterizedAttributes.Contains)));
        }
    }

    /// <summary>The tests of an Expecto value: from its name to the end of its declaration.</summary>
    private static void Expecto(string text, List<Token> tokens, int start, int column, LineMap lines, List<TestCandidate> found)
    {
        var end = start;
        while (end < tokens.Count && !(tokens[end].First && tokens[end].Column <= column && !IsPunct(text, tokens[end], ']') && !IsPunct(text, tokens[end], ')')))
        {
            end++;
        }

        for (var i = start; i < end; i++)
        {
            if (tokens[i].Kind == Kind.Word && text.AsSpan(tokens[i].Start, tokens[i].Length) is "testLabel" or "testParam" or "testFixture" or "testFixtureAsync")
            {
                return; // names made of more than the lists and tests themselves
            }
        }

        var lists = new List<(int Depth, string? Name, Token Keyword, Token Title)>();
        var classes = new HashSet<string>(StringComparer.Ordinal);
        (string? Name, Token Keyword, Token Title)? opening = null; // a list, whose bracket is next
        var depth = 0;
        for (var i = start; i < end; i++)
        {
            var token = tokens[i];
            if (IsPunct(text, token, '['))
            {
                depth++;
                if (opening is { } list)
                {
                    lists.Add((depth, list.Name, list.Keyword, list.Title));
                    opening = null;
                }
            }
            else if (IsPunct(text, token, ']'))
            {
                if (lists.Count > 0 && lists[^1].Depth == depth)
                {
                    lists.RemoveAt(lists.Count - 1);
                }

                depth--;
            }
            else if (token.Kind == Kind.Word)
            {
                var word = text.Substring(token.Start, token.Length);
                var plain = word.Length > 1 && word[0] is 'p' or 'f' && word.AsSpan(1).StartsWith("test") ? word[1..] : word;
                if (plain == "testList")
                {
                    opening = i + 1 < end ? (StringValue(text, tokens[i + 1]), token, tokens[i + 1]) : null;
                }
                else if (s_expectoTests.Contains(plain))
                {
                    var at = plain == "testPropertyWithConfig" ? i + 2 : i + 1;
                    if (at < end && StringValue(text, tokens[at]) is { } name && lists.Count > 0 && lists.TrueForAll(l => l.Name is not null))
                    {
                        Add(string.Join('.', lists.Select(l => l.Name).Append(name)), token, tokens[at]);
                    }
                }
            }
        }

        void Add(string fullName, Token keyword, Token name)
        {
            // As the runner's full name is split (the plugin's ManagedNames.FromFullyQualifiedName): the arguments of a
            // test case would start at a parenthesis, and the last dot is before the method.
            var parenthesis = fullName.IndexOf('(', StringComparison.Ordinal);
            var split = parenthesis >= 0 ? fullName[..parenthesis] : fullName;
            var dot = split.LastIndexOf('.');
            if (dot <= 0)
            {
                return;
            }

            var (type, method) = (split[..dot], split[(dot + 1)..]);
            if (classes.Add(type))
            {
                found.Add(new TestCandidate(TestCandidateKinds.Class, type[(type.LastIndexOf('.') + 1)..], type, NamespaceOf(type), lines.Range(lists[^1].Keyword, lists[^1].Title), lines.Range(lists[^1].Title, lists[^1].Title), false));
            }

            found.Add(new TestCandidate(TestCandidateKinds.Method, method, type, NamespaceOf(type), lines.Range(keyword, name), lines.Range(name, name), false));
        }
    }

    private static string FileModule(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        return name.Length == 0 ? name : char.ToUpperInvariant(name[0]) + name[1..];
    }

    private static string Qualify(Stack<Scope> scopes, string name) =>
        !scopes.TryPeek(out var outer) || outer.Name.Length == 0 ? name : outer.Name + (outer.IsNamespace ? "." : "+") + name;

    private static string? NamespaceOf(string type)
    {
        var nested = type.IndexOf('+', StringComparison.Ordinal);
        var dot = (nested < 0 ? type : type[..nested]).LastIndexOf('.');
        return dot <= 0 ? null : type[..dot];
    }

    /// <summary>The types declared, by the scope they're in: a module of the same name gets <c>Module</c> after it.</summary>
    private static HashSet<(string Scope, string Name)> TypeNames(string text, List<Token> tokens)
    {
        var names = new HashSet<(string, string)>();
        var scopes = new Stack<Scope>();
        var column = 0;
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.First)
            {
                column = token.Column;
                while (scopes.TryPeek(out var top) && !top.IsNamespace && top.Column >= column)
                {
                    scopes.Pop();
                }
            }

            var word = token.Kind == Kind.Word ? text.AsSpan(token.Start, token.Length) : default;
            if (word is "namespace" && token.First)
            {
                var (name, _) = DottedName(text, tokens, SkipWords(text, tokens, i + 1));
                scopes.Clear();
                scopes.Push(new Scope(-1, name is "global" ? string.Empty : name, true, default!, default!));
            }
            else if (word is "module" && DottedName(text, tokens, SkipWords(text, tokens, i + 1)) is { Name.Length: > 0 } module)
            {
                scopes.Push(new Scope(module.Next < tokens.Count && IsPunct(text, tokens[module.Next], '=') ? column : -1, Qualify(scopes, module.Name), false, default!, default!));
            }
            else if (word is "type" && SkipWords(text, tokens, i + 1) is var start && start < tokens.Count && tokens[start].Kind is Kind.Word or Kind.Quoted
                && !(start + 1 < tokens.Count && IsPunct(text, tokens[start + 1], '<')))
            {
                names.Add((scopes.TryPeek(out var outer) ? outer.Name : string.Empty, Unquoted(text, tokens[start])));
            }
        }

        return names;
    }

    /// <summary>From inside <c>[&lt;</c>: the attributes' names, without namespaces and <c>Attribute</c>, are added; returns the closing bracket's index.</summary>
    private static int Attributes(string text, List<Token> tokens, int i, List<string> names)
    {
        var starts = true;
        var depth = 0;
        for (; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (IsPunct(text, token, '>') && i + 1 < tokens.Count && IsPunct(text, tokens[i + 1], ']') && tokens[i + 1].Start == token.Start + 1)
            {
                return i + 1;
            }

            if (IsPunct(text, token, '(') || IsPunct(text, token, '['))
            {
                depth++;
            }
            else if (IsPunct(text, token, ')') || IsPunct(text, token, ']'))
            {
                depth--;
            }
            else if (depth == 0 && (token.First || IsPunct(text, token, ';')))
            {
                starts = true;
            }

            if (starts && token.Kind is Kind.Word)
            {
                var (name, next) = DottedName(text, tokens, i);
                var simple = name[(name.LastIndexOf('.') + 1)..];
                names.Add(simple.EndsWith("Attribute", StringComparison.Ordinal) && simple.Length > "Attribute".Length ? simple[..^"Attribute".Length] : simple);
                i = next - 1;
                starts = false;
            }
        }

        return i;
    }

    private static int SkipWords(string text, List<Token> tokens, int i)
    {
        while (i < tokens.Count && tokens[i].Kind == Kind.Word && text.AsSpan(tokens[i].Start, tokens[i].Length) is "rec" or "private" or "internal" or "public")
        {
            i++;
        }

        return i;
    }

    /// <summary><c>A.B.C</c> from a token, and the index after it.</summary>
    private static (string Name, int Next) DottedName(string text, List<Token> tokens, int i)
    {
        var name = new StringBuilder();
        while (i < tokens.Count && tokens[i].Kind is Kind.Word or Kind.Quoted)
        {
            name.Append(Unquoted(text, tokens[i++]));
            if (i + 1 >= tokens.Count || !IsPunct(text, tokens[i], '.') || tokens[i + 1].Kind is not (Kind.Word or Kind.Quoted))
            {
                break;
            }

            name.Append('.');
            i++;
        }

        return (name.ToString(), i);
    }

    /// <summary><c>`2</c> for a type's two parameters.</summary>
    private static string Arity(string text, List<Token> tokens, int i)
    {
        if (i >= tokens.Count || !IsPunct(text, tokens[i], '<'))
        {
            return string.Empty;
        }

        var count = 1;
        for (i++; i < tokens.Count && !IsPunct(text, tokens[i], '>') && !(tokens[i].Kind == Kind.Word && text.AsSpan(tokens[i].Start, tokens[i].Length) is "when"); i++)
        {
            count += IsPunct(text, tokens[i], ',') ? 1 : 0;
        }

        return "`" + count.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private static string Unquoted(string text, Token token) =>
        token.Kind == Kind.Quoted && token.Length >= 4 ? text.Substring(token.Start + 2, token.Length - 4) : text.Substring(token.Start, token.Length);

    /// <summary>A string literal's value, or null for anything else (an interpolated string's isn't in the text).</summary>
    private static string? StringValue(string text, Token token)
    {
        if (token.Kind != Kind.Literal || text[token.Start] is not ('"' or '@'))
        {
            return null;
        }

        var literal = text.AsSpan(token.Start, token.Length);
        if (literal is ['"', '"', '"', .. var raw, '"', '"', '"'])
        {
            return raw.ToString();
        }

        if (literal is ['@', '"', .. var verbatim, '"'])
        {
            return verbatim.ToString().Replace("\"\"", "\"", StringComparison.Ordinal);
        }

        if (literal is not ['"', .. var regular, '"'])
        {
            return null;
        }

        var value = new StringBuilder(regular.Length);
        for (var i = 0; i < regular.Length; i++)
        {
            if (regular[i] != '\\' || i + 1 == regular.Length)
            {
                value.Append(regular[i]);
                continue;
            }

            i++;
            switch (regular[i])
            {
                case 'n':
                    value.Append('\n');
                    break;
                case 't':
                    value.Append('\t');
                    break;
                case 'r':
                    value.Append('\r');
                    break;
                case '"' or '\\' or '\'':
                    value.Append(regular[i]);
                    break;
                case 'u' when i + 4 < regular.Length && ushort.TryParse(regular.Slice(i + 1, 4), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var code):
                    value.Append((char)code);
                    i += 4;
                    break;
                default:
                    value.Append('\\').Append(regular[i]);
                    break;
            }
        }

        return value.ToString();
    }

    private sealed class LineMap(string text)
    {
        private readonly int[] _starts = [0, .. Enumerable.Range(0, text.Length).Where(i => text[i] == '\n').Select(i => i + 1)];

        private Position At(int offset)
        {
            var line = Array.BinarySearch(_starts, offset);
            line = line < 0 ? ~line - 1 : line;
            return new Position(line, offset - _starts[line]);
        }

        public Range Range(Token first, Token last) => new(At(first.Start), At(last.Start + last.Length));
    }
}

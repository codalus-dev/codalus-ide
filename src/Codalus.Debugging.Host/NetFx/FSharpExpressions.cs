using System.Text;

namespace Codalus.Debugging.Host.NetFx;

/// <summary>
/// Reads the F# expressions the debugger evaluates by itself in an F# frame (M97, ADR 0168): literals, names and their
/// members, indexers (<c>xs[0]</c>, <c>xs.[0]</c>), calls with their arguments in parentheses right after the name,
/// <c>not</c>, the operators on numbers, bools and strings, and <c>if … then … else</c>, as the same
/// <see cref="Expr"/>essions C# is read into. The rest of F# (an argument after a space, <c>|></c>, <c>fun</c>,
/// <c>match</c>, a tuple, a list) is an <see cref="UnsupportedExpressionException"/>: the session asks the client to
/// compile it.
/// <para>
/// C#'s <c>==</c>, <c>!=</c> and <c>!</c> before a bool are read too, though F# has none of them: before M97 a condition
/// in an F# file could only be written with them, and the ones saved then go on working.
/// </para>
/// </summary>
internal static class FSharpExpressionParser
{
    private static readonly HashSet<string> s_keywords = new(StringComparer.Ordinal)
    {
        "fun", "function", "match", "with", "when", "let", "rec", "in", "use", "do", "begin", "end", "new", "lazy", "assert", "upcast", "downcast", "typeof",
        "typedefof", "sizeof", "nameof", "try", "finally", "for", "while", "to", "downto", "as", "and", "or", "mod", "of", "type", "yield", "return", "base", "global",
        "inline", "mutable", "struct", "fixed", "select", "async", "task", "seq", "query", "raise", "failwith", "ignore", "Some", "ValueSome", "ValueNone",
    };

    private static readonly string[] s_operators =
    [
        "&&&", "|||", "^^^", "<<<", ">>>", "~~~", ".[",
        "<=", ">=", "<>", "==", "!=", "&&", "||",
        "+", "-", "*", "/", "%", "!", "<", ">", "=", ".", ",", "(", ")", "[", "]",
    ];

    /// <summary>The characters F# makes operators of: one that goes on after what is read here is another operator (<c>|></c>, <c>:?></c>, <c>**</c>, <c>-></c>).</summary>
    private const string OperatorCharacters = "!%&*+-./<=>?@^|~:$";

    private static readonly string[][] s_levels =
    [
        ["||"],
        ["&&"],
        ["=", "<>", "==", "!=", "<", ">", "<=", ">="],
        ["&&&", "|||", "^^^", "<<<", ">>>"],
        ["+", "-"],
        ["*", "/", "%"],
    ];

    /// <summary>The target and the value of <c>target &lt;- value</c>, or null for anything else (an <c>&lt;-</c> further in is the compiler's).</summary>
    public static (string Target, string Value)? Assignment(string text)
    {
        if (text.IndexOf("<-", StringComparison.Ordinal) is var at and > 0 && text[(at + 2)..].Trim() is { Length: > 0 } value)
        {
            try
            {
                if (Parse(text[..at]) is NameExpr or MemberExpr or IndexExpr)
                {
                    return (text[..at].Trim(), value);
                }
            }
            catch (ExpressionException)
            {
                // Not a target: a string's own <-, an if's branch.
            }
        }

        return null;
    }

    /// <summary>F#'s operators as <see cref="ClrEvaluator"/> has them.</summary>
    private static readonly Dictionary<string, string> s_meaning = new(StringComparer.Ordinal)
    {
        ["="] = "==",
        ["<>"] = "!=",
        ["&&&"] = "&",
        ["|||"] = "|",
        ["^^^"] = "^",
        ["<<<"] = "<<",
        [">>>"] = ">>",
    };

    public static Expr Parse(string text)
    {
        var parser = new Parser(Tokenize(text));
        var expression = parser.ParseExpression();
        return parser.AtEnd ? expression : throw Unexpected(parser.Current);
    }

    private enum Kind
    {
        Identifier,
        Quoted,
        Literal,
        Operator,
        End,
    }

    /// <summary><see cref="SpaceBefore"/> and <see cref="SpaceAfter"/>: F# reads <c>f (x)</c> and <c>a -b</c> as an application, <c>f(x)</c> and <c>a - b</c> not.</summary>
    private readonly record struct Token(Kind Kind, string Text, object? Value, bool SpaceBefore, bool SpaceAfter);

    private static UnsupportedExpressionException Unexpected(Token token) =>
        new(token.Kind == Kind.End ? "The expression ends too early." : $"Unexpected '{token.Text}' in the expression.");

    private static List<Token> Tokenize(string text)
    {
        var tokens = new List<Token>();
        var i = 0;
        var space = false;

        void Add(Kind kind, int length, object? value = null, string? name = null)
        {
            var end = i + length;
            tokens.Add(new Token(kind, name ?? text[i..end], value, space, end >= text.Length || char.IsWhiteSpace(text[end])));
            i = end;
            space = false;
        }

        while (i < text.Length)
        {
            var c = text[i];
            if (char.IsWhiteSpace(c))
            {
                space = true;
                i++;
            }
            else if (IsNameStart(c) || (c == '$' && i + 1 < text.Length && (char.IsLetterOrDigit(text[i + 1]) || text[i + 1] == '_')))
            {
                // A name, whose later characters may be quotes (x'), or a pseudo-variable ($exception, an object ID's $1).
                var end = i + 1;
                while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] is '_' or '\''))
                {
                    end++;
                }

                Add(Kind.Identifier, end - i);
            }
            else if (c == '`' && string.CompareOrdinal(text, i, "``", 0, 2) == 0 && text.IndexOf("``", i + 2, StringComparison.Ordinal) is var close and > 0)
            {
                Add(Kind.Quoted, close + 2 - i, name: text[(i + 2)..close]);
            }
            else if (char.IsAsciiDigit(c))
            {
                var (value, length) = ReadNumber(text, i);
                Add(Kind.Literal, length, value);
            }
            else if (c == '"' && string.CompareOrdinal(text, i, "\"\"\"", 0, 3) == 0)
            {
                var end = text.IndexOf("\"\"\"", i + 3, StringComparison.Ordinal);
                if (end < 0)
                {
                    throw new ExpressionException("A string literal isn't closed.");
                }

                Add(Kind.Literal, end + 3 - i, text[(i + 3)..end]);
            }
            else if (c is '"' or '\'' || (c == '@' && i + 1 < text.Length && text[i + 1] == '"'))
            {
                var (value, length) = c == '@' ? ExpressionParser.ReadVerbatim(text, i) : ExpressionParser.ReadQuoted(text, i, c);
                if (i + length < text.Length && text[i + length] == 'B')
                {
                    throw new UnsupportedExpressionException("Byte strings and byte characters aren't read here.");
                }

                Add(Kind.Literal, length, c != '\'' ? value : value.Length == 1 ? value[0] : throw new ExpressionException("A character literal holds one character."));
            }
            else
            {
                var op = s_operators.FirstOrDefault(o => string.CompareOrdinal(text, i, o, 0, o.Length) == 0) ?? throw new UnsupportedExpressionException($"Unexpected '{c}' in the expression.");
                var next = i + op.Length;
                if (OperatorCharacters.Contains(op[^1], StringComparison.Ordinal) && next < text.Length && OperatorCharacters.Contains(text[next], StringComparison.Ordinal)
                    && !(text[next] is '-' or '!' && op is not ("-" or "!" or "." or "<")))
                {
                    throw new UnsupportedExpressionException($"The operator '{op}{text[next]}' isn't read here.");
                }

                Add(Kind.Operator, op.Length);
            }
        }

        tokens.Add(new Token(Kind.End, string.Empty, null, space, true));
        return tokens;
    }

    private static bool IsNameStart(char c) => char.IsLetter(c) || c == '_';

    /// <summary>A number as C#'s reader has it, for the suffixes that mean the same in both (F#'s <c>1l</c> is an int and <c>1y</c> an sbyte).</summary>
    private static (object Value, int Length) ReadNumber(string text, int start)
    {
        var end = start;
        var hex = text[start] == '0' && start + 1 < text.Length && text[start + 1] is 'x' or 'X';
        while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] == '_'
                   || (text[end] == '.' && end + 1 < text.Length && char.IsAsciiDigit(text[end + 1]))
                   || (!hex && text[end] is '+' or '-' && text[end - 1] is 'e' or 'E')))
        {
            end++;
        }

        // 1. is a float in F#, and 1..3 a range.
        if (end < text.Length && text[end] == '.' && (end + 1 == text.Length || !IsNameStart(text[end + 1])))
        {
            throw new UnsupportedExpressionException("A number that ends with a dot isn't read here.");
        }

        var word = text[start..end];
        var suffix = hex ? word[2..].TrimStart([.. "0123456789abcdefABCDEF_"]) : word.TrimStart([.. "0123456789._"]);
        if (suffix.Length > 0 && suffix[0] is 'e' or 'E' && !hex)
        {
            suffix = suffix[1..].TrimStart([.. "+-0123456789"]);
        }
        else if (!hex && suffix.Length > 0 && word is ['0', 'b' or 'B' or 'o' or 'O', ..])
        {
            suffix = word[1] is 'o' or 'O' ? "o" : suffix[1..].TrimStart('0', '1', '_');
        }

        if (suffix is not ("" or "L" or "UL" or "uL" or "u" or "f" or "F" or "m" or "M"))
        {
            throw new UnsupportedExpressionException($"The number '{word}' isn't read here.");
        }

        var (value, length) = ExpressionParser.ReadNumber(text, start);
        return value is uint && suffix.Length == 0 || value is long && suffix.Length == 0
            ? throw new UnsupportedExpressionException($"'{word}' is outside the range of an int.")
            : (value, length);
    }

    private sealed class Parser(List<Token> tokens)
    {
        private int _position;

        public Token Current => tokens[_position];

        public bool AtEnd => Current.Kind == Kind.End;

        private bool Is(string op) => Current.Kind == Kind.Operator && Current.Text == op;

        private bool IsWord(string word) => Current.Kind == Kind.Identifier && Current.Text == word;

        private bool Accept(string op)
        {
            if (Is(op))
            {
                _position++;
                return true;
            }

            return false;
        }

        private void Expect(string op)
        {
            if (!Accept(op))
            {
                throw AtEnd ? new UnsupportedExpressionException($"'{op}' is missing at the end of the expression.") : Unexpected(Current);
            }
        }

        private void ExpectWord(string word)
        {
            if (!IsWord(word))
            {
                throw new UnsupportedExpressionException($"'{word}' was expected after 'if'.");
            }

            _position++;
        }

        public Expr ParseExpression()
        {
            if (tokens.Count == 1)
            {
                throw new ExpressionException("The expression is empty.");
            }

            if (!IsWord("if"))
            {
                return ParseBinary(0);
            }

            _position++;
            var condition = ParseExpression();
            ExpectWord("then");
            var whenTrue = ParseExpression();
            ExpectWord("else");
            return new ConditionalExpr(condition, whenTrue, ParseExpression());
        }

        private Expr ParseBinary(int level)
        {
            if (level == s_levels.Length)
            {
                return ParseUnary();
            }

            var left = ParseBinary(level + 1);
            var compared = false;
            while (Current.Kind == Kind.Operator && s_levels[level].Contains(Current.Text))
            {
                // a -b applies a to -b, and a < b > c is a type argument or a mistake: the compiler's.
                if ((Current is { Text: "-" or "+", SpaceBefore: true, SpaceAfter: false }) || (level == 2 && compared))
                {
                    throw Unexpected(Current);
                }

                compared = true;
                var op = Current.Text;
                _position++;
                left = new BinaryExpr(s_meaning.GetValueOrDefault(op, op), left, ParseBinary(level + 1));
            }

            return left;
        }

        private Expr ParseUnary()
        {
            if (IsWord("not"))
            {
                // A function: its argument is what is next to it, so not a = b compares (not a).
                _position++;
                return new UnaryExpr("!", ParsePostfix(ParsePrimary()));
            }

            if (Current is { Kind: Kind.Operator, Text: "-" or "!" or "~~~", SpaceAfter: false } prefix)
            {
                _position++;
                return new UnaryExpr(prefix.Text == "~~~" ? "~" : prefix.Text, ParseUnary());
            }

            return ParsePostfix(ParsePrimary());
        }

        private Expr ParsePrimary()
        {
            var token = Current;
            switch (token.Kind)
            {
                case Kind.Literal:
                    _position++;
                    return new LiteralExpr(token.Value);
                case Kind.Quoted:
                    _position++;
                    return new NameExpr(token.Text);
                case Kind.Identifier when !s_keywords.Contains(token.Text) && token.Text is not ("if" or "then" or "else" or "elif" or "not"):
                    _position++;
                    return token.Text switch
                    {
                        "true" => new LiteralExpr(true),
                        "false" => new LiteralExpr(false),
                        "null" or "None" => new LiteralExpr(null), // an option's None is null
                        _ => new NameExpr(token.Text),
                    };
                case Kind.Operator when token.Text == "(":
                    _position++;
                    var inner = ParseExpression();
                    Expect(")");
                    return inner;
                default:
                    throw Unexpected(token);
            }
        }

        private Expr ParsePostfix(Expr target)
        {
            while (!Current.SpaceBefore)
            {
                if (Accept("."))
                {
                    if (Current.Kind is not (Kind.Identifier or Kind.Quoted))
                    {
                        throw new UnsupportedExpressionException("A member name was expected after '.'.");
                    }

                    target = new MemberExpr(target, Current.Text);
                    _position++;
                }
                else if (Is("(") && target is NameExpr or MemberExpr)
                {
                    _position++;
                    target = new CallExpr(target, Arguments(")"));
                }
                else if (Accept("[") || Accept(".["))
                {
                    target = new IndexExpr(target, Arguments("]"));
                }
                else
                {
                    break;
                }
            }

            return target;
        }

        private List<Expr> Arguments(string close)
        {
            var arguments = new List<Expr>();
            if (Accept(close))
            {
                return arguments;
            }

            do
            {
                arguments.Add(ParseExpression());
            }
            while (Accept(","));

            Expect(close);
            return arguments;
        }
    }
}

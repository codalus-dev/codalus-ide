// Ported from Godot Engine's servers/rendering/shader_expression.cpp and core/math/expression.cpp, tag 4.8-stable.
// Godot Engine is MIT-licensed: Copyright (c) 2014-present Godot Engine contributors;
// Copyright (c) 2007-2014 Juan Linietsky, Ariel Manzur.
//
// The expression the shader preprocessor evaluates for #if and #elif: ShaderExpression's tokenizer and the part of
// Expression's parser and executor its tokens reach. ShaderExpression's tokens are integers, booleans, identifiers,
// parentheses and the operators, so Expression's dictionaries, arrays, strings, indexing, constructors and built-in
// functions can't occur and aren't ported. Values are Godot's Variant restricted to what can occur (nil, bool, int),
// and Variant::evaluate to its int and bool operators. An identifier (a name no macro replaced) or a call reads from
// 'self', which is null here as in Godot, so it fails to execute and the preprocessor reports a condition error.
// Godot's quirks are kept: '^' and '~' don't end their token (so they're dropped), and '=' alone or '!' at the end
// read Godot's string terminator.

namespace Codalus.GDScript.Shaders;

internal sealed class ShaderExpression
{
    private enum TokenType
    {
        ParenthesisOpen,
        ParenthesisClose,
        Identifier,
        Constant,
        OpEqual,
        OpNotEqual,
        OpLess,
        OpLessEqual,
        OpGreater,
        OpGreaterEqual,
        OpAnd,
        OpOr,
        OpNot,
        OpAdd,
        OpSub,
        OpMul,
        OpDiv,
        OpMod,
        OpShiftLeft,
        OpShiftRight,
        OpBitAnd,
        OpBitOr,
        OpBitXor,
        OpBitInvert,
        Eof,
        Error,
    }

    // Variant::Operator, the ones the tokens reach.
    private enum Op
    {
        Equal,
        NotEqual,
        Less,
        LessEqual,
        Greater,
        GreaterEqual,
        Add,
        Subtract,
        Multiply,
        Divide,
        Negate,
        Module,
        ShiftLeft,
        ShiftRight,
        BitAnd,
        BitOr,
        BitXor,
        BitNegate,
        And,
        Or,
        Not,
        Max,
    }

    internal enum ValueKind
    {
        Nil,
        Bool,
        Int,
    }

    /// <summary>A Variant: nil, a bool or an int.</summary>
    internal readonly record struct Value(ValueKind Kind, long Int)
    {
        public static readonly Value Nil = new(ValueKind.Nil, 0);

        public static Value FromBool(bool value) => new(ValueKind.Bool, value ? 1 : 0);

        public static Value FromInt(long value) => new(ValueKind.Int, value);

        public bool Booleanize() => Kind != ValueKind.Nil && Int != 0;
    }

    private struct Token
    {
        public TokenType Type;
        public Value Value;
        public string Identifier;
    }

    private abstract class ENode;

    private sealed class ConstantNode(Value value) : ENode
    {
        public readonly Value Value = value;
    }

    // NamedIndexNode or CallNode on 'self': both fail to execute without an instance.
    private sealed class SelfNode : ENode;

    private sealed class OperatorNode(Op op, ENode left, ENode? right) : ENode
    {
        public readonly Op Op = op;
        public readonly ENode Left = left;
        public readonly ENode? Right = right;
    }

    private struct ExpressionNode
    {
        public bool IsOp;
        public Op Op;
        public ENode? Node;
    }

    private string _expression = "";
    private int _strOfs;
    private bool _errorSet;
    private string _errorStr = "";
    private ENode? _root;

    public string ErrorText => _errorStr;

    private void SetError(string error)
    {
        if (_errorSet)
        {
            return;
        }
        _errorStr = error;
        _errorSet = true;
    }

    // Godot's String reads its terminator, 0, one past the end.
    private char CharAt(int index) => index < _expression.Length ? _expression[index] : '\0';

    private char GetChar() => _strOfs >= _expression.Length ? '\0' : _expression[_strOfs++];

    private static bool IsIdentifierStart(char c) => CharUtils.IsUnicodeIdentifierStart(c);

    private static bool IsIdentifierContinue(char c) => CharUtils.IsUnicodeIdentifierContinue(c);

    private GodotError GetToken(out Token token)
    {
        token = default;
        while (true)
        {
            var cchar = GetChar();
            var invalidCharacter = false;

            switch (cchar)
            {
                case '\0':
                    token.Type = TokenType.Eof;
                    return GodotError.Ok;
                case '{':
                case '}':
                case '[':
                case ']':
                case ',':
                case ':':
                case '$':
                case '\'':
                case '"':
                    invalidCharacter = true;
                    break;
                case '(':
                    token.Type = TokenType.ParenthesisOpen;
                    return GodotError.Ok;
                case ')':
                    token.Type = TokenType.ParenthesisClose;
                    return GodotError.Ok;
                case '=':
                    cchar = GetChar();
                    if (cchar == '=')
                    {
                        token.Type = TokenType.OpEqual;
                    }
                    else
                    {
                        SetError("Expected '='.");
                        token.Type = TokenType.Error;
                        return GodotError.ParseError;
                    }
                    return GodotError.Ok;
                case '!':
                    if (CharAt(_strOfs) == '=')
                    {
                        token.Type = TokenType.OpNotEqual;
                        _strOfs++;
                    }
                    else
                    {
                        token.Type = TokenType.OpNot;
                    }
                    return GodotError.Ok;
                case '>':
                    if (CharAt(_strOfs) == '=')
                    {
                        token.Type = TokenType.OpGreaterEqual;
                        _strOfs++;
                    }
                    else if (CharAt(_strOfs) == '>')
                    {
                        token.Type = TokenType.OpShiftRight;
                        _strOfs++;
                    }
                    else
                    {
                        token.Type = TokenType.OpGreater;
                    }
                    return GodotError.Ok;
                case '<':
                    if (CharAt(_strOfs) == '=')
                    {
                        token.Type = TokenType.OpLessEqual;
                        _strOfs++;
                    }
                    else if (CharAt(_strOfs) == '<')
                    {
                        token.Type = TokenType.OpShiftLeft;
                        _strOfs++;
                    }
                    else
                    {
                        token.Type = TokenType.OpLess;
                    }
                    return GodotError.Ok;
                case '+':
                    token.Type = TokenType.OpAdd;
                    return GodotError.Ok;
                case '-':
                    token.Type = TokenType.OpSub;
                    return GodotError.Ok;
                case '/':
                    token.Type = TokenType.OpDiv;
                    return GodotError.Ok;
                case '*':
                    token.Type = TokenType.OpMul;
                    return GodotError.Ok;
                case '%':
                    token.Type = TokenType.OpMod;
                    return GodotError.Ok;
                case '&':
                    if (CharAt(_strOfs) == '&')
                    {
                        token.Type = TokenType.OpAnd;
                        _strOfs++;
                    }
                    else
                    {
                        token.Type = TokenType.OpBitAnd;
                    }
                    return GodotError.Ok;
                case '|':
                    if (CharAt(_strOfs) == '|')
                    {
                        token.Type = TokenType.OpOr;
                        _strOfs++;
                    }
                    else
                    {
                        token.Type = TokenType.OpBitOr;
                    }
                    return GodotError.Ok;
                case '^':
                    // Godot breaks here instead of returning, so the next token replaces this one.
                    token.Type = TokenType.OpBitXor;
                    break;
                case '~':
                    token.Type = TokenType.OpBitInvert;
                    break;
                default:
                {
                    if (cchar <= 32)
                    {
                        break;
                    }

                    var nextChar = _strOfs >= _expression.Length ? '\0' : _expression[_strOfs];
                    if (CharUtils.IsDigit(cchar))
                    {
                        return ReadNumber(cchar, nextChar, out token);
                    }
                    else if (IsIdentifierStart(cchar))
                    {
                        var idBuilder = new System.Text.StringBuilder().Append(cchar);
                        cchar = GetChar();

                        while (IsIdentifierContinue(cchar))
                        {
                            idBuilder.Append(cchar);
                            cchar = GetChar();
                        }

                        // Go back one. At the end GetChar didn't move, so this steps into the identifier, as in Godot.
                        _strOfs--;
                        var id = idBuilder.ToString();

                        if (id == "true")
                        {
                            token.Type = TokenType.Constant;
                            token.Value = Value.FromBool(true);
                        }
                        else if (id == "false")
                        {
                            token.Type = TokenType.Constant;
                            token.Value = Value.FromBool(false);
                        }
                        else
                        {
                            token.Type = TokenType.Identifier;
                            token.Identifier = id;
                        }

                        return GodotError.Ok;
                    }
                    else
                    {
                        invalidCharacter = true;
                    }
                    break;
                }
            }
            if (invalidCharacter)
            {
                SetError("Unexpected character.");
                token.Type = TokenType.Error;
                return GodotError.ParseError;
            }
        }
    }

    private GodotError ReadNumber(char cchar, char nextChar, out Token token)
    {
        token = default;
        const int ReadingInt = 1;
        const int ReadingHex = 2;
        const int ReadingBin = 3;
        const int ReadingDec = 4;
        const int ReadingExp = 5;
        const int ReadingDone = 6;

        var num = new System.Text.StringBuilder();
        var reading = ReadingInt;

        var c = cchar;
        var expSign = false;
        var expBeg = false;
        var binBeg = false;
        var hexBeg = false;
        var isFloat = false;
        var isFirstChar = true;

        while (true)
        {
            switch (reading)
            {
                case ReadingInt:
                    if (CharUtils.IsDigit(c))
                    {
                        if (isFirstChar && c == '0')
                        {
                            if (nextChar is 'b' or 'B')
                            {
                                reading = ReadingBin;
                            }
                            else if (nextChar is 'x' or 'X')
                            {
                                reading = ReadingHex;
                            }
                        }
                    }
                    else if (c == '.')
                    {
                        reading = ReadingDec;
                        isFloat = true;
                    }
                    else if (c is 'e' or 'E')
                    {
                        reading = ReadingExp;
                        isFloat = true;
                    }
                    else
                    {
                        reading = ReadingDone;
                    }
                    if (isFloat)
                    {
                        SetError("Floating-point number operations are not supported by the shader preprocessor.");
                        token.Type = TokenType.Error;
                        return GodotError.ParseError;
                    }
                    break;
                case ReadingBin:
                    if (binBeg && !CharUtils.IsBinaryDigit(c))
                    {
                        reading = ReadingDone;
                    }
                    else if (c is 'b' or 'B')
                    {
                        binBeg = true;
                    }
                    break;
                case ReadingHex:
                    if (hexBeg && !CharUtils.IsHexDigit(c))
                    {
                        reading = ReadingDone;
                    }
                    else if (c is 'x' or 'X')
                    {
                        hexBeg = true;
                    }
                    break;
                case ReadingDec:
                    if (CharUtils.IsDigit(c))
                    {
                    }
                    else if (c is 'e' or 'E')
                    {
                        reading = ReadingExp;
                    }
                    else
                    {
                        reading = ReadingDone;
                    }
                    break;
                case ReadingExp:
                    if (CharUtils.IsDigit(c))
                    {
                        expBeg = true;
                    }
                    else if (c is '-' or '+' && !expSign && !expBeg)
                    {
                        expSign = true;
                    }
                    else
                    {
                        reading = ReadingDone;
                    }
                    break;
            }

            if (reading == ReadingDone)
            {
                break;
            }
            num.Append(c);
            c = GetChar();
            isFirstChar = false;
        }

        if (c != '\0')
        {
            _strOfs--;
        }

        token.Type = TokenType.Constant;

        var text = num.ToString();
        if (binBeg)
        {
            token.Value = Value.FromInt(GodotString.BinToInt(text));
        }
        else if (hexBeg)
        {
            token.Value = Value.FromInt(GodotString.HexToInt(text));
        }
        else
        {
            token.Value = Value.FromInt(GodotString.ToInt(text));
        }
        return GodotError.Ok;
    }

    private ENode? ParseExpression()
    {
        List<ExpressionNode> expressionNodes = [];

        while (true)
        {
            // Keep appending stuff to expression.
            ENode? expr;

            GetToken(out var tk);
            if (_errorSet)
            {
                return null;
            }

            switch (tk.Type)
            {
                case TokenType.ParenthesisOpen:
                {
                    // A subexpression.
                    var e = ParseExpression();
                    if (_errorSet)
                    {
                        return null;
                    }
                    GetToken(out tk);
                    if (tk.Type != TokenType.ParenthesisClose)
                    {
                        SetError("Expected ')'");
                        return null;
                    }

                    expr = e;
                    break;
                }
                case TokenType.Identifier:
                {
                    var cofs = _strOfs;
                    GetToken(out tk);
                    if (tk.Type == TokenType.ParenthesisOpen)
                    {
                        // Function call.
                        while (true)
                        {
                            var cofs2 = _strOfs;
                            GetToken(out tk);
                            if (tk.Type == TokenType.ParenthesisClose)
                            {
                                break;
                            }
                            _strOfs = cofs2; // Revert.
                            // Parse an expression.
                            var subexpr = ParseExpression();
                            if (subexpr == null)
                            {
                                return null;
                            }

                            cofs2 = _strOfs;
                            GetToken(out tk);
                            if (tk.Type == TokenType.ParenthesisClose)
                            {
                                _strOfs = cofs2;
                            }
                            else
                            {
                                // ShaderExpression has no ',' token.
                                SetError("Expected ',' or ')'");
                            }
                        }
                    }
                    else
                    {
                        // Named indexing.
                        _strOfs = cofs;
                    }
                    expr = new SelfNode();
                    break;
                }
                case TokenType.Constant:
                    expr = new ConstantNode(tk.Value);
                    break;
                case TokenType.OpSub:
                    expressionNodes.Add(new ExpressionNode { IsOp = true, Op = Op.Negate });
                    continue;
                case TokenType.OpNot:
                    expressionNodes.Add(new ExpressionNode { IsOp = true, Op = Op.Not });
                    continue;
                default:
                    SetError("Expected expression.");
                    return null;
            }

            // Before going to operators, must check indexing! ShaderExpression has no '[' or '.' token.
            {
                var cofs2 = _strOfs;
                GetToken(out _);
                if (_errorSet)
                {
                    return null;
                }
                _strOfs = cofs2;
            }

            // Push expression.
            expressionNodes.Add(new ExpressionNode { IsOp = false, Node = expr });

            // Ok finally look for an operator.

            var opOfs = _strOfs;
            GetToken(out tk);
            if (_errorSet)
            {
                return null;
            }

            var op = tk.Type switch
            {
                TokenType.OpEqual => Op.Equal,
                TokenType.OpNotEqual => Op.NotEqual,
                TokenType.OpLess => Op.Less,
                TokenType.OpLessEqual => Op.LessEqual,
                TokenType.OpGreater => Op.Greater,
                TokenType.OpGreaterEqual => Op.GreaterEqual,
                TokenType.OpAnd => Op.And,
                TokenType.OpOr => Op.Or,
                TokenType.OpNot => Op.Not,
                TokenType.OpAdd => Op.Add,
                TokenType.OpSub => Op.Subtract,
                TokenType.OpMul => Op.Multiply,
                TokenType.OpDiv => Op.Divide,
                TokenType.OpMod => Op.Module,
                TokenType.OpShiftLeft => Op.ShiftLeft,
                TokenType.OpShiftRight => Op.ShiftRight,
                TokenType.OpBitAnd => Op.BitAnd,
                TokenType.OpBitOr => Op.BitOr,
                TokenType.OpBitXor => Op.BitXor,
                TokenType.OpBitInvert => Op.BitNegate,
                _ => Op.Max,
            };

            if (op == Op.Max)
            {
                // Stop appending stuff.
                _strOfs = opOfs;
                break;
            }

            // Push operator and go on.
            expressionNodes.Add(new ExpressionNode { IsOp = true, Op = op });
        }

        // Reduce the set of expressions and place them in an operator tree, respecting precedence.

        while (expressionNodes.Count > 1)
        {
            var nextOp = -1;
            var minPriority = 0xFFFFF;
            var isUnary = false;

            for (var i = 0; i < expressionNodes.Count; i++)
            {
                if (!expressionNodes[i].IsOp)
                {
                    continue;
                }

                var unary = false;
                int priority;
                switch (expressionNodes[i].Op)
                {
                    case Op.BitNegate:
                        priority = 1;
                        unary = true;
                        break;
                    case Op.Negate:
                        priority = 2;
                        unary = true;
                        break;
                    case Op.Multiply:
                    case Op.Divide:
                    case Op.Module:
                        priority = 3;
                        break;
                    case Op.Add:
                    case Op.Subtract:
                        priority = 4;
                        break;
                    case Op.ShiftLeft:
                    case Op.ShiftRight:
                        priority = 5;
                        break;
                    case Op.BitAnd:
                        priority = 6;
                        break;
                    case Op.BitXor:
                        priority = 7;
                        break;
                    case Op.BitOr:
                        priority = 8;
                        break;
                    case Op.Less:
                    case Op.LessEqual:
                    case Op.Greater:
                    case Op.GreaterEqual:
                    case Op.Equal:
                    case Op.NotEqual:
                        priority = 9;
                        break;
                    case Op.Not:
                        priority = 12;
                        unary = true;
                        break;
                    case Op.And:
                        priority = 13;
                        break;
                    case Op.Or:
                        priority = 14;
                        break;
                    default:
                        SetError("Parser bug, invalid operator in expression: " + (int)expressionNodes[i].Op);
                        return null;
                }

                if (priority < minPriority)
                {
                    // < is used for left to right (default)
                    // <= is used for right to left
                    nextOp = i;
                    minPriority = priority;
                    isUnary = unary;
                }
            }

            if (nextOp == -1)
            {
                SetError("Yet another parser bug....");
                return null;
            }

            // OK! create operator..
            if (isUnary)
            {
                var exprPos = nextOp;
                while (expressionNodes[exprPos].IsOp)
                {
                    exprPos++;
                    if (exprPos == expressionNodes.Count)
                    {
                        // Can happen..
                        SetError("Unexpected end of expression...");
                        return null;
                    }
                }

                // Consecutively do unary operators.
                for (var i = exprPos - 1; i >= nextOp; i--)
                {
                    var op = new OperatorNode(expressionNodes[i].Op, expressionNodes[i + 1].Node!, null);
                    expressionNodes[i] = new ExpressionNode { IsOp = false, Node = op };
                    expressionNodes.RemoveAt(i + 1);
                }
            }
            else
            {
                if (nextOp < 1 || nextOp >= expressionNodes.Count - 1)
                {
                    SetError("Parser bug...");
                    return null;
                }

                if (expressionNodes[nextOp - 1].IsOp)
                {
                    SetError("Parser bug...");
                    return null;
                }

                if (expressionNodes[nextOp + 1].IsOp)
                {
                    // This is not invalid and can really appear
                    // but it becomes invalid anyway because no binary op
                    // can be followed by a unary op in a valid combination,
                    // due to how precedence works, unaries will always disappear first.

                    SetError("Unexpected two consecutive operators.");
                    return null;
                }

                var op = new OperatorNode(expressionNodes[nextOp].Op, expressionNodes[nextOp - 1].Node!, expressionNodes[nextOp + 1].Node!);

                // Replace all 3 nodes by this operator and make it an expression.
                expressionNodes[nextOp - 1] = new ExpressionNode { IsOp = false, Node = op };
                expressionNodes.RemoveAt(nextOp);
                expressionNodes.RemoveAt(nextOp);
            }
        }

        return expressionNodes[0].Node;
    }

    /// <summary>Godot's <c>Expression::parse</c> with no input names.</summary>
    public GodotError Parse(string expression)
    {
        _errorStr = "";
        _errorSet = false;
        _strOfs = 0;

        _expression = expression;
        _root = ParseExpression();

        if (_errorSet)
        {
            _root = null;
            return GodotError.InvalidParameter;
        }

        return GodotError.Ok;
    }

    /// <summary>Godot's <c>Expression::execute</c> with no inputs and no base instance: nil when it fails.</summary>
    public Value Execute()
    {
        if (_errorSet || _root == null)
        {
            return Value.Nil;
        }
        return Execute(_root, out var result) ? result : Value.Nil;
    }

    private static bool Execute(ENode node, out Value result)
    {
        result = Value.Nil;
        switch (node)
        {
            case ConstantNode constant:
                result = constant.Value;
                return true;
            case SelfNode:
                // "self can't be used because instance is null (not passed)"
                return false;
            case OperatorNode op:
            {
                if (!Execute(op.Left, out var a))
                {
                    return false;
                }
                var b = Value.Nil;
                if (op.Right != null && !Execute(op.Right, out b))
                {
                    return false;
                }
                return Evaluate(op.Op, a, b, out result);
            }
        }
        return false;
    }

    // Variant::evaluate for the nil, bool and int operands the expression can produce.
    private static bool Evaluate(Op op, Value a, Value b, out Value result)
    {
        result = Value.Nil;
        switch (op)
        {
            case Op.And:
                result = Value.FromBool(a.Booleanize() && b.Booleanize());
                return true;
            case Op.Or:
                result = Value.FromBool(a.Booleanize() || b.Booleanize());
                return true;
            case Op.Not:
                result = Value.FromBool(!a.Booleanize());
                return true;
            case Op.Negate:
                if (a.Kind != ValueKind.Int)
                {
                    return false;
                }
                result = Value.FromInt(unchecked(-a.Int));
                return true;
            case Op.BitNegate:
                if (a.Kind != ValueKind.Int)
                {
                    return false;
                }
                result = Value.FromInt(~a.Int);
                return true;
        }

        if (a.Kind == ValueKind.Bool && b.Kind == ValueKind.Bool)
        {
            switch (op)
            {
                case Op.Equal:
                    result = Value.FromBool(a.Int == b.Int);
                    return true;
                case Op.NotEqual:
                    result = Value.FromBool(a.Int != b.Int);
                    return true;
                case Op.Less:
                    result = Value.FromBool(a.Int < b.Int);
                    return true;
                case Op.LessEqual:
                    result = Value.FromBool(a.Int <= b.Int);
                    return true;
                case Op.Greater:
                    result = Value.FromBool(a.Int > b.Int);
                    return true;
                case Op.GreaterEqual:
                    result = Value.FromBool(a.Int >= b.Int);
                    return true;
            }
            return false;
        }

        if (a.Kind != ValueKind.Int || b.Kind != ValueKind.Int)
        {
            return false;
        }

        var x = a.Int;
        var y = b.Int;
        switch (op)
        {
            case Op.Equal:
                result = Value.FromBool(x == y);
                return true;
            case Op.NotEqual:
                result = Value.FromBool(x != y);
                return true;
            case Op.Less:
                result = Value.FromBool(x < y);
                return true;
            case Op.LessEqual:
                result = Value.FromBool(x <= y);
                return true;
            case Op.Greater:
                result = Value.FromBool(x > y);
                return true;
            case Op.GreaterEqual:
                result = Value.FromBool(x >= y);
                return true;
            case Op.Add:
                result = Value.FromInt(unchecked(x + y));
                return true;
            case Op.Subtract:
                result = Value.FromInt(unchecked(x - y));
                return true;
            case Op.Multiply:
                result = Value.FromInt(unchecked(x * y));
                return true;
            case Op.Divide:
                if (y == 0)
                {
                    return false; // "Division by zero error"
                }
                result = Value.FromInt(x == long.MinValue && y == -1 ? long.MinValue : x / y);
                return true;
            case Op.Module:
                if (y == 0)
                {
                    return false; // "Modulo by zero error"
                }
                result = Value.FromInt(y == -1 ? 0 : x % y);
                return true;
            case Op.ShiftLeft:
                if (x < 0 || y < 0)
                {
                    return false; // "Invalid operands for bit shifting. Only positive operands are supported."
                }
                result = Value.FromInt(x << (int)(y & 63));
                return true;
            case Op.ShiftRight:
                if (x < 0 || y < 0)
                {
                    return false;
                }
                result = Value.FromInt(x >> (int)(y & 63));
                return true;
            case Op.BitAnd:
                result = Value.FromInt(x & y);
                return true;
            case Op.BitOr:
                result = Value.FromInt(x | y);
                return true;
            case Op.BitXor:
                result = Value.FromInt(x ^ y);
                return true;
        }
        return false;
    }
}

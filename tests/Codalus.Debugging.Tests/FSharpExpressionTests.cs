using Codalus.Debugging.Host.NetFx;

namespace Codalus.Debugging.Tests;

/// <summary>M97 (ADR 0168): what the Codalus debugger reads of F# by itself, and what it leaves to the F# compiler.</summary>
public sealed class FSharpExpressionTests
{
    [Theory]
    [InlineData("a = b", "Binary(==, Name(a), Name(b))")]
    [InlineData("a <> 1", "Binary(!=, Name(a), 1)")]
    [InlineData("a=-1", "Binary(==, Name(a), Unary(-, 1))")]
    [InlineData("not a && b || c", "Binary(||, Binary(&&, Unary(!, Name(a)), Name(b)), Name(c))")]
    [InlineData("not a.IsEmpty", "Unary(!, Member(Name(a), IsEmpty))")]
    [InlineData("not (x = 1)", "Unary(!, Binary(==, Name(x), 1))")]
    [InlineData("a &&& 1 = 0", "Binary(==, Binary(&, Name(a), 1), 0)")]
    [InlineData("a ||| b ^^^ c <<< 2", "Binary(<<, Binary(^, Binary(|, Name(a), Name(b)), Name(c)), 2)")]
    [InlineData("~~~a >>> 1", "Binary(>>, Unary(~, Name(a)), 1)")]
    [InlineData("1 + 2 * 3 - x", "Binary(-, Binary(+, 1, Binary(*, 2, 3)), Name(x))")]
    [InlineData("a-b", "Binary(-, Name(a), Name(b))")]
    [InlineData("xs[0].Name", "Member(Index(Name(xs), [0]), Name)")]
    [InlineData("xs.[i + 1]", "Index(Name(xs), [Binary(+, Name(i), 1)])")]
    [InlineData("grid[1, 2]", "Index(Name(grid), [1, 2])")]
    [InlineData("name.Substring(1, 2).Length", "Member(Call(Member(Name(name), Substring), [1, 2]), Length)")]
    [InlineData("area(shape)", "Call(Name(area), [Name(shape)])")]
    [InlineData("if a then 1 else if b then 2 else 3", "Conditional(Name(a), 1, Conditional(Name(b), 2, 3))")]
    [InlineData("x'.Value", "Member(Name(x'), Value)")]
    [InlineData("``total area``.Value", "Member(Name(total area), Value)")]
    [InlineData("opt = None", "Binary(==, Name(opt), null)")]
    [InlineData("a == b", "Binary(==, Name(a), Name(b))")]
    [InlineData("a != null", "Binary(!=, Name(a), null)")]
    [InlineData("!done", "Unary(!, Name(done))")]
    [InlineData("$exception.Message", "Member(Name($exception), Message)")]
    public void Reads_fsharp_with_its_precedence(string text, string expected) =>
        Assert.Equal(expected, NetFxExpressionTests.Show(FSharpExpressionParser.Parse(text)));

    [Theory]
    [InlineData("42", 42)]
    [InlineData("42L", 42L)]
    [InlineData("42u", 42u)]
    [InlineData("42UL", 42UL)]
    [InlineData("0xFF", 255)]
    [InlineData("0xFFL", 255L)]
    [InlineData("0b101", 5)]
    [InlineData("1.5", 1.5)]
    [InlineData("1.5f", 1.5f)]
    [InlineData("2e-3", 0.002)]
    [InlineData("'a'", 'a')]
    [InlineData("\"a\\tb\"", "a\tb")]
    [InlineData("@\"C:\\x\"", "C:\\x")]
    [InlineData("\"\"\"say \"hi\\n\" now\"\"\"", "say \"hi\\n\" now")]
    [InlineData("true", true)]
    [InlineData("None", null)]
    public void Reads_literals(string text, object? expected)
    {
        var literal = Assert.IsType<LiteralExpr>(FSharpExpressionParser.Parse(text));
        Assert.Equal(expected, literal.Value);
        Assert.Equal(expected?.GetType(), literal.Value?.GetType());
    }

    /// <summary>The rest of F# goes to the compiler, never to a reading that means something else.</summary>
    [Theory]
    [InlineData("shapes |> List.length")]
    [InlineData("List.length shapes")]
    [InlineData("area (shape)")]
    [InlineData("a -b")]
    [InlineData("xs [0]")]
    [InlineData("fun x -> x")]
    [InlineData("match x with _ -> 1")]
    [InlineData("Some 4")]
    [InlineData("Some(4)")]
    [InlineData("a, b")]
    [InlineData("(a, b)")]
    [InlineData("[1; 2]")]
    [InlineData("typeof<int>")]
    [InlineData("Box<int>(3)")]
    [InlineData("a :> obj")]
    [InlineData("a :: b")]
    [InlineData("a <- 3")]
    [InlineData("a<-3")]
    [InlineData("a >> b")]
    [InlineData("2 ** 3")]
    [InlineData("1y")]
    [InlineData("1l")]
    [InlineData("1ul")]
    [InlineData("1.")]
    [InlineData("1..3")]
    [InlineData("3000000000")]
    [InlineData("\"a\"B")]
    [InlineData("$\"{a}\"")]
    [InlineData("xs[1..]")]
    [InlineData("a.")]
    [InlineData("a =")]
    [InlineData("if a then b")]
    [InlineData("curried(1)(2)(3")]
    public void Leaves_the_rest_to_the_compiler(string text) =>
        Assert.Throws<UnsupportedExpressionException>(() => FSharpExpressionParser.Parse(text));

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("\"open")]
    [InlineData("\"\"\"open\"")]
    public void Says_what_is_wrong_in_any_reading(string text) =>
        Assert.Equal(typeof(ExpressionException), Assert.ThrowsAny<ExpressionException>(() => FSharpExpressionParser.Parse(text)).GetType());
}

using System.Text;
using Codalus.GDScript.Shaders;

namespace Codalus.GDScript.Tests.Shaders;

/// <summary>
/// The shader preprocessor. The first cases are Godot's own (tests/servers/rendering/test_shader_preprocessor.cpp,
/// tag 4.8-stable; Godot Engine is MIT-licensed: Copyright (c) 2014-present Godot Engine contributors;
/// Copyright (c) 2007-2014 Juan Linietsky, Ariel Manzur), compared the way Godot compares them.
/// </summary>
public sealed class ShaderPreprocessorTests
{
    private const string Path = "res://shaders/water.gdshader";

    private static ShaderPreprocessor.Result Preprocess(string code, ShaderIncludeResolver? include = null, string path = "file.gdshader") =>
        new ShaderPreprocessor().PreprocessForEditor(code, path, include);

    private static string PreprocessOk(string code)
    {
        var result = Preprocess(code);
        Assert.True(result.Error == GodotError.Ok, result.ErrorText);
        return result.Code;
    }

    // Godot's compact_spaces: the preprocessor changes indentation and inserts spaces around macros.
    private static bool IsVariableChar(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';

    private static bool IsOperatorChar(char c) => c is '*' or '+' or '-' or '/' or (>= '<' and <= '>');

    private static string RemoveSpaces(string line)
    {
        var sb = new StringBuilder();
        var last = '\0';
        var hasRemoved = false;
        foreach (var c in line)
        {
            if (c is ' ' or '\t')
            {
                hasRemoved = true;
                continue;
            }
            if (hasRemoved)
            {
                if ((IsVariableChar(c) && IsVariableChar(last)) || (IsOperatorChar(c) && IsOperatorChar(last)))
                {
                    sb.Append(' ');
                }
                hasRemoved = false;
            }
            sb.Append(c);
            last = c;
        }
        return sb.ToString();
    }

    private static string CompactSpaces(string code) =>
        string.Join('\n', code.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(l => l != " ").Select(RemoveSpaces));

    private static void AssertShaderEqual(string expected, string actual) => Assert.Equal(CompactSpaces(expected), CompactSpaces(actual));

    [Fact]
    public void Simple_defines()
    {
        var result = PreprocessOk(
            "#define X 1.0 // comment\n" +
            "#define Y mix\n" +
            "#define Z X\n" +
            "\n" +
            "#define func0 \\\n" +
            "  vec3 my_fun(vec3 arg) {\\\n" +
            "    return pow(arg, 2.2);\\\n" +
            "  }\n" +
            "\n" +
            "func0\n" +
            "\n" +
            "fragment() {\n" +
            "  ALBEDO = vec3(X);\n" +
            "  float x = Y(0., Z, X);\n" +
            "  #undef X\n" +
            "  float X = x;\n" +
            "  x = -Z;\n" +
            "}\n");

        AssertShaderEqual(
            "vec3 my_fun(vec3 arg) { return pow(arg, 2.2); }\n" +
            "\n" +
            "fragment() {\n" +
            "  ALBEDO = vec3( 1.0 );\n" +
            "  float x = mix(0., 1.0 , 1.0 );\n" +
            "  float X = x;\n" +
            "  x = -X;\n" +
            "}\n",
            result);
    }

    [Fact]
    public void Avoid_merging_adjacent_tokens()
    {
        var result = PreprocessOk(
            "#define X -10\n" +
            "#define Y(s) s\n" +
            "\n" +
            "fragment() {\n" +
            "  float v = 1.0-X-Y(-2);\n" +
            "}\n");

        AssertShaderEqual("fragment() {\n  float v = 1.0 - -10 - -2;\n}\n", result);
    }

    [Fact]
    public void Complex_defines()
    {
        var result = PreprocessOk(
            "const float X = 2.0;\n" +
            "#define A(X) X*2.\n" +
            "#define X 1.0\n" +
            "#define Y Z(X, W)\n" +
            "#define Z max\n" +
            "#define C(X, Y) Z(A(Y), B(X))\n" +
            "#define W -X\n" +
            "#define B(X) X*3.\n" +
            "\n" +
            "fragment() {\n" +
            "  float x = Y;\n" +
            "  float y = C(5., 7.0);\n" +
            "}\n");

        AssertShaderEqual(
            "const float X = 2.0;\n" +
            "fragment() {\n" +
            "  float x = max(1.0, - 1.0);\n" +
            "  float y = max(7.0*2. , 5.*3.);\n" +
            "}\n",
            result);
    }

    [Fact]
    public void Concatenation()
    {
        var result = PreprocessOk(
            "fragment() {\n" +
            "  #define X 1 // this is fine ##\n" +
            "  #define y 2\n" +
            "  #define z 3##.## 1## 4 ## 59\n" +
            "  #define Z(y) X ## y\n" +
            "  #define Z2(y) y##X\n" +
            "  #define W(y) X, y\n" +
            "  #define A(x) fl## oat a = 1##x ##.3  ##  x\n" +
            "  #define C(x, y) x##.##y\n" +
            "  #define J(x) x##=\n" +
            "  float Z(y) = 1.2;\n" +
            "  float Z(z) = 2.3;\n" +
            "  float Z2(y) = z;\n" +
            "  float Z2(z) = 2.3;\n" +
            "  int b = max(W(3));\n" +
            "  Xy J(+) b J(=) 3 ? 0.1 : 0.2;\n" +
            "  A(9);\n" +
            "  Xy = C(X, y);\n" +
            "}\n");

        AssertShaderEqual(
            "fragment() {\n" +
            "  float Xy = 1.2;\n" +
            "  float Xz = 2.3;\n" +
            "  float yX = 3.1459;\n" +
            "  float zX = 2.3;\n" +
            "  int b = max(1, 3);\n" +
            "  Xy += b == 3 ? 0.1 : 0.2;\n" +
            "  float a = 19.39;\n" +
            "  Xy = 1.2;\n" +
            "}\n",
            result);
    }

    [Fact]
    public void Nested_concatenation_does_not_expand_adjacent_macros_as_in_Godot()
    {
        var result = PreprocessOk(
            "fragment() {\n" +
            "  vec2 X = vec2(0);\n" +
            "  #define X 1\n" +
            "  #define y 2\n" +
            "  #define B(x, y) C(x, y)\n" +
            "  #define C(x, y) x##.##y\n" +
            "  C(X, y) = B(X, y);\n" +
            "}\n");

        Assert.NotEqual(CompactSpaces("fragment() {\n  vec2 X = vec2(0);\n  X.y = 1.2;\n}\n"), CompactSpaces(result));
    }

    [Fact]
    public void Concatenation_sorting_network()
    {
        var result = PreprocessOk(
            "fragment() {\n" +
            "  #define ARR(X) test##X\n" +
            "  #define ACMP(a, b) ARR(a) > ARR(b)\n" +
            "  #define ASWAP(a, b) tmp = ARR(b); ARR(b) = ARR(a); ARR(a) = tmp;\n" +
            "  #define ACSWAP(a, b) if(ACMP(a, b)) { ASWAP(a, b) }\n" +
            "  float test0 = 1.2;\n" +
            "  float test1 = 0.34;\n" +
            "  float test3 = 0.8;\n" +
            "  float test4 = 2.9;\n" +
            "  float tmp;\n" +
            "  ACSWAP(0,2)\n" +
            "  ACSWAP(1,3)\n" +
            "  ACSWAP(0,1)\n" +
            "  ACSWAP(2,3)\n" +
            "  ACSWAP(1,2)\n" +
            "}\n");

        AssertShaderEqual(
            "fragment() {\n" +
            "  float test0 = 1.2;\n" +
            "  float test1 = 0.34;\n" +
            "  float test3 = 0.8;\n" +
            "  float test4 = 2.9;\n" +
            "  float tmp;\n" +
            "  if(test0 > test2) { tmp = test2; test2 = test0; test0 = tmp; }\n" +
            "  if(test1 > test3) { tmp = test3; test3 = test1; test1 = tmp; }\n" +
            "  if(test0 > test1) { tmp = test1; test1 = test0; test0 = tmp; }\n" +
            "  if(test2 > test3) { tmp = test3; test3 = test2; test2 = tmp; }\n" +
            "  if(test1 > test2) { tmp = test2; test2 = test1; test1 = tmp; }\n" +
            "}\n",
            result);
    }

    [Fact]
    public void Line_continuations()
    {
        var result = PreprocessOk(
            "#define SAMPLE(N) vec4 tex##N = texture( \\\n" +
            "material##N \\\n" +
            ", \\\n" +
            "UV \\\n" +
            "\\\n" +
            " )\n" +
            "\n" +
            "#define FUN_FUN(n)\\\n" +
            "void fun1() { return;\\\n" +
            "}\\\n" +
            "void fun2() { return; }\n" +
            "FUN_FUN(1.0)\n" +
            "\n" +
            "#define SCALE\\\n" +
            " 0.5\n" +
            "\n" +
            "#define HALF\\\n" +
            "  (0.5)\n" +
            "\n" +
            "#define DECL float\\\n" +
            " v = 0.5;\n" +
            "\n" +
            "void fragment() {\n" +
            "  DECL\n" +
            "  SAMPLE(0);\n" +
            "  ALBEDO = vec3(SCALE);\n" +
            "  ALBEDO = vec3(HALF);\n" +
            "}\n");

        AssertShaderEqual(
            "void fun1() { return;}" +
            "void fun2() { return; }\n" +
            "\n" +
            "void fragment() {\n" +
            "  float v = 0.5;\n" +
            "  vec4 tex0 = texture( material0 , UV  );\n" +
            "  ALBEDO = vec3(0.5);\n" +
            "  ALBEDO = vec3((0.5));\n" +
            "}\n",
            result);
    }

    [Theory]
    [InlineData("#define X ###\nX\n")]
    [InlineData("#define X ####\nX\n")]
    [InlineData("#define X #####\nX\n")]
    [InlineData("#define X 1 ### 2\nX\n")]
    [InlineData("#define X 1 #### 2\nX\n")]
    [InlineData("#define X 1 ##### 2\nX\n")]
    [InlineData("#define X ### 2\nX\n")]
    [InlineData("#define X #### 2\nX\n")]
    [InlineData("#define X ##### 2\nX\n")]
    [InlineData("#define X 1 ###\nX\n")]
    [InlineData("#define X 1 ####\nX\n")]
    [InlineData("#define X 1 #####\nX\n")]
    public void Undefined_behavior_does_not_crash(string code) => Preprocess(code);

    [Theory]
    [InlineData("#define X ##")]
    [InlineData("#define X 1 ##")]
    [InlineData("#define X ## 1")]
    [InlineData("#define X(y)   ##  ")]
    [InlineData("#define X(y) y ##  ")]
    [InlineData("#define X(y) ## y")]
    public void Invalid_concatenations_are_errors(string code) => Assert.NotEqual(GodotError.Ok, Preprocess(code).Error);

    [Fact]
    public void A_define_on_the_last_line_without_a_newline_has_its_body()
    {
        // Godot's tokenizer reads the string's terminating null, so the last line's body isn't lost.
        Assert.Equal("float x =  2 ;", PreprocessOk("#define TWO 2\nfloat x = TWO;").Split('\n')[^1]);
    }

    [Fact]
    public void Defines_with_arguments_and_conditionals_select_the_code()
    {
        const string code = """
            shader_type spatial;
            #define SCALE(x, k) ((x) * (k))
            #define QUALITY 2
            void fragment() {
            #if QUALITY > 1 && defined(SCALE)
            	ALBEDO = vec3(SCALE(0.5, 2.0));
            #elif QUALITY == 1
            	ALBEDO = vec3(0.5);
            #else
            	ALBEDO = vec3(0.0);
            #endif
            #ifndef QUALITY
            	ALBEDO = vec3(1.0);
            #endif
            }
            """;

        var result = ShaderCheck.Run(code, Path);

        Assert.Empty(result.Errors);
        Assert.Contains("ALBEDO = vec3( ((0.5) * (2.0)) );", result.PreprocessedCode, StringComparison.Ordinal);
        Assert.DoesNotContain("vec3(0.5)", result.PreprocessedCode, StringComparison.Ordinal);
        Assert.Equal([new ShaderInactiveRegion(8, 8), new ShaderInactiveRegion(10, 10), new ShaderInactiveRegion(13, 13)], result.InactiveRegions);
    }

    [Theory]
    [InlineData("1 && true", true)]
    [InlineData("defined(A) || 0", true)]
    [InlineData("A > 2", false)]
    [InlineData("(A + 1) * 2 == 6 && !defined(B)", true)]
    [InlineData("0x10 == 16", true)]
    [InlineData("A % 2", false)]
    public void Conditions_evaluate_as_Godots_expressions(string condition, bool expected)
    {
        var result = PreprocessOk("#define A 2\n#if " + condition + "\nyes\n#else\nno\n#endif\n");

        Assert.Contains(expected ? "yes" : "no", result, StringComparison.Ordinal);
        Assert.DoesNotContain(expected ? "no" : "yes", result, StringComparison.Ordinal);
    }

    [Fact]
    public void A_condition_that_does_not_evaluate_is_an_error()
    {
        var error = Assert.Single(ShaderCheck.Run("#if 1 / 0\n#endif\n", Path).Errors);

        Assert.Equal("Condition evaluation error.", error.Message);
    }

    [Fact]
    public void The_renderer_is_Forward_plus_as_in_Godots_editor()
    {
        var result = PreprocessOk("#if CURRENT_RENDERER == RENDERER_FORWARD_PLUS\nfp\n#elif CURRENT_RENDERER == RENDERER_MOBILE\nmobile\n#else\ncompat\n#endif\n");

        Assert.Contains("fp", result, StringComparison.Ordinal);
        Assert.DoesNotContain("mobile", result, StringComparison.Ordinal);
    }

    [Fact]
    public void An_include_is_read_through_the_callback_relative_to_the_file()
    {
        List<string> asked = [];
        string? Include(string path)
        {
            asked.Add(path);
            return path == "res://shaders/lib/common.gdshaderinc" ? "float twice(float x) { return x * 2.0; }\n" : null;
        }
        var code = "shader_type spatial;\n#include \"lib/../lib/common.gdshaderinc\"\nvoid fragment() { ALBEDO = vec3(twice(0.5)); }\n";

        var result = ShaderCheck.Run(code, Path, Include);

        Assert.Empty(result.Errors);
        Assert.Equal(["res://shaders/lib/common.gdshaderinc"], asked);
        Assert.Equal(["res://shaders/lib/common.gdshaderinc"], result.Includes);
        Assert.Contains("@@>res://shaders/lib/common.gdshaderinc\nfloat twice", result.PreprocessedCode, StringComparison.Ordinal);
    }

    [Fact]
    public void A_file_included_twice_is_read_once()
    {
        static string? Include(string path) => "float one() { return 1.0; }\n";

        var result = ShaderCheck.Run("shader_type spatial;\n#include \"a.gdshaderinc\"\n#include \"a.gdshaderinc\"\nvoid fragment() { ALBEDO = vec3(one()); }\n", Path, Include);

        Assert.Empty(result.Errors);
        Assert.Single(result.Includes);
    }

    [Fact]
    public void A_missing_include_is_Godots_error_on_its_line()
    {
        var code = "shader_type spatial;\n\n#include \"missing.gdshaderinc\"\n";

        var error = Assert.Single(ShaderCheck.Run(code, Path, _ => null).Errors);

        Assert.Equal("Shader include file does not exist: res://shaders/missing.gdshaderinc", error.Message);
        Assert.Equal((3, 1, "#include \"missing.gdshaderinc\""), (error.Line, error.Column, code.Substring(error.Start, error.Length)));
        Assert.Null(error.IncludeFile);
    }

    [Fact]
    public void Including_a_shader_that_is_not_an_include_is_an_error()
    {
        var error = Assert.Single(ShaderCheck.Run("shader_type spatial;\n#include \"other.gdshader\"\n", Path, _ => "shader_type spatial;\n").Errors);

        Assert.Equal("Shader include resource type is wrong.", error.Message);
    }

    [Fact]
    public void A_cyclic_include_is_an_error_in_the_include()
    {
        static string? Include(string path) => path.EndsWith("a.gdshaderinc", StringComparison.Ordinal)
            ? "#include \"b.gdshaderinc\"\n"
            : "#include \"a.gdshaderinc\"\n";

        var error = Assert.Single(ShaderCheck.Run("shader_type spatial;\n#include \"a.gdshaderinc\"\n", Path, Include).Errors);

        Assert.Equal("Cyclic include found: res://shaders/a.gdshaderinc", error.Message);
        Assert.Equal((2, "res://shaders/b.gdshaderinc", 1), (error.Line, error.IncludeFile, error.IncludeLine));
    }

    [Fact]
    public void An_error_directive_is_an_error_with_its_text()
    {
        var code = "shader_type spatial;\n#define OLD\n#ifdef OLD\n#error This shader needs the new renderer.\n#endif\n";

        var error = Assert.Single(ShaderCheck.Run(code, Path).Errors);

        Assert.Equal("This shader needs the new renderer.", error.Message);
        Assert.Equal((4, 1, "#error This shader needs the new renderer."), (error.Line, error.Column, code.Substring(error.Start, error.Length)));
    }

    [Fact]
    public void An_error_directive_in_an_include_names_the_include_and_its_line()
    {
        static string? Include(string path) => "// Header.\n\n#error Unsupported.\n";

        var error = Assert.Single(ShaderCheck.Run("shader_type spatial;\n\n#include \"inc.gdshaderinc\"\n", Path, Include).Errors);

        Assert.Equal("Unsupported.", error.Message);
        Assert.Equal((3, "res://shaders/inc.gdshaderinc", 3), (error.Line, error.IncludeFile, error.IncludeLine));
    }

    [Theory]
    [InlineData("#define A 1\n#define A 2\n", "Macro redefinition.", 2)]
    [InlineData("#undef CURRENT_RENDERER\n", "Cannot use 'undef' on built-in define.", 1)]
    [InlineData("\n#endif\n", "Unmatched 'endif' directive.", 2)]
    [InlineData("#if 1\n", "Unmatched conditional statement.", 2)]
    [InlineData("#foo\n", "Unknown directive.", 1)]
    [InlineData("#if\n#endif\n", "Missing condition.", 1)]
    [InlineData("#if (1\n#endif\n", "Expected a ')'.", 1)]
    [InlineData("#define F(a, b) a\nfloat x = F(1);\n", "Invalid macro argument count.", 2)]
    [InlineData("float x; #define A\n", "Invalid symbols placed before directive.", 1)]
    [InlineData("/* never closed\n", "Block comment mismatch", 1)]
    [InlineData("#pragma something\n", "Invalid 'pragma' directive.", 1)]
    public void Preprocessor_errors_are_Godots(string code, string message, int line)
    {
        var error = Assert.Single(ShaderCheck.Run(code, Path).Errors);

        Assert.Equal((message, line), (error.Message, error.Line));
    }

    [Fact]
    public void Pragma_disable_preprocessor_passes_the_rest_through()
    {
        var result = PreprocessOk("#pragma disable_preprocessor\n#define X 1\nX\n");

        Assert.Contains("#define X 1", result, StringComparison.Ordinal);
    }

    [Fact]
    public void Each_character_of_the_output_knows_where_it_comes_from()
    {
        var code = "// Comment.\n#define K 2.0\nfloat x = K;\n";

        var result = Preprocess(code, path: Path);

        var x = result.Code.IndexOf('x', StringComparison.Ordinal);
        Assert.Equal(code.IndexOf('x', StringComparison.Ordinal), result.OriginStart[x]);
        var k = result.Code.IndexOf("2.0", StringComparison.Ordinal);
        Assert.Equal((code.LastIndexOf('K'), code.LastIndexOf('K') + 1), (result.OriginStart[k], result.OriginEnd[k]));
        Assert.Equal(result.Code.Length, result.OriginStart.Length);
    }
}

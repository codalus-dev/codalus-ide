using Codalus.GDScript.Shaders;

namespace Codalus.GDScript.Tests.Shaders;

/// <summary>Completion (<see cref="ShaderCompletion"/>) and hover (<see cref="ShaderHover"/>) in shaders.</summary>
public sealed class ShaderCompletionTests
{
    private const string Path = "res://shaders/water.gdshader";

    /// <summary>Completes at the <c>|</c> in <paramref name="code"/>.</summary>
    private static ShaderCompletionResult Complete(string code, string path = Path, ShaderIncludeResolver? include = null, IReadOnlyList<string>? includePaths = null)
    {
        var offset = code.IndexOf('|', StringComparison.Ordinal);
        Assert.True(offset >= 0);
        return ShaderCompletion.Complete(code.Remove(offset, 1), path, offset, include, includePaths);
    }

    private static List<string> Labels(ShaderCompletionResult result) => [.. result.Items.Select(i => i.Label)];

    private static ShaderSymbol Hover(string code, string marker, int skip = 0, ShaderIncludeResolver? include = null)
    {
        var offset = code.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(offset >= 0, $"\"{marker}\" isn't in the code.");
        var symbol = ShaderHover.At(code, Path, offset + skip, include);
        Assert.NotNull(symbol);
        return symbol;
    }

    [Fact]
    public void After_render_mode_the_shader_types_render_modes_are_offered()
    {
        var result = Complete("shader_type spatial;\nrender_mode |");

        var labels = Labels(result);
        Assert.Contains("blend_mix", labels);
        Assert.Contains("unshaded", labels);
        Assert.Contains("cull_disabled", labels);
        Assert.DoesNotContain("light_only", labels); // A canvas_item mode.
        Assert.All(result.Items, i => Assert.Equal(ShaderCompletionKind.PlainText, i.Kind));
    }

    [Fact]
    public void Canvas_item_render_modes_are_its_own()
    {
        var labels = Labels(Complete("shader_type canvas_item;\nrender_mode unshaded, |"));

        Assert.Contains("light_only", labels);
        Assert.DoesNotContain("cull_back", labels);
    }

    [Fact]
    public void Inside_fragment_the_spatial_fragment_built_ins_are_offered()
    {
        var result = Complete("shader_type spatial;\nvoid fragment() {\n\tAL|\n}\n");

        var albedo = Assert.Single(result.Items, i => i.Label == "ALBEDO");
        Assert.Equal(ShaderCompletionKind.MemberVariable, albedo.Kind);
        Assert.Contains(result.Items, i => i.Label == "TIME" && i.Kind == ShaderCompletionKind.Constant);
        Assert.Contains(result.Items, i => i.Label == "texture" && i.Kind == ShaderCompletionKind.Function && i.InsertText == "texture(");
    }

    [Fact]
    public void Inside_vertex_fragment_built_ins_are_not_offered()
    {
        var labels = Labels(Complete("shader_type spatial;\nvoid vertex() {\n\tAL|\n}\n"));

        Assert.DoesNotContain("ALBEDO", labels);
        Assert.Contains("VERTEX", labels);
    }

    [Fact]
    public void The_shaders_own_names_and_macros_are_offered()
    {
        const string code = "shader_type spatial;\n#define SCALE 2.0\nuniform float amount;\nfloat twice(float x) { return x * 2.0; }\nvoid fragment() {\n\tfloat local = 1.0;\n\tALBEDO = vec3(a|);\n}\n";

        var result = Complete(code);

        Assert.Contains(result.Items, i => i.Label == "amount" && i.Kind == ShaderCompletionKind.MemberVariable);
        Assert.Contains(result.Items, i => i.Label == "local" && i.Kind == ShaderCompletionKind.Variable);
        Assert.Contains(result.Items, i => i.Label == "twice" && i.Kind == ShaderCompletionKind.Function && i.InsertText == "twice(");
        Assert.Contains(result.Items, i => i.Label == "SCALE" && i.Kind == ShaderCompletionKind.Constant);
        Assert.Contains(result.Items, i => i.Label == "CURRENT_RENDERER" && i.Kind == ShaderCompletionKind.Constant);
    }

    [Fact]
    public void Inside_a_built_in_call_the_call_hint_marks_the_argument()
    {
        var result = Complete("shader_type spatial;\nuniform sampler2D tex;\nvoid fragment() {\n\tALBEDO = texture(tex, |).rgb;\n}\n");

        var lines = result.CallHint.Split('\n');
        Assert.Contains("vec4 texture( sampler2D sampler, \uFFFFvec2 coords\uFFFF )", lines);
        Assert.Contains("vec4 texture( sampler2D sampler, \uFFFFvec2 coords\uFFFF, float bias )", lines);
    }

    [Fact]
    public void Inside_a_custom_call_the_call_hint_is_its_signature()
    {
        var result = Complete("shader_type spatial;\nfloat mixed(float a, inout vec3 b) { return a; }\nvoid fragment() {\n\tvec3 v;\n\tALBEDO = vec3(mixed(|));\n}\n");

        Assert.Equal("float mixed( \uFFFFfloat a\uFFFF, inout vec3 b )", result.CallHint);
    }

    [Fact]
    public void After_a_period_a_vectors_swizzles_are_offered()
    {
        var labels = Labels(Complete("shader_type spatial;\nvoid fragment() {\n\tvec3 v = vec3(1.0);\n\tALBEDO = v.|;\n}\n"));

        Assert.Equal(["r", "x", "s", "g", "y", "t", "b", "z", "p"], labels);
    }

    [Fact]
    public void After_a_period_a_structs_members_are_offered()
    {
        var result = Complete("shader_type spatial;\nstruct Wave { float height; vec2 dir; };\nvoid fragment() {\n\tWave w = Wave(1.0, vec2(0.0));\n\tALBEDO = vec3(w.|);\n}\n");

        Assert.Equal(["height", "dir"], Labels(result));
        Assert.All(result.Items, i => Assert.Equal(ShaderCompletionKind.MemberVariable, i.Kind));
    }

    [Fact]
    public void After_shader_type_the_types_are_offered() =>
        Assert.Equal(["spatial", "canvas_item", "particles", "sky", "fog", "texture_blit"], Labels(Complete("shader_type |")));

    [Fact]
    public void After_a_uniforms_colon_its_hints_are_offered()
    {
        var floatHints = Labels(Complete("shader_type spatial;\nuniform float f : |;"));
        var colorHints = Labels(Complete("shader_type spatial;\nuniform vec4 c : |;"));

        Assert.Contains("hint_range", floatHints);
        Assert.Contains("source_color", colorHints);
        Assert.DoesNotContain("source_color", floatHints);
    }

    [Fact]
    public void After_a_hash_the_directives_are_offered() =>
        Assert.Equal(["define", "elif", "else", "endif", "error", "if", "ifdef", "ifndef", "include", "pragma", "undef"], Labels(Complete("shader_type spatial;\n#|")));

    [Fact]
    public void After_pragma_its_options_are_offered() =>
        Assert.Equal(["disable_preprocessor"], Labels(Complete("shader_type spatial;\n#pragma |\n")));

    [Fact]
    public void In_a_condition_defined_and_the_macros_are_offered()
    {
        var labels = Labels(Complete("shader_type spatial;\n#define FAST\n#if |\n#endif\n"));

        Assert.Equal("defined", labels[0]);
        Assert.Contains("FAST", labels);
        Assert.Contains("RENDERER_MOBILE", labels);
    }

    [Fact]
    public void After_ifdef_and_a_letter_the_macros_are_offered() =>
        Assert.Contains("FAST", Labels(Complete("shader_type spatial;\n#define FAST\n#ifdef F|\n#endif\n")));

    [Fact]
    public void In_an_include_path_the_given_paths_are_offered()
    {
        var result = Complete("shader_type spatial;\n#include \"|\"\n", includePaths: ["res://shaders/common.gdshaderinc"]);

        var item = Assert.Single(result.Items);
        Assert.Equal(("res://shaders/common.gdshaderinc", ShaderCompletionKind.FilePath), (item.Label, item.Kind));
    }

    [Fact]
    public void Names_from_an_include_are_offered()
    {
        static string? Include(string path) => "float from_include(float x) { return x; }\n";

        var labels = Labels(Complete("shader_type spatial;\n#include \"common.gdshaderinc\"\nvoid fragment() {\n\tALBEDO = vec3(fr|);\n}\n", include: Include));

        Assert.Contains("from_include", labels);
    }

    [Fact]
    public void Completion_still_works_above_an_unclosed_conditional()
    {
        var labels = Labels(Complete("shader_type spatial;\nvoid fragment() {\n\tAL|\n}\n#ifdef X\n"));

        Assert.Contains("ALBEDO", labels);
    }

    [Fact]
    public void Hovering_a_built_in_function_shows_its_overloads()
    {
        var symbol = Hover("shader_type spatial;\nvoid fragment() {\n\tALBEDO = mix(vec3(0.0), vec3(1.0), 0.5);\n}\n", "mix");

        Assert.Equal(ShaderSymbolKind.BuiltinFunction, symbol.Kind);
        var signatures = symbol.Detail.Split('\n');
        Assert.Contains("vec3 mix( vec3 a, vec3 b, float value )", signatures);
        Assert.Contains("float mix( float a, float b, float value )", signatures);
        Assert.Null(symbol.Declaration);
    }

    [Fact]
    public void A_built_in_functions_signatures_are_available_by_name()
    {
        var signatures = ShaderHover.BuiltinFunctionSignatures("texture").Split('\n');

        Assert.Contains("vec4 texture( sampler2D sampler, vec2 coords )", signatures);
        Assert.Contains("ivec4 texture( isampler2D sampler, vec2 coords )", signatures);
        Assert.Equal("", ShaderHover.BuiltinFunctionSignatures("no_such_function"));
    }

    [Theory]
    [InlineData("ALBEDO", "vec3", false)]
    [InlineData("VIEW", "vec3", true)]
    [InlineData("TIME", "float", true)]
    [InlineData("UV", "vec2", true)]
    public void Hovering_a_built_in_variable_shows_its_type_and_whether_it_is_read_only(string name, string type, bool readOnly)
    {
        var code = "shader_type spatial;\nvoid fragment() {\n\tALBEDO = VIEW * TIME + vec3(UV, 0.0);\n}\n";

        var symbol = Hover(code, name);

        Assert.Equal((name, ShaderSymbolKind.BuiltinVariable, type, readOnly), (symbol.Name, symbol.Kind, symbol.Detail, symbol.ReadOnly));
    }

    [Fact]
    public void Hovering_the_shaders_names_shows_their_declarations()
    {
        const string code = """
            shader_type spatial;
            uniform sampler2D albedo_texture : source_color;
            const float SCALE = 2.0;
            varying vec3 world;
            struct Wave {
            	float height;
            };
            float wave(Wave w, float k) {
            	float scaled = w.height * k * SCALE;
            	return scaled;
            }
            void vertex() {
            	world = VERTEX;
            }
            void fragment() {
            	ALBEDO = texture(albedo_texture, UV).rgb * wave(Wave(1.0), 0.5) + world;
            }
            """;

        var uniform = Hover(code, "albedo_texture, UV");
        Assert.Equal((ShaderSymbolKind.Uniform, "uniform sampler2D", true), (uniform.Kind, uniform.Detail, uniform.ReadOnly));
        Assert.Equal(new ShaderLocation(null, 2, 19, code.IndexOf("albedo_texture", StringComparison.Ordinal), 14), uniform.Declaration);

        var constant = Hover(code, "SCALE;");
        Assert.Equal((ShaderSymbolKind.Constant, "const float", 3), (constant.Kind, constant.Detail, constant.Declaration!.Line));

        var varying = Hover(code, "world;", 2);
        Assert.Equal((ShaderSymbolKind.Varying, "varying vec3", 4), (varying.Kind, varying.Detail, varying.Declaration!.Line));

        var function = Hover(code, "wave(Wave(1.0)");
        Assert.Equal((ShaderSymbolKind.Function, "float wave( Wave w, float k )", 8, 7), (function.Kind, function.Detail, function.Declaration!.Line, function.Declaration.Column));

        var structUse = Hover(code, "Wave(1.0)");
        Assert.Equal((ShaderSymbolKind.Struct, "struct Wave", 5), (structUse.Kind, structUse.Detail, structUse.Declaration!.Line));

        var member = Hover(code, "height * k");
        Assert.Equal((ShaderSymbolKind.StructMember, "float", 6), (member.Kind, member.Detail, member.Declaration!.Line));

        var parameter = Hover(code, "k * SCALE");
        Assert.Equal((ShaderSymbolKind.Parameter, "float", 8, 26), (parameter.Kind, parameter.Detail, parameter.Declaration!.Line, parameter.Declaration.Column));

        var local = Hover(code, "scaled;");
        Assert.Equal((ShaderSymbolKind.LocalVariable, "float", 9, 8), (local.Kind, local.Detail, local.Declaration!.Line, local.Declaration.Column));
    }

    [Fact]
    public void Hovering_a_declaration_shows_it()
    {
        var symbol = Hover("shader_type spatial;\nuniform float amount : hint_range(0.0, 1.0);\nvoid fragment() { ALBEDO = vec3(amount); }\n", "amount");

        Assert.True(symbol.IsDeclaration);
        Assert.Equal((ShaderSymbolKind.Uniform, "uniform float"), (symbol.Kind, symbol.Detail));
    }

    [Fact]
    public void Hovering_a_name_from_an_include_points_into_the_include()
    {
        static string? Include(string path) => "// Helpers.\n\nfloat helper(float x) {\n\treturn x;\n}\n";
        var code = "shader_type spatial;\n#include \"lib.gdshaderinc\"\nvoid fragment() { ALBEDO = vec3(helper(1.0)); }\n";

        var symbol = Hover(code, "helper", include: Include);

        Assert.Equal(ShaderSymbolKind.Function, symbol.Kind);
        Assert.Equal(new ShaderLocation("res://shaders/lib.gdshaderinc", 3, 0, -1, 6), symbol.Declaration);
    }

    [Fact]
    public void Names_inside_a_macros_expansion_are_not_hoverable_at_the_macro()
    {
        var result = ShaderCheck.Run("shader_type spatial;\n#define TINT vec3(UV, 1.0)\nvoid fragment() { ALBEDO = TINT; }\n", Path);

        Assert.Empty(result.Errors);
        Assert.Null(result.SymbolAt(result.PreprocessedCode.Length > 0 ? "shader_type spatial;\n#define TINT vec3(UV, 1.0)\nvoid fragment() { ALBEDO = ".Length + 1 : 0));
        Assert.NotNull(result.SymbolAt("shader_type spatial;\n#define TINT vec3(UV, 1.0)\nvoid fragment() { ".Length));
    }
}

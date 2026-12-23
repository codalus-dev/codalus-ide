using System.Diagnostics;
using System.Text;
using Codalus.GDScript.Shaders;
using Codalus.Tests;

namespace Codalus.GDScript.Tests.Shaders;

/// <summary>
/// Checking shaders as Godot's shader editor does (<see cref="ShaderCheck"/>): Godot's messages, where they're shown,
/// warnings, and each shader type's built-ins.
/// </summary>
public sealed class ShaderCheckTests
{
    private const string Path = "res://shaders/water.gdshader";

    private static ShaderCheckResult Check(string code, string path = Path, ShaderIncludeResolver? include = null) =>
        ShaderCheck.Run(code, path, include);

    private static void NoErrors(ShaderCheckResult result) =>
        Assert.True(result.Errors.Count == 0, string.Join('\n', result.Errors.Select(e => $"{e.Line}:{e.Column}: {e.Message}")));

    private static ShaderDiagnostic SingleError(string code, string path = Path, ShaderIncludeResolver? include = null)
    {
        var result = Check(code, path, include);
        return Assert.Single(result.Errors);
    }

    /// <summary>Asserts an error's message, its line and column, and that it underlines <paramref name="token"/>
    /// there.</summary>
    private static void AssertError(string code, string message, string token, int line, int column)
    {
        var error = SingleError(code);
        Assert.Equal(message, error.Message);
        Assert.Null(error.Code);
        Assert.Equal((line, column), (error.Line, error.Column));
        var lineStart = 0;
        for (var i = 1; i < line; i++)
        {
            lineStart = code.IndexOf('\n', lineStart) + 1;
        }
        Assert.Equal(lineStart + column - 1, error.Start);
        Assert.Equal(token, code.Substring(error.Start, error.Length));
    }

    [Theory]
    [InlineData("shader_type spatial;\nvoid vertex() { VERTEX += NORMAL * 0.1; }\nvoid fragment() { ALBEDO = vec3(1.0); }\nvoid light() { DIFFUSE_LIGHT += LIGHT_COLOR; }\n", "spatial")]
    [InlineData("shader_type canvas_item;\nvoid vertex() { VERTEX += vec2(1.0); }\nvoid fragment() { COLOR = texture(TEXTURE, UV); }\nvoid light() { LIGHT = vec4(LIGHT_COLOR.rgb, 1.0); }\n", "canvas_item")]
    [InlineData("shader_type particles;\nvoid start() { VELOCITY = vec3(0.0, 1.0, 0.0); }\nvoid process() { VELOCITY.y -= 9.8 * DELTA; }\n", "particles")]
    [InlineData("shader_type sky;\nvoid sky() { COLOR = mix(vec3(0.2, 0.4, 0.8), vec3(1.0), EYEDIR.y); }\n", "sky")]
    [InlineData("shader_type fog;\nvoid fog() { DENSITY = 0.5; ALBEDO = vec3(1.0); }\n", "fog")]
    [InlineData("shader_type texture_blit;\nvoid blit() { COLOR0 = vec4(1.0); }\n", "texture_blit")]
    public void Every_shader_type_checks_a_minimal_shader(string code, string type)
    {
        var result = Check(code);

        NoErrors(result);
        Assert.Empty(result.Warnings);
        Assert.Equal(type, result.ShaderType);
        Assert.False(result.IsInclude);
    }

    [Fact]
    public void A_realistic_spatial_shader_has_no_errors_or_warnings()
    {
        var result = Check(RealisticSpatialShader);

        NoErrors(result);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void A_shader_cut_off_anywhere_or_with_a_character_removed_never_throws()
    {
        var code = RealisticSpatialShader;
        for (var i = 0; i <= code.Length; i++)
        {
            Check(code[..i]);
            Check(code.Remove(Math.Min(i, code.Length - 1), 1));
            ShaderCompletion.Complete(code, Path, i);
            ShaderHover.At(code[..i], Path, i);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("// Only a comment.")]
    [InlineData("shader_type spatial;\r\nvoid fragment() {\r\n\tALBEDO = vec3(foo);\r\n}\r\n")]
    [InlineData("#include \"self.gdshaderinc\"\n")]
    [InlineData("shader_type spatial;\n#define A(x) A(x)\nvoid fragment() { ALBEDO = vec3(A(1.0)); }\n")]
    [InlineData("shader_type spatial;\nvoid fragment() { ALBEDO = vec3(\u00e9t\u00e9); }\n")]
    public void Odd_input_does_not_throw(string code)
    {
        Check(code, Path, path => code);
        ShaderCompletion.Complete(code, Path, code.Length / 2, path => code);
    }

    [Fact]
    public void Lines_and_columns_are_right_with_CRLF_line_ends()
    {
        var error = SingleError("shader_type spatial;\r\nvoid fragment() {\r\n\tALBEDO = vec3(foo);\r\n}\r\n");

        Assert.Equal(("Unknown identifier in expression: 'foo'.", 3, 16, 3), (error.Message, error.Line, error.Column, error.Length));
    }

    [Fact]
    public void Includes_nested_too_deep_are_Godots_error()
    {
        static string? Include(string path) => "#include \"n" + (int.Parse(path["res://shaders/n".Length..^".gdshaderinc".Length], System.Globalization.CultureInfo.InvariantCulture) + 1) + ".gdshaderinc\"\n";

        var error = SingleError("shader_type spatial;\n#include \"n0.gdshaderinc\"\n", Path, Include);

        Assert.Equal("Shader max include depth exceeded.", error.Message);
        Assert.Equal(2, error.Line);
    }

    [Fact]
    public void Canvas_item_and_particles_shaders_with_render_modes_and_uniforms_check()
    {
        NoErrors(Check("""
            shader_type canvas_item;
            render_mode unshaded, blend_add;
            uniform sampler2D noise : repeat_enable;
            uniform vec4 tint : source_color = vec4(1.0);
            void vertex() { VERTEX += vec2(sin(TIME), 0.0); }
            void fragment() { COLOR = texture(TEXTURE, UV) * tint * texture(noise, UV).r; }
            """));
        NoErrors(Check("""
            shader_type particles;
            render_mode disable_velocity;
            uniform float speed = 2.0;
            void start() {
            	if (RESTART_POSITION) {
            		TRANSFORM = EMISSION_TRANSFORM;
            	}
            	VELOCITY = vec3(0.0, speed, 0.0);
            }
            void process() {
            	VELOCITY.y -= 9.8 * DELTA;
            	COLOR = vec4(1.0);
            }
            """));
    }

    [Fact]
    public void An_unknown_identifier_is_Godots_error_on_the_identifier() =>
        AssertError("shader_type spatial;\n\nvoid fragment() {\n\tALBEDO = vec3(foo);\n}\n", "Unknown identifier in expression: 'foo'.", "foo", 4, 16);

    [Fact]
    public void A_built_in_called_with_wrong_types_names_the_arguments() =>
        AssertError("shader_type spatial;\nvoid fragment() {\n\tALBEDO = mix(1, vec3(1.0));\n}\n", "Invalid arguments for the built-in function: \"mix(int,vec3)\".", "mix", 3, 11);

    [Fact]
    public void A_custom_function_without_a_matching_overload_says_which_argument() =>
        AssertError(
            "shader_type spatial;\nfloat f(float a) { return a; }\nvoid fragment() {\n\tALBEDO = vec3(f(vec2(1.0)));\n}\n",
            "No matching function for \"f(float)\" call: argument 1 should be float but is vec2.",
            "f",
            4,
            16);

    [Fact]
    public void Assigning_a_read_only_built_in_is_an_error() =>
        AssertError("shader_type spatial;\nvoid fragment() {\n\tVIEW = vec3(1.0);\n}\n", "Constants cannot be modified.", "VIEW", 3, 2);

    [Fact]
    public void Assigning_a_uniform_is_an_error() =>
        AssertError("shader_type spatial;\nuniform float u;\nvoid fragment() {\n\tu = 1.0;\n}\n", "Assignment to uniform.", "u", 4, 2);

    [Fact]
    public void A_varying_assigned_in_fragment_cant_be_assigned_in_vertex() =>
        AssertError(
            "shader_type spatial;\nvarying vec3 v;\nvoid fragment() {\n\tv = vec3(1.0);\n\tALBEDO = v;\n}\nvoid vertex() {\n\tv = VERTEX;\n}\n",
            "Varyings which assigned in 'fragment' function may not be reassigned in 'vertex' or 'light'.",
            "v",
            8,
            2);

    [Fact]
    public void A_non_void_function_without_return_is_an_error_on_its_name() =>
        AssertError("shader_type spatial;\nfloat g() {\n}\n", "Expected at least one 'return' statement in a non-void function.", "g", 2, 7);

    [Fact]
    public void A_bad_render_mode_is_an_error() =>
        AssertError("shader_type spatial;\nrender_mode cull_back, foo;\n", "Invalid render mode: 'foo'.", "foo", 2, 24);

    [Fact]
    public void An_unknown_hint_is_an_error() =>
        AssertError("shader_type spatial;\nuniform float x : hint_foo;\n", "Expected valid type hint after ':'.", "hint_foo", 2, 19);

    [Fact]
    public void A_type_mismatch_in_a_declaration_is_an_error() =>
        AssertError("shader_type spatial;\nvoid fragment() {\n\tfloat x = vec3(1.0);\n\tALBEDO = vec3(x);\n}\n", "Invalid assignment of 'vec3' to 'float'.", "vec3(1.0)", 3, 12);

    [Fact]
    public void A_type_mismatch_in_an_assignment_is_an_error() =>
        AssertError("shader_type spatial;\nvoid fragment() {\n\tfloat x;\n\tx = vec3(1.0);\n\tALBEDO = vec3(x);\n}\n", "Invalid arguments to operator '=': 'float, vec3'.", "=", 4, 4);

    [Fact]
    public void A_fragment_only_function_in_vertex_is_an_error() =>
        AssertError("shader_type spatial;\nvoid vertex() {\n\tVERTEX.x += dFdx(1.0);\n}\n", "'dFdx' cannot be used within the 'vertex' processor function.", "dFdx", 3, 14);

    [Fact]
    public void A_fragment_built_in_in_vertex_is_unknown() =>
        AssertError("shader_type spatial;\nvoid vertex() {\n\tALBEDO = vec3(1.0);\n}\n", "Unknown identifier in expression: 'ALBEDO'.", "ALBEDO", 3, 2);

    [Fact]
    public void A_missing_semicolon_is_Godots_expected_error() =>
        AssertError("shader_type spatial;\nvoid fragment() {\n\tALBEDO = vec3(1.0)\n}\n", "Expected a ';'.", "}", 4, 1);

    [Fact]
    public void A_shader_without_shader_type_is_an_error()
    {
        var error = SingleError("void fragment() {}\n");

        Assert.Equal("Expected 'shader_type' at the beginning of shader. Valid types are: 'spatial', 'canvas_item', 'particles', 'sky', 'fog', 'texture_blit'.", error.Message);
        Assert.Equal(1, error.Line);
    }

    [Fact]
    public void Only_the_first_error_is_reported_as_Godot_stops_there()
    {
        var result = Check("shader_type spatial;\nvoid fragment() {\n\tALBEDO = a;\n\tALBEDO = b;\n}\n");

        Assert.Equal("Unknown identifier in expression: 'a'.", Assert.Single(result.Errors).Message);
    }

    [Fact]
    public void Columns_count_UTF16_code_units_after_comments_with_wide_characters()
    {
        // The comment's emoji is two UTF-16 code units, and the error's column is after it.
        var code = "shader_type spatial;\nvoid fragment() {\n\t/* \U0001F30A */ ALBEDO = vec3(foo);\n}\n";

        var error = SingleError(code);

        Assert.Equal((3, 25), (error.Line, error.Column));
        Assert.Equal(code.IndexOf("foo", StringComparison.Ordinal), error.Start);
    }

    [Fact]
    public void An_error_in_a_macro_is_shown_where_the_macro_is_used()
    {
        var code = "shader_type spatial;\n#define BAD vec3(nothing)\nvoid fragment() {\n\tALBEDO = BAD;\n}\n";

        var error = SingleError(code);

        Assert.Equal("Unknown identifier in expression: 'nothing'.", error.Message);
        Assert.Equal((4, 11), (error.Line, error.Column));
        Assert.Equal((code.LastIndexOf("BAD", StringComparison.Ordinal), 3), (error.Start, error.Length));
    }

    [Fact]
    public void Unused_globals_and_locals_are_Godots_warnings()
    {
        const string code = """
            shader_type spatial;
            uniform float unused_uniform;
            varying vec3 unused_varying;
            const float UNUSED_CONSTANT = 1.0;
            struct UnusedStruct { float a; };
            float unused_function() { return 1.0; }
            void fragment() {
            	float unused_local = 1.0;
            }
            """;

        var warnings = Check(code).Warnings;

        Assert.Equal(
            [
                ("UNUSED_LOCAL_VARIABLE", "The local variable 'unused_local' is declared but never used.", 8, 8),
                ("UNUSED_CONSTANT", "The const 'UNUSED_CONSTANT' is declared but never used.", 4, 13),
                ("UNUSED_FUNCTION", "The function 'unused_function' is declared but never used.", 6, 7),
                ("UNUSED_STRUCT", "The struct 'UnusedStruct' is declared but never used.", 5, 8),
                ("UNUSED_UNIFORM", "The uniform 'unused_uniform' is declared but never used.", 2, 15),
                ("UNUSED_VARYING", "The varying 'unused_varying' is declared but never used.", 3, 14),
            ],
            warnings.Select(w => (w.Code, w.Message, w.Line, w.Column)));
        Assert.All(warnings, w => Assert.Null(w.IncludeFile));
    }

    [Fact]
    public void A_float_equality_is_a_warning_on_the_operator()
    {
        var code = "shader_type spatial;\nvoid fragment() {\n\tfloat a = 1.0;\n\tif (a == 2.0) {\n\t\tALBEDO = vec3(a);\n\t}\n}\n";

        var warning = Assert.Single(Check(code).Warnings);

        Assert.Equal("FLOAT_COMPARISON", warning.Code);
        Assert.Equal("Direct floating-point comparison (this may not evaluate to `true` as you expect). Instead, use `abs(a - b) < 0.0001` for an approximate but predictable comparison.", warning.Message);
        Assert.Equal((4, 8, 2), (warning.Line, warning.Column, warning.Length));
    }

    [Fact]
    public void An_include_file_is_checked_leniently_without_unused_global_warnings()
    {
        const string code = """
            uniform float strength;
            float helper(float x) {
            	float unused = 2.0;
            	return x * strength;
            }
            """;

        var result = Check(code, "res://shaders/common.gdshaderinc");

        NoErrors(result);
        Assert.True(result.IsInclude);
        Assert.Equal("", result.ShaderType);
        Assert.Equal("UNUSED_LOCAL_VARIABLE", Assert.Single(result.Warnings).Code);
    }

    [Fact]
    public void An_include_file_knows_every_shader_types_built_ins()
    {
        NoErrors(Check("vec3 tint() { return vec3(TIME); }\n", "res://shaders/common.gdshaderinc"));
    }

    [Fact]
    public void A_render_mode_in_an_include_matches_Godots_lenient_check()
    {
        // Godot reads an include's render modes against every shader type's, so a mode two types share counts twice.
        var error = SingleError("render_mode blend_mix;\n", "res://shaders/common.gdshaderinc");

        Assert.Equal("Redefinition of render mode: 'blend_mix'. The 'blend' mode has already been set to 'blend_mix'.", error.Message);
    }

    [Fact]
    public void An_error_in_an_include_is_shown_on_the_include_line_and_names_the_file_and_line()
    {
        static string? Include(string path) => path == "res://shaders/lib/noise.gdshaderinc"
            ? "// Noise helpers.\nfloat noise(vec2 p) {\n\treturn undefined_thing;\n}\n"
            : null;
        var code = "shader_type spatial;\n#include \"lib/noise.gdshaderinc\"\nvoid fragment() {\n\tALBEDO = vec3(noise(UV));\n}\n";

        var result = Check(code, Path, Include);

        var error = Assert.Single(result.Errors);
        Assert.Equal("Unknown identifier in expression: 'undefined_thing'.", error.Message);
        Assert.Equal((2, 1), (error.Line, error.Column));
        Assert.Equal("#include \"lib/noise.gdshaderinc\"".Length, error.Length);
        Assert.Equal(("res://shaders/lib/noise.gdshaderinc", 3), (error.IncludeFile, error.IncludeLine));
        Assert.Equal(["res://shaders/lib/noise.gdshaderinc"], result.Includes);
    }

    [Fact]
    public void Code_after_an_include_keeps_its_lines()
    {
        static string? Include(string path) => "float one() {\n\treturn 1.0;\n}\n";
        var code = "shader_type spatial;\n#include \"common.gdshaderinc\"\n\nvoid fragment() {\n\tALBEDO = vec3(one()) + oops;\n}\n";

        var error = SingleError(code, Path, Include);

        Assert.Equal("Unknown identifier in expression: 'oops'.", error.Message);
        Assert.Equal((5, 25), (error.Line, error.Column));
        Assert.Null(error.IncludeFile);
    }

    [Fact]
    public void A_warning_in_an_include_is_on_the_include_line()
    {
        static string? Include(string path) => "float half_of(float x) {\n\tfloat unused = 1.0;\n\treturn x * 0.5;\n}\n";
        var code = "shader_type spatial;\n#include \"common.gdshaderinc\"\nvoid fragment() {\n\tALBEDO = vec3(half_of(1.0));\n}\n";

        var warning = Assert.Single(Check(code, Path, Include).Warnings);

        Assert.Equal("UNUSED_LOCAL_VARIABLE", warning.Code);
        Assert.Equal((2, "res://shaders/common.gdshaderinc", 2), (warning.Line, warning.IncludeFile, warning.IncludeLine));
    }

    [Fact]
    public void A_2000_line_shader_checks_well_under_100_ms()
    {
        var code = LargeShader(2000);
        Assert.True(code.Count(c => c == '\n') >= 2000);
        NoErrors(Check(code));

        // The best of a few runs, after the one above warmed up the JIT, in this thread's CPU time: the check's own
        // time, not the machine's load. Wall-clock time failed on a CI runner with a load average of 39 on four cores
        // (115 ms, run 50670535834), where the check takes 20 to 30 ms on a quiet machine.
        var best = TimeSpan.MaxValue;
        var rounds = new List<string>();
        for (var i = 0; i < 5; i++)
        {
            var collections = GC.CollectionCount(0);
            var wall = Stopwatch.StartNew();
            var start = ThreadCpuTime.Now();
            Check(code);
            var cpu = ThreadCpuTime.Now() - start;
            wall.Stop();
            rounds.Add($"{cpu.TotalMilliseconds:0.0} ms CPU, {wall.Elapsed.TotalMilliseconds:0.0} ms wall, {GC.CollectionCount(0) - collections} gen0 GCs");
            best = cpu < best ? cpu : best;
        }

        Assert.True(best < TimeSpan.FromMilliseconds(100), $"Checking took {best.TotalMilliseconds} ms of CPU at best: {string.Join("; ", rounds)}.");
    }

    internal const string RealisticSpatialShader = """
        shader_type spatial;
        render_mode blend_mix, depth_draw_opaque, cull_back, diffuse_burley, specular_schlick_ggx;

        #define LAYERS 3

        group_uniforms surface;
        uniform sampler2D albedo_texture : source_color, filter_linear_mipmap, repeat_enable;
        uniform sampler2D normal_texture : hint_normal;
        uniform vec4 albedo_color : source_color = vec4(1.0);
        uniform float roughness : hint_range(0.0, 1.0) = 0.5;
        uniform float metallic : hint_range(0.0, 1.0, 0.01) = 0.0;
        group_uniforms;
        uniform int mode : hint_enum("Plain", "Waves") = 1;
        uniform float wave_heights[LAYERS];

        const float WAVE_SPEED = 1.5;

        struct Wave {
        	float height;
        	float frequency;
        };

        varying vec3 world_position;
        varying flat int layer;

        /* Godot's own comment style. */
        float wave(Wave w, float x) {
        	return w.height * sin(x * w.frequency + TIME * WAVE_SPEED);
        }

        void vertex() {
        	float offset = 0.0;
        	for (int i = 0; i < LAYERS; i++) {
        		Wave w = Wave(wave_heights[i], float(i + 1) * 2.0);
        		offset += wave(w, VERTEX.x);
        	}
        	if (mode == 1) {
        		VERTEX.y += offset;
        	}
        	world_position = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
        	layer = int(clamp(offset * 10.0, 0.0, 2.0));
        }

        void fragment() {
        	vec4 albedo = texture(albedo_texture, UV) * albedo_color;
        	switch (layer) {
        		case 0:
        			albedo.rgb *= 0.9;
        			break;
        		default:
        			break;
        	}
        	ALBEDO = albedo.rgb;
        	ROUGHNESS = roughness;
        	METALLIC = metallic;
        	NORMAL_MAP = texture(normal_texture, UV).rgb;
        	EMISSION = vec3(fract(world_position.y));
        }

        void light() {
        	DIFFUSE_LIGHT += clamp(dot(NORMAL, LIGHT), 0.0, 1.0) * ATTENUATION * LIGHT_COLOR / PI;
        }
        """;

    internal static string LargeShader(int lines)
    {
        var sb = new StringBuilder();
        sb.Append("shader_type spatial;\nrender_mode cull_back;\nuniform sampler2D tex : source_color;\nuniform float amount : hint_range(0.0, 1.0) = 0.5;\nvarying vec3 world;\n");
        var functions = 0;
        while (sb.Length == 0 || CountLines(sb) < lines - 20)
        {
            sb.Append("\n// Layer ").Append(functions).Append(".\nvec3 layer").Append(functions).Append("(vec3 base, vec2 uv) {\n");
            sb.Append("\tvec3 color = base;\n");
            sb.Append("\tfor (int i = 0; i < 4; i++) {\n");
            sb.Append("\t\tcolor += texture(tex, uv * float(i + 1)).rgb * amount;\n");
            sb.Append("\t}\n");
            sb.Append("\tif (color.r > 0.5) {\n\t\tcolor = mix(color, vec3(1.0), 0.25);\n\t} else {\n\t\tcolor *= 0.75;\n\t}\n");
            sb.Append("\treturn clamp(color, vec3(0.0), vec3(1.0));\n}\n");
            functions++;
        }
        sb.Append("\nvoid vertex() {\n\tworld = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;\n}\n\nvoid fragment() {\n\tvec3 c = world;\n");
        for (var i = 0; i < functions; i++)
        {
            sb.Append("\tc = layer").Append(i).Append("(c, UV);\n");
        }
        sb.Append("\tALBEDO = c;\n}\n");
        return sb.ToString();
    }

    private static int CountLines(StringBuilder sb)
    {
        var count = 0;
        foreach (var chunk in sb.GetChunks())
        {
            count += chunk.Span.Count('\n');
        }
        return count;
    }
}

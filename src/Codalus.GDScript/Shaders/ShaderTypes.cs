// Ported from Godot Engine's servers/rendering/shader_types.h and shader_types.cpp, tag 4.8-stable.
// Godot Engine is MIT-licensed: Copyright (c) 2014-present Godot Engine contributors;
// Copyright (c) 2007-2014 Juan Linietsky, Ariel Manzur.
//
// Every shader type's built-in variables per stage function, stage functions, render modes and stencil modes, as
// Godot's constructor fills them, in Godot's order. Godot's singleton is a static instance here; RSE::ShaderMode is
// ShaderMode. Nothing is left out.

using static Codalus.GDScript.Shaders.ShaderLanguage;

namespace Codalus.GDScript.Shaders;

/// <summary>Godot's <c>RenderingServerEnums::ShaderMode</c>.</summary>
internal enum ShaderMode
{
    Spatial,
    CanvasItem,
    Particles,
    Sky,
    Fog,
    TextureBlit,
    Max,
}

/// <summary>Godot's <c>ShaderTypes</c>.</summary>
internal sealed class ShaderTypes
{
    private sealed class TypeInfo
    {
        public readonly Dictionary<string, FunctionInfo> Functions = new(StringComparer.Ordinal);
        public readonly List<ModeInfo> Modes = [];
        public readonly List<ModeInfo> StencilModes = [];
    }

    private readonly TypeInfo[] _shaderModes = new TypeInfo[(int)ShaderMode.Max];
    private readonly HashSet<string> _shaderTypes = new(StringComparer.Ordinal);
    private readonly List<string> _shaderTypesList = [];

    public static ShaderTypes Singleton { get; } = new();

    public IReadOnlyDictionary<string, FunctionInfo> GetFunctions(ShaderMode mode) => _shaderModes[(int)mode].Functions;

    public IReadOnlyList<ModeInfo> GetModes(ShaderMode mode) => _shaderModes[(int)mode].Modes;

    public IReadOnlyList<ModeInfo> GetStencilModes(ShaderMode mode) => _shaderModes[(int)mode].StencilModes;

    public IReadOnlySet<string> GetTypes() => _shaderTypes;

    public IReadOnlyList<string> GetTypesList() => _shaderTypesList;

    private TypeInfo Type(ShaderMode mode) => _shaderModes[(int)mode];

    private FunctionInfo Fn(ShaderMode mode, string function)
    {
        var functions = _shaderModes[(int)mode].Functions;
        if (!functions.TryGetValue(function, out var info))
        {
            info = new FunctionInfo();
            functions[function] = info;
        }
        return info;
    }

    private static BuiltInInfo Constt(ShaderLanguage.DataType type) => new(type, true);

    private static BuiltInInfo Constvt(ShaderLanguage.DataType type, Scalar value) => new(type, true, [value]);

    private static StageFunctionInfo StageFunction(string skipFunction, ShaderLanguage.DataType returnType, params (string Name, ShaderLanguage.DataType Type)[] arguments)
    {
        var info = new StageFunctionInfo { SkipFunction = skipFunction, ReturnType = returnType };
        foreach (var (name, type) in arguments)
        {
            info.Arguments.Add(new StageFunctionArgument(name, type));
        }
        return info;
    }

    private ShaderTypes()
    {
        for (var i = 0; i < _shaderModes.Length; i++)
        {
            _shaderModes[i] = new TypeInfo();
        }

        // SPATIAL

        var piScalar = Scalar.FromReal(MathF.PI);
        var tauScalar = Scalar.FromReal(MathF.Tau);
        var eScalar = Scalar.FromReal(MathF.E);

        Fn(ShaderMode.Spatial, "global").BuiltIns["TIME"] = Constt(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Spatial, "global").BuiltIns["EXPOSURE"] = Constt(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Spatial, "global").BuiltIns["IN_SHADOW_PASS"] = Constt(ShaderLanguage.DataType.Bool);
        Fn(ShaderMode.Spatial, "constants").BuiltIns["PI"] = Constvt(ShaderLanguage.DataType.Float, piScalar);
        Fn(ShaderMode.Spatial, "constants").BuiltIns["TAU"] = Constvt(ShaderLanguage.DataType.Float, tauScalar);
        Fn(ShaderMode.Spatial, "constants").BuiltIns["E"] = Constvt(ShaderLanguage.DataType.Float, eScalar);
        Fn(ShaderMode.Spatial, "constants").BuiltIns["OUTPUT_IS_SRGB"] = Constt(ShaderLanguage.DataType.Bool);
        Fn(ShaderMode.Spatial, "constants").BuiltIns["CLIP_SPACE_FAR"] = Constt(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Spatial, "constants").BuiltIns["IS_MULTIVIEW"] = Constt(ShaderLanguage.DataType.Bool);

        Fn(ShaderMode.Spatial, "vertex").BuiltIns["VERTEX"] = new(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Spatial, "vertex").BuiltIns["NORMAL"] = new(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Spatial, "vertex").BuiltIns["TANGENT"] = new(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Spatial, "vertex").BuiltIns["BINORMAL"] = new(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Spatial, "vertex").BuiltIns["POSITION"] = new(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.Spatial, "vertex").BuiltIns["UV"] = new(ShaderLanguage.DataType.Vec2);
        Fn(ShaderMode.Spatial, "vertex").BuiltIns["UV2"] = new(ShaderLanguage.DataType.Vec2);
        Fn(ShaderMode.Spatial, "vertex").BuiltIns["COLOR"] = new(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.Spatial, "vertex").BuiltIns["POINT_SIZE"] = new(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Spatial, "vertex").BuiltIns["Z_CLIP_SCALE"] = new(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Spatial, "vertex").BuiltIns["INSTANCE_ID"] = Constt(ShaderLanguage.DataType.Int);
        Fn(ShaderMode.Spatial, "vertex").BuiltIns["INSTANCE_CUSTOM"] = Constt(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.Spatial, "vertex").BuiltIns["VERTEX_ID"] = Constt(ShaderLanguage.DataType.Int);
        Fn(ShaderMode.Spatial, "vertex").BuiltIns["ROUGHNESS"] = new(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Spatial, "vertex").BuiltIns["BONE_INDICES"] = Constt(ShaderLanguage.DataType.Uvec4);
        Fn(ShaderMode.Spatial, "vertex").BuiltIns["BONE_WEIGHTS"] = Constt(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.Spatial, "vertex").BuiltIns["CUSTOM0"] = Constt(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.Spatial, "vertex").BuiltIns["CUSTOM1"] = Constt(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.Spatial, "vertex").BuiltIns["CUSTOM2"] = Constt(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.Spatial, "vertex").BuiltIns["CUSTOM3"] = Constt(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.Spatial, "vertex").CanDiscard = false;
        Fn(ShaderMode.Spatial, "vertex").MainFunction = true;

        //builtins
        Fn(ShaderMode.Spatial, "vertex").BuiltIns["MODEL_MATRIX"] = Constt(ShaderLanguage.DataType.Mat4);
        Fn(ShaderMode.Spatial, "vertex").BuiltIns["MODEL_NORMAL_MATRIX"] = Constt(ShaderLanguage.DataType.Mat3);
        Fn(ShaderMode.Spatial, "vertex").BuiltIns["VIEW_MATRIX"] = Constt(ShaderLanguage.DataType.Mat4);
        Fn(ShaderMode.Spatial, "vertex").BuiltIns["INV_VIEW_MATRIX"] = Constt(ShaderLanguage.DataType.Mat4);
        Fn(ShaderMode.Spatial, "vertex").BuiltIns["PROJECTION_MATRIX"] = new(ShaderLanguage.DataType.Mat4);
        Fn(ShaderMode.Spatial, "vertex").BuiltIns["INV_PROJECTION_MATRIX"] = Constt(ShaderLanguage.DataType.Mat4);
        Fn(ShaderMode.Spatial, "vertex").BuiltIns["MODELVIEW_MATRIX"] = new(ShaderLanguage.DataType.Mat4);
        Fn(ShaderMode.Spatial, "vertex").BuiltIns["MODELVIEW_NORMAL_MATRIX"] = new(ShaderLanguage.DataType.Mat3);
        Fn(ShaderMode.Spatial, "vertex").BuiltIns["VIEWPORT_SIZE"] = Constt(ShaderLanguage.DataType.Vec2);
        Fn(ShaderMode.Spatial, "vertex").BuiltIns["MAIN_CAM_INV_VIEW_MATRIX"] = Constt(ShaderLanguage.DataType.Mat4);

        Fn(ShaderMode.Spatial, "vertex").BuiltIns["NODE_POSITION_WORLD"] = Constt(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Spatial, "vertex").BuiltIns["CAMERA_POSITION_WORLD"] = Constt(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Spatial, "vertex").BuiltIns["CAMERA_DIRECTION_WORLD"] = Constt(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Spatial, "vertex").BuiltIns["CAMERA_VISIBLE_LAYERS"] = Constt(ShaderLanguage.DataType.Uint);
        Fn(ShaderMode.Spatial, "vertex").BuiltIns["NODE_POSITION_VIEW"] = Constt(ShaderLanguage.DataType.Vec3);

        Fn(ShaderMode.Spatial, "vertex").BuiltIns["VIEW_INDEX"] = Constt(ShaderLanguage.DataType.Int);
        Fn(ShaderMode.Spatial, "vertex").BuiltIns["VIEW_MONO_LEFT"] = Constt(ShaderLanguage.DataType.Int);
        Fn(ShaderMode.Spatial, "vertex").BuiltIns["VIEW_RIGHT"] = Constt(ShaderLanguage.DataType.Int);
        Fn(ShaderMode.Spatial, "vertex").BuiltIns["EYE_OFFSET"] = Constt(ShaderLanguage.DataType.Vec3);

        Fn(ShaderMode.Spatial, "fragment").BuiltIns["VERTEX"] = Constt(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["LIGHT_VERTEX"] = new(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["FRAGCOORD"] = Constt(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["FRONT_FACING"] = Constt(ShaderLanguage.DataType.Bool);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["NORMAL"] = new(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["TANGENT"] = new(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["BINORMAL"] = new(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["VIEW"] = Constt(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["NORMAL_MAP"] = new(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["NORMAL_MAP_DEPTH"] = new(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["BENT_NORMAL_MAP"] = new(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["UV"] = Constt(ShaderLanguage.DataType.Vec2);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["UV2"] = Constt(ShaderLanguage.DataType.Vec2);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["COLOR"] = Constt(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["ALBEDO"] = new(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["PREMUL_ALPHA_FACTOR"] = new(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["ALPHA"] = new(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["METALLIC"] = new(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["SPECULAR"] = new(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["ROUGHNESS"] = new(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["RIM"] = new(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["RIM_TINT"] = new(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["CLEARCOAT"] = new(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["CLEARCOAT_ROUGHNESS"] = new(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["ANISOTROPY"] = new(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["ANISOTROPY_FLOW"] = new(ShaderLanguage.DataType.Vec2);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["SSS_STRENGTH"] = new(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["SSS_TRANSMITTANCE_COLOR"] = new(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["SSS_TRANSMITTANCE_DEPTH"] = new(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["SSS_TRANSMITTANCE_BOOST"] = new(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["BACKLIGHT"] = new(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["AO"] = new(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["AO_LIGHT_AFFECT"] = new(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["EMISSION"] = new(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["DEPTH"] = new(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["SCREEN_UV"] = Constt(ShaderLanguage.DataType.Vec2);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["POINT_COORD"] = Constt(ShaderLanguage.DataType.Vec2);

        Fn(ShaderMode.Spatial, "fragment").BuiltIns["NODE_POSITION_WORLD"] = Constt(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["CAMERA_POSITION_WORLD"] = Constt(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["CAMERA_DIRECTION_WORLD"] = Constt(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["CAMERA_VISIBLE_LAYERS"] = Constt(ShaderLanguage.DataType.Uint);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["NODE_POSITION_VIEW"] = Constt(ShaderLanguage.DataType.Vec3);

        Fn(ShaderMode.Spatial, "fragment").BuiltIns["VIEW_INDEX"] = Constt(ShaderLanguage.DataType.Int);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["VIEW_MONO_LEFT"] = Constt(ShaderLanguage.DataType.Int);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["VIEW_RIGHT"] = Constt(ShaderLanguage.DataType.Int);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["EYE_OFFSET"] = Constt(ShaderLanguage.DataType.Vec3);

        Fn(ShaderMode.Spatial, "fragment").BuiltIns["MODEL_MATRIX"] = Constt(ShaderLanguage.DataType.Mat4);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["MODEL_NORMAL_MATRIX"] = Constt(ShaderLanguage.DataType.Mat3);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["VIEW_MATRIX"] = Constt(ShaderLanguage.DataType.Mat4);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["INV_VIEW_MATRIX"] = Constt(ShaderLanguage.DataType.Mat4);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["PROJECTION_MATRIX"] = Constt(ShaderLanguage.DataType.Mat4);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["INV_PROJECTION_MATRIX"] = Constt(ShaderLanguage.DataType.Mat4);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["VIEWPORT_SIZE"] = Constt(ShaderLanguage.DataType.Vec2);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["FOG"] = new(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["RADIANCE"] = new(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["IRRADIANCE"] = new(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.Spatial, "fragment").CanDiscard = true;
        Fn(ShaderMode.Spatial, "fragment").MainFunction = true;

        Fn(ShaderMode.Spatial, "fragment").BuiltIns["ALPHA_SCISSOR_THRESHOLD"] = new(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["ALPHA_HASH_SCALE"] = new(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["ALPHA_ANTIALIASING_EDGE"] = new(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["ALPHA_TEXTURE_COORDINATE"] = new(ShaderLanguage.DataType.Vec2);

        // texture streaming
        Fn(ShaderMode.Spatial, "fragment").BuiltIns["STREAMING_LOD"] = new(ShaderLanguage.DataType.Float);

        Fn(ShaderMode.Spatial, "light").BuiltIns["MODEL_MATRIX"] = Constt(ShaderLanguage.DataType.Mat4);
        Fn(ShaderMode.Spatial, "light").BuiltIns["VIEW_MATRIX"] = Constt(ShaderLanguage.DataType.Mat4);
        Fn(ShaderMode.Spatial, "light").BuiltIns["INV_VIEW_MATRIX"] = Constt(ShaderLanguage.DataType.Mat4);
        Fn(ShaderMode.Spatial, "light").BuiltIns["PROJECTION_MATRIX"] = Constt(ShaderLanguage.DataType.Mat4);
        Fn(ShaderMode.Spatial, "light").BuiltIns["INV_PROJECTION_MATRIX"] = Constt(ShaderLanguage.DataType.Mat4);
        Fn(ShaderMode.Spatial, "light").BuiltIns["VIEWPORT_SIZE"] = Constt(ShaderLanguage.DataType.Vec2);

        Fn(ShaderMode.Spatial, "light").BuiltIns["FRAGCOORD"] = Constt(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.Spatial, "light").BuiltIns["NORMAL"] = Constt(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Spatial, "light").BuiltIns["UV"] = Constt(ShaderLanguage.DataType.Vec2);
        Fn(ShaderMode.Spatial, "light").BuiltIns["UV2"] = Constt(ShaderLanguage.DataType.Vec2);
        Fn(ShaderMode.Spatial, "light").BuiltIns["VIEW"] = Constt(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Spatial, "light").BuiltIns["SPECULAR_AMOUNT"] = Constt(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Spatial, "light").BuiltIns["LIGHT"] = Constt(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Spatial, "light").BuiltIns["LIGHT_COLOR"] = Constt(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Spatial, "light").BuiltIns["LIGHT_IS_DIRECTIONAL"] = Constt(ShaderLanguage.DataType.Bool);
        Fn(ShaderMode.Spatial, "light").BuiltIns["LIGHT_IS_AREA"] = Constt(ShaderLanguage.DataType.Bool);
        Fn(ShaderMode.Spatial, "light").BuiltIns["LIGHT_AREA_DIFFUSE_MULTIPLIER"] = Constt(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Spatial, "light").BuiltIns["LIGHT_AREA_SPECULAR_MULTIPLIER"] = Constt(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Spatial, "light").BuiltIns["ATTENUATION"] = Constt(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Spatial, "light").BuiltIns["ALBEDO"] = Constt(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Spatial, "light").BuiltIns["BACKLIGHT"] = Constt(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Spatial, "light").BuiltIns["METALLIC"] = Constt(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Spatial, "light").BuiltIns["ROUGHNESS"] = Constt(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Spatial, "light").BuiltIns["DIFFUSE_LIGHT"] = new(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Spatial, "light").BuiltIns["SPECULAR_LIGHT"] = new(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Spatial, "light").BuiltIns["ALPHA"] = new(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Spatial, "light").BuiltIns["SCREEN_UV"] = Constt(ShaderLanguage.DataType.Vec2);

        Fn(ShaderMode.Spatial, "light").CanDiscard = true;
        Fn(ShaderMode.Spatial, "light").MainFunction = true;

        // spatial render modes
        Type(ShaderMode.Spatial).Modes.Add(new("blend", "mix", "add", "sub", "mul", "premul_alpha"));
        Type(ShaderMode.Spatial).Modes.Add(new("depth_draw", "opaque", "always", "never"));
        Type(ShaderMode.Spatial).Modes.Add(new("depth_prepass_alpha"));
        Type(ShaderMode.Spatial).Modes.Add(new("depth_test", "default", "disabled", "inverted"));
        Type(ShaderMode.Spatial).Modes.Add(new("sss_mode_skin"));
        Type(ShaderMode.Spatial).Modes.Add(new("cull", "back", "front", "disabled"));
        Type(ShaderMode.Spatial).Modes.Add(new("unshaded"));
        Type(ShaderMode.Spatial).Modes.Add(new("wireframe"));
        Type(ShaderMode.Spatial).Modes.Add(new("diffuse", "lambert", "lambert_wrap", "burley", "toon"));
        Type(ShaderMode.Spatial).Modes.Add(new("specular", "schlick_ggx", "toon", "disabled"));
        Type(ShaderMode.Spatial).Modes.Add(new("skip_vertex_transform"));
        Type(ShaderMode.Spatial).Modes.Add(new("world_vertex_coords"));
        Type(ShaderMode.Spatial).Modes.Add(new("ensure_correct_normals"));
        Type(ShaderMode.Spatial).Modes.Add(new("shadows_disabled"));
        Type(ShaderMode.Spatial).Modes.Add(new("ambient_light_disabled"));
        Type(ShaderMode.Spatial).Modes.Add(new("shadow_to_opacity"));
        Type(ShaderMode.Spatial).Modes.Add(new("vertex_lighting"));
        Type(ShaderMode.Spatial).Modes.Add(new("particle_trails"));
        Type(ShaderMode.Spatial).Modes.Add(new("alpha_to_coverage"));
        Type(ShaderMode.Spatial).Modes.Add(new("alpha_to_coverage_and_one"));
        Type(ShaderMode.Spatial).Modes.Add(new("debug_shadow_splits"));
        Type(ShaderMode.Spatial).Modes.Add(new("fog_disabled"));
        Type(ShaderMode.Spatial).Modes.Add(new("specular_occlusion_disabled"));
        Type(ShaderMode.Spatial).StencilModes.Add(new("read"));
        Type(ShaderMode.Spatial).StencilModes.Add(new("write"));
        Type(ShaderMode.Spatial).StencilModes.Add(new("write_depth_fail"));
        Type(ShaderMode.Spatial).StencilModes.Add(new("compare", "always", "less", "equal", "less_or_equal", "greater", "not_equal", "greater_or_equal"));

        // CANVAS ITEM

        Fn(ShaderMode.CanvasItem, "global").BuiltIns["TIME"] = Constt(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.CanvasItem, "constants").BuiltIns["PI"] = Constvt(ShaderLanguage.DataType.Float, piScalar);
        Fn(ShaderMode.CanvasItem, "constants").BuiltIns["TAU"] = Constvt(ShaderLanguage.DataType.Float, tauScalar);
        Fn(ShaderMode.CanvasItem, "constants").BuiltIns["E"] = Constvt(ShaderLanguage.DataType.Float, eScalar);

        Fn(ShaderMode.CanvasItem, "vertex").BuiltIns["VERTEX"] = new(ShaderLanguage.DataType.Vec2);
        Fn(ShaderMode.CanvasItem, "vertex").BuiltIns["UV"] = new(ShaderLanguage.DataType.Vec2);
        Fn(ShaderMode.CanvasItem, "vertex").BuiltIns["COLOR"] = new(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.CanvasItem, "vertex").BuiltIns["POINT_SIZE"] = new(ShaderLanguage.DataType.Float);

        Fn(ShaderMode.CanvasItem, "vertex").BuiltIns["MODEL_MATRIX"] = Constt(ShaderLanguage.DataType.Mat4);
        Fn(ShaderMode.CanvasItem, "vertex").BuiltIns["CANVAS_MATRIX"] = Constt(ShaderLanguage.DataType.Mat4);
        Fn(ShaderMode.CanvasItem, "vertex").BuiltIns["SCREEN_MATRIX"] = Constt(ShaderLanguage.DataType.Mat4);
        Fn(ShaderMode.CanvasItem, "vertex").BuiltIns["INSTANCE_CUSTOM"] = Constt(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.CanvasItem, "vertex").BuiltIns["INSTANCE_ID"] = Constt(ShaderLanguage.DataType.Int);
        Fn(ShaderMode.CanvasItem, "vertex").BuiltIns["VERTEX_ID"] = Constt(ShaderLanguage.DataType.Int);
        Fn(ShaderMode.CanvasItem, "vertex").BuiltIns["AT_LIGHT_PASS"] = Constt(ShaderLanguage.DataType.Bool);
        Fn(ShaderMode.CanvasItem, "vertex").BuiltIns["TEXTURE_PIXEL_SIZE"] = Constt(ShaderLanguage.DataType.Vec2);
        Fn(ShaderMode.CanvasItem, "vertex").BuiltIns["CUSTOM0"] = Constt(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.CanvasItem, "vertex").BuiltIns["CUSTOM1"] = Constt(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.CanvasItem, "vertex").CanDiscard = false;
        Fn(ShaderMode.CanvasItem, "vertex").MainFunction = true;

        Fn(ShaderMode.CanvasItem, "fragment").BuiltIns["VERTEX"] = new(ShaderLanguage.DataType.Vec2);
        Fn(ShaderMode.CanvasItem, "fragment").BuiltIns["SHADOW_VERTEX"] = new(ShaderLanguage.DataType.Vec2);
        Fn(ShaderMode.CanvasItem, "fragment").BuiltIns["LIGHT_VERTEX"] = new(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.CanvasItem, "fragment").BuiltIns["FRAGCOORD"] = Constt(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.CanvasItem, "fragment").BuiltIns["NORMAL"] = new(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.CanvasItem, "fragment").BuiltIns["NORMAL_MAP"] = new(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.CanvasItem, "fragment").BuiltIns["NORMAL_MAP_DEPTH"] = new(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.CanvasItem, "fragment").BuiltIns["UV"] = Constt(ShaderLanguage.DataType.Vec2);
        Fn(ShaderMode.CanvasItem, "fragment").BuiltIns["COLOR"] = new(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.CanvasItem, "fragment").BuiltIns["TEXTURE"] = Constt(ShaderLanguage.DataType.Sampler2D);
        Fn(ShaderMode.CanvasItem, "fragment").BuiltIns["TEXTURE_PIXEL_SIZE"] = Constt(ShaderLanguage.DataType.Vec2);
        Fn(ShaderMode.CanvasItem, "fragment").BuiltIns["NORMAL_TEXTURE"] = Constt(ShaderLanguage.DataType.Sampler2D);
        Fn(ShaderMode.CanvasItem, "fragment").BuiltIns["SPECULAR_SHININESS_TEXTURE"] = Constt(ShaderLanguage.DataType.Sampler2D);
        Fn(ShaderMode.CanvasItem, "fragment").BuiltIns["SPECULAR_SHININESS"] = Constt(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.CanvasItem, "fragment").BuiltIns["SCREEN_UV"] = Constt(ShaderLanguage.DataType.Vec2);
        Fn(ShaderMode.CanvasItem, "fragment").BuiltIns["REGION_RECT"] = Constt(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.CanvasItem, "fragment").BuiltIns["SCREEN_PIXEL_SIZE"] = Constt(ShaderLanguage.DataType.Vec2);
        Fn(ShaderMode.CanvasItem, "fragment").BuiltIns["POINT_COORD"] = Constt(ShaderLanguage.DataType.Vec2);
        Fn(ShaderMode.CanvasItem, "fragment").BuiltIns["AT_LIGHT_PASS"] = Constt(ShaderLanguage.DataType.Bool);
        Fn(ShaderMode.CanvasItem, "fragment").CanDiscard = true;
        Fn(ShaderMode.CanvasItem, "fragment").MainFunction = true;

        {
            var func = StageFunction("vertex", ShaderLanguage.DataType.Float, ("sdf_pos", ShaderLanguage.DataType.Vec2)); // Whether it could emit.
            Fn(ShaderMode.CanvasItem, "fragment").StageFunctions["texture_sdf"] = func;
            Fn(ShaderMode.CanvasItem, "light").StageFunctions["texture_sdf"] = func;
            func = StageFunction("vertex", ShaderLanguage.DataType.Vec2, ("sdf_pos", ShaderLanguage.DataType.Vec2)); // Whether it could emit.
            Fn(ShaderMode.CanvasItem, "fragment").StageFunctions["sdf_to_screen_uv"] = func;
            Fn(ShaderMode.CanvasItem, "light").StageFunctions["sdf_to_screen_uv"] = func;
            Fn(ShaderMode.CanvasItem, "fragment").StageFunctions["texture_sdf_normal"] = func;
            Fn(ShaderMode.CanvasItem, "light").StageFunctions["texture_sdf_normal"] = func;
        }

        {
            var func = StageFunction("vertex", ShaderLanguage.DataType.Vec2, ("uv", ShaderLanguage.DataType.Vec2)); // Whether it could emit.
            Fn(ShaderMode.CanvasItem, "fragment").StageFunctions["screen_uv_to_sdf"] = func;
            Fn(ShaderMode.CanvasItem, "light").StageFunctions["screen_uv_to_sdf"] = func;
        }

        Fn(ShaderMode.CanvasItem, "light").BuiltIns["FRAGCOORD"] = Constt(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.CanvasItem, "light").BuiltIns["NORMAL"] = Constt(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.CanvasItem, "light").BuiltIns["COLOR"] = Constt(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.CanvasItem, "light").BuiltIns["UV"] = Constt(ShaderLanguage.DataType.Vec2);
        Fn(ShaderMode.CanvasItem, "light").BuiltIns["SPECULAR_SHININESS"] = Constt(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.CanvasItem, "light").BuiltIns["LIGHT_COLOR"] = Constt(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.CanvasItem, "light").BuiltIns["LIGHT_POSITION"] = Constt(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.CanvasItem, "light").BuiltIns["LIGHT_DIRECTION"] = Constt(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.CanvasItem, "light").BuiltIns["LIGHT_ENERGY"] = Constt(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.CanvasItem, "light").BuiltIns["LIGHT_IS_DIRECTIONAL"] = Constt(ShaderLanguage.DataType.Bool);
        Fn(ShaderMode.CanvasItem, "light").BuiltIns["LIGHT_VERTEX"] = Constt(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.CanvasItem, "light").BuiltIns["LIGHT"] = new(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.CanvasItem, "light").BuiltIns["SHADOW_MODULATE"] = new(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.CanvasItem, "light").BuiltIns["SCREEN_UV"] = Constt(ShaderLanguage.DataType.Vec2);
        Fn(ShaderMode.CanvasItem, "light").BuiltIns["TEXTURE"] = Constt(ShaderLanguage.DataType.Sampler2D);
        Fn(ShaderMode.CanvasItem, "light").BuiltIns["TEXTURE_PIXEL_SIZE"] = Constt(ShaderLanguage.DataType.Vec2);
        Fn(ShaderMode.CanvasItem, "light").BuiltIns["POINT_COORD"] = Constt(ShaderLanguage.DataType.Vec2);
        Fn(ShaderMode.CanvasItem, "light").CanDiscard = true;
        Fn(ShaderMode.CanvasItem, "light").MainFunction = true;

        // canvasitem render modes
        Type(ShaderMode.CanvasItem).Modes.Add(new("skip_vertex_transform"));
        Type(ShaderMode.CanvasItem).Modes.Add(new("blend", "mix", "add", "sub", "mul", "premul_alpha", "disabled"));
        Type(ShaderMode.CanvasItem).Modes.Add(new("unshaded"));
        Type(ShaderMode.CanvasItem).Modes.Add(new("light_only"));
        Type(ShaderMode.CanvasItem).Modes.Add(new("world_vertex_coords"));

        // PARTICLES

        Fn(ShaderMode.Particles, "global").BuiltIns["TIME"] = Constt(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Particles, "constants").BuiltIns["PI"] = Constvt(ShaderLanguage.DataType.Float, piScalar);
        Fn(ShaderMode.Particles, "constants").BuiltIns["TAU"] = Constvt(ShaderLanguage.DataType.Float, tauScalar);
        Fn(ShaderMode.Particles, "constants").BuiltIns["E"] = Constvt(ShaderLanguage.DataType.Float, eScalar);

        Fn(ShaderMode.Particles, "start").BuiltIns["COLOR"] = new(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.Particles, "start").BuiltIns["VELOCITY"] = new(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Particles, "start").BuiltIns["MASS"] = new(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Particles, "start").BuiltIns["ACTIVE"] = new(ShaderLanguage.DataType.Bool);
        Fn(ShaderMode.Particles, "start").BuiltIns["CUSTOM"] = new(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.Particles, "start").BuiltIns["USERDATA1"] = new(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.Particles, "start").BuiltIns["USERDATA2"] = new(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.Particles, "start").BuiltIns["USERDATA3"] = new(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.Particles, "start").BuiltIns["USERDATA4"] = new(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.Particles, "start").BuiltIns["USERDATA5"] = new(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.Particles, "start").BuiltIns["USERDATA6"] = new(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.Particles, "start").BuiltIns["TRANSFORM"] = new(ShaderLanguage.DataType.Mat4);
        Fn(ShaderMode.Particles, "start").BuiltIns["LIFETIME"] = Constt(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Particles, "start").BuiltIns["DELTA"] = Constt(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Particles, "start").BuiltIns["NUMBER"] = Constt(ShaderLanguage.DataType.Uint);
        Fn(ShaderMode.Particles, "start").BuiltIns["INDEX"] = Constt(ShaderLanguage.DataType.Uint);
        Fn(ShaderMode.Particles, "start").BuiltIns["EMISSION_TRANSFORM"] = Constt(ShaderLanguage.DataType.Mat4);
        Fn(ShaderMode.Particles, "start").BuiltIns["EMITTER_VELOCITY"] = Constt(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Particles, "start").BuiltIns["INTERPOLATE_TO_END"] = Constt(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Particles, "start").BuiltIns["RANDOM_SEED"] = Constt(ShaderLanguage.DataType.Uint);
        Fn(ShaderMode.Particles, "start").BuiltIns["FLAG_EMIT_POSITION"] = Constt(ShaderLanguage.DataType.Uint);
        Fn(ShaderMode.Particles, "start").BuiltIns["FLAG_EMIT_ROT_SCALE"] = Constt(ShaderLanguage.DataType.Uint);
        Fn(ShaderMode.Particles, "start").BuiltIns["FLAG_EMIT_VELOCITY"] = Constt(ShaderLanguage.DataType.Uint);
        Fn(ShaderMode.Particles, "start").BuiltIns["FLAG_EMIT_COLOR"] = Constt(ShaderLanguage.DataType.Uint);
        Fn(ShaderMode.Particles, "start").BuiltIns["FLAG_EMIT_CUSTOM"] = Constt(ShaderLanguage.DataType.Uint);
        Fn(ShaderMode.Particles, "start").BuiltIns["RESTART_POSITION"] = Constt(ShaderLanguage.DataType.Bool);
        Fn(ShaderMode.Particles, "start").BuiltIns["RESTART_ROT_SCALE"] = Constt(ShaderLanguage.DataType.Bool);
        Fn(ShaderMode.Particles, "start").BuiltIns["RESTART_VELOCITY"] = Constt(ShaderLanguage.DataType.Bool);
        Fn(ShaderMode.Particles, "start").BuiltIns["RESTART_COLOR"] = Constt(ShaderLanguage.DataType.Bool);
        Fn(ShaderMode.Particles, "start").BuiltIns["RESTART_CUSTOM"] = Constt(ShaderLanguage.DataType.Bool);
        Fn(ShaderMode.Particles, "start").BuiltIns["AMOUNT_RATIO"] = Constt(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Particles, "start").MainFunction = true;

        Fn(ShaderMode.Particles, "process").BuiltIns["COLOR"] = new(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.Particles, "process").BuiltIns["VELOCITY"] = new(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Particles, "process").BuiltIns["MASS"] = new(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Particles, "process").BuiltIns["ACTIVE"] = new(ShaderLanguage.DataType.Bool);
        Fn(ShaderMode.Particles, "process").BuiltIns["RESTART"] = Constt(ShaderLanguage.DataType.Bool);
        Fn(ShaderMode.Particles, "process").BuiltIns["CUSTOM"] = new(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.Particles, "process").BuiltIns["USERDATA1"] = new(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.Particles, "process").BuiltIns["USERDATA2"] = new(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.Particles, "process").BuiltIns["USERDATA3"] = new(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.Particles, "process").BuiltIns["USERDATA4"] = new(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.Particles, "process").BuiltIns["USERDATA5"] = new(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.Particles, "process").BuiltIns["USERDATA6"] = new(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.Particles, "process").BuiltIns["TRANSFORM"] = new(ShaderLanguage.DataType.Mat4);
        Fn(ShaderMode.Particles, "process").BuiltIns["LIFETIME"] = Constt(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Particles, "process").BuiltIns["DELTA"] = Constt(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Particles, "process").BuiltIns["NUMBER"] = Constt(ShaderLanguage.DataType.Uint);
        Fn(ShaderMode.Particles, "process").BuiltIns["INDEX"] = Constt(ShaderLanguage.DataType.Uint);
        Fn(ShaderMode.Particles, "process").BuiltIns["EMISSION_TRANSFORM"] = Constt(ShaderLanguage.DataType.Mat4);
        Fn(ShaderMode.Particles, "process").BuiltIns["EMITTER_VELOCITY"] = Constt(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Particles, "process").BuiltIns["INTERPOLATE_TO_END"] = Constt(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Particles, "process").BuiltIns["RANDOM_SEED"] = Constt(ShaderLanguage.DataType.Uint);
        Fn(ShaderMode.Particles, "process").BuiltIns["FLAG_EMIT_POSITION"] = Constt(ShaderLanguage.DataType.Uint);
        Fn(ShaderMode.Particles, "process").BuiltIns["FLAG_EMIT_ROT_SCALE"] = Constt(ShaderLanguage.DataType.Uint);
        Fn(ShaderMode.Particles, "process").BuiltIns["FLAG_EMIT_VELOCITY"] = Constt(ShaderLanguage.DataType.Uint);
        Fn(ShaderMode.Particles, "process").BuiltIns["FLAG_EMIT_COLOR"] = Constt(ShaderLanguage.DataType.Uint);
        Fn(ShaderMode.Particles, "process").BuiltIns["FLAG_EMIT_CUSTOM"] = Constt(ShaderLanguage.DataType.Uint);
        Fn(ShaderMode.Particles, "process").BuiltIns["COLLIDED"] = Constt(ShaderLanguage.DataType.Bool);
        Fn(ShaderMode.Particles, "process").BuiltIns["COLLISION_NORMAL"] = Constt(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Particles, "process").BuiltIns["COLLISION_DEPTH"] = Constt(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Particles, "process").BuiltIns["ATTRACTOR_FORCE"] = Constt(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Particles, "process").BuiltIns["AMOUNT_RATIO"] = Constt(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Particles, "process").MainFunction = true;

        {
            var emitVertexFunc = StageFunction(
                "", ShaderLanguage.DataType.Bool, // Whether it could emit.
                ("xform", ShaderLanguage.DataType.Mat4), ("velocity", ShaderLanguage.DataType.Vec3), ("color", ShaderLanguage.DataType.Vec4), ("custom", ShaderLanguage.DataType.Vec4), ("flags", ShaderLanguage.DataType.Uint));
            Fn(ShaderMode.Particles, "start").StageFunctions["emit_subparticle"] = emitVertexFunc;
            Fn(ShaderMode.Particles, "process").StageFunctions["emit_subparticle"] = emitVertexFunc;
        }

        // particles render modes
        Type(ShaderMode.Particles).Modes.Add(new("collision_use_scale"));
        Type(ShaderMode.Particles).Modes.Add(new("disable_force"));
        Type(ShaderMode.Particles).Modes.Add(new("disable_velocity"));
        Type(ShaderMode.Particles).Modes.Add(new("keep_data"));

        // SKY

        Fn(ShaderMode.Sky, "global").BuiltIns["TIME"] = Constt(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Sky, "constants").BuiltIns["PI"] = Constvt(ShaderLanguage.DataType.Float, piScalar);
        Fn(ShaderMode.Sky, "constants").BuiltIns["TAU"] = Constvt(ShaderLanguage.DataType.Float, tauScalar);
        Fn(ShaderMode.Sky, "constants").BuiltIns["E"] = Constvt(ShaderLanguage.DataType.Float, eScalar);
        Fn(ShaderMode.Sky, "global").BuiltIns["POSITION"] = Constt(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Sky, "global").BuiltIns["RADIANCE"] = Constt(ShaderLanguage.DataType.SamplerCube);
        Fn(ShaderMode.Sky, "global").BuiltIns["AT_HALF_RES_PASS"] = Constt(ShaderLanguage.DataType.Bool);
        Fn(ShaderMode.Sky, "global").BuiltIns["AT_QUARTER_RES_PASS"] = Constt(ShaderLanguage.DataType.Bool);
        Fn(ShaderMode.Sky, "global").BuiltIns["AT_CUBEMAP_PASS"] = Constt(ShaderLanguage.DataType.Bool);
        Fn(ShaderMode.Sky, "global").BuiltIns["LIGHT0_ENABLED"] = Constt(ShaderLanguage.DataType.Bool);
        Fn(ShaderMode.Sky, "global").BuiltIns["LIGHT0_DIRECTION"] = Constt(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Sky, "global").BuiltIns["LIGHT0_ENERGY"] = Constt(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Sky, "global").BuiltIns["LIGHT0_COLOR"] = Constt(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Sky, "global").BuiltIns["LIGHT0_SIZE"] = Constt(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Sky, "global").BuiltIns["LIGHT1_ENABLED"] = Constt(ShaderLanguage.DataType.Bool);
        Fn(ShaderMode.Sky, "global").BuiltIns["LIGHT1_DIRECTION"] = Constt(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Sky, "global").BuiltIns["LIGHT1_ENERGY"] = Constt(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Sky, "global").BuiltIns["LIGHT1_COLOR"] = Constt(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Sky, "global").BuiltIns["LIGHT1_SIZE"] = Constt(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Sky, "global").BuiltIns["LIGHT2_ENABLED"] = Constt(ShaderLanguage.DataType.Bool);
        Fn(ShaderMode.Sky, "global").BuiltIns["LIGHT2_DIRECTION"] = Constt(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Sky, "global").BuiltIns["LIGHT2_ENERGY"] = Constt(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Sky, "global").BuiltIns["LIGHT2_COLOR"] = Constt(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Sky, "global").BuiltIns["LIGHT2_SIZE"] = Constt(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Sky, "global").BuiltIns["LIGHT3_ENABLED"] = Constt(ShaderLanguage.DataType.Bool);
        Fn(ShaderMode.Sky, "global").BuiltIns["LIGHT3_DIRECTION"] = Constt(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Sky, "global").BuiltIns["LIGHT3_ENERGY"] = Constt(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Sky, "global").BuiltIns["LIGHT3_COLOR"] = Constt(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Sky, "global").BuiltIns["LIGHT3_SIZE"] = Constt(ShaderLanguage.DataType.Float);

        Fn(ShaderMode.Sky, "sky").BuiltIns["COLOR"] = new(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Sky, "sky").BuiltIns["ALPHA"] = new(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Sky, "sky").BuiltIns["EYEDIR"] = Constt(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Sky, "sky").BuiltIns["SCREEN_UV"] = Constt(ShaderLanguage.DataType.Vec2);
        Fn(ShaderMode.Sky, "sky").BuiltIns["FRAGCOORD"] = Constt(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.Sky, "sky").BuiltIns["SKY_COORDS"] = Constt(ShaderLanguage.DataType.Vec2);
        Fn(ShaderMode.Sky, "sky").BuiltIns["HALF_RES_COLOR"] = Constt(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.Sky, "sky").BuiltIns["QUARTER_RES_COLOR"] = Constt(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.Sky, "sky").BuiltIns["FOG"] = new(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.Sky, "sky").MainFunction = true;

        // sky render modes
        Type(ShaderMode.Sky).Modes.Add(new("use_half_res_pass"));
        Type(ShaderMode.Sky).Modes.Add(new("use_quarter_res_pass"));
        Type(ShaderMode.Sky).Modes.Add(new("disable_fog"));
        Type(ShaderMode.Sky).Modes.Add(new("use_debanding"));

        // FOG

        Fn(ShaderMode.Fog, "global").BuiltIns["TIME"] = Constt(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Fog, "constants").BuiltIns["PI"] = Constvt(ShaderLanguage.DataType.Float, piScalar);
        Fn(ShaderMode.Fog, "constants").BuiltIns["TAU"] = Constvt(ShaderLanguage.DataType.Float, tauScalar);
        Fn(ShaderMode.Fog, "constants").BuiltIns["E"] = Constvt(ShaderLanguage.DataType.Float, eScalar);

        Fn(ShaderMode.Fog, "fog").BuiltIns["WORLD_POSITION"] = Constt(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Fog, "fog").BuiltIns["OBJECT_POSITION"] = Constt(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Fog, "fog").BuiltIns["UVW"] = Constt(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Fog, "fog").BuiltIns["SIZE"] = Constt(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Fog, "fog").BuiltIns["SDF"] = Constt(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Fog, "fog").BuiltIns["ALBEDO"] = new(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Fog, "fog").BuiltIns["DENSITY"] = new(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.Fog, "fog").BuiltIns["EMISSION"] = new(ShaderLanguage.DataType.Vec3);
        Fn(ShaderMode.Fog, "fog").MainFunction = true;

        // TEXTURE_BLIT

        Fn(ShaderMode.TextureBlit, "global").BuiltIns["TIME"] = Constt(ShaderLanguage.DataType.Float);
        Fn(ShaderMode.TextureBlit, "constants").BuiltIns["PI"] = Constvt(ShaderLanguage.DataType.Float, piScalar);
        Fn(ShaderMode.TextureBlit, "constants").BuiltIns["TAU"] = Constvt(ShaderLanguage.DataType.Float, tauScalar);
        Fn(ShaderMode.TextureBlit, "constants").BuiltIns["E"] = Constvt(ShaderLanguage.DataType.Float, eScalar);

        Fn(ShaderMode.TextureBlit, "blit").BuiltIns["FRAGCOORD"] = Constt(ShaderLanguage.DataType.Vec4);

        Fn(ShaderMode.TextureBlit, "blit").BuiltIns["UV"] = Constt(ShaderLanguage.DataType.Vec2);
        Fn(ShaderMode.TextureBlit, "blit").BuiltIns["MODULATE"] = Constt(ShaderLanguage.DataType.Vec4);

        Fn(ShaderMode.TextureBlit, "blit").BuiltIns["COLOR0"] = new(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.TextureBlit, "blit").BuiltIns["COLOR1"] = new(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.TextureBlit, "blit").BuiltIns["COLOR2"] = new(ShaderLanguage.DataType.Vec4);
        Fn(ShaderMode.TextureBlit, "blit").BuiltIns["COLOR3"] = new(ShaderLanguage.DataType.Vec4);

        Fn(ShaderMode.TextureBlit, "blit").MainFunction = true;

        // Texture Blit Modes
        Type(ShaderMode.TextureBlit).Modes.Add(new("blend", "mix", "add", "sub", "mul", "disabled", "premul_alpha"));

        _shaderTypesList.Add("spatial");
        _shaderTypesList.Add("canvas_item");
        _shaderTypesList.Add("particles");
        _shaderTypesList.Add("sky");
        _shaderTypesList.Add("fog");
        _shaderTypesList.Add("texture_blit");

        foreach (var type in _shaderTypesList)
        {
            _shaderTypes.Add(type);
        }
    }
}

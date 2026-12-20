// Ported from Godot Engine's servers/rendering/shader_language.cpp (builtin_func_defs, builtin_func_out_args,
// builtin_func_const_args, frag_only_func_defs, builtin_vectorized_constructors), tag 4.8-stable.
// Godot Engine is MIT-licensed: Copyright (c) 2014-present Godot Engine contributors;
// Copyright (c) 2007-2014 Juan Linietsky, Ariel Manzur.
//
// The tables are Godot's, entry for entry and in Godot's order (the order decides which overload an error names).
// Godot's C arrays end with a nullptr entry; these are arrays. Unset argument types are TYPE_VOID and unset argument
// names nullptr, as in C++.

namespace Codalus.GDScript.Shaders;

internal sealed partial class ShaderLanguage
{
    internal static readonly BuiltinFuncDef[] BuiltinFuncDefs =
    [
        // Constructors.

        new("bvec2", DataType.Bvec2, [DataType.Bool, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("bvec2", DataType.Bvec2, [DataType.Bool, DataType.Bool, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("bvec3", DataType.Bvec3, [DataType.Bool, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("bvec3", DataType.Bvec3, [DataType.Bool, DataType.Bool, DataType.Bool, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("bvec3", DataType.Bvec3, [DataType.Bvec2, DataType.Bool, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("bvec3", DataType.Bvec3, [DataType.Bool, DataType.Bvec2, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("bvec4", DataType.Bvec4, [DataType.Bool, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("bvec4", DataType.Bvec4, [DataType.Bool, DataType.Bool, DataType.Bool, DataType.Bool, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("bvec4", DataType.Bvec4, [DataType.Bool, DataType.Bvec2, DataType.Bool, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("bvec4", DataType.Bvec4, [DataType.Bvec2, DataType.Bool, DataType.Bool, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("bvec4", DataType.Bvec4, [DataType.Bool, DataType.Bool, DataType.Bvec2, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("bvec4", DataType.Bvec4, [DataType.Bool, DataType.Bvec3, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("bvec4", DataType.Bvec4, [DataType.Bvec3, DataType.Bool, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("bvec4", DataType.Bvec4, [DataType.Bvec2, DataType.Bvec2, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),

        new("vec2", DataType.Vec2, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("vec2", DataType.Vec2, [DataType.Float, DataType.Float, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("vec3", DataType.Vec3, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("vec3", DataType.Vec3, [DataType.Float, DataType.Float, DataType.Float, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("vec3", DataType.Vec3, [DataType.Vec2, DataType.Float, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("vec3", DataType.Vec3, [DataType.Float, DataType.Vec2, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("vec4", DataType.Vec4, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("vec4", DataType.Vec4, [DataType.Float, DataType.Float, DataType.Float, DataType.Float, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("vec4", DataType.Vec4, [DataType.Float, DataType.Vec2, DataType.Float, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("vec4", DataType.Vec4, [DataType.Vec2, DataType.Float, DataType.Float, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("vec4", DataType.Vec4, [DataType.Float, DataType.Float, DataType.Vec2, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("vec4", DataType.Vec4, [DataType.Float, DataType.Vec3, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("vec4", DataType.Vec4, [DataType.Vec3, DataType.Float, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("vec4", DataType.Vec4, [DataType.Vec2, DataType.Vec2, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),

        new("ivec2", DataType.Ivec2, [DataType.Int, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("ivec2", DataType.Ivec2, [DataType.Int, DataType.Int, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("ivec3", DataType.Ivec3, [DataType.Int, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("ivec3", DataType.Ivec3, [DataType.Int, DataType.Int, DataType.Int, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("ivec3", DataType.Ivec3, [DataType.Ivec2, DataType.Int, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("ivec3", DataType.Ivec3, [DataType.Int, DataType.Ivec2, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("ivec4", DataType.Ivec4, [DataType.Int, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("ivec4", DataType.Ivec4, [DataType.Int, DataType.Int, DataType.Int, DataType.Int, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("ivec4", DataType.Ivec4, [DataType.Int, DataType.Ivec2, DataType.Int, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("ivec4", DataType.Ivec4, [DataType.Ivec2, DataType.Int, DataType.Int, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("ivec4", DataType.Ivec4, [DataType.Int, DataType.Int, DataType.Ivec2, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("ivec4", DataType.Ivec4, [DataType.Int, DataType.Ivec3, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("ivec4", DataType.Ivec4, [DataType.Ivec3, DataType.Int, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("ivec4", DataType.Ivec4, [DataType.Ivec2, DataType.Ivec2, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),

        new("uvec2", DataType.Uvec2, [DataType.Uint, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("uvec2", DataType.Uvec2, [DataType.Uint, DataType.Uint, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("uvec3", DataType.Uvec3, [DataType.Uint, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("uvec3", DataType.Uvec3, [DataType.Uint, DataType.Uint, DataType.Uint, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("uvec3", DataType.Uvec3, [DataType.Uvec2, DataType.Uint, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("uvec3", DataType.Uvec3, [DataType.Uint, DataType.Uvec2, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("uvec4", DataType.Uvec4, [DataType.Uint, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("uvec4", DataType.Uvec4, [DataType.Uint, DataType.Uint, DataType.Uint, DataType.Uint, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("uvec4", DataType.Uvec4, [DataType.Uint, DataType.Uvec2, DataType.Uint, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("uvec4", DataType.Uvec4, [DataType.Uvec2, DataType.Uint, DataType.Uint, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("uvec4", DataType.Uvec4, [DataType.Uint, DataType.Uint, DataType.Uvec2, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("uvec4", DataType.Uvec4, [DataType.Uint, DataType.Uvec3, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("uvec4", DataType.Uvec4, [DataType.Uvec3, DataType.Uint, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("uvec4", DataType.Uvec4, [DataType.Uvec2, DataType.Uvec2, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),

        new("mat2", DataType.Mat2, [DataType.Vec2, DataType.Vec2, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("mat3", DataType.Mat3, [DataType.Vec3, DataType.Vec3, DataType.Vec3, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("mat4", DataType.Mat4, [DataType.Vec4, DataType.Vec4, DataType.Vec4, DataType.Vec4, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),

        new("mat2", DataType.Mat2, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("mat3", DataType.Mat3, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("mat4", DataType.Mat4, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),

        // Conversion scalars.

        new("int", DataType.Int, [DataType.Bool, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("int", DataType.Int, [DataType.Int, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("int", DataType.Int, [DataType.Uint, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("int", DataType.Int, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),

        new("float", DataType.Float, [DataType.Bool, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("float", DataType.Float, [DataType.Int, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("float", DataType.Float, [DataType.Uint, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("float", DataType.Float, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),

        new("uint", DataType.Uint, [DataType.Bool, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("uint", DataType.Uint, [DataType.Int, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("uint", DataType.Uint, [DataType.Uint, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("uint", DataType.Uint, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),

        new("bool", DataType.Bool, [DataType.Bool, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("bool", DataType.Bool, [DataType.Int, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("bool", DataType.Bool, [DataType.Uint, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("bool", DataType.Bool, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),

        // Conversion vectors.

        new("ivec2", DataType.Ivec2, [DataType.Bvec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("ivec2", DataType.Ivec2, [DataType.Ivec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("ivec2", DataType.Ivec2, [DataType.Uvec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("ivec2", DataType.Ivec2, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),

        new("vec2", DataType.Vec2, [DataType.Bvec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("vec2", DataType.Vec2, [DataType.Ivec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("vec2", DataType.Vec2, [DataType.Uvec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("vec2", DataType.Vec2, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),

        new("uvec2", DataType.Uvec2, [DataType.Bvec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("uvec2", DataType.Uvec2, [DataType.Ivec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("uvec2", DataType.Uvec2, [DataType.Uvec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("uvec2", DataType.Uvec2, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),

        new("bvec2", DataType.Bvec2, [DataType.Bvec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("bvec2", DataType.Bvec2, [DataType.Ivec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("bvec2", DataType.Bvec2, [DataType.Uvec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("bvec2", DataType.Bvec2, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),

        new("ivec3", DataType.Ivec3, [DataType.Bvec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("ivec3", DataType.Ivec3, [DataType.Ivec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("ivec3", DataType.Ivec3, [DataType.Uvec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("ivec3", DataType.Ivec3, [DataType.Vec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),

        new("vec3", DataType.Vec3, [DataType.Bvec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("vec3", DataType.Vec3, [DataType.Ivec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("vec3", DataType.Vec3, [DataType.Uvec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("vec3", DataType.Vec3, [DataType.Vec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),

        new("uvec3", DataType.Uvec3, [DataType.Bvec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("uvec3", DataType.Uvec3, [DataType.Ivec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("uvec3", DataType.Uvec3, [DataType.Uvec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("uvec3", DataType.Uvec3, [DataType.Vec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),

        new("bvec3", DataType.Bvec3, [DataType.Bvec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("bvec3", DataType.Bvec3, [DataType.Ivec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("bvec3", DataType.Bvec3, [DataType.Uvec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("bvec3", DataType.Bvec3, [DataType.Vec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),

        new("ivec4", DataType.Ivec4, [DataType.Bvec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("ivec4", DataType.Ivec4, [DataType.Ivec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("ivec4", DataType.Ivec4, [DataType.Uvec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("ivec4", DataType.Ivec4, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),

        new("vec4", DataType.Vec4, [DataType.Bvec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("vec4", DataType.Vec4, [DataType.Ivec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("vec4", DataType.Vec4, [DataType.Uvec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("vec4", DataType.Vec4, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),

        new("uvec4", DataType.Uvec4, [DataType.Bvec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("uvec4", DataType.Uvec4, [DataType.Ivec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("uvec4", DataType.Uvec4, [DataType.Uvec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("uvec4", DataType.Uvec4, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),

        new("bvec4", DataType.Bvec4, [DataType.Bvec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("bvec4", DataType.Bvec4, [DataType.Ivec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("bvec4", DataType.Bvec4, [DataType.Uvec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("bvec4", DataType.Bvec4, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),

        // Conversion between matrixes.

        new("mat2", DataType.Mat2, [DataType.Mat3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("mat2", DataType.Mat2, [DataType.Mat4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("mat3", DataType.Mat3, [DataType.Mat2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("mat3", DataType.Mat3, [DataType.Mat4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("mat4", DataType.Mat4, [DataType.Mat2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),
        new("mat4", DataType.Mat4, [DataType.Mat3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Global, false),

        // Built-ins - trigonometric functions.
        // radians

        new("radians", DataType.Float, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["degrees", null, null, null, null], SubClassTag.Global, false),
        new("radians", DataType.Vec2, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["degrees", null, null, null, null], SubClassTag.Global, false),
        new("radians", DataType.Vec3, [DataType.Vec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["degrees", null, null, null, null], SubClassTag.Global, false),
        new("radians", DataType.Vec4, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["degrees", null, null, null, null], SubClassTag.Global, false),

        // degrees

        new("degrees", DataType.Float, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["radians", null, null, null, null], SubClassTag.Global, false),
        new("degrees", DataType.Vec2, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["radians", null, null, null, null], SubClassTag.Global, false),
        new("degrees", DataType.Vec3, [DataType.Vec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["radians", null, null, null, null], SubClassTag.Global, false),
        new("degrees", DataType.Vec4, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["radians", null, null, null, null], SubClassTag.Global, false),

        // sin

        new("sin", DataType.Float, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["angle", null, null, null, null], SubClassTag.Global, false),
        new("sin", DataType.Vec2, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["angle", null, null, null, null], SubClassTag.Global, false),
        new("sin", DataType.Vec3, [DataType.Vec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["angle", null, null, null, null], SubClassTag.Global, false),
        new("sin", DataType.Vec4, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["angle", null, null, null, null], SubClassTag.Global, false),

        // cos

        new("cos", DataType.Float, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["angle", null, null, null, null], SubClassTag.Global, false),
        new("cos", DataType.Vec2, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["angle", null, null, null, null], SubClassTag.Global, false),
        new("cos", DataType.Vec3, [DataType.Vec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["angle", null, null, null, null], SubClassTag.Global, false),
        new("cos", DataType.Vec4, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["angle", null, null, null, null], SubClassTag.Global, false),

        // tan

        new("tan", DataType.Float, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["angle", null, null, null, null], SubClassTag.Global, false),
        new("tan", DataType.Vec2, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["angle", null, null, null, null], SubClassTag.Global, false),
        new("tan", DataType.Vec3, [DataType.Vec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["angle", null, null, null, null], SubClassTag.Global, false),
        new("tan", DataType.Vec4, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["angle", null, null, null, null], SubClassTag.Global, false),

        // asin

        new("asin", DataType.Float, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("asin", DataType.Vec2, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("asin", DataType.Vec3, [DataType.Vec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("asin", DataType.Vec4, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),

        // acos

        new("acos", DataType.Float, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("acos", DataType.Vec2, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("acos", DataType.Vec3, [DataType.Vec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("acos", DataType.Vec4, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),

        // atan

        new("atan", DataType.Float, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["y_over_x", null, null, null, null], SubClassTag.Global, false),
        new("atan", DataType.Vec2, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["y_over_x", null, null, null, null], SubClassTag.Global, false),
        new("atan", DataType.Vec3, [DataType.Vec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["y_over_x", null, null, null, null], SubClassTag.Global, false),
        new("atan", DataType.Vec4, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["y_over_x", null, null, null, null], SubClassTag.Global, false),
        new("atan", DataType.Float, [DataType.Float, DataType.Float, DataType.Void, DataType.Void, DataType.Void], ["y", "x", null, null, null], SubClassTag.Global, false),
        new("atan", DataType.Vec2, [DataType.Vec2, DataType.Vec2, DataType.Void, DataType.Void, DataType.Void], ["y", "x", null, null, null], SubClassTag.Global, false),
        new("atan", DataType.Vec3, [DataType.Vec3, DataType.Vec3, DataType.Void, DataType.Void, DataType.Void], ["y", "x", null, null, null], SubClassTag.Global, false),
        new("atan", DataType.Vec4, [DataType.Vec4, DataType.Vec4, DataType.Void, DataType.Void, DataType.Void], ["y", "x", null, null, null], SubClassTag.Global, false),

        // sinh

        new("sinh", DataType.Float, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("sinh", DataType.Vec2, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("sinh", DataType.Vec3, [DataType.Vec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("sinh", DataType.Vec4, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),

        // cosh

        new("cosh", DataType.Float, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("cosh", DataType.Vec2, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("cosh", DataType.Vec3, [DataType.Vec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("cosh", DataType.Vec4, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),

        // tanh

        new("tanh", DataType.Float, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("tanh", DataType.Vec2, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("tanh", DataType.Vec3, [DataType.Vec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("tanh", DataType.Vec4, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),

        // asinh

        new("asinh", DataType.Float, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("asinh", DataType.Vec2, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("asinh", DataType.Vec3, [DataType.Vec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("asinh", DataType.Vec4, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),

        // acosh

        new("acosh", DataType.Float, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("acosh", DataType.Vec2, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("acosh", DataType.Vec3, [DataType.Vec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("acosh", DataType.Vec4, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),

        // atanh

        new("atanh", DataType.Float, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("atanh", DataType.Vec2, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("atanh", DataType.Vec3, [DataType.Vec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("atanh", DataType.Vec4, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),

        // Builtins - exponential functions.
        // pow

        new("pow", DataType.Float, [DataType.Float, DataType.Float, DataType.Void, DataType.Void, DataType.Void], ["x", "y", null, null, null], SubClassTag.Global, false),
        new("pow", DataType.Vec2, [DataType.Vec2, DataType.Vec2, DataType.Void, DataType.Void, DataType.Void], ["x", "y", null, null, null], SubClassTag.Global, false),
        new("pow", DataType.Vec3, [DataType.Vec3, DataType.Vec3, DataType.Void, DataType.Void, DataType.Void], ["x", "y", null, null, null], SubClassTag.Global, false),
        new("pow", DataType.Vec4, [DataType.Vec4, DataType.Vec4, DataType.Void, DataType.Void, DataType.Void], ["x", "y", null, null, null], SubClassTag.Global, false),

        // exp

        new("exp", DataType.Float, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("exp", DataType.Vec2, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("exp", DataType.Vec3, [DataType.Vec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("exp", DataType.Vec4, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),

        // log

        new("log", DataType.Float, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("log", DataType.Vec2, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("log", DataType.Vec3, [DataType.Vec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("log", DataType.Vec4, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),

        // exp2

        new("exp2", DataType.Float, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("exp2", DataType.Vec2, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("exp2", DataType.Vec3, [DataType.Vec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("exp2", DataType.Vec4, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),

        // log2

        new("log2", DataType.Float, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("log2", DataType.Vec2, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("log2", DataType.Vec3, [DataType.Vec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("log2", DataType.Vec4, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),

        // sqrt

        new("sqrt", DataType.Float, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("sqrt", DataType.Vec2, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("sqrt", DataType.Vec3, [DataType.Vec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("sqrt", DataType.Vec4, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),

        // inversesqrt

        new("inversesqrt", DataType.Float, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("inversesqrt", DataType.Vec2, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("inversesqrt", DataType.Vec3, [DataType.Vec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("inversesqrt", DataType.Vec4, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),

        // Built-ins - common functions.
        // abs

        new("abs", DataType.Float, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("abs", DataType.Vec2, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("abs", DataType.Vec3, [DataType.Vec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("abs", DataType.Vec4, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),

        new("abs", DataType.Int, [DataType.Int, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("abs", DataType.Ivec2, [DataType.Ivec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("abs", DataType.Ivec3, [DataType.Ivec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("abs", DataType.Ivec4, [DataType.Ivec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),

        // sign

        new("sign", DataType.Float, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("sign", DataType.Vec2, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("sign", DataType.Vec3, [DataType.Vec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("sign", DataType.Vec4, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),

        new("sign", DataType.Int, [DataType.Int, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("sign", DataType.Ivec2, [DataType.Ivec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("sign", DataType.Ivec3, [DataType.Ivec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("sign", DataType.Ivec4, [DataType.Ivec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),

        // floor

        new("floor", DataType.Float, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("floor", DataType.Vec2, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("floor", DataType.Vec3, [DataType.Vec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("floor", DataType.Vec4, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),

        // trunc

        new("trunc", DataType.Float, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("trunc", DataType.Vec2, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("trunc", DataType.Vec3, [DataType.Vec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("trunc", DataType.Vec4, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),

        // round

        new("round", DataType.Float, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("round", DataType.Vec2, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("round", DataType.Vec3, [DataType.Vec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("round", DataType.Vec4, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),

        // roundEven

        new("roundEven", DataType.Float, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("roundEven", DataType.Vec2, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("roundEven", DataType.Vec3, [DataType.Vec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("roundEven", DataType.Vec4, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),

        // ceil

        new("ceil", DataType.Float, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("ceil", DataType.Vec2, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("ceil", DataType.Vec3, [DataType.Vec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("ceil", DataType.Vec4, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),

        // fract

        new("fract", DataType.Float, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("fract", DataType.Vec2, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("fract", DataType.Vec3, [DataType.Vec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("fract", DataType.Vec4, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),

        // mod

        new("mod", DataType.Float, [DataType.Float, DataType.Float, DataType.Void, DataType.Void, DataType.Void], ["x", "y", null, null, null], SubClassTag.Global, false),
        new("mod", DataType.Vec2, [DataType.Vec2, DataType.Vec2, DataType.Void, DataType.Void, DataType.Void], ["x", "y", null, null, null], SubClassTag.Global, false),
        new("mod", DataType.Vec2, [DataType.Vec2, DataType.Float, DataType.Void, DataType.Void, DataType.Void], ["x", "y", null, null, null], SubClassTag.Global, false),
        new("mod", DataType.Vec3, [DataType.Vec3, DataType.Vec3, DataType.Void, DataType.Void, DataType.Void], ["x", "y", null, null, null], SubClassTag.Global, false),
        new("mod", DataType.Vec3, [DataType.Vec3, DataType.Float, DataType.Void, DataType.Void, DataType.Void], ["x", "y", null, null, null], SubClassTag.Global, false),
        new("mod", DataType.Vec4, [DataType.Vec4, DataType.Vec4, DataType.Void, DataType.Void, DataType.Void], ["x", "y", null, null, null], SubClassTag.Global, false),
        new("mod", DataType.Vec4, [DataType.Vec4, DataType.Float, DataType.Void, DataType.Void, DataType.Void], ["x", "y", null, null, null], SubClassTag.Global, false),

        // modf

        new("modf", DataType.Float, [DataType.Float, DataType.Float, DataType.Void, DataType.Void, DataType.Void], ["x", "i", null, null, null], SubClassTag.Global, false),
        new("modf", DataType.Vec2, [DataType.Vec2, DataType.Vec2, DataType.Void, DataType.Void, DataType.Void], ["x", "i", null, null, null], SubClassTag.Global, false),
        new("modf", DataType.Vec3, [DataType.Vec3, DataType.Vec3, DataType.Void, DataType.Void, DataType.Void], ["x", "i", null, null, null], SubClassTag.Global, false),
        new("modf", DataType.Vec4, [DataType.Vec4, DataType.Vec4, DataType.Void, DataType.Void, DataType.Void], ["x", "i", null, null, null], SubClassTag.Global, false),

        // min

        new("min", DataType.Float, [DataType.Float, DataType.Float, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("min", DataType.Vec2, [DataType.Vec2, DataType.Vec2, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("min", DataType.Vec2, [DataType.Vec2, DataType.Float, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("min", DataType.Vec3, [DataType.Vec3, DataType.Vec3, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("min", DataType.Vec3, [DataType.Vec3, DataType.Float, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("min", DataType.Vec4, [DataType.Vec4, DataType.Vec4, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("min", DataType.Vec4, [DataType.Vec4, DataType.Float, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),

        new("min", DataType.Int, [DataType.Int, DataType.Int, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("min", DataType.Ivec2, [DataType.Ivec2, DataType.Ivec2, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("min", DataType.Ivec2, [DataType.Ivec2, DataType.Int, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("min", DataType.Ivec3, [DataType.Ivec3, DataType.Ivec3, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("min", DataType.Ivec3, [DataType.Ivec3, DataType.Int, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("min", DataType.Ivec4, [DataType.Ivec4, DataType.Ivec4, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("min", DataType.Ivec4, [DataType.Ivec4, DataType.Int, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),

        new("min", DataType.Uint, [DataType.Uint, DataType.Uint, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("min", DataType.Uvec2, [DataType.Uvec2, DataType.Uvec2, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("min", DataType.Uvec2, [DataType.Uvec2, DataType.Uint, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("min", DataType.Uvec3, [DataType.Uvec3, DataType.Uvec3, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("min", DataType.Uvec3, [DataType.Uvec3, DataType.Uint, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("min", DataType.Uvec4, [DataType.Uvec4, DataType.Uvec4, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("min", DataType.Uvec4, [DataType.Uvec4, DataType.Uint, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),

        // max

        new("max", DataType.Float, [DataType.Float, DataType.Float, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("max", DataType.Vec2, [DataType.Vec2, DataType.Vec2, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("max", DataType.Vec2, [DataType.Vec2, DataType.Float, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("max", DataType.Vec3, [DataType.Vec3, DataType.Vec3, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("max", DataType.Vec3, [DataType.Vec3, DataType.Float, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("max", DataType.Vec4, [DataType.Vec4, DataType.Vec4, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("max", DataType.Vec4, [DataType.Vec4, DataType.Float, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),

        new("max", DataType.Int, [DataType.Int, DataType.Int, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("max", DataType.Ivec2, [DataType.Ivec2, DataType.Ivec2, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("max", DataType.Ivec2, [DataType.Ivec2, DataType.Int, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("max", DataType.Ivec3, [DataType.Ivec3, DataType.Ivec3, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("max", DataType.Ivec3, [DataType.Ivec3, DataType.Int, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("max", DataType.Ivec4, [DataType.Ivec4, DataType.Ivec4, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("max", DataType.Ivec4, [DataType.Ivec4, DataType.Int, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),

        new("max", DataType.Uint, [DataType.Uint, DataType.Uint, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("max", DataType.Uvec2, [DataType.Uvec2, DataType.Uvec2, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("max", DataType.Uvec2, [DataType.Uvec2, DataType.Uint, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("max", DataType.Uvec3, [DataType.Uvec3, DataType.Uvec3, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("max", DataType.Uvec3, [DataType.Uvec3, DataType.Uint, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("max", DataType.Uvec4, [DataType.Uvec4, DataType.Uvec4, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("max", DataType.Uvec4, [DataType.Uvec4, DataType.Uint, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),

        // clamp

        new("clamp", DataType.Float, [DataType.Float, DataType.Float, DataType.Float, DataType.Void, DataType.Void], ["x", "minVal", "maxVal", null, null], SubClassTag.Global, false),
        new("clamp", DataType.Vec2, [DataType.Vec2, DataType.Vec2, DataType.Vec2, DataType.Void, DataType.Void], ["x", "minVal", "maxVal", null, null], SubClassTag.Global, false),
        new("clamp", DataType.Vec3, [DataType.Vec3, DataType.Vec3, DataType.Vec3, DataType.Void, DataType.Void], ["x", "minVal", "maxVal", null, null], SubClassTag.Global, false),
        new("clamp", DataType.Vec4, [DataType.Vec4, DataType.Vec4, DataType.Vec4, DataType.Void, DataType.Void], ["x", "minVal", "maxVal", null, null], SubClassTag.Global, false),
        new("clamp", DataType.Vec2, [DataType.Vec2, DataType.Float, DataType.Float, DataType.Void, DataType.Void], ["x", "minVal", "maxVal", null, null], SubClassTag.Global, false),
        new("clamp", DataType.Vec3, [DataType.Vec3, DataType.Float, DataType.Float, DataType.Void, DataType.Void], ["x", "minVal", "maxVal", null, null], SubClassTag.Global, false),
        new("clamp", DataType.Vec4, [DataType.Vec4, DataType.Float, DataType.Float, DataType.Void, DataType.Void], ["x", "minVal", "maxVal", null, null], SubClassTag.Global, false),

        new("clamp", DataType.Int, [DataType.Int, DataType.Int, DataType.Int, DataType.Void, DataType.Void], ["x", "minVal", "maxVal", null, null], SubClassTag.Global, false),
        new("clamp", DataType.Ivec2, [DataType.Ivec2, DataType.Ivec2, DataType.Ivec2, DataType.Void, DataType.Void], ["x", "minVal", "maxVal", null, null], SubClassTag.Global, false),
        new("clamp", DataType.Ivec3, [DataType.Ivec3, DataType.Ivec3, DataType.Ivec3, DataType.Void, DataType.Void], ["x", "minVal", "maxVal", null, null], SubClassTag.Global, false),
        new("clamp", DataType.Ivec4, [DataType.Ivec4, DataType.Ivec4, DataType.Ivec4, DataType.Void, DataType.Void], ["x", "minVal", "maxVal", null, null], SubClassTag.Global, false),
        new("clamp", DataType.Ivec2, [DataType.Ivec2, DataType.Int, DataType.Int, DataType.Void, DataType.Void], ["x", "minVal", "maxVal", null, null], SubClassTag.Global, false),
        new("clamp", DataType.Ivec3, [DataType.Ivec3, DataType.Int, DataType.Int, DataType.Void, DataType.Void], ["x", "minVal", "maxVal", null, null], SubClassTag.Global, false),
        new("clamp", DataType.Ivec4, [DataType.Ivec4, DataType.Int, DataType.Int, DataType.Void, DataType.Void], ["x", "minVal", "maxVal", null, null], SubClassTag.Global, false),

        new("clamp", DataType.Uint, [DataType.Uint, DataType.Uint, DataType.Uint, DataType.Void, DataType.Void], ["x", "minVal", "maxVal", null, null], SubClassTag.Global, false),
        new("clamp", DataType.Uvec2, [DataType.Uvec2, DataType.Uvec2, DataType.Uvec2, DataType.Void, DataType.Void], ["x", "minVal", "maxVal", null, null], SubClassTag.Global, false),
        new("clamp", DataType.Uvec3, [DataType.Uvec3, DataType.Uvec3, DataType.Uvec3, DataType.Void, DataType.Void], ["x", "minVal", "maxVal", null, null], SubClassTag.Global, false),
        new("clamp", DataType.Uvec4, [DataType.Uvec4, DataType.Uvec4, DataType.Uvec4, DataType.Void, DataType.Void], ["x", "minVal", "maxVal", null, null], SubClassTag.Global, false),
        new("clamp", DataType.Uvec2, [DataType.Uvec2, DataType.Uint, DataType.Uint, DataType.Void, DataType.Void], ["x", "minVal", "maxVal", null, null], SubClassTag.Global, false),
        new("clamp", DataType.Uvec3, [DataType.Uvec3, DataType.Uint, DataType.Uint, DataType.Void, DataType.Void], ["x", "minVal", "maxVal", null, null], SubClassTag.Global, false),
        new("clamp", DataType.Uvec4, [DataType.Uvec4, DataType.Uint, DataType.Uint, DataType.Void, DataType.Void], ["x", "minVal", "maxVal", null, null], SubClassTag.Global, false),

        // mix

        new("mix", DataType.Float, [DataType.Float, DataType.Float, DataType.Float, DataType.Void, DataType.Void], ["a", "b", "value", null, null], SubClassTag.Global, false),
        new("mix", DataType.Vec2, [DataType.Vec2, DataType.Vec2, DataType.Float, DataType.Void, DataType.Void], ["a", "b", "value", null, null], SubClassTag.Global, false),
        new("mix", DataType.Vec2, [DataType.Vec2, DataType.Vec2, DataType.Bvec2, DataType.Void, DataType.Void], ["a", "b", "value", null, null], SubClassTag.Global, false),
        new("mix", DataType.Vec2, [DataType.Vec2, DataType.Vec2, DataType.Vec2, DataType.Void, DataType.Void], ["a", "b", "value", null, null], SubClassTag.Global, false),
        new("mix", DataType.Vec3, [DataType.Vec3, DataType.Vec3, DataType.Float, DataType.Void, DataType.Void], ["a", "b", "value", null, null], SubClassTag.Global, false),
        new("mix", DataType.Vec3, [DataType.Vec3, DataType.Vec3, DataType.Bvec3, DataType.Void, DataType.Void], ["a", "b", "value", null, null], SubClassTag.Global, false),
        new("mix", DataType.Vec3, [DataType.Vec3, DataType.Vec3, DataType.Vec3, DataType.Void, DataType.Void], ["a", "b", "value", null, null], SubClassTag.Global, false),
        new("mix", DataType.Vec4, [DataType.Vec4, DataType.Vec4, DataType.Float, DataType.Void, DataType.Void], ["a", "b", "value", null, null], SubClassTag.Global, false),
        new("mix", DataType.Vec4, [DataType.Vec4, DataType.Vec4, DataType.Bvec4, DataType.Void, DataType.Void], ["a", "b", "value", null, null], SubClassTag.Global, false),
        new("mix", DataType.Vec4, [DataType.Vec4, DataType.Vec4, DataType.Vec4, DataType.Void, DataType.Void], ["a", "b", "value", null, null], SubClassTag.Global, false),

        // step

        new("step", DataType.Float, [DataType.Float, DataType.Float, DataType.Void, DataType.Void, DataType.Void], ["edge", "x", null, null, null], SubClassTag.Global, false),
        new("step", DataType.Vec2, [DataType.Vec2, DataType.Vec2, DataType.Void, DataType.Void, DataType.Void], ["edge", "x", null, null, null], SubClassTag.Global, false),
        new("step", DataType.Vec3, [DataType.Vec3, DataType.Vec3, DataType.Void, DataType.Void, DataType.Void], ["edge", "x", null, null, null], SubClassTag.Global, false),
        new("step", DataType.Vec4, [DataType.Vec4, DataType.Vec4, DataType.Void, DataType.Void, DataType.Void], ["edge", "x", null, null, null], SubClassTag.Global, false),
        new("step", DataType.Vec2, [DataType.Float, DataType.Vec2, DataType.Void, DataType.Void, DataType.Void], ["edge", "x", null, null, null], SubClassTag.Global, false),
        new("step", DataType.Vec3, [DataType.Float, DataType.Vec3, DataType.Void, DataType.Void, DataType.Void], ["edge", "x", null, null, null], SubClassTag.Global, false),
        new("step", DataType.Vec4, [DataType.Float, DataType.Vec4, DataType.Void, DataType.Void, DataType.Void], ["edge", "x", null, null, null], SubClassTag.Global, false),

        // smoothstep

        new("smoothstep", DataType.Float, [DataType.Float, DataType.Float, DataType.Float, DataType.Void, DataType.Void], ["edge0", "edge1", "value", null, null], SubClassTag.Global, false),
        new("smoothstep", DataType.Vec2, [DataType.Vec2, DataType.Vec2, DataType.Vec2, DataType.Void, DataType.Void], ["edge0", "edge1", "value", null, null], SubClassTag.Global, false),
        new("smoothstep", DataType.Vec3, [DataType.Vec3, DataType.Vec3, DataType.Vec3, DataType.Void, DataType.Void], ["edge0", "edge1", "value", null, null], SubClassTag.Global, false),
        new("smoothstep", DataType.Vec4, [DataType.Vec4, DataType.Vec4, DataType.Vec4, DataType.Void, DataType.Void], ["edge0", "edge1", "value", null, null], SubClassTag.Global, false),
        new("smoothstep", DataType.Vec2, [DataType.Float, DataType.Float, DataType.Vec2, DataType.Void, DataType.Void], ["edge0", "edge1", "value", null, null], SubClassTag.Global, false),
        new("smoothstep", DataType.Vec3, [DataType.Float, DataType.Float, DataType.Vec3, DataType.Void, DataType.Void], ["edge0", "edge1", "value", null, null], SubClassTag.Global, false),
        new("smoothstep", DataType.Vec4, [DataType.Float, DataType.Float, DataType.Vec4, DataType.Void, DataType.Void], ["edge0", "edge1", "value", null, null], SubClassTag.Global, false),

        // isnan

        new("isnan", DataType.Bool, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("isnan", DataType.Bvec2, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("isnan", DataType.Bvec3, [DataType.Vec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("isnan", DataType.Bvec4, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),

        // isinf

        new("isinf", DataType.Bool, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("isinf", DataType.Bvec2, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("isinf", DataType.Bvec3, [DataType.Vec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("isinf", DataType.Bvec4, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),

        // floatBitsToInt

        new("floatBitsToInt", DataType.Int, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("floatBitsToInt", DataType.Ivec2, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("floatBitsToInt", DataType.Ivec3, [DataType.Vec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("floatBitsToInt", DataType.Ivec4, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),

        // floatBitsToUint

        new("floatBitsToUint", DataType.Uint, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("floatBitsToUint", DataType.Uvec2, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("floatBitsToUint", DataType.Uvec3, [DataType.Vec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("floatBitsToUint", DataType.Uvec4, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),

        // intBitsToFloat

        new("intBitsToFloat", DataType.Float, [DataType.Int, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("intBitsToFloat", DataType.Vec2, [DataType.Ivec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("intBitsToFloat", DataType.Vec3, [DataType.Ivec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("intBitsToFloat", DataType.Vec4, [DataType.Ivec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),

        // uintBitsToFloat

        new("uintBitsToFloat", DataType.Float, [DataType.Uint, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("uintBitsToFloat", DataType.Vec2, [DataType.Uvec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("uintBitsToFloat", DataType.Vec3, [DataType.Uvec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("uintBitsToFloat", DataType.Vec4, [DataType.Uvec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),

        // Built-ins - geometric functions.
        // length

        new("length", DataType.Float, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("length", DataType.Float, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("length", DataType.Float, [DataType.Vec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("length", DataType.Float, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),

        // distance

        new("distance", DataType.Float, [DataType.Float, DataType.Float, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("distance", DataType.Float, [DataType.Vec2, DataType.Vec2, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("distance", DataType.Float, [DataType.Vec3, DataType.Vec3, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("distance", DataType.Float, [DataType.Vec4, DataType.Vec4, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),

        // dot

        new("dot", DataType.Float, [DataType.Float, DataType.Float, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("dot", DataType.Float, [DataType.Vec2, DataType.Vec2, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("dot", DataType.Float, [DataType.Vec3, DataType.Vec3, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("dot", DataType.Float, [DataType.Vec4, DataType.Vec4, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),

        // cross

        new("cross", DataType.Vec3, [DataType.Vec3, DataType.Vec3, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),

        // normalize

        new("normalize", DataType.Float, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["v", null, null, null, null], SubClassTag.Global, false),
        new("normalize", DataType.Vec2, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["v", null, null, null, null], SubClassTag.Global, false),
        new("normalize", DataType.Vec3, [DataType.Vec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["v", null, null, null, null], SubClassTag.Global, false),
        new("normalize", DataType.Vec4, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["v", null, null, null, null], SubClassTag.Global, false),

        // reflect

        new("reflect", DataType.Vec2, [DataType.Vec2, DataType.Vec2, DataType.Void, DataType.Void, DataType.Void], ["I", "N", null, null, null], SubClassTag.Global, false),
        new("reflect", DataType.Vec3, [DataType.Vec3, DataType.Vec3, DataType.Void, DataType.Void, DataType.Void], ["I", "N", null, null, null], SubClassTag.Global, false),
        new("reflect", DataType.Vec4, [DataType.Vec4, DataType.Vec4, DataType.Void, DataType.Void, DataType.Void], ["I", "N", null, null, null], SubClassTag.Global, false),

        // refract

        new("refract", DataType.Vec2, [DataType.Vec2, DataType.Vec2, DataType.Float, DataType.Void, DataType.Void], ["I", "N", "eta", null, null], SubClassTag.Global, false),
        new("refract", DataType.Vec3, [DataType.Vec3, DataType.Vec3, DataType.Float, DataType.Void, DataType.Void], ["I", "N", "eta", null, null], SubClassTag.Global, false),
        new("refract", DataType.Vec4, [DataType.Vec4, DataType.Vec4, DataType.Float, DataType.Void, DataType.Void], ["I", "N", "eta", null, null], SubClassTag.Global, false),

        // faceforward

        new("faceforward", DataType.Vec2, [DataType.Vec2, DataType.Vec2, DataType.Vec2, DataType.Void, DataType.Void], ["N", "I", "Nref", null, null], SubClassTag.Global, false),
        new("faceforward", DataType.Vec3, [DataType.Vec3, DataType.Vec3, DataType.Vec3, DataType.Void, DataType.Void], ["N", "I", "Nref", null, null], SubClassTag.Global, false),
        new("faceforward", DataType.Vec4, [DataType.Vec4, DataType.Vec4, DataType.Vec4, DataType.Void, DataType.Void], ["N", "I", "Nref", null, null], SubClassTag.Global, false),

        // matrixCompMult

        new("matrixCompMult", DataType.Mat2, [DataType.Mat2, DataType.Mat2, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("matrixCompMult", DataType.Mat3, [DataType.Mat3, DataType.Mat3, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("matrixCompMult", DataType.Mat4, [DataType.Mat4, DataType.Mat4, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),

        // outerProduct

        new("outerProduct", DataType.Mat2, [DataType.Vec2, DataType.Vec2, DataType.Void, DataType.Void, DataType.Void], ["c", "r", null, null, null], SubClassTag.Global, false),
        new("outerProduct", DataType.Mat3, [DataType.Vec3, DataType.Vec3, DataType.Void, DataType.Void, DataType.Void], ["c", "r", null, null, null], SubClassTag.Global, false),
        new("outerProduct", DataType.Mat4, [DataType.Vec4, DataType.Vec4, DataType.Void, DataType.Void, DataType.Void], ["c", "r", null, null, null], SubClassTag.Global, false),

        // transpose

        new("transpose", DataType.Mat2, [DataType.Mat2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["m", null, null, null, null], SubClassTag.Global, false),
        new("transpose", DataType.Mat3, [DataType.Mat3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["m", null, null, null, null], SubClassTag.Global, false),
        new("transpose", DataType.Mat4, [DataType.Mat4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["m", null, null, null, null], SubClassTag.Global, false),

        // determinant

        new("determinant", DataType.Float, [DataType.Mat2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["m", null, null, null, null], SubClassTag.Global, false),
        new("determinant", DataType.Float, [DataType.Mat3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["m", null, null, null, null], SubClassTag.Global, false),
        new("determinant", DataType.Float, [DataType.Mat4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["m", null, null, null, null], SubClassTag.Global, false),

        // inverse

        new("inverse", DataType.Mat2, [DataType.Mat2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["m", null, null, null, null], SubClassTag.Global, false),
        new("inverse", DataType.Mat3, [DataType.Mat3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["m", null, null, null, null], SubClassTag.Global, false),
        new("inverse", DataType.Mat4, [DataType.Mat4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["m", null, null, null, null], SubClassTag.Global, false),

        // lessThan

        new("lessThan", DataType.Bvec2, [DataType.Vec2, DataType.Vec2, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("lessThan", DataType.Bvec3, [DataType.Vec3, DataType.Vec3, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("lessThan", DataType.Bvec4, [DataType.Vec4, DataType.Vec4, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),

        new("lessThan", DataType.Bvec2, [DataType.Ivec2, DataType.Ivec2, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("lessThan", DataType.Bvec3, [DataType.Ivec3, DataType.Ivec3, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("lessThan", DataType.Bvec4, [DataType.Ivec4, DataType.Ivec4, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),

        new("lessThan", DataType.Bvec3, [DataType.Uvec3, DataType.Uvec3, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("lessThan", DataType.Bvec4, [DataType.Uvec4, DataType.Uvec4, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("lessThan", DataType.Bvec2, [DataType.Uvec2, DataType.Uvec2, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),

        // greaterThan

        new("greaterThan", DataType.Bvec2, [DataType.Vec2, DataType.Vec2, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("greaterThan", DataType.Bvec3, [DataType.Vec3, DataType.Vec3, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("greaterThan", DataType.Bvec4, [DataType.Vec4, DataType.Vec4, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),

        new("greaterThan", DataType.Bvec2, [DataType.Ivec2, DataType.Ivec2, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("greaterThan", DataType.Bvec3, [DataType.Ivec3, DataType.Ivec3, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("greaterThan", DataType.Bvec4, [DataType.Ivec4, DataType.Ivec4, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),

        new("greaterThan", DataType.Bvec2, [DataType.Uvec2, DataType.Uvec2, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("greaterThan", DataType.Bvec3, [DataType.Uvec3, DataType.Uvec3, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("greaterThan", DataType.Bvec4, [DataType.Uvec4, DataType.Uvec4, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),

        // lessThanEqual

        new("lessThanEqual", DataType.Bvec2, [DataType.Vec2, DataType.Vec2, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("lessThanEqual", DataType.Bvec3, [DataType.Vec3, DataType.Vec3, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("lessThanEqual", DataType.Bvec4, [DataType.Vec4, DataType.Vec4, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),

        new("lessThanEqual", DataType.Bvec2, [DataType.Ivec2, DataType.Ivec2, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("lessThanEqual", DataType.Bvec3, [DataType.Ivec3, DataType.Ivec3, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("lessThanEqual", DataType.Bvec4, [DataType.Ivec4, DataType.Ivec4, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),

        new("lessThanEqual", DataType.Bvec2, [DataType.Uvec2, DataType.Uvec2, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("lessThanEqual", DataType.Bvec3, [DataType.Uvec3, DataType.Uvec3, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("lessThanEqual", DataType.Bvec4, [DataType.Uvec4, DataType.Uvec4, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),

        // greaterThanEqual

        new("greaterThanEqual", DataType.Bvec2, [DataType.Vec2, DataType.Vec2, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("greaterThanEqual", DataType.Bvec3, [DataType.Vec3, DataType.Vec3, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("greaterThanEqual", DataType.Bvec4, [DataType.Vec4, DataType.Vec4, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),

        new("greaterThanEqual", DataType.Bvec2, [DataType.Ivec2, DataType.Ivec2, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("greaterThanEqual", DataType.Bvec3, [DataType.Ivec3, DataType.Ivec3, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("greaterThanEqual", DataType.Bvec4, [DataType.Ivec4, DataType.Ivec4, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),

        new("greaterThanEqual", DataType.Bvec2, [DataType.Uvec2, DataType.Uvec2, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("greaterThanEqual", DataType.Bvec3, [DataType.Uvec3, DataType.Uvec3, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("greaterThanEqual", DataType.Bvec4, [DataType.Uvec4, DataType.Uvec4, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),

        // equal

        new("equal", DataType.Bvec2, [DataType.Vec2, DataType.Vec2, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("equal", DataType.Bvec3, [DataType.Vec3, DataType.Vec3, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("equal", DataType.Bvec4, [DataType.Vec4, DataType.Vec4, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),

        new("equal", DataType.Bvec2, [DataType.Ivec2, DataType.Ivec2, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("equal", DataType.Bvec3, [DataType.Ivec3, DataType.Ivec3, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("equal", DataType.Bvec4, [DataType.Ivec4, DataType.Ivec4, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),

        new("equal", DataType.Bvec2, [DataType.Uvec2, DataType.Uvec2, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("equal", DataType.Bvec3, [DataType.Uvec3, DataType.Uvec3, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("equal", DataType.Bvec4, [DataType.Uvec4, DataType.Uvec4, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),

        new("equal", DataType.Bvec2, [DataType.Bvec2, DataType.Bvec2, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("equal", DataType.Bvec3, [DataType.Bvec3, DataType.Bvec3, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("equal", DataType.Bvec4, [DataType.Bvec4, DataType.Bvec4, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),

        // notEqual

        new("notEqual", DataType.Bvec2, [DataType.Vec2, DataType.Vec2, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("notEqual", DataType.Bvec3, [DataType.Vec3, DataType.Vec3, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("notEqual", DataType.Bvec4, [DataType.Vec4, DataType.Vec4, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),

        new("notEqual", DataType.Bvec2, [DataType.Ivec2, DataType.Ivec2, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("notEqual", DataType.Bvec3, [DataType.Ivec3, DataType.Ivec3, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("notEqual", DataType.Bvec4, [DataType.Ivec4, DataType.Ivec4, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),

        new("notEqual", DataType.Bvec2, [DataType.Uvec2, DataType.Uvec2, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("notEqual", DataType.Bvec3, [DataType.Uvec3, DataType.Uvec3, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("notEqual", DataType.Bvec4, [DataType.Uvec4, DataType.Uvec4, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),

        new("notEqual", DataType.Bvec2, [DataType.Bvec2, DataType.Bvec2, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("notEqual", DataType.Bvec3, [DataType.Bvec3, DataType.Bvec3, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),
        new("notEqual", DataType.Bvec4, [DataType.Bvec4, DataType.Bvec4, DataType.Void, DataType.Void, DataType.Void], ["a", "b", null, null, null], SubClassTag.Global, false),

        // any

        new("any", DataType.Bool, [DataType.Bvec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("any", DataType.Bool, [DataType.Bvec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("any", DataType.Bool, [DataType.Bvec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),

        // all

        new("all", DataType.Bool, [DataType.Bvec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("all", DataType.Bool, [DataType.Bvec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("all", DataType.Bool, [DataType.Bvec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),

        // not

        new("not", DataType.Bvec2, [DataType.Bvec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("not", DataType.Bvec3, [DataType.Bvec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),
        new("not", DataType.Bvec4, [DataType.Bvec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["x", null, null, null, null], SubClassTag.Global, false),

        // Built-ins: texture functions.
        // textureSize

        new("textureSize", DataType.Ivec2, [DataType.Sampler2D, DataType.Int, DataType.Void, DataType.Void, DataType.Void], ["sampler", "lod", null, null, null], SubClassTag.Global, false),
        new("textureSize", DataType.Ivec2, [DataType.ISampler2D, DataType.Int, DataType.Void, DataType.Void, DataType.Void], ["sampler", "lod", null, null, null], SubClassTag.Global, false),
        new("textureSize", DataType.Ivec2, [DataType.USampler2D, DataType.Int, DataType.Void, DataType.Void, DataType.Void], ["sampler", "lod", null, null, null], SubClassTag.Global, false),
        new("textureSize", DataType.Ivec3, [DataType.Sampler2DArray, DataType.Int, DataType.Void, DataType.Void, DataType.Void], ["sampler", "lod", null, null, null], SubClassTag.Global, false),
        new("textureSize", DataType.Ivec3, [DataType.ISampler2DArray, DataType.Int, DataType.Void, DataType.Void, DataType.Void], ["sampler", "lod", null, null, null], SubClassTag.Global, false),
        new("textureSize", DataType.Ivec3, [DataType.USampler2DArray, DataType.Int, DataType.Void, DataType.Void, DataType.Void], ["sampler", "lod", null, null, null], SubClassTag.Global, false),
        new("textureSize", DataType.Ivec3, [DataType.Sampler3D, DataType.Int, DataType.Void, DataType.Void, DataType.Void], ["sampler", "lod", null, null, null], SubClassTag.Global, false),
        new("textureSize", DataType.Ivec3, [DataType.ISampler3D, DataType.Int, DataType.Void, DataType.Void, DataType.Void], ["sampler", "lod", null, null, null], SubClassTag.Global, false),
        new("textureSize", DataType.Ivec3, [DataType.USampler3D, DataType.Int, DataType.Void, DataType.Void, DataType.Void], ["sampler", "lod", null, null, null], SubClassTag.Global, false),
        new("textureSize", DataType.Ivec2, [DataType.SamplerCube, DataType.Int, DataType.Void, DataType.Void, DataType.Void], ["sampler", "lod", null, null, null], SubClassTag.Global, false),
        new("textureSize", DataType.Ivec2, [DataType.SamplerCubeArray, DataType.Int, DataType.Void, DataType.Void, DataType.Void], ["sampler", "lod", null, null, null], SubClassTag.Global, false),

        // texture

        new("texture", DataType.Vec4, [DataType.Sampler2D, DataType.Vec2, DataType.Void, DataType.Void, DataType.Void], ["sampler", "coords", null, null, null], SubClassTag.Global, false),
        new("texture", DataType.Vec4, [DataType.Sampler2D, DataType.Vec2, DataType.Float, DataType.Void, DataType.Void], ["sampler", "coords", "bias", null, null], SubClassTag.Global, false),
        new("texture", DataType.Uvec4, [DataType.USampler2D, DataType.Vec2, DataType.Void, DataType.Void, DataType.Void], ["sampler", "coords", null, null, null], SubClassTag.Global, false),
        new("texture", DataType.Uvec4, [DataType.USampler2D, DataType.Vec2, DataType.Float, DataType.Void, DataType.Void], ["sampler", "coords", "bias", null, null], SubClassTag.Global, false),
        new("texture", DataType.Ivec4, [DataType.ISampler2D, DataType.Vec2, DataType.Void, DataType.Void, DataType.Void], ["sampler", "coords", null, null, null], SubClassTag.Global, false),
        new("texture", DataType.Ivec4, [DataType.ISampler2D, DataType.Vec2, DataType.Float, DataType.Void, DataType.Void], ["sampler", "coords", "bias", null, null], SubClassTag.Global, false),
        new("texture", DataType.Vec4, [DataType.Sampler2DArray, DataType.Vec3, DataType.Void, DataType.Void, DataType.Void], ["sampler", "coords", null, null, null], SubClassTag.Global, false),
        new("texture", DataType.Vec4, [DataType.Sampler2DArray, DataType.Vec3, DataType.Float, DataType.Void, DataType.Void], ["sampler", "coords", "bias", null, null], SubClassTag.Global, false),
        new("texture", DataType.Uvec4, [DataType.USampler2DArray, DataType.Vec3, DataType.Void, DataType.Void, DataType.Void], ["sampler", "coords", null, null, null], SubClassTag.Global, false),
        new("texture", DataType.Uvec4, [DataType.USampler2DArray, DataType.Vec3, DataType.Float, DataType.Void, DataType.Void], ["sampler", "coords", "bias", null, null], SubClassTag.Global, false),
        new("texture", DataType.Ivec4, [DataType.ISampler2DArray, DataType.Vec3, DataType.Void, DataType.Void, DataType.Void], ["sampler", "coords", null, null, null], SubClassTag.Global, false),
        new("texture", DataType.Ivec4, [DataType.ISampler2DArray, DataType.Vec3, DataType.Float, DataType.Void, DataType.Void], ["sampler", "coords", "bias", null, null], SubClassTag.Global, false),
        new("texture", DataType.Vec4, [DataType.Sampler3D, DataType.Vec3, DataType.Void, DataType.Void, DataType.Void], ["sampler", "coords", null, null, null], SubClassTag.Global, false),
        new("texture", DataType.Vec4, [DataType.Sampler3D, DataType.Vec3, DataType.Float, DataType.Void, DataType.Void], ["sampler", "coords", "bias", null, null], SubClassTag.Global, false),
        new("texture", DataType.Uvec4, [DataType.USampler3D, DataType.Vec3, DataType.Void, DataType.Void, DataType.Void], ["sampler", "coords", null, null, null], SubClassTag.Global, false),
        new("texture", DataType.Uvec4, [DataType.USampler3D, DataType.Vec3, DataType.Float, DataType.Void, DataType.Void], ["sampler", "coords", "bias", null, null], SubClassTag.Global, false),
        new("texture", DataType.Ivec4, [DataType.ISampler3D, DataType.Vec3, DataType.Void, DataType.Void, DataType.Void], ["sampler", "coords", null, null, null], SubClassTag.Global, false),
        new("texture", DataType.Ivec4, [DataType.ISampler3D, DataType.Vec3, DataType.Float, DataType.Void, DataType.Void], ["sampler", "coords", "bias", null, null], SubClassTag.Global, false),
        new("texture", DataType.Vec4, [DataType.SamplerCube, DataType.Vec3, DataType.Void, DataType.Void, DataType.Void], ["sampler", "coords", null, null, null], SubClassTag.Global, false),
        new("texture", DataType.Vec4, [DataType.SamplerCube, DataType.Vec3, DataType.Float, DataType.Void, DataType.Void], ["sampler", "coords", "bias", null, null], SubClassTag.Global, false),
        new("texture", DataType.Vec4, [DataType.SamplerCubeArray, DataType.Vec4, DataType.Void, DataType.Void, DataType.Void], ["sampler", "coords", null, null, null], SubClassTag.Global, false),
        new("texture", DataType.Vec4, [DataType.SamplerCubeArray, DataType.Vec4, DataType.Float, DataType.Void, DataType.Void], ["sampler", "coords", "bias", null, null], SubClassTag.Global, false),
        new("texture", DataType.Vec4, [DataType.SamplerExt, DataType.Vec2, DataType.Void, DataType.Void, DataType.Void], ["sampler", "coords", null, null, null], SubClassTag.Global, false),
        new("texture", DataType.Vec4, [DataType.SamplerExt, DataType.Vec2, DataType.Float, DataType.Void, DataType.Void], ["sampler", "coords", "bias", null, null], SubClassTag.Global, false),

        // textureProj

        new("textureProj", DataType.Vec4, [DataType.Sampler2D, DataType.Vec3, DataType.Void, DataType.Void, DataType.Void], ["sampler", "coords", null, null, null], SubClassTag.Global, false),
        new("textureProj", DataType.Vec4, [DataType.Sampler2D, DataType.Vec4, DataType.Void, DataType.Void, DataType.Void], ["sampler", "coords", null, null, null], SubClassTag.Global, false),
        new("textureProj", DataType.Vec4, [DataType.Sampler2D, DataType.Vec3, DataType.Float, DataType.Void, DataType.Void], ["sampler", "coords", "bias", null, null], SubClassTag.Global, false),
        new("textureProj", DataType.Vec4, [DataType.Sampler2D, DataType.Vec4, DataType.Float, DataType.Void, DataType.Void], ["sampler", "coords", "bias", null, null], SubClassTag.Global, false),
        new("textureProj", DataType.Ivec4, [DataType.ISampler2D, DataType.Vec3, DataType.Void, DataType.Void, DataType.Void], ["sampler", "coords", null, null, null], SubClassTag.Global, false),
        new("textureProj", DataType.Ivec4, [DataType.ISampler2D, DataType.Vec4, DataType.Void, DataType.Void, DataType.Void], ["sampler", "coords", null, null, null], SubClassTag.Global, false),
        new("textureProj", DataType.Ivec4, [DataType.ISampler2D, DataType.Vec3, DataType.Float, DataType.Void, DataType.Void], ["sampler", "coords", "bias", null, null], SubClassTag.Global, false),
        new("textureProj", DataType.Ivec4, [DataType.ISampler2D, DataType.Vec4, DataType.Float, DataType.Void, DataType.Void], ["sampler", "coords", "bias", null, null], SubClassTag.Global, false),
        new("textureProj", DataType.Uvec4, [DataType.USampler2D, DataType.Vec3, DataType.Void, DataType.Void, DataType.Void], ["sampler", "coords", null, null, null], SubClassTag.Global, false),
        new("textureProj", DataType.Uvec4, [DataType.USampler2D, DataType.Vec4, DataType.Void, DataType.Void, DataType.Void], ["sampler", "coords", null, null, null], SubClassTag.Global, false),
        new("textureProj", DataType.Uvec4, [DataType.USampler2D, DataType.Vec3, DataType.Float, DataType.Void, DataType.Void], ["sampler", "coords", "bias", null, null], SubClassTag.Global, false),
        new("textureProj", DataType.Uvec4, [DataType.USampler2D, DataType.Vec4, DataType.Float, DataType.Void, DataType.Void], ["sampler", "coords", "bias", null, null], SubClassTag.Global, false),
        new("textureProj", DataType.Vec4, [DataType.Sampler3D, DataType.Vec4, DataType.Void, DataType.Void, DataType.Void], ["sampler", "coords", null, null, null], SubClassTag.Global, false),
        new("textureProj", DataType.Vec4, [DataType.Sampler3D, DataType.Vec4, DataType.Float, DataType.Void, DataType.Void], ["sampler", "coords", "bias", null, null], SubClassTag.Global, false),
        new("textureProj", DataType.Ivec4, [DataType.ISampler3D, DataType.Vec4, DataType.Void, DataType.Void, DataType.Void], ["sampler", "coords", null, null, null], SubClassTag.Global, false),
        new("textureProj", DataType.Ivec4, [DataType.ISampler3D, DataType.Vec4, DataType.Float, DataType.Void, DataType.Void], ["sampler", "coords", "bias", null, null], SubClassTag.Global, false),
        new("textureProj", DataType.Uvec4, [DataType.USampler3D, DataType.Vec4, DataType.Void, DataType.Void, DataType.Void], ["sampler", "coords", null, null, null], SubClassTag.Global, false),
        new("textureProj", DataType.Uvec4, [DataType.USampler3D, DataType.Vec4, DataType.Float, DataType.Void, DataType.Void], ["sampler", "coords", "bias", null, null], SubClassTag.Global, false),

        // textureLod

        new("textureLod", DataType.Vec4, [DataType.Sampler2D, DataType.Vec2, DataType.Float, DataType.Void, DataType.Void], ["sampler", "coords", "lod", null, null], SubClassTag.Global, false),
        new("textureLod", DataType.Ivec4, [DataType.ISampler2D, DataType.Vec2, DataType.Float, DataType.Void, DataType.Void], ["sampler", "coords", "lod", null, null], SubClassTag.Global, false),
        new("textureLod", DataType.Uvec4, [DataType.USampler2D, DataType.Vec2, DataType.Float, DataType.Void, DataType.Void], ["sampler", "coords", "lod", null, null], SubClassTag.Global, false),
        new("textureLod", DataType.Vec4, [DataType.Sampler2DArray, DataType.Vec3, DataType.Float, DataType.Void, DataType.Void], ["sampler", "coords", "lod", null, null], SubClassTag.Global, false),
        new("textureLod", DataType.Ivec4, [DataType.ISampler2DArray, DataType.Vec3, DataType.Float, DataType.Void, DataType.Void], ["sampler", "coords", "lod", null, null], SubClassTag.Global, false),
        new("textureLod", DataType.Uvec4, [DataType.USampler2DArray, DataType.Vec3, DataType.Float, DataType.Void, DataType.Void], ["sampler", "coords", "lod", null, null], SubClassTag.Global, false),
        new("textureLod", DataType.Vec4, [DataType.Sampler3D, DataType.Vec3, DataType.Float, DataType.Void, DataType.Void], ["sampler", "coords", "lod", null, null], SubClassTag.Global, false),
        new("textureLod", DataType.Ivec4, [DataType.ISampler3D, DataType.Vec3, DataType.Float, DataType.Void, DataType.Void], ["sampler", "coords", "lod", null, null], SubClassTag.Global, false),
        new("textureLod", DataType.Uvec4, [DataType.USampler3D, DataType.Vec3, DataType.Float, DataType.Void, DataType.Void], ["sampler", "coords", "lod", null, null], SubClassTag.Global, false),
        new("textureLod", DataType.Vec4, [DataType.SamplerCube, DataType.Vec3, DataType.Float, DataType.Void, DataType.Void], ["sampler", "coords", "lod", null, null], SubClassTag.Global, false),
        new("textureLod", DataType.Vec4, [DataType.SamplerCubeArray, DataType.Vec4, DataType.Float, DataType.Void, DataType.Void], ["sampler", "coords", "lod", null, null], SubClassTag.Global, false),

        // texelFetch

        new("texelFetch", DataType.Vec4, [DataType.Sampler2D, DataType.Ivec2, DataType.Int, DataType.Void, DataType.Void], ["sampler", "coords", "lod", null, null], SubClassTag.Global, false),
        new("texelFetch", DataType.Ivec4, [DataType.ISampler2D, DataType.Ivec2, DataType.Int, DataType.Void, DataType.Void], ["sampler", "coords", "lod", null, null], SubClassTag.Global, false),
        new("texelFetch", DataType.Uvec4, [DataType.USampler2D, DataType.Ivec2, DataType.Int, DataType.Void, DataType.Void], ["sampler", "coords", "lod", null, null], SubClassTag.Global, false),
        new("texelFetch", DataType.Vec4, [DataType.Sampler2DArray, DataType.Ivec3, DataType.Int, DataType.Void, DataType.Void], ["sampler", "coords", "lod", null, null], SubClassTag.Global, false),
        new("texelFetch", DataType.Ivec4, [DataType.ISampler2DArray, DataType.Ivec3, DataType.Int, DataType.Void, DataType.Void], ["sampler", "coords", "lod", null, null], SubClassTag.Global, false),
        new("texelFetch", DataType.Uvec4, [DataType.USampler2DArray, DataType.Ivec3, DataType.Int, DataType.Void, DataType.Void], ["sampler", "coords", "lod", null, null], SubClassTag.Global, false),
        new("texelFetch", DataType.Vec4, [DataType.Sampler3D, DataType.Ivec3, DataType.Int, DataType.Void, DataType.Void], ["sampler", "coords", "lod", null, null], SubClassTag.Global, false),
        new("texelFetch", DataType.Ivec4, [DataType.ISampler3D, DataType.Ivec3, DataType.Int, DataType.Void, DataType.Void], ["sampler", "coords", "lod", null, null], SubClassTag.Global, false),
        new("texelFetch", DataType.Uvec4, [DataType.USampler3D, DataType.Ivec3, DataType.Int, DataType.Void, DataType.Void], ["sampler", "coords", "lod", null, null], SubClassTag.Global, false),

        // textureProjLod

        new("textureProjLod", DataType.Vec4, [DataType.Sampler2D, DataType.Vec3, DataType.Float, DataType.Void, DataType.Void], ["sampler", "coords", "lod", null, null], SubClassTag.Global, false),
        new("textureProjLod", DataType.Vec4, [DataType.Sampler2D, DataType.Vec4, DataType.Float, DataType.Void, DataType.Void], ["sampler", "coords", "lod", null, null], SubClassTag.Global, false),
        new("textureProjLod", DataType.Ivec4, [DataType.ISampler2D, DataType.Vec3, DataType.Float, DataType.Void, DataType.Void], ["sampler", "coords", "lod", null, null], SubClassTag.Global, false),
        new("textureProjLod", DataType.Ivec4, [DataType.ISampler2D, DataType.Vec4, DataType.Float, DataType.Void, DataType.Void], ["sampler", "coords", "lod", null, null], SubClassTag.Global, false),
        new("textureProjLod", DataType.Uvec4, [DataType.USampler2D, DataType.Vec3, DataType.Float, DataType.Void, DataType.Void], ["sampler", "coords", "lod", null, null], SubClassTag.Global, false),
        new("textureProjLod", DataType.Uvec4, [DataType.USampler2D, DataType.Vec4, DataType.Float, DataType.Void, DataType.Void], ["sampler", "coords", "lod", null, null], SubClassTag.Global, false),
        new("textureProjLod", DataType.Vec4, [DataType.Sampler3D, DataType.Vec4, DataType.Float, DataType.Void, DataType.Void], ["sampler", "coords", "lod", null, null], SubClassTag.Global, false),
        new("textureProjLod", DataType.Ivec4, [DataType.ISampler3D, DataType.Vec4, DataType.Float, DataType.Void, DataType.Void], ["sampler", "coords", "lod", null, null], SubClassTag.Global, false),
        new("textureProjLod", DataType.Uvec4, [DataType.USampler3D, DataType.Vec4, DataType.Float, DataType.Void, DataType.Void], ["sampler", "coords", "lod", null, null], SubClassTag.Global, false),

        // textureGrad

        new("textureGrad", DataType.Vec4, [DataType.Sampler2D, DataType.Vec2, DataType.Vec2, DataType.Vec2, DataType.Void], ["sampler", "coords", "dPdx", "dPdy", null], SubClassTag.Global, false),
        new("textureGrad", DataType.Ivec4, [DataType.ISampler2D, DataType.Vec2, DataType.Vec2, DataType.Vec2, DataType.Void], ["sampler", "coords", "dPdx", "dPdy", null], SubClassTag.Global, false),
        new("textureGrad", DataType.Uvec4, [DataType.USampler2D, DataType.Vec2, DataType.Vec2, DataType.Vec2, DataType.Void], ["sampler", "coords", "dPdx", "dPdy", null], SubClassTag.Global, false),
        new("textureGrad", DataType.Vec4, [DataType.Sampler2DArray, DataType.Vec3, DataType.Vec2, DataType.Vec2, DataType.Void], ["sampler", "coords", "dPdx", "dPdy", null], SubClassTag.Global, false),
        new("textureGrad", DataType.Ivec4, [DataType.ISampler2DArray, DataType.Vec3, DataType.Vec2, DataType.Vec2, DataType.Void], ["sampler", "coords", "dPdx", "dPdy", null], SubClassTag.Global, false),
        new("textureGrad", DataType.Uvec4, [DataType.USampler2DArray, DataType.Vec3, DataType.Vec2, DataType.Vec2, DataType.Void], ["sampler", "coords", "dPdx", "dPdy", null], SubClassTag.Global, false),
        new("textureGrad", DataType.Vec4, [DataType.Sampler3D, DataType.Vec3, DataType.Vec3, DataType.Vec3, DataType.Void], ["sampler", "coords", "dPdx", "dPdy", null], SubClassTag.Global, false),
        new("textureGrad", DataType.Ivec4, [DataType.ISampler3D, DataType.Vec3, DataType.Vec3, DataType.Vec3, DataType.Void], ["sampler", "coords", "dPdx", "dPdy", null], SubClassTag.Global, false),
        new("textureGrad", DataType.Uvec4, [DataType.USampler3D, DataType.Vec3, DataType.Vec3, DataType.Vec3, DataType.Void], ["sampler", "coords", "dPdx", "dPdy", null], SubClassTag.Global, false),
        new("textureGrad", DataType.Vec4, [DataType.SamplerCube, DataType.Vec3, DataType.Vec3, DataType.Vec3, DataType.Void], ["sampler", "coords", "dPdx", "dPdy", null], SubClassTag.Global, false),
        new("textureGrad", DataType.Vec4, [DataType.SamplerCubeArray, DataType.Vec4, DataType.Vec3, DataType.Vec3, DataType.Void], ["sampler", "coords", "dPdx", "dPdy", null], SubClassTag.Global, false),

        // textureProjGrad

        new("textureProjGrad", DataType.Vec4, [DataType.Sampler2D, DataType.Vec3, DataType.Vec2, DataType.Vec2, DataType.Void], ["sampler", "coords", "dPdx", "dPdy", null], SubClassTag.Global, false),
        new("textureProjGrad", DataType.Vec4, [DataType.Sampler2D, DataType.Vec4, DataType.Vec2, DataType.Vec2, DataType.Void], ["sampler", "coords", "dPdx", "dPdy", null], SubClassTag.Global, false),
        new("textureProjGrad", DataType.Ivec4, [DataType.ISampler2D, DataType.Vec3, DataType.Vec2, DataType.Vec2, DataType.Void], ["sampler", "coords", "dPdx", "dPdy", null], SubClassTag.Global, false),
        new("textureProjGrad", DataType.Ivec4, [DataType.ISampler2D, DataType.Vec4, DataType.Vec2, DataType.Vec2, DataType.Void], ["sampler", "coords", "dPdx", "dPdy", null], SubClassTag.Global, false),
        new("textureProjGrad", DataType.Uvec4, [DataType.USampler2D, DataType.Vec3, DataType.Vec2, DataType.Vec2, DataType.Void], ["sampler", "coords", "dPdx", "dPdy", null], SubClassTag.Global, false),
        new("textureProjGrad", DataType.Uvec4, [DataType.USampler2D, DataType.Vec4, DataType.Vec2, DataType.Vec2, DataType.Void], ["sampler", "coords", "dPdx", "dPdy", null], SubClassTag.Global, false),
        new("textureProjGrad", DataType.Vec4, [DataType.Sampler3D, DataType.Vec4, DataType.Vec3, DataType.Vec3, DataType.Void], ["sampler", "coords", "dPdx", "dPdy", null], SubClassTag.Global, false),
        new("textureProjGrad", DataType.Ivec4, [DataType.ISampler3D, DataType.Vec4, DataType.Vec3, DataType.Vec3, DataType.Void], ["sampler", "coords", "dPdx", "dPdy", null], SubClassTag.Global, false),
        new("textureProjGrad", DataType.Uvec4, [DataType.USampler3D, DataType.Vec4, DataType.Vec3, DataType.Vec3, DataType.Void], ["sampler", "coords", "dPdx", "dPdy", null], SubClassTag.Global, false),

        // textureGather

        new("textureGather", DataType.Vec4, [DataType.Sampler2D, DataType.Vec2, DataType.Void, DataType.Void, DataType.Void], ["sampler", "coords", null, null, null], SubClassTag.Global, true),
        new("textureGather", DataType.Ivec4, [DataType.ISampler2D, DataType.Vec2, DataType.Void, DataType.Void, DataType.Void], ["sampler", "coords", null, null, null], SubClassTag.Global, true),
        new("textureGather", DataType.Uvec4, [DataType.USampler2D, DataType.Vec2, DataType.Void, DataType.Void, DataType.Void], ["sampler", "coords", null, null, null], SubClassTag.Global, true),
        new("textureGather", DataType.Vec4, [DataType.Sampler2D, DataType.Vec2, DataType.Int, DataType.Void, DataType.Void], ["sampler", "coords", "comp", null, null], SubClassTag.Global, true),
        new("textureGather", DataType.Ivec4, [DataType.ISampler2D, DataType.Vec2, DataType.Int, DataType.Void, DataType.Void], ["sampler", "coords", "comp", null, null], SubClassTag.Global, true),
        new("textureGather", DataType.Uvec4, [DataType.USampler2D, DataType.Vec2, DataType.Int, DataType.Void, DataType.Void], ["sampler", "coords", "comp", null, null], SubClassTag.Global, true),
        new("textureGather", DataType.Vec4, [DataType.Sampler2DArray, DataType.Vec3, DataType.Void, DataType.Void, DataType.Void], ["sampler", "coords", null, null, null], SubClassTag.Global, true),
        new("textureGather", DataType.Ivec4, [DataType.ISampler2DArray, DataType.Vec3, DataType.Void, DataType.Void, DataType.Void], ["sampler", "coords", null, null, null], SubClassTag.Global, true),
        new("textureGather", DataType.Uvec4, [DataType.USampler2DArray, DataType.Vec3, DataType.Void, DataType.Void, DataType.Void], ["sampler", "coords", null, null, null], SubClassTag.Global, true),
        new("textureGather", DataType.Vec4, [DataType.Sampler2DArray, DataType.Vec3, DataType.Int, DataType.Void, DataType.Void], ["sampler", "coords", "comp", null, null], SubClassTag.Global, true),
        new("textureGather", DataType.Ivec4, [DataType.ISampler2DArray, DataType.Vec3, DataType.Int, DataType.Void, DataType.Void], ["sampler", "coords", "comp", null, null], SubClassTag.Global, true),
        new("textureGather", DataType.Uvec4, [DataType.USampler2DArray, DataType.Vec3, DataType.Int, DataType.Void, DataType.Void], ["sampler", "coords", "comp", null, null], SubClassTag.Global, true),
        new("textureGather", DataType.Vec4, [DataType.SamplerCube, DataType.Vec3, DataType.Void, DataType.Void, DataType.Void], ["sampler", "coords", null, null, null], SubClassTag.Global, true),
        new("textureGather", DataType.Vec4, [DataType.SamplerCube, DataType.Vec3, DataType.Int, DataType.Void, DataType.Void], ["sampler", "coords", "comp", null, null], SubClassTag.Global, true),

        // textureQueryLod

        new("textureQueryLod", DataType.Vec2, [DataType.Sampler2D, DataType.Vec2, DataType.Void, DataType.Void, DataType.Void], ["sampler", "coords", null, null, null], SubClassTag.Global, true),
        new("textureQueryLod", DataType.Vec2, [DataType.ISampler2D, DataType.Vec2, DataType.Void, DataType.Void, DataType.Void], ["sampler", "coords", null, null, null], SubClassTag.Global, true),
        new("textureQueryLod", DataType.Vec2, [DataType.USampler2D, DataType.Vec2, DataType.Void, DataType.Void, DataType.Void], ["sampler", "coords", null, null, null], SubClassTag.Global, true),
        new("textureQueryLod", DataType.Vec2, [DataType.Sampler2DArray, DataType.Vec2, DataType.Void, DataType.Void, DataType.Void], ["sampler", "coords", null, null, null], SubClassTag.Global, true),
        new("textureQueryLod", DataType.Vec2, [DataType.ISampler2DArray, DataType.Vec2, DataType.Void, DataType.Void, DataType.Void], ["sampler", "coords", null, null, null], SubClassTag.Global, true),
        new("textureQueryLod", DataType.Vec2, [DataType.USampler2DArray, DataType.Vec2, DataType.Void, DataType.Void, DataType.Void], ["sampler", "coords", null, null, null], SubClassTag.Global, true),
        new("textureQueryLod", DataType.Vec2, [DataType.Sampler3D, DataType.Vec3, DataType.Void, DataType.Void, DataType.Void], ["sampler", "coords", null, null, null], SubClassTag.Global, true),
        new("textureQueryLod", DataType.Vec2, [DataType.ISampler3D, DataType.Vec3, DataType.Void, DataType.Void, DataType.Void], ["sampler", "coords", null, null, null], SubClassTag.Global, true),
        new("textureQueryLod", DataType.Vec2, [DataType.USampler3D, DataType.Vec3, DataType.Void, DataType.Void, DataType.Void], ["sampler", "coords", null, null, null], SubClassTag.Global, true),
        new("textureQueryLod", DataType.Vec2, [DataType.SamplerCube, DataType.Vec3, DataType.Void, DataType.Void, DataType.Void], ["sampler", "coords", null, null, null], SubClassTag.Global, true),

        // textureQueryLevels

        new("textureQueryLevels", DataType.Int, [DataType.Sampler2D, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["sampler", null, null, null, null], SubClassTag.Global, true),
        new("textureQueryLevels", DataType.Int, [DataType.ISampler2D, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["sampler", null, null, null, null], SubClassTag.Global, true),
        new("textureQueryLevels", DataType.Int, [DataType.USampler2D, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["sampler", null, null, null, null], SubClassTag.Global, true),
        new("textureQueryLevels", DataType.Int, [DataType.Sampler2DArray, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["sampler", null, null, null, null], SubClassTag.Global, true),
        new("textureQueryLevels", DataType.Int, [DataType.ISampler2DArray, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["sampler", null, null, null, null], SubClassTag.Global, true),
        new("textureQueryLevels", DataType.Int, [DataType.USampler2DArray, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["sampler", null, null, null, null], SubClassTag.Global, true),
        new("textureQueryLevels", DataType.Int, [DataType.Sampler3D, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["sampler", null, null, null, null], SubClassTag.Global, true),
        new("textureQueryLevels", DataType.Int, [DataType.ISampler3D, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["sampler", null, null, null, null], SubClassTag.Global, true),
        new("textureQueryLevels", DataType.Int, [DataType.USampler3D, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["sampler", null, null, null, null], SubClassTag.Global, true),
        new("textureQueryLevels", DataType.Int, [DataType.SamplerCube, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["sampler", null, null, null, null], SubClassTag.Global, true),

        // dFdx

        new("dFdx", DataType.Float, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["p", null, null, null, null], SubClassTag.Global, false),
        new("dFdx", DataType.Vec2, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["p", null, null, null, null], SubClassTag.Global, false),
        new("dFdx", DataType.Vec3, [DataType.Vec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["p", null, null, null, null], SubClassTag.Global, false),
        new("dFdx", DataType.Vec4, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["p", null, null, null, null], SubClassTag.Global, false),

        // dFdxCoarse

        new("dFdxCoarse", DataType.Float, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["p", null, null, null, null], SubClassTag.Global, true),
        new("dFdxCoarse", DataType.Vec2, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["p", null, null, null, null], SubClassTag.Global, true),
        new("dFdxCoarse", DataType.Vec3, [DataType.Vec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["p", null, null, null, null], SubClassTag.Global, true),
        new("dFdxCoarse", DataType.Vec4, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["p", null, null, null, null], SubClassTag.Global, true),

        // dFdxFine

        new("dFdxFine", DataType.Float, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["p", null, null, null, null], SubClassTag.Global, true),
        new("dFdxFine", DataType.Vec2, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["p", null, null, null, null], SubClassTag.Global, true),
        new("dFdxFine", DataType.Vec3, [DataType.Vec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["p", null, null, null, null], SubClassTag.Global, true),
        new("dFdxFine", DataType.Vec4, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["p", null, null, null, null], SubClassTag.Global, true),

        // dFdy

        new("dFdy", DataType.Float, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["p", null, null, null, null], SubClassTag.Global, false),
        new("dFdy", DataType.Vec2, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["p", null, null, null, null], SubClassTag.Global, false),
        new("dFdy", DataType.Vec3, [DataType.Vec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["p", null, null, null, null], SubClassTag.Global, false),
        new("dFdy", DataType.Vec4, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["p", null, null, null, null], SubClassTag.Global, false),

        // dFdyCoarse

        new("dFdyCoarse", DataType.Float, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["p", null, null, null, null], SubClassTag.Global, true),
        new("dFdyCoarse", DataType.Vec2, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["p", null, null, null, null], SubClassTag.Global, true),
        new("dFdyCoarse", DataType.Vec3, [DataType.Vec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["p", null, null, null, null], SubClassTag.Global, true),
        new("dFdyCoarse", DataType.Vec4, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["p", null, null, null, null], SubClassTag.Global, true),

        // dFdyFine

        new("dFdyFine", DataType.Float, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["p", null, null, null, null], SubClassTag.Global, true),
        new("dFdyFine", DataType.Vec2, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["p", null, null, null, null], SubClassTag.Global, true),
        new("dFdyFine", DataType.Vec3, [DataType.Vec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["p", null, null, null, null], SubClassTag.Global, true),
        new("dFdyFine", DataType.Vec4, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["p", null, null, null, null], SubClassTag.Global, true),

        // fwidth

        new("fwidth", DataType.Float, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["p", null, null, null, null], SubClassTag.Global, false),
        new("fwidth", DataType.Vec2, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["p", null, null, null, null], SubClassTag.Global, false),
        new("fwidth", DataType.Vec3, [DataType.Vec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["p", null, null, null, null], SubClassTag.Global, false),
        new("fwidth", DataType.Vec4, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["p", null, null, null, null], SubClassTag.Global, false),

        // fwidthCoarse

        new("fwidthCoarse", DataType.Float, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["p", null, null, null, null], SubClassTag.Global, true),
        new("fwidthCoarse", DataType.Vec2, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["p", null, null, null, null], SubClassTag.Global, true),
        new("fwidthCoarse", DataType.Vec3, [DataType.Vec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["p", null, null, null, null], SubClassTag.Global, true),
        new("fwidthCoarse", DataType.Vec4, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["p", null, null, null, null], SubClassTag.Global, true),

        // fwidthFine

        new("fwidthFine", DataType.Float, [DataType.Float, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["p", null, null, null, null], SubClassTag.Global, true),
        new("fwidthFine", DataType.Vec2, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["p", null, null, null, null], SubClassTag.Global, true),
        new("fwidthFine", DataType.Vec3, [DataType.Vec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["p", null, null, null, null], SubClassTag.Global, true),
        new("fwidthFine", DataType.Vec4, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["p", null, null, null, null], SubClassTag.Global, true),

        // Sub-functions.
        // array

        new("length", DataType.Int, [DataType.Void, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["", null, null, null, null], SubClassTag.Array, false),

        // Modern functions.
        // fma

        new("fma", DataType.Float, [DataType.Float, DataType.Float, DataType.Float, DataType.Void, DataType.Void], ["a", "b", "c", null, null], SubClassTag.Global, true),
        new("fma", DataType.Vec2, [DataType.Vec2, DataType.Vec2, DataType.Vec2, DataType.Void, DataType.Void], ["a", "b", "c", null, null], SubClassTag.Global, true),
        new("fma", DataType.Vec3, [DataType.Vec3, DataType.Vec3, DataType.Vec3, DataType.Void, DataType.Void], ["a", "b", "c", null, null], SubClassTag.Global, true),
        new("fma", DataType.Vec4, [DataType.Vec4, DataType.Vec4, DataType.Vec4, DataType.Void, DataType.Void], ["a", "b", "c", null, null], SubClassTag.Global, true),

        // Packing/Unpacking functions.

        new("packHalf2x16", DataType.Uint, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["v", null, null, null, null], SubClassTag.Global, false),
        new("packUnorm2x16", DataType.Uint, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["v", null, null, null, null], SubClassTag.Global, false),
        new("packSnorm2x16", DataType.Uint, [DataType.Vec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["v", null, null, null, null], SubClassTag.Global, false),
        new("packUnorm4x8", DataType.Uint, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["v", null, null, null, null], SubClassTag.Global, false),
        new("packSnorm4x8", DataType.Uint, [DataType.Vec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["v", null, null, null, null], SubClassTag.Global, false),

        new("unpackHalf2x16", DataType.Vec2, [DataType.Uint, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["v", null, null, null, null], SubClassTag.Global, false),
        new("unpackUnorm2x16", DataType.Vec2, [DataType.Uint, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["v", null, null, null, null], SubClassTag.Global, false),
        new("unpackSnorm2x16", DataType.Vec2, [DataType.Uint, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["v", null, null, null, null], SubClassTag.Global, false),
        new("unpackUnorm4x8", DataType.Vec4, [DataType.Uint, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["v", null, null, null, null], SubClassTag.Global, false),
        new("unpackSnorm4x8", DataType.Vec4, [DataType.Uint, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["v", null, null, null, null], SubClassTag.Global, false),

        // bitfieldExtract

        new("bitfieldExtract", DataType.Int, [DataType.Int, DataType.Int, DataType.Int, DataType.Void, DataType.Void], ["value", "offset", "bits", null, null], SubClassTag.Global, true),
        new("bitfieldExtract", DataType.Ivec2, [DataType.Ivec2, DataType.Int, DataType.Int, DataType.Void, DataType.Void], ["value", "offset", "bits", null, null], SubClassTag.Global, true),
        new("bitfieldExtract", DataType.Ivec3, [DataType.Ivec3, DataType.Int, DataType.Int, DataType.Void, DataType.Void], ["value", "offset", "bits", null, null], SubClassTag.Global, true),
        new("bitfieldExtract", DataType.Ivec4, [DataType.Ivec4, DataType.Int, DataType.Int, DataType.Void, DataType.Void], ["value", "offset", "bits", null, null], SubClassTag.Global, true),

        new("bitfieldExtract", DataType.Uint, [DataType.Uint, DataType.Int, DataType.Int, DataType.Void, DataType.Void], ["value", "offset", "bits", null, null], SubClassTag.Global, true),
        new("bitfieldExtract", DataType.Uvec2, [DataType.Uvec2, DataType.Int, DataType.Int, DataType.Void, DataType.Void], ["value", "offset", "bits", null, null], SubClassTag.Global, true),
        new("bitfieldExtract", DataType.Uvec3, [DataType.Uvec3, DataType.Int, DataType.Int, DataType.Void, DataType.Void], ["value", "offset", "bits", null, null], SubClassTag.Global, true),
        new("bitfieldExtract", DataType.Uvec4, [DataType.Uvec4, DataType.Int, DataType.Int, DataType.Void, DataType.Void], ["value", "offset", "bits", null, null], SubClassTag.Global, true),

        // bitfieldInsert

        new("bitfieldInsert", DataType.Int, [DataType.Int, DataType.Int, DataType.Int, DataType.Int, DataType.Void], ["base", "insert", "offset", "bits", null], SubClassTag.Global, true),
        new("bitfieldInsert", DataType.Ivec2, [DataType.Ivec2, DataType.Ivec2, DataType.Int, DataType.Int, DataType.Void], ["base", "insert", "offset", "bits", null], SubClassTag.Global, true),
        new("bitfieldInsert", DataType.Ivec3, [DataType.Ivec3, DataType.Ivec3, DataType.Int, DataType.Int, DataType.Void], ["base", "insert", "offset", "bits", null], SubClassTag.Global, true),
        new("bitfieldInsert", DataType.Ivec4, [DataType.Ivec4, DataType.Ivec4, DataType.Int, DataType.Int, DataType.Void], ["base", "insert", "offset", "bits", null], SubClassTag.Global, true),

        new("bitfieldInsert", DataType.Uint, [DataType.Uint, DataType.Uint, DataType.Int, DataType.Int, DataType.Void], ["base", "insert", "offset", "bits", null], SubClassTag.Global, true),
        new("bitfieldInsert", DataType.Uvec2, [DataType.Uvec2, DataType.Uvec2, DataType.Int, DataType.Int, DataType.Void], ["base", "insert", "offset", "bits", null], SubClassTag.Global, true),
        new("bitfieldInsert", DataType.Uvec3, [DataType.Uvec3, DataType.Uvec3, DataType.Int, DataType.Int, DataType.Void], ["base", "insert", "offset", "bits", null], SubClassTag.Global, true),
        new("bitfieldInsert", DataType.Uvec4, [DataType.Uvec4, DataType.Uvec4, DataType.Int, DataType.Int, DataType.Void], ["base", "insert", "offset", "bits", null], SubClassTag.Global, true),

        // bitfieldReverse

        new("bitfieldReverse", DataType.Int, [DataType.Int, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["value", null, null, null, null], SubClassTag.Global, true),
        new("bitfieldReverse", DataType.Ivec2, [DataType.Ivec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["value", null, null, null, null], SubClassTag.Global, true),
        new("bitfieldReverse", DataType.Ivec3, [DataType.Ivec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["value", null, null, null, null], SubClassTag.Global, true),
        new("bitfieldReverse", DataType.Ivec4, [DataType.Ivec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["value", null, null, null, null], SubClassTag.Global, true),

        new("bitfieldReverse", DataType.Uint, [DataType.Uint, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["value", null, null, null, null], SubClassTag.Global, true),
        new("bitfieldReverse", DataType.Uvec2, [DataType.Uvec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["value", null, null, null, null], SubClassTag.Global, true),
        new("bitfieldReverse", DataType.Uvec3, [DataType.Uvec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["value", null, null, null, null], SubClassTag.Global, true),
        new("bitfieldReverse", DataType.Uvec4, [DataType.Uvec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["value", null, null, null, null], SubClassTag.Global, true),

        // bitCount

        new("bitCount", DataType.Int, [DataType.Int, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["value", null, null, null, null], SubClassTag.Global, true),
        new("bitCount", DataType.Ivec2, [DataType.Ivec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["value", null, null, null, null], SubClassTag.Global, true),
        new("bitCount", DataType.Ivec3, [DataType.Ivec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["value", null, null, null, null], SubClassTag.Global, true),
        new("bitCount", DataType.Ivec4, [DataType.Ivec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["value", null, null, null, null], SubClassTag.Global, true),

        new("bitCount", DataType.Uint, [DataType.Uint, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["value", null, null, null, null], SubClassTag.Global, true),
        new("bitCount", DataType.Uvec2, [DataType.Uvec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["value", null, null, null, null], SubClassTag.Global, true),
        new("bitCount", DataType.Uvec3, [DataType.Uvec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["value", null, null, null, null], SubClassTag.Global, true),
        new("bitCount", DataType.Uvec4, [DataType.Uvec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["value", null, null, null, null], SubClassTag.Global, true),

        // findLSB

        new("findLSB", DataType.Int, [DataType.Int, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["value", null, null, null, null], SubClassTag.Global, true),
        new("findLSB", DataType.Ivec2, [DataType.Ivec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["value", null, null, null, null], SubClassTag.Global, true),
        new("findLSB", DataType.Ivec3, [DataType.Ivec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["value", null, null, null, null], SubClassTag.Global, true),
        new("findLSB", DataType.Ivec4, [DataType.Ivec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["value", null, null, null, null], SubClassTag.Global, true),

        new("findLSB", DataType.Uint, [DataType.Uint, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["value", null, null, null, null], SubClassTag.Global, true),
        new("findLSB", DataType.Uvec2, [DataType.Uvec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["value", null, null, null, null], SubClassTag.Global, true),
        new("findLSB", DataType.Uvec3, [DataType.Uvec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["value", null, null, null, null], SubClassTag.Global, true),
        new("findLSB", DataType.Uvec4, [DataType.Uvec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["value", null, null, null, null], SubClassTag.Global, true),

        // findMSB

        new("findMSB", DataType.Int, [DataType.Int, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["value", null, null, null, null], SubClassTag.Global, true),
        new("findMSB", DataType.Ivec2, [DataType.Ivec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["value", null, null, null, null], SubClassTag.Global, true),
        new("findMSB", DataType.Ivec3, [DataType.Ivec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["value", null, null, null, null], SubClassTag.Global, true),
        new("findMSB", DataType.Ivec4, [DataType.Ivec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["value", null, null, null, null], SubClassTag.Global, true),

        new("findMSB", DataType.Uint, [DataType.Uint, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["value", null, null, null, null], SubClassTag.Global, true),
        new("findMSB", DataType.Uvec2, [DataType.Uvec2, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["value", null, null, null, null], SubClassTag.Global, true),
        new("findMSB", DataType.Uvec3, [DataType.Uvec3, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["value", null, null, null, null], SubClassTag.Global, true),
        new("findMSB", DataType.Uvec4, [DataType.Uvec4, DataType.Void, DataType.Void, DataType.Void, DataType.Void], ["value", null, null, null, null], SubClassTag.Global, true),

        // umulExtended

        new("umulExtended", DataType.Void, [DataType.Uint, DataType.Uint, DataType.Uint, DataType.Uint, DataType.Void], ["x", "y", "msb", "lsb", null], SubClassTag.Global, true),
        new("umulExtended", DataType.Void, [DataType.Uvec2, DataType.Uvec2, DataType.Uvec2, DataType.Uvec2, DataType.Void], ["x", "y", "msb", "lsb", null], SubClassTag.Global, true),
        new("umulExtended", DataType.Void, [DataType.Uvec3, DataType.Uvec3, DataType.Uvec3, DataType.Uvec3, DataType.Void], ["x", "y", "msb", "lsb", null], SubClassTag.Global, true),
        new("umulExtended", DataType.Void, [DataType.Uvec4, DataType.Uvec4, DataType.Uvec4, DataType.Uvec4, DataType.Void], ["x", "y", "msb", "lsb", null], SubClassTag.Global, true),

        // imulExtended

        new("imulExtended", DataType.Void, [DataType.Int, DataType.Int, DataType.Int, DataType.Int, DataType.Void], ["x", "y", "msb", "lsb", null], SubClassTag.Global, true),
        new("imulExtended", DataType.Void, [DataType.Ivec2, DataType.Ivec2, DataType.Ivec2, DataType.Ivec2, DataType.Void], ["x", "y", "msb", "lsb", null], SubClassTag.Global, true),
        new("imulExtended", DataType.Void, [DataType.Ivec3, DataType.Ivec3, DataType.Ivec3, DataType.Ivec3, DataType.Void], ["x", "y", "msb", "lsb", null], SubClassTag.Global, true),
        new("imulExtended", DataType.Void, [DataType.Ivec4, DataType.Ivec4, DataType.Ivec4, DataType.Ivec4, DataType.Void], ["x", "y", "msb", "lsb", null], SubClassTag.Global, true),

        // uaddCarry

        new("uaddCarry", DataType.Uint, [DataType.Uint, DataType.Uint, DataType.Uint, DataType.Void, DataType.Void], ["x", "y", "carry", null, null], SubClassTag.Global, true),
        new("uaddCarry", DataType.Uvec2, [DataType.Uvec2, DataType.Uvec2, DataType.Uvec2, DataType.Void, DataType.Void], ["x", "y", "carry", null, null], SubClassTag.Global, true),
        new("uaddCarry", DataType.Uvec3, [DataType.Uvec3, DataType.Uvec3, DataType.Uvec3, DataType.Void, DataType.Void], ["x", "y", "carry", null, null], SubClassTag.Global, true),
        new("uaddCarry", DataType.Uvec4, [DataType.Uvec4, DataType.Uvec4, DataType.Uvec4, DataType.Void, DataType.Void], ["x", "y", "carry", null, null], SubClassTag.Global, true),

        // usubBorrow

        new("usubBorrow", DataType.Uint, [DataType.Uint, DataType.Uint, DataType.Uint, DataType.Void, DataType.Void], ["x", "y", "borrow", null, null], SubClassTag.Global, true),
        new("usubBorrow", DataType.Uvec2, [DataType.Uvec2, DataType.Uvec2, DataType.Uvec2, DataType.Void, DataType.Void], ["x", "y", "borrow", null, null], SubClassTag.Global, true),
        new("usubBorrow", DataType.Uvec3, [DataType.Uvec3, DataType.Uvec3, DataType.Uvec3, DataType.Void, DataType.Void], ["x", "y", "borrow", null, null], SubClassTag.Global, true),
        new("usubBorrow", DataType.Uvec4, [DataType.Uvec4, DataType.Uvec4, DataType.Uvec4, DataType.Void, DataType.Void], ["x", "y", "borrow", null, null], SubClassTag.Global, true),

        // ldexp

        new("ldexp", DataType.Float, [DataType.Float, DataType.Int, DataType.Void, DataType.Void, DataType.Void], ["x", "exp", null, null, null], SubClassTag.Global, true),
        new("ldexp", DataType.Vec2, [DataType.Vec2, DataType.Ivec2, DataType.Void, DataType.Void, DataType.Void], ["x", "exp", null, null, null], SubClassTag.Global, true),
        new("ldexp", DataType.Vec3, [DataType.Vec3, DataType.Ivec3, DataType.Void, DataType.Void, DataType.Void], ["x", "exp", null, null, null], SubClassTag.Global, true),
        new("ldexp", DataType.Vec4, [DataType.Vec4, DataType.Ivec4, DataType.Void, DataType.Void, DataType.Void], ["x", "exp", null, null, null], SubClassTag.Global, true),

        // frexp

        new("frexp", DataType.Float, [DataType.Float, DataType.Int, DataType.Void, DataType.Void, DataType.Void], ["x", "exp", null, null, null], SubClassTag.Global, true),
        new("frexp", DataType.Vec2, [DataType.Vec2, DataType.Ivec2, DataType.Void, DataType.Void, DataType.Void], ["x", "exp", null, null, null], SubClassTag.Global, true),
        new("frexp", DataType.Vec3, [DataType.Vec3, DataType.Ivec3, DataType.Void, DataType.Void, DataType.Void], ["x", "exp", null, null, null], SubClassTag.Global, true),
        new("frexp", DataType.Vec4, [DataType.Vec4, DataType.Ivec4, DataType.Void, DataType.Void, DataType.Void], ["x", "exp", null, null, null], SubClassTag.Global, true),
    ];

    internal static readonly BuiltinFuncOutArgs[] BuiltinFuncOutArgsTable =
    [
        new("modf", 1, -1),
        new("umulExtended", 2, 3),
        new("imulExtended", 2, 3),
        new("uaddCarry", 2, -1),
        new("usubBorrow", 2, -1),
        new("ldexp", 1, -1),
        new("frexp", 1, -1),
    ];

    internal static readonly BuiltinFuncConstArgs[] BuiltinFuncConstArgsTable =
    [
        new("textureGather", 2, 0, 3),
    ];

    internal static readonly string[] FragOnlyFuncDefs =
    [
        "dFdx",
        "dFdxCoarse",
        "dFdxFine",
        "dFdy",
        "dFdyCoarse",
        "dFdyFine",
        "fwidth",
        "fwidthCoarse",
        "fwidthFine",
        "textureQueryLod",
    ];

    internal static readonly string[] BuiltinVectorizedConstructors =
    [
        "vec2",
        "vec3",
        "vec4",
        "ivec2",
        "ivec3",
        "ivec4",
        "uvec2",
        "uvec3",
        "uvec4",
        "bvec2",
        "bvec3",
        "bvec4",
        "mat2",
        "mat3",
        "mat4",
    ];
}

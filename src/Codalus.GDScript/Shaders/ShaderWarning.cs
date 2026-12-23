// Ported from Godot Engine's servers/rendering/shader_warnings.h and shader_warnings.cpp, tag 4.8-stable.
// Godot Engine is MIT-licensed: Copyright (c) 2014-present Godot Engine contributors;
// Copyright (c) 2007-2014 Juan Linietsky, Ariel Manzur.
//
// The codes, flags, names and messages are Godot's. The port adds the warning's span (UTF-16 indices in the
// preprocessed code, -1 when Godot reports no line). Godot's extra_args only carry DEVICE_LIMIT_EXCEEDED's sizes,
// which need the GPU's limits: that warning is never raised here, and its message takes the sizes as arguments.

namespace Codalus.GDScript.Shaders;

/// <summary>Godot's <c>ShaderWarning</c>.</summary>
internal sealed class ShaderWarning(ShaderWarning.Code code, int line, string subject, int start, int end)
{
    internal enum Code
    {
        FloatComparison,
        UnusedConstant,
        UnusedFunction,
        UnusedStruct,
        UnusedUniform,
        UnusedVarying,
        UnusedLocalVariable,
        FormattingError,
        DeviceLimitExceeded,
        MagicPositionWrite,
        WarningMax,
    }

    // enum CodeFlags.
    internal const uint NoneFlag = 0U;
    internal const uint FloatComparisonFlag = 1U;
    internal const uint UnusedConstantFlag = 2U;
    internal const uint UnusedFunctionFlag = 4U;
    internal const uint UnusedStructFlag = 8U;
    internal const uint UnusedUniformFlag = 16U;
    internal const uint UnusedVaryingFlag = 32U;
    internal const uint UnusedLocalVariableFlag = 64U;
    internal const uint FormattingErrorFlag = 128U;
    internal const uint DeviceLimitExceededFlag = 256U;
    internal const uint MagicPositionWriteFlag = 512U;

    /// <summary>Every flag: Godot's editor turns each warning on by default (<c>debug/shader_language/warnings/*</c>).</summary>
    internal const uint AllFlags = 1023U;

    private static readonly string[] s_names =
    [
        "FLOAT_COMPARISON",
        "UNUSED_CONSTANT",
        "UNUSED_FUNCTION",
        "UNUSED_STRUCT",
        "UNUSED_UNIFORM",
        "UNUSED_VARYING",
        "UNUSED_LOCAL_VARIABLE",
        "FORMATTING_ERROR",
        "DEVICE_LIMIT_EXCEEDED",
        "MAGIC_POSITION_WRITE",
    ];

    public Code GetCode() => code;

    public int GetLine() => line;

    public string GetSubject() => subject;

    public int Start => start;

    public int End => end;

    public string GetMessage() => GetMessage(0, 0);

    public string GetMessage(int used, int limit) => code switch
    {
        Code.FloatComparison => "Direct floating-point comparison (this may not evaluate to `true` as you expect). Instead, use `abs(a - b) < 0.0001` for an approximate but predictable comparison.",
        Code.UnusedConstant => ShaderLanguage.Vformat("The const '%s' is declared but never used.", subject),
        Code.UnusedFunction => ShaderLanguage.Vformat("The function '%s' is declared but never used.", subject),
        Code.UnusedStruct => ShaderLanguage.Vformat("The struct '%s' is declared but never used.", subject),
        Code.UnusedUniform => ShaderLanguage.Vformat("The uniform '%s' is declared but never used.", subject),
        Code.UnusedVarying => ShaderLanguage.Vformat("The varying '%s' is declared but never used.", subject),
        Code.UnusedLocalVariable => ShaderLanguage.Vformat("The local variable '%s' is declared but never used.", subject),
        Code.FormattingError => subject,
        Code.DeviceLimitExceeded => ShaderLanguage.Vformat("The total size of the %s for this shader on this device has been exceeded (%d/%d). The shader may not work correctly.", subject, used, limit),
        Code.MagicPositionWrite => "You are attempting to assign the VERTEX position in model space to the vertex POSITION in clip space. The definition of clip space changed in version 4.3, so if this code was written prior to 4.3, it will not continue to work. Consider specifying the clip space z-component directly i.e. use `vec4(VERTEX.xy, 1.0, 1.0)`.",
        _ => "",
    };

    public string GetName() => GetNameFromCode(code);

    public static string GetNameFromCode(Code code) => code >= 0 && code < Code.WarningMax ? s_names[(int)code] : "";

    public static Code GetCodeFromName(string name)
    {
        for (var i = 0; i < (int)Code.WarningMax; i++)
        {
            if (s_names[i] == name)
            {
                return (Code)i;
            }
        }
        return Code.WarningMax;
    }

    public static uint GetFlag(Code code) => code is >= 0 and < Code.WarningMax ? 1U << (int)code : NoneFlag;
}

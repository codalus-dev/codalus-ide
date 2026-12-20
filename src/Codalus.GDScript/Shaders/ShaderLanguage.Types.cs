// Ported from Godot Engine's servers/rendering/shader_language.h, tag 4.8-stable.
// Godot Engine is MIT-licensed: Copyright (c) 2014-present Godot Engine contributors;
// Copyright (c) 2007-2014 Juan Linietsky, Ariel Manzur.
//
// The enums, the syntax tree's nodes and the tables' records of ShaderLanguage. Godot's nodes are a linked list the
// language frees in clear(); here the garbage collector does that. Godot's Scalar is a union: here a struct over the
// same 32 bits. Not ported: PropertyInfo and Variant conversions of uniforms (uniform_to_property_info,
// constant_value_to_variant, get_default_datatype_value), which only the engine's material system needs.

using System.Runtime.InteropServices;

namespace Codalus.GDScript.Shaders;

internal sealed partial class ShaderLanguage
{
    internal enum TokenType
    {
        Empty,
        Identifier,
        True,
        False,
        FloatConstant,
        IntConstant,
        UintConstant,
        StringConstant,
        TypeVoid,
        TypeBool,
        TypeBvec2,
        TypeBvec3,
        TypeBvec4,
        TypeInt,
        TypeIvec2,
        TypeIvec3,
        TypeIvec4,
        TypeUint,
        TypeUvec2,
        TypeUvec3,
        TypeUvec4,
        TypeFloat,
        TypeVec2,
        TypeVec3,
        TypeVec4,
        TypeMat2,
        TypeMat3,
        TypeMat4,
        TypeSampler2D,
        TypeISampler2D,
        TypeUSampler2D,
        TypeSampler2DArray,
        TypeISampler2DArray,
        TypeUSampler2DArray,
        TypeSampler3D,
        TypeISampler3D,
        TypeUSampler3D,
        TypeSamplerCube,
        TypeSamplerCubeArray,
        TypeSamplerExt,
        InterpolationFlat,
        InterpolationSmooth,
        Const,
        Struct,
        PrecisionLow,
        PrecisionMid,
        PrecisionHigh,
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
        OpAssign,
        OpAssignAdd,
        OpAssignSub,
        OpAssignMul,
        OpAssignDiv,
        OpAssignMod,
        OpAssignShiftLeft,
        OpAssignShiftRight,
        OpAssignBitAnd,
        OpAssignBitOr,
        OpAssignBitXor,
        OpBitAnd,
        OpBitOr,
        OpBitXor,
        OpBitInvert,
        OpIncrement,
        OpDecrement,
        CfIf,
        CfElse,
        CfFor,
        CfWhile,
        CfDo,
        CfSwitch,
        CfCase,
        CfDefault,
        CfBreak,
        CfContinue,
        CfReturn,
        CfDiscard,
        BracketOpen,
        BracketClose,
        CurlyBracketOpen,
        CurlyBracketClose,
        ParenthesisOpen,
        ParenthesisClose,
        Question,
        Comma,
        Colon,
        Semicolon,
        Period,
        Uniform,
        UniformGroup,
        Instance,
        Global,
        Varying,
        ArgIn,
        ArgOut,
        ArgInout,
        RenderMode,
        StencilMode,
        HintDefaultWhiteTexture,
        HintDefaultBlackTexture,
        HintDefaultTransparentTexture,
        HintNormalTexture,
        HintRoughnessNormalTexture,
        HintRoughnessR,
        HintRoughnessG,
        HintRoughnessB,
        HintRoughnessA,
        HintRoughnessGray,
        HintAnisotropyTexture,
        HintSourceColor,
        HintColorConversionDisabled,
        HintRange,
        HintEnum,
        HintInstanceIndex,
        HintScreenTexture,
        HintNormalRoughnessTexture,
        HintDepthTexture,
        HintBlitSource0,
        HintBlitSource1,
        HintBlitSource2,
        HintBlitSource3,
        FilterNearest,
        FilterLinear,
        FilterNearestMipmap,
        FilterLinearMipmap,
        FilterNearestMipmapAnisotropic,
        FilterLinearMipmapAnisotropic,
        RepeatEnable,
        RepeatDisable,
        HintNoStorage,
        HintNoEditor,
        ShaderType,
        Cursor,
        Error,
        Eof,
        Max,
    }

    internal enum DataType
    {
        Void,
        Bool,
        Bvec2,
        Bvec3,
        Bvec4,
        Int,
        Ivec2,
        Ivec3,
        Ivec4,
        Uint,
        Uvec2,
        Uvec3,
        Uvec4,
        Float,
        Vec2,
        Vec3,
        Vec4,
        Mat2,
        Mat3,
        Mat4,
        Sampler2D,
        ISampler2D,
        USampler2D,
        Sampler2DArray,
        ISampler2DArray,
        USampler2DArray,
        Sampler3D,
        ISampler3D,
        USampler3D,
        SamplerCube,
        SamplerCubeArray,
        SamplerExt,
        Struct,
        Max,
    }

    internal enum DataPrecision
    {
        Lowp,
        Mediump,
        Highp,
        Default,
    }

    internal enum DataInterpolation
    {
        Flat,
        Smooth,
        Default,
    }

    internal enum Operator
    {
        Equal,
        NotEqual,
        Less,
        LessEqual,
        Greater,
        GreaterEqual,
        And,
        Or,
        Not,
        Negate,
        Add,
        Sub,
        Mul,
        Div,
        Mod,
        ShiftLeft,
        ShiftRight,
        Assign,
        AssignAdd,
        AssignSub,
        AssignMul,
        AssignDiv,
        AssignMod,
        AssignShiftLeft,
        AssignShiftRight,
        AssignBitAnd,
        AssignBitOr,
        AssignBitXor,
        BitAnd,
        BitOr,
        BitXor,
        BitInvert,
        Increment,
        Decrement,
        SelectIf,
        SelectElse, // Used only internally, then only IF appears with 3 arguments.
        PostIncrement,
        PostDecrement,
        Call,
        Construct,
        Struct,
        Index,
        Empty,
        Max,
    }

    internal enum FlowOperation
    {
        If,
        Return,
        For,
        While,
        Do,
        Break,
        Switch,
        Case,
        Default,
        Continue,
        Discard,
    }

    internal enum ArgumentQualifier
    {
        In,
        Out,
        Inout,
    }

    internal enum SubClassTag
    {
        Global,
        Array,
    }

    internal enum TextureFilter
    {
        Nearest,
        Linear,
        NearestMipmap,
        LinearMipmap,
        NearestMipmapAnisotropic,
        LinearMipmapAnisotropic,
        Default,
    }

    internal enum TextureRepeat
    {
        Disable,
        Enable,
        Default,
    }

    internal const int MaxInstanceUniformIndices = 16;

    // PropertyUsageFlags as the shader language uses them.
    internal const uint PropertyUsageStorage = 2;
    internal const uint PropertyUsageEditor = 4;
    internal const uint PropertyUsageDefault = PropertyUsageStorage | PropertyUsageEditor;

    internal sealed class VaryingFunctionNames
    {
        public string Fragment = "fragment";
        public string Vertex = "vertex";
        public string Light = "light";
    }

    /// <summary>Godot's <c>union Scalar</c>: 32 bits read as a bool, a float, an int or a uint.</summary>
    [StructLayout(LayoutKind.Explicit)]
    internal struct Scalar
    {
        [FieldOffset(0)] public uint Uint;
        [FieldOffset(0)] public int Sint;
        [FieldOffset(0)] public float Real;

        public bool Boolean
        {
            readonly get => (Uint & 0xFF) != 0;
            set => Uint = (Uint & 0xFFFFFF00u) | (value ? 1u : 0u);
        }

        public static Scalar FromBool(bool value) => new() { Boolean = value };

        public static Scalar FromReal(float value) => new() { Real = value };

        public static Scalar FromSint(int value) => new() { Sint = value };

        public static Scalar FromUint(uint value) => new() { Uint = value };
    }

    internal enum NodeType
    {
        Shader,
        Function,
        Block,
        Variable,
        VariableDeclaration,
        Constant,
        Operator,
        ControlFlow,
        Member,
        Array,
        ArrayConstruct,
        Struct,
    }

    /// <summary>The span of a node's text in the preprocessed code (UTF-16 indices), for positions of errors and symbols.</summary>
    internal abstract class Node(NodeType type)
    {
        public readonly NodeType Type = type;
        public int Start = -1;
        public int End = -1;

        public virtual DataType GetDatatype() => DataType.Void;

        public virtual string GetDatatypeName() => "";

        public virtual int GetArraySize() => 0;

        public virtual bool IsIndexed() => false;

        public virtual List<Scalar> GetValues() => [];
    }

    internal sealed class OperatorNode() : Node(NodeType.Operator)
    {
        public DataType ReturnCache = DataType.Void;
        public DataPrecision ReturnPrecisionCache = DataPrecision.Default;
        public int ReturnArraySize;
        public Operator Op = Operator.Equal;
        public string StructName = "";
        public readonly List<Node> Arguments = [];
        public List<Scalar> Values = [];

        public override DataType GetDatatype() => ReturnCache;

        public override string GetDatatypeName() => StructName;

        public override int GetArraySize() => ReturnArraySize;

        public override bool IsIndexed() => Op == Operator.Index;

        public override List<Scalar> GetValues() => Values;
    }

    internal sealed class VariableNode() : Node(NodeType.Variable)
    {
        public DataType DatatypeCache = DataType.Void;
        public string Name = "";
        public string Rname = "";
        public string StructName = "";
        public bool IsConst;
        public bool IsLocal;

        public override DataType GetDatatype() => DatatypeCache;

        public override string GetDatatypeName() => StructName;
    }

    internal sealed class Declaration
    {
        public string Name = "";
        public uint Size;
        public Node? SizeExpression;
        public List<Node> Initializer = [];
        public bool SingleExpression;
        public int NameStart = -1;
        public int NameEnd = -1;
    }

    internal sealed class VariableDeclarationNode() : Node(NodeType.VariableDeclaration)
    {
        public DataPrecision Precision = DataPrecision.Default;
        public DataType Datatype = DataType.Void;
        public string StructName = "";
        public bool IsConst;
        public readonly List<Declaration> Declarations = [];

        public override DataType GetDatatype() => Datatype;
    }

    internal sealed class ArrayNode() : Node(NodeType.Array)
    {
        public DataType DatatypeCache = DataType.Void;
        public string StructName = "";
        public string Name = "";
        public Node? IndexExpression;
        public Node? CallExpression;
        public Node? AssignExpression;
        public bool IsConst;
        public int ArraySize;
        public bool IsLocal;

        public override DataType GetDatatype() => CallExpression != null ? CallExpression.GetDatatype() : DatatypeCache;

        public override string GetDatatypeName() => CallExpression != null ? CallExpression.GetDatatypeName() : StructName;

        public override int GetArraySize() => IndexExpression != null || CallExpression != null ? 0 : ArraySize;

        public override bool IsIndexed() => IndexExpression != null;
    }

    internal sealed class ArrayConstructNode() : Node(NodeType.ArrayConstruct)
    {
        public DataType Datatype = DataType.Void;
        public string StructName = "";
        public readonly List<Node> Initializer = [];

        public override DataType GetDatatype() => Datatype;

        public override string GetDatatypeName() => StructName;

        public override int GetArraySize() => Initializer.Count;
    }

    internal sealed class ConstantNode() : Node(NodeType.Constant)
    {
        public DataType Datatype = DataType.Void;
        public string StructName = "";
        public int ArraySize;
        public List<Scalar> Values = [];
        public List<Declaration> ArrayDeclarations = [];

        public override DataType GetDatatype() => Datatype;

        public override string GetDatatypeName() => StructName;

        public override int GetArraySize() => ArraySize;

        public override List<Scalar> GetValues() => Values;
    }

    internal enum BlockType
    {
        Standard,
        ForInit,
        ForCondition,
        ForExpression,
        Switch,
        Case,
        Default,
    }

    internal sealed class BlockVariable
    {
        public DataType Type;
        public string StructName = "";
        public DataPrecision Precision;
        public int Line; // For completion.
        public int ArraySize;
        public bool IsConst;
        public List<Scalar> Values = [];
        public int Start = -1;
        public int End = -1;
    }

    internal sealed class BlockNode() : Node(NodeType.Block)
    {
        public FunctionNode? ParentFunction;
        public BlockNode? ParentBlock;
        public BlockType BlockType = BlockType.Standard;
        public SubClassTag BlockTag = SubClassTag.Global;
        public readonly Dictionary<string, BlockVariable> Variables = new(StringComparer.Ordinal);
        public readonly List<Node> Statements = [];
        public bool SingleStatement;
        public bool UseCommaBetweenStatements;
        public bool UseOpEval = true;
        public DataType ExpectedType = DataType.Void;
        public readonly HashSet<int> Constants = [];
    }

    internal sealed class ControlFlowNode() : Node(NodeType.ControlFlow)
    {
        public FlowOperation FlowOp = FlowOperation.If;
        public readonly List<Node> Expressions = [];
        public readonly List<BlockNode> Blocks = [];
    }

    internal sealed class MemberNode() : Node(NodeType.Member)
    {
        public DataType Basetype = DataType.Void;
        public bool BasetypeConst;
        public string BaseStructName = "";
        public DataPrecision Precision = DataPrecision.Default;
        public DataType Datatype = DataType.Void;
        public int ArraySize;
        public string StructName = "";
        public string Name = "";
        public Node? Owner;
        public Node? IndexExpression;
        public Node? AssignExpression;
        public Node? CallExpression;
        public bool HasSwizzlingDuplicates;

        public override DataType GetDatatype() => CallExpression != null ? CallExpression.GetDatatype() : Datatype;

        public override string GetDatatypeName() => CallExpression != null ? CallExpression.GetDatatypeName() : StructName;

        public override int GetArraySize() => IndexExpression != null || CallExpression != null ? 0 : ArraySize;

        public override bool IsIndexed() => IndexExpression != null || CallExpression != null;
    }

    internal sealed class StructNode() : Node(NodeType.Struct)
    {
        public readonly List<MemberNode> Members = [];
    }

    internal sealed class ShaderConstant
    {
        public string Name = "";
        public DataType Type;
        public string StructName = "";
        public DataPrecision Precision;
        public Node? Initializer;
        public int ArraySize;
        public int Line;
        public int Start = -1;
        public int End = -1;
    }

    internal sealed class ShaderFunction
    {
        public string Name = "";
        public string Rname = "";
        public FunctionNode? Function;
        public readonly HashSet<string> UsesFunction = new(StringComparer.Ordinal);
        public bool Callable;
    }

    internal sealed class ShaderStruct
    {
        public string Name = "";
        public StructNode? ShaderStructNode;
        public int Line;
        public int Start = -1;
        public int End = -1;
    }

    internal enum VaryingStage
    {
        Unknown,
        Vertex,
        Fragment,
    }

    internal sealed class ShaderVarying
    {
        public VaryingStage Stage = VaryingStage.Unknown;
        public DataType Type = DataType.Void;
        public DataInterpolation Interpolation = DataInterpolation.Flat;
        public DataPrecision Precision = DataPrecision.Default;
        public int ArraySize;
        public TkPos Tkpos;
        public int Line;
        public int Start = -1;
        public int End = -1;

        public uint GetSize()
        {
            uint size = 1;
            if (ArraySize > 0)
            {
                size = (uint)ArraySize;
            }

            switch (Type)
            {
                case DataType.Mat2:
                    size *= 2;
                    break;
                case DataType.Mat3:
                    size *= 3;
                    break;
                case DataType.Mat4:
                    size *= 4;
                    break;
            }
            return size;
        }
    }

    internal enum UniformHint
    {
        None,
        Range,
        Enum,
        SourceColor,
        ColorConversionDisabled,
        Normal,
        RoughnessNormal,
        RoughnessR,
        RoughnessG,
        RoughnessB,
        RoughnessA,
        RoughnessGray,
        DefaultBlack,
        DefaultWhite,
        DefaultTransparent,
        Anisotropy,
        ScreenTexture,
        BlitSource0,
        BlitSource1,
        BlitSource2,
        BlitSource3,
        NormalRoughnessTexture,
        DepthTexture,
        Max,
    }

    internal enum UniformScope
    {
        Local,
        Instance,
        Global,
    }

    internal sealed class ShaderUniform
    {
        public int Order;
        public int PropOrder;
        public int TextureOrder;
        public int TextureBinding;
        public DataType Type = DataType.Void;
        public DataPrecision Precision = DataPrecision.Default;
        public int ArraySize;
        public List<Scalar> DefaultValue = [];
        public UniformScope Scope = UniformScope.Local;
        public UniformHint Hint = UniformHint.None;
        public bool UseColor;
        public TextureFilter Filter = TextureFilter.Default;
        public TextureRepeat Repeat = TextureRepeat.Default;
        public readonly float[] HintRange = [0.0f, 1.0f, 0.001f];
        public readonly List<string> HintEnumNames = [];
        public uint PropertyUsage = PropertyUsageDefault;
        public int InstanceIndex;
        public string Group = "";
        public int Line;
        public int Start = -1;
        public int End = -1;

        // Order is assigned to -1 for texture uniforms.
        public bool IsTexture() => Order < 0;

        public ShaderUniform Clone()
        {
            var copy = (ShaderUniform)MemberwiseClone();
            copy.DefaultValue = [.. DefaultValue];
            return copy;
        }
    }

    internal sealed class ShaderNode() : Node(NodeType.Shader)
    {
        public readonly Dictionary<string, ShaderConstant> Constants = new(StringComparer.Ordinal);
        public readonly Dictionary<string, ShaderVarying> Varyings = new(StringComparer.Ordinal);
        public readonly Dictionary<string, ShaderUniform> Uniforms = new(StringComparer.Ordinal);
        public readonly Dictionary<string, ShaderStruct> Structs = new(StringComparer.Ordinal);
        public readonly Dictionary<string, ShaderFunction> Functions = new(StringComparer.Ordinal);
        public readonly List<string> RenderModes = [];
        public readonly List<string> StencilModes = [];
        public int StencilReference = -1;
        public readonly List<ShaderFunction> Vfunctions = [];
        public readonly List<ShaderConstant> Vconstants = [];
        public readonly List<ShaderStruct> Vstructs = [];
    }

    internal sealed class FunctionArgument
    {
        public ArgumentQualifier Qualifier;
        public string Name = "";
        public DataType Type;
        public string StructName = "";
        public DataPrecision Precision;
        // For passing textures as arguments.
        public bool TexArgumentCheck;
        public TextureFilter TexArgumentFilter;
        public TextureRepeat TexArgumentRepeat;
        public bool TexBuiltinCheck;
        public string TexBuiltin = "";
        public UniformHint TexHint = UniformHint.None;
        public bool IsConst;
        public int ArraySize;
        public readonly Dictionary<string, HashSet<int>> TexArgumentConnect = new(StringComparer.Ordinal);
        public int Start = -1;
        public int End = -1;
    }

    internal sealed class FunctionNode() : Node(NodeType.Function)
    {
        public string Name = "";
        public string Rname = "";
        public DataType ReturnType = DataType.Void;
        public string ReturnStructName = "";
        public DataPrecision ReturnPrecision = DataPrecision.Default;
        public int ReturnArraySize;
        public readonly List<FunctionArgument> Arguments = [];
        public BlockNode? Body;
        public bool CanDiscard;
        public int Line;
        public int NameStart = -1;
        public int NameEnd = -1;

        public override DataType GetDatatype() => ReturnType;

        public override string GetDatatypeName() => ReturnStructName;

        public override int GetArraySize() => ReturnArraySize;
    }

    /// <summary>Godot's <c>Expression</c>: an operator or a node in the expression parser's list.</summary>
    internal struct Expression
    {
        public bool IsOp;
        public Operator Op;
        public Node? Node;
        public int OpStart;
        public int OpEnd;
    }

    internal sealed class ExpressionInfo
    {
        public List<Expression>? Expression;
        public TokenType TtBreak = TokenType.Empty;
        public bool IsLastExpr;
    }

    internal enum CompletionType
    {
        None,
        ShaderType,
        RenderMode,
        StencilMode,
        MainFunction,
        Identifier,
        FunctionCall,
        CallArguments,
        Index,
        Struct,
        Hint,
    }

    internal struct Token
    {
        public TokenType Type;
        public string Text;
        public double Constant;
        public int Line;
        public int Start;
        public int End;

        public readonly bool IsIntegerConstant() => Type is TokenType.IntConstant or TokenType.UintConstant;
    }

    /// <summary>A tokenizer position; Godot's has the index and line, this one also the last token's span.</summary>
    internal struct TkPos
    {
        public int CharIdx;
        public int TkLine;
        public int LastStart;
        public int LastEnd;
    }

    internal sealed class BuiltInInfo(DataType type, bool constant = false, List<Scalar>? values = null)
    {
        public readonly DataType Type = type;
        public readonly bool Constant = constant;
        public readonly List<Scalar> Values = values ?? [];
    }

    internal sealed class StageFunctionArgument(string name, DataType type)
    {
        public readonly string Name = name;
        public readonly DataType Type = type;
    }

    internal sealed class StageFunctionInfo
    {
        public readonly List<StageFunctionArgument> Arguments = [];
        public DataType ReturnType = DataType.Void;
        public string SkipFunction = "";
    }

    internal sealed class ModeInfo(string name, params string[] options)
    {
        public readonly string Name = name;
        public readonly string[] Options = options;
    }

    internal sealed class FunctionInfo
    {
        public readonly Dictionary<string, BuiltInInfo> BuiltIns = new(StringComparer.Ordinal);
        public readonly Dictionary<string, StageFunctionInfo> StageFunctions = new(StringComparer.Ordinal);
        public bool CanDiscard;
        public bool MainFunction;
    }

    internal delegate DataType GlobalShaderUniformGetTypeFunc(string name);

    internal struct FilePosition
    {
        public string File;
        public int Line;
    }

    private sealed class KeyWord(TokenType token, string text, uint flags, string[] excludedShaderTypes, string[] excludedFunctions)
    {
        public readonly TokenType Token = token;
        public readonly string Text = text;
        public readonly uint Flags = flags;
        public readonly string[] ExcludedShaderTypes = excludedShaderTypes;
        public readonly string[] ExcludedFunctions = excludedFunctions;
    }

    private enum CallItemType
    {
        Builtin,
        Varying,
    }

    // Additional function information (eg. call hierarchy). No need to expose it to compiler.
    private sealed class CallInfo
    {
        public string Name = "";
        public readonly List<(string Name, CallItemType Type, TkPos Pos)> UsesRestrictedItems = [];
        public readonly List<CallInfo> Calls = [];
    }

    private sealed class Usage(int declLine = -1)
    {
        public readonly int DeclLine = declLine;
        public bool Used;
        public int Start = -1;
        public int End = -1;
    }

    private enum IdentifierType
    {
        Function,
        Uniform,
        Varying,
        FunctionArgument,
        LocalVar,
        BuiltinVar,
        Constant,
        Max,
    }

    internal sealed class BuiltinFuncDef(string name, DataType rettype, DataType[] args, string?[] argsNames, SubClassTag tag, bool highEnd)
    {
        public const int MaxArgs = 5;
        public readonly string Name = name;
        public readonly DataType Rettype = rettype;
        public readonly DataType[] Args = args;
        public readonly string?[] ArgsNames = argsNames;
        public readonly SubClassTag Tag = tag;
        public readonly bool HighEnd = highEnd;
    }

    // Arguments used as out in built in functions.
    internal sealed class BuiltinFuncOutArgs(string name, int arg0, int arg1)
    {
        public const int MaxArgs = 2;
        public readonly string Name = name;
        public readonly int[] Arguments = [arg0, arg1];
    }

    internal sealed class BuiltinFuncConstArgs(string name, int arg, int min, int max)
    {
        public readonly string Name = name;
        public readonly int Arg = arg;
        public readonly int Min = min;
        public readonly int Max = max;
    }
}

// Ported from Godot Engine's servers/rendering/shader_language.cpp, tag 4.8-stable (_find_identifier,
// _parse_used_identifier, _validate_operator, the constant evaluation _eval_*, _validate_function_call,
// _compare_datatypes, _parse_function_arguments, _get_completable_identifier, _validate_varying_assign,
// _check_node_constness, the restricted (fragment-only) function checks, _validate_assign, the sampler argument
// propagation and _parse_array_size).
// Godot Engine is MIT-licensed: Copyright (c) 2014-present Godot Engine contributors;
// Copyright (c) 2007-2014 Juan Linietsky, Ariel Manzur.
//
// Godot's optional out pointers (r_data_type, r_type, ...) are a struct passed by reference: a callee sets only what
// Godot's sets, so a caller's initial values stay where Godot's would. Godot's ERR_FAIL_* engine-bug checks return the
// same value without printing. Nothing of these functions is left out.

namespace Codalus.GDScript.Shaders;

internal sealed partial class ShaderLanguage
{
    private struct IdentifierResult
    {
        public DataType DataType;
        public IdentifierType Type;
        public bool IsConst;
        public int ArraySize;
        public string StructName;
        public List<Scalar>? ConstantValues;

        public static IdentifierResult Create() => new() { DataType = DataType.Void, Type = IdentifierType.Max, StructName = "" };
    }

    private void ParseUsedIdentifier(string identifier, IdentifierType type, string function)
    {
        switch (type)
        {
            case IdentifierType.Constant:
                if (HasWarning(ShaderWarning.UnusedConstantFlag) && _usedConstants.TryGetValue(identifier, out var constant))
                {
                    constant.Used = true;
                }
                break;
            case IdentifierType.Varying:
                if (HasWarning(ShaderWarning.UnusedVaryingFlag) && _usedVaryings.TryGetValue(identifier, out var varying))
                {
                    if (Shader.Varyings[identifier].Stage == VaryingStage.Unknown)
                    {
                        varying.Used = true;
                    }
                }
                break;
            case IdentifierType.Uniform:
                if (HasWarning(ShaderWarning.UnusedUniformFlag) && _usedUniforms.TryGetValue(identifier, out var uniform))
                {
                    uniform.Used = true;
                }
                break;
            case IdentifierType.Function:
                if (HasWarning(ShaderWarning.UnusedFunctionFlag) && _usedFunctions.TryGetValue(identifier, out var func))
                {
                    func.Used = true;
                }
                break;
            case IdentifierType.LocalVar:
                if (HasWarning(ShaderWarning.UnusedLocalVariableFlag) && _usedLocalVars.TryGetValue(function, out var locals) && locals.TryGetValue(identifier, out var local))
                {
                    local.Used = true;
                }
                break;
        }
    }

    private bool FindIdentifier(BlockNode? block, bool allowReassign, FunctionInfo functionInfo, string identifier, ref IdentifierResult r, bool wantConstantValues = false)
    {
        if (_isShaderInc)
        {
            for (var i = 0; i < (int)ShaderMode.Max; i++)
            {
                foreach (var e in ShaderTypes.Singleton.GetFunctions((ShaderMode)i))
                {
                    if ((_currentFunction == e.Key || e.Key == "global" || e.Key == "constants") && e.Value.BuiltIns.TryGetValue(identifier, out var builtIn))
                    {
                        r.DataType = builtIn.Type;
                        r.IsConst = builtIn.Constant;
                        r.Type = IdentifierType.BuiltinVar;
                        return true;
                    }
                }
            }
        }
        else
        {
            if (functionInfo.BuiltIns.TryGetValue(identifier, out var builtIn))
            {
                r.DataType = builtIn.Type;
                r.IsConst = builtIn.Constant;
                if (wantConstantValues)
                {
                    r.ConstantValues = builtIn.Values;
                }
                r.Type = IdentifierType.BuiltinVar;
                return true;
            }
        }

        if (functionInfo.StageFunctions.TryGetValue(identifier, out var stageFunction))
        {
            r.DataType = stageFunction.ReturnType;
            r.IsConst = true;
            r.Type = IdentifierType.Function;
            return true;
        }

        FunctionNode? function = null;

        while (block != null)
        {
            if (block.Variables.TryGetValue(identifier, out var variable))
            {
                r.DataType = variable.Type;
                r.IsConst = variable.IsConst;
                r.ArraySize = variable.ArraySize;
                r.StructName = variable.StructName;
                if (wantConstantValues && variable.Values.Count > 0)
                {
                    r.ConstantValues = variable.Values;
                }
                r.Type = IdentifierType.LocalVar;
                return true;
            }

            if (block.ParentFunction != null)
            {
                function = block.ParentFunction;
                break;
            }
            else
            {
                if (allowReassign)
                {
                    break;
                }
                if (block.ParentBlock == null)
                {
                    return false;
                }
                block = block.ParentBlock;
            }
        }

        if (function != null)
        {
            foreach (var argument in function.Arguments)
            {
                if (argument.Name == identifier)
                {
                    r.DataType = argument.Type;
                    r.StructName = argument.StructName;
                    r.ArraySize = argument.ArraySize;
                    r.IsConst = argument.IsConst;
                    r.Type = IdentifierType.FunctionArgument;
                    return true;
                }
            }
        }

        if (Shader.Varyings.TryGetValue(identifier, out var shaderVarying))
        {
            r.DataType = shaderVarying.Type;
            r.ArraySize = shaderVarying.ArraySize;
            r.Type = IdentifierType.Varying;
            return true;
        }

        if (Shader.Uniforms.TryGetValue(identifier, out var shaderUniform))
        {
            r.DataType = shaderUniform.Type;
            r.ArraySize = shaderUniform.ArraySize;
            r.Type = IdentifierType.Uniform;
            return true;
        }

        if (Shader.Constants.TryGetValue(identifier, out var shaderConstant))
        {
            r.IsConst = true;
            r.DataType = shaderConstant.Type;
            r.ArraySize = shaderConstant.ArraySize;
            r.StructName = shaderConstant.StructName;
            if (wantConstantValues && shaderConstant.Initializer != null)
            {
                var values = GetNodeValues(block, functionInfo, shaderConstant.Initializer);
                if (values.Count > 0)
                {
                    r.ConstantValues = values;
                }
            }
            r.Type = IdentifierType.Constant;
            return true;
        }

        foreach (var vfunction in Shader.Vfunctions)
        {
            if (!vfunction.Callable)
            {
                continue;
            }

            if (vfunction.Name == identifier)
            {
                r.DataType = vfunction.Function!.ReturnType;
                r.ArraySize = vfunction.Function.ReturnArraySize;
                r.Type = IdentifierType.Function;
                return true;
            }
        }

        return false;
    }

    private static bool AcceptsNoArrays(OperatorNode op, int count)
    {
        for (var i = 0; i < count; i++)
        {
            if (!op.Arguments[i].IsIndexed() && op.Arguments[i].GetArraySize() > 0)
            {
                return false;
            }
        }
        return true;
    }

    private bool ValidateOperator(BlockNode? block, FunctionInfo functionInfo, OperatorNode op, out DataType rRetType, out int rRetSize, out string rRetStructName)
    {
        var valid = false;
        var retType = DataType.Void;
        var retSize = 0;
        var retStructName = "";

        switch (op.Op)
        {
            case Operator.Equal:
            case Operator.NotEqual:
            {
                if (!AcceptsNoArrays(op, 2))
                {
                    break; // Don't accept arrays.
                }

                var na = op.Arguments[0].GetDatatype();
                var nb = op.Arguments[1].GetDatatype();
                valid = na == nb;
                retType = DataType.Bool;
                break;
            }
            case Operator.Less:
            case Operator.LessEqual:
            case Operator.Greater:
            case Operator.GreaterEqual:
            {
                if (!AcceptsNoArrays(op, 2))
                {
                    break; // Don't accept arrays.
                }

                var na = op.Arguments[0].GetDatatype();
                var nb = op.Arguments[1].GetDatatype();

                valid = na == nb && (na == DataType.Uint || na == DataType.Int || na == DataType.Float);
                retType = DataType.Bool;
                break;
            }
            case Operator.And:
            case Operator.Or:
            {
                if (!AcceptsNoArrays(op, 2))
                {
                    break; // Don't accept arrays.
                }

                var na = op.Arguments[0].GetDatatype();
                var nb = op.Arguments[1].GetDatatype();

                valid = na == nb && na == DataType.Bool;
                retType = DataType.Bool;
                break;
            }
            case Operator.Not:
            {
                if (!AcceptsNoArrays(op, 1))
                {
                    break; // Don't accept arrays.
                }

                var na = op.Arguments[0].GetDatatype();
                valid = na == DataType.Bool;
                retType = DataType.Bool;
                break;
            }
            case Operator.Increment:
            case Operator.Decrement:
            case Operator.PostIncrement:
            case Operator.PostDecrement:
            case Operator.Negate:
            {
                if (!AcceptsNoArrays(op, 1))
                {
                    break; // Don't accept arrays.
                }

                var na = op.Arguments[0].GetDatatype();
                valid = na > DataType.Bvec4 && na < DataType.Mat2;
                retType = na;
                break;
            }
            case Operator.Add:
            case Operator.Sub:
            case Operator.Mul:
            case Operator.Div:
            {
                if (!AcceptsNoArrays(op, 2))
                {
                    break; // Don't accept arrays.
                }

                var na = op.Arguments[0].GetDatatype();
                var nb = op.Arguments[1].GetDatatype();

                if (na > nb)
                {
                    // Make things easier.
                    (na, nb) = (nb, na);
                }

                if (na == nb)
                {
                    valid = na > DataType.Bvec4 && na <= DataType.Mat4;
                    retType = na;
                }
                else if (na == DataType.Int && nb is DataType.Ivec2 or DataType.Ivec3 or DataType.Ivec4)
                {
                    valid = true;
                    retType = nb;
                }
                else if (na == DataType.Uint && nb is DataType.Uvec2 or DataType.Uvec3 or DataType.Uvec4)
                {
                    valid = true;
                    retType = nb;
                }
                else if (na == DataType.Float && nb is DataType.Vec2 or DataType.Vec3 or DataType.Vec4 or DataType.Mat2 or DataType.Mat3 or DataType.Mat4)
                {
                    valid = true;
                    retType = nb;
                }
                else if (op.Op == Operator.Mul && na == DataType.Vec2 && nb == DataType.Mat2)
                {
                    valid = true;
                    retType = DataType.Vec2;
                }
                else if (op.Op == Operator.Mul && na == DataType.Vec3 && nb == DataType.Mat3)
                {
                    valid = true;
                    retType = DataType.Vec3;
                }
                else if (op.Op == Operator.Mul && na == DataType.Vec4 && nb == DataType.Mat4)
                {
                    valid = true;
                    retType = DataType.Vec4;
                }
                break;
            }
            case Operator.AssignMod:
            case Operator.Mod:
            case Operator.AssignShiftLeft:
            case Operator.AssignShiftRight:
            case Operator.ShiftLeft:
            case Operator.ShiftRight:
            {
                // The operator modulus (%) operates on signed or unsigned integers or integer vectors. The operand
                // types must both be signed or both be unsigned. The operands cannot be vectors of differing size. If
                // one operand is a scalar and the other vector, then the scalar is applied component-wise to the
                // vector, resulting in the same type as the vector. If both are vectors of the same size, the result
                // is computed component-wise. (Godot's shifts have the same table.)
                if (!AcceptsNoArrays(op, 2))
                {
                    break; // Don't accept arrays.
                }

                var na = op.Arguments[0].GetDatatype();
                var nb = op.Arguments[1].GetDatatype();
                valid = IntegerOperands(na, nb, out retType);
                break;
            }
            case Operator.Assign:
            {
                var sa = 0;
                var sb = 0;
                if (!op.Arguments[0].IsIndexed())
                {
                    sa = op.Arguments[0].GetArraySize();
                }
                if (!op.Arguments[1].IsIndexed())
                {
                    sb = op.Arguments[1].GetArraySize();
                }
                if (sa != sb)
                {
                    break; // Don't accept arrays if their sizes are not equal.
                }

                var na = op.Arguments[0].GetDatatype();
                var nb = op.Arguments[1].GetDatatype();
                if (na == DataType.Struct || nb == DataType.Struct)
                {
                    valid = op.Arguments[0].GetDatatypeName() == op.Arguments[1].GetDatatypeName();
                }
                else
                {
                    valid = na == nb;
                }
                retType = na;
                retSize = sa;
                break;
            }
            case Operator.AssignAdd:
            case Operator.AssignSub:
            case Operator.AssignMul:
            case Operator.AssignDiv:
            {
                var sa = 0;
                var sb = 0;
                if (!op.Arguments[0].IsIndexed())
                {
                    sa = op.Arguments[0].GetArraySize();
                }
                if (!op.Arguments[1].IsIndexed())
                {
                    sb = op.Arguments[1].GetArraySize();
                }
                if (sa > 0 || sb > 0)
                {
                    break; // Don't accept arrays.
                }

                var na = op.Arguments[0].GetDatatype();
                var nb = op.Arguments[1].GetDatatype();

                if (na == nb)
                {
                    valid = na > DataType.Bvec4 && na <= DataType.Mat4;
                    retType = na;
                }
                else if ((na is DataType.Ivec2 or DataType.Ivec3 or DataType.Ivec4 && nb == DataType.Int)
                    || (na is DataType.Uvec2 or DataType.Uvec3 or DataType.Uvec4 && nb == DataType.Uint)
                    || (na is DataType.Vec2 or DataType.Vec3 or DataType.Vec4 or DataType.Mat2 or DataType.Mat3 or DataType.Mat4 && nb == DataType.Float))
                {
                    valid = true;
                    retType = na;
                }
                else if (op.Op == Operator.AssignMul && na == DataType.Vec2 && nb == DataType.Mat2)
                {
                    valid = true;
                    retType = DataType.Vec2;
                }
                else if (op.Op == Operator.AssignMul && na == DataType.Vec3 && nb == DataType.Mat3)
                {
                    valid = true;
                    retType = DataType.Vec3;
                }
                else if (op.Op == Operator.AssignMul && na == DataType.Vec4 && nb == DataType.Mat4)
                {
                    valid = true;
                    retType = DataType.Vec4;
                }
                break;
            }
            case Operator.AssignBitAnd:
            case Operator.AssignBitOr:
            case Operator.AssignBitXor:
            case Operator.BitAnd:
            case Operator.BitOr:
            case Operator.BitXor:
            {
                // The bitwise operators and (&), exclusive-or (^), and inclusive-or (|). The operands must be of type
                // signed or unsigned integers or integer vectors. The operands cannot be vectors of differing size. If
                // one operand is a scalar and the other a vector, the scalar is applied component-wise to the vector,
                // resulting in the same type as the vector. The fundamental types of the operands (signed or unsigned)
                // must match.
                var sa = 0;
                var sb = 0;
                if (!op.Arguments[0].IsIndexed())
                {
                    sa = op.Arguments[0].GetArraySize();
                }
                if (!op.Arguments[1].IsIndexed())
                {
                    sb = op.Arguments[1].GetArraySize();
                }
                if (sa > 0 || sb > 0)
                {
                    break; // Don't accept arrays.
                }

                var na = op.Arguments[0].GetDatatype();
                var nb = op.Arguments[1].GetDatatype();

                if (na > nb && op.Op >= Operator.BitAnd)
                {
                    // Can swap for non assign.
                    (na, nb) = (nb, na);
                }

                valid = IntegerOperands(na, nb, out retType);
                break;
            }
            case Operator.BitInvert:
            {
                // Unaries.
                if (!AcceptsNoArrays(op, 1))
                {
                    break; // Don't accept arrays.
                }

                var na = op.Arguments[0].GetDatatype();
                valid = na >= DataType.Int && na < DataType.Float;
                retType = na;
                break;
            }
            case Operator.SelectIf:
            {
                var sa = 0;
                var sb = 0;
                if (!op.Arguments[1].IsIndexed())
                {
                    sa = op.Arguments[1].GetArraySize();
                }
                if (!op.Arguments[2].IsIndexed())
                {
                    sb = op.Arguments[2].GetArraySize();
                }
                if (sa != sb)
                {
                    break; // Don't accept arrays if their sizes are not equal.
                }

                var na = op.Arguments[0].GetDatatype();
                var nb = op.Arguments[1].GetDatatype();
                var nc = op.Arguments[2].GetDatatype();

                var isSame = false;
                if (nb == nc)
                {
                    isSame = true;

                    if (nb == DataType.Struct)
                    {
                        var tb = op.Arguments[1].GetDatatypeName();
                        var tc = op.Arguments[2].GetDatatypeName();

                        if (tb != tc)
                        {
                            break;
                        }

                        retStructName = tb;
                    }
                }

                valid = na == DataType.Bool && isSame && !IsSamplerType(nb);
                retType = nb;
                retSize = sa;
                break;
            }
            default:
                rRetType = retType;
                rRetSize = retSize;
                rRetStructName = retStructName;
                return false;
        }

        rRetType = retType;
        rRetSize = retSize;
        rRetStructName = retStructName;

        if (valid)
        {
            if (op.Arguments[0].GetDatatype() == DataType.Struct)
            {
                return true; // Only applies on ==/!= operators for structs.
            }

            if (block == null || block.UseOpEval)
            {
                // Need to be placed here and not in the `_reduce_expression` because otherwise expressions like `1 + 2 / 2` will not work correctly.
                valid = EvalOperator(block, functionInfo, op);
            }
        }

        return valid;
    }

    // The integer table Godot repeats for %, <<, >>, &, | and ^.
    private static bool IntegerOperands(DataType na, DataType nb, out DataType retType)
    {
        retType = DataType.Void;
        if (na == DataType.Int && nb == DataType.Int)
        {
            retType = DataType.Int;
        }
        else if (na is DataType.Ivec2 or DataType.Ivec3 or DataType.Ivec4 && (nb == DataType.Int || nb == na))
        {
            retType = na;
        }
        else if (na == DataType.Uint && nb == DataType.Uint)
        {
            retType = DataType.Uint;
        }
        else if (na is DataType.Uvec2 or DataType.Uvec3 or DataType.Uvec4 && (nb == DataType.Uint || nb == na))
        {
            retType = na;
        }
        else
        {
            return false;
        }
        return true;
    }

    private List<Scalar> GetNodeValues(BlockNode? block, FunctionInfo functionInfo, Node node)
    {
        List<Scalar> result = [];

        switch (node.Type)
        {
            case NodeType.Variable:
            {
                var r = IdentifierResult.Create();
                FindIdentifier(block, false, functionInfo, ((VariableNode)node).Name, ref r, true);
                if (r.ConstantValues != null)
                {
                    result = r.ConstantValues;
                }
                break;
            }
            default:
                result = node.GetValues();
                break;
        }

        return result;
    }

    private bool EvalOperator(BlockNode? block, FunctionInfo functionInfo, OperatorNode op)
    {
        var isValid = true;

        switch (op.Op)
        {
            case Operator.Equal:
            case Operator.NotEqual:
            case Operator.Less:
            case Operator.LessEqual:
            case Operator.Greater:
            case Operator.GreaterEqual:
            case Operator.And:
            case Operator.Or:
            case Operator.Add:
            case Operator.Sub:
            case Operator.Mul:
            case Operator.Div:
            case Operator.Mod:
            case Operator.ShiftLeft:
            case Operator.ShiftRight:
            case Operator.BitAnd:
            case Operator.BitOr:
            case Operator.BitXor:
            {
                var a = op.Arguments[0].GetDatatype();
                var b = op.Arguments[1].GetDatatype();

                var isOpVecTransform = false;
                if (op.Op == Operator.Mul)
                {
                    var ta = a;
                    var tb = b;

                    if (ta > tb)
                    {
                        (ta, tb) = (tb, ta);
                    }
                    if ((ta == DataType.Vec2 && tb == DataType.Mat2) || (ta == DataType.Vec3 && tb == DataType.Mat3) || (ta == DataType.Vec4 && tb == DataType.Mat4))
                    {
                        isOpVecTransform = true;
                    }
                }

                var va = GetNodeValues(block, functionInfo, op.Arguments[0]);
                var vb = GetNodeValues(block, functionInfo, op.Arguments[1]);

                if (isOpVecTransform)
                {
                    op.Values = EvalVectorTransform(va, vb, a, b, op.GetDatatype());
                }
                else
                {
                    op.Values = EvalVector(va, vb, a, b, op.GetDatatype(), op.Op, ref isValid);
                }
                break;
            }
            case Operator.Not:
            case Operator.Negate:
            case Operator.BitInvert:
                op.Values = EvalUnaryVector(GetNodeValues(block, functionInfo, op.Arguments[0]), op.GetDatatype(), op.Op);
                break;
        }

        return isValid;
    }

    private static Scalar EvalUnaryScalar(Scalar a, Operator op, DataType retType)
    {
        var scalar = default(Scalar);

        switch (op)
        {
            case Operator.Not:
                scalar.Boolean = !a.Boolean;
                break;
            case Operator.Negate:
                if (retType >= DataType.Int && retType <= DataType.Ivec4)
                {
                    scalar.Sint = unchecked(-a.Sint);
                }
                else if (retType >= DataType.Uint && retType <= DataType.Uvec4)
                {
                    // Intentionally wrap the unsigned int value, because GLSL does.
                    scalar.Uint = unchecked(0 - a.Uint);
                }
                else
                {
                    // Float types. (Godot negates the result's own value here, not a's.)
                    scalar.Real = -scalar.Real;
                }
                break;
            case Operator.BitInvert:
                if (retType >= DataType.Int && retType <= DataType.Ivec4)
                {
                    scalar.Sint = ~a.Sint;
                }
                else
                {
                    // Uint types.
                    scalar.Uint = ~a.Uint;
                }
                break;
        }

        return scalar;
    }

    private Scalar EvalScalar(Scalar a, Scalar b, Operator op, DataType retType, ref bool isValid)
    {
        var scalar = default(Scalar);
        var isInt = retType >= DataType.Int && retType <= DataType.Ivec4;
        var isUint = retType >= DataType.Uint && retType <= DataType.Uvec4;

        unchecked
        {
            switch (op)
            {
                case Operator.Equal:
                    scalar.Boolean = a.Boolean == b.Boolean;
                    break;
                case Operator.NotEqual:
                    scalar.Boolean = a.Boolean != b.Boolean;
                    break;
                case Operator.Less:
                    scalar.Boolean = retType == DataType.Int ? a.Sint < b.Sint : retType == DataType.Uint ? a.Uint < b.Uint : a.Real < b.Real;
                    break;
                case Operator.LessEqual:
                    scalar.Boolean = retType == DataType.Int ? a.Sint <= b.Sint : retType == DataType.Uint ? a.Uint <= b.Uint : a.Real <= b.Real;
                    break;
                case Operator.Greater:
                    scalar.Boolean = retType == DataType.Int ? a.Sint > b.Sint : retType == DataType.Uint ? a.Uint > b.Uint : a.Real > b.Real;
                    break;
                case Operator.GreaterEqual:
                    scalar.Boolean = retType == DataType.Int ? a.Sint >= b.Sint : retType == DataType.Uint ? a.Uint >= b.Uint : a.Real >= b.Real;
                    break;
                case Operator.And:
                    scalar.Boolean = a.Boolean && b.Boolean;
                    break;
                case Operator.Or:
                    scalar.Boolean = a.Boolean || b.Boolean;
                    break;
                case Operator.Add:
                    if (isInt)
                    {
                        scalar.Sint = a.Sint + b.Sint;
                    }
                    else if (isUint)
                    {
                        scalar.Uint = a.Uint + b.Uint;
                    }
                    else
                    {
                        // Float + matrix types.
                        scalar.Real = a.Real + b.Real;
                    }
                    break;
                case Operator.Sub:
                    if (isInt)
                    {
                        scalar.Sint = a.Sint - b.Sint;
                    }
                    else if (isUint)
                    {
                        scalar.Uint = a.Uint - b.Uint;
                    }
                    else
                    {
                        scalar.Real = a.Real - b.Real;
                    }
                    break;
                case Operator.Mul:
                    if (isInt)
                    {
                        scalar.Sint = a.Sint * b.Sint;
                    }
                    else if (isUint)
                    {
                        scalar.Uint = a.Uint * b.Uint;
                    }
                    else
                    {
                        scalar.Real = a.Real * b.Real;
                    }
                    break;
                case Operator.Div:
                    if (isInt)
                    {
                        if (b.Sint == 0)
                        {
                            SetError("Division by zero error.");
                            isValid = false;
                            break;
                        }
                        scalar.Sint = a.Sint == int.MinValue && b.Sint == -1 ? int.MinValue : a.Sint / b.Sint;
                    }
                    else if (retType == DataType.Uint)
                    {
                        if (b.Uint == 0U)
                        {
                            SetError("Division by zero error.");
                            isValid = false;
                            break;
                        }
                        scalar.Uint = a.Uint / b.Uint;
                    }
                    else
                    {
                        // Float + matrix types (and, as in Godot, uvec types).
                        scalar.Real = a.Real / b.Real;
                    }
                    break;
                case Operator.Mod:
                    if (isInt)
                    {
                        if (b.Sint == 0)
                        {
                            SetError("Modulo by zero error.");
                            isValid = false;
                            break;
                        }
                        scalar.Sint = b.Sint == -1 ? 0 : a.Sint % b.Sint;
                    }
                    else
                    {
                        // Uint types.
                        if (b.Uint == 0U)
                        {
                            SetError("Modulo by zero error.");
                            isValid = false;
                            break;
                        }
                        scalar.Uint = a.Uint % b.Uint;
                    }
                    break;
                case Operator.ShiftLeft:
                    if (isInt)
                    {
                        scalar.Sint = a.Sint << b.Sint;
                    }
                    else
                    {
                        scalar.Uint = a.Uint << (int)b.Uint;
                    }
                    break;
                case Operator.ShiftRight:
                    if (isInt)
                    {
                        scalar.Sint = a.Sint >> b.Sint;
                    }
                    else
                    {
                        scalar.Uint = a.Uint >> (int)b.Uint;
                    }
                    break;
                case Operator.BitAnd:
                    if (isInt)
                    {
                        scalar.Sint = a.Sint & b.Sint;
                    }
                    else
                    {
                        scalar.Uint = a.Uint & b.Uint;
                    }
                    break;
                case Operator.BitOr:
                    if (isInt)
                    {
                        scalar.Sint = a.Sint | b.Sint;
                    }
                    else
                    {
                        scalar.Uint = a.Uint | b.Uint;
                    }
                    break;
                case Operator.BitXor:
                    if (isInt)
                    {
                        scalar.Sint = a.Sint ^ b.Sint;
                    }
                    else
                    {
                        scalar.Uint = a.Uint ^ b.Uint;
                    }
                    break;
            }
        }

        return scalar;
    }

    private static List<Scalar> EvalUnaryVector(List<Scalar> va, DataType retType, Operator op)
    {
        var size = (int)GetDatatypeComponentCount(retType);
        // Godot compares the value count with the type's enum value here, so only bool types fold.
        if (va.Count != (int)retType)
        {
            return []; // Non-evaluable values should not be parsed further.
        }
        var value = new List<Scalar>(size);
        for (var i = 0; i < size; i++)
        {
            value.Add(EvalUnaryScalar(va[i], op, retType));
        }
        return value;
    }

    private List<Scalar> EvalVector(List<Scalar> va, List<Scalar> vb, DataType leftType, DataType rightType, DataType retType, Operator op, ref bool isValid)
    {
        var leftSize = (int)GetDatatypeComponentCount(leftType);
        var rightSize = (int)GetDatatypeComponentCount(rightType);

        if (va.Count != leftSize || vb.Count != rightSize)
        {
            return []; // Non-evaluable values should not be parsed further.
        }

        var retSize = (int)GetDatatypeComponentCount(retType);
        var value = new List<Scalar>(retSize);
        for (var i = 0; i < retSize; i++)
        {
            value.Add(EvalScalar(va[Math.Min(i, leftSize - 1)], vb[Math.Min(i, rightSize - 1)], op, retType, ref isValid));
            if (!isValid)
            {
                while (value.Count < retSize)
                {
                    value.Add(default);
                }
                return value;
            }
        }
        return value;
    }

    private static List<Scalar> EvalVectorTransform(List<Scalar> va, List<Scalar> vb, DataType leftType, DataType rightType, DataType retType)
    {
        var leftSize = (int)GetDatatypeComponentCount(leftType);
        var rightSize = (int)GetDatatypeComponentCount(rightType);

        if (va.Count != leftSize || vb.Count != rightSize)
        {
            return []; // Non-evaluable values should not be parsed further.
        }

        var retSize = (int)GetDatatypeComponentCount(retType);
        var w = new Scalar[retSize];
        switch (retType)
        {
            case DataType.Vec2:
                if (leftSize == 2)
                {
                    // v * m
                    float x = va[0].Real, y = va[1].Real;
                    w[0].Real = (vb[0].Real * x) + (vb[1].Real * y);
                    w[1].Real = (vb[2].Real * x) + (vb[3].Real * y);
                }
                else
                {
                    // m * v
                    float x = vb[0].Real, y = vb[1].Real;
                    w[0].Real = (va[0].Real * x) + (va[2].Real * y);
                    w[1].Real = (va[1].Real * x) + (va[3].Real * y);
                }
                break;
            case DataType.Vec3:
                if (leftSize == 3)
                {
                    float x = va[0].Real, y = va[1].Real, z = va[2].Real;
                    w[0].Real = (vb[0].Real * x) + (vb[1].Real * y) + (vb[2].Real * z);
                    w[1].Real = (vb[3].Real * x) + (vb[4].Real * y) + (vb[5].Real * z);
                    w[2].Real = (vb[6].Real * x) + (vb[7].Real * y) + (vb[8].Real * z);
                }
                else
                {
                    float x = vb[0].Real, y = vb[1].Real, z = vb[2].Real;
                    w[0].Real = (va[0].Real * x) + (va[3].Real * y) + (va[6].Real * z);
                    w[1].Real = (va[1].Real * x) + (va[4].Real * y) + (va[7].Real * z);
                    w[2].Real = (va[2].Real * x) + (va[5].Real * y) + (va[8].Real * z);
                }
                break;
            case DataType.Vec4:
                if (leftSize == 4)
                {
                    float x = va[0].Real, y = va[1].Real, z = va[2].Real, ww = va[3].Real;
                    w[0].Real = (vb[0].Real * x) + (vb[1].Real * y) + (vb[2].Real * z) + (vb[3].Real * ww);
                    w[1].Real = (vb[4].Real * x) + (vb[5].Real * y) + (vb[6].Real * z) + (vb[7].Real * ww);
                    w[2].Real = (vb[8].Real * x) + (vb[9].Real * y) + (vb[10].Real * z) + (vb[11].Real * ww);
                    w[3].Real = (vb[12].Real * x) + (vb[13].Real * y) + (vb[14].Real * z) + (vb[15].Real * ww);
                }
                else
                {
                    float x = vb[0].Real, y = vb[1].Real, z = vb[2].Real, ww = vb[3].Real;
                    w[0].Real = (va[0].Real * x) + (va[4].Real * y) + (va[8].Real * z) + (va[12].Real * ww);
                    w[1].Real = (va[1].Real * x) + (va[5].Real * y) + (va[9].Real * z) + (va[13].Real * ww);
                    w[2].Real = (va[2].Real * x) + (va[6].Real * y) + (va[10].Real * z) + (va[14].Real * ww);
                    w[3].Real = (va[3].Real * x) + (va[7].Real * y) + (va[11].Real * z) + (va[15].Real * ww);
                }
                break;
        }

        return [.. w];
    }

    private sealed class OverloadErrorInfo
    {
        public string ArgList = "";
        public int Index;
        public string FuncArgName = "";
        public string ArgName = "";
    }

    private static string TypeNameWithArray(DataType type, string structName, int arraySize)
    {
        var name = type == DataType.Struct ? structName : GetDatatypeName(type);
        if (arraySize > 0)
        {
            name += "[" + Itos(arraySize) + "]";
        }
        return name;
    }

    private bool ValidateFunctionCall(BlockNode? block, FunctionInfo functionInfo, OperatorNode func, out DataType rRetType, out string rRetTypeStr, out bool rIsCustomFunction)
    {
        rRetType = DataType.Void;
        rRetTypeStr = "";
        rIsCustomFunction = false;

        if (func.Op != Operator.Call && func.Op != Operator.Construct)
        {
            return false;
        }

        List<DataType> args = [];
        List<string> args2 = [];
        List<int> args3 = [];

        if (func.Arguments[0].Type != NodeType.Variable)
        {
            return false;
        }

        var name = ((VariableNode)func.Arguments[0]).Name;
        var rname = ((VariableNode)func.Arguments[0]).Rname;

        for (var i = 1; i < func.Arguments.Count; i++)
        {
            args.Add(func.Arguments[i].GetDatatype());
            args2.Add(func.Arguments[i].GetDatatypeName());
            args3.Add(func.Arguments[i].GetArraySize());
        }

        var argcount = args.Count;

        if (_stages != null)
        {
            // Stage functions can be used in custom functions as well, that why need to check them all.
            foreach (var e in _stages)
            {
                if (e.Value.StageFunctions.TryGetValue(name, out var sf))
                {
                    // Stage-based function.
                    if (argcount != sf.Arguments.Count)
                    {
                        SetError(Vformat("Invalid number of arguments when calling stage function '%s', which expects %d argument(s).", name, sf.Arguments.Count));
                        return false;
                    }
                    // Validate arguments.
                    for (var i = 0; i < argcount; i++)
                    {
                        if (args[i] != sf.Arguments[i].Type)
                        {
                            SetError(Vformat("Invalid argument type when calling stage function '%s', type expected is '%s'.", name, GetDatatypeName(sf.Arguments[i].Type)));
                            return false;
                        }
                    }

                    rRetType = sf.ReturnType;
                    rRetTypeStr = "";
                    return true;
                }
            }
        }

        var failedBuiltin = false;
        var unsupportedBuiltin = false;
        var builtinIdx = 0;

        if (argcount <= 4)
        {
            // Test builtins.
            var idx = 0;
            var fullMatchIndex = 0;

            for (; idx < BuiltinFuncDefs.Length; idx++)
            {
                var def = BuiltinFuncDefs[idx];
                if (_completionClass != def.Tag)
                {
                    continue;
                }

                if (name == def.Name)
                {
                    var fail = false;

                    for (var i = 0; i < argcount; i++)
                    {
                        if (args[i] != def.Args[i])
                        {
                            fail = true;
                            break;
                        }
                    }

                    if (!fail)
                    {
                        // Full match.
                        fullMatchIndex = idx;
                        break;
                    }
                }
            }
            idx = fullMatchIndex;

            for (; idx < BuiltinFuncDefs.Length; idx++)
            {
                var def = BuiltinFuncDefs[idx];
                if (_completionClass != def.Tag)
                {
                    continue;
                }

                if (name != def.Name)
                {
                    continue;
                }

                failedBuiltin = true;
                var fail = false;
                for (var i = 0; i < argcount; i++)
                {
                    if (func.Arguments[i + 1].Type == NodeType.Array)
                    {
                        var anode = (ArrayNode)func.Arguments[i + 1];
                        if (anode.CallExpression == null && !anode.IsIndexed())
                        {
                            fail = true;
                            break;
                        }
                    }

                    var converted = false;
                    if (GetScalarType(args[i]) == args[i])
                    {
                        if (func.Arguments[i + 1].Type == NodeType.Constant)
                        {
                            if (ConvertConstant((ConstantNode)func.Arguments[i + 1], def.Args[i], null, IsBuiltinVecConstructor(name)))
                            {
                                converted = true;
                            }
                        }
                        else if (func.Arguments[i + 1].Type == NodeType.Operator)
                        {
                            if (ConvertOperator((OperatorNode)func.Arguments[i + 1], def.Args[i], null, IsBuiltinVecConstructor(name)))
                            {
                                converted = true;
                            }
                        }
                    }
                    if (!converted && args[i] != def.Args[i])
                    {
                        fail = true;
                        break;
                    }
                }

                if (!fail)
                {
                    if (IsLowEnd)
                    {
                        if (def.HighEnd)
                        {
                            fail = true;
                            unsupportedBuiltin = true;
                            builtinIdx = idx;
                        }
                    }
                }

                if (!fail && argcount < 4 && def.Args[argcount] != DataType.Void)
                {
                    fail = true; // Make sure the number of arguments matches.
                }

                if (fail)
                {
                    continue;
                }

                foreach (var constArgs in BuiltinFuncConstArgsTable)
                {
                    if (name == constArgs.Name)
                    {
                        var arg = constArgs.Arg + 1;
                        if (func.Arguments.Count <= arg)
                        {
                            break;
                        }

                        var min = constArgs.Min;
                        var max = constArgs.Max;

                        var error = false;
                        var values = GetNodeValues(block, functionInfo, func.Arguments[arg]);
                        if (func.Arguments[arg].GetDatatype() == DataType.Int && values.Count > 0)
                        {
                            if (values[0].Sint < min || values[0].Sint > max)
                            {
                                error = true;
                            }
                        }
                        else
                        {
                            error = true;
                        }

                        if (error)
                        {
                            SetError(Vformat("Expected integer constant within [%d..%d] range.", min, max));
                            return false;
                        }
                    }
                }

                // Make sure it's not an out argument used in the wrong way.
                foreach (var outArgs in BuiltinFuncOutArgsTable)
                {
                    if (name != outArgs.Name)
                    {
                        continue;
                    }
                    for (var arg = 0; arg < BuiltinFuncOutArgs.MaxArgs; arg++)
                    {
                        var argIdx = outArgs.Arguments[arg];
                        if (argIdx == -1)
                        {
                            break;
                        }
                        if (argIdx >= argcount)
                        {
                            continue;
                        }
                        var argNode = func.Arguments[argIdx + 1];
                        if (argNode.Type != NodeType.Variable && argNode.Type != NodeType.Member && argNode.Type != NodeType.Array)
                        {
                            SetError(Vformat("Argument %d of function '%s' is not a variable, array, or member.", argIdx + 1, name));
                            return false;
                        }

                        if (argNode.Type == NodeType.Array)
                        {
                            if (((ArrayNode)argNode).IsConst)
                            {
                                fail = true;
                            }
                        }
                        else if (argNode.Type == NodeType.Member)
                        {
                            if (((MemberNode)argNode).BasetypeConst)
                            {
                                fail = true;
                            }
                        }
                        else
                        {
                            // TYPE_VARIABLE
                            var vn = (VariableNode)argNode;
                            if (vn.IsConst)
                            {
                                fail = true;
                            }
                            else
                            {
                                var varname = vn.Name;
                                if (Shader.Uniforms.ContainsKey(varname))
                                {
                                    fail = true;
                                }
                                else
                                {
                                    if (Shader.Varyings.ContainsKey(varname))
                                    {
                                        SetError(Vformat("Varyings cannot be passed for the '%s' parameter.", "out"));
                                        return false;
                                    }
                                    if (functionInfo.BuiltIns.TryGetValue(varname, out var info))
                                    {
                                        if (info.Constant)
                                        {
                                            fail = true;
                                        }
                                    }
                                }
                            }
                        }
                        if (fail)
                        {
                            SetError(Vformat("A constant value cannot be passed for the '%s' parameter.", "out"));
                            return false;
                        }

                        string varName;
                        if (argNode.Type == NodeType.Array)
                        {
                            varName = ((ArrayNode)argNode).Name;
                        }
                        else if (argNode.Type == NodeType.Member)
                        {
                            var n = ((MemberNode)argNode).Owner!;
                            while (n.Type == NodeType.Member)
                            {
                                n = ((MemberNode)n).Owner!;
                            }
                            if (n.Type != NodeType.Variable && n.Type != NodeType.Array)
                            {
                                SetError(Vformat("Argument %d of function '%s' is not a variable, array, or member.", argIdx + 1, name));
                                return false;
                            }
                            varName = n.Type == NodeType.Variable ? ((VariableNode)n).Name : ((ArrayNode)n).Name;
                        }
                        else
                        {
                            // TYPE_VARIABLE
                            varName = ((VariableNode)argNode).Name;
                        }
                        var b = block;
                        var valid = false;
                        while (b != null)
                        {
                            if (b.Variables.ContainsKey(varName) || functionInfo.BuiltIns.ContainsKey(varName))
                            {
                                valid = true;
                                break;
                            }
                            if (b.ParentFunction != null)
                            {
                                foreach (var argument in b.ParentFunction.Arguments)
                                {
                                    if (argument.Name == varName)
                                    {
                                        valid = true;
                                        break;
                                    }
                                }
                            }
                            b = b.ParentBlock;
                        }

                        if (!valid)
                        {
                            SetError(Vformat("Argument %d of function '%s' can only take a local variable, array, or member.", argIdx + 1, name));
                            return false;
                        }
                    }
                }
                // Implicitly convert values if possible.
                for (var i = 0; i < argcount; i++)
                {
                    if (GetScalarType(args[i]) != args[i] || args[i] == def.Args[i] || func.Arguments[i + 1].Type != NodeType.Constant)
                    {
                        // Can't do implicit conversion here.
                        continue;
                    }

                    // This is an implicit conversion.
                    var constant = (ConstantNode)func.Arguments[i + 1];
                    var conversion = new ConstantNode { Datatype = def.Args[i], Start = constant.Start, End = constant.End };
                    var converted = new Scalar[1];
                    ConvertConstant(constant, def.Args[i], converted);
                    conversion.Values = [.. converted];
                    func.Arguments[i + 1] = conversion;
                }

                rRetType = def.Rettype;

                return true;
            }
        }

        if (unsupportedBuiltin)
        {
            var arglist = "";
            for (var i = 0; i < argcount; i++)
            {
                if (i > 0)
                {
                    arglist += ", ";
                }
                arglist += GetDatatypeName(BuiltinFuncDefs[builtinIdx].Args[i]);
            }

            SetError(Vformat("Built-in function \"%s(%s)\" is only supported on high-end platforms.", name, arglist));
            return false;
        }

        if (failedBuiltin)
        {
            var argList = "";
            for (var i = 0; i < argcount; i++)
            {
                if (i > 0)
                {
                    argList += ",";
                }
                argList += TypeNameWithArray(args[i], args2[i], args3[i]);
            }
            SetError(Vformat("Invalid arguments for the built-in function: \"%s(%s)\".", name, argList));
            return false;
        }

        // Try existing functions.

        var excludeFunction = "";
        var blk = block;

        while (blk != null)
        {
            if (blk.ParentFunction != null)
            {
                excludeFunction = blk.ParentFunction.Name;
            }
            blk = blk.ParentBlock;
        }

        if (name == excludeFunction)
        {
            SetError("Recursion is not allowed.");
            return false;
        }

        var lastArgCount = 0;
        var exists = false;
        var funcArgList = "";
        var overloadFail = false;
        List<OverloadErrorInfo> overloadErrors = [];

        foreach (var vfunction in Shader.Vfunctions)
        {
            if (rname != vfunction.Rname)
            {
                continue;
            }
            exists = true;

            if (!vfunction.Callable)
            {
                SetError(Vformat("Function '%s' can't be called from source code.", name));
                return false;
            }

            var pfunc = vfunction.Function!;
            funcArgList = "";
            for (var j = 0; j < pfunc.Arguments.Count; j++)
            {
                if (j > 0)
                {
                    funcArgList += ", ";
                }
                funcArgList += TypeNameWithArray(pfunc.Arguments[j].Type, pfunc.Arguments[j].StructName, pfunc.Arguments[j].ArraySize);
            }

            if (pfunc.Arguments.Count != args.Count)
            {
                lastArgCount = pfunc.Arguments.Count;
                continue;
            }

            var fail = false;
            _functionOverloadCount.TryGetValue(rname, out var overloadCount);
            _functionOverloadCount[rname] = overloadCount;
            var useConstantConversion = overloadCount == 0;

            for (var j = 0; j < args.Count; j++)
            {
                if (useConstantConversion && GetScalarType(args[j]) == args[j] && func.Arguments[j + 1].Type == NodeType.Constant && args3[j] == 0 && ConvertConstant((ConstantNode)func.Arguments[j + 1], pfunc.Arguments[j].Type))
                {
                    // All good, but it needs implicit conversion later.
                }
                else if (args[j] != pfunc.Arguments[j].Type || (args[j] == DataType.Struct && args2[j] != pfunc.Arguments[j].StructName) || args3[j] != pfunc.Arguments[j].ArraySize)
                {
                    fail = true;
                    overloadErrors.Add(new OverloadErrorInfo
                    {
                        ArgList = funcArgList,
                        Index = j + 1,
                        FuncArgName = TypeNameWithArray(pfunc.Arguments[j].Type, pfunc.Arguments[j].StructName, pfunc.Arguments[j].ArraySize),
                        ArgName = TypeNameWithArray(args[j], args2[j], args3[j]),
                    });
                    overloadFail = true;
                    break;
                }
                else
                {
                    overloadFail = false;
                }
            }

            if (!fail)
            {
                // Implicitly convert values if possible.
                for (var k = 0; k < args.Count; k++)
                {
                    if (GetScalarType(args[k]) != args[k] || args[k] == pfunc.Arguments[k].Type || func.Arguments[k + 1].Type != NodeType.Constant)
                    {
                        // Can't do implicit conversion here.
                        continue;
                    }

                    // This is an implicit conversion.
                    var constant = (ConstantNode)func.Arguments[k + 1];
                    var conversion = new ConstantNode { Datatype = pfunc.Arguments[k].Type, Start = constant.Start, End = constant.End };
                    var converted = new Scalar[1];
                    ConvertConstant(constant, pfunc.Arguments[k].Type, converted);
                    conversion.Values = [.. converted];
                    func.Arguments[k + 1] = conversion;
                }

                rRetType = pfunc.ReturnType;
                if (pfunc.ReturnType == DataType.Struct)
                {
                    rRetTypeStr = pfunc.ReturnStructName;
                }

                rIsCustomFunction = true;
                return true;
            }
        }
        if (overloadFail)
        {
            string errStr;
            if (overloadErrors.Count == 1)
            {
                var errInfo = overloadErrors[0];
                errStr = Vformat("No matching function for \"%s(%s)\" call: argument %d should be %s but is %s.", rname, errInfo.ArgList, errInfo.Index, errInfo.FuncArgName, errInfo.ArgName);
            }
            else
            {
                errStr = Vformat("No matching function for \"%s\" call:", rname);
                foreach (var errInfo in overloadErrors)
                {
                    errStr += "\n\t" + Vformat("candidate function \"%s(%s)\" not viable, argument %d should be %s but is %s.", rname, errInfo.ArgList, errInfo.Index, errInfo.FuncArgName, errInfo.ArgName);
                }
            }
            SetError(errStr);
        }

        if (exists)
        {
            if (lastArgCount > args.Count)
            {
                SetError(Vformat("Too few arguments for \"%s(%s)\" call. Expected at least %d but received %d.", rname, funcArgList, lastArgCount, args.Count));
            }
            else if (lastArgCount < args.Count)
            {
                SetError(Vformat("Too many arguments for \"%s(%s)\" call. Expected at most %d but received %d.", rname, funcArgList, lastArgCount, args.Count));
            }
        }

        return false;
    }

    private bool CompareDatatypes(DataType datatypeA, string datatypeNameA, int arraySizeA, DataType datatypeB, string datatypeNameB, int arraySizeB, Node? value = null)
    {
        var result = true;

        if (datatypeA == DataType.Struct || datatypeB == DataType.Struct)
        {
            if (datatypeNameA != datatypeNameB)
            {
                result = false;
            }
        }
        else
        {
            if (datatypeA != datatypeB)
            {
                result = false;
            }
        }

        if (arraySizeA != arraySizeB)
        {
            result = false;
        }

        if (!result)
        {
            var typeName = TypeNameWithArray(datatypeA, datatypeNameA, arraySizeA);
            var typeName2 = TypeNameWithArray(datatypeB, datatypeNameB, arraySizeB);

            // The port's addition: the error is about the value.
            if (value != null && value.Start >= 0 && value.End > value.Start)
            {
                (_lastTokenStart, _lastTokenEnd) = (value.Start, value.End);
            }
            SetError(Vformat("Invalid assignment of '%s' to '%s'.", typeName2, typeName));
        }
        return result;
    }

    private bool CompareDatatypesInNodes(Node a, Node b) =>
        CompareDatatypes(a.GetDatatype(), a.GetDatatypeName(), a.GetArraySize(), b.GetDatatype(), b.GetDatatypeName(), b.GetArraySize(), b);

    private bool ParseFunctionArguments(BlockNode? block, FunctionInfo functionInfo, OperatorNode func, bool wantCompleteArg, ref int completeArg)
    {
        var pos = GetTkpos();
        var tk = GetToken();

        if (tk.Type == TokenType.ParenthesisClose)
        {
            return true;
        }

        SetTkpos(pos);

        while (true)
        {
            if (wantCompleteArg)
            {
                pos = GetTkpos();
                tk = GetToken();

                if (tk.Type == TokenType.Cursor)
                {
                    completeArg = func.Arguments.Count - 1;
                }
                else
                {
                    SetTkpos(pos);
                }
            }

            var arg = ParseAndReduceExpression(block, functionInfo);

            if (arg == null)
            {
                return false;
            }

            if (_isConstDecl && arg.Type == NodeType.Variable)
            {
                var var = (VariableNode)arg;
                if (!var.IsConst)
                {
                    SetError("Expected constant expression.");
                    return false;
                }
            }

            func.Arguments.Add(arg);

            tk = GetToken();

            if (tk.Type == TokenType.ParenthesisClose)
            {
                return true;
            }
            else if (tk.Type != TokenType.Comma)
            {
                // Something is broken.
                SetError("Expected ',' or ')' after argument.");
                return false;
            }
        }
    }

    private bool GetCompletableIdentifier(BlockNode? block, CompletionType type, out string identifier)
    {
        identifier = "";

        var pos = new TkPos();

        var tk = GetToken();

        if (tk.Type == TokenType.Identifier)
        {
            identifier = tk.Text;
            pos = GetTkpos();
            tk = GetToken();
        }

        if (tk.Type == TokenType.Cursor)
        {
            _completionType = type;
            _completionLine = _tkLine;
            _completionBlock = block;

            pos = GetTkpos();
            tk = GetToken();

            if (tk.Type == TokenType.Identifier)
            {
                identifier += tk.Text;
            }
            else
            {
                SetTkpos(pos);
            }
            return true;
        }
        else if (identifier.Length > 0)
        {
            SetTkpos(pos);
        }

        return false;
    }

    private static bool IsOperatorAssign(Operator op) => op is Operator.Assign or Operator.AssignAdd or Operator.AssignSub
        or Operator.AssignMul or Operator.AssignDiv or Operator.AssignMod or Operator.AssignShiftLeft or Operator.AssignShiftRight
        or Operator.AssignBitAnd or Operator.AssignBitOr or Operator.AssignBitXor;

    private bool ValidateVaryingAssign(ShaderVarying varying, out string message)
    {
        message = "";
        if (_currentFunction != "vertex" && _currentFunction != "fragment")
        {
            message = Vformat("Varying may not be assigned in the '%s' function.", _currentFunction);
            return false;
        }
        switch (varying.Stage)
        {
            case VaryingStage.Unknown: // First assign.
                if (_currentFunction == _varyingFunctionNames.Vertex)
                {
                    if (varying.Type < DataType.Int)
                    {
                        message = Vformat("Varying with '%s' data type may only be assigned in the '%s' function.", GetDatatypeName(varying.Type), "fragment");
                        return false;
                    }
                    varying.Stage = VaryingStage.Vertex;
                }
                else if (_currentFunction == _varyingFunctionNames.Fragment)
                {
                    varying.Stage = VaryingStage.Fragment;
                }
                break;
            case VaryingStage.Vertex:
                if (_currentFunction == _varyingFunctionNames.Fragment)
                {
                    message = Vformat("Varyings which assigned in '%s' function may not be reassigned in '%s' or '%s'.", "vertex", "fragment", "light");
                    return false;
                }
                break;
            case VaryingStage.Fragment:
                if (_currentFunction == _varyingFunctionNames.Vertex)
                {
                    message = Vformat("Varyings which assigned in '%s' function may not be reassigned in '%s' or '%s'.", "fragment", "vertex", "light");
                    return false;
                }
                break;
        }
        return true;
    }

    private bool CheckNodeConstness(Node node)
    {
        switch (node.Type)
        {
            case NodeType.Operator:
            {
                var opNode = (OperatorNode)node;
                for (var i = opNode.Op == Operator.Call ? 1 : 0; i < opNode.Arguments.Count; i++)
                {
                    if (!CheckNodeConstness(opNode.Arguments[i]))
                    {
                        return false;
                    }
                }
                break;
            }
            case NodeType.Constant:
                break;
            case NodeType.Variable:
                if (!((VariableNode)node).IsConst)
                {
                    return false;
                }
                break;
            case NodeType.Array:
                if (!((ArrayNode)node).IsConst)
                {
                    return false;
                }
                break;
            default:
                return false;
        }
        return true;
    }

    private bool CheckRestrictedFunc(string name, string currentFunction)
    {
        foreach (var fragOnly in FragOnlyFuncDefs)
        {
            if (fragOnly == name)
            {
                if (_isSupportedFragOnlyFuncs)
                {
                    if (currentFunction == "vertex" && _stages!.ContainsKey(currentFunction))
                    {
                        return true;
                    }
                }
                else
                {
                    return true;
                }
                break;
            }
        }

        return false;
    }

    private bool ValidateRestrictedFunc(string name, CallInfo funcInfo, bool isBuiltinHint = false)
    {
        var isInRestrictedFunction = funcInfo.Name == "vertex";

        // No need to check up the hierarchy if it's a built-in.
        if (!isBuiltinHint)
        {
            foreach (var calledInfo in funcInfo.Calls)
            {
                if (isInRestrictedFunction && calledInfo.Name != name)
                {
                    // Skips check for non-called method.
                    continue;
                }

                if (!ValidateRestrictedFunc(name, calledInfo))
                {
                    return false;
                }
            }
        }

        if (funcInfo.UsesRestrictedItems.Count > 0)
        {
            var firstElement = funcInfo.UsesRestrictedItems[0];

            if (firstElement.Type == CallItemType.Varying)
            {
                var varying = Shader.Varyings[firstElement.Name];

                if (varying.Stage == VaryingStage.Vertex)
                {
                    return true;
                }
            }

            SetTkpos(firstElement.Pos);

            if (isInRestrictedFunction)
            {
                SetError(Vformat("'%s' cannot be used within the '%s' processor function.", firstElement.Name, "vertex"));
            }
            else
            {
                SetError(Vformat("'%s' cannot be used here, because '%s' is called by the '%s' processor function (which is not allowed).", firstElement.Name, funcInfo.Name, "vertex"));
            }
            return false;
        }

        return true;
    }

    private bool ValidateAssign(Node node, FunctionInfo functionInfo, out string message)
    {
        message = "";
        if (node.Type == NodeType.Operator)
        {
            var op = (OperatorNode)node;

            if (op.Op == Operator.Index)
            {
                return ValidateAssign(op.Arguments[0], functionInfo, out message);
            }
            else if (IsOperatorAssign(op.Op))
            {
                // Chained assignment.
                return ValidateAssign(op.Arguments[1], functionInfo, out message);
            }
            else if (op.Op == Operator.Call)
            {
                message = "Assignment to function.";
                return false;
            }
        }
        else if (node.Type == NodeType.Member)
        {
            var member = (MemberNode)node;

            if (member.HasSwizzlingDuplicates)
            {
                message = "Swizzling assignment contains duplicates.";
                return false;
            }

            return ValidateAssign(member.Owner!, functionInfo, out message);
        }
        else if (node.Type == NodeType.Variable)
        {
            var var = (VariableNode)node;

            if (Shader.Uniforms.ContainsKey(var.Name))
            {
                message = "Assignment to uniform.";
                return false;
            }

            if (Shader.Constants.ContainsKey(var.Name) || var.IsConst)
            {
                message = "Constants cannot be modified.";
                return false;
            }

            if (Shader.Varyings.TryGetValue(var.Name, out var varying))
            {
                return ValidateVaryingAssign(varying, out message);
            }

            if (!(functionInfo.BuiltIns.TryGetValue(var.Name, out var builtIn) && builtIn.Constant))
            {
                return true;
            }
        }
        else if (node.Type == NodeType.Array)
        {
            var arr = (ArrayNode)node;

            if (Shader.Constants.ContainsKey(arr.Name) || arr.IsConst)
            {
                message = "Constants cannot be modified.";
                return false;
            }

            return true;
        }

        message = "Assignment to constant expression.";
        return false;
    }

    private static UniformHint SanitizeHint(UniformHint hint) =>
        hint is UniformHint.ScreenTexture or UniformHint.NormalRoughnessTexture or UniformHint.DepthTexture ? hint : UniformHint.None;

    private bool PropagateFunctionCallSamplerUniformSettings(string name, int argument, TextureFilter filter, TextureRepeat repeat, UniformHint hint)
    {
        foreach (var vfunction in Shader.Vfunctions)
        {
            if (vfunction.Name != name)
            {
                continue;
            }
            if (argument < 0 || argument >= vfunction.Function!.Arguments.Count)
            {
                return false;
            }
            var arg = vfunction.Function.Arguments[argument];
            if (arg.TexBuiltinCheck)
            {
                SetError(Vformat("Sampler argument %d of function '%s' called more than once using both built-ins and uniform textures, this is not supported (use either one or the other).", argument, name));
                return false;
            }
            else if (arg.TexArgumentCheck)
            {
                // Was checked, verify that filter, repeat, and hint are the same.
                if (arg.TexArgumentFilter == filter && arg.TexArgumentRepeat == repeat && arg.TexHint == SanitizeHint(hint))
                {
                    return true;
                }
                else
                {
                    SetError(Vformat("Sampler argument %d of function '%s' called more than once using textures that differ in either filter, repeat, or texture hint setting.", argument, name));
                    return false;
                }
            }
            else
            {
                arg.TexArgumentCheck = true;
                arg.TexArgumentFilter = filter;
                arg.TexArgumentRepeat = repeat;
                arg.TexHint = SanitizeHint(hint);
                foreach (var e in arg.TexArgumentConnect)
                {
                    foreach (var f in e.Value)
                    {
                        if (!PropagateFunctionCallSamplerUniformSettings(e.Key, f, filter, repeat, hint))
                        {
                            return false;
                        }
                    }
                }
                return true;
            }
        }
        return false; // Bug? Function not found.
    }

    private bool PropagateFunctionCallSamplerBuiltinReference(string name, int argument, string builtin)
    {
        foreach (var vfunction in Shader.Vfunctions)
        {
            if (vfunction.Name != name)
            {
                continue;
            }
            if (argument < 0 || argument >= vfunction.Function!.Arguments.Count)
            {
                return false;
            }
            var arg = vfunction.Function.Arguments[argument];
            if (arg.TexArgumentCheck)
            {
                SetError(Vformat("Sampler argument %d of function '%s' called more than once using both built-ins and uniform textures, this is not supported (use either one or the other).", argument, name));
                return false;
            }
            else if (arg.TexBuiltinCheck)
            {
                // Was checked, verify that the built-in is the same.
                if (arg.TexBuiltin == builtin)
                {
                    return true;
                }
                else
                {
                    SetError(Vformat("Sampler argument %d of function '%s' called more than once using different built-ins. Only calling with the same built-in is supported.", argument, name));
                    return false;
                }
            }
            else
            {
                arg.TexBuiltinCheck = true;
                arg.TexBuiltin = builtin;

                foreach (var e in arg.TexArgumentConnect)
                {
                    foreach (var f in e.Value)
                    {
                        if (!PropagateFunctionCallSamplerBuiltinReference(e.Key, f, builtin))
                        {
                            return false;
                        }
                    }
                }
                return true;
            }
        }
        return false; // Bug? Function not found.
    }

    private GodotError ParseArraySize(BlockNode? block, FunctionInfo functionInfo, bool forbidUnknownSize, out Node? sizeExpression, ref int arraySize, ref bool unknownSize)
    {
        sizeExpression = null;
        var error = arraySize > 0 || unknownSize;
        if (error)
        {
            SetError("Array size is already defined.");
            return GodotError.ParseError;
        }

        var pos = GetTkpos();
        var tk = GetToken();

        if (tk.Type == TokenType.BracketClose)
        {
            if (forbidUnknownSize)
            {
                SetError("Unknown array size is forbidden in that context.");
                return GodotError.ParseError;
            }
            unknownSize = true;
        }
        else
        {
            SetTkpos(pos);

            var size = 0;
            var expr = ParseAndReduceExpression(block, functionInfo);

            if (expr != null)
            {
                var values = GetNodeValues(block, functionInfo, expr);

                if (values.Count > 0)
                {
                    switch (expr.GetDatatype())
                    {
                        case DataType.Int:
                            size = values[0].Sint;
                            break;
                        case DataType.Uint:
                            size = (int)values[0].Uint;
                            break;
                    }
                }

                sizeExpression = expr;
            }

            if (size <= 0)
            {
                SetError("Expected a positive integer constant.");
                return GodotError.ParseError;
            }

            tk = GetToken();
            if (tk.Type != TokenType.BracketClose)
            {
                SetExpectedError("]");
                return GodotError.ParseError;
            }

            arraySize = size;
        }
        return GodotError.Ok;
    }
}

namespace Codalus.GDScript;

// Types of engine members, for GDScriptAnalysis's member lists: the same types the analyzer gives them.
public sealed partial class GDScriptAnalyzer
{
    internal DataType TypeOfProperty(PropertyInfo property, bool isReadOnly) => TypeFromProperty(property, false, isReadOnly);

    internal static DataType TypeOfMethod(MethodInfo method) => MakeCallableType(method);

    internal static DataType TypeOfSignal(MethodInfo signal) => MakeSignalType(signal);

    internal DataType TypeOfNativeEnum(string enumName, string nativeClass, bool meta) => MakeNativeEnumType(enumName, nativeClass, meta);

    internal DataType TypeOfBuiltinEnum(string enumName, VariantType builtinType) => MakeBuiltinEnumType(enumName, builtinType, true);

    internal DataType TypeOfConstant(Variant value) => TypeFromVariant(value, null);
}

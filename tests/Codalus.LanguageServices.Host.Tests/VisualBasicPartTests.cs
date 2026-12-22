using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace Codalus.LanguageServices.Host.Tests;

/// <summary>
/// The static half of <see cref="VisualBasicWorkloadTests"/> (ADR 0140): the JIT loads every type a method names when it
/// compiles the method, so a method that names one of Roslyn's Visual Basic types fails without the Visual Basic workload,
/// for C# too. Only Visual Basic's own code may name them: a method whose name, or a type around it, says
/// <c>VisualBasic</c>, and the host calls it only for Visual Basic (VisualBasicPart.cs).
/// </summary>
public sealed class VisualBasicPartTests
{
    [Fact]
    public void Only_visual_basics_own_methods_name_its_types()
    {
        using var stream = File.OpenRead(RepoPaths.HostAssembly);
        using var pe = new PEReader(stream);
        var reader = pe.GetMetadataReader();
        var scan = new Scan(reader);
        var offenders = new List<string>();
        foreach (var typeHandle in reader.TypeDefinitions)
        {
            var typeName = scan.TypeName(typeHandle);
            foreach (var methodHandle in reader.GetTypeDefinition(typeHandle).GetMethods())
            {
                var method = reader.GetMethodDefinition(methodHandle);
                var name = reader.GetString(method.Name);
                if (method.RelativeVirtualAddress == 0 || typeName.Contains("VisualBasic", StringComparison.Ordinal) || name.Contains("VisualBasic", StringComparison.Ordinal))
                {
                    continue;
                }

                if (scan.NamesVisualBasic(method, pe.GetMethodBody(method.RelativeVirtualAddress)))
                {
                    offenders.Add($"{typeName}::{name}");
                }
            }
        }

        Assert.True(offenders.Count == 0, "These methods name Visual Basic's types but aren't Visual Basic's own; move that code into a method named for Visual Basic, called only for it:\n" + string.Join('\n', offenders));
    }

    private sealed class Scan(MetadataReader reader) : ISignatureTypeProvider<bool, int>
    {
        public string TypeName(TypeDefinitionHandle handle)
        {
            var type = reader.GetTypeDefinition(handle);
            var name = reader.GetString(type.Name);
            return type.GetDeclaringType() is { IsNil: false } declaring ? TypeName(declaring) + "/" + name : reader.GetString(type.Namespace) + "." + name;
        }

        public bool NamesVisualBasic(MethodDefinition method, MethodBodyBlock body)
        {
            if (Signature(reader.GetBlobReader(method.Signature))
                || (!body.LocalSignature.IsNil && Signature(reader.GetBlobReader(reader.GetStandaloneSignature(body.LocalSignature).Signature))))
            {
                return true;
            }

            var il = body.GetILReader();
            while (il.RemainingBytes > 0)
            {
                var first = il.ReadByte();
                var opCode = first == 0xFE ? (ILOpCode)(0xFE00 | il.ReadByte()) : (ILOpCode)first;
                switch (OperandOf(opCode))
                {
                    case Operand.Token when opCode == ILOpCode.Ldstr:
                        il.ReadInt32(); // a string's, not a type's or a member's
                        break;
                    case Operand.Token:
                        if (IsVisualBasic(MetadataTokens.EntityHandle(il.ReadInt32())))
                        {
                            return true;
                        }

                        break;
                    case Operand.Switch:
                        var targets = il.ReadInt32();
                        il.Offset += targets * 4;
                        break;
                    case var size:
                        il.Offset += (int)size;
                        break;
                }
            }

            return false;
        }

        private bool IsVisualBasic(EntityHandle handle)
        {
            switch (handle.Kind)
            {
                case HandleKind.TypeReference:
                    return InVisualBasic(reader.GetTypeReference((TypeReferenceHandle)handle).ResolutionScope);
                case HandleKind.TypeSpecification:
                    return reader.GetTypeSpecification((TypeSpecificationHandle)handle).DecodeSignature(this, 0);
                case HandleKind.MemberReference:
                    var member = reader.GetMemberReference((MemberReferenceHandle)handle);
                    return member.Parent.Kind is HandleKind.TypeReference or HandleKind.TypeSpecification && IsVisualBasic(member.Parent)
                           || Signature(reader.GetBlobReader(member.Signature));
                case HandleKind.MethodSpecification:
                    var specification = reader.GetMethodSpecification((MethodSpecificationHandle)handle);
                    return specification.DecodeSignature(this, 0).Any(t => t) || IsVisualBasic(specification.Method);
                case HandleKind.MethodDefinition:
                    return Signature(reader.GetBlobReader(reader.GetMethodDefinition((MethodDefinitionHandle)handle).Signature));
                case HandleKind.FieldDefinition:
                    return Signature(reader.GetBlobReader(reader.GetFieldDefinition((FieldDefinitionHandle)handle).Signature));
                default:
                    return false;
            }
        }

        private bool InVisualBasic(EntityHandle scope) => scope.Kind switch
        {
            HandleKind.AssemblyReference => reader.GetString(reader.GetAssemblyReference((AssemblyReferenceHandle)scope).Name).StartsWith("Microsoft.CodeAnalysis.VisualBasic", StringComparison.Ordinal),
            HandleKind.TypeReference => InVisualBasic(reader.GetTypeReference((TypeReferenceHandle)scope).ResolutionScope),
            _ => false,
        };

        private bool Signature(BlobReader blob)
        {
            var decoder = new SignatureDecoder<bool, int>(this, reader, 0);
            var header = blob.ReadSignatureHeader();
            blob.Reset();
            return header.Kind switch
            {
                SignatureKind.Method or SignatureKind.Property => decoder.DecodeMethodSignature(ref blob) is var m && (m.ReturnType || m.ParameterTypes.Any(t => t)),
                SignatureKind.Field => decoder.DecodeFieldSignature(ref blob),
                SignatureKind.LocalVariables => decoder.DecodeLocalSignature(ref blob).Any(t => t),
                _ => false,
            };
        }

        private enum Operand
        {
            None = 0,
            One = 1,
            Two = 2,
            Four = 4,
            Eight = 8,
            Token = -1,
            Switch = -2,
        }

        private static Operand OperandOf(ILOpCode op) => op switch
        {
            ILOpCode.Switch => Operand.Switch,
            ILOpCode.Call or ILOpCode.Callvirt or ILOpCode.Newobj or ILOpCode.Ldfld or ILOpCode.Ldflda or ILOpCode.Stfld or ILOpCode.Ldsfld
                or ILOpCode.Ldsflda or ILOpCode.Stsfld or ILOpCode.Castclass or ILOpCode.Isinst or ILOpCode.Box or ILOpCode.Unbox or ILOpCode.Unbox_any
                or ILOpCode.Newarr or ILOpCode.Ldelema or ILOpCode.Ldelem or ILOpCode.Stelem or ILOpCode.Ldtoken or ILOpCode.Initobj or ILOpCode.Constrained
                or ILOpCode.Ldftn or ILOpCode.Ldvirtftn or ILOpCode.Sizeof or ILOpCode.Ldobj or ILOpCode.Stobj or ILOpCode.Cpobj or ILOpCode.Mkrefany
                or ILOpCode.Refanyval or ILOpCode.Jmp or ILOpCode.Calli or ILOpCode.Ldstr => Operand.Token,
            ILOpCode.Ldarg_s or ILOpCode.Ldarga_s or ILOpCode.Starg_s or ILOpCode.Ldloc_s or ILOpCode.Ldloca_s or ILOpCode.Stloc_s or ILOpCode.Ldc_i4_s
                or ILOpCode.Br_s or ILOpCode.Brfalse_s or ILOpCode.Brtrue_s or ILOpCode.Beq_s or ILOpCode.Bge_s or ILOpCode.Bgt_s or ILOpCode.Ble_s
                or ILOpCode.Blt_s or ILOpCode.Bne_un_s or ILOpCode.Bge_un_s or ILOpCode.Bgt_un_s or ILOpCode.Ble_un_s or ILOpCode.Blt_un_s
                or ILOpCode.Leave_s or ILOpCode.Unaligned => Operand.One,
            ILOpCode.Ldarg or ILOpCode.Ldarga or ILOpCode.Starg or ILOpCode.Ldloc or ILOpCode.Ldloca or ILOpCode.Stloc => Operand.Two,
            ILOpCode.Ldc_i8 or ILOpCode.Ldc_r8 => Operand.Eight,
            ILOpCode.Ldc_i4 or ILOpCode.Ldc_r4 or ILOpCode.Br or ILOpCode.Brfalse or ILOpCode.Brtrue or ILOpCode.Beq or ILOpCode.Bge or ILOpCode.Bgt
                or ILOpCode.Ble or ILOpCode.Blt or ILOpCode.Bne_un or ILOpCode.Bge_un or ILOpCode.Bgt_un or ILOpCode.Ble_un or ILOpCode.Blt_un
                or ILOpCode.Leave => Operand.Four,
            _ => Operand.None,
        };

        public bool GetArrayType(bool elementType, ArrayShape shape) => elementType;

        public bool GetByReferenceType(bool elementType) => elementType;

        public bool GetFunctionPointerType(MethodSignature<bool> signature) => signature.ReturnType || signature.ParameterTypes.Any(t => t);

        public bool GetGenericInstantiation(bool genericType, ImmutableArray<bool> typeArguments) => genericType || typeArguments.Any(t => t);

        public bool GetGenericMethodParameter(int genericContext, int index) => false;

        public bool GetGenericTypeParameter(int genericContext, int index) => false;

        public bool GetModifiedType(bool modifier, bool unmodifiedType, bool isRequired) => unmodifiedType;

        public bool GetPinnedType(bool elementType) => elementType;

        public bool GetPointerType(bool elementType) => elementType;

        public bool GetPrimitiveType(PrimitiveTypeCode typeCode) => false;

        public bool GetSZArrayType(bool elementType) => elementType;

        public bool GetTypeFromDefinition(MetadataReader metadata, TypeDefinitionHandle handle, byte rawTypeKind) => false;

        public bool GetTypeFromReference(MetadataReader metadata, TypeReferenceHandle handle, byte rawTypeKind) => InVisualBasic(metadata.GetTypeReference(handle).ResolutionScope);

        public bool GetTypeFromSpecification(MetadataReader metadata, int genericContext, TypeSpecificationHandle handle, byte rawTypeKind) =>
            metadata.GetTypeSpecification(handle).DecodeSignature(this, genericContext);
    }
}

using System.Collections.Immutable;
using System.Globalization;
using System.Reflection.Metadata;

namespace Reinterop;

// Decode signatures without resolving or loading any user code.
internal sealed class SignatureNames : ISignatureTypeProvider<string, object?>
{
    public string GetPrimitiveType(PrimitiveTypeCode code) => code switch
    {
        PrimitiveTypeCode.Void => "void", PrimitiveTypeCode.Boolean => "bool",
        PrimitiveTypeCode.Byte => "byte", PrimitiveTypeCode.SByte => "sbyte",
        PrimitiveTypeCode.UInt16 => "ushort", PrimitiveTypeCode.Int16 => "short",
        PrimitiveTypeCode.UInt32 => "uint", PrimitiveTypeCode.Int32 => "int",
        PrimitiveTypeCode.UInt64 => "ulong", PrimitiveTypeCode.Int64 => "long",
        PrimitiveTypeCode.Single => "float", PrimitiveTypeCode.Double => "double",
        PrimitiveTypeCode.Char => "char", PrimitiveTypeCode.String => "string",
        PrimitiveTypeCode.Object => "object", _ => "global::System." + code
    };

    public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte kind) =>
        "global::" + MetadataLayout.FullName(reader, reader.GetTypeDefinition(handle)).Replace('+', '.');

    public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte kind)
    {
        var type = reader.GetTypeReference(handle);
        string name = reader.GetString(type.Name);
        if (type.ResolutionScope.Kind == HandleKind.TypeReference)
            return GetTypeFromReference(reader, (TypeReferenceHandle)type.ResolutionScope, kind) + "." + name;
        return "global::" + (type.Namespace.IsNil ? "" : reader.GetString(type.Namespace) + ".") + name;
    }

    public string GetTypeFromSpecification(MetadataReader reader, object? context, TypeSpecificationHandle handle, byte kind) =>
        reader.GetTypeSpecification(handle).DecodeSignature(this, context);
    public string GetGenericInstantiation(string name, ImmutableArray<string> args)
    {
        // Metadata flattens the arguments, but each nested name declares only its own arity.
        string[] parts = name.Split('.');
        int offset = 0;
        for (int i = 0; i < parts.Length; ++i)
        {
            int marker = parts[i].LastIndexOf('`');
            if (marker < 0) continue;
            if (!int.TryParse(parts[i].AsSpan(marker + 1), NumberStyles.None, CultureInfo.InvariantCulture,
                    out int arity) || arity <= 0 || arity > args.Length - offset)
                throw new InvalidDataException($"Invalid generic arity in {name}");
            parts[i] = parts[i][..marker] + "<" + string.Join(", ", args.Skip(offset).Take(arity)) + ">";
            offset += arity;
        }
        if (offset != args.Length)
            throw new InvalidDataException($"Unexpected generic arguments for {name}");
        return string.Join(".", parts);
    }
    public string GetGenericMethodParameter(object? context, int index) => "!!" + index;
    public string GetGenericTypeParameter(object? context, int index) =>
        context is string[] args && index < args.Length ? args[index] : "!" + index;
    public string GetArrayType(string element, ArrayShape shape) => element + "[" + new string(',', shape.Rank - 1) + "]";
    public string GetSZArrayType(string element) => element + "[]";
    public string GetPointerType(string element) => element + "*";
    public string GetByReferenceType(string element) => element + "&";
    public string GetModifiedType(string modifier, string element, bool required) => element;
    public string GetPinnedType(string element) => element;
    public string GetFunctionPointerType(MethodSignature<string> signature) =>
        "delegate*<" + string.Join(", ", signature.ParameterTypes.Append(signature.ReturnType)) + ">";
}

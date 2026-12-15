using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Text;

namespace Reinterop
{
    // Shared by the Roslyn adapter, both initializers and the offline PE inspector.
    // No compiler symbols, host pointer sizes or paths belong in the contract.
    internal enum AbiDirection { Export, Callback }

    internal enum AbiTransfer { Value, Handle, Indirect, Optional }

    [DataContract]
    internal sealed record AbiType([property: DataMember] string Name, [property: DataMember] InteropTypeKind Kind)
    {
        public AbiTransfer Transfer => Passing(Kind);

        public static AbiTransfer Passing(InteropTypeKind kind) => kind switch
        {
            InteropTypeKind.ClassWrapper or InteropTypeKind.NonBlittableStructWrapper or InteropTypeKind.Delegate => AbiTransfer.Handle,
            InteropTypeKind.BlittableStruct => AbiTransfer.Indirect,
            InteropTypeKind.Nullable => AbiTransfer.Optional,
            _ => AbiTransfer.Value
        };

        public static bool UsesReturnBuffer(InteropTypeKind kind) =>
            Passing(kind) is AbiTransfer.Indirect or AbiTransfer.Optional;
    }

    [DataContract]
    internal sealed record AbiMethod(
        [property: DataMember] AbiDirection Direction,
        [property: DataMember] string Owner,
        [property: DataMember] string Name,
        [property: DataMember] string[] TypeArguments,
        [property: DataMember] AbiType[] Parameters,
        [property: DataMember] AbiType ReturnType);

    [DataContract]
    internal sealed record AbiField(
        [property: DataMember] string ManagedName,
        [property: DataMember] string Type,
        [property: DataMember] string NativeName,
        [property: DataMember] bool Addressable);

    [DataContract]
    internal sealed record AbiStruct(
        [property: DataMember] string ManagedName,
        [property: DataMember] string NativeName,
        [property: DataMember] string Assembly,
        [property: DataMember] string MetadataName,
        [property: DataMember] string[] TypeArguments,
        [property: DataMember] bool ColorOverlay,
        [property: DataMember] AbiField[] Fields);

    [DataContract]
    internal sealed record AbiEnum(
        [property: DataMember] string Name,
        [property: DataMember] string UnderlyingType,
        [property: DataMember] string[] Values);

    [DataContract]
    internal sealed record AbiCallback(
        [property: DataMember] string NativeName,
        [property: DataMember] string ManagedField,
        [property: DataMember] string Signature);

    [DataContract]
    internal sealed record AbiExport(
        [property: DataMember] string Name,
        [property: DataMember] string ReturnType,
        [property: DataMember] string[] Parameters,
        [property: DataMember] bool NoThrow = false)
    {
        public string Declaration => $"{ReturnType} {Name}({string.Join(", ", Parameters)})" + (NoThrow ? " noexcept" : "");
        public const string Prefix = "#if defined(_WIN32)\n__declspec(dllexport)\n#endif\n";
    }

    [DataContract]
    internal sealed record AbiContract(
        [property: DataMember] AbiMethod[] Methods,
        [property: DataMember] AbiStruct[] Layouts,
        [property: DataMember] AbiEnum[] Enums,
        [property: DataMember] AbiField[] Accessors,
        [property: DataMember] AbiExport[] Exports,
        [property: DataMember] AbiCallback[] Callbacks)
    {
        public int SlotCount => Callbacks.Length + Layouts.Sum(l => 2 + l.Fields.Length);

        // Preserve the existing v3 byte stream. Callback order is the actual slot
        // order. Field order is significant even when field types are identical.
        private IEnumerable<string> Entries()
        {
            foreach (var e in Enums)
            {
                yield return $"enum {e.Name} : {e.UnderlyingType}";
                foreach (string value in e.Values)
                    yield return $"value {e.Name}.{value}";
            }
            foreach (var layout in Layouts)
                yield return $"struct {layout.NativeName} " + string.Join(";", layout.Fields.Select(f => f.Type + " " + f.ManagedName));
            foreach (var field in Accessors)
                yield return $"field {field.NativeName} : {field.Type}";
            foreach (var method in Methods)
            {
                string direction = method.Direction == AbiDirection.Export ? "export" : "callback";
                string args = method.TypeArguments.Length == 0 ? "" : "<" + string.Join(",", method.TypeArguments) + ">";
                yield return $"managed {direction} {method.Owner}.{method.Name}{args}({string.Join(",", method.Parameters.Select(p => p.Name))}) -> {method.ReturnType.Name}";
            }
            foreach (var export in Exports)
                yield return "export " + string.Join(" ", (AbiExport.Prefix + export.Declaration).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        }

        public ulong Fingerprint()
        {
            var text = new StringBuilder("Reinterop/3\n");
            foreach (string entry in Entries().OrderBy(s => s, StringComparer.Ordinal))
                text.Append(entry).Append('\n');
            foreach (var callback in Callbacks)
                text.Append("callback ").Append(callback.NativeName).Append(' ').Append(callback.Signature).Append('\n');
            using var md5 = MD5.Create();
            byte[] hash = md5.ComputeHash(Encoding.UTF8.GetBytes(text.ToString()));
            ulong result = 0;
            for (int i = 0; i < sizeof(ulong); ++i)
                result = (result << 8) | hash[i];
            return result;
        }
    }
}

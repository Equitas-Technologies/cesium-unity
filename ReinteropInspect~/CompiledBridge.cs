using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;

namespace Reinterop;

internal sealed record CompiledImplementation(string ManagedType, string NativeType, string Header, bool StaticOnly);
internal sealed record CompiledMethod(string Name, string ReturnType, string[] Parameters);
internal sealed record CompiledLayout(string Assembly, string Name, MetadataLayout Layout, string[] Types);

internal sealed record CompiledBridge(string Assembly, ulong Fingerprint, int Slots,
    CompiledImplementation[] Implementations, CompiledMethod[] Imports, CompiledMethod[] Callbacks, AbiContract? Contract,
    CompiledLayout[] Layouts)
{
    private const string Initializer = "Reinterop.ReinteropInitializer";
    private static readonly SignatureNames Names = new();

    public static CompiledBridge Read(string path, IEnumerable<string> references)
    {
        using var pe = new PEReader(File.OpenRead(path));
        MetadataReader reader = pe.GetMetadataReader();
        string assembly = reader.GetString(reader.GetAssemblyDefinition().Name);
        var types = reader.TypeDefinitions.Select(h => reader.GetTypeDefinition(h)).ToArray();
        var init = types.SingleOrDefault(t => reader.StringComparer.Equals(t.Name, "ReinteropInitializer") &&
            reader.StringComparer.Equals(t.Namespace, "Reinterop"));
        if (init.Equals(default(TypeDefinition)))
            throw new InvalidDataException("Missing " + Initializer);
        var fields = init.GetFields().Select(reader.GetFieldDefinition).ToDictionary(f => reader.GetString(f.Name));

        object Constant(string name)
        {
            if (!fields.TryGetValue(name, out var f) || f.GetDefaultValue().IsNil)
                throw new InvalidDataException("Missing initializer constant " + name);
            var constant = reader.GetConstant(f.GetDefaultValue());
            return reader.GetBlobReader(constant.Value).ReadConstant(constant.TypeCode)!;
        }

        var contract = fields.ContainsKey("AbiContractV3") ? ContractEncoding.Decode<AbiContract>((string)Constant("AbiContractV3")) : null;
        var fingerprint = (ulong)Constant("AbiFingerprint");
        var slots = (int)Constant("AbiSlotCount");
        if (contract != null && (contract.Fingerprint() != fingerprint || contract.SlotCount != slots))
            throw new InvalidDataException("Compiled contract fingerprint or slot count mismatch.");

        CompiledMethod Describe(MethodDefinition method, string name)
        {
            var signature = method.DecodeSignature(Names, null);
            return new(name, signature.ReturnType, signature.ParameterTypes.ToArray());
        }

        var implementations = new List<CompiledImplementation>();
        var imports = new List<CompiledMethod>();
        foreach (var type in types)
        {
            // Read the actual bound constructor arguments. The attribute is
            // compiled into the consumer, so its constructor is a MethodDef.
            foreach (var attributeHandle in type.GetCustomAttributes())
            {
                var attribute = reader.GetCustomAttribute(attributeHandle);
                if (attribute.Constructor.Kind != HandleKind.MethodDefinition) continue;
                var constructor = reader.GetMethodDefinition((MethodDefinitionHandle)attribute.Constructor);
                var owner = reader.GetTypeDefinition(constructor.GetDeclaringType());
                if (MetadataLayout.FullName(reader, owner) != "Reinterop.ReinteropNativeImplementationAttribute") continue;
                var blob = reader.GetBlobReader(attribute.Value);
                if (blob.ReadUInt16() != 1 || blob.ReadSerializedString() is not string native ||
                    blob.ReadSerializedString() is not string header)
                    throw new InvalidDataException("Invalid native implementation attribute.");
                implementations.Add(new(MetadataLayout.FullName(reader, type), native, header, blob.ReadBoolean()));
            }
            foreach (var handle in type.GetMethods())
            {
                var method = reader.GetMethodDefinition(handle);
                if ((method.Attributes & MethodAttributes.PinvokeImpl) != 0)
                    imports.Add(Describe(method, reader.GetString(method.GetImport().Name)));
            }
        }
        var delegates = init.GetNestedTypes().Select(reader.GetTypeDefinition)
            .ToDictionary(t => "global::" + MetadataLayout.FullName(reader, t).Replace('+', '.'));
        var callbacks = new List<CompiledMethod>();
        foreach (var (name, field) in fields)
        {
            if ((field.Attributes & FieldAttributes.Static) == 0 ||
                !delegates.TryGetValue(field.DecodeSignature(Names, null), out var nested)) continue;
            var invoke = nested.GetMethods().Select(reader.GetMethodDefinition)
                .Single(m => reader.StringComparer.Equals(m.Name, "Invoke"));
            callbacks.Add(Describe(invoke, name));
        }

        var layouts = new List<CompiledLayout>();
        if (contract != null)
        {
            foreach (var export in contract.Exports)
                if (!imports.Any(m => m.Name == export.Name && m.Parameters.Length == export.Parameters.Length))
                    throw new InvalidDataException("Missing or incompatible P/Invoke " + export.Name);
            if (!callbacks.Select(c => c.Name).ToHashSet().SetEquals(contract.Callbacks.Select(c => c.ManagedField)))
                throw new InvalidDataException("Compiled callback fields differ from the contract.");

            // Contract type names are C# expressions. Metadata signatures use
            // the same identifiers without C# verbatim identifier prefixes.
            static string Unescape(string typeName) => typeName.Replace("@", "");
            var required = contract.Layouts.GroupBy(l => l.Assembly)
                .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);
            void InspectLayouts(MetadataReader metadata)
            {
                string owner = metadata.GetString(metadata.GetAssemblyDefinition().Name);
                if (!required.Remove(owner, out var targets)) return;
                var definitions = metadata.TypeDefinitions.Select(metadata.GetTypeDefinition)
                    .ToDictionary(t => MetadataLayout.FullName(metadata, t));
                foreach (var target in targets)
                {
                    if (!definitions.TryGetValue(target.MetadataName, out var definition))
                        throw new InvalidDataException("Missing type " + target.MetadataName);
                    var arguments = target.TypeArguments?.Select(Unescape).ToArray() ?? Array.Empty<string>();
                    if (arguments.Length != definition.GetGenericParameters().Count)
                        throw new InvalidDataException("Incompatible generic layout " + target.ManagedName);
                    var layout = MetadataLayout.Read(metadata, definition);
                    var fieldTypes = definition.GetFields().Select(metadata.GetFieldDefinition)
                        .Where(f => (f.Attributes & FieldAttributes.Static) == 0)
                        .Select(f => f.DecodeSignature(Names, arguments)).ToArray();
                    if (!layout.Supports(target.ColorOverlay) || !target.ColorOverlay &&
                        !layout.Fields.Select(f => f.Name).SequenceEqual(target.Fields.Select(f => f.ManagedName)))
                        throw new InvalidDataException("Incompatible layout " + target.ManagedName);
                    foreach (var field in target.Fields)
                    {
                        int index = Array.FindIndex(layout.Fields, f => f.Name == field.ManagedName);
                        if (index < 0 || fieldTypes[index] != Unescape(field.Type))
                            throw new InvalidDataException($"Incompatible field {target.ManagedName}.{field.ManagedName}");
                    }
                    layouts.Add(new(owner, target.MetadataName, layout, fieldTypes));
                }
            }
            InspectLayouts(reader);
            foreach (string reference in references)
            {
                using var dependency = new PEReader(File.OpenRead(reference));
                InspectLayouts(dependency.GetMetadataReader());
            }
            if (required.Count != 0)
                throw new InvalidDataException("Supply --reference for " + string.Join(", ", required.Keys));
        }
        return new(assembly, fingerprint, slots, implementations.ToArray(), imports.ToArray(), callbacks.ToArray(), contract, layouts.ToArray());
    }

    public void CompareNative(string directory)
    {
        if (File.Exists(Path.Combine(directory, ".reinterop-transaction", "pending")))
            throw new InvalidDataException("Native publication is incomplete.");
        string text = File.ReadAllText(Path.Combine(directory, "src", "initializeReinterop.cpp"));
        if (!Regex.IsMatch(text, $@"if \(validationHashValue != {Fingerprint}ULL\)") ||
            !Regex.IsMatch(text, $@"if \(count != {Slots}\)"))
            throw new InvalidDataException("Native initializer differs from the compiled assembly.");
    }
}

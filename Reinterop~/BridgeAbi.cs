using Microsoft.CodeAnalysis;
using System.Globalization;

namespace Reinterop
{
    // The generator may run on a different architecture from the player.
    // Compare the actual two compiler layouts at startup, before registering
    // any callbacks. Append the measurements to the existing pointer table
    // so older libraries can still reject it safely by count or version.
    internal sealed class BridgeAbi
    {
        private readonly List<AbiMethod> _methods = new();
        private readonly List<AbiStruct> _layouts = new();
        private readonly List<AbiEnum> _enums = new();
        private readonly List<AbiField> _accessors = new();
        private readonly List<AbiExport> _exports = new();
        private readonly List<CppType> _includes = new();
        private AbiContract? _contract;

        public const string UnityUnsafe = "Unity.Collections.LowLevel.Unsafe.UnsafeUtility";

        public static bool CanTakeAddress(IFieldSymbol field) =>
            field.DeclaredAccessibility == Accessibility.Public && field.CanBeReferencedByName;

        public static bool IsColor32(ITypeSymbol type) =>
            type.ContainingAssembly.Name == "UnityEngine.CoreModule" && type.ToDisplayString() == "UnityEngine.Color32";

        public static IEnumerable<IFieldSymbol> Fields(ITypeSymbol type) =>
            type.GetMembers().OfType<IFieldSymbol>().Where(f => !f.IsStatic &&
                (f.CorrespondingTupleField == null || SymbolEqualityComparer.Default.Equals(f, f.CorrespondingTupleField)) &&
                (!IsColor32(type) || f.DeclaredAccessibility == Accessibility.Public));

        private static string Display(ITypeSymbol type) => type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

        // Metadata numbers the enclosing type parameters before the nested type's own.
        private static IEnumerable<string> LayoutArguments(ITypeSymbol type)
        {
            if (type.ContainingType != null)
                foreach (var argument in LayoutArguments(type.ContainingType))
                    yield return argument;
            if (type is INamedTypeSymbol named)
                foreach (var argument in named.TypeArguments)
                    yield return Display(argument);
        }

        public void Add(CppGenerationContext context, TypeToGenerate item, GeneratedResult result)
        {
            AbiType Describe(ITypeSymbol type) => new(Display(type), Interop.DetermineTypeKind(context, type));
            if (_contract != null)
                throw new InvalidOperationException("Cannot add types after sealing the ABI.");
            var native = result.CppDeclaration.Type;
            string name = native.GetFullyQualifiedName();
            if (native.EnumUnderlyingType != null)
                _enums.Add(new(name, native.EnumUnderlyingType.GetFullyQualifiedName(), item.EnumValues.Select(value =>
                    $"{value.Name}={Convert.ToString(value.ConstantValue, CultureInfo.InvariantCulture)}").ToArray()));
            if (native.Kind == InteropTypeKind.BlittableStruct)
            {
                _includes.Add(native);
                _layouts.Add(new(Display(item.Type), name, item.Type.ContainingAssembly.Name,
                    ReferencedLayouts.FullName(item.Type), LayoutArguments(item.Type).ToArray(), IsColor32(item.Type),
                    Fields(item.Type).Select(f => new AbiField(f.MetadataName, Display(f.Type),
                        CSharpTypeUtility.GetFieldName(f), CanTakeAddress(f))).ToArray()));
            }
            foreach (var field in item.Fields)
                _accessors.Add(new(field.MetadataName, Display(field.Type), name + "." + field.MetadataName, CanTakeAddress(field)));
            foreach (var method in item.MethodsImplementedInCpp.Concat(item.Callbacks()))
                _methods.Add(new(item.MethodsImplementedInCpp.Contains(method) ? AbiDirection.Export : AbiDirection.Callback,
                    name, method.MetadataName, method.TypeArguments.Select(Display).ToArray(),
                    method.Parameters.Select(p => Describe(p.Type)).ToArray(), Describe(method.ReturnType)));
            if (result.CppImplementationInvoker != null)
                _exports.AddRange(result.CppImplementationInvoker.Functions.Select(f => f.Signature));
        }

        public AbiContract Seal(IEnumerable<GeneratedInitFunction> functions) =>
            _contract ??= new AbiContract(_methods.ToArray(),
                _layouts.OrderBy(l => l.NativeName, StringComparer.Ordinal).ToArray(), _enums.ToArray(),
                _accessors.ToArray(), _exports.ToArray(), functions
                    .Select(f => new AbiCallback(f.CppName, f.CSharpName, f.CppTypeSignature)).ToArray());

        public void IncludeLayouts(ISet<string> includes)
        {
            includes.Add("<cstddef>");
            foreach (var native in _includes.OrderBy(t => t.GetFullyQualifiedName(), StringComparer.Ordinal))
                native.AddSourceIncludesToSet(includes);
        }
    }

    internal static class LayoutProbes
    {
        public static IEnumerable<string> Probes(this AbiContract contract)
        {
            int i = 0;
            foreach (var layout in contract.Layouts)
            {
                string type = layout.ManagedName;
                yield return $"[StructLayout(LayoutKind.Sequential)] private struct Probe{i++} {{ public byte prefix; public {type} value; }}";
            }
        }

        public static IEnumerable<string> ManagedMeasurements(this AbiContract contract)
        {
            int i = 0, slot = contract.Callbacks.Length;
            string Write(string expr) => $"Marshal.WriteIntPtr(memory, {slot++} * sizeof(IntPtr), (IntPtr)({expr}));";
            foreach (var layout in contract.Layouts)
            {
                string type = layout.ManagedName;
                string probe = "probe" + i;
                yield return $"Probe{i++} {probe} = default;";
                if (!layout.ColorOverlay)
                    yield return $"if (!typeof({type}).IsLayoutSequential) throw new TypeLoadException(\"Expected sequential layout for {type}.\");";
                yield return Write($"sizeof({type})");
                yield return Write($"(byte*)&{probe}.value - (byte*)&{probe}");
                foreach (var field in layout.Fields)
                {
                    if (field.Addressable)
                        yield return Write($"(byte*)&{probe}.value.@{field.ManagedName} - (byte*)&{probe}.value");
                    else
                    {
                        // The marshaler can expand bool fields. Unity reports the
                        // actual managed byte offset, including for backing fields.
                        string name = Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatLiteral(field.ManagedName, true);
                        string info = $"typeof({type}).GetField({name}, global::System.Reflection.BindingFlags.Instance | global::System.Reflection.BindingFlags.NonPublic | global::System.Reflection.BindingFlags.Public)";
                        yield return Write($"global::{BridgeAbi.UnityUnsafe}.GetFieldOffset({info})");
                    }
                }
            }
        }

        public static IEnumerable<string> NativeChecks(this AbiContract contract)
        {
            int i = 0, slot = contract.Callbacks.Length;
            string Check(string expr) =>
                $"if (reinterpret_cast<std::uintptr_t>(functionPointers[{slot++}]) != {expr}) return 0;";
            foreach (var layout in contract.Layouts)
            {
                string type = "Layout" + i++;
                yield return $"using {type} = {layout.NativeName};";
                yield return Check($"sizeof({type})");
                yield return Check($"alignof({type})");
                foreach (var field in layout.Fields)
                    yield return Check($"offsetof({type}, {field.NativeName})");
            }
        }
    }
}

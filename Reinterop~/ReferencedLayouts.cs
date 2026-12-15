using Microsoft.CodeAnalysis;
using System.Reflection;
using System.Reflection.Metadata;

namespace Reinterop
{
    // Cache only for this generator invocation. The compiler owns the metadata.
    internal sealed class ReferencedLayouts
    {
        private readonly Compilation _compilation;
        private readonly Dictionary<IModuleSymbol, Dictionary<string, TypeDefinition>> _types = new(SymbolEqualityComparer.Default);
        private readonly Dictionary<ITypeSymbol, bool> _verified = new(SymbolEqualityComparer.Default);

        public ReferencedLayouts(Compilation compilation) => _compilation = compilation;

        // MetadataImportOptions.All can reveal fields hidden from the analyzer.
        // Keep its opaque choices, but always revalidate direct layouts.
        public void PreserveOpaque(ITypeSymbol type) => _verified[type] = false;

        public bool Supports(ITypeSymbol type)
        {
            // Tuple syntax has a source location even when System.ValueTuple
            // is defined in a referenced assembly with automatic layout.
            if (!type.IsTupleType && type.Locations.Any(l => l.IsInSource))
                return true;
            if (!_verified.TryGetValue(type, out bool supported))
                _verified[type] = supported = Check(type);
            return supported;
        }

        internal static string FullName(ITypeSymbol type)
        {
            if (type.ContainingType != null)
                return FullName(type.ContainingType) + "+" + type.MetadataName;
            // C# display names escape keywords, but CLR metadata names do not.
            var segments = new Stack<string>();
            segments.Push(type.MetadataName);
            for (var ns = type.ContainingNamespace; !ns.IsGlobalNamespace; ns = ns.ContainingNamespace)
                segments.Push(ns.MetadataName);
            return string.Join(".", segments);
        }

        private bool Check(ITypeSymbol type)
        {
            if (_compilation.GetMetadataReference(type.ContainingAssembly) is not PortableExecutableReference reference ||
                reference.GetMetadata() is not AssemblyMetadata assembly)
                return false;
            var module = assembly.GetModules().FirstOrDefault(m => m.Name == type.ContainingModule.Name);
            if (module == null)
                return false;
            var reader = module.GetMetadataReader();
            if (!_types.TryGetValue(type.ContainingModule, out var types))
            {
                types = new(StringComparer.Ordinal);
                foreach (var handle in reader.TypeDefinitions)
                {
                    var definition = reader.GetTypeDefinition(handle);
                    types[MetadataLayout.FullName(reader, definition)] = definition;
                }
                _types.Add(type.ContainingModule, types);
            }
            if (!types.TryGetValue(FullName(type), out var def))
                return false;
            var layout = MetadataLayout.Read(reader, def);
            return layout.Supports(BridgeAbi.IsColor32(type)) &&
                (BridgeAbi.IsColor32(type) || layout.Fields.Select(f => f.Name)
                .SequenceEqual(BridgeAbi.Fields(type).Select(f => f.MetadataName)));
        }
    }
}

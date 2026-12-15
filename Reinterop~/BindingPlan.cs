using Microsoft.CodeAnalysis;
using System.Runtime.Serialization;

namespace Reinterop
{
    // Selection metadata only. No C++ bodies, output paths or reference paths.
    [DataContract]
    internal sealed record BindingType(
        [property: DataMember] string Assembly,
        [property: DataMember] string Name,
        [property: DataMember] int Parent,
        [property: DataMember] int[] Arguments,
        [property: DataMember(EmitDefaultValue = false)] string?[]? TupleNames = null,
        [property: DataMember(EmitDefaultValue = false)] bool Opaque = false);

    [DataContract]
    internal sealed record BindingMember(
        [property: DataMember] int Owner,
        [property: DataMember] string Id,
        [property: DataMember] int[] Arguments,
        [property: DataMember] bool Export,
        [property: DataMember] bool Getter,
        [property: DataMember] bool Setter);

    [DataContract]
    internal sealed record BindingSelection(
        [property: DataMember] int Type,
        [property: DataMember] BindingMember[] Members,
        [property: DataMember] bool HasImplementation);

    [DataContract]
    internal sealed record BindingPlan(
        [property: DataMember] string BaseNamespace,
        [property: DataMember] string NativeLibrary,
        [property: DataMember] string[] NonBlittable,
        [property: DataMember] BindingType[] Types,
        [property: DataMember] BindingSelection[] Selections)
    {
        public static BindingPlan Capture(CppGenerationContext options, IEnumerable<TypeToGenerate> items)
        {
            var types = new List<BindingType>();
            var indices = new Dictionary<ITypeSymbol, int>(SymbolEqualityComparer.Default);
            int Index(ITypeSymbol type)
            {
                if (indices.TryGetValue(type, out int index))
                    return index;
                BindingType entry;
                if (type is IArrayTypeSymbol array)
                    entry = new("", "[]", Index(array.ElementType), Array.Empty<int>());
                else if (type is IPointerTypeSymbol pointer)
                    entry = new("", "*", Index(pointer.PointedAtType), Array.Empty<int>());
                else
                {
                    if (type is not INamedTypeSymbol named || named.ContainingAssembly == null)
                        throw new NotSupportedException($"Cannot bind type '{type}' from compiled metadata.");
                    int parent = named.ContainingType == null ? -1 : Index(named.ContainingType);
                    entry = new(named.ContainingAssembly.Name, parent < 0 ? ReferencedLayouts.FullName(named) : named.MetadataName,
                        parent, named.TypeArguments.Select(Index).ToArray(),
                        named.IsTupleType ? named.TupleElements.Select(e => e.IsImplicitlyDeclared ? null : e.Name).ToArray() : null,
                        named.TypeKind == TypeKind.Struct &&
                            Interop.DetermineTypeKind(options, named) == InteropTypeKind.NonBlittableStructWrapper);
                }
                indices.Add(type, types.Count);
                types.Add(entry);
                return types.Count - 1;
            }

            BindingMember Member(ISymbol member, bool export) =>
                new(Index(member.ContainingType), member.OriginalDefinition.GetDocumentationCommentId()
                    ?? throw new NotSupportedException($"Cannot identify member '{member}' in compiled metadata."),
                    member is IMethodSymbol m ? m.TypeArguments.Select(Index).ToArray() : Array.Empty<int>(), export,
                    member is IPropertySymbol { GetMethod: not null },
                    member is IPropertySymbol { SetMethod: not null });

            var selections = items.Select(item => new BindingSelection(Index(item.Type),
                item.Constructors.Cast<ISymbol>().Concat(item.Methods).Concat(item.Properties)
                    .Concat(item.Fields).Concat(item.Events).Select(m => Member(m, false))
                    .Concat(item.MethodsImplementedInCpp.Select(m => Member(m, true))).ToArray(),
                item.ImplementationClassName != null)).ToArray();
            return new(options.BaseNamespace, options.NativeLibraryName,
                options.NonBlittableTypes.OrderBy(t => t, StringComparer.Ordinal).ToArray(), types.ToArray(), selections);
        }
    }
}

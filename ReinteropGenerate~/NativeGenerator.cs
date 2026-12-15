using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Reinterop;

// The input assembly is a metadata reference. Never load it into the runtime.
public static class NativeGenerator
{
    public static ulong Generate(PortableExecutableReference input, IEnumerable<MetadataReference> references,
        string output, CancellationToken cancellation = default) =>
        Generate(input, references, output, out _, cancellation);

    public static ulong Generate(PortableExecutableReference input, IEnumerable<MetadataReference> references,
        string output, out string generation, CancellationToken cancellation = default)
    {
        var compilation = CSharpCompilation.Create("ReinteropMetadata", references: references.Prepend(input),
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,
                metadataImportOptions: MetadataImportOptions.All, allowUnsafe: true));
        var assembly = compilation.GetAssemblyOrModuleSymbol(input) as IAssemblySymbol
            ?? throw new InvalidDataException("Expected a managed assembly.");

        T Constant<T>(string type, string field)
        {
            var symbol = assembly.GetTypeByMetadataName("Reinterop." + type)?.GetMembers(field).OfType<IFieldSymbol>().SingleOrDefault();
            return symbol?.ConstantValue is T value ? value :
                throw new InvalidDataException($"Missing {type}.{field}. Recompile the unstripped assembly with the matching Reinterop analyzer.");
        }

        var plan = ContractEncoding.Decode<BindingPlan>(Constant<string>("NativePlan", "V1"));
        var context = new CppGenerationContext(compilation, emitNative: true, bridgeAssembly: assembly) {
            BaseNamespace = plan.BaseNamespace, NativeLibraryName = plan.NativeLibrary
        };
        context.NonBlittableTypes.UnionWith(plan.NonBlittable);
        var generator = new CodeGenerator(context);
        var results = new List<GeneratedResult>();
        foreach (var item in Bind(context, plan))
        {
            cancellation.ThrowIfCancellationRequested();
            if (generator.GenerateType(item) is { } result) results.Add(result);
        }

        var contract = context.Abi.Seal(GeneratedInit.Merge(results.Select(r => r.Init)).Functions);
        ulong expected = Constant<ulong>("ReinteropInitializer", "AbiFingerprint");
        ulong actual = contract.Fingerprint();
        if (actual != expected || contract.SlotCount != Constant<int>("ReinteropInitializer", "AbiSlotCount"))
            throw new InvalidDataException($"Reconstructed ABI {actual} differs from compiled ABI {expected}. Check the target assembly and references.");

        generation = NativePublication.Publish(Path.GetFullPath(output), NativeEmitter.DistributeToSourceFiles(context, results), cancellation);
        return actual;
    }

    private static IEnumerable<TypeToGenerate> Bind(CppGenerationContext context, BindingPlan plan)
    {
        var compilation = context.Compilation;
        var assemblies = compilation.SourceModule.ReferencedAssemblySymbols
            .GroupBy(a => a.Name).ToDictionary(g => g.Key, g => g.First());
        var types = new List<ITypeSymbol>();
        foreach (var key in plan.Types)
        {
            if (key.Assembly.Length == 0)
            {
                var element = types[key.Parent];
                types.Add(key.Name == "[]" ? compilation.CreateArrayTypeSymbol(element) : compilation.CreatePointerTypeSymbol(element));
                continue;
            }
            if (!assemblies.TryGetValue(key.Assembly, out var owner))
                throw new InvalidDataException($"Missing reference {key.Assembly} for {key.Name}.");
            var type = key.Parent < 0 ? owner.GetTypeByMetadataName(key.Name) :
                types[key.Parent].GetTypeMembers().SingleOrDefault(t => t.MetadataName == key.Name);
            if (type == null)
                throw new InvalidDataException($"Missing type {key.Assembly}/{key.Name}.");
            if (key.Arguments.Length != 0)
                type = type.Construct(key.Arguments.Select(i => types[i]).ToArray());
            if (key.TupleNames != null)
                type = compilation.CreateTupleTypeSymbol(type, key.TupleNames.ToImmutableArray());
            if (key.Opaque)
                context.Layouts.PreserveOpaque(type);
            types.Add(type);
        }

        var items = new Dictionary<ITypeSymbol, TypeToGenerate>(SymbolEqualityComparer.Default);
        var members = new Dictionary<int, ILookup<string?, ISymbol>>();
        foreach (var selection in plan.Selections)
        {
            var type = types[selection.Type];
            var item = new TypeToGenerate(type);
            items.Add(type, item);
            if (selection.HasImplementation)
            {
                var args = type.GetAttributes().Single(a => a.AttributeClass?.ToDisplayString() ==
                    "Reinterop.ReinteropNativeImplementationAttribute").ConstructorArguments;
                item.ImplementationClassName = (string)args[0].Value!;
                item.ImplementationHeaderName = (string)args[1].Value!;
                item.ImplementationStaticOnly = (bool)args[2].Value!;
            }
            if (type.TypeKind == TypeKind.Enum)
                item.EnumValues.UnionWith(type.GetMembers().OfType<IFieldSymbol>().Where(f => f.IsConst));

            foreach (var binding in selection.Members)
            {
                var owner = types[binding.Owner];
                if (!members.TryGetValue(binding.Owner, out var lookup))
                {
                    lookup = owner.GetMembers().ToLookup(m => m.OriginalDefinition.GetDocumentationCommentId());
                    members.Add(binding.Owner, lookup);
                }
                var member = lookup[binding.Id].SingleOrDefault();
                switch (member)
                {
                    case IMethodSymbol method:
                        if (binding.Arguments.Length != 0)
                            method = method.Construct(binding.Arguments.Select(i => types[i]).ToArray());
                        if (binding.Export) item.MethodsImplementedInCpp.Add(method);
                        else if (method.MethodKind == MethodKind.Constructor) item.Constructors.Add(method);
                        else item.Methods.Add(method);
                        break;
                    case IFieldSymbol field: item.Fields.Add(field); break;
                    case IPropertySymbol property:
                        item.Properties.Add(property);
                        if (!binding.Getter && property.GetMethod != null) item.ExcludedAccessors.Add(property.GetMethod);
                        if (!binding.Setter && property.SetMethod != null) item.ExcludedAccessors.Add(property.SetMethod);
                        break;
                    case IEventSymbol evt: item.Events.Add(evt); break;
                    default: throw new InvalidDataException($"Missing {binding.Id} on {owner}.");
                }
            }
        }
        foreach (var item in items.Values) InheritanceChainer.Chain(item, items);
        return items.Values;
    }
}

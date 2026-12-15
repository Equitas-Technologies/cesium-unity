using Microsoft.CodeAnalysis;
using System.Text;

namespace Reinterop
{
    internal class CodeGenerator
    {
        public readonly CppGenerationContext Options;

        public CodeGenerator(CppGenerationContext options)
        {
            this.Options = options;
        }

        public GeneratedResult? GenerateType(TypeToGenerate item)
        {
            GeneratedResult? result = null;

            CppType itemType = CppType.FromCSharp(this.Options, item.Type);
            if (itemType.Kind == InteropTypeKind.Enum || itemType.Kind == InteropTypeKind.EnumFlags)
                result = GenerateEnum(item, itemType);
            else if (itemType.Kind == InteropTypeKind.ClassWrapper || itemType.Kind == InteropTypeKind.BlittableStruct || itemType.Kind == InteropTypeKind.NonBlittableStructWrapper || itemType.Kind == InteropTypeKind.Delegate)
                result = GenerateClassOrStruct(item, itemType);
            else
                result = null;

            foreach (ICustomGenerator customGenerator in this.Options.CustomGenerators)
            {
                result = customGenerator.Generate(this.Options, item, result);
            }

            if (result != null)
                Options.Abi.Add(Options, item, result);
            return result;
        }

        private GeneratedResult? GenerateClassOrStruct(TypeToGenerate item, CppType itemType)
        {
            GeneratedResult result = new GeneratedResult(itemType);

            if (Options.EmitNative)
            {
                Interop.GenerateForType(this.Options, item, result);
                CppHandleManagement.Generate(this.Options, item, result);
            }
            Constructors.Generate(this.Options, item, result);
            if (Options.EmitNative)
                Casts.Generate(this.Options, item, result);

            // Generate properties and methods throughout the whole inheritance hierarchy.
            TypeToGenerate? current = item;
            while (current != null)
            {
                Properties.Generate(this.Options, item, current, result);
                Methods.Generate(this.Options, item, current, result);
                Events.Generate(this.Options, item, current, result);
                Fields.Generate(this.Options, item, current, result);
                current = current.BaseClass;
            }

            // If this class has partial methods that are meant to be implemented in C++,
            // generate the necessary bindings.
            if (item.ImplementationClassName != null)
            {
                // TODO: parse out namespaces? Require user to specify them separately?
                CppType implementationType = new CppType(InteropTypeKind.Unknown, Array.Empty<string>(), item.ImplementationClassName, null, 0, item.ImplementationHeaderName);
                result.CppImplementationInvoker = new GeneratedCppImplementationInvoker(implementationType);
                result.CSharpPartialMethodDefinitions = new GeneratedCSharpPartialMethodDefinitions(CSharpType.FromSymbol(this.Options, item.Type));

                MethodsImplementedInCpp.Generate(this.Options, item, result);
            }

            return result;
        }

        private GeneratedResult? GenerateEnum(TypeToGenerate item, CppType itemType)
        {
            GeneratedResult result = new GeneratedResult(itemType);

            if (!Options.EmitNative) return result;
            foreach (IFieldSymbol enumValue in item.EnumValues)
            {
                string literal = enumValue.ConstantValue switch
                {
                    ulong u => u.ToString(System.Globalization.CultureInfo.InvariantCulture) + "ULL",
                    long l when l == long.MinValue => "(-9223372036854775807LL - 1)",
                    _ => Convert.ToString(enumValue.ConstantValue, System.Globalization.CultureInfo.InvariantCulture)
                };
                result.CppDeclaration.Elements.Add(new(Content: $"{enumValue.Name} = {literal},"));
            }

            return result;
        }

        public static IEnumerable<(string Hint, string Content)> ManagedSources(CppGenerationContext cppContext, IEnumerable<GeneratedResult?> results)
        {
            GeneratedInit combinedInit = GeneratedInit.Merge(results.Select(result => result == null ? new GeneratedInit() : result.Init));
            yield return ("ReinteropInitializer", combinedInit.ToCSharpSourceFileString(cppContext));

            foreach (GeneratedResult? result in results)
            {
                if (result == null)
                    continue;

                GeneratedCSharpPartialMethodDefinitions? partialMethods = result.CSharpPartialMethodDefinitions;
                if (partialMethods == null || partialMethods.Methods.Count == 0)
                    continue;

                string identity = partialMethods.Type.Symbol!.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                using var sha = System.Security.Cryptography.SHA256.Create();
                string digest = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(identity))).Replace("-", "");
                string prefix = new string(partialMethods.Type.Symbol.Name.Take(32)
                    .Select(c => c <= 127 && char.IsLetterOrDigit(c) ? c : '_').ToArray());
                string hint = prefix + "-" + digest;
                yield return ("Reinterop-" + hint, partialMethods.ToSourceFileString());
            }
        }
    }
}

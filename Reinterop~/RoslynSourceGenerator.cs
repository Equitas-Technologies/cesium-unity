using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Reinterop
{
    [Generator]
    internal class RoslynSourceGenerator : ISourceGenerator
    {
        public void Initialize(GeneratorInitializationContext context)
        {
            context.RegisterForSyntaxNotifications(() => new ReinteropSyntaxReceiver());
        }

        public void Execute(GeneratorExecutionContext context)
        {
            ReinteropSyntaxReceiver receiver = (ReinteropSyntaxReceiver)context.SyntaxReceiver!;

            if (receiver.Candidates.Count == 0)
                return;

            var options = (CSharpParseOptions)context.ParseOptions;
            SyntaxTree Parse(string source) => CSharpSyntaxTree.ParseText(SourceText.From(source), options);
            // Roslyn 3.8 does not expose post-initialization sources to Execute.
            var compilation = context.Compilation.AddSyntaxTrees(
                Parse(CSharpReinteropAttribute.Source),
                Parse(CSharpReinteropNativeImplementationAttribute.Source),
                Parse(CSharpObjectHandleUtility.Source),
                Parse(CSharpReinteropException.Source));

            var configuration = compilation.GetTypeByMetadataName("Reinterop.ReinteropAttribute");
            var implementation = compilation.GetTypeByMetadataName("Reinterop.ReinteropNativeImplementationAttribute");
            var implementations = new List<(INamedTypeSymbol Type, AttributeData Attribute)>();
            foreach (var declaration in receiver.Candidates)
            {
                var model = compilation.GetSemanticModel(declaration.SyntaxTree);
                if (!(model.GetDeclaredSymbol(declaration) is INamedTypeSymbol type))
                    continue;

                foreach (var attribute in type.GetAttributes())
                {
                    var syntax = attribute.ApplicationSyntaxReference?.GetSyntax();
                    if (syntax == null || syntax.SyntaxTree != declaration.SyntaxTree || !declaration.Span.Contains(syntax.Span))
                        continue;
                    if (declaration is ClassDeclarationSyntax config && SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, configuration))
                    {
                        if (!receiver.ReadConfiguration(config))
                        {
                            Error(context, syntax.GetLocation(), "Define Reinterop configuration fields once in a single file.");
                            return;
                        }
                    }
                    else if (SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, implementation))
                        implementations.Add((type, attribute));
                }
            }
            if (implementations.Count == 0 && receiver.ExposeToCppMethods.Count == 0)
                return;

            CSharpReinteropAttribute.Generate(context);
            CSharpReinteropNativeImplementationAttribute.Generate(context);
            CSharpObjectHandleUtility.Generate(context);
            CSharpReinteropException.Generate(context);

            foreach (var helper in new[] { "Reinterop.ObjectHandleUtility", "Reinterop.ReinteropException" })
            {
                var type = compilation.GetTypeByMetadataName(helper)!;
                foreach (var method in type.GetMembers("ExposeToCPP").OfType<IMethodSymbol>())
                    foreach (var reference in method.DeclaringSyntaxReferences)
                        receiver.ExposeToCppMethods.Add((MethodDeclarationSyntax)reference.GetSyntax());
            }

            Dictionary<string, object> properties = new Dictionary<string, object>();
            foreach (var property in receiver.Properties)
            {
                string name = property.Key;
                ExpressionSyntax expression = property.Value;

                SemanticModel semanticModel = compilation.GetSemanticModel(expression.SyntaxTree);
                Optional<object?> value = semanticModel.GetConstantValue(expression);
                if (value.HasValue && value.Value != null)
                {
                    properties.Add(name, value.Value);
                }
            }

            CodeGenerator codeGenerator = CreateCodeGenerator(context.AnalyzerConfigOptions, properties, compilation);

            List<IEnumerable<TypeToGenerate>> typesToGenerate = new List<IEnumerable<TypeToGenerate>>();

            foreach (MethodDeclarationSyntax exposeMethod in receiver.ExposeToCppMethods)
            {
                SemanticModel semanticModel = compilation.GetSemanticModel(exposeMethod.SyntaxTree);
                ExposeToCppSyntaxWalker walker = new ExposeToCppSyntaxWalker(codeGenerator.Options, semanticModel);
                walker.Visit(exposeMethod);
                if (walker.GenerationItems.Keys.Any(UnsupportedArray))
                {
                    Error(context, exposeMethod.GetLocation(), "Only single-dimensional, non-jagged arrays are supported.");
                    return;
                }
                typesToGenerate.Add(walker.GenerationItems.Values);
            }

            // Give custom generators a chance to add dependencies.
            foreach (ICustomGenerator customGenerator in codeGenerator.Options.CustomGenerators)
            {
                IEnumerable<TypeToGenerate> dependencies = customGenerator.GetDependencies(codeGenerator.Options);
                typesToGenerate.Add(dependencies);
            }

            var exports = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (type, attribute) in implementations)
            {
                var syntax = attribute.ApplicationSyntaxReference!.GetSyntax();
                if (type.TypeKind != TypeKind.Class || type.IsGenericType || type.ContainingType != null)
                {
                    Error(context, syntax.GetLocation(), "Native implementations require a top-level, non-generic partial class.");
                    return;
                }
                var args = attribute.ConstructorArguments;
                if (args.Length != 3 || !(args[0].Value is string implClass) || string.IsNullOrWhiteSpace(implClass) ||
                    !(args[1].Value is string header) || string.IsNullOrWhiteSpace(header) || !(args[2].Value is bool staticOnly))
                {
                    Error(context, syntax.GetLocation(), "Expected a native class name, header and optional staticOnly boolean.");
                    return;
                }

                var walker = new ExposeToCppSyntaxWalker(codeGenerator.Options, compilation.GetSemanticModel(syntax.SyntaxTree));
                var item = walker.AddType(type);
                item.ImplementationClassName = implClass;
                item.ImplementationHeaderName = header;
                item.ImplementationStaticOnly = staticOnly;

                string prefix = CppType.FromCSharp(codeGenerator.Options, type).GetFullyQualifiedName(false).Replace("::", "_");
                foreach (var method in type.GetMembers().OfType<IMethodSymbol>())
                {
                    if (method.PartialImplementationPart != null)
                        continue;
                    if (!method.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is MethodDeclarationSyntax m &&
                        m.Modifiers.Any(SyntaxKind.PartialKeyword) && m.Body == null && m.ExpressionBody == null))
                        continue;

                    if (method.IsGenericMethod || method.ReturnsByRef || method.ReturnsByRefReadonly ||
                        method.Parameters.Any(p => p.RefKind != RefKind.None) || !exports.Add(prefix + "_" + method.Name))
                    {
                        Error(context, method.Locations.First(), $"Native partial method '{method.Name}' cannot be generic, overloaded or use by-reference parameters or returns.");
                        return;
                    }
                    foreach (var wireType in method.Parameters.Select(p => p.Type).Append(method.ReturnType))
                    {
                        if (UnsupportedArray(wireType))
                        {
                            Error(context, method.Locations.First(), "Only single-dimensional, non-jagged arrays are supported.");
                            return;
                        }
                        walker.AddType(wireType);
                    }
                    item.MethodsImplementedInCpp.Add(method);
                }
                typesToGenerate.Add(walker.GenerationItems.Values);
            }

            // Create a unique entry for each type
            var typeDictionary = TypeToGenerate.Combine(typesToGenerate);

            if (typeDictionary.Keys.Any(UnsupportedArray))
            {
                Error(context, Location.None, "A bridge dependency uses an unsupported array shape.");
                return;
            }

            // Dependency discovery unwraps Nullable<T>. Validate the original
            // signatures while we can still point to the offending declaration.
            bool UnsupportedNullable(ITypeSymbol type)
            {
                if (type is IArrayTypeSymbol array)
                    return UnsupportedNullable(array.ElementType);
                if (type is not INamedTypeSymbol named)
                    return false;
                if (named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
                    return !CppType.SupportsOptional(CppType.FromCSharp(codeGenerator.Options, named.TypeArguments[0]));
                return named.TypeArguments.Any(UnsupportedNullable);
            }

            foreach (var item in typeDictionary.Values)
            {
                foreach (var method in item.MethodsImplementedInCpp.Concat(item.Callbacks()))
                {
                    var invalid = method.Parameters.Select(p => p.Type).Append(method.ReturnType)
                        .Concat(method.TypeArguments).FirstOrDefault(UnsupportedNullable);
                    if (invalid != null)
                    {
                        Error(context, method.Locations.FirstOrDefault() ?? Location.None,
                            $"Unsupported nullable type '{invalid}' in '{method.Name}'. Nullable values require a primitive or a direct-layout struct.");
                        return;
                    }
                }
                foreach (var field in item.Fields.Where(f => UnsupportedNullable(f.Type)))
                {
                    Error(context, field.Locations.FirstOrDefault() ?? Location.None,
                        $"Unsupported nullable field '{field.Name}'. Nullable values require a primitive or a direct-layout struct.");
                    return;
                }
            }

            // Process the generation items, for example, linking them together.
            foreach (TypeToGenerate item in typeDictionary.Values)
            {
                InheritanceChainer.Chain(item, typeDictionary);
            }

            List<GeneratedResult> generatedResults = new List<GeneratedResult>();
            foreach (TypeToGenerate item in typeDictionary.Values)
            {
                GeneratedResult? result = codeGenerator.GenerateType(item);
                if (result != null)
                    generatedResults.Add(result);
            }

            var managed = CodeGenerator.ManagedSources(codeGenerator.Options, generatedResults).ToArray();
            foreach (var source in managed)
                context.AddSource(source.Hint, source.Content);

            // Preserve semantic selections only. The standalone generator binds
            // these against the completed assembly, after all generators run.
            BindingPlan plan;
            try
            {
                plan = BindingPlan.Capture(codeGenerator.Options, typeDictionary.Values);
            }
            catch (NotSupportedException e)
            {
                Error(context, receiver.Candidates.First().GetLocation(), e.Message);
                return;
            }
            context.AddSource("ReinteropNativePlan", $$"""
                namespace Reinterop
                {
                    internal static class NativePlan
                    {
                        internal const string V1 = "{{ContractEncoding.Encode(plan)}}";
                    }
                }
                """);
        }

        private static bool UnsupportedArray(ITypeSymbol type) =>
            type is IArrayTypeSymbol array ? array.Rank != 1 || array.ElementType is IArrayTypeSymbol || UnsupportedArray(array.ElementType) :
            type is INamedTypeSymbol named && named.TypeArguments.Any(UnsupportedArray);

        private static readonly DiagnosticDescriptor InvalidBridge = new DiagnosticDescriptor(
            "REI001", "Invalid Reinterop bridge", "{0}", "Reinterop", DiagnosticSeverity.Error, true);

        private static void Error(GeneratorExecutionContext context, Location location, string reason) =>
            context.ReportDiagnostic(Diagnostic.Create(InvalidBridge, location, reason));

        private static readonly string[] ConfigurationPropertyNames = { "BaseNamespace", "NativeLibraryName", "NonBlittableTypes" };

        private CodeGenerator CreateCodeGenerator(AnalyzerConfigOptionsProvider options, IDictionary<string, object> properties, Compilation compilation)
        {
            Dictionary<string, object> mergedProperties = new Dictionary<string, object>(properties);

            CppGenerationContext cppContext = new CppGenerationContext(compilation);

            string? baseNamespace;
            if (options.GlobalOptions.TryGetValue("base_namespace", out baseNamespace))
                mergedProperties["BaseNamespace"] = baseNamespace;

            string? nativeLibraryName;
            if (options.GlobalOptions.TryGetValue("native_library_name", out nativeLibraryName))
                mergedProperties["NativeLibraryName"] = nativeLibraryName;

            string? nonBlittableTypes;
            if (options.GlobalOptions.TryGetValue("non_blittable_types", out nonBlittableTypes))
                mergedProperties["NonBlittableTypes"] = nonBlittableTypes;

            object? value;

            if (mergedProperties.TryGetValue("BaseNamespace", out value))
                baseNamespace = value.ToString();
            else
                baseNamespace = "DotNet";

            if (mergedProperties.TryGetValue("NativeLibraryName", out value))
                nativeLibraryName = value.ToString();
            else
                nativeLibraryName = "ReinteropNative";

            if (mergedProperties.TryGetValue("NonBlittableTypes", out value))
                nonBlittableTypes = value.ToString();
            else
                nonBlittableTypes = "";

            cppContext.BaseNamespace = baseNamespace;
            cppContext.NativeLibraryName = nativeLibraryName;
            cppContext.NonBlittableTypes.UnionWith(nonBlittableTypes.Split(',').Select(t => t.Trim()));

            return new CodeGenerator(cppContext);
        }

        private class ReinteropSyntaxReceiver : ISyntaxReceiver
        {
            public readonly List<MethodDeclarationSyntax> ExposeToCppMethods = new();
            public readonly List<TypeDeclarationSyntax> Candidates = new();
            public readonly Dictionary<string, ExpressionSyntax> Properties = new();
            public string? PropertiesPath;

            public void OnVisitSyntaxNode(SyntaxNode node)
            {
                if (node is TypeDeclarationSyntax declaration && declaration.AttributeLists.Count > 0)
                    Candidates.Add(declaration);
            }

            public bool ReadConfiguration(ClassDeclarationSyntax classSyntax)
            {
                // A C# class containing a method that identifies what types, methods, properties, etc. should be accessible from C++.
                foreach (MemberDeclarationSyntax memberSyntax in classSyntax.Members)
                {
                    // Fields may be configuration properties, store them to be resolved later.
                    FieldDeclarationSyntax? fieldSyntax = memberSyntax as FieldDeclarationSyntax;
                    if (fieldSyntax != null)
                    {
                        foreach (var variable in fieldSyntax.Declaration.Variables)
                        {
                            string name = variable.Identifier.Text;
                            if (Array.IndexOf(ConfigurationPropertyNames, name) < 0)
                                continue;

                            ExpressionSyntax? expression = variable.Initializer?.Value;
                            if (expression == null)
                                continue;

                            string path = expression.SyntaxTree.FilePath;
                            if ((PropertiesPath != null && PropertiesPath != path) || Properties.ContainsKey(name))
                                return false;

                            PropertiesPath = path;
                            Properties.Add(name, expression);
                        }
                    }

                    MethodDeclarationSyntax? methodSyntax = memberSyntax as MethodDeclarationSyntax;
                    if (methodSyntax == null)
                        continue;

                    if (string.Equals(methodSyntax.Identifier.Text, "ExposeToCPP", StringComparison.InvariantCultureIgnoreCase))
                        ExposeToCppMethods.Add(methodSyntax);
                }
                return true;
            }
        }
    }
}

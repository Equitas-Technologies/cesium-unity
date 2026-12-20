using Microsoft.CodeAnalysis;

namespace Reinterop
{
    internal class Fields
    {
        public static void Generate(CppGenerationContext context, TypeToGenerate mainItem, TypeToGenerate currentItem, GeneratedResult result)
        {
            if (result.CppDeclaration.Type.Kind == InteropTypeKind.BlittableStruct)
            {
                // For blittable value types, include every field (not just the used ones).
                // But don't generate fields for base classes.
                if (context.EmitNative && mainItem == currentItem)
                    GenerateEveryField(context, mainItem, result);
            }
            else
            {
                // For other types, generate accessors for the fields we actually need.
                GenerateFieldAccessors(context, mainItem, currentItem, result);
            }
        }

        private static void GenerateEveryField(CppGenerationContext context, TypeToGenerate item, GeneratedResult result)
        {
            // Color32 overlays a private word on its public RGBA bytes.
            // Emit only the channels but retain the word's alignment.
            if (BridgeAbi.IsColor32(item.Type))
                result.CppDeclaration.Alignment = 4;
            foreach (var field in BridgeAbi.Fields(item.Type))
                GenerateField(context, field, result);
        }

        private static void GenerateField(CppGenerationContext context, IFieldSymbol field, GeneratedResult result)
        {
            string fieldName = CSharpTypeUtility.GetFieldName(field);
            bool isPrivate = CSharpTypeUtility.GetFieldIsPrivate(field);

            CppType fieldType = CppType.FromCSharp(context, field.Type);

            result.CppDeclaration.Elements.Add(new(
                Content: $"{fieldType.GetFullyQualifiedName()} {fieldName};",
                IsPrivate: isPrivate,
                TypeDefinitionsReferenced: new[] { fieldType }));
        }

        private static void GenerateFieldAccessors(CppGenerationContext context, TypeToGenerate mainItem, TypeToGenerate currentItem, GeneratedResult result)
        {
            foreach (IFieldSymbol field in currentItem.Fields)
            {
                GenerateSingleFieldAccessors(context, mainItem, field, result);
            }
        }

        private static void GenerateSingleFieldAccessors(CppGenerationContext context, TypeToGenerate item, IFieldSymbol field, GeneratedResult result)
        {
            GeneratedCppDeclaration declaration = result.CppDeclaration;
            GeneratedCppDefinition definition = result.CppDefinition;
            GeneratedInit init = result.Init;

            CppType fieldType = CppType.FromCSharp(context, field.Type);
            CppType setType = fieldType.AsParameterType();
            CppType getType = fieldType.AsReturnType();
            CppType setInteropType = setType.AsInteropType();
            CppType getInteropType = getType.AsInteropType();

            string interopSetParameters = $"{setInteropType.GetFullyQualifiedName()} value";
            string interopSetParametersCall = $"{setType.GetConversionToInteropType(context, "value")}";
            if (!field.IsStatic)
            {
                interopSetParameters = $"void* thiz, " + interopSetParameters;
                interopSetParametersCall = $"{definition.Type.AsParameterType().GetConversionToInteropType(context, "(*this)")}, {interopSetParametersCall}";
            }

            IEnumerable<(string ParameterName, string CallSiteName, CppType Type, CppType InteropType)> getParameters = new List<(string ParameterName, string CallSiteName, CppType Type, CppType InteropType)>();
            if (!field.IsStatic)
            {
                getParameters = new[] { (ParameterName: "thiz", CallSiteName: "(*this)", Type: result.CppDefinition.Type.AsParameterType(), InteropType: result.CppDefinition.Type.AsInteropType()) }.Concat(getParameters);
            }

            bool hasStructRewrite = Interop.RewriteStructReturn(ref getParameters, ref getType, ref getInteropType);

            // Add a parameter in which to return the exception, if there is one.
            getParameters = getParameters.Concat(new[] { (ParameterName: "reinteropException", CallSiteName: "&reinteropException", Type: CppType.VoidPointerPointer, InteropType: CppType.VoidPointerPointer) });
            interopSetParameters = interopSetParameters + ", void** reinteropException";

            var interopGetParameters = getParameters.Select(parameter => $"{parameter.InteropType.GetFullyQualifiedName()} {parameter.ParameterName}");
            var interopGetParametersCall = getParameters.Select(parameter => parameter.Type.GetConversionToInteropType(context, parameter.CallSiteName));

            // Initialize the fields at startup
            var (csName, csContent) = Interop.CreateCSharpDelegateInit(context, item.Type, field, isGet: true);
            init.Functions.Add(new(
                CppName: $"{definition.Type.GetFullyQualifiedName()}::Field_get_{field.Name}",
                CppTypeSignature: $"{getInteropType.GetFullyQualifiedName()} (*)({string.Join(", ", interopGetParameters)})",
                CppTypeDefinitionsReferenced: new[] { definition.Type },
                CppTypeDeclarationsReferenced: new[] { getInteropType },
                CSharpName: csName,
                CSharpContent: csContent
            ));

            bool writable = !field.IsReadOnly && !field.IsConst;
            if (writable)
            {
                (csName, csContent) = Interop.CreateCSharpDelegateInit(context, item.Type, field, isGet: false);
                init.Functions.Add(new(
                    CppName: $"{definition.Type.GetFullyQualifiedName()}::Field_set_{field.Name}",
                    CppTypeSignature: $"void (*)({interopSetParameters})",
                    CppTypeDefinitionsReferenced: new[] { definition.Type },
                    CppTypeDeclarationsReferenced: new[] { setInteropType },
                    CSharpName: csName,
                    CSharpContent: csContent
                ));
            }
            if (!context.EmitNative)
                return;

            // Add the static fields for the get/set functions
            declaration.Elements.Add(new(
                Content: $"static {getInteropType.GetFullyQualifiedName()} (*Field_get_{field.Name})({string.Join(", ", interopGetParameters)});",
                IsPrivate: true,
                TypeDeclarationsReferenced: new[] { getInteropType }));
            definition.Elements.Add(new(
                Content: $"{getInteropType.GetFullyQualifiedName()} (*{definition.Type.GetFullyQualifiedName(false)}::Field_get_{field.Name})({string.Join(", ", interopGetParameters)}) = nullptr;",
                TypeDeclarationsReferenced: new[] { getInteropType }
            ));

            if (writable)
            {
                declaration.Elements.Add(new(
                    Content: $"static void (*Field_set_{field.Name})({interopSetParameters});",
                    IsPrivate: true,
                    TypeDeclarationsReferenced: new[] { setInteropType }));
                definition.Elements.Add(new(
                    Content: $"void (*{definition.Type.GetFullyQualifiedName(false)}::Field_set_{field.Name})({interopSetParameters}) = nullptr;",
                    TypeDeclarationsReferenced: new[] { setInteropType }
                ));
            }

            // Method declaration
            declaration.Elements.Add(new(
                Content: $"{(field.IsStatic ? "static " : "")}{getType.GetFullyQualifiedName()} {field.Name}(){(field.IsStatic ? "" : " const")};",
                TypeDeclarationsReferenced: new[] { getType }
            ));
            if (writable)
            {
                declaration.Elements.Add(new(
                    Content: $"{(field.IsStatic ? "static " : "")}void {field.Name}({setType.GetFullyQualifiedName()} value){(field.IsStatic ? "" : " const")};",
                    TypeDeclarationsReferenced: new[] { setType }
                ));
            }

            string owner = definition.Type.Name + Interop.GetTemplateSpecialization(definition.Type);
            string[] invocation = new[]
            {
                $"REINTEROP_TRACE(); void* reinteropException = nullptr;",
                $"auto result = Field_get_{field.Name}({string.Join(", ", interopGetParametersCall)});",
                $"if (reinteropException != nullptr) {{",
                $"  throw {context.ReinteropNamespace}::ReinteropNativeException({context.SystemNamespace}::Exception({context.ReinteropNamespace}::ObjectHandle(reinteropException)));",
                $"}}",
                $"return {getType.GetConversionFromInteropType(context, "result")};"
            };
            if (hasStructRewrite)
            {
                if (fieldType.Kind == InteropTypeKind.Nullable)
                {
                    invocation = new[]
                    {
                        $"REINTEROP_TRACE(); void* reinteropException = nullptr;",
                        $"{getType.GenericArguments.FirstOrDefault().GetFullyQualifiedName()} result;",
                        $"std::uint8_t resultIsValid = Field_get_{field.Name}({string.Join(", ", interopGetParametersCall)});",
                        $"if (reinteropException != nullptr) {{",
                        $"  throw {context.ReinteropNamespace}::ReinteropNativeException({context.SystemNamespace}::Exception({context.ReinteropNamespace}::ObjectHandle(reinteropException)));",
                        $"}}",
                        $"return resultIsValid ? std::make_optional(std::move({getType.GetConversionFromInteropType(context, "result")})) : std::nullopt;"
                    };
                }
                else
                {
                    invocation = new[]
                    {
                        $"REINTEROP_TRACE(); void* reinteropException = nullptr;",
                        $"{getType.GetFullyQualifiedName()} result;",
                        $"Field_get_{field.Name}({string.Join(", ", interopGetParametersCall)});",
                        $"if (reinteropException != nullptr) {{",
                        $"  throw {context.ReinteropNamespace}::ReinteropNativeException({context.SystemNamespace}::Exception({context.ReinteropNamespace}::ObjectHandle(reinteropException)));",
                        $"}}",
                        $"return {getType.GetConversionFromInteropType(context, "result")};"
                    };
                }
            }

            definition.Elements.Add(new(
                Content:
                    $$"""
                    {{getType.GetFullyQualifiedName()}} {{owner}}::{{field.Name}}(){{(field.IsStatic ? "" : " const")}} {
                        {{GenerationUtility.JoinAndIndent(invocation, "    ")}}
                    }
                    """,
                TypeDefinitionsReferenced: new[]
                {
                    definition.Type,
                    getType,
                    CppObjectHandle.GetCppType(context),
                    CppReinteropException.GetCppType(context)
                }
            ));

            if (!writable)
                return;

            definition.Elements.Add(new(
                Content:
                    $$"""
                    void {{owner}}::{{field.Name}}({{setType.GetFullyQualifiedName()}} value){{(field.IsStatic ? "" : " const")}} {
                        REINTEROP_TRACE(); void* reinteropException = nullptr;
                        Field_set_{{field.Name}}({{interopSetParametersCall}}, &reinteropException);
                        if (reinteropException != nullptr) {
                            throw {{context.ReinteropNamespace}}::ReinteropNativeException({{context.SystemNamespace}}::Exception({{context.ReinteropNamespace}}::ObjectHandle(reinteropException)));
                        }
                    }
                    """,
                TypeDefinitionsReferenced: new[]
                {
                    definition.Type,
                    setType,
                    CppObjectHandle.GetCppType(context),
                    CppReinteropException.GetCppType(context)
                }
            ));
        }
    }
}

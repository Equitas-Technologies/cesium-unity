namespace Reinterop
{
    internal static class NativeEmitter
    {
        public static IEnumerable<CppSourceFile> DistributeToSourceFiles(CppGenerationContext options, IEnumerable<GeneratedResult?> generatedResults)
        {
            Dictionary<string, CppSourceFile> sourceFiles = new Dictionary<string, CppSourceFile>();

            // Create source files for the standard types.
            CppObjectHandle.Generate(options, sourceFiles);
            CppReinteropException.Generate(options, sourceFiles);

            // Create source files for the generated types.
            foreach (GeneratedResult? generated in generatedResults)
            {
                if (generated == null)
                    continue;

                CppType declarationType = generated.CppDeclaration.Type;
                string headerPath = Path.Combine(new string[] { "include" }.Concat(declarationType.Namespaces).ToArray());
                headerPath = Path.Combine(headerPath, declarationType.Name + ".h");

                CppSourceFile? headerFile = null;
                if (!sourceFiles.TryGetValue(headerPath, out headerFile))
                {
                    headerFile = new CppSourceFile();
                    headerFile.IsHeaderFile = true;
                    headerFile.Filename = headerPath;
                    sourceFiles.Add(headerPath, headerFile);
                }

                generated.CppDeclaration.AddToHeaderFile(headerFile);

                CppType definitionType = generated.CppDefinition.Type;
                string sourcePath = Path.Combine(new string[] { "src" }.Concat(declarationType.Namespaces).ToArray());
                sourcePath = Path.Combine(sourcePath, generated.CppDefinition.Type.Name + ".cpp");

                CppSourceFile? sourceFile = null;
                if (!sourceFiles.TryGetValue(sourcePath, out sourceFile))
                {
                    sourceFile = new CppSourceFile();
                    sourceFile.IsHeaderFile = false;
                    sourceFile.Filename = sourcePath;
                    sourceFiles.Add(sourcePath, sourceFile);
                }

                generated.CppDefinition.AddToSourceFile(sourceFile);

                if (generated.CppImplementationInvoker != null)
                    generated.CppImplementationInvoker.AddToSourceFile(sourceFile);
            }

            // Create source files for the initialization process.
            GeneratedInit init = GeneratedInit.Merge(generatedResults.Select(result => result == null ? new GeneratedInit() : result.Init));
            GenerateCpp(init, options, sourceFiles);

            return sourceFiles.Values;
        }

        private static void GenerateCpp(GeneratedInit init, CppGenerationContext options, Dictionary<string, CppSourceFile> sourceFiles)
        {
            var contract = options.Abi.Seal(init.Functions);
            ulong validationHash = contract.Fingerprint();

            string headerPath = "include";
            if (!string.IsNullOrEmpty(options.BaseNamespace))
                headerPath = Path.Combine(headerPath, options.BaseNamespace.Replace("::", "/"));
            headerPath = Path.Combine(headerPath, "initializeReinterop.h");

            CppSourceFile? initializeHeader = null;
            if (!sourceFiles.TryGetValue(headerPath, out initializeHeader))
            {
                initializeHeader = new CppSourceFile();
                initializeHeader.IsHeaderFile = true;
                initializeHeader.Filename = headerPath;
                sourceFiles.Add(headerPath, initializeHeader);
            }

            initializeHeader.Includes.Add("<cstdint>");
            var headerNamespace = initializeHeader.GetNamespace("");
            headerNamespace.Members.Add(
                $$"""
                extern "C" {
                #if defined(_WIN32)
                __declspec(dllexport)
                #endif
                std::uint8_t initializeReinterop(std::uint64_t validationHashValue, void** functionPointers, std::int32_t count);
                }
                """);

            string sourcePath = Path.Combine("src", "initializeReinterop.cpp");

            CppSourceFile? initializeSource = null;
            if (!sourceFiles.TryGetValue(sourcePath, out initializeSource))
            {
                initializeSource = new CppSourceFile();
                initializeSource.IsHeaderFile = false;
                initializeSource.Filename = sourcePath;
                sourceFiles.Add(sourcePath, initializeSource);
            }

            AddIncludes(init, initializeSource.Includes);
            options.Abi.IncludeLayouts(initializeSource.Includes);
            AddForwardDeclarations(init, initializeSource.ForwardDeclarations);
            var sourceNamespace = initializeSource.GetNamespace("");

            sourceNamespace.Members.Add("void start();");
            sourceNamespace.Members.Add("void stop();");
            sourceNamespace.Members.Add(
                $$"""
                extern "C" {
                #if defined(_WIN32)
                __declspec(dllexport)
                #endif
                std::uint8_t initializeReinterop(std::uint64_t validationHashValue, void** functionPointers, std::int32_t count) {
                  // Make sure the C++ and C# layers are in sync.
                  if (count != {{contract.SlotCount}})
                    return 0;
                  if (validationHashValue != {{validationHash}}ULL)
                    return 0;

                  {{contract.NativeChecks().JoinAndIndent("  ")}}
                  {{GetFieldAssignments(contract).JoinAndIndent("  ")}}

                  {{CppObjectHandle.GetCppType(options).GetFullyQualifiedName()}}::startNewAppDomain();

                  // Invoke user startup code.
                  start();

                  return 1;
                }

                }
                """);
        }

        private static void AddIncludes(GeneratedInit init, ISet<string> includes)
        {
            // These are required for the init boilerplate
            includes.Add("<cassert>");
            includes.Add("<cstdint>");

            foreach (GeneratedInitFunction f in init.Functions)
            {
                f.AddIncludesToSet(includes);
            }
        }

        private static void AddForwardDeclarations(GeneratedInit init, ISet<string> forwardDeclarations)
        {
            foreach (GeneratedInitFunction f in init.Functions)
            {
                f.AddForwardDeclarationsToSet(forwardDeclarations);
            }
        }

        private static IEnumerable<string> GetFieldAssignments(AbiContract contract)
        {
            return contract.Callbacks.Select((f, i) => $"{f.NativeName} = reinterpret_cast<{f.Signature}>(functionPointers[{i}]);");
        }
    }
}

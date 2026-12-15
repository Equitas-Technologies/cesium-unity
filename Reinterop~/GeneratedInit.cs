namespace Reinterop
{
    internal record GeneratedInitFunction(
        string CppName,
        string CppTypeSignature,
        string CSharpName,
        string CSharpContent,
        IEnumerable<CppType>? CppTypeDeclarationsReferenced = null,
        IEnumerable<CppType>? CppTypeDefinitionsReferenced = null,
        IEnumerable<string>? CppAdditionalIncludes = null) : GeneratedCppElement(CppTypeDeclarationsReferenced, CppTypeDefinitionsReferenced, CppAdditionalIncludes)
    {
    }

    internal class GeneratedInit
    {
        public List<GeneratedInitFunction> Functions = new List<GeneratedInitFunction>();

        public static GeneratedInit Merge(IEnumerable<GeneratedInit> inits)
        {
            List<GeneratedInitFunction> functions = new List<GeneratedInitFunction>();
            foreach (GeneratedInit init in inits)
            {
                functions.AddRange(init.Functions);
            }

            functions.Sort((a, b) => string.CompareOrdinal(a.CppName, b.CppName));
            return new GeneratedInit() { Functions = functions };
        }

        public string ToCSharpSourceFileString(CppGenerationContext cppContext)
        {
            var contract = cppContext.Abi.Seal(Functions);
            ulong validationHash = contract.Fingerprint();
            bool inspect = cppContext.Compilation.SyntaxTrees.First().Options.PreprocessorSymbolNames.Contains("REINTEROP_EMIT_CONTRACT");
            string metadata = inspect
                ? $"internal const string AbiContractV3 = \"{ContractEncoding.Encode(contract)}\";"
                : "";

            return
                $$"""
                using System;
                using System.Runtime.InteropServices;

                // Obsolete warnings aren't useful in this generated code.
                #pragma warning disable 612, 618

                namespace Reinterop
                {
                #if UNITY_EDITOR
                    [UnityEditor.InitializeOnLoad]
                #endif
                    internal class ReinteropInitializer
                    {
                        internal const ulong AbiFingerprint = {{validationHash}}UL;
                        internal const int AbiSlotCount = {{contract.SlotCount}};
                        {{metadata}}

                        public static void Initialize()
                        {
                            // This does nothing, but ensures the static constructor is
                            // called exactly once.
                        }

                        // This function must be separate and occur before the static constructor.
                        // See https://github.com/CesiumGS/cesium-unity/issues/227
                        private static void AddFunctionPointers(IntPtr memory)
                        {
                            unsafe
                            {
                                {{contract.ManagedMeasurements().JoinAndIndent("                ")}}
                                {{GetFunctionPointerInitLines(contract).JoinAndIndent("                ")}}
                            }
                        }

                        {{contract.Probes().JoinAndIndent("        ")}}

                        static ReinteropInitializer()
                        {
                            unsafe
                            {
                                IntPtr memory = Marshal.AllocHGlobal(sizeof(IntPtr) * AbiSlotCount);
                                try
                                {
                                    AddFunctionPointers(memory);
                                    byte success = initializeReinterop(AbiFingerprint, memory, AbiSlotCount);
                                    if (success == 0)
                                        throw new NotImplementedException("The native library is out of sync with the managed one.");
                                }
                                finally
                                {
                                    Marshal.FreeHGlobal(memory);
                                }
                            }
                        }

                        [DllImport("{{cppContext.NativeLibraryName}}", CallingConvention=CallingConvention.Cdecl)]
                        private static extern byte initializeReinterop(ulong validationHash, IntPtr functionPointers, int count);

                        // Roslyn raises CS0252 spuriously for MulticastDelegate operator==, so disable the warning
                        // See https://github.com/dotnet/roslyn/issues/17212
                        //     https://github.com/dotnet/roslyn/issues/58996
                        #pragma warning disable 0252

                        {{GetContent().JoinAndIndent("        ")}}

                        #pragma warning restore 0252
                    }
                }
                """;
        }

        private static IEnumerable<string> GetFunctionPointerInitLines(AbiContract contract)
        {
            return contract.Callbacks.Select((d, i) => $"Marshal.WriteIntPtr(memory, {i} * sizeof(IntPtr), Marshal.GetFunctionPointerForDelegate({d.ManagedField}));");
        }

        private IEnumerable<string> GetContent()
        {
            return Functions.Select(item => item.CSharpContent);
        }
    }
}

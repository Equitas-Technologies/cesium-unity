using Microsoft.CodeAnalysis;

namespace Reinterop
{
    /// <summary>
    /// Options to the C++ code generation.
    /// </summary>
    internal class CppGenerationContext
    {
        public CppGenerationContext(Compilation compilation, bool emitNative = false, IAssemblySymbol? bridgeAssembly = null)
        {
            this.Compilation = compilation;
            this.BridgeAssembly = bridgeAssembly ?? compilation.Assembly;
            EmitNative = emitNative;
            CustomGenerators.Add(new CustomStringGenerator());
            CustomGenerators.Add(new CustomDelegateGenerator());
            CustomGenerators.Add(new CustomArrayGenerator());
            Layouts = new ReferencedLayouts(compilation);
            CanMeasurePrivateFields = compilation.GetTypeByMetadataName(BridgeAbi.UnityUnsafe)?
                .GetMembers("GetFieldOffset").OfType<IMethodSymbol>().Any(m =>
                    m.IsStatic && m.DeclaredAccessibility == Accessibility.Public &&
                    m.ReturnType.SpecialType == SpecialType.System_Int32 && m.Parameters.Length == 1 &&
                    m.Parameters[0].Type.ToDisplayString() == "System.Reflection.FieldInfo") == true;
        }

        /// <summary>
        /// The base namespace in which to put all generated code. For example,
        /// if a C# class is in the `System.Threading` and the base namespace is
        /// `Foo`, then the namespace of the generated C++ wrapper will be
        /// `Foo::System::Threading`. If this property is empty, the C++
        /// namespace will match the C# namespace.
        /// </summary>
        public string BaseNamespace = "DotNet";
        public string ReinteropNamespace => CppObjectHandle.GetCppType(this).GetFullyQualifiedNamespace();
        public string SystemNamespace => "::" + string.Join("::", Interop.BuildNamespace(BaseNamespace, "System"));

        /// <summary>
        /// The compilation for which we're generating C++ code.
        /// </summary>
        public Compilation Compilation;
        // The initializer lives in the input assembly even during metadata reconstruction.
        public IAssemblySymbol BridgeAssembly { get; }
        public readonly bool EmitNative;
        public readonly ReferencedLayouts Layouts;
        public readonly bool CanMeasurePrivateFields;
        public readonly BridgeAbi Abi = new();

        /// <summary>
        /// The name of the DLL or SO containing the C++ code.
        /// </summary>
        public string NativeLibraryName = "ReinteropNative";

        /// <summary>
        /// Types that should not be treated as blittable, even if they appear to be.
        /// </summary>
        public HashSet<string> NonBlittableTypes = new HashSet<string>();

        public List<ICustomGenerator> CustomGenerators = new List<ICustomGenerator>();
    }
}

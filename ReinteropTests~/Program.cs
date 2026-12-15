using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

string root = Directory.CreateTempSubdirectory("reinterop-").FullName;
Console.WriteLine(root);
string output = Path.Combine(root, "generated");
string inventory = Path.Combine(output, "reinterop-inventory.txt");
string library = Path.Combine(root, "bridge" + (OperatingSystem.IsMacOS() ? ".dylib" : ".so"));
var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
    .Select(p => MetadataReference.CreateFromFile(p)).ToArray();
var generatorAssembly = args.Length == 0 ? Assembly.Load("Reinterop") : Assembly.LoadFile(Path.GetFullPath(args[0]));
var analyzer = generatorAssembly.GetType("Reinterop.RoslynSourceGenerator", true)!;
var options = new CSharpParseOptions(LanguageVersion.CSharp9);
// Exercise both P/Invoke and a reverse callback at the boundaries of every
// legal enum representation, including the 64-bit literal edge cases.
string[] widths = { "sbyte", "byte", "short", "ushort", "int", "uint", "long", "ulong" };
string Widths(Func<string, string> format) => string.Join("\n", widths.Select(format));
string preamble = $$"""
    using System;
    using System.Runtime.InteropServices;
    using Reinterop;
    namespace AOT { public class MonoPInvokeCallbackAttribute : Attribute { public MonoPInvokeCallbackAttribute(Type t) {} } }
    namespace Test {
        [Reinterop] internal class Config {
            public const string BaseNamespace = "Bridge";
            public const string NativeLibraryName = @"{{library}}";
            public static void ExposeToCPP() {}
        }
    }
    """;
string fixture = $$"""
    namespace @event { public struct Foo { public int Value; } }
    namespace Test {
        [Reinterop] internal class EnumCallbacks {
            public static void ExposeToCPP() {
                Same.Result();
                var ignored = Same.Label;
                Same.Text();
                Same.ManagedBool(null);
                (int A, int B) named = default;
                _ = named.A;
                _ = named.B;
                Same.ManagedPointer(null);
                _ = Same.PointerProperty;
                _ = Same.PointerField;
                _ = default(PackedValue).Number;
                _ = default(PackedValue).Tag;
                _ = default(OverlayValue).Number;
                _ = default(PackedGeneric<int>).Number;
                {{Widths(w => $"Same.Managed{w}(E{w}.Limit);")}}
            }
        }
        {{Widths(w => $"public enum E{w} : {w} {{ Limit = {w}.{(w.StartsWith("u") || w == "byte" ? "MaxValue" : "MinValue")} }}")}}
        class IgnoreAttribute : Attribute {}
        public enum Tiny : sbyte { Low = -128 }
        public enum Wide : ulong { High = ulong.MaxValue }
        [Flags] public enum Bits : ushort { High = 32768 }
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        public struct PackedValue {
            public readonly byte Tag;
            public int Number;
            public PackedValue(int number) { Tag = 7; Number = number; }
        }
        [StructLayout(LayoutKind.Explicit)]
        public struct OverlayValue {
            [FieldOffset(0)] public int Number;
            [FieldOffset(0)] public int Alias;
        }
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        public struct PackedGeneric<T> where T : unmanaged { public T Number; }
        public struct PrivateByte {
            public bool flag;
            private byte value;
            public PrivateByte(byte n) { flag = true; value = n; }
            public byte Read() => value;
        }
        public struct Packet { public Tiny a; [Ignore] public int tag; public Wide b; }
        public struct Zero { public static int Ignored; }
        public struct Pair<T> where T : unmanaged { public T Value; }
        [ReinteropNativeImplementation(headerName: Header, implementationClassName: Name, staticOnly: Static)]
        public partial class Same {
            const string Name = "Impl", Header = "Impl.h";
            const bool Static = true;
            public static object Label => "label";
            public static object Result() => "value";
            public static string Text() => "value";
            public static partial PackedValue UpdatePacked(PackedValue value);
            public static partial OverlayValue UpdateOverlay(OverlayValue value);
            public static partial PrivateByte EchoPrivate(PrivateByte value);
            public static partial void Accept(object arg);
            public partial int Identity(int value);
            {{Widths(w => $"public static partial E{w} Bridge{w}(E{w} value); public static E{w} Managed{w}(E{w} value) => value;")}}
            public static partial (int A, int B) Swap((int A, int B) pair);
            public static partial @event.Foo Escaped(@event.Foo value);
            public static partial decimal DecimalValue(decimal value);
            public static partial int? Optional(int? value);
            public static partial IntPtr? Pointer(IntPtr? value);
            public static IntPtr? ManagedPointer(IntPtr? value) => value;
            public static IntPtr? PointerField;
            public static IntPtr? PointerProperty { get; set; }
            public static partial bool? Bool(bool? value);
            public static bool? ManagedBool(bool? value) => !value;
            public static partial Packet Echo(Packet value);
            public static partial Zero Empty(Zero value);
            public static partial Pair<int> Generic(Pair<int> value);
            public static partial Wide RoundTrip(Wide value);
            public static partial Bits Flags(Bits value);
            public static partial void FailArray(int[] values);
            public static partial void Allocate(int count);
        }
        [ReinteropNativeImplementation("Throwing", "Impl.h")]
        public partial class Failing {
            public static WeakReference Last;
            public Failing() { Last = new WeakReference(this); CreateImplementation(); }
            public partial void Invoke();
        }
        public static class Run {
            public static void Check() {
                if (new Same().Identity(17) != 17) throw new Exception("Constant staticOnly ignored");
                {{Widths(w => $"if (Same.Bridge{w}(E{w}.Limit) != E{w}.Limit) throw new Exception(\"{w} mismatch\");")}}
                var packed = new PackedValue(35);
                var changed = Same.UpdatePacked(packed);
                if (packed.Number != 35 || changed.Number != 42 || changed.Tag != 7 ||
                    Same.UpdateOverlay(new OverlayValue { Alias = 41 }).Alias != 42)
                    throw new Exception("Opaque field mutation failed");
                PrivateByte result = Same.EchoPrivate(new PrivateByte(42));
                if (!result.flag || result.Read() != 42) throw new Exception("Private field mismatch");
                if (Same.Optional(42) != 42 || Same.Optional(null) != null) throw new Exception("Optional value mismatch");
                if (Same.Bool(true) != false || Same.Bool(false) != true || Same.Bool(null) != null)
                    throw new Exception("Nullable Boolean callback mismatch");
                Packet p = Same.Echo(new Packet { a = Tiny.Low, tag = 5, b = Wide.High });
                foreach (var ptr in new IntPtr?[] { null, IntPtr.Zero, new IntPtr(-1), new IntPtr(42), null })
                    if (Same.Pointer(ptr) != ptr) throw new Exception("Nullable pointer mismatch");
                var swapped = Same.Swap((12, 34));
                if (swapped.A != 34 || swapped.B != 12) throw new Exception("Tuple names lost");
                if (Same.DecimalValue(decimal.MinValue) != decimal.MinValue) throw new Exception("Decimal mismatch");
                if (Same.Escaped(new @event.Foo { Value = 17 }).Value != 17) throw new Exception("Escaped type mismatch");
                Same.Empty(default);
                if (Same.Generic(new Pair<int> { Value = 17 }).Value != 17) throw new Exception("Generic round trip failed");
                if (p.a != Tiny.Low || p.tag != 5 || p.b != Wide.High ||
                    Same.RoundTrip(Wide.High) != Wide.High || Same.Flags(Bits.High) != Bits.High)
                    throw new Exception("Round trip failed");
                try { Same.FailArray(new int[1]); throw new Exception("Missing setter exception"); }
                catch (IndexOutOfRangeException) {}
                try { Same.Allocate(-1); throw new Exception("Missing allocation exception"); }
                catch (OverflowException) {}
                try { new Failing(); throw new Exception("Missing factory exception"); }
                catch (Exception e) when (e.Message == "constructor failed") {}
            }
        }
    }
    namespace Second {
        [ReinteropNativeImplementation("Impl", "Impl.h", true)]
        public partial class Same { public static partial int Other(int x); }
    }
    """;

static void Require(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}

Compilation Generate(string source, string? error = null, string? otherFile = null, MetadataReference? dependency = null, ISourceGenerator? sibling = null, bool inspect = false, bool publish = true, bool publicationFailure = false)
{
    var parse = inspect ? options.WithPreprocessorSymbols("REINTEROP_EMIT_CONTRACT") : options;
    var tree = CSharpSyntaxTree.ParseText(preamble + "\n" + source, parse, Path.Combine(root, "Fixture.cs"));
    var input = CSharpCompilation.Create("Fixture" + Guid.NewGuid().ToString("N"), new[] {tree}, references,
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
    if (otherFile != null)
        input = input.AddSyntaxTrees(CSharpSyntaxTree.ParseText(otherFile, parse, Path.Combine(root, "Other.cs")));
    if (dependency != null)
        input = input.AddReferences(dependency);
    var generator = (ISourceGenerator)Activator.CreateInstance(analyzer)!;
    var driver = CSharpGeneratorDriver.Create(sibling == null ? new[] {generator} : new[] {generator, sibling}, parseOptions: parse);
    driver.RunGeneratorsAndUpdateCompilation(input, out var completed, out var diagnostics);
    var errors = completed.GetDiagnostics().Concat(diagnostics)
        .Where(d => d.Severity == DiagnosticSeverity.Error || d.Id == "CS8785").ToArray();
    if (error == null)
        Require(errors.Length == 0, string.Join("\n", errors.Select(e => e.ToString())));
    else
        Require(errors.Any(d => d.Id == error && (error != "REI001" || d.Location.IsInSource)),
            $"Missing {error}: {string.Join(", ", errors.Select(e => e.ToString()))}");
    if (error == null && publish)
    {
        try { Publish(completed); }
        catch (IOException) when (publicationFailure) { return completed; }
        Require(!publicationFailure, "Unexpected publication success");
    }
    return completed;
}

string Publish(Compilation compilation, MetadataReference? omit = null)
{
    using var image = new MemoryStream();
    var result = compilation.Emit(image);
    Require(result.Success, string.Join("\n", result.Diagnostics));
    Reinterop.NativeGenerator.Generate(MetadataReference.CreateFromImage(image.ToArray()), compilation.References.Where(r => r != omit), output, out string generation);
    return generation;
}

// Instrument only the fixture assembly so success and failure paths must
// release the temporary table exactly once, independently of finalization.
static Assembly Load(Compilation compilation, string? corrupt = null)
{
    var init = compilation.SyntaxTrees.Single(t => t.ToString().Contains("internal class ReinteropInitializer"));
    string source = init.ToString()
        .Replace("Marshal.AllocHGlobal(", "Test.Memory.Allocate(")
        .Replace("Marshal.FreeHGlobal(", "Test.Memory.Release(");
    if (corrupt != null)
    {
        Require(source.Contains(corrupt), "Missing measurement " + corrupt);
        source = source.Replace(corrupt, "(-1)");
    }
    source += """
        namespace Test {
            public static class Memory {
                public static int Allocations, Releases;
                public static IntPtr Allocate(int size) { ++Allocations; return Marshal.AllocHGlobal(size); }
                public static void Release(IntPtr p) { ++Releases; Marshal.FreeHGlobal(p); }
            }
        }
        """;
    compilation = compilation.ReplaceSyntaxTree(init, CSharpSyntaxTree.ParseText(source, (CSharpParseOptions)init.Options));
    using var image = new MemoryStream();
    var result = compilation.Emit(image);
    Require(result.Success, string.Join("\n", result.Diagnostics));
    return Assembly.Load(image.ToArray());
}

static void CheckTable(Assembly assembly)
{
    var memory = assembly.GetType("Test.Memory")!;
    foreach (string field in new[] {"Allocations", "Releases"})
        Require((int)memory.GetField(field)!.GetValue(null)! == 1, "Incorrect initializer " + field);
}

void BuildNative()
{
    string flags = Path.GetFullPath("native~/extern/enum-flags/include");
    Directory.CreateDirectory(Path.Combine(root, "CesiumUtility"));
    File.WriteAllText(Path.Combine(root, "CesiumUtility/Assert.h"), "#include <cassert>\n#define CESIUM_ASSERT assert\n");
    File.WriteAllText(Path.Combine(root, "Impl.h"), $$"""
        #pragma once
        #include <Bridge/event/Foo.h>
        #include <Bridge/System/Decimal.h>
        #include <Bridge/System/Array1.h>
        #include <Bridge/System/ValueTuple2.h>
        #include <Bridge/Test/PackedValue.h>
        #include <Bridge/Test/OverlayValue.h>
        #include <Bridge/Test/PrivateByte.h>
        #include <Bridge/Test/Packet.h>
        #include <Bridge/Test/Zero.h>
        #include <Bridge/Test/Pair1.h>
        #include <Bridge/Test/Same.h>
        {{Widths(w => $"#include <Bridge/Test/E{w}.h>")}}
        #include <Bridge/Test/Bits.h>
        namespace Bridge::Test { class Failing; }
        #include <stdexcept>
        using namespace Bridge::Test;
        static_assert(sizeof(Tiny) == 1 && sizeof(Wide) == 8 && sizeof(Bits) == 2);
        static_assert(offsetof(Packet, tag) == 4 && offsetof(Packet, b) == 8);
        struct Impl {
            {{Widths(w => $"static E{w} Bridge{w}(E{w} v) {{ return Same::Managed{w}(v); }}")}}
            template<typename T> static void Accept(const T&) {}
            static Bridge::System::Decimal DecimalValue(const Bridge::System::Decimal& value) { return value; }
            static Bridge::event::Foo Escaped(Bridge::event::Foo value) { return value; }
            static int Identity(const Same&, int value) { return value; }
            static PackedValue UpdatePacked(const PackedValue& value) {
                const auto before = value.Number();
                value.Number(before + 1);
                value.Number(value.Number() + value.Tag() - 1);
                return value;
            }
            static OverlayValue UpdateOverlay(const OverlayValue& value) {
                value.Number(value.Number() + 1);
                return value;
            }
            static PrivateByte EchoPrivate(const PrivateByte& value) { return value; }
            using PairTuple = Bridge::System::ValueTuple2<int, int>;
            static PairTuple Swap(const PairTuple& value) {
                int first = value.A();
                value.A(value.B());
                value.B(first);
                return value;
            }
            static std::optional<int> Optional(std::optional<int> value) { return value; }
            static std::optional<void*> Pointer(std::optional<void*> value) {
                Same::PointerField(Same::ManagedPointer(value));
                Same::PointerProperty(Same::PointerField());
                return Same::PointerProperty();
            }
            static std::optional<bool> Bool(std::optional<bool> value) { return Same::ManagedBool(value); }
            static Packet Echo(Packet value) { return value; }
            static Zero Empty(Zero value) { return value; }
            static Pair1<int> Generic(Pair1<int> value) { return value; }
            static Wide RoundTrip(Wide value) { return value; }
            static flags::flags<Bits> Flags(flags::flags<Bits> value) { return value; }
            static int Other(int x) { return x; }
            static void FailArray(Bridge::System::Array1<int> values) { values.Item(1, 42); }
            static void Allocate(int count) { Bridge::System::Array1<int> values(count); }
        };
        struct Throwing {
            Throwing(const Failing&) { throw std::runtime_error("constructor failed"); }
            void Invoke(const Failing&) {}
            void addReference() {}
            void releaseReference() {}
        };
        """);
    File.WriteAllText(Path.Combine(root, "start.cpp"), "void start() {}\n");
    var args = new ProcessStartInfo("c++") { WorkingDirectory = root };
    foreach (var arg in new[] {"-std=c++17","-fPIC","-shared","-I.","-Igenerated/include","-I"+flags,"-o",library,"start.cpp"}
        .Concat(Directory.GetFiles(Path.Combine(output,"src"), "*.cpp", SearchOption.AllDirectories)))
        args.ArgumentList.Add(arg);
    using var compiler = Process.Start(args)!;
    compiler.WaitForExit();
    Require(compiler.ExitCode == 0, "C++ compilation failed");
}

var good = Generate(fixture, publish: false);
Require(!Directory.Exists(output), "Analyzer wrote native files");
string receipt = Publish(good);
string generationPath = Path.Combine(output, ".reinterop-generation");
string firstGeneration = File.ReadAllText(generationPath);
Require(receipt == Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(generationPath))).ToLowerInvariant(),
    "Publication did not return its generation");
Require(Publish(good) == receipt, "Unchanged publication returned another generation");
File.Delete(generationPath);
Require(Publish(good) != receipt && File.Exists(generationPath), "Legacy publication has no unique generation");
firstGeneration = File.ReadAllText(generationPath);
Publish(good);
Require(File.ReadAllText(generationPath) == firstGeneration, "Unchanged publication invalidated the snapshot");
var packedHeader = File.ReadAllText(Path.Combine(output, "include/Bridge/Test/PackedValue.h"));
Require(packedHeader.Contains("Field_get_Tag") && !packedHeader.Contains("Field_set_Tag"), "Readonly field exposed a setter");
Require(File.ReadAllText(Path.Combine(output, "include/Bridge/Test/PrivateByte.h")).Contains("_handle;"),
    "Expected opaque storage without a managed private-field offset API");
BuildNative();
var assembly = Load(good);
assembly.GetType("Test.Run")!.GetMethod("Check")!.Invoke(null, null);
GC.Collect();
GC.WaitForPendingFinalizers();
GC.Collect();
Require(!((WeakReference)assembly.GetType("Test.Failing")!.GetField("Last")!.GetValue(null)!).IsAlive, "Constructor leaked owner");
CheckTable(assembly);
Console.WriteLine("Generated bridge passed");

string Init() => File.ReadAllText(Path.Combine(output, "src/initializeReinterop.cpp"));
string Hash() => Regex.Match(Init(), @"validationHashValue != (\d+)ULL").Groups[1].Value;
string WriteAssembly(Compilation compilation, string filename)
{
    string file = Path.Combine(root, filename);
    var result = compilation.Emit(file);
    Require(result.Success, string.Join("\n", result.Diagnostics));
    return file;
}

static void ExpectInvalid(Action action, string reason)
{
    try { action(); }
    catch (InvalidDataException e) when (e.Message.Contains(reason)) { return; }
    throw new Exception("Expected rejection for " + reason);
}

var normal = Reinterop.CompiledBridge.Read(WriteAssembly(good, "Normal.dll"), Array.Empty<string>());
Require(normal.Implementations.Any(i => i.ManagedType == "Test.Same" && i.NativeType == "Impl" &&
    i.Header == "Impl.h" && i.StaticOnly), "Lost native implementation metadata");
Require(normal.Contract == null && normal.Callbacks.Length > 0, "Unexpected normal assembly metadata");
var detailed = Reinterop.CompiledBridge.Read(
    WriteAssembly(Generate(fixture, inspect: true), "Detailed.dll"), Array.Empty<string>());
detailed.CompareNative(output);
Require(detailed.Layouts.Any(l => l.Name == "Test.Pair`1" && l.Types.SequenceEqual(new[] { "int" })), "Unresolved generic field");
Require(detailed.Layouts.Any(l => l.Name == "Test.Zero" && l.Types.Length == 0), "Empty struct lost its direct layout");
Require(detailed.Fingerprint == normal.Fingerprint && detailed.Contract != null &&
    detailed.Contract.Callbacks.Length == detailed.Callbacks.Length &&
    detailed.Contract.Exports.Length + 1 == detailed.Imports.Length &&
    detailed.Contract.Methods.Any(m => m.Name == "Result" && m.ReturnType.Transfer == Reinterop.AbiTransfer.Handle) &&
    detailed.Layouts.Any(l => l.Name == "Test.Packet"), "Compiled ABI model did not round-trip");
string original = Hash();
Require(original.Length > 0, "Missing fingerprint");

void CheckStale(string changed)
{
    var stale = Generate(changed);
    Require(Hash() != original, "ABI change was missed");
    ExpectInvalid(() => detailed.CompareNative(output), "Native initializer");
    Reject(Load(stale));
}

void Reject(Assembly stale)
{
    try
    {
        stale.GetType("Reinterop.ReinteropInitializer")!.GetMethod("Initialize")!.Invoke(null, null);
        throw new Exception("Stale library accepted");
    }
    catch (TargetInvocationException ex) when (ex.GetBaseException() is NotImplementedException) {}
    CheckTable(stale);
}

// Keep the hash unchanged and independently break size, alignment and offset.
Reject(Load(good, "sizeof(global::Test.Packet)"));
Reject(Load(good, "(byte*)&probe0.value - (byte*)&probe0"));
Reject(Load(good, "(byte*)&probe0.value.@tag - (byte*)&probe0.value"));

CheckStale(fixture.Replace("int Other(int x)", "long Other(int x)"));
CheckStale(fixture.Replace("void Accept(object arg)", "void Accept(string arg)"));
CheckStale(fixture.Replace("object Result()", "string Result()"));
CheckStale(fixture.Replace("object Label", "string Label"));
CheckStale(fixture.Replace("public int tag;", "public long tag;"));
var culture = CultureInfo.CurrentCulture;
CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
Generate(fixture.Replace("\n", "\r\n"));
CultureInfo.CurrentCulture = culture;
Require(Hash() == original, "Culture or newline dependent ABI");
Console.WriteLine("Stale library rejected for export, callback and struct changes");

string Native(string methods) =>
    "namespace Test { [ReinteropNativeImplementation(\"Impl\", \"Impl.h\", true)] public partial class Entry { " + methods + " } }";
string Snapshot() => string.Join("\n", File.ReadAllLines(inventory).Select(f => f + "\n" + File.ReadAllText(Path.Combine(output, f))));
string baseline = Snapshot();
var initializer = good.SyntaxTrees.Single(t => t.ToString().Contains("internal class ReinteropInitializer"));
var altered = initializer.ToString().Replace(Hash() + "UL", "0UL");
Require(altered != initializer.ToString(), "Missing ABI fingerprint");
ExpectInvalid(() => Publish(good.ReplaceSyntaxTree(initializer, CSharpSyntaxTree.ParseText(altered, options))), "Reconstructed ABI");
Generate("class Broken { int Value => Missing; }", "CS0103");
const string packed = """
    namespace Test {
        [StructLayout(LayoutKind.Sequential, Pack=1)] public struct Foo { public byte A, B; }
    }
    """;
Generate(packed + Native("public static partial void Pass(Foo? value);"), "REI001");
Generate(packed + Native("public static partial Foo? Return();"), "REI001");
Generate(packed + Native("public static partial void PassArray(Foo?[] values);"), "REI001");
Generate(packed + """
    namespace Test {
        [Reinterop] class Callback {
            public static Foo? Get() => null;
            public static void ExposeToCPP() { Get(); }
        }
    }
    """, "REI001");
foreach (var invalid in new[] {
    "public static partial void F(ref int value);",
    "public static partial void F(out int value);",
    "public static partial void F(in int value);",
    "public static partial void F(int[,] value);",
    "public static partial int[][] F();",
    "public static partial void F(); public static partial void F(int n);"
})
    Generate(Native(invalid), "REI001");
Generate("namespace Test { [ReinteropNativeImplementation] partial class Bad {} }", "REI001");
Generate("namespace Test { [ReinteropNativeImplementation(\"X\", \"X.h\")] partial struct Bad {} }", "REI001");
Generate("namespace Test { [ReinteropNativeImplementation(null, \"x\")] partial class Bad {} }", "REI001");
Generate(Native("public static partial MissingType F();"), "CS0246");
Require(Snapshot() == baseline, "Failed generation changed native files");

Generate("""
    namespace Other {
        class ReinteropNativeImplementationAttribute : System.Attribute {}
        [ReinteropNativeImplementation] class Unrelated {}
    }
    namespace Test {
        [StructLayout(LayoutKind.Explicit)] public struct Overlay {
            [FieldOffset(0)] public int A;
            [FieldOffset(0)] public int B;
        }
        [StructLayout(LayoutKind.Sequential, Pack=1)] public struct Packed { public byte A; public int B; }
        public struct Empty {}
        [StructLayout(LayoutKind.Sequential, Size=1)] public struct One {}
        [StructLayout(LayoutKind.Sequential, Size=2)] public struct Two {}
        [StructLayout(LayoutKind.Sequential, Size=1)] public struct WithByte { public byte B; }
        [StructLayout(LayoutKind.Auto)] public struct Auto { public int A; }
        public unsafe struct Fixed { public fixed int A[5]; }
    }
    """ + Native("public static partial void F(Overlay a, Packed b, Auto c, Fixed d, Empty e, One f, Two g, WithByte h);"));
foreach (var name in new[] { "Empty", "One" })
    Require(!File.ReadAllText(Path.Combine(output, $"include/Bridge/Test/{name}.h")).Contains("_handle;"), "Lost empty layout " + name);
foreach (var name in new[] { "Overlay", "Packed", "Auto", "Fixed", "Two", "WithByte" })
    Require(File.ReadAllText(Path.Combine(output, $"include/Bridge/Test/{name}.h")).Contains("_handle;"), "Unsafe direct layout " + name);
Require(!File.Exists(Path.Combine(output, "include/Bridge/Other/Unrelated.h")), "Foreign attribute bound");
Console.WriteLine("Diagnostics and unsupported layouts passed");

// Even when private offsets are available, Nullable<T> has no portable
// in-memory representation shared with std::optional<T>.
const string unityOffsets = """
    namespace Unity.Collections.LowLevel.Unsafe {
        public static class UnsafeUtility {
            public static int GetFieldOffset(System.Reflection.FieldInfo field) => 0;
        }
    }
    """;
// Importing all private fields from metadata must not promote an opaque
// dependency or its containing struct to a direct layout.
var decimals = Generate(unityOffsets + """
    namespace Test {
        public struct Money { public decimal Value; }
        public struct Cell<T> where T : unmanaged { public T Value; }
    }
    """ + Native("""
        public static partial decimal Pass(decimal value);
        public static partial Money Echo(Money value);
        public static partial void Cells(Cell<decimal> opaque, Cell<int> direct);
        """), inspect: true);
var decimalReport = Reinterop.CompiledBridge.Read(WriteAssembly(decimals, "Decimals.dll"), Array.Empty<string>());
decimalReport.CompareNative(output);
Require(decimalReport.Layouts.Count(l => l.Name == "Test.Cell`1") == 1 &&
    decimalReport.Layouts.Single(l => l.Name == "Test.Cell`1").Types.SequenceEqual(new[] { "int" }) &&
    !decimalReport.Layouts.Any(l => l.Name == "Test.Money"), "Lost per-instantiation layout choices");
foreach (var header in new[] { "System/Decimal", "Test/Money" })
    Require(File.ReadAllText(Path.Combine(output, $"include/Bridge/{header}.h")).Contains("_handle;"), "Lost opaque " + header);

var escaped = Generate("""
    namespace @event { public struct Foo { public int Value; } }
    namespace Outer.@event.Inner { public struct Box { public global::@event.Foo Field; } }
    """ + Native("""
        public static partial @event.Foo Pass(@event.Foo value);
        public static partial Outer.@event.Inner.Box Echo(Outer.@event.Inner.Box box);
        """), inspect: true);
var escapedReport = Reinterop.CompiledBridge.Read(WriteAssembly(escaped, "Escaped.dll"), Array.Empty<string>());
escapedReport.CompareNative(output);
Require(escapedReport.Layouts.Any(l => l.Name == "event.Foo") &&
    escapedReport.Layouts.Any(l => l.Name == "Outer.event.Inner.Box"), "Escaped namespace leaked into metadata");

var privateLayouts = Generate(unityOffsets + """
    namespace Test {
        public struct Owner {
            private struct Hidden { public int Value; }
            private Hidden _value;
        }
        public struct GenericOwner {
            private struct Secret { public int Value; }
            private Slot<Secret> _value;
        }
        public struct Slot<T> where T : unmanaged { public int Marker; }
        internal struct Visible { public int Value; }
        public struct Accessible { private Visible _value; }
    }
    """ + Native("public static partial void Layouts(Owner x, GenericOwner y, Accessible z);"), inspect: true);
var layoutReport = Reinterop.CompiledBridge.Read(WriteAssembly(privateLayouts, "Visibility.dll"), Array.Empty<string>());
layoutReport.CompareNative(output);
Require(layoutReport.Layouts.Any(l => l.Name == "Test.Visible") &&
    layoutReport.Layouts.Any(l => l.Name == "Test.Accessible"), "Assembly-visible layouts were rejected");
foreach (var owner in new[] { "Owner", "GenericOwner" })
    Require(File.ReadAllText(Path.Combine(output, "include/Bridge/Test/" + owner + ".h")).Contains("_handle;"),
        "Inaccessible dependency did not make " + owner + " opaque");

var nestedGenerics = Generate("""
    namespace Test {
        public class Outer<T> where T : unmanaged {
            public struct Inner<U> where U : unmanaged { public T A; public U B; }
            public class Middle { public struct Leaf<V, W> where V : unmanaged where W : unmanaged {
                public T First; public V Second; public W Third;
            } }
        }
        public struct Holder {
            public Outer<int>.Inner<byte> X;
            public Outer<long>.Middle.Leaf<short, uint> Y;
        }
    }
    """ + Native("public static partial void Pass(Holder value);"), inspect: true);
var nestedReport = Reinterop.CompiledBridge.Read(WriteAssembly(nestedGenerics, "Nested.dll"), Array.Empty<string>());
nestedReport.CompareNative(output);
Require(nestedReport.Layouts.Single(l => l.Name == "Test.Holder").Types.SequenceEqual(new[] {
    "global::Test.Outer<int>.Inner<byte>", "global::Test.Outer<long>.Middle.Leaf<short, uint>"
}), "Nested type arguments were assigned to the wrong owners");

var optionalFields = Generate(unityOffsets + """
    namespace Test {
        public struct OptionalField { public int? X; }
        public struct NestedOptional { public OptionalField Child; }
        public struct OnlyStatic { public static int? X; public int Value; }
        [Reinterop] class SelectOptional {
            public static void ExposeToCPP() { _ = default(OptionalField).X; }
        }
    }
    """ + Native("public static partial void Pass(OptionalField a, NestedOptional b, OnlyStatic c);"), inspect: true);
var optionalReport = Reinterop.CompiledBridge.Read(WriteAssembly(optionalFields, "OptionalFields.dll"), Array.Empty<string>());
Require(optionalReport.Layouts.Any(l => l.Name == "Test.OnlyStatic") &&
    !optionalReport.Layouts.Any(l => l.Name is "Test.OptionalField" or "Test.NestedOptional"), "Unsafe nullable layout");
foreach (var name in new[] { "OptionalField", "NestedOptional" })
    Require(File.ReadAllText(Path.Combine(output, $"include/Bridge/Test/{name}.h")).Contains("_handle;"), "Expected opaque " + name);

foreach (var tuple in new[] { "(int A, int B)", "(int, int)", "(int A, (int B, int C) Nested)" })
{
    var tuples = Generate("namespace Test { public struct Container { public " + tuple + " X; } }" +
        Native($"public static partial void Pass(Container value, {tuple} pair);"), inspect: true);
    var tupleReport = Reinterop.CompiledBridge.Read(WriteAssembly(tuples, "Tuples.dll"), new[] { typeof(int).Assembly.Location });
    tupleReport.CompareNative(output);
    Require(!tupleReport.Layouts.Any(l => l.Name == "Test.Container"), "Auto-layout ValueTuple was embedded directly");
}
Console.WriteLine("Nullable fields and tuple metadata passed");

// CLR layout flags are encoded in metadata, not ordinary custom attributes.
var dependencySource = """
    using System.Runtime.InteropServices;
    namespace External {
        [StructLayout(LayoutKind.Sequential, Pack=1)] public struct Packed { public byte A; public int B; }
        [StructLayout(LayoutKind.Explicit)] public struct Overlay {
            [FieldOffset(0)] public int A;
            [FieldOffset(0)] public int B;
        }
        [StructLayout(LayoutKind.Sequential, Size=64)] public struct Padded { public int A; }
        public struct Outer { public Packed Value; }
        [StructLayout(LayoutKind.Sequential, Size=1)] public struct SizedByte { public byte Value; }
        [StructLayout(LayoutKind.Sequential, Size=2)] public struct SizedEmpty {}
        public class Widget { public int Count { get; private set; } }
        public struct Direct { public int Value; }
        public struct Duo<T, U> where T : unmanaged where U : unmanaged { public U Second; public T First; }
    }
    """;
var dependency = CSharpCompilation.Create("External", new[] { CSharpSyntaxTree.ParseText(dependencySource, options) },
    references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
using var dependencyBytes = new MemoryStream();
var emitted = dependency.Emit(dependencyBytes);
Require(emitted.Success, string.Join("\n", emitted.Diagnostics));
var external = MetadataReference.CreateFromImage(dependencyBytes.ToArray());
Generate("""
    namespace Test {
        [Reinterop] class SelectWidget {
            public static void ExposeToCPP() { _ = new External.Widget().Count; }
        }
    }
    """, dependency: external);
var widget = File.ReadAllText(Path.Combine(output, "include/Bridge/External/Widget.h"));
Require(widget.Contains("get_Count") && !widget.Contains("set_Count"), "Metadata exposed a private setter");
var consumer = Generate(Native("public static partial External.Direct Check(External.Packed p, External.Overlay o, External.Padded s, External.Outer n, External.SizedByte b, External.SizedEmpty e, External.Duo<int, byte> x, External.Duo<byte, int> y);"), dependency: external, inspect: true);
var consumerFiles = Snapshot();
ExpectInvalid(() => Publish(consumer, omit: external), "Missing reference External");
Require(Snapshot() == consumerFiles, "Missing dependency changed native output");
string consumerPath = WriteAssembly(consumer, "Consumer.dll");
string dependencyPath = WriteAssembly(dependency, "External.dll");
ExpectInvalid(() => Reinterop.CompiledBridge.Read(consumerPath, Array.Empty<string>()), "External");
var inspected = Reinterop.CompiledBridge.Read(consumerPath, new[] { dependencyPath });
var pairs = inspected.Layouts.Where(l => l.Name == "External.Duo`2").Select(l => string.Join(",", l.Types));
Require(pairs.Order().SequenceEqual(new[] { "byte,int", "int,byte" }), "Mixed generic instantiations");
Require(inspected.Layouts.Any(l => l.Name == "External.Direct"), "Missing compiled dependency");
foreach (var (change, reason) in new[] {
    ("[StructLayout(LayoutKind.Sequential, Pack=1)] public struct Direct { public int Value; }", "Incompatible layout"),
    ("public struct Direct { public long Value; }", "Incompatible field")
})
{
    var alternate = dependency.RemoveAllSyntaxTrees().AddSyntaxTrees(CSharpSyntaxTree.ParseText(
        dependencySource.Replace("public struct Direct { public int Value; }", change), options));
    string mismatch = WriteAssembly(alternate, "ChangedExternal.dll");
    ExpectInvalid(() => Reinterop.CompiledBridge.Read(consumerPath, new[] { mismatch }), reason);
    var changedReferences = consumer.References.Where(r => r != external).Append(MetadataReference.CreateFromFile(mismatch));
    ExpectInvalid(() => Reinterop.NativeGenerator.Generate(MetadataReference.CreateFromFile(consumerPath),
        changedReferences, output), "Reconstructed ABI");
    Require(Snapshot() == consumerFiles, "Changed layout was published");
}
var swapped = dependency.RemoveAllSyntaxTrees().AddSyntaxTrees(CSharpSyntaxTree.ParseText(
    dependencySource.Replace("public U Second; public T First;", "public T Second; public U First;"), options));
var swappedPath = WriteAssembly(swapped, "ChangedGeneric.dll");
ExpectInvalid(() => Reinterop.CompiledBridge.Read(consumerPath, new[] { swappedPath }), "Incompatible field");
Console.WriteLine("Compiled assembly inspection and dependency rejection passed");
foreach (var name in new[] { "Packed", "Overlay", "Padded", "Outer", "Direct", "SizedByte", "SizedEmpty" })
    Require(File.ReadAllText(Path.Combine(output, $"include/Bridge/External/{name}.h")).Contains("_handle;") ==
        (name != "Direct"), "Incorrect referenced layout " + name);
Generate(Native("public static partial External.Packed? Bad();"), "REI001", dependency: external);

string longNamespace = "Deep." + new string('A', 150);
string longSource = Native("public static partial int Other(int x);").Replace("namespace Test", "namespace " + longNamespace);
var longNames = Generate(longSource + longSource.Replace("Deep.", "Peer."));
var hints = longNames.SyntaxTrees.Select(t => Path.GetFileName(t.FilePath))
    .Where(n => n.StartsWith("Reinterop-Entry-")).ToArray();
Require(hints.Length == 2 && hints.Distinct().Count() == 2, "Qualified hints collided");
foreach (string hint in hints)
{
    Require(hint.Length < 120, "Hint is too long");
    File.WriteAllText(Path.Combine(root, hint), "generated");
}
Console.WriteLine("Metadata layouts and long source hints passed");

string extra = Native("public static partial int Other(int x);");
Generate(extra);
string alternative = Snapshot();
Require(File.ReadAllText(generationPath) != firstGeneration, "Publication did not advance the generation");
var combined = Generate(extra + " class Consumer { public int Get() => Sibling.Value(); }", sibling: new SiblingGenerator());
using var combinedImage = new MemoryStream();
Require(combined.Emit(combinedImage).Success && Snapshot() == alternative, "Sibling generator output was rejected");
// A native declaration can live beside unrelated, already implemented partials.
Generate(Native("public static partial int Managed(int x);"), otherFile: """
    namespace Test {
        public partial class Entry {
            public static partial int Managed(int x) => x + 1;
            public static partial int Local(int value);
            public static partial int Local(int value) { return value; }
            public static partial int Other(int x);
        }
    }
    """);
Require(Snapshot() == alternative, "Managed partial methods changed the native exports");
Parallel.Invoke(() => Generate(fixture), () => Generate(extra), () => Generate(fixture));
string actual = Snapshot();
Require(actual == alternative || actual == baseline, "Mixed publication");
Generate(fixture);
Require(Snapshot() == baseline && !File.Exists(Path.Combine(output, "src/Bridge/Test/Entry.cpp")), "Stale output");

string saved = File.ReadAllText(inventory);
// Ordinary C++ conventions and a UTF-8 BOM do not establish ownership.
const string entryHeader = "include/Bridge/Test/Entry.h";
const string entrySource = "src/Bridge/Test/Entry.cpp";
var bom = new System.Text.UTF8Encoding(true);
foreach (var (name, body) in new[] {
    (entryHeader, "#pragma once\nnamespace Bridge::Test { class Entry { int keep; }; }\n"),
    (entrySource, "#include <Bridge/Test/Entry.h>\nnamespace Bridge::Test {\nint keep;\n} // namespace Bridge::Test\n")
})
{
    string path = Path.Combine(output, name);
    File.WriteAllText(path, body, bom);
    var bytes = File.ReadAllBytes(path);
    Generate(extra, publicationFailure: true);
    Require(File.ReadAllBytes(path).SequenceEqual(bytes) && Snapshot() == baseline, "Overwrote handwritten " + name);
    File.AppendAllText(inventory, "\n" + name);
    Generate(fixture, publicationFailure: true);
    Generate(extra, publicationFailure: true);
    Require(File.ReadAllBytes(path).SequenceEqual(bytes), "Trusted a stale inventory for " + name);
    File.WriteAllText(inventory, saved);
    File.Delete(path);
}
// Even an exact legacy file is unowned until listed. Simulate an
// interrupted upgrade where the old file is still at its destination.
const string legacy = "#pragma once\n\n#include <Bridge/initializeReinterop.h>\n\nnamespace Bridge::Test {\n" +
    "class Entry {\n  private: friend std::uint8_t (::initializeReinterop)(std::uint64_t validationHash, void** functionPointers, std::int32_t count);\n};\n} // namespace Bridge::Test\n";
string legacyPath = Path.Combine(output, entryHeader);
File.WriteAllText(legacyPath, legacy, bom);
Generate(extra, publicationFailure: true);
Require(File.ReadAllText(legacyPath) == legacy && Snapshot() == baseline, "Adopted unlisted legacy header");
File.AppendAllText(inventory, "\n" + entryHeader);
string work = Path.Combine(output, ".reinterop-transaction");
Directory.CreateDirectory(work);
File.Copy(legacyPath, Path.Combine(work, "0.old"));
File.WriteAllText(Path.Combine(work, "0.new"), "unfinished");
File.WriteAllText(Path.Combine(work, "pending"), entryHeader);
Generate(extra);
Require(Snapshot() == alternative && !Directory.Exists(work), "Interrupted migration failed");
Generate(fixture);
Require(Snapshot() == baseline, "Migration changed subsequent generation");
Console.WriteLine("Legacy migration and handwritten file preservation passed");

string sentinel = Path.Combine(root, "outside.cpp");
File.WriteAllText(sentinel, "keep");
foreach (var bad in new[]{"src/../../outside.cpp",sentinel,"src/owned.cpp"})
{
    string owned = Path.Combine(output, "src/owned.cpp");
    File.WriteAllText(owned, "keep");
    File.AppendAllText(inventory, "\n"+bad);
    Generate(extra, publicationFailure: true);
    Require(File.ReadAllText(sentinel) == "keep" && File.ReadAllText(owned) == "keep", "Unowned file changed");
    File.WriteAllText(inventory, saved);
    File.Delete(owned);
}
string link = Path.Combine(output, "src/link");
Directory.CreateSymbolicLink(link, root);
File.AppendAllText(inventory, "\nsrc/link/outside.cpp");
Generate(extra, publicationFailure: true);
Directory.Delete(link);
File.WriteAllText(inventory, saved);
Require(Snapshot() == baseline, "Invalid inventory changed output");

// Simulate a killed writer after a replacement, then a blocked cleanup.
Directory.CreateDirectory(work);
// The journal can become visible before any destination directory exists.
string pending = Path.Combine(work, "pending");
string unseen = "src/Uncreated/Deep/New.cpp";
File.WriteAllLines(pending, new[] { unseen, "include/Uncreated/Deep/New.h" });
Generate(fixture);
Require(Snapshot() == baseline && !Directory.Exists(work) &&
    !Directory.Exists(Path.Combine(output, "src/Uncreated")), "Pre-write rollback left a journal or created directories");

Directory.CreateDirectory(work);
string changedFile = "src/Bridge/Test/Same.cpp";
File.Copy(Path.Combine(output, changedFile), Path.Combine(work,"0.old"));
File.AppendAllText(Path.Combine(output, changedFile), "// interrupted");
File.WriteAllText(Path.Combine(work, "0.new"), "incomplete copy");
File.WriteAllLines(pending, new[] { changedFile, unseen, "src/blocked.cpp" });
string blocker = Path.Combine(output, "src/blocked.cpp");
File.WriteAllText(blocker, "handwritten");
Generate(extra, publicationFailure: true);
Require(File.Exists(pending) && File.ReadAllText(blocker) == "handwritten" &&
    Snapshot() == baseline, "Recovery lost its backup or deleted an unrelated file");
File.Delete(blocker);
Generate(fixture);
Require(Snapshot() == baseline && !Directory.Exists(work), "Recovery failed");
string blocked = Path.Combine(output,"src/stale.cpp");
Directory.CreateDirectory(blocked);
File.AppendAllText(inventory, "\nsrc/stale.cpp");
Generate(extra, publicationFailure: true);
Require(File.ReadAllText(inventory).Contains("src/stale.cpp"), "Failed cleanup dropped from inventory");
Directory.Delete(blocked);
Generate(extra);
Require(Snapshot() == alternative, "Retry failed");
Console.WriteLine("Concurrent publication, recovery, cleanup and confinement passed");
Directory.Delete(root, true);


sealed class SiblingGenerator : ISourceGenerator
{
    public void Initialize(GeneratorInitializationContext context) {}
    public void Execute(GeneratorExecutionContext context) =>
        context.AddSource("Sibling", "static class Sibling { public static int Value() => 42; }");
}

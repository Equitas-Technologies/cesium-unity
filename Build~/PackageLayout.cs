using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Build
{
    /// <summary>
    /// The guard each Editor and player slice of a package puts around its
    /// generated Reinterop bindings, and where its native library lives.
    /// <see cref="Package"/> writes packages with these, and
    /// <see cref="VerifyPackage"/> checks them.
    /// </summary>
    public static class PackageLayout
    {
        /// <summary>
        /// A native library that must be in <see cref="Directory"/>, relative
        /// to the package root, or with <see cref="Recursive"/> in one of its
        /// subdirectories.
        /// </summary>
        public record NativeLibrary(string Directory, string FileName, bool Recursive)
        {
            public override string ToString() =>
                Recursive ? $"{Directory}/**/{FileName}" : $"{Directory}/{FileName}";
        }

        public record Slice(string Name, string Condition, NativeLibrary[] NativeLibraries);

        public static readonly Slice[] Editors = new[]
        {
            new Slice("Windows", "UNITY_EDITOR_WIN", new NativeLibrary[] { new("Editor", "CesiumForUnityNative.dll", false) }),
            // A universal library, or one per CPU in arm64/ and x86_64/.
            new Slice("macOS", "UNITY_EDITOR_OSX", new NativeLibrary[] { new("Editor", "libCesiumForUnityNative.dylib", true) }),
            new Slice("Linux", "UNITY_EDITOR_LINUX", new NativeLibrary[] { new("Editor", "libCesiumForUnityNative.so", false) }),
        };

        public static readonly Slice[] Players = new[]
        {
            new Slice("Windows", "!UNITY_EDITOR && UNITY_STANDALONE_WIN", new NativeLibrary[] { new("Plugins/Standalone", "CesiumForUnityNative.dll", true) }),
            new Slice("UWP", "!UNITY_EDITOR && UNITY_WSA", new NativeLibrary[] { new("Plugins/WSA", "CesiumForUnityNative.dll", true) }),
            new Slice("Android", "!UNITY_EDITOR && UNITY_ANDROID", new NativeLibrary[] { new("Plugins/Android", "libCesiumForUnityNative.so", true) }),
            new Slice("Web", "!UNITY_EDITOR && UNITY_WEBGL", new NativeLibrary[] { new("Plugins/WebGL", "libCesiumForUnityNative.a", true) }),
            new Slice("Linux", "!UNITY_EDITOR && UNITY_STANDALONE_LINUX", new NativeLibrary[] { new("Plugins/Standalone", "libCesiumForUnityNative.so", true) }),
            new Slice("macOS", "!UNITY_EDITOR && UNITY_STANDALONE_OSX", new NativeLibrary[] { new("Plugins/Standalone", "libCesiumForUnityNative.dylib", true) }),
            new Slice("iOS", "!UNITY_EDITOR && UNITY_IOS", new NativeLibrary[] { new("Plugins/iOS", "libCesiumForUnityNative.a", true) }),
            new Slice("visionOS", "!UNITY_EDITOR && UNITY_VISIONOS", new NativeLibrary[]
            {
                new("Plugins/VisionOS/xros", "libCesiumForUnityNative.a", true),
                new("Plugins/VisionOS/xrsimulator", "libCesiumForUnityNative.a", true),
            }),
        };

        /// <summary>
        /// The Editor slice that a package built on this machine contains.
        /// </summary>
        public static Slice HostEditor()
        {
            if (OperatingSystem.IsWindows())
                return GetEditor("Windows");
            if (OperatingSystem.IsMacOS())
                return GetEditor("macOS");
            if (OperatingSystem.IsLinux())
                return GetEditor("Linux");
            throw new PlatformNotSupportedException("The Unity Editor runs only on Windows, macOS and Linux.");
        }

        public static Slice GetEditor(string name) => Find(Editors, name, "Editor");

        public static Slice GetPlayer(string name) => Find(Players, name, "player");

        public static IEnumerable<Slice> All => Editors.Concat(Players);

        /// <summary>
        /// Returns the paths of the native library's files in the package.
        /// </summary>
        public static List<string> FindNativeLibrary(string packageRoot, NativeLibrary library)
        {
            string directory = Path.Combine(packageRoot, library.Directory);
            if (!Directory.Exists(directory))
                return new List<string>();
            return Directory.EnumerateFiles(
                directory,
                library.FileName,
                library.Recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly).ToList();
        }

        /// <summary>
        /// Writes a .meta file for each Editor native library that lacks one,
        /// marking it as an Editor plug-in. Unity ignores an asset without a
        /// .meta file in a package installed from a .tgz or a registry, and the
        /// native build doesn't write one.
        /// </summary>
        public static void WriteMissingEditorLibraryMetas(string packageRoot, TextWriter log)
        {
            foreach (Slice editor in Editors)
            {
                foreach (NativeLibrary library in editor.NativeLibraries)
                {
                    foreach (string file in FindNativeLibrary(packageRoot, library))
                    {
                        string meta = file + ".meta";
                        if (File.Exists(meta))
                            continue;
                        File.WriteAllText(meta, string.Format(EditorPluginMeta, Guid.NewGuid().ToString("N")), new UTF8Encoding(false));
                        log.WriteLine($"Wrote {Path.GetRelativePath(packageRoot, meta).Replace('\\', '/')}");
                    }
                }
            }
        }

        // The importer settings upstream's packages use for their Editor
        // plug-ins: enabled in the Editor only. The Editor skips libraries
        // built for another OS.
        private const string EditorPluginMeta =
            "fileFormatVersion: 2\n" +
            "guid: {0}\n" +
            "PluginImporter:\n" +
            "  externalObjects: {{}}\n" +
            "  serializedVersion: 2\n" +
            "  iconMap: {{}}\n" +
            "  executionOrder: {{}}\n" +
            "  defineConstraints: []\n" +
            "  isPreloaded: 0\n" +
            "  isOverridable: 1\n" +
            "  isExplicitlyReferenced: 0\n" +
            "  validateReferences: 1\n" +
            "  platformData:\n" +
            "  - first:\n" +
            "      Any: \n" +
            "    second:\n" +
            "      enabled: 0\n" +
            "      settings: {{}}\n" +
            "  - first:\n" +
            "      Editor: Editor\n" +
            "    second:\n" +
            "      enabled: 1\n" +
            "      settings:\n" +
            "        DefaultValueInitialized: true\n" +
            "  userData: \n" +
            "  assetBundleName: \n" +
            "  assetBundleVariant: \n";

        private static Slice Find(Slice[] slices, string name, string kind)
        {
            Slice? slice = slices.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
            if (slice == null)
                throw new ArgumentException(
                    $"Unknown {kind} '{name}'. Expected one of: {string.Join(", ", slices.Select(s => s.Name))}.");
            return slice;
        }
    }
}

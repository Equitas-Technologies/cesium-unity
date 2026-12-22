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
        /// A platform a native library is enabled for in its .meta file:
        /// the BuildTargetGroup and BuildTarget names Unity writes, and that
        /// platform's importer settings.
        /// </summary>
        public record PluginPlatform(string Group, string Target, (string Key, string Value)[] Settings);

        /// <summary>
        /// The platforms a native library at <paramref name="relativePath"/>
        /// (relative to the package root, with forward slashes) is enabled
        /// for, derived from where it is. The OS and CPU come from its folder,
        /// such as Editor/arm64 or Plugins/Android/x86_64, so a library keeps
        /// the right settings however it got there. An empty array means the
        /// library is shipped but disabled everywhere. Null means the path is
        /// not one this package puts a native library at.
        /// </summary>
        public static PluginPlatform[]? NativeLibraryPlatforms(string relativePath)
        {
            ReadOnlySpan<char> path = relativePath;
            // The number of segments in the path, the file name's included.
            int segments = path.Count('/') + 1;
            ReadOnlySpan<char> file = path.Slice(path.LastIndexOf('/') + 1);
            ReadOnlySpan<char> extension = Path.GetExtension(file);

            // The first three segments, such as Plugins, Android and arm64 in
            // Plugins/Android/arm64/libCesiumForUnityNative.so. The last range
            // takes the rest of the path, and a range past the end is empty.
            Span<Range> ranges = stackalloc Range[4];
            path.Split(ranges, '/');
            ReadOnlySpan<char> top = path[ranges[0]];
            ReadOnlySpan<char> second = path[ranges[1]];
            ReadOnlySpan<char> third = path[ranges[2]];

            if (top is "Editor")
            {
                if (!file.Contains("CesiumForUnityNative", StringComparison.Ordinal))
                    return null;
                // A CPU folder, such as arm64 in Editor/arm64, if there is one.
                bool inCpuFolder = segments > 2;
                switch (extension)
                {
                    case ".dll" when !inCpuFolder:
                        return new[] { EditorPlatform("Windows", "x86_64") };
                    case ".so" when !inCpuFolder:
                        return new[] { EditorPlatform("Linux", "x86_64") };
                    case ".dylib":
                        string? appleCpu = AppleCpu(second, inCpuFolder);
                        return appleCpu == null ? null : new[] { EditorPlatform("OSX", appleCpu) };
                }
                return null;
            }

            if (top is not "Plugins" || segments < 3)
                return null;

            // The folder below the platform's own, such as arm64 in
            // Plugins/Android/arm64, if there is one.
            bool inFolder = segments > 3;
            switch (second)
            {
                case "Standalone":
                    switch (extension)
                    {
                        case ".dll" when !inFolder:
                            return new[] { Player("Standalone", "Win64", ("CPU", "x86_64")) };
                        case ".so" when !inFolder:
                            return new[] { Player("Standalone", "Linux64", ("CPU", "x86_64")) };
                        case ".dylib":
                            string? cpu = AppleCpu(third, inFolder);
                            return cpu == null ? null : new[] { Player("Standalone", "OSXUniversal", ("CPU", cpu)) };
                    }
                    return null;
                case "WSA" when extension is ".dll" && segments == 4:
                {
                    string? cpu = third switch { "x86_64" => "X64", "arm64" => "ARM64", _ => null };
                    return cpu == null ? null : new[] { Player("Windows Store Apps", "WindowsStoreApps", ("CPU", cpu)) };
                }
                case "Android" when extension is ".so" && segments == 4:
                {
                    string? cpu = third switch { "x86_64" => "X86_64", "arm64" => "ARM64", _ => null };
                    return cpu == null ? null : new[] { Player("Android", "Android", ("CPU", cpu)) };
                }
                // Static libraries: CesiumForUnityNative and the archives
                // it links against, which the native build installs in lib/.
                case "iOS" when extension is ".a":
                    return new[] { Player("iPhone", "iOS", ("AddToEmbeddedBinaries", "false"), ("CPU", "AnyCPU")) };
                case "WebGL" when extension is ".a":
                    // Unity's Web runtime defines the same symbols as astcenc.
                    return file is "libastcenc-none-static.a" ? Array.Empty<PluginPlatform>() : new[] { Player("WebGL", "WebGL") };
                case "VisionOS" when extension is ".a" && third is "xros" or "xrsimulator":
                    // Both SDKs are ARM64. CesiumVisionOSBuildProcessor picks
                    // the folder that matches the SDK being built for.
                    return new[] { Player("VisionOS", "VisionOS", ("CPU", "ARM64")) };
            }
            return null;
        }

        /// <summary>
        /// The package-relative paths of every native library in the
        /// package's Editor and Plugins folders.
        /// </summary>
        public static IEnumerable<string> FindAllNativeLibraries(string packageRoot)
        {
            string[] extensions = { ".dll", ".dylib", ".so", ".a", ".bundle" };
            foreach (string top in new[] { "Editor", "Plugins" })
            {
                string directory = Path.Combine(packageRoot, top);
                if (!Directory.Exists(directory))
                    continue;
                foreach (string file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
                {
                    if (extensions.Contains(Path.GetExtension(file)))
                        yield return Path.GetRelativePath(packageRoot, file).Replace('\\', '/');
                }
            }
        }

        /// <summary>
        /// Writes the .meta file of every native library in the package from
        /// <see cref="NativeLibraryPlatforms"/>, keeping the GUID of a .meta
        /// file that is already there. The native build doesn't write .meta
        /// files, and Unity writes them from wherever the library was when it
        /// imported it, or only a GUID, so they are rewritten here rather than
        /// trusted. Unity ignores an asset without a .meta file in a package
        /// installed from a .tgz or a registry, and reads the settings of one
        /// from its .meta file only. Returns the libraries whose location
        /// gives no platform.
        /// </summary>
        public static List<string> WriteNativeLibraryMetas(string packageRoot, TextWriter log)
        {
            List<string> errors = new List<string>();
            int unchanged = 0, dependencies = 0;
            foreach (string relative in FindAllNativeLibraries(packageRoot))
            {
                PluginPlatform[]? platforms = NativeLibraryPlatforms(relative);
                if (platforms == null)
                {
                    errors.Add($"{relative} is not where this package puts a native library, so its platform and CPU are unknown.");
                    continue;
                }

                string meta = Path.Combine(packageRoot, relative + ".meta");
                string? existing = File.Exists(meta) ? File.ReadAllText(meta) : null;
                string guid = (existing == null ? null : ReadGuid(existing)) ?? Guid.NewGuid().ToString("N");
                string content = PluginMeta(guid, platforms);
                if (content == existing)
                {
                    ++unchanged;
                    continue;
                }
                File.WriteAllText(meta, content, new UTF8Encoding(false));
                // List the plug-ins themselves. The static archives they link
                // against are many, and follow the same settings.
                if (Path.GetFileName(relative).Contains("CesiumForUnityNative", StringComparison.Ordinal))
                    log.WriteLine($"{(existing == null ? "Wrote" : "Updated")} {relative}.meta: {Describe(platforms)}");
                else
                    ++dependencies;
            }
            if (dependencies > 0)
                log.WriteLine($"Wrote the .meta files of {dependencies} static libraries the plug-ins link against.");
            if (unchanged > 0)
                log.WriteLine($"{unchanged} native library .meta files were already right.");
            return errors;
        }

        /// <summary>
        /// Checks that every native library has the .meta file
        /// <see cref="WriteNativeLibraryMetas"/> writes for its location.
        /// </summary>
        public static List<string> CheckNativeLibraryMetas(string packageRoot)
        {
            List<string> errors = new List<string>();
            foreach (string relative in FindAllNativeLibraries(packageRoot))
            {
                PluginPlatform[]? platforms = NativeLibraryPlatforms(relative);
                if (platforms == null)
                {
                    errors.Add($"{relative} is not where this package puts a native library, so its platform and CPU are unknown.");
                    continue;
                }
                string meta = Path.Combine(packageRoot, relative + ".meta");
                if (!File.Exists(meta))
                {
                    errors.Add($"{relative} has no .meta file, so Unity ignores it in an installed package.");
                    continue;
                }
                string existing = File.ReadAllText(meta);
                string? guid = ReadGuid(existing);
                if (guid == null || existing != PluginMeta(guid, platforms))
                    errors.Add($"{relative}.meta isn't the one its location calls for, which enables it for {Describe(platforms)} only.");
            }
            return errors;
        }

        private static PluginPlatform EditorPlatform(string os, string cpu) =>
            new("Editor", "Editor", new[] { ("CPU", cpu), ("DefaultValueInitialized", "true"), ("OS", os) });

        private static PluginPlatform Player(string group, string target, params (string, string)[] settings) =>
            new(group, target, settings);

        // A universal macOS library, or one in an arm64/ or x86_64/ folder.
        private static string? AppleCpu(ReadOnlySpan<char> folder, bool inFolder) =>
            !inFolder ? "AnyCPU" : folder switch
            {
                "arm64" => "ARM64",
                "x86_64" => "x86_64",
                _ => null,
            };

        private static string? ReadGuid(string meta)
        {
            foreach (string line in meta.Split('\n'))
            {
                string trimmed = line.Trim();
                if (trimmed.StartsWith("guid:", StringComparison.Ordinal))
                {
                    string guid = trimmed.Substring("guid:".Length).Trim();
                    return guid.Length == 32 && guid.All(Uri.IsHexDigit) ? guid : null;
                }
            }
            return null;
        }

        private static string Describe(PluginPlatform[] platforms) =>
            platforms.Length == 0
                ? "no platform"
                : string.Join(", ", platforms.Select(p =>
                    (p.Target == "Editor" ? "Editor" : p.Target) +
                    (p.Settings.Any(s => s.Key == "OS") ? " " + p.Settings.First(s => s.Key == "OS").Value : "") +
                    (p.Settings.Any(s => s.Key == "CPU") ? " " + p.Settings.First(s => s.Key == "CPU").Value : "")));

        // A PluginImporter .meta file in the serializedVersion 2 form, which
        // every Unity version the package supports reads. "Any" is disabled
        // so that only the platforms listed are, and the Editor is listed
        // whether or not it is enabled, as Unity writes it.
        private static string PluginMeta(string guid, PluginPlatform[] platforms)
        {
            StringBuilder s = new StringBuilder();
            s.Append("fileFormatVersion: 2\n");
            s.Append($"guid: {guid}\n");
            s.Append("PluginImporter:\n");
            s.Append("  externalObjects: {}\n");
            s.Append("  serializedVersion: 2\n");
            s.Append("  iconMap: {}\n");
            s.Append("  executionOrder: {}\n");
            s.Append("  defineConstraints: []\n");
            s.Append("  isPreloaded: 0\n");
            s.Append("  isOverridable: 1\n");
            s.Append("  isExplicitlyReferenced: 0\n");
            s.Append("  validateReferences: 1\n");
            s.Append("  platformData:\n");

            List<(PluginPlatform Platform, bool Enabled)> entries = new List<(PluginPlatform, bool)>
            {
                (new PluginPlatform("Any", "", Array.Empty<(string, string)>()), false),
            };
            if (!platforms.Any(p => p.Group == "Editor"))
                entries.Add((new PluginPlatform("Editor", "Editor", new[] { ("DefaultValueInitialized", "true") }), false));
            entries.AddRange(platforms.Select(p => (p, true)));

            foreach ((PluginPlatform platform, bool enabled) in entries)
            {
                s.Append("  - first:\n");
                s.Append($"      {platform.Group}: {platform.Target}\n");
                s.Append("    second:\n");
                s.Append($"      enabled: {(enabled ? 1 : 0)}\n");
                if (platform.Settings.Length == 0)
                {
                    s.Append("      settings: {}\n");
                    continue;
                }
                s.Append("      settings:\n");
                foreach ((string key, string value) in platform.Settings)
                    s.Append($"        {key}: {value}\n");
            }

            s.Append("  userData: \n");
            s.Append("  assetBundleName: \n");
            s.Append("  assetBundleVariant: \n");
            return s.ToString();
        }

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

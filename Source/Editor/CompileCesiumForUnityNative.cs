#if UNITY_EDITOR
using UnityEditor;
using UnityEngine;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using System.Diagnostics;
using System.Linq;
using System.Security.Cryptography;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.IO;
using System.Text;
using System;
using System.Collections.Generic;
#if UNITY_ANDROID
using UnityEditor.Android;
#endif

namespace CesiumForUnity
{
    [FilePath("ProjectSettings/CesiumNativeBuild.asset", FilePathAttribute.Location.ProjectFolder)]
    internal class NativePlayerSettings : ScriptableSingleton<NativePlayerSettings>
    {
        internal enum Optimization { Speed, Size }
        [SerializeField] private Optimization _optimization;

        [SettingsProvider]
        private static SettingsProvider CreateProvider()
        {
            return new SettingsProvider("Project/Cesium Native Player", SettingsScope.Project)
            {
                guiHandler = _ =>
                {
                    var selected = (Optimization)EditorGUILayout.EnumPopup("Final player", instance._optimization);
                    if (selected != instance._optimization)
                    {
                        instance._optimization = selected;
                        instance.Save(true);
                    }
                }
            };
        }

        internal static string Configuration(bool development, string profile)
        {
            if (development)
                return profile == "Debug" ? "Debug" : "RelWithDebInfo";
            switch (profile)
            {
                case null:
                case "":
                    return instance._optimization == Optimization.Size ? "MinSizeRel" : "Release";
                case "Speed": return "Release";
                case "Size": return "MinSizeRel";
                default: throw new BuildFailedException("Set CESIUM_NATIVE_PROFILE to Speed or Size for a final player.");
            }
        }
    }

    internal struct PlatformToBuild
    {
        public BuildTargetGroup platformGroup;
        public BuildTarget platform;
        public bool isDevelopment;
        public bool isCleanBuild;
    }

    internal enum LibraryCpuArchitecture
    {
        x86_64,
        ARM64
    }

    /// <summary>
    /// When the user builds a Player (built game) in the Unity Editor, this class manages
    /// automatically compiling a suitable version of the native C++ CesiumForUnityNative
    /// shared library to go with it.
    /// </summary>
    internal class CompileCesiumForUnityNative :
        AssetPostprocessor,
        IPreprocessBuildWithReport,
        IPostBuildPlayerScriptDLLs
    {
        internal class LibraryToBuild
        {
            public BuildTarget Platform = BuildTarget.StandaloneWindows64;
            public BuildTargetGroup PlatformGroup = BuildTargetGroup.Standalone;
            public LibraryCpuArchitecture? Cpu = null;
            public string SourceDirectory = "";
            public string BuildDirectory = "build";
            public string GeneratedDirectoryName = "generated-Unknown";
            public string Configuration = "RelWithDebInfo";
            public string InstallDirectory = "";
            public string CacheDirectory = "";
            public bool CleanBuild = false;
            public string Toolchain;
            public List<string> ExtraConfigureArgs = new List<string>();
            public List<string> ExtraBuildArgs = new List<string>();
        }

        // This field is static because OnPreprocessBuild and OnPreprocessAsset are called on different
        // instances of this class.
        private static Dictionary<string, LibraryToBuild> importsInProgress = new Dictionary<string, LibraryToBuild>();

        /// <summary>
        /// At the start of the build, create placeholders for the CesiumForUnityNative shared
        /// libraries that will be produced during the build.
        /// </summary>
        /// <remarks>
        /// <para>
        /// This is necessary because, if a shared library is not present at the start of the build,
        /// Unity won't pick it up if it is created during the build. However, as long as it exists,
        /// Unity will pick up the latest version.
        /// </para>
        /// <para>
        /// The shared library assets are imported synchronously, and Unity will call
        /// `OnPreprocessAsset` at the start of the import in order to allow us to set
        /// the import settings.
        /// </para>
        /// </remarks>
        /// <param name="report"></param>
        public void OnPreprocessBuild(BuildReport report)
        {
            // Clear the generated code (if we're told where it is) in case there's something hanging around from a previous build.
            string? deletePath = Environment.GetEnvironmentVariable("CESIUM_GENERATED_CODE_PATH_DELETE_BEFORE_BUILD");
            if (!String.IsNullOrEmpty(deletePath) && Directory.Exists(deletePath))
            {
                Directory.Delete(deletePath, true);
            }

            importsInProgress.Clear();

            AssetDatabase.StartAssetEditing();
            try
            {
                LibraryToBuild[] libraries = GetLibrariesToBuildForPlatform(report.summary, finalLibrariesOnly: true);
                foreach (LibraryToBuild library in libraries)
                {
                    CreatePlaceholders(library, "CesiumForUnityNative");
                }
            }
            finally
            {
                AssetDatabase.StopAssetEditing();
                importsInProgress.Clear();
            }
        }

        internal static void CreatePlaceholders(LibraryToBuild libraryToBuild, string sharedLibraryName)
        {
            Directory.CreateDirectory(libraryToBuild.InstallDirectory);

            string libraryFilename = GetSharedLibraryFilename(sharedLibraryName, libraryToBuild.Platform);
            string libraryPath = Path.Combine(libraryToBuild.InstallDirectory, libraryFilename);
            if (!File.Exists(libraryPath))
                File.WriteAllText(libraryPath, "This is not a real shared library, it is a placeholder.", Encoding.UTF8);

            string importPath = PluginAssetPath(libraryToBuild, libraryPath);
            importsInProgress.Add(importPath, libraryToBuild);
            AssetDatabase.ImportAsset(importPath, ImportAssetOptions.ForceSynchronousImport);
        }

        private static string PluginAssetPath(LibraryToBuild library, string path)
        {
            string package = Path.GetDirectoryName(library.SourceDirectory);
            return "Packages/com.cesium.unity/" + Path.GetRelativePath(package, path).Replace('\\', '/');
        }

        private static string GetSharedLibraryFilename(string baseName, BuildTarget target)
        {
            switch (target)
            {
                case BuildTarget.StandaloneWindows:
                case BuildTarget.StandaloneWindows64:
                case BuildTarget.WSAPlayer:
                    return $"{baseName}.dll";
#if UNITY_6000_0_OR_NEWER
                case BuildTarget.VisionOS:
#endif
                case BuildTarget.iOS:
                    return $"lib{baseName}.a";
                case BuildTarget.StandaloneOSX:
                    return $"lib{baseName}.dylib";
                case BuildTarget.WebGL:
                    return $"lib{baseName}.a";
                default:
                    // Assume Linux-ish
                    return $"lib{baseName}.so";
            }
        }

        /// <summary>
        /// This Unity message is invoked at the start of the asset imports initiated in OnPreprocessBuild
        /// above and allows us to configure how the placeholder shared libraries are imported.
        /// </summary>
        private void OnPreprocessAsset()
        {
            LibraryToBuild libraryToBuild;
            if (!importsInProgress.TryGetValue(assetPath, out libraryToBuild))
                return;

            PluginImporter importer = this.assetImporter as PluginImporter;
            if (importer == null)
                return;

            CompileCesiumForUnityNative.ConfigurePlugin(libraryToBuild, importer);
        }

        private static void ConfigurePlugin(LibraryToBuild library, PluginImporter importer)
        {
            importer.SetCompatibleWithAnyPlatform(false);
            importer.SetCompatibleWithEditor(false);
            importer.SetCompatibleWithPlatform(library.Platform, true);

            if (IsVisionOS(library.Platform))
                importer.SetPlatformData(library.Platform, "CPU", "ARM64");

            if (library.Platform == BuildTarget.Android ||
                library.Platform == BuildTarget.StandaloneOSX)
            {
                if(library.Cpu != null)
                    importer.SetPlatformData(library.Platform, "CPU", library.Cpu.ToString());
            }
            else if (library.Platform == BuildTarget.WSAPlayer)
            {
                string wsaPlatform = null;
                if (library.Cpu == LibraryCpuArchitecture.ARM64)
                    wsaPlatform = "ARM64";
                else if (library.Cpu == LibraryCpuArchitecture.x86_64)
                    wsaPlatform = "X64";
                else
                    UnityEngine.Debug.LogAssertion("Unsupported processor: " + library.Cpu);
                importer.SetPlatformData(library.Platform, "CPU", wsaPlatform);
            }
        }

        private static void OnPostprocessAllAssets(
            string[] importedAssets,
            string[] deletedAssets,
            string[] movedAssets,
            string[] movedFromAssetPaths,
            bool didDomainReload)
        {
            // On macOS, the settings in OnPreprocessAsset above seem to be ignored.
            // So reapply here as well.
            foreach (string imported in importedAssets)
            {
                LibraryToBuild libraryToBuild;
                if (!importsInProgress.TryGetValue(imported, out libraryToBuild))
                    continue;

                PluginImporter importer = AssetImporter.GetAtPath(imported) as PluginImporter;
                if (importer == null)
                    continue;

                CompileCesiumForUnityNative.ConfigurePlugin(libraryToBuild, importer);
            }
        }

        public int callbackOrder => 0;

        /// <summary>
        /// True if Unity should exit immediately after `OnPostBuildPlayerScriptDLLs` completes.
        /// </summary>
        public static bool ExitAfterCompile = false;

        /// <summary>
        /// The exit code of the last step of the build process, such as cmake or lipo.
        /// </summary>
        private static int LastRunExitCode = 0;

        /// <summary>
        /// Invoked after the managed script assemblies are compiled, including the CesiumForUnity
        /// managed code. Building the CesiumForUnity assembly will generate C++ code via Reinterop,
        /// so we implement this method in order to compile that generated C++ code to a shared library
        /// and inject it into the in-progress Player build.
        /// </summary>
        /// <param name="report"></param>
        public void OnPostBuildPlayerScriptDLLs(BuildReport report)
        {
            LibraryToBuild[] libraries = GetLibrariesToBuildForPlatform(report.summary, finalLibrariesOnly: false);
            foreach (LibraryToBuild library in libraries)
            {
                BuildNativeLibrary(library);
            }

            if (report.summary.platform == BuildTarget.StandaloneOSX)
            {
                // On macOS, build for both ARM64 and x64, and then use the lipo tool to combine
                // the libraries for the two CPUs into a single library.
                List<string> args = new List<string>();
                args.Add("-create");
                foreach (LibraryToBuild library in libraries)
                {
                    if (library.Configuration != libraries[0].Configuration)
                        throw new BuildFailedException("Cannot merge different Cesium native profiles.");
                    args.Add(Path.Combine(library.CacheDirectory, "libCesiumForUnityNative.dylib"));
                }
                args.Add("-output");
                args.Add(Path.GetFullPath(Path.Combine(libraries[0].InstallDirectory, "..", "libCesiumForUnityNative.dylib")));
                Process p = Process.Start("lipo", string.Join(" ", args.Select(arg => "\"" + arg + "\"")));
                p.WaitForExit();
                if (p.ExitCode != 0)
                {
                    UnityEngine.Debug.LogError($"Invocation of 'lipo' tool failed. The command-line was:{Environment.NewLine}lipo {string.Join(' ', args)}");
                    LastRunExitCode = p.ExitCode;
                    throw new BuildFailedException("Cannot merge Cesium macOS player libraries.");
                }
            }

            if (ExitAfterCompile)
            {
                EditorApplication.Exit(LastRunExitCode);
            }
        }

        /// <summary>
        /// 
        /// </summary>
        /// <param name="summary"></param>
        /// <param name="finalLibrariesOnly">
        /// True if only the final libraries shipped to end users should be included, not any intermediate libraries created along the way.
        /// This affects the macOS libraries, where two libraries are built (for x64 and ARM64), but then they are compiled into a
        /// single library supporting both platforms.
        /// </param>
        /// <returns></returns>
        private static LibraryToBuild[] GetLibrariesToBuildForPlatform(BuildSummary summary, bool finalLibrariesOnly)
        {
            List<LibraryToBuild> result = new List<LibraryToBuild>();

            if (summary.platform == BuildTarget.StandaloneOSX)
            {
                if (finalLibrariesOnly)
                {
                    result.Add(GetLibraryToBuild(summary));
                }
                else
                {
                    result.Add(GetLibraryToBuild(summary, LibraryCpuArchitecture.x86_64));
                    result.Add(GetLibraryToBuild(summary, LibraryCpuArchitecture.ARM64));
                }
            }
            else if (summary.platform == BuildTarget.Android)
            {
                // We support ARM64 and x86_64. If any other architectures are enabled, log a warning.
                AndroidArchitecture supported = AndroidArchitecture.ARM64 | AndroidArchitecture.X86_64;
                if ((PlayerSettings.Android.targetArchitectures & ~supported) != 0)
                    UnityEngine.Debug.LogWarning("Cesium for Unity only supports the ARM64 and x86_64 CPU architectures on Android. Other architectures will not work.");

                if (PlayerSettings.Android.targetArchitectures.HasFlag(AndroidArchitecture.ARM64))
                    result.Add(GetLibraryToBuild(summary, LibraryCpuArchitecture.ARM64));
                if (PlayerSettings.Android.targetArchitectures.HasFlag(AndroidArchitecture.X86_64))
                    result.Add(GetLibraryToBuild(summary, LibraryCpuArchitecture.x86_64));
            }
            else if (summary.platform == BuildTarget.WSAPlayer)
            {
                result.Add(GetLibraryToBuild(summary, LibraryCpuArchitecture.x86_64));
                result.Add(GetLibraryToBuild(summary, LibraryCpuArchitecture.ARM64));
            }
            else
            {
                result.Add(GetLibraryToBuild(summary));
            }

            return result.ToArray();
        }

        public static LibraryToBuild GetLibraryToBuild(BuildSummary summary, LibraryCpuArchitecture? cpu = null)
        {
            return GetLibraryToBuild(new PlatformToBuild()
            {
                platform = summary.platform,
                platformGroup = summary.platformGroup,
                isDevelopment = summary.options.HasFlag(BuildOptions.Development),
                isCleanBuild = summary.options.HasFlag(BuildOptions.CleanBuildCache)
            }, cpu);
        }

        public static LibraryToBuild GetLibraryToBuild(PlatformToBuild platform, LibraryCpuArchitecture? cpu = null)
        {
            string sourceFilename = GetSourceFilePathName();
            string packagePath = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourceFilename), "..", ".."));
            string nativeDirectory = Path.Combine(packagePath, "native~");

            string platformDirectoryName = GetDirectoryNameForPlatform(platform);

            LibraryToBuild library = new LibraryToBuild();
            library.Platform = platform.platform;
            library.PlatformGroup = platform.platformGroup;
            library.Cpu = cpu;
            library.SourceDirectory = nativeDirectory;
            library.BuildDirectory = Path.Combine(nativeDirectory, $"build-{platformDirectoryName}");
            library.GeneratedDirectoryName = $"generated-{platformDirectoryName}";
            library.Configuration = IsEditor(platform)
                ? (platform.isDevelopment ? "Debug" : "RelWithDebInfo")
                : NativePlayerSettings.Configuration(platform.isDevelopment,
                    Environment.GetEnvironmentVariable("CESIUM_NATIVE_PROFILE"));
            library.InstallDirectory = GetInstallDirectoryForPlatform(platform, packagePath);
            library.CleanBuild = platform.isCleanBuild;

            if (IsEditor(platform))
                library.ExtraConfigureArgs.Add("-DEDITOR=on");

            if (platform.platformGroup == BuildTargetGroup.Android)
            {
                library.Toolchain = $"extern/android-toolchain.cmake";
                if (cpu == null)
                    cpu = LibraryCpuArchitecture.ARM64;
                if (cpu == LibraryCpuArchitecture.x86_64)
                    library.ExtraConfigureArgs.Add("-DCMAKE_ANDROID_ARCH_ABI=x86_64");
                else
                    library.ExtraConfigureArgs.Add("-DCMAKE_ANDROID_ARCH_ABI=arm64-v8a");
            }

            if (platform.platformGroup == BuildTargetGroup.iOS)
            {
                library.Toolchain = "extern/ios-toolchain.cmake";
                library.ExtraConfigureArgs.Add("-GXcode");
                library.ExtraConfigureArgs.Add("-DCMAKE_SYSTEM_NAME=iOS");
                library.ExtraConfigureArgs.Add("-DCMAKE_SYSTEM_PROCESSOR=aarch64");
                library.ExtraConfigureArgs.Add("-DCMAKE_OSX_ARCHITECTURES=arm64");
                library.ExtraConfigureArgs.Add("-DOSX_DEPLOYMENT_TARGET=12");
            }

#if UNITY_6000_0_OR_NEWER
            if (IsVisionOS(platform.platform))
            {
                string sdk = CesiumVisionOSBuildProcessor.Sdk;
                library.BuildDirectory += "-" + sdk;
                library.InstallDirectory = Path.Combine(library.InstallDirectory, sdk);
                library.ExtraConfigureArgs.Add("-DCMAKE_SYSTEM_NAME=visionOS");
                library.ExtraConfigureArgs.Add("-DCMAKE_OSX_SYSROOT=" + sdk);
                library.ExtraConfigureArgs.Add("-DCMAKE_OSX_ARCHITECTURES=arm64");
                string deploymentTarget = PlayerSettings.VisionOS.targetOSVersionString;
                if (Version.TryParse(deploymentTarget, out _))
                    library.ExtraConfigureArgs.Add("-DCMAKE_OSX_DEPLOYMENT_TARGET=" + deploymentTarget);
            }
#endif

            if (platform.platform == BuildTarget.StandaloneOSX)
            {
                if (cpu != null)
                    library.ExtraConfigureArgs.Add("-DCMAKE_OSX_ARCHITECTURES=" + cpu.ToString().ToLowerInvariant());

                library.ExtraConfigureArgs.Add(cpu == LibraryCpuArchitecture.ARM64
                    ? "-DCMAKE_OSX_DEPLOYMENT_TARGET=11.0"
                    : "-DCMAKE_OSX_DEPLOYMENT_TARGET=10.15");
            }

            if (platform.platform == BuildTarget.WSAPlayer)
            {
                library.ExtraConfigureArgs.Add("-DCMAKE_SYSTEM_NAME=WindowsStore");
                library.ExtraConfigureArgs.Add("-DCMAKE_SYSTEM_VERSION=10.0");
                switch (cpu)
                {
                    case LibraryCpuArchitecture.x86_64:
                        library.ExtraConfigureArgs.Add("-DCMAKE_SYSTEM_PROCESSOR=AMD64");
                        library.ExtraConfigureArgs.Add("-DCMAKE_GENERATOR_PLATFORM=x64");
                        break;
                    case LibraryCpuArchitecture.ARM64:
                        library.ExtraConfigureArgs.Add("-DCMAKE_SYSTEM_PROCESSOR=ARM64");
                        library.ExtraConfigureArgs.Add("-DCMAKE_GENERATOR_PLATFORM=ARM64");
                        break;
                }
            }

            if (cpu != null)
            {
                library.InstallDirectory = Path.Combine(library.InstallDirectory, cpu.ToString().ToLowerInvariant());
                library.BuildDirectory += "-" + cpu.ToString().ToLowerInvariant();
            }

            return library;
        }

        private static bool IsEditor(PlatformToBuild platform)
        {
            return IsEditor(platform.platformGroup, platform.platform);
        }

        private static bool IsEditor(BuildTargetGroup platformGroup, BuildTarget platform)
        {
            return platformGroup == BuildTargetGroup.Unknown && platform == BuildTarget.NoTarget;
        }

        private static bool IsVisionOS(BuildTarget platform)
        {
#if UNITY_6000_0_OR_NEWER
            return platform == BuildTarget.VisionOS;
#else
            return false;
#endif
        }

        private static bool IsIOS(BuildTargetGroup platformGroup, BuildTarget platform)
        {
            return platformGroup == BuildTargetGroup.iOS && platform == BuildTarget.iOS;
        }

        private static string GetDirectoryNameForPlatform(PlatformToBuild platform)
        {
            return GetDirectoryNameForPlatform(platform.platformGroup, platform.platform);
        }

        private static string GetDirectoryNameForPlatform(BuildTargetGroup platformGroup, BuildTarget platform)
        {
            if (IsEditor(platformGroup, platform))
                return "Editor";
            else if (IsVisionOS(platform))
                return "VisionOS";
            else if (IsIOS(platformGroup, platform))
                return "iOS";
            // Make sure we use "WSA" and not "Metro"
            else if (platformGroup == BuildTargetGroup.WSA)
                return "WSA";
            return platformGroup.ToString();
        }

        private static string GetInstallDirectoryForPlatform(PlatformToBuild platform, string packagePath)
        {
            if (IsEditor(platform))
                return Path.Combine(packagePath, "Editor");
            return Path.Combine(packagePath, "Plugins", GetDirectoryNameForPlatform(platform));
        }

        // Web, iOS and visionOS builds use static libraries (.a files) that need to be marked as only
        // compatible with their respective platform. This is normally done in OnPostprocessAllAssets, but
        // that only includes the main libCesiumForUnityNative.a library, not the other
        // static libraries.
        private static void SetStaticLibrariesPlatform(LibraryToBuild library)
        {
            string pluginsPath = library.InstallDirectory;

            if (!Directory.Exists(pluginsPath))
                return;

            // Find all static library files (.a) in the directory and its subdirectories.
            string[] libraryFiles = Directory.GetFiles(pluginsPath, "*.a", SearchOption.AllDirectories);
            if (libraryFiles.Length == 0)
                return;

            AssetDatabase.StartAssetEditing();

            foreach (string filePath in libraryFiles)
            {
                string assetPath = PluginAssetPath(library, filePath);

                // Get the importer for the asset.
                PluginImporter importer = AssetImporter.GetAtPath(assetPath) as PluginImporter;

                if (importer != null)
                {
                    // Disable "Any Platform" to enable platform-specific settings.
                    importer.SetCompatibleWithAnyPlatform(false);

                    // Exclude from all platforms before enabling the desired one.
                    // This ensures the library is only active on its target platform.
                    importer.SetCompatibleWithPlatform(BuildTarget.Android, false);
                    importer.SetCompatibleWithPlatform(BuildTarget.StandaloneWindows, false);
                    importer.SetCompatibleWithPlatform(BuildTarget.StandaloneWindows64, false);
                    importer.SetCompatibleWithPlatform(BuildTarget.StandaloneOSX, false);
                    importer.SetCompatibleWithPlatform(BuildTarget.StandaloneLinux64, false);
                    importer.SetCompatibleWithEditor(false);

                    // We need to exclude libastcenc-none-static.a for WebGL as it's being installed, but conflicts with
                    // Unity's symbols.
                    bool supportsWebGL = library.Platform == BuildTarget.WebGL && !assetPath.EndsWith("libastcenc-none-static.a");
                    bool supportsIOS = library.Platform == BuildTarget.iOS;

                    importer.SetCompatibleWithPlatform(BuildTarget.WebGL, supportsWebGL);
                    importer.SetCompatibleWithPlatform(BuildTarget.iOS, supportsIOS);

#if UNITY_6000_0_OR_NEWER
                    importer.SetCompatibleWithPlatform(BuildTarget.VisionOS, IsVisionOS(library.Platform));
                    if (IsVisionOS(library.Platform))
                        importer.SetPlatformData(BuildTarget.VisionOS, "CPU", "ARM64");
#endif
                    importer.SaveAndReimport();
                }
            }

            AssetDatabase.StopAssetEditing();
        }

        // Reinterop is generated by the player script compilation, after the
        // placeholder import. Compute the key here, never during preprocessing.
        internal static string VariantKey(LibraryToBuild library)
        {
            string generated = Path.Combine(library.SourceDirectory, library.GeneratedDirectoryName);
            if (!File.Exists(Path.Combine(generated, "src", "initializeReinterop.cpp")))
                throw new BuildFailedException($"Missing Reinterop sources in {generated}. Compile Unity player scripts first.");

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            void Add(string value) => hash.AppendData(Encoding.UTF8.GetBytes(value + "\0"));
            void AddFile(string file)
            {
                Add(Path.GetRelativePath(library.SourceDirectory, file));
                using var sha = SHA256.Create();
                using var stream = File.OpenRead(file);
                hash.AppendData(sha.ComputeHash(stream));
            }

            Add(Application.unityVersion);
            Add(SystemInfo.operatingSystem);
            Add(RuntimeInformation.ProcessArchitecture.ToString());
            Add(EditorApplication.applicationContentsPath);
            Add(library.Platform.ToString());
            Add(library.Cpu.ToString());
            Add(library.Configuration);
            Add(library.Toolchain);
#if UNITY_ANDROID
            Add(AndroidExternalToolsSettings.ndkRootPath);
#endif
            Add(Environment.GetEnvironmentVariable("CESIUM_NATIVE_TOOLCHAIN_ID"));
            if (library.Toolchain != null)
                AddFile(Path.Combine(library.SourceDirectory, library.Toolchain));
            foreach (string arg in library.ExtraConfigureArgs)
                Add(arg);
            foreach (string key in new[] { "CC", "CXX", "CMAKE_GENERATOR", "SDKROOT", "DEVELOPER_DIR",
                "ANDROID_NDK_ROOT", "CESIUM_NATIVE_BUILD_CONTAINER", "CESIUM_VCPKG_RELEASE_ONLY" })
                Add(Environment.GetEnvironmentVariable(key));
            foreach (string path in Directory.EnumerateFiles(generated, "*", SearchOption.AllDirectories)
                .OrderBy(path => path, StringComparer.Ordinal))
                AddFile(path);
            return BitConverter.ToString(hash.GetHashAndReset(), 0, 10).Replace("-", "");
        }

        internal static void StagePlayer(LibraryToBuild library)
        {
            string cache = library.CacheDirectory;
            string destination = library.InstallDirectory;
            string filename = GetSharedLibraryFilename("CesiumForUnityNative", library.Platform);
            if (!File.Exists(Path.Combine(cache, filename)))
                throw new BuildFailedException($"Missing native player artifact {filename} in {cache}");

            Directory.CreateDirectory(destination);
            // Static dependencies can disappear between toolchain revisions.
            // Keep matching importer metadata, removing obsolete archives only.
            if (filename.EndsWith(".a", StringComparison.Ordinal))
            {
                foreach (string old in Directory.GetFiles(destination, "*.a", SearchOption.AllDirectories))
                {
                    if (!File.Exists(Path.Combine(cache, Path.GetRelativePath(destination, old))))
                        File.Delete(old);
                }
            }
            foreach (string file in Directory.EnumerateFiles(cache, "*", SearchOption.AllDirectories))
            {
                if (Path.GetFileName(file) != filename && !file.EndsWith(".a", StringComparison.Ordinal))
                    continue;
                string target = Path.Combine(destination, Path.GetRelativePath(cache, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                File.Copy(file, target, true);
            }
        }

        internal static void BuildNativeLibrary(LibraryToBuild library)
        {
            bool player = library.Platform != BuildTarget.NoTarget;
            if (player)
            {
                library.BuildDirectory += $"-{library.Platform}-{library.Configuration}-{VariantKey(library)}";
                library.CacheDirectory = Path.Combine(library.BuildDirectory, "artifacts");
                if (Directory.Exists(library.CacheDirectory))
                    Directory.Delete(library.CacheDirectory, true);
            }
            else
                library.CacheDirectory = library.InstallDirectory;

            var emscriptenDir = "";
            var deleteTemporaryEmscriptenDir = false;

            if (library.Platform == BuildTarget.WebGL)
            {
                // Find the Emscripten that ships with the Unity WebGL platform
                var editorDir = EditorApplication.applicationContentsPath;
                emscriptenDir = Path.Combine(editorDir, "PlaybackEngines", "WebGLSupport", "BuildTools", "Emscripten");
                if (!Directory.Exists(emscriptenDir))
                {
                    // Check for editor built from source
                    editorDir = new FileInfo(Path.Combine(editorDir, "..", "..", "..", "..")).FullName;
                    emscriptenDir = Path.Combine(editorDir, "WebGLSupport", "BuildTools", "Emscripten");
                    if (!Directory.Exists(emscriptenDir))
                    {
                        // Check for editor built from source on mac
                        editorDir = new FileInfo(Path.Combine(editorDir, "..")).FullName;
                        emscriptenDir = Path.Combine(editorDir, "WebGLSupport", "BuildTools", "Emscripten");
                        if (!Directory.Exists(emscriptenDir))
                        {
                            UnityEngine.Debug.LogError($"Emscripten directory does not exist at: {emscriptenDir}. Cannot build Web version of CesiumForUnityNative.");
                            throw new BuildFailedException("Missing Unity WebGL build tools.");
                        }
                    }
                }

                if (emscriptenDir.Contains(' '))
                {
                    // Some ezvcpkg libraries like openssl fail to build if the path to compilation tools contains spaces.
                    // The default Unity install path on Windows does contain spaces as it's put into "Program Files".
                    // Use subst to map the Emscripten directory to a drive letter, eliminating the space.
                    // When the process finishes, we will delete the mapping.
                    char driveLetter = 'M';
                    if (!Directory.Exists(driveLetter + ":\\"))
                    {
                        Process.Start("subst", driveLetter + ": \"" + emscriptenDir + "\"").WaitForExit();
                        deleteTemporaryEmscriptenDir = true;
                    }
                    emscriptenDir = driveLetter + ":\\";
                }
            }

            if (library.CleanBuild && library.BuildDirectory.Length > 2 && Directory.Exists(library.BuildDirectory))
                Directory.Delete(library.BuildDirectory, true);
            Directory.CreateDirectory(library.BuildDirectory);

            try
            {
                string logFilename = Path.Combine(library.BuildDirectory, "build.log");
                string projectPath = Path.Combine(Application.dataPath, "..");
                string logDisplayName = Path.GetRelativePath(projectPath, logFilename);

                EditorUtility.DisplayProgressBar($"Building CesiumForUnityNative: {Path.GetFileName(library.BuildDirectory)}", $"See {logDisplayName}.", 0.0f);

                using (StreamWriter log = new StreamWriter(logFilename, false, Encoding.UTF8))
                {
                    ProcessStartInfo startInfo = new ProcessStartInfo();
                    startInfo.UseShellExecute = false;
                    if (library.Platform == BuildTarget.StandaloneOSX || library.Platform == BuildTarget.iOS || IsVisionOS(library.Platform))
                    {
                        startInfo.FileName = File.Exists("/Applications/CMake.app/Contents/bin/cmake") ? "/Applications/CMake.app/Contents/bin/cmake" : "cmake";
                    }
                    else if (library.Platform == BuildTarget.WebGL)
                    {
                        if (SystemInfo.operatingSystemFamily == OperatingSystemFamily.Windows)
                            startInfo.FileName = $"{emscriptenDir}/emscripten/emcmake.bat";
                        else
                            startInfo.FileName = $"{emscriptenDir}/emscripten/emcmake";
                    }
                    else
                    {
                        startInfo.FileName = "cmake";
                    }
                    startInfo.CreateNoWindow = true;
                    startInfo.WorkingDirectory = library.SourceDirectory;
                    startInfo.RedirectStandardError = true;
                    startInfo.RedirectStandardOutput = true;
                    ConfigureEnvironmentVariables(startInfo.Environment, library);

                    var EM_CONFIG = "";
                    if (library.Platform == BuildTarget.WebGL)
                    {
                        startInfo.EnvironmentVariables["EMSDK"] = emscriptenDir;
                        startInfo.EnvironmentVariables["EMCC_SKIP_SANITY_CHECK"] = "1";
                        startInfo.EnvironmentVariables["EM_FROZEN_CACHE"] = "1";
                        startInfo.EnvironmentVariables["EM_WORKAROUND_PYTHON_BUG_34780"] = "1";
                        startInfo.EnvironmentVariables["EM_WORKAROUND_WIN7_BAD_ERRORLEVEL_BUG"] = "1";
                        startInfo.EnvironmentVariables["PYTHONUTF8"] = "1";

                        EM_CONFIG = Path.Combine(emscriptenDir, ".emscripten");
                        startInfo.EnvironmentVariables["EM_CONFIG"] = EM_CONFIG;
                        startInfo.EnvironmentVariables["EM_PYTHON"] = Path.Combine(emscriptenDir, "python",
                            (SystemInfo.operatingSystemFamily == OperatingSystemFamily.Linux) ? "python3" :
                            (SystemInfo.operatingSystemFamily == OperatingSystemFamily.Windows) ? Path.Combine("python.exe") :
                            (SystemInfo.operatingSystemFamily == OperatingSystemFamily.MacOSX) ? Path.Combine("bin", "python3") :
                            "python");

                        var path = startInfo.EnvironmentVariables.ContainsKey("PATH") ? startInfo.EnvironmentVariables["PATH"] : "";
                        if (path == "")
                            path = Environment.GetEnvironmentVariable("Path");
                        startInfo.EnvironmentVariables["PATH"] = $"{emscriptenDir}/emscripten;{emscriptenDir}/node;{emscriptenDir}/python;{emscriptenDir}/python/bin;{path}";
                    }

                    List<string> args = new List<string>()
                    {
                        "-B",
                        $"\"{library.BuildDirectory}\"",
                        "-S",
                        $"\"{library.SourceDirectory}\"",
                        "-DEDITOR=false",
                        $"-DCMAKE_BUILD_TYPE={library.Configuration}",
                        $"-DCMAKE_INSTALL_PREFIX=\"{library.CacheDirectory}\"",
                        $"-DREINTEROP_GENERATED_DIRECTORY={library.GeneratedDirectoryName}",
                    };

                    if (library.Platform == BuildTarget.WebGL)
                    {
                        args.Insert(0, "cmake");
                        args.Add("-DBUILD_SHARED_LIB=OFF");
                        args.Add("-DCESIUM_ENABLE_CLANG_TIDY=OFF");
                        var generatedInclude = Path.Combine(library.SourceDirectory, library.GeneratedDirectoryName, "include");
                        args.Add($"-DCMAKE_CXX_STANDARD_INCLUDE_DIRECTORIES=\"{generatedInclude}\"");
                        args.Add("-G Ninja");
                    }

                    args.AddRange(library.ExtraConfigureArgs);

                    if (library.Toolchain != null)
                        args.Add($"-DCMAKE_TOOLCHAIN_FILE=\"{library.Toolchain}\"");

                    startInfo.Arguments = string.Join(' ', args);
                    string configureArgsStr = startInfo.Arguments;

                    string? containerImage = Environment.GetEnvironmentVariable("CESIUM_NATIVE_BUILD_CONTAINER");
                    bool useContainer = !string.IsNullOrEmpty(containerImage) &&
                        SystemInfo.operatingSystemFamily == OperatingSystemFamily.Linux &&
                        library.Platform == BuildTarget.StandaloneLinux64;

                    if (!useContainer)
                        RunAndLog(startInfo, log, logFilename);

                    if (library.Platform == BuildTarget.WebGL)
                        startInfo.FileName = "cmake";

                    args = new List<string>()
                    {
                        "--build",
                        $"\"{library.BuildDirectory}\"",
                        "--config",
                        library.Configuration,
                        "--parallel",
                        (Environment.ProcessorCount + 1).ToString(),
                        "--target",
                        "install"
                    };
                    args.AddRange(library.ExtraBuildArgs);
                    startInfo.Arguments = string.Join(' ', args);
                    string buildArgsStr = startInfo.Arguments;

                    if (useContainer)
                        RunCmakeInContainer(containerImage!, library, configureArgsStr, buildArgsStr, log, logFilename);
                    else
                        RunAndLog(startInfo, log, logFilename);

                    if (player && library.Platform != BuildTarget.StandaloneOSX)
                        StagePlayer(library);

                    // Refresh the asset database for platforms that use static linking so the Unity
                    // builder can find the libraries.
                    if (library.Platform == BuildTarget.iOS || library.Platform == BuildTarget.WebGL || IsVisionOS(library.Platform))
                    {
                        AssetDatabase.Refresh();
                        SetStaticLibrariesPlatform(library);
#if UNITY_6000_0_OR_NEWER
                        if (IsVisionOS(library.Platform))
                            CesiumVisionOSBuildProcessor.ConfigurePluginSelection();
#endif
                    }
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
                if (deleteTemporaryEmscriptenDir)
                {
                    try
                    {
                        var driveLetter = emscriptenDir[0];
                        UnityEngine.Debug.Log("Deleting temporary Emscripten drive mapping: " + driveLetter + ":");
                        Process.Start("subst", driveLetter + ": /D").WaitForExit();
                    }
                    catch (Exception)
                    {
                        // Ignore any errors here.
                        UnityEngine.Debug.LogWarning("Failed to delete temporary Emscripten drive mapping: " + emscriptenDir);
                    }
                }
            }
        }

        private static void RunCmakeInContainer(
            string containerImage,
            LibraryToBuild library,
            string configureArgs,
            string buildArgs,
            StreamWriter log,
            string logFilename)
        {
            string packageRoot = Path.GetDirectoryName(library.SourceDirectory)!;
            string ezvcpkgHostPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ezvcpkg");

            // Write cmake commands to a script file to avoid shell quoting complexity.
            string scriptPath = Path.Combine(Path.GetTempPath(), $"cesium-cmake-{Guid.NewGuid():N}.sh");
            File.WriteAllText(scriptPath,
                LinuxContainerBuild.CreateBuildScript(configureArgs, buildArgs),
                new UTF8Encoding(false));

            try
            {
                ProcessStartInfo dockerInfo = new ProcessStartInfo("docker");
                dockerInfo.UseShellExecute = false;
                dockerInfo.CreateNoWindow = true;
                dockerInfo.WorkingDirectory = library.SourceDirectory;
                dockerInfo.RedirectStandardError = true;
                dockerInfo.RedirectStandardOutput = true;
                dockerInfo.Arguments = LinuxContainerBuild.CreateDockerArguments(
                    library.SourceDirectory,
                    packageRoot,
                    ezvcpkgHostPath,
                    scriptPath,
                    containerImage);

                RunAndLog(dockerInfo, log, logFilename);
            }
            finally
            {
                try { File.Delete(scriptPath); } catch (Exception) { }
            }
        }

        private static void RunAndLog(ProcessStartInfo startInfo, StreamWriter log, string logFilename)
        {
            using (Process configure = new Process())
            {
                configure.OutputDataReceived += (sender, e) =>
                {
                    log.WriteLine(e.Data);
                    log.Flush();
                };
                configure.ErrorDataReceived += (sender, e) =>
                {
                    log.WriteLine(e.Data);
                    log.Flush();
                };
                configure.StartInfo = startInfo;
                configure.Start();
                configure.BeginOutputReadLine();
                configure.BeginErrorReadLine();
                configure.WaitForExit();

                if (configure.ExitCode != 0)
                {
                    UnityEngine.Debug.LogError($"An error occurred while building CesiumForUnityNative. See {logFilename} for details. The command-line was:{Environment.NewLine}{startInfo.FileName} {startInfo.Arguments}");
                    LastRunExitCode = configure.ExitCode;
                    throw new BuildFailedException($"Cesium native build failed. See {logFilename}");
                }
            }
        }

        private static void ConfigureEnvironmentVariables(IDictionary<string, string> environment, LibraryToBuild library)
        {
            // CMake can't deal with back slashes (Windows) in the ANDROID_NDK_ROOT environment variable.
            // So replace them with forward slashes.
            string ndkRoot = environment.ContainsKey("ANDROID_NDK_ROOT") ? environment["ANDROID_NDK_ROOT"] : null;
#if UNITY_ANDROID
            if (ndkRoot == null)
            {
                // We're building for Android but don't have a known NDK root. Try asking Unity for it.
                ndkRoot = AndroidExternalToolsSettings.ndkRootPath;
            }
#endif

            // On Windows, use the make program included in the NDK. Because Visual Studio (which is usually
            // the default) won't work to build for Android.
            if (library.Platform == BuildTarget.Android && Environment.OSVersion.Platform == PlatformID.Win32NT)
            {
                library.ExtraConfigureArgs.Add("-G Ninja");

                // If the NDK root has a space in it, this will confuse broken software like OpenSSL's build process.
                // So map a drive letter and rewrite the path.
                if (ndkRoot != null && ndkRoot.Contains(' '))
                {
                    if (!Directory.Exists("N:\\"))
                    {
                        Process.Start("subst", "N: \"" + ndkRoot + "\"").WaitForExit();
                    }

                    ndkRoot = "N:\\";
                }
            }

            if (!string.IsNullOrEmpty(ndkRoot))
                environment["ANDROID_NDK_ROOT"] = ndkRoot.Replace('\\', '/');
        }

        private static string GetSourceFilePathName([CallerFilePath] string callerFilePath = null)
        {
            return callerFilePath == null ? "" : callerFilePath;
        }
    }
}
#endif

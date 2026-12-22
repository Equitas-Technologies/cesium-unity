using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Collections.Generic;
using System.Linq;
using CesiumForUnity;

namespace Build
{
    public class Package
    {
        public class Options
        {
            public string? UnityVersion { get; set; }
            public FileInfo? UnityExecutablePath { get; set; }
            public DirectoryInfo? UnityBasePath { get; set; }
            public required List<string> Platforms { get; set; }
        }

        public static string[] SupportedPlatforms = new[]
        {
            "Editor",
            "Android",
            "iOS",
            "visionOS",
            "Linux",
            "macOS",
            "UWP",
            "Web",
            "Windows",
        };

        public void Run(Options options)
        {
            Unity? unity = Unity.FindUnity(options.UnityExecutablePath, options.UnityVersion, options.UnityBasePath);
            if (unity == null)
                throw new Exception("Could not find Unity!");
            Cmake cmake = new Cmake();

            Console.WriteLine("**** Using Unity at " + unity.ExecutablePath);

            string tempPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
            Environment.SetEnvironmentVariable("CESIUM_PACKAGE_TEMP_PATH", tempPath);

            Console.WriteLine("**** Output directory " + tempPath);

            string cscRspPath = Path.Combine(Utility.PackageRoot, "Source", "csc.rsp");
            string cscRsp = File.ReadAllText(cscRspPath, Encoding.UTF8);

            try
            {
                Directory.CreateDirectory(tempPath);

                string outputPackagePath = Path.Combine(tempPath, "package");
                Directory.CreateDirectory(outputPackagePath);

                string outputGeneratedPath = Path.Combine(outputPackagePath, "Source", "generated");
                Directory.CreateDirectory(outputGeneratedPath);

                Console.WriteLine("**** Modifying the csc.rsp file to write generated files to disk");
                string generatedBasePath = Path.Combine(tempPath, "generated~");
                Directory.CreateDirectory(generatedBasePath);

                File.AppendAllText(cscRspPath, "-generatedfilesout:\"" + generatedBasePath + "\"" + Environment.NewLine, Encoding.UTF8);

                string generatedPath = Path.Combine(generatedBasePath, "Reinterop");
                Environment.SetEnvironmentVariable("CESIUM_GENERATED_CODE_PATH_DELETE_BEFORE_BUILD", generatedPath);

                string sceneDirectory = Path.Combine(Utility.ProjectRoot, "Assets", "Scenes");
                Directory.CreateDirectory(sceneDirectory);
                string emptyScenePath = Path.Combine(sceneDirectory, "Empty.unity");
                if (!File.Exists(emptyScenePath))
                {
                    Console.WriteLine("**** Creating an empty scene");
                    using (StreamWriter emptyScene = new StreamWriter(emptyScenePath))
                    {
                        emptyScene.WriteLine("%YAML 1.1");
                        emptyScene.WriteLine("%TAG !u! tag:unity3d.com,2011:");
                    }
                }

                // Disable Unity audio, because we don't need it and because it seems to take 10-20 minutes
                // to time out on macOS on GitHub Actions every time we start up Unity.
                string projectSettingsDirectory = Path.Combine(Utility.ProjectRoot, "ProjectSettings");
                Directory.CreateDirectory(projectSettingsDirectory);
                string audioManagerPath = Path.Combine(projectSettingsDirectory, "AudioManager.asset");
                if (!File.Exists(audioManagerPath))
                {
                    Console.WriteLine("**** Creating AudioManager.asset to disable Unity audio");
                    using (StreamWriter audioManager = new StreamWriter(audioManagerPath))
                    {
                        audioManager.WriteLine("%YAML 1.1");
                        audioManager.WriteLine("%TAG !u! tag:unity3d.com,2011:");
                        audioManager.WriteLine("--- !u!11 &1");
                        audioManager.WriteLine("AudioManager:");
                        audioManager.WriteLine("  m_DisableAudio: 1");
                    }
                }

                if (options.Platforms.Contains("Editor"))
                {
                    Console.WriteLine("**** Compiling C# code for the Editor");
                    unity.Run(new[]
                    {
                        "-batchmode",
                        "-nographics",
                        "-projectPath",
                        Utility.ProjectRoot,
                        "-executeMethod",
                        "CesiumForUnity.BuildCesiumForUnity.CompileForEditorAndExit"
                    });

                    Console.WriteLine("**** Adding generated files (for the Editor) to the package");
                    // Bindings and the native library are for this machine's
                    // Editor only. Packages from other OSes are merged with
                    // `combine-packages` for a package that supports their Editors.
                    AddGeneratedFiles(PackageLayout.HostEditor().Condition, generatedPath, outputGeneratedPath);

                    // Clean the generated code directories.
                    Directory.Delete(generatedPath, true);
                    Directory.CreateDirectory(generatedPath);

                    Console.WriteLine("**** Compiling C++ code for the Editor");

                    List<string> configureArgs = new List<string>()
                    {
                        "-B",
                        "native~/build",
                        "-S",
                        "native~",
                        "-DCMAKE_BUILD_TYPE=RelWithDebInfo"
                    };

                    // Build with this Editor's plugin headers. They are copied into
                    // the package so that the Linux container build can see them.
                    string? pluginApi = unity.PluginApiPath;
                    if (pluginApi == null)
                        throw new Exception($"Unity's PluginAPI folder was not found next to {unity.ExecutablePath}.");
                    string pluginApiCopy = Path.Combine(Utility.PackageRoot, "native~", "build-plugin-api");
                    if (Directory.Exists(pluginApiCopy))
                        Directory.Delete(pluginApiCopy, true);
                    Directory.CreateDirectory(pluginApiCopy);
                    foreach (string header in Directory.GetFiles(pluginApi, "*.h"))
                        File.Copy(header, Path.Combine(pluginApiCopy, Path.GetFileName(header)));
                    configureArgs.Add("-DUNITY_PLUGIN_API_DIR=" + pluginApiCopy);

                    List<string> buildArgs = new List<string>()
                    {
                        "--build",
                        "native~/build",
                        "--target",
                        "install",
                        "-j" + (Environment.ProcessorCount + 1),
                        "--config",
                        "RelWithDebInfo"
                    };

                    if (OperatingSystem.IsMacOS())
                    {
                        string? target = Environment.GetEnvironmentVariable("CESIUM_MACOS_DEPLOYMENT_TARGET");
                        if (string.IsNullOrEmpty(target))
                            target = null;
                        else if (!Version.TryParse(target, out var version) || version.Major < 11)
                            throw new ArgumentException("CESIUM_MACOS_DEPLOYMENT_TARGET must be 11.0 or newer.");

                        // On macOS, we must build the native code twice, once for x86_64 and once for arm64.
                        // In theory we can build universal binaries, but some of our third party libraries don't
                        // handle this well.
                        configureArgs[1] = "native~/build-x64";
                        var x64ConfigureArgs = configureArgs.Concat(new[]
                        {
                            "-DCMAKE_OSX_ARCHITECTURES=x86_64",
                            "-DCMAKE_OSX_DEPLOYMENT_TARGET=" + (target ?? "11.0"),
                            "-DCMAKE_INSTALL_PREFIX=" + Path.Combine(Utility.PackageRoot, "Editor", "x86_64")
                        });
                        Utility.Run("cmake", x64ConfigureArgs);

                        buildArgs[1] = "native~/build-x64";
                        Utility.Run("cmake", buildArgs);

                        configureArgs[1] = "native~/build-arm64";
                        var armConfigureArgs = configureArgs.Concat(new[]
                        {
                            "-DCMAKE_OSX_ARCHITECTURES=arm64",
                            "-DCMAKE_OSX_DEPLOYMENT_TARGET=" + (target ?? "11.0"),
                            "-DCMAKE_INSTALL_PREFIX=" + Path.Combine(Utility.PackageRoot, "Editor", "arm64")
                        });
                        Utility.Run("cmake", armConfigureArgs);

                        buildArgs[1] = "native~/build-arm64";
                        Utility.Run("cmake", buildArgs);
                    }
                    else
                    {
                        // On other platforms, just build once.
                        string? containerImage = Environment.GetEnvironmentVariable("CESIUM_NATIVE_BUILD_CONTAINER");
                        if (OperatingSystem.IsLinux() && !string.IsNullOrEmpty(containerImage))
                            RunCmakeInContainer(containerImage, configureArgs, buildArgs);
                        else
                        {
                            Utility.Run("cmake", configureArgs);
                            Utility.Run("cmake", buildArgs);
                        }
                    }
                }

                if (options.Platforms.Contains("UWP"))
                {
                    Console.WriteLine("**** Compiling for Universal Windows Platform Player");
                    unity.Run(new[]
                    {
                        "-batchmode",
                        "-nographics",
                        "-projectPath",
                        Utility.ProjectRoot,
                        "-buildTarget",
                        "WindowsStoreApps",
                        "-executeMethod",
                        "CesiumForUnity.BuildCesiumForUnity.CompileForUWPAndExit"
                    });

                    Console.WriteLine("**** Adding generated files (for the UWP Player) to the package");
                    AddGeneratedFiles(PackageLayout.GetPlayer("UWP").Condition, generatedPath, outputGeneratedPath);

                    // Clean the generated code directory.
                    Directory.Delete(generatedPath, true);
                    Directory.CreateDirectory(generatedPath);
                }

                if (options.Platforms.Contains("Windows"))
                {
                    Console.WriteLine("**** Compiling for Windows Player");
                    unity.Run(new[]
                    {
                        "-batchmode",
                        "-nographics",
                        "-projectPath",
                        Utility.ProjectRoot,
                        "-buildTarget",
                        "Win64",
                        "-executeMethod",
                        "CesiumForUnity.BuildCesiumForUnity.CompileForWindowsAndExit"
                    });

                    Console.WriteLine("**** Adding generated files (for the Windows Player) to the package");
                    AddGeneratedFiles(PackageLayout.GetPlayer("Windows").Condition, generatedPath, outputGeneratedPath);

                    // Clean the generated code directory.
                    Directory.Delete(generatedPath, true);
                    Directory.CreateDirectory(generatedPath);
                }

                if (options.Platforms.Contains("Android"))
                {
                    Console.WriteLine("**** Compiling for Android Player");
                    unity.Run(new[]
                    {
                        "-batchmode",
                        "-nographics",
                        "-projectPath",
                        Utility.ProjectRoot,
                        "-buildTarget",
                        "Android",
                        "-executeMethod",
                        "CesiumForUnity.BuildCesiumForUnity.CompileForAndroidAndExit"
                    });

                    Console.WriteLine("**** Adding generated files (for the Android Player) to the package");
                    AddGeneratedFiles(PackageLayout.GetPlayer("Android").Condition, generatedPath, outputGeneratedPath);

                    // Clean the generated code directory.
                    Directory.Delete(generatedPath, true);
                    Directory.CreateDirectory(generatedPath);
                }


                if (options.Platforms.Contains("Web"))
                {
                    Console.WriteLine("**** Compiling for Web Player");
                    unity.Run(new[]
                    {
                        "-batchmode",
                        "-nographics",
                        "-projectPath",
                        Utility.ProjectRoot,
                        "-buildTarget",
                        "WebGL",
                        "-executeMethod",
                        "CesiumForUnity.BuildCesiumForUnity.CompileForWebAndExit"
                    });

                    Console.WriteLine("**** Adding generated files (for the Web Player) to the package");
                    AddGeneratedFiles(PackageLayout.GetPlayer("Web").Condition, generatedPath, outputGeneratedPath);

                    // Clean the generated code directory.
                    Directory.Delete(generatedPath, true);
                    Directory.CreateDirectory(generatedPath);
                }

                if (options.Platforms.Contains("Linux"))
                {
                    Console.WriteLine("**** Compiling for Linux Player");
                    unity.Run(new[]
                    {
                        "-batchmode",
                        "-nographics",
                        "-projectPath",
                        Utility.ProjectRoot,
                        "-buildTarget",
                        "Linux64",
                        "-executeMethod",
                        "CesiumForUnity.BuildCesiumForUnity.CompileForLinuxAndExit"
                    });

                    Console.WriteLine("**** Adding generated files (for the Linux Player) to the package");
                    AddGeneratedFiles(PackageLayout.GetPlayer("Linux").Condition, generatedPath, outputGeneratedPath);

                    // Clean the generated code directory.
                    Directory.Delete(generatedPath, true);
                    Directory.CreateDirectory(generatedPath);
                }

                if (options.Platforms.Contains("macOS"))
                {
                    Console.WriteLine("**** Compiling for macOS Player");
                    unity.Run(new[]
                    {
                        "-batchmode",
                        "-nographics",
                        "-projectPath",
                        Utility.ProjectRoot,
                        "-buildTarget",
                        "OSXUniversal",
                        "-executeMethod",
                        "CesiumForUnity.BuildCesiumForUnity.CompileForMacAndExit"
                    });

                    Console.WriteLine("**** Adding generated files (for the macOS Player) to the package");
                    AddGeneratedFiles(PackageLayout.GetPlayer("macOS").Condition, generatedPath, outputGeneratedPath);

                    // Clean the generated code directory.
                    Directory.Delete(generatedPath, true);
                    Directory.CreateDirectory(generatedPath);
                }

                if (options.Platforms.Contains("iOS"))
                {
                    Console.WriteLine("**** Compiling for iOS Player");
                    unity.Run(new[]
                    {
                        "-batchmode",
                        "-nographics",
                        "-projectPath",
                        Utility.ProjectRoot,
                        "-buildTarget",
                        "iOS",
                        "-executeMethod",
                        "CesiumForUnity.BuildCesiumForUnity.CompileForIOSAndExit"
                    });

                    Console.WriteLine("**** Adding generated files (for the iOS Player) to the package");
                    AddGeneratedFiles(PackageLayout.GetPlayer("iOS").Condition, generatedPath, outputGeneratedPath);

                    // Clean the generated code directory.
                    Directory.Delete(generatedPath, true);
                    Directory.CreateDirectory(generatedPath);
                }

                if (options.Platforms.Contains("visionOS"))
                {
                    foreach (string sdk in new[] { "Device", "Simulator" })
                    {
                        Console.WriteLine($"**** Compiling for visionOS {sdk} Player");
                        unity.Run(new[]
                        {
                            "-batchmode",
                            "-nographics",
                            "-projectPath",
                            Utility.ProjectRoot,
                            "-buildTarget",
                            "VisionOS",
                            "-executeMethod",
                            $"CesiumForUnity.BuildCesiumForUnity.CompileForVisionOS{sdk}AndExit"
                        });

                        // Reinterop emits the same managed ABI for both visionOS SDK variants.
                        if (sdk == "Device")
                        {
                            if (!Directory.Exists(generatedPath) ||
                                !Directory.EnumerateFiles(generatedPath, "*.cs", SearchOption.AllDirectories).Any())
                                throw new InvalidOperationException("The visionOS device build did not generate Reinterop bindings.");

                            AddGeneratedFiles(PackageLayout.GetPlayer("visionOS").Condition, generatedPath, outputGeneratedPath);
                        }

                        // Unity can reuse the device's managed build for the simulator.
                        if (Directory.Exists(generatedPath))
                            Directory.Delete(generatedPath, true);
                        Directory.CreateDirectory(generatedPath);
                    }
                }

                Console.WriteLine("**** Copying the rest of the package");
                CopyPackageContents(Utility.PackageRoot, outputPackagePath);
                Console.WriteLine("**** Writing the native libraries' importer settings");
                List<string> unplaced = PackageLayout.WriteNativeLibraryMetas(outputPackagePath, Console.Out);
                if (unplaced.Count > 0)
                    throw new InvalidOperationException(string.Join(Environment.NewLine, unplaced));

                Console.WriteLine("**** Verifying the package's generated bindings and native libraries");
                List<PackageLayout.Slice> built = options.Platforms
                    .Where(p => p != "Editor")
                    .Select(PackageLayout.GetPlayer)
                    .ToList();
                if (options.Platforms.Contains("Editor"))
                    built.Add(PackageLayout.HostEditor());
                List<string> problems = VerifyPackage.Run(outputPackagePath, built, Console.Out);
                if (problems.Count > 0)
                    throw new InvalidOperationException("The package is incomplete:" + Environment.NewLine + string.Join(Environment.NewLine, problems));

                Console.WriteLine("**** Building the package");
                unity.Run(new[]
                {
                    "-batchmode",
                    "-nographics",
                    "-projectPath",
                    Utility.ProjectRoot,
                    "-executeMethod",
                    "CesiumForUnity.BuildCesiumForUnity.PackAndExit"
                });
            }
            finally
            {
                // Restore the original contents of the rsp files.
                File.WriteAllText(cscRspPath, cscRsp, Encoding.UTF8);

                // Delete the temp directory.
                Directory.Delete(tempPath, true);
            }
        }

        private static void TraverseDirectoryRecursively(string directory, string builtPath, Action<FileInfo, string> fileCallback, Action<DirectoryInfo, string> directoryCallback)
        {
            DirectoryInfo sourceDir = new DirectoryInfo(directory);
            directoryCallback(sourceDir, builtPath);

            DirectoryInfo[] directories = sourceDir.GetDirectories();
            FileInfo[] files = sourceDir.GetFiles();

            foreach (FileInfo file in files)
            {
                fileCallback(file, builtPath);
            }

            foreach (DirectoryInfo dir in directories)
            {
                TraverseDirectoryRecursively(dir.FullName, Path.Combine(builtPath, dir.Name), fileCallback, directoryCallback);
            }
        }

        private static void RunCmakeInContainer(
            string containerImage,
            IEnumerable<string> configureArgs,
            IEnumerable<string> buildArgs)
        {
            string packageRoot = Utility.PackageRoot;
            string ezvcpkgHostPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ezvcpkg");

            // Write cmake commands to a script file to avoid shell quoting complexity.
            string scriptPath = Path.Combine(Path.GetTempPath(), $"cesium-cmake-{Guid.NewGuid():N}.sh");
            File.WriteAllText(scriptPath,
                LinuxContainerBuild.CreateBuildScript(
                    string.Join(' ', configureArgs), string.Join(' ', buildArgs)),
                new UTF8Encoding(false));

            try
            {
                ProcessStartInfo dockerInfo = new ProcessStartInfo("docker");
                dockerInfo.WorkingDirectory = packageRoot;
                dockerInfo.Arguments = LinuxContainerBuild.CreateDockerArguments(
                    packageRoot,
                    packageRoot,
                    ezvcpkgHostPath,
                    scriptPath,
                    containerImage);

                Utility.RunAndLog(dockerInfo);
            }
            finally
            {
                try { File.Delete(scriptPath); } catch (Exception) { }
            }
        }

        private static void AddGeneratedFiles(string condition, string source, string target)
        {
            TraverseDirectoryRecursively(
                source,
                target,
                (file, destination) =>
                {
                    // Native generation runs in the source checkout. Published
                    // packages ship the resulting plug-ins and managed wrappers.
                    if (file.Name == "ReinteropNativePlan.cs")
                        return;
                    string content = File.ReadAllText(file.FullName, Encoding.UTF8);
                    Directory.CreateDirectory(destination);
                    string destFile = Path.Combine(destination, file.Name);
                    using (StreamWriter writer = File.AppendText(destFile))
                    {
                        writer.WriteLine("#if " + condition);
                        writer.WriteLine(content);
                        writer.WriteLine("#endif");
                    }

                    // Create a .meta file if one doesn't already exist
                    string metaFile = destFile + ".meta";
                    if (!File.Exists(metaFile))
                    {
                        using (StreamWriter metaWriter = new StreamWriter(metaFile))
                        {
                            metaWriter.WriteLine("fileFormatVersion: 2");
                            metaWriter.WriteLine("guid: " + Guid.NewGuid().ToString("N"));
                            metaWriter.WriteLine("MonoImporter:");
                            metaWriter.WriteLine("  externalObjects: {}");
                            metaWriter.WriteLine("  serializedVersion: 2");
                            metaWriter.WriteLine("  defaultReferences: []");
                            metaWriter.WriteLine("  executionOrder: 0");
                            metaWriter.WriteLine("  icon: {instanceID: 0}");
                            metaWriter.WriteLine("  userData: ");
                            metaWriter.WriteLine("  assetBundleName: ");
                            metaWriter.WriteLine("  assetBundleVariant: ");
                        }
                    }
                },
                (directory, destination) =>
                {
                    Directory.CreateDirectory(destination);

                    // Create a .meta file for the directory if one doesn't already exist
                    string dirMetaFile = destination + ".meta";
                    if (!File.Exists(dirMetaFile))
                    {
                        using (StreamWriter metaWriter = new StreamWriter(dirMetaFile))
                        {
                            metaWriter.WriteLine("fileFormatVersion: 2");
                            metaWriter.WriteLine("guid: " + Guid.NewGuid().ToString("N"));
                            metaWriter.WriteLine("folderAsset: yes");
                            metaWriter.WriteLine("DefaultImporter:");
                            metaWriter.WriteLine("  externalObjects: {}");
                            metaWriter.WriteLine("  userData: ");
                            metaWriter.WriteLine("  assetBundleName: ");
                            metaWriter.WriteLine("  assetBundleVariant: ");
                        }
                    }
                });
        }

        private static void CopyPackageContents(string sourcePath, string targetPath)
        {
            string[] filesToCopy = new[]
            {
                "LICENSE",
                "LICENSE.meta",
                "package.json",
                "package.json.meta",
                "Editor.meta",
                "Plugins.meta",
                "README.md",
                "README.md.meta",
                "CHANGES.md",
                "CHANGES.md.meta",
                "Source.meta",
                "Tests.meta",
                "EditorTests.meta",
                "ThirdParty.json",
                "ThirdParty.json.meta",
                ".npmrc"
            };

            foreach (string file in filesToCopy)
            {
                string completeSource = Path.Combine(sourcePath, file);
                if (File.Exists(completeSource))
                {
                    File.Copy(completeSource, Path.Combine(targetPath, file));
                }
            }

            string[] pathsToCopy = new[]
            {
                "Source",
                "Tests",
                "EditorTests",
                "Documentation~",
                "Plugins",
                "Editor"
            };

            foreach (string pathToCopy in pathsToCopy)
            {
                string completeSource = Path.Combine(sourcePath, pathToCopy);
                if (Directory.Exists(completeSource))
                {
                    CopyDirectory(completeSource, Path.Combine(targetPath, pathToCopy));
                }
            }

            // Remove build-related sources files that don't make sense in the published package
            string[] filesToDelete = new[]
            {
                "EditorTests/TestNativeProfiles.cs",
                "EditorTests/TestNativeProfiles.cs.meta",
                "Source/Editor/NativePlayerSettings.cs",
                "Source/Editor/NativePlayerSettings.cs.meta",
                "Source/Editor/CompileCesiumForUnityNative.cs",
                "Source/Editor/CompileCesiumForUnityNative.cs.meta",
                "Source/Editor/BuildCesiumForUnity.cs",
                "Source/Editor/BuildCesiumForUnity.cs.meta",
                "Source/Editor/ConfigureReinteropEditor.cs",
                "Source/Editor/ConfigureReinteropEditor.cs.meta",
                "Source/Runtime/ConfigureReinterop.cs",
                "Source/Runtime/ConfigureReinterop.cs.meta",
                "Source/csc.rsp",
                "Source/csc.rsp.meta",
                // Released packages carry the generated wrappers instead of the analyzer.
                "Source/Reinterop.dll",
                "Source/Reinterop.dll.meta",
                "Source/Reinterop.pdb",
                "Source/Reinterop.pdb.meta",
                "Source/Reinterop.deps.json",
                "Source/Reinterop.deps.json.meta",
                "Source/gsplat-unity/.git",
                "Source/gsplat-unity/.gitignore"
            };

            foreach (string fileToDelete in filesToDelete)
            {
                string path = Path.Combine(targetPath, fileToDelete);
                if (File.Exists(path))
                    File.Delete(path);
            }
        }

        private static void CopyDirectory(string source, string destination)
        {
            TraverseDirectoryRecursively(
                source,
                destination,
                (file, destination) =>
                {
                    file.CopyTo(Path.Combine(destination, file.Name));
                },
                (directory, destination) =>
                {
                    Directory.CreateDirectory(destination);
                });
        }
    }
}
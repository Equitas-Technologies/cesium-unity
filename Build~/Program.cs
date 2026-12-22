using System;
using System.Collections.Generic;
using System.CommandLine;
using System.CommandLine.Parsing;
using System.ComponentModel;
using System.IO;
using System.Linq;

namespace Build
{
    public class Program
    {
        public static int Main(string[] args)
        {
            Command listPlatformsCommand = new("list-platforms")
            {
                Description = "Lists the supported package platforms and exits."
            };

            Command packageCommand = new("package")
            {
                Description = "Packages the plugin",
            };

            Option<string> unityVersionOption = new("--unity-version")
            {
                Description = "The version of Unity to use for the build."
            };

            Option<DirectoryInfo> unityBasePathOption = new("--unity-base-path")
            {
                Description = "The base path to the Unity installation. A subdirectory matching the specified Unity version should be found in this directory."
            };

            Option<FileInfo> unityExecutableOption = new("--unity-executable")
            {
                Description = "The path to the Unity executable to use."
            };

            Option<List<string>> platformsOption = new("--platform")
            {
                Description = "Specifies a platform for which to package. Can be specified multiple times to include multiple platforms.",
                Arity = ArgumentArity.OneOrMore,
                Required = true,
            };

            packageCommand.Add(unityVersionOption);
            packageCommand.Add(unityExecutableOption);
            packageCommand.Add(unityBasePathOption);
            packageCommand.Add(platformsOption);

            Option<List<string>> editorsOption = new("--editor")
            {
                Description = "An Editor the package must support: Windows, macOS or Linux. Can be specified multiple times.",
                Arity = ArgumentArity.OneOrMore,
            };

            Option<List<string>> playersOption = new("--player")
            {
                Description = "A player platform the package must support, as for package --platform. Can be specified multiple times.",
                Arity = ArgumentArity.OneOrMore,
            };

            Argument<string> verifyPathArgument = new("package")
            {
                Description = "The package: a .tgz, or a directory holding package.json or package/package.json."
            };

            Command verifyCommand = new("verify-package")
            {
                Description = "Checks that a built package has generated bindings and a native library for every given Editor and player.",
            };
            verifyCommand.Add(verifyPathArgument);
            verifyCommand.Add(editorsOption);
            verifyCommand.Add(playersOption);

            Argument<List<string>> combinePathsArgument = new("packages")
            {
                Description = "The packages to merge, each a .tgz or a directory. The first one's files win, except generated bindings, which are concatenated.",
                Arity = ArgumentArity.OneOrMore,
            };

            Option<string> outputOption = new("--output")
            {
                Description = "Where to write the merged package: a path ending in .tgz, or a directory that doesn't exist yet.",
                Required = true,
            };

            Command combineCommand = new("combine-packages")
            {
                Description = "Merges packages built on different machines into one, then checks it for the given Editors and players.",
            };
            combineCommand.Add(combinePathsArgument);
            combineCommand.Add(outputOption);
            combineCommand.Add(editorsOption);
            combineCommand.Add(playersOption);

            RootCommand rootCommand = new("Cesium for Unity Build Tool")
            {
                listPlatformsCommand,
                packageCommand,
                verifyCommand,
                combineCommand
            };

            List<PackageLayout.Slice> RequiredSlices(ParseResult parseResult)
            {
                List<PackageLayout.Slice> slices = new List<PackageLayout.Slice>();
                foreach (string editor in parseResult.GetValue(editorsOption) ?? new List<string>())
                    slices.Add(PackageLayout.GetEditor(editor));
                foreach (string player in parseResult.GetValue(playersOption) ?? new List<string>())
                    slices.Add(PackageLayout.GetPlayer(player));
                return slices;
            }

            int Report(List<string> problems)
            {
                Console.WriteLine();
                if (problems.Count == 0)
                {
                    Console.WriteLine("The package has every requested Editor and player.");
                    return 0;
                }
                foreach (string problem in problems)
                    Console.Error.WriteLine("error: " + problem);
                return 1;
            }

            verifyCommand.SetAction(parseResult =>
            {
                List<PackageLayout.Slice> required = RequiredSlices(parseResult);
                string scratch = Path.Combine(Path.GetTempPath(), "cesium-verify-" + Guid.NewGuid().ToString("N"));
                try
                {
                    string root = VerifyPackage.OpenPackage(parseResult.GetRequiredValue(verifyPathArgument), scratch);
                    Console.WriteLine($"Verifying {root}");
                    return Report(VerifyPackage.Run(root, required, Console.Out));
                }
                finally
                {
                    if (Directory.Exists(scratch))
                        Directory.Delete(scratch, true);
                }
            });

            combineCommand.SetAction(parseResult =>
            {
                List<PackageLayout.Slice> required = RequiredSlices(parseResult);
                string output = Path.GetFullPath(parseResult.GetRequiredValue(outputOption));
                bool tarball = output.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase);
                if (File.Exists(output) || Directory.Exists(output))
                {
                    Console.Error.WriteLine($"error: {output} already exists.");
                    return 1;
                }

                string scratch = Path.Combine(Path.GetTempPath(), "cesium-combine-" + Guid.NewGuid().ToString("N"));
                try
                {
                    List<string> roots = parseResult.GetRequiredValue(combinePathsArgument)
                        .Select((path, i) => VerifyPackage.OpenPackage(path, Path.Combine(scratch, "input" + i)))
                        .ToList();
                    string merged = tarball ? Path.Combine(scratch, "merged") : output;
                    List<string> problems = CombinePackages.Run(roots, merged, Console.Out);
                    if (problems.Count == 0)
                    {
                        // The packages may have been built before their
                        // libraries' settings were written from their folders.
                        problems = PackageLayout.WriteNativeLibraryMetas(merged, Console.Out);
                        Console.WriteLine();
                        if (problems.Count == 0)
                            problems = VerifyPackage.Run(merged, required, Console.Out);
                    }
                    if (problems.Count == 0 && tarball)
                        CombinePackages.WriteTarball(merged, output);
                    int result = Report(problems);
                    if (result == 0)
                        Console.WriteLine($"Wrote {output}");
                    else if (!tarball && Directory.Exists(output))
                        Directory.Delete(output, true);
                    return result;
                }
                finally
                {
                    if (Directory.Exists(scratch))
                        Directory.Delete(scratch, true);
                }
            });

            listPlatformsCommand.SetAction(parseResult =>
            {
                foreach (string platform in Package.SupportedPlatforms)
                {
                    Console.WriteLine(platform);
                }
                return 0;
            });

            packageCommand.SetAction(parseResult =>
            {
                List<string> platforms =parseResult.GetRequiredValue(platformsOption);
                foreach (string platform in platforms)
                {
                    if (!Package.SupportedPlatforms.Contains(platform))
                    {
                        Console.Error.WriteLine($"Error: Unsupported platform '{platform}'.");
                        return 1;
                    }
                    Console.WriteLine($"Including platform: {platform}");
                }

                new Package().Run(new Package.Options()
                {
                    UnityVersion = parseResult.GetValue(unityVersionOption),
                    UnityExecutablePath = parseResult.GetValue(unityExecutableOption),
                    UnityBasePath = parseResult.GetValue(unityBasePathOption),
                    Platforms = platforms
                });

                return 0;
            });

            ParseResult parseResult = rootCommand.Parse(args);
            return parseResult.Invoke();
        }
    }
}

using System;
using System.Collections.Generic;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace Build
{
    /// <summary>
    /// Merges packages built on different machines, such as a macOS Editor
    /// and visionOS package and a Windows Editor package, into one. Each
    /// package's generated bindings are already wrapped in its own platform
    /// guards, so they are concatenated. Every other file comes from the
    /// first package that has it.
    /// </summary>
    public static class CombinePackages
    {
        public static List<string> Run(IReadOnlyList<string> packageRoots, string outputRoot, TextWriter log)
        {
            List<string> errors = new List<string>();
            if (packageRoots.Count < 2)
            {
                errors.Add("Give at least two packages to combine.");
                return errors;
            }

            string baseRoot = packageRoots[0];
            CopyDirectory(baseRoot, outputRoot);
            log.WriteLine($"Base: {baseRoot}");

            foreach (string overlayRoot in packageRoots.Skip(1))
            {
                int added = 0, appended = 0, kept = 0;
                foreach (string file in Directory.EnumerateFiles(overlayRoot, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
                {
                    string relative = Path.GetRelativePath(overlayRoot, file).Replace('\\', '/');
                    string target = Path.Combine(outputRoot, relative);

                    if (!File.Exists(target))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        File.Copy(file, target);
                        ++added;
                        continue;
                    }

                    if (IsGeneratedBinding(relative))
                    {
                        string? error = AppendBindings(file, target, relative);
                        if (error != null)
                            errors.Add(error);
                        else
                            ++appended;
                        continue;
                    }

                    if (FilesEqual(file, target))
                        continue;

                    // Unity gives the same asset a new .meta GUID in each
                    // build, and an embedded package may carry local edits to
                    // its sources. Keep the base's copy of those. Differing
                    // native libraries mean the packages came from different
                    // revisions, which would fail the ABI check at startup.
                    if (IsNativeBinary(relative))
                        errors.Add($"{relative} differs between {baseRoot} and {overlayRoot}. Build every package from the same revision.");
                    else
                        ++kept;
                }

                log.WriteLine($"Merged {overlayRoot}: {added} files added, {appended} generated files appended, {kept} differing files kept from the base.");
            }

            return errors;
        }

        private static bool IsGeneratedBinding(string relative) =>
            relative.StartsWith(VerifyPackage.GeneratedDirectory + "/", StringComparison.Ordinal) &&
            relative.EndsWith(".cs", StringComparison.Ordinal);

        private static bool IsNativeBinary(string relative)
        {
            string extension = Path.GetExtension(relative);
            return (relative.StartsWith("Editor/", StringComparison.Ordinal) || relative.StartsWith("Plugins/", StringComparison.Ordinal)) &&
                (extension == ".dll" || extension == ".dylib" || extension == ".so" || extension == ".a" || extension == ".bundle");
        }

        private static string? AppendBindings(string source, string target, string relative)
        {
            string[] sourceLines = File.ReadAllLines(source, Encoding.UTF8);
            string[] targetLines = File.ReadAllLines(target, Encoding.UTF8);
            List<string> sourceGuards, targetGuards;
            try
            {
                sourceGuards = VerifyPackage.ReadTopLevelGuards(sourceLines);
                targetGuards = VerifyPackage.ReadTopLevelGuards(targetLines);
            }
            catch (FormatException e)
            {
                return $"{relative}: {e.Message}";
            }

            List<string> both = sourceGuards.Intersect(targetGuards).ToList();
            if (both.Count > 0)
                return $"{relative}: both packages have '#if {string.Join("', '#if ", both)}'. Each slice must come from only one package.";

            string text = File.ReadAllText(target, Encoding.UTF8);
            using (StreamWriter writer = new StreamWriter(target, append: true, new UTF8Encoding(false)))
            {
                if (text.Length > 0 && !text.EndsWith('\n'))
                    writer.WriteLine();
                writer.Write(File.ReadAllText(source, Encoding.UTF8));
            }
            return null;
        }

        private static bool FilesEqual(string a, string b)
        {
            FileInfo fa = new FileInfo(a), fb = new FileInfo(b);
            if (fa.Length != fb.Length)
                return false;
            return File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b));
        }

        private static void CopyDirectory(string source, string destination)
        {
            foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                string target = Path.Combine(destination, Path.GetRelativePath(source, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target);
            }
        }

        /// <summary>
        /// Writes <paramref name="packageRoot"/> as a .tgz whose entries
        /// start with package/, as Unity's Package Manager expects.
        /// </summary>
        public static void WriteTarball(string packageRoot, string tgzPath)
        {
            string staging = Path.Combine(Path.GetTempPath(), "cesium-combine-" + Guid.NewGuid().ToString("N"));
            try
            {
                CopyDirectory(packageRoot, Path.Combine(staging, "package"));
                using FileStream file = File.Create(tgzPath);
                using GZipStream gzip = new GZipStream(file, CompressionLevel.Optimal);
                TarFile.CreateFromDirectory(Path.Combine(staging, "package"), gzip, includeBaseDirectory: true);
            }
            finally
            {
                Directory.Delete(staging, true);
            }
        }
    }
}

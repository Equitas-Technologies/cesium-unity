using System;
using System.Collections.Generic;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Build
{
    /// <summary>
    /// Checks that a built package can compile and load in each Editor and
    /// player it claims to support. A released package carries generated
    /// Reinterop bindings instead of the generator, so a slice whose guard is
    /// missing from them fails to compile, and a slice without its native
    /// library fails to load. Neither shows up when testing the source
    /// checkout, where the generator runs.
    /// </summary>
    public static class VerifyPackage
    {
        public const string GeneratedDirectory = "Source/generated";

        /// <summary>
        /// Returns the problems found, or an empty list if the package has
        /// every requested slice.
        /// </summary>
        public static List<string> Run(
            string packageRoot,
            IReadOnlyCollection<PackageLayout.Slice> required,
            TextWriter log)
        {
            List<string> errors = new List<string>();

            string generatedRoot = Path.Combine(packageRoot, GeneratedDirectory);
            if (!Directory.Exists(generatedRoot))
            {
                errors.Add($"{GeneratedDirectory} is missing, so no Editor or player can compile the package.");
                return errors;
            }

            // file -> guards of its top-level blocks, in order.
            Dictionary<string, List<string>> guards = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (string file in Directory.EnumerateFiles(generatedRoot, "*.cs", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                string relative = Path.GetRelativePath(packageRoot, file).Replace('\\', '/');
                try
                {
                    guards[relative] = ReadTopLevelGuards(File.ReadAllLines(file, Encoding.UTF8));
                }
                catch (FormatException e)
                {
                    errors.Add($"{relative}: {e.Message}");
                }
            }

            HashSet<string> known = PackageLayout.All.Select(s => s.Condition).ToHashSet(StringComparer.Ordinal);
            foreach (var (file, conditions) in guards)
            {
                foreach (var group in conditions.GroupBy(c => c).Where(g => g.Count() > 1))
                    errors.Add($"{file}: '#if {group.Key}' appears {group.Count()} times, so that slice defines its types more than once.");
                foreach (string condition in conditions.Where(c => !known.Contains(c)).Distinct())
                    errors.Add($"{file}: unknown guard '#if {condition}'. It may overlap another slice's guard.");
            }

            log.WriteLine($"{guards.Count} generated files in {GeneratedDirectory}.");
            log.WriteLine();
            log.WriteLine($"{"Slice",-18} {"Guarded files",13}  Native library");

            foreach (PackageLayout.Slice slice in PackageLayout.All)
            {
                bool isEditor = PackageLayout.Editors.Contains(slice);
                string label = (isEditor ? "Editor " : "Player ") + slice.Name;
                int count = guards.Count(g => g.Value.Contains(slice.Condition));
                List<string> missingLibraries = slice.NativeLibraries
                    .Where(library => PackageLayout.FindNativeLibrary(packageRoot, library).Count == 0)
                    .Select(library => library.ToString())
                    .ToList();
                List<string> missingMetas = slice.NativeLibraries
                    .SelectMany(library => PackageLayout.FindNativeLibrary(packageRoot, library))
                    .Where(file => !File.Exists(file + ".meta"))
                    .Select(file => Path.GetRelativePath(packageRoot, file).Replace('\\', '/'))
                    .ToList();
                bool isRequired = required.Contains(slice);

                if (count == 0 && missingLibraries.Count == slice.NativeLibraries.Length && !isRequired)
                    continue;

                string native = missingLibraries.Count == 0 ? "present" : "missing " + string.Join(", ", missingLibraries);
                log.WriteLine($"{label,-18} {count,13}  {native}{(isRequired ? "" : "  (not required)")}");

                if (!isRequired)
                    continue;
                if (count == 0)
                    errors.Add($"{label}: no generated file has an '#if {slice.Condition}' block, so the package doesn't compile there.");
                foreach (string library in missingLibraries)
                    errors.Add($"{label}: {library} is missing, so the native library can't load there.");
                foreach (string file in missingMetas)
                    errors.Add($"{label}: {file} has no .meta file, so Unity ignores it in an installed package.");
            }

            // Every Editor compiles the same bindings, because nothing that
            // feeds the generator depends on the Editor's OS. A file that one
            // Editor slice has and another lacks, or whose bindings differ
            // other than in whitespace, means the slices came from different
            // revisions, which the native library's ABI check rejects at
            // startup, or one of them is incomplete.
            // An Editor with no bindings at all is already reported above.
            List<PackageLayout.Slice> editors = PackageLayout.Editors
                .Where(e => required.Contains(e) && guards.Values.Any(g => g.Contains(e.Condition)))
                .ToList();
            if (editors.Count > 1)
            {
                foreach (var (file, conditions) in guards)
                {
                    List<string> present = editors.Where(e => conditions.Contains(e.Condition)).Select(e => e.Name).ToList();
                    if (present.Count > 0 && present.Count < editors.Count)
                    {
                        IEnumerable<string> absent = editors.Select(e => e.Name).Except(present);
                        errors.Add($"{file}: has bindings for the {string.Join(", ", present)} Editor but not the {string.Join(", ", absent)} Editor.");
                    }
                    else if (present.Count > 1)
                    {
                        string text = File.ReadAllText(Path.Combine(packageRoot, file), Encoding.UTF8);
                        List<string> differing = editors.Skip(1)
                            .Where(e => Normalized(ReadBlock(text, e.Condition)) != Normalized(ReadBlock(text, editors[0].Condition)))
                            .Select(e => e.Name)
                            .ToList();
                        if (differing.Count > 0)
                            errors.Add($"{file}: the {string.Join(", ", differing)} Editor bindings differ from the {editors[0].Name} Editor's. Build every package from the same revision.");
                    }
                }
            }

            return errors;
        }

        // Drops whitespace, and the hash that each Editor's bindings pass to
        // its own native library at startup: generators that hash the
        // generated text give each OS a different one.
        private static string Normalized(string text) =>
            Regex.Replace(
                new string(text.Where(c => !char.IsWhiteSpace(c)).ToArray()),
                @"initializeReinterop\(\d+UL,",
                "initializeReinterop(HASH,");

        /// <summary>
        /// Returns the text of the top-level block guarded by
        /// <paramref name="condition"/>.
        /// </summary>
        private static string ReadBlock(string text, string condition)
        {
            StringBuilder block = new StringBuilder();
            int depth = 0;
            bool inside = false;
            foreach (string rawLine in text.Split('\n'))
            {
                string line = rawLine.Trim();
                bool opens = line.StartsWith("#if ", StringComparison.Ordinal) || line.StartsWith("#if\t", StringComparison.Ordinal);
                if (opens && depth == 0)
                    inside = line.Substring(4).Trim() == condition;
                else if (line.StartsWith("#endif", StringComparison.Ordinal) && depth == 1)
                    inside = false;
                else if (inside)
                    block.AppendLine(rawLine);

                if (opens)
                    ++depth;
                else if (line.StartsWith("#endif", StringComparison.Ordinal))
                    --depth;
            }
            return block.ToString();
        }

        /// <summary>
        /// Returns the condition of each top-level <c>#if</c> block. Every
        /// line outside one must be blank, because unguarded code would compile
        /// in every Editor and player alongside their own bindings.
        /// </summary>
        public static List<string> ReadTopLevelGuards(IEnumerable<string> lines)
        {
            List<string> conditions = new List<string>();
            int depth = 0;
            int lineNumber = 0;
            foreach (string rawLine in lines)
            {
                ++lineNumber;
                string line = rawLine.Trim();
                if (line.StartsWith("#if ", StringComparison.Ordinal) || line.StartsWith("#if\t", StringComparison.Ordinal))
                {
                    if (depth == 0)
                        conditions.Add(line.Substring(4).Trim());
                    ++depth;
                }
                else if (line.StartsWith("#endif", StringComparison.Ordinal))
                {
                    if (depth == 0)
                        throw new FormatException($"line {lineNumber}: #endif without #if.");
                    --depth;
                }
                else if (depth == 0 && line.Length > 0 && line != "\uFEFF")
                {
                    throw new FormatException($"line {lineNumber}: code outside any platform guard.");
                }
            }

            if (depth != 0)
                throw new FormatException("#if without #endif.");
            return conditions;
        }


        /// <summary>
        /// Returns the root of the package at <paramref name="path"/>: a
        /// directory holding package.json, a directory holding package/, or a
        /// .tgz, which is extracted into <paramref name="scratch"/>.
        /// </summary>
        public static string OpenPackage(string path, string scratch)
        {
            if (File.Exists(path))
            {
                Directory.CreateDirectory(scratch);
                using (FileStream file = File.OpenRead(path))
                using (GZipStream gzip = new GZipStream(file, CompressionMode.Decompress))
                    TarFile.ExtractToDirectory(gzip, scratch, overwriteFiles: false);
                path = scratch;
            }

            if (File.Exists(Path.Combine(path, "package.json")))
                return Path.GetFullPath(path);
            if (File.Exists(Path.Combine(path, "package", "package.json")))
                return Path.GetFullPath(Path.Combine(path, "package"));
            throw new FileNotFoundException($"{path} is not a package: it has neither package.json nor package/package.json.");
        }
    }
}

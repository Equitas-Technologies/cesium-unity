using Microsoft.CodeAnalysis;
using Reinterop;

if (args.Length == 0 || args.Contains("--help"))
{
    Console.Error.WriteLine("Usage: ReinteropGenerate assembly.dll --output directory [--references paths.txt] [--reference dependency.dll]...");
    return args.Length == 0 ? 2 : 0;
}

try
{
    string? output = null;
    var paths = new List<string>();
    for (int i = 1; i < args.Length; i += 2)
    {
        if (i + 1 == args.Length) throw new ArgumentException("Missing value for " + args[i]);
        switch (args[i])
        {
            case "--output": output = args[i + 1]; break;
            case "--reference": paths.Add(args[i + 1]); break;
            case "--references": paths.AddRange(File.ReadLines(args[i + 1]).Where(p => !string.IsNullOrWhiteSpace(p))); break;
            default: throw new ArgumentException("Unknown option " + args[i]);
        }
    }
    if (string.IsNullOrWhiteSpace(output)) throw new ArgumentException("Specify --output.");
    string assembly = Path.GetFullPath(args[0]);
    var references = paths.Select(Path.GetFullPath).Distinct().Where(p => p != assembly)
        .Select(p => MetadataReference.CreateFromFile(p));
    ulong hash = NativeGenerator.Generate(MetadataReference.CreateFromFile(assembly), references, output, out string generation);
    Console.WriteLine("ReinteropGeneration=" + generation);
    Console.WriteLine($"Generated Reinterop bindings for {assembly} in {output} (ABI {hash})");
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine("Reinterop generation failed. " + ex.Message);
    return 1;
}

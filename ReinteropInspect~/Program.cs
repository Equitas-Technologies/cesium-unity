using System.Text.Json;
using System.Text.Json.Serialization;
using Reinterop;

if (args.Length == 0 || args.Contains("--help"))
{
    Console.Error.WriteLine("Usage: ReinteropInspect assembly.dll [--reference dependency.dll]... [--native generated-directory]");
    return args.Length == 0 ? 2 : 0;
}

try
{
    var references = new List<string>();
    string? native = null;
    for (int i = 1; i < args.Length; i += 2)
    {
        if (i + 1 == args.Length) throw new ArgumentException("Missing value for " + args[i]);
        switch (args[i])
        {
            case "--reference": references.Add(args[i + 1]); break;
            case "--native": native = args[i + 1]; break;
            default: throw new ArgumentException("Unknown option " + args[i]);
        }
    }
    var report = CompiledBridge.Read(args[0], references);
    if (native != null) report.CompareNative(native);
    Console.WriteLine(JsonSerializer.Serialize(report, new JsonSerializerOptions {
        WriteIndented = true, Converters = { new JsonStringEnumConverter() }
    }));
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine("Reinterop inspection failed. " + ex.Message);
    return 1;
}

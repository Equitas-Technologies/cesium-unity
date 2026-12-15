using System.Reflection;
using System.Reflection.Metadata;

namespace Reinterop
{
    // StructLayout and FieldOffset are pseudo-attributes in a PE image.
    // Read the ClassLayout and FieldLayout tables without loading the assembly.
    internal sealed record MetadataField(string Name, int Offset);
    internal sealed record MetadataLayout(TypeAttributes Kind, int Pack, int Size, MetadataField[] Fields)
    {
        // The C# compiler gives fieldless structs a one-byte ClassLayout.
        public static bool SupportsSize(int size, bool hasInstanceFields) =>
            size == 0 || (size == 1 && !hasInstanceFields);

        public bool IsSequential => Kind == TypeAttributes.SequentialLayout && Pack == 0 &&
            SupportsSize(Size, Fields.Length != 0) &&
            Fields.All(f => f.Offset == -1);

        // Unity overlays a 32-bit word on the public Color32 channels.
        public bool Supports(bool colorOverlay) => colorOverlay
            ? Kind == TypeAttributes.ExplicitLayout && Pack == 0 && (Size == 0 || Size == 4) &&
              Fields.Length == 5 && Fields.Count(f => f.Offset == 0) == 2 &&
              new[] { "r", "g", "b", "a" }.Select((name, i) =>
                  Fields.Any(f => f.Name == name && f.Offset == i)).All(x => x)
            : IsSequential;

        public static MetadataLayout Read(MetadataReader reader, TypeDefinition definition)
        {
            var layout = definition.GetLayout();
            var fields = definition.GetFields().Select(h => reader.GetFieldDefinition(h))
                .Where(f => (f.Attributes & FieldAttributes.Static) == 0)
                .Select(f => new MetadataField(reader.GetString(f.Name), f.GetOffset())).ToArray();
            return new MetadataLayout(definition.Attributes & TypeAttributes.LayoutMask,
                layout.PackingSize, layout.Size, fields);
        }

        public static string FullName(MetadataReader reader, TypeDefinition definition)
        {
            string name = reader.GetString(definition.Name);
            if (definition.IsNested)
                return FullName(reader, reader.GetTypeDefinition(definition.GetDeclaringType())) + "+" + name;
            string ns = reader.GetString(definition.Namespace);
            return ns.Length == 0 ? name : ns + "." + name;
        }
    }
}

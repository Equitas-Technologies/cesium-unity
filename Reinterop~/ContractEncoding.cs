using System.IO.Compression;
using System.Runtime.Serialization.Json;

namespace Reinterop
{
    // Compressed metadata for the generation plan and optional diagnostic contract.
    // Keep this out of the runtime and out of the shipping binding contract.
    internal static class ContractEncoding
    {
        private static DataContractJsonSerializer Serializer<T>() =>
            new(typeof(T), new DataContractJsonSerializerSettings { MaxItemsInObjectGraph = 1000000 });

        public static string Encode<T>(T contract)
        {
            using var buffer = new MemoryStream();
            using (var stream = new DeflateStream(buffer, CompressionMode.Compress, true))
                Serializer<T>().WriteObject(stream, contract);
            return Convert.ToBase64String(buffer.ToArray());
        }

        public static T Decode<T>(string value)
        {
            using var buffer = new MemoryStream(Convert.FromBase64String(value));
            using var stream = new DeflateStream(buffer, CompressionMode.Decompress);
            return (T)Serializer<T>().ReadObject(stream)!;
        }
    }
}

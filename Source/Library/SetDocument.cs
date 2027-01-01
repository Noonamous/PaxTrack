using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace PaxTrack;

// Human-readable, versioned local data. The checksum detects accidental damage.
// It is not a signature. Every field is validated again when loading a set.
internal static class SetDocument
{
    const string Format = "paxtrack.set/1";
    static readonly JsonSerializerOptions Json = Options();

    static JsonSerializerOptions Options()
    {
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(type =>
        {
            if (type.Kind == JsonTypeInfoKind.Object)
                foreach (var property in type.Properties) property.IsRequired = true;
        });
        return new JsonSerializerOptions
        {
            AllowDuplicateProperties = false,
            RespectNullableAnnotations = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            TypeInfoResolver = resolver,
            WriteIndented = true,
            NewLine = "\n",
            MaxDepth = 16
        };
    }

    public static string Digest(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    public static byte[] Encode(TrackSet set)
    {
        SetRules.Validate(set);
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(set, Json);
        string hash = Digest(payload);
        using var output = new MemoryStream();
        using (var writer = new Utf8JsonWriter(output))
        {
            writer.WriteStartObject();
            writer.WriteString("format", Format);
            writer.WriteString("sha256", hash);
            writer.WritePropertyName("set");
            writer.WriteRawValue(payload, skipInputValidation: true);
            writer.WriteEndObject();
        }
        if (output.Length > SetRules.MaxManifest)
            throw new InvalidDataException("This set exceeds the 8 MiB metadata limit. Split the set before saving.");
        return output.ToArray();
    }

    public static byte[] Read(Stream stream, long length)
    {
        if (length is < 1 or > SetRules.MaxManifest) throw new InvalidDataException("Invalid set document length.");
        byte[] bytes = new byte[(int)length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new InvalidDataException("Unexpected data after the set document.");
        return bytes;
    }

    public static TrackSet Decode(byte[] bytes, string? id = null)
    {
        try
        {
            using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 16, AllowDuplicateProperties = false });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("format", out var format) ||
                format.ValueKind != JsonValueKind.String || !root.TryGetProperty("set", out var data) ||
                !root.TryGetProperty("sha256", out var checksum) || checksum.ValueKind != JsonValueKind.String ||
                root.GetPropertyCount() != 3)
                throw new InvalidDataException("Invalid set document.");
            string label = format.GetString()!;
            if (label != Format)
            {
                const string prefix = "paxtrack.set/";
                if (label.StartsWith(prefix, StringComparison.Ordinal) && int.TryParse(label.AsSpan(prefix.Length), out int version) && version > 1)
                    throw new NotSupportedException("This set uses a newer file format. Use a compatible version of PaxTrack.");
                throw new InvalidDataException("Invalid set format label.");
            }
            if (Digest(Encoding.UTF8.GetBytes(data.GetRawText())) != checksum.GetString())
                throw new InvalidDataException("Set data failed its checksum.");
            var set = data.Deserialize<TrackSet>(Json) ?? throw new InvalidDataException("Missing set data.");
            if (set.Version != 1)
                throw new NotSupportedException("This version of PaxTrack cannot open this set version.");
            if (id != null && set.Id != id)
                throw new InvalidDataException("Set data belongs to a different folder.");
            SetRules.Validate(set);
            return set;
        }
        catch (JsonException e) { throw new InvalidDataException("The set document is incomplete or damaged.", e); }
    }
}

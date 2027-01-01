using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using PaxTrack;

internal static partial class LibraryTests
{
    static byte[] Document(string payload)
    {
        byte[] data = Encoding.UTF8.GetBytes(payload);
        string checksum = SetDocument.Digest(data);
        return Encoding.UTF8.GetBytes("{\"format\":\"paxtrack.set/1\",\"sha256\":\"" + checksum + "\",\"set\":" + payload + "}");
    }

    static void Interoperability()
    {
        var set = Basic();
        var payload = JsonSerializer.Serialize(set);
        var duplicate = payload.Replace("\"Version\":1", "\"Version\":1,\"Version\":1");
        var unknown = payload.Replace("\"Version\":1", "\"Version\":1,\"Armed\":true");
        string missing = payload.Replace("\"Version\":1,", "");
        string invalid = payload.Replace("\"MasterDb\":-6", "\"MasterDb\":1");
        Refuse(() => SetDocument.Decode(Document(duplicate)), "repeated JSON member");
        Refuse(() => SetDocument.Decode(Document(unknown)), "unexpected output authority field");
        Refuse(() => SetDocument.Decode(Document(missing)), "missing mandatory version");
        Refuse(() => SetDocument.Decode(Document(invalid)), "valid checksum with invalid master level");
        Refuse(() => SetDocument.Decode(Document(payload.Replace("\"Title\":\"Sound check\"", "\"Title\":\"\\uD800\""))), "ill-formed UTF-16");
        Refuse(() => SetDocument.Decode(Document(payload), Guid.NewGuid().ToString("N")), "mismatched folder identifier");

        var shelf = new SetLibrary(At("parallel"));
        var sets = Enumerable.Range(0, 5).Select(_ => Basic()).ToArray();
        Parallel.ForEach(sets, item =>
        {
            for (int i = 0; i < 5; i++)
            {
                item.Name = "Revision " + i;
                shelf.Save(item);
                if (shelf.List().Any(info => info.Error != null)) throw new Exception("Bad intermediate set");
            }
        });
        Check(shelf.List().Count == sets.Length && shelf.List().All(s => s.Name == "Revision 4"), "Separate writers in one library");

        string path = At("small.paxtrack");
        shelf.Export(sets[0], path);
        byte[] bytes = File.ReadAllBytes(path);
        // Exercise the standard ZIP64 records without writing gigabytes of filler.
        var tail = bytes.AsSpan(bytes.Length - 22);
        byte[] extra = new byte[76];
        BinaryPrimitives.WriteUInt32LittleEndian(extra, 0x06064b50);
        BinaryPrimitives.WriteUInt64LittleEndian(extra.AsSpan(4), 44);
        extra[12] = extra[14] = 45;
        extra[24] = extra[32] = 1;
        BinaryPrimitives.WriteUInt64LittleEndian(extra.AsSpan(40), BinaryPrimitives.ReadUInt32LittleEndian(tail[12..]));
        BinaryPrimitives.WriteUInt64LittleEndian(extra.AsSpan(48), BinaryPrimitives.ReadUInt32LittleEndian(tail[16..]));
        BinaryPrimitives.WriteUInt32LittleEndian(extra.AsSpan(56), 0x07064b50);
        BinaryPrimitives.WriteInt64LittleEndian(extra.AsSpan(64), bytes.Length - 22);
        extra[72] = 1;
        BinaryPrimitives.WriteUInt32LittleEndian(tail[16..], uint.MaxValue);
        string zip64 = At("zip64.paxtrack");
        using (var output = File.Create(zip64))
        {
            output.Write(bytes.AsSpan(0, bytes.Length - 22));
            output.Write(extra);
            output.Write(tail);
        }
        var restored = shelf.Import(zip64);
        Check(restored.Name == sets[0].Name && restored.Id != sets[0].Id, "ZIP64 metadata roundtrip");
        var malformed = File.ReadAllBytes(zip64);
        malformed[^34] = 0;
        File.WriteAllBytes(zip64, malformed);
        Refuse(() => shelf.Import(zip64), "bad ZIP64 locator");
    }
}

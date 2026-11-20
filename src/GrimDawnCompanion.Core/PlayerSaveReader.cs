namespace GrimDawnCompanion.Core;

/// <summary>
/// Reads what the character file (player.gdc) knows about collected things. Only the blocks that were checked against a real save are read:
/// block 12 (version 1) = the lore notes found so far, as record paths. The file is a chain of blocks (kind, size, data, bare state); the block is found by looking for
/// a kind-12 block that is correctly framed, so the layout of the other blocks does not matter.
/// </summary>
public static class PlayerSaveReader
{
    /// <summary>LoreNotes: record paths (lower case). ShrineLists: block 17, six lists of 16-byte entity ids (hex), two per difficulty (Normal, Elite, Ultimate): the first list is the restored shrines, the second the shrines found (a superset); confirmed on one character (a restored shrine in Wightmire, a found but not restored one in the Burial Cave).</summary>
    public sealed record PlayerCollections(IReadOnlySet<string> LoreNotes, IReadOnlyList<IReadOnlyList<string>> ShrineLists, byte[] RiftgateData)
    {
        /// <summary>True when the 16-byte id (hex) occurs in the rift gate block (block 6) of the character file.</summary>
        public bool HasRiftGate(string idHex) => RiftgateData.Length >= 16 && RiftgateData.AsSpan().IndexOf(Convert.FromHexString(idHex)) >= 0;
    }

    public sealed record PlayerHeader(string Name, string ClassTag, uint Level, bool Hardcore);

    /// <summary>The header of the character file: name, class tag, level and the hardcore flag (hardcore characters use formulas.gsh).</summary>
    public static PlayerHeader ReadHeader(string path)
    {
        var data = File.ReadAllBytes(path);
        var r = new GdSaveReader(data);
        if (r.ReadUInt32() != 0x58434447u) throw new InvalidDataException("This is not a Grim Dawn character file (wrong magic).");
        r.ReadUInt32();                                   // file version
        var length = r.ReadUInt32();
        if (length > 200) throw new InvalidDataException("Implausible character name length.");
        var chars = new byte[length * 2];
        for (var i = 0; i < chars.Length; i++) chars[i] = r.ReadByte();
        var name = System.Text.Encoding.Unicode.GetString(chars);
        r.ReadByte();                                     // sex
        var classTag = r.ReadString();
        var level = r.ReadUInt32();
        var hardcore = r.ReadByte() != 0;
        return new PlayerHeader(name, classTag, level, hardcore);
    }

    public static PlayerCollections Read(string path) => Parse(File.ReadAllBytes(path));

    public static PlayerCollections Parse(byte[] data)
    {
        if (data.Length < 16) throw new InvalidDataException("The character file is too short.");
        var reader = new GdSaveReader(data);
        if (reader.ReadUInt32() != 0x58434447u) throw new InvalidDataException("This is not a Grim Dawn character file (wrong magic).");
        return new PlayerCollections(FindLoreNotes(data), FindShrineLists(data), FindBlockBytes(data, 6));
    }

    /// <summary>The decoded bytes of the first correctly framed block of a kind (bytes read one by one, as ids and strings are).</summary>
    private static byte[] FindBlockBytes(byte[] data, uint kind)
    {
        for (var p = 40; p + 16 < data.Length; p++)
        {
            try
            {
                var r = GdSaveReader.AtBareState(data, p);
                if (r.ReadUInt32() != kind) continue;
                var size = r.ReadBlockSize();
                if (size < 8) continue;
                var body = r.Fork();
                var bytes = new byte[size];
                for (var i = 0; i < size; i++) bytes[i] = body.ReadByte();
                r.SkipData(size);
                if (!r.BareStateMatches()) continue;
                return bytes;
            }
            catch (InvalidDataException) { }
        }
        return Array.Empty<byte>();
    }

    private static IReadOnlyList<IReadOnlyList<string>> FindShrineLists(byte[] data)
    {
        var empty = Enumerable.Range(0, 6).Select(_ => (IReadOnlyList<string>)new List<string>()).ToList();
        for (var p = 40; p + 16 < data.Length; p++)
        {
            try
            {
                var r = GdSaveReader.AtBareState(data, p);
                if (r.ReadUInt32() != 17) continue;
                var size = r.ReadBlockSize();
                var start = r.Position;
                if (size < 28) continue;
                var body = r.Fork();
                if (body.ReadUInt32() != 2) continue;      // block version
                var lists = new List<IReadOnlyList<string>>();
                var ok = true;
                for (var l = 0; l < 6 && ok; l++)
                {
                    var count = body.ReadUInt32();
                    if (count > 5000) { ok = false; break; }
                    var ids = new List<string>();
                    for (var i = 0; i < count; i++)
                    {
                        var id = new byte[16];
                        for (var b = 0; b < 16; b++) id[b] = body.ReadByte();      // ids are read byte by byte (as whole numbers they come out different)
                        ids.Add(Convert.ToHexString(id).ToLowerInvariant());
                    }
                    lists.Add(ids);
                }
                if (!ok || body.Position != start + size) continue;
                r.SkipData(size);
                if (!r.BareStateMatches()) continue;
                return lists;
            }
            catch (InvalidDataException) { }
        }
        return empty;
    }

    private static HashSet<string> FindLoreNotes(byte[] data)
    {
        // try every position as "a bare state is here and a block follows"; accept only a correctly framed block of kind 12 whose content parses completely
        for (var p = 40; p + 16 < data.Length; p++)
        {
            try
            {
                var r = GdSaveReader.AtBareState(data, p);
                if (r.ReadUInt32() != 12) continue;
                var size = r.ReadBlockSize();
                var start = r.Position;
                if (size < 8) continue;
                var body = r.Fork();
                var version = body.ReadUInt32();
                var count = body.ReadUInt32();
                if (version != 1 || count > 5000) continue;
                var notes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var ok = true;
                for (var i = 0; i < count && ok; i++)
                {
                    var s = body.ReadString();
                    if (!s.StartsWith("records/", StringComparison.OrdinalIgnoreCase)) ok = false; else notes.Add(s.Replace('\\', '/').ToLowerInvariant());
                }
                if (!ok || body.Position != start + size) continue;
                // the framing must close: the bare state after the data equals the state the reader has after the data
                r.SkipData(size);
                if (!r.BareStateMatches()) continue;
                return notes;
            }
            catch (InvalidDataException) { }
        }
        return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }
}

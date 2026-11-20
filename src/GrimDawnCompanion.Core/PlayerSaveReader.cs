namespace GrimDawnCompanion.Core;

/// <summary>
/// Reads what the character file (player.gdc) knows about collected things. Only the blocks that were checked against a real save are read:
/// block 12 (version 1) = the lore notes found so far, as record paths. The file is a chain of blocks (kind, size, data, bare state); the block is found by looking for
/// a kind-12 block that is correctly framed, so the layout of the other blocks does not matter.
/// </summary>
public static class PlayerSaveReader
{
    public sealed record PlayerCollections(IReadOnlySet<string> LoreNotes);

    public static PlayerCollections Read(string path) => Parse(File.ReadAllBytes(path));

    public static PlayerCollections Parse(byte[] data)
    {
        if (data.Length < 16) throw new InvalidDataException("The character file is too short.");
        var reader = new GdSaveReader(data);
        if (reader.ReadUInt32() != 0x58434447u) throw new InvalidDataException("This is not a Grim Dawn character file (wrong magic).");
        return new PlayerCollections(FindLoreNotes(data));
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

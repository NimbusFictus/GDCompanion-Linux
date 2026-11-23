using System.Text;

namespace GrimDawnCompanion.Core;

/// <summary>
/// Reader for the encrypted save files of Grim Dawn (player.gdc, quests.gdd, ...), written from the public description of the format (gdio) and checked against real saves.
/// The state starts as (first 4 bytes) xor 0x55555555. Every value is xor-ed with the state; the state then changes by xor-ing the table entry of each raw byte.
/// A block is: kind (u32), size (u32, read WITHOUT changing the state), data, and a bare state (raw u32 that replaces the state).
/// </summary>
public sealed class GdSaveReader
{
    private readonly byte[] _data;
    private readonly uint[] _table = new uint[256];
    private uint _state;

    public int Position { get; private set; }
    public int Length => _data.Length;

    public GdSaveReader(byte[] data)
    {
        if (data.Length < 8) throw new InvalidDataException("The save file is too short.");
        _data = data;
        _state = BitConverter.ToUInt32(data, 0) ^ 0x55555555u;
        var k = _state;
        for (var i = 0; i < 256; i++)
        {
            k = (k >> 1) | (k << 31);
            k = unchecked(k * 39916801u);
            _table[i] = k;
        }
        Position = 4;
    }

    private void Need(int count)
    {
        if (count < 0 || count > _data.Length - Position) throw new InvalidDataException("The save file ends unexpectedly.");
    }

    private void Transform(byte raw) => _state ^= _table[raw];

    public uint ReadUInt32()
    {
        Need(4);
        var raw = BitConverter.ToUInt32(_data, Position);
        var value = raw ^ _state;
        for (var i = 0; i < 4; i++) Transform(_data[Position + i]);
        Position += 4;
        return value;
    }

    public byte ReadByte()
    {
        Need(1);
        var raw = _data[Position++];
        var value = (byte)(raw ^ (_state & 0xFF));
        Transform(raw);
        return value;
    }

    public string ReadString()
    {
        var rawLength = ReadUInt32();   // unsigned first: a damaged length of 0x80000000 or more used to throw an OverflowException that no caller expected
        if (rawLength > 1_000_000) throw new InvalidDataException("Implausible string length in the save file.");
        var length = (int)rawLength;
        Need(length);
        var bytes = new byte[length];
        for (var i = 0; i < length; i++) bytes[i] = ReadByte();
        return Encoding.Latin1.GetString(bytes);
    }

    /// <summary>A block size: read without changing the state.</summary>
    public int ReadBlockSize()
    {
        Need(4);
        var value = BitConverter.ToUInt32(_data, Position) ^ _state;
        Position += 4;
        if (value > int.MaxValue || (int)value > _data.Length - Position) throw new InvalidDataException("A block in the save file is larger than the file.");
        return (int)value;
    }

    /// <summary>The bare state that follows the data of a block: a raw value that replaces the state.</summary>
    public void ReadBareState()
    {
        Need(4);
        _state = BitConverter.ToUInt32(_data, Position);
        Position += 4;
    }

    public bool AtEnd => Position + 4 > _data.Length;

    private GdSaveReader(byte[] data, uint[] table, uint state, int position) { _data = data; _table = table; _state = state; Position = position; }

    /// <summary>A reader positioned at a bare state in the middle of a file (the raw value there becomes the state). The table is derived from the file seed as usual.</summary>
    public static GdSaveReader AtBareState(byte[] data, int position)
    {
        var whole = new GdSaveReader(data);
        if (position + 4 > data.Length) throw new InvalidDataException("Position outside the file.");
        return new GdSaveReader(data, whole._table, BitConverter.ToUInt32(data, position), position + 4);
    }

    /// <summary>An independent copy of this reader (same position and state).</summary>
    public GdSaveReader Fork() => new(_data, _table, _state, Position);

    /// <summary>Steps over block data, keeping the state right.</summary>
    public void SkipData(int size)
    {
        Need(size);
        for (var i = 0; i < size; i++) Transform(_data[Position++]);
    }

    /// <summary>True when the bare state that follows equals the state tracked so far (it does after a flat block). Does not move.</summary>
    public bool BareStateMatches() => Position + 4 <= _data.Length && BitConverter.ToUInt32(_data, Position) == _state;
}

public enum QuestTaskState { Unknown, NotStarted, InProgress, Completed }

public sealed record QuestSaveTask(uint TaskId, QuestTaskState State, byte Raw);
public sealed record QuestSaveEntry(uint QuestId, IReadOnlyList<QuestSaveTask> Tasks)
{
    public QuestTaskState Overall
    {
        get
        {
            if (Tasks.Count == 0) return QuestTaskState.NotStarted;
            if (Tasks.All(t => t.State == QuestTaskState.Completed)) return QuestTaskState.Completed;
            if (Tasks.Any(t => t.State is QuestTaskState.InProgress or QuestTaskState.Completed)) return QuestTaskState.InProgress;
            return QuestTaskState.NotStarted;
        }
    }
}

public sealed record QuestSave(IReadOnlyDictionary<uint, QuestSaveEntry> Quests, IReadOnlyList<string> Tokens);

/// <summary>Reads quests.gdd (one per difficulty): the quest tokens that are set and, for every quest, the state of each task.</summary>
public static class QuestSaveReader
{
    private const uint Magic = 0x58545351;   // "QSTX"

    public static QuestSave Read(string path) => Parse(File.ReadAllBytes(path));

    public static QuestSave Parse(byte[] data)
    {
        var r = new GdSaveReader(data);
        if (r.ReadUInt32() != Magic) throw new InvalidDataException("This is not a Grim Dawn quest file (wrong magic).");
        r.ReadUInt32();                                   // version of the file header
        for (var i = 0; i < 4; i++) r.ReadUInt32();       // three ids and a constant that this reader does not need
        var quests = new Dictionary<uint, QuestSaveEntry>();
        var tokens = new List<string>();
        while (!r.AtEnd)
        {
            var kind = r.ReadUInt32();
            var size = r.ReadBlockSize();
            var end = r.Position + size;
            if (kind == 10) ReadTokens(r, tokens);
            else if (kind == 11) ReadQuests(r, quests);
            else
            {   // unknown block: step through it so the state stays right
                while (r.Position < end) r.ReadByte();
            }
            if (r.Position != end) throw new InvalidDataException($"Block {kind} of the quest file was not read to its end.");
            if (!r.AtEnd) r.ReadBareState();
        }
        return new QuestSave(quests, tokens);
    }

    private static void ReadTokens(GdSaveReader r, List<string> tokens)
    {
        r.ReadUInt32();                                   // block version
        var count = r.ReadUInt32();
        for (var i = 0; i < count; i++) tokens.Add(r.ReadString());
    }

    private static void ReadQuests(GdSaveReader r, Dictionary<uint, QuestSaveEntry> quests)
    {
        r.ReadUInt32();                                   // block version
        var count = r.ReadUInt32();
        for (var i = 0; i < count; i++)
        {
            var questId = r.ReadUInt32();
            for (var u = 0; u < 4; u++) r.ReadUInt32();   // 16 bytes that are not needed
            r.ReadUInt32();                               // pseudo block (kind 0)
            var size = r.ReadBlockSize();
            var end = r.Position + size;
            var taskCount = r.ReadUInt32();
            var tasks = new List<QuestSaveTask>();
            for (var t = 0; t < taskCount; t++)
            {
                var taskId = r.ReadUInt32();
                for (var u = 0; u < 4; u++) r.ReadUInt32();
                r.ReadUInt32();                           // pseudo block (kind 0)
                var taskSize = r.ReadBlockSize();
                var data = new byte[taskSize];
                for (var b = 0; b < taskSize; b++) data[b] = r.ReadByte();
                r.ReadBareState();
                var raw = taskSize > 0 ? data[0] : (byte)0;
                tasks.Add(new QuestSaveTask(taskId, raw switch { 1 => QuestTaskState.NotStarted, 2 => QuestTaskState.InProgress, 3 => QuestTaskState.Completed, _ => QuestTaskState.Unknown }, raw));
            }
            if (r.Position != end) throw new InvalidDataException("A quest entry in the save file was not read to its end.");
            r.ReadBareState();
            quests[questId] = new QuestSaveEntry(questId, tasks);
        }
    }
}

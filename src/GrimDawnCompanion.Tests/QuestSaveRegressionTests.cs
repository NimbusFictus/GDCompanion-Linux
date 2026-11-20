using GrimDawnCompanion.Core;

/// <summary>Quest file reader (goal 1.21) on a synthetic encrypted file that follows the format rules: state, blocks with a size read without changing the state, bare states.</summary>
internal static class QuestSaveRegressionTests
{
    internal sealed class Writer
    {
        private readonly List<byte> _out = new();
        private readonly uint[] _table = new uint[256];
        private uint _state;
        public Writer(uint seed)
        {
            _state = seed;
            var k = seed;
            for (var i = 0; i < 256; i++) { k = (k >> 1) | (k << 31); k = unchecked(k * 39916801u); _table[i] = k; }
            _out.AddRange(BitConverter.GetBytes(seed ^ 0x55555555u));
        }
        public void U32(uint value)
        {
            var raw = BitConverter.GetBytes(value ^ _state);
            _out.AddRange(raw);
            foreach (var b in raw) _state ^= _table[b];
        }
        public void U8(byte value)
        {
            var raw = (byte)(value ^ (_state & 0xFF));
            _out.Add(raw);
            _state ^= _table[raw];
        }
        public void Str(string s) { U32((uint)s.Length); foreach (var c in s) U8((byte)c); }
        /// <summary>kind, size (xor the current state, state unchanged), data, bare state (omitted for the last block of the file).</summary>
        public void Block(uint kind, Action body, bool bareState = true)
        {
            U32(kind);
            var sizeAt = _out.Count; var stateAtSize = _state;
            _out.AddRange(new byte[4]);
            var start = _out.Count;
            body();
            var raw = BitConverter.GetBytes((uint)(_out.Count - start) ^ stateAtSize);
            for (var i = 0; i < 4; i++) _out[sizeAt + i] = raw[i];
            if (bareState) _out.AddRange(BitConverter.GetBytes(_state));
        }
        public byte[] ToArray() => _out.ToArray();
    }

    private static void Task(Writer w, uint id, byte state, bool flag)
    {
        w.U32(id); for (var i = 0; i < 4; i++) w.U32(0x01010101u * (uint)(i + 3));
        w.Block(0, () => { w.U8(state); w.U32(0xDEADBEEFu); w.U8((byte)(flag ? 1 : 0)); });
    }

    public static void Run(Action<bool, string> require)
    {
        var w = new Writer(0x1234ABCDu);
        w.U32(0x58545351u); w.U32(0); w.U32(0xAAAA0000u); w.U32(0xBBBB0000u); w.U32(0xBBBB0000u); w.U32(0xBBBB0000u);
        w.Block(10, () => { w.U32(2); w.U32(2); w.Str("TOKEN_ONE"); w.Str("TOKEN_TWO"); });
        w.Block(11, () =>
        {
            w.U32(4); w.U32(2);
            // quest 1: two tasks, one done and one in progress -> overall in progress
            w.U32(0xC0DE0100u); for (var i = 0; i < 4; i++) w.U32(0x11111111u * (uint)(i + 1));
            w.Block(0, () => { w.U32(2); Task(w, 0xAAAA0100u, 3, true); Task(w, 0xAAAA0200u, 2, false); });
            // quest 2: one task not started
            w.U32(0xC0DE0200u); for (var i = 0; i < 4; i++) w.U32(0x22222222u * (uint)(i + 1));
            w.Block(0, () => { w.U32(1); Task(w, 0xBBBB0100u, 1, false); });
        }, bareState: false);
        var data = w.ToArray();

        var save = QuestSaveReader.Parse(data);
        require(save.Tokens.SequenceEqual(new[] { "TOKEN_ONE", "TOKEN_TWO" }), "quest save: the set tokens are read");
        require(save.Quests.Count == 2 && save.Quests[0xC0DE0100u].Tasks.Count == 2 && save.Quests[0xC0DE0200u].Tasks.Count == 1, "quest save: both quests and their tasks are read");
        require(save.Quests[0xC0DE0100u].Tasks[0].State == QuestTaskState.Completed && save.Quests[0xC0DE0100u].Tasks[1].State == QuestTaskState.InProgress, "quest save: task states 3 = done, 2 = in progress");
        require(save.Quests[0xC0DE0100u].Overall == QuestTaskState.InProgress && save.Quests[0xC0DE0200u].Overall == QuestTaskState.NotStarted, "quest save: overall state of a quest");

        var wrongMagic = (byte[])data.Clone(); wrongMagic[4] ^= 0xFF;
        var rejected = false;
        try { QuestSaveReader.Parse(wrongMagic); } catch (InvalidDataException) { rejected = true; }
        require(rejected, "quest save: a file with the wrong magic is refused");
        var rejectedShort = false;
        try { QuestSaveReader.Parse(data[..(data.Length / 2)]); } catch (InvalidDataException) { rejectedShort = true; }
        require(rejectedShort, "quest save: a cut-off file is refused with a clear error, not a crash");

        // character file: a lore note block (kind 12) between other blocks is found, a file without one gives an empty list
        var p = new Writer(0x0BADF00Du);
        p.U32(0x58434447u); p.U32(2); p.U32(4); foreach (var c in "Test") { p.U8((byte)c); p.U8(0); }
        p.Block(2, () => { p.U32(1); p.U32(7); });
        p.Block(12, () => { p.U32(1); p.U32(2); p.Str("records/items/loreobjects/loreobject_a.dbr"); p.Str("Records/Items/LoreObjects/loreobject_b.dbr"); });
        p.Block(15, () => { p.U32(1); p.U32(1); p.U32(9); }, bareState: false);
        var lore = PlayerSaveReader.Parse(p.ToArray()).LoreNotes;
        require(lore.Count == 2 && lore.Contains("records/items/loreobjects/loreobject_a.dbr") && lore.Contains("records/items/loreobjects/loreobject_b.dbr"), "player save: the lore notes block is found and read (paths lower-cased)");
        var none = new Writer(0x0BADF00Du); none.U32(0x58434447u); none.U32(2); none.U32(4); foreach (var c in "Test") { none.U8((byte)c); none.U8(0); }
        none.Block(2, () => { none.U32(1); none.U32(7); }, bareState: false);
        require(PlayerSaveReader.Parse(none.ToArray()).LoreNotes.Count == 0, "player save: a file without lore notes gives an empty list");
        var wrongPlayer = false;
        try { PlayerSaveReader.Parse(data); } catch (InvalidDataException) { wrongPlayer = true; }
        require(wrongPlayer, "player save: a quest file is refused as a character file");

        var texts = new[] { "Name one", new string('a', 100), "Objective one", "Name two", new string('b', 100), "Objective two" };
        var tasks = QuestDefinitionReader.SplitTasks(texts, 2);
        require(tasks.Count == 2 && tasks[0].Name == "Name one" && tasks[1].Name == "Name two", "quest definitions: task names are cut out of the text list");
        require(QuestDefinitionReader.SplitTasks(new[] { "Only" }, 3).Count == 3, "quest definitions: missing texts give placeholder tasks");
    }
}

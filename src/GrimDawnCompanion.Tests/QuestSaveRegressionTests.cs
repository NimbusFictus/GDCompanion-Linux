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
        // shrines: block 17 = version 2 and six lists of 16-byte ids (read byte by byte)
        byte[] Id(byte seed) => Enumerable.Range(0, 16).Select(i => (byte)(seed + i * 7)).ToArray();
        var sh = new Writer(0x0BADF00Du);
        sh.U32(0x58434447u); sh.U32(2); sh.U32(4); foreach (var c in "Test") { sh.U8((byte)c); sh.U8(0); }
        sh.Block(2, () => { sh.U32(1); sh.U32(7); });   // a block before it, so that a bare state precedes the shrine block as in real files
        sh.Block(17, () =>
        {
            sh.U32(2);
            foreach (var n in new[] { 0, 0, 0, 0, 1, 2 })
            {
                sh.U32((uint)n);
                for (var i = 0; i < n; i++) foreach (var b in Id((byte)(n * 10 + i))) sh.U8(b);
            }
        });
        sh.Block(10, () => { sh.U32(2); sh.U32(0); sh.U32(0); sh.U32(0); }, bareState: false);
        var shrineLists = PlayerSaveReader.Parse(sh.ToArray()).ShrineLists;
        require(shrineLists.Count == 6 && shrineLists.Select(l => l.Count).SequenceEqual(new[] { 0, 0, 0, 0, 1, 2 }), "player save: the six shrine lists are read");
        require(shrineLists[4][0] == Convert.ToHexString(Id(10)).ToLowerInvariant() && shrineLists[5][1] == Convert.ToHexString(Id(21)).ToLowerInvariant(), "player save: shrine ids are read byte by byte");
        // rift gates: block 6 = version 1 and three lists of 16-byte ids; the third list holds the gates that are activated
        var gates = new Writer(0x0BADF00Du);
        gates.U32(0x58434447u); gates.U32(2); gates.U32(4); foreach (var c in "Test") { gates.U8((byte)c); gates.U8(0); }
        gates.Block(2, () => { gates.U32(1); gates.U32(7); });
        gates.Block(6, () =>
        {
            gates.U32(1);
            gates.U32(2); foreach (var b in Id(3)) gates.U8(b); foreach (var b in Id(90)) gates.U8(b);
            gates.U32(2); foreach (var b in Id(3)) gates.U8(b); foreach (var b in Id(90)) gates.U8(b);
            gates.U32(1); foreach (var b in Id(90)) gates.U8(b);
        });
        gates.Block(10, () => { gates.U32(2); gates.U32(0); gates.U32(0); gates.U32(0); }, bareState: false);
        var gateSave = PlayerSaveReader.Parse(gates.ToArray());
        require(gateSave.HasRiftGate(Convert.ToHexString(Id(90)).ToLowerInvariant()) && !gateSave.HasRiftGate(Convert.ToHexString(Id(3)).ToLowerInvariant()), "player save: only the gates of the third list count as activated");
        var none = new Writer(0x0BADF00Du); none.U32(0x58434447u); none.U32(2); none.U32(4); foreach (var c in "Test") { none.U8((byte)c); none.U8(0); }
        none.Block(2, () => { none.U32(1); none.U32(7); }, bareState: false);
        require(PlayerSaveReader.Parse(none.ToArray()).LoreNotes.Count == 0, "player save: a file without lore notes gives an empty list");
        var wrongPlayer = false;
        try { PlayerSaveReader.Parse(data); } catch (InvalidDataException) { wrongPlayer = true; }
        require(wrongPlayer, "player save: a quest file is refused as a character file");

        // formulas file: plain key/value format (not encrypted)
        var ms = new MemoryStream();
        void Str(string v) { ms.Write(BitConverter.GetBytes((uint)v.Length)); ms.Write(System.Text.Encoding.Latin1.GetBytes(v)); }
        void U32(uint v) => ms.Write(BitConverter.GetBytes(v));
        Str("begin_block"); U32(0xB01DFACE); Str("formulasVersion"); U32(3); Str("numEntries"); U32(2); Str("expansionStatus"); ms.WriteByte(7);
        Str("itemName"); Str("records/items/crafting/blueprints/relic/Craft_Relic_B010.dbr"); Str("formulaRead"); U32(0);
        Str("itemName"); Str("records/items/crafting/blueprints/other/craft_x.dbr"); Str("formulaRead"); U32(1);
        Str("end_block"); U32(0xDEADBEEF);
        var formulas = FormulasReader.Parse(ms.ToArray());
        require(formulas.Count == 2 && formulas.Contains("records/items/crafting/blueprints/relic/craft_relic_b010.dbr"), "formulas: the learned blueprints are read (paths lower-cased)");
        var notFormulas = false;
        try { FormulasReader.Parse(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }); } catch (InvalidDataException) { notFormulas = true; }
        require(notFormulas, "formulas: a foreign file is refused");

        // spawn profiles: export and import
        var tmp = Path.Combine(Path.GetTempPath(), "gdc-profile-test-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tmp);
        try
        {
            var pre = new AffixChoice("records/items/lootaffixes/prefix/x.dbr", "proof|a", "Subjugator's", 35, "Magical");
            var original = new SpawnProfile { Name = "Pet damage", Entries = { new SpawnEntry("records/items/gearhead/a.dbr", "Hood", pre, AffixChoice.None, 1, false), new SpawnEntry("records/items/gearfeet/b.dbr", "Boots", AffixChoice.None, AffixChoice.None, 5, true) } };
            var file = Path.Combine(tmp, "p.json");
            SpawnProfileStore.Export(new[] { original }, file);
            var back = SpawnProfileStore.Import(file);
            require(back.Count == 1 && back[0].Name == "Pet damage" && back[0].Entries.Count == 2 && back[0].Entries[0].Prefix.Proof == "proof|a" && back[0].Entries[1].Quantity == 5 && back[0].Entries[1].CompleteComponent, "profiles: export and import keep names, entries, affix proofs and quantities");
            var plain = Path.Combine(tmp, "list.json");
            File.WriteAllText(plain, System.Text.Json.JsonSerializer.Serialize(new List<SpawnProfile> { original }));
            require(SpawnProfileStore.Import(plain).Count == 1, "profiles: a plain list as in spawn-profiles.json is accepted");
            bool Rejects(string json) { var f = Path.Combine(tmp, Guid.NewGuid().ToString("N") + ".json"); File.WriteAllText(f, json); try { SpawnProfileStore.Import(f); return false; } catch (InvalidDataException) { return true; } }
            require(Rejects("not json at all"), "profiles: a file that is not JSON is refused");
            require(Rejects("{\"Profiles\":[{\"Name\":\"x\",\"Entries\":[{\"RecordPath\":\"../../etc/passwd\",\"Name\":\"a\",\"Quantity\":1}]}]}"), "profiles: an entry with a record path outside records/ is refused");
            require(Rejects("{\"Profiles\":[{\"Name\":\"x\",\"Entries\":[{\"RecordPath\":\"records/items/a.dbr\",\"Name\":\"a\",\"Quantity\":99999}]}]}"), "profiles: an implausible quantity is refused");
        }
        finally { try { Directory.Delete(tmp, true); } catch (IOException) { } }

        var texts = new[] { "Name one", new string('a', 100), "Objective one", "Name two", new string('b', 100), "Objective two" };
        var tasks = QuestDefinitionReader.SplitTasks(texts, 2);
        require(tasks.Count == 2 && tasks[0].Name == "Name one" && tasks[1].Name == "Name two", "quest definitions: task names are cut out of the text list");
        require(QuestDefinitionReader.SplitTasks(new[] { "Only" }, 3).Count == 3, "quest definitions: missing texts give placeholder tasks");
    }
}

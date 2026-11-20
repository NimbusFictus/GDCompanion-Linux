using System.Text;

namespace GrimDawnCompanion.Core;

public enum QuestKind { Main, Side, Bounty, Other }

public sealed record QuestDefinition(uint Id, string Path, string Source, QuestKind Kind, string Region, string Title, IReadOnlyList<string> Texts)
{
    /// <summary>Names of the tasks. The quest file keeps the texts of all tasks in one list (name, description, objectives); with the number of tasks known from the save the list is cut up again.</summary>
    public IReadOnlyList<TaskText> SplitTasks(int taskCount) => QuestDefinitionReader.SplitTasks(Texts, taskCount);
}

public sealed record TaskText(string Name, string Description);

/// <summary>Reads the quest definitions (Quests.arc of the base game and every expansion). Format QST2: the quest id is the u32 at byte 12, texts are length-prefixed strings after "enUS".</summary>
public static class QuestDefinitionReader
{
    private static readonly (string Source, string Relative)[] Archives =
    {
        ("Base Game", "resources/Quests.arc"),
        ("Ashes of Malmouth", "gdx1/resources/Quests.arc"),
        ("Forgotten Gods", "gdx2/resources/Quests.arc"),
        ("Fangs of Asterkarn", "gdx3/resources/Quests.arc"),
    };

    public static IReadOnlyList<QuestDefinition> Build(string gameRoot)
    {
        var result = new List<QuestDefinition>();
        foreach (var (source, relative) in Archives)
        {
            var path = System.IO.Path.Combine(gameRoot, relative.Replace('/', System.IO.Path.DirectorySeparatorChar));
            if (!File.Exists(path)) continue;
            foreach (var (name, data) in ArcReader.ReadEntries(path, n => n.EndsWith(".qst", StringComparison.OrdinalIgnoreCase)))
            {
                var definition = Parse(name, source, data);
                if (definition is not null) result.Add(definition);
            }
        }
        return result;
    }

    public static QuestDefinition? Parse(string entryName, string source, byte[] data)
    {
        if (data.Length < 16 || data[0] != (byte)'Q' || data[1] != (byte)'S' || data[2] != (byte)'T' || data[3] != (byte)'2') return null;
        var id = BitConverter.ToUInt32(data, 12);
        var strings = ReadStrings(data);
        var language = strings.IndexOf("enUS");
        if (language < 0 || language + 2 >= strings.Count) return null;
        var fileName = System.IO.Path.GetFileName(entryName.Replace('\\', '/'));
        var kind = fileName.StartsWith("mq", StringComparison.OrdinalIgnoreCase) ? QuestKind.Main
            : fileName.StartsWith("sq", StringComparison.OrdinalIgnoreCase) ? QuestKind.Side
            : fileName.StartsWith("bq", StringComparison.OrdinalIgnoreCase) ? QuestKind.Bounty : QuestKind.Other;
        return new QuestDefinition(id, entryName.Replace('\\', '/'), source, kind, strings[language + 1], strings[language + 2], strings.Skip(language + 3).ToArray());
    }

    /// <summary>Length-prefixed printable strings (u32 length, then the text); anything else is skipped byte by byte.</summary>
    private static List<string> ReadStrings(byte[] data)
    {
        var result = new List<string>();
        var i = 0;
        while (i + 4 <= data.Length)
        {
            var length = BitConverter.ToUInt32(data, i);
            if (length is >= 1 and <= 3000 && i + 4 + length <= data.Length && TryText(data, i + 4, (int)length, out var text)) { result.Add(text); i += 4 + (int)length; }
            else i++;
        }
        return result;
    }

    private static bool TryText(byte[] data, int start, int length, out string text)
    {
        text = "";
        try
        {
            var value = new UTF8Encoding(false, true).GetString(data, start, length);
            foreach (var c in value) if (char.IsControl(c) && c is not ('\n' or '\r' or '\t')) return false;
            text = value;
            return true;
        }
        catch (ArgumentException) { return false; }
    }

    public static IReadOnlyList<TaskText> SplitTasks(IReadOnlyList<string> texts, int taskCount)
    {
        var tasks = new List<TaskText>();
        if (taskCount <= 0) return tasks;
        // a task starts with a short name that is followed by its (long) description
        var starts = new List<int>();
        for (var i = 0; i + 1 < texts.Count; i++)
            if (texts[i].Length < 80 && texts[i + 1].Length >= 80 && (starts.Count == 0 || i > starts[^1] + 1)) starts.Add(i);
        if (starts.Count == taskCount)
        {
            foreach (var s in starts) tasks.Add(new TaskText(texts[s], texts[s + 1]));
            return tasks;
        }
        for (var t = 0; t < taskCount; t++)
        {   // fallback: three texts per task (name, description, objective) when the numbers fit
            var at = t * 3;
            tasks.Add(at < texts.Count ? new TaskText(texts[at], at + 1 < texts.Count ? texts[at + 1] : "") : new TaskText("Task " + (t + 1), ""));
        }
        return tasks;
    }
}

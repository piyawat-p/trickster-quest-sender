using System.IO;
using System.Text.Json;
using TricksterQuestSender.Core;

namespace QuestSenderWin;

public sealed class AppState
{
    public List<Preset> Tabs { get; set; } = new();
    public Guid? ActiveTabId { get; set; }
    public bool AlwaysOnTop { get; set; } = true;
    public bool ThirdFloorPresetAdded { get; set; }
}

/// <summary>Saves tabs to %APPDATA%\TricksterQuestSender\tabs.json (same JSON shape as the Mac app's presets).</summary>
internal static class Storage
{
    private static readonly string Folder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TricksterQuestSender");
    private static readonly string FilePath = Path.Combine(Folder, "tabs.json");

    public static AppState Load(out bool needsSave)
    {
        var state = LoadSaved();
        needsSave = false;
        foreach (var step in state.Tabs.SelectMany(tab => tab.Config.Steps).Where(step => step.Kind == StepKind.ClickNPC))
        {
            step.Kind = StepKind.ClickPoint;
            step.X = null;
            step.Y = null;
            needsSave = true;
        }
        if (state.ThirdFloorPresetAdded) return state;

        needsSave = true;
        const string name = "3rd Floor";
        if (!state.Tabs.Any(tab => string.Equals(tab.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            var tab = new Preset { Name = name, Config = QuestConfig.CreateThirdFloor(capturedNpc: true) };
            state.Tabs.Add(tab);
            if (state.Tabs.Count == 1) state.ActiveTabId = tab.Id;
        }
        state.ThirdFloorPresetAdded = true;
        return state;
    }

    private static AppState LoadSaved()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var state = JsonSerializer.Deserialize<AppState>(File.ReadAllText(FilePath), QuestJson.Options);
                if (state is { Tabs.Count: > 0 }) return state;
            }
        }
        catch
        {
            // Broken file: start fresh rather than crash. (The old file is kept as tabs.json.bak below.)
            try { File.Copy(FilePath, FilePath + ".bak", overwrite: true); } catch { }
        }
        return new AppState();
    }

    public static string Serialize(AppState state) => JsonSerializer.Serialize(state, QuestJson.Options);

    public static void Save(string json)
    {
        Directory.CreateDirectory(Folder);
        string tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, json);
        File.Move(tmp, FilePath, overwrite: true);
    }
}

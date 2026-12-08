using System.Reflection;
using System.Text.Json;

namespace TricksterQuestSender.Core;

/// <summary>One dialog page of a starting snapshot: its "[1]" line and how the page looked.</summary>
public sealed class BaselinePage
{
    public string Text { get; set; } = "";
    /// <summary>Page fingerprint (ImageFingerprint, base64).</summary>
    public string Hash { get; set; } = "";
    [System.Text.Json.Serialization.JsonIgnore]
    public byte[]? HashBytes => TryDecode(Hash);

    private static byte[]? TryDecode(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        try { return Convert.FromBase64String(s.Trim()); } catch (FormatException) { return null; }
    }
}

/// <summary>Every page of one NPC's turn-in dialog, captured once on a developer machine.</summary>
public sealed class BaselineSet
{
    public string Npc { get; set; } = "";
    /// <summary>Tower floor it was captured on (only for reference; each tab sets its own floor).</summary>
    public int Floor { get; set; }
    public string Screen { get; set; } = "";
    public double Scale { get; set; } = 1;
    public string CapturedAt { get; set; } = "";
    public string AppVersion { get; set; } = "";
    public List<BaselinePage> Pages { get; set; } = new();
}

public sealed class BaselineFile
{
    public int Version { get; set; } = 1;
    public List<BaselineSet> Sets { get; set; } = new();
}

/// <summary>
/// Starting snapshots of the quest dialog ("ภาพตั้งต้น"). Used by tabs that have no recording of their
/// own: they identify pages by these pictures. Built-in ones ship inside the app (Baselines/*.json,
/// embedded); a developer can also drop files into a local folder to try them before shipping.
/// </summary>
public static class Baselines
{
    private static readonly JsonSerializerOptions Json = new(QuestJson.Options) { WriteIndented = true };

    /// <summary>Snapshots shipped with the app.</summary>
    public static IReadOnlyList<BaselineSet> BuiltIn { get; } = LoadEmbedded();

    public static BaselineFile? Parse(string json)
    {
        try { return JsonSerializer.Deserialize<BaselineFile>(json, Json); }
        catch (JsonException) { return null; }
    }

    public static string Serialize(BaselineFile file) => JsonSerializer.Serialize(file, Json);

    /// <summary>All sets in *.json files of a folder and its subfolders (missing folder or bad files are skipped).</summary>
    public static List<BaselineSet> LoadFolder(string folder)
    {
        var sets = new List<BaselineSet>();
        if (!Directory.Exists(folder)) return sets;
        foreach (var path in Directory.EnumerateFiles(folder, "*.json", SearchOption.AllDirectories))
        {
            try
            {
                if (Parse(File.ReadAllText(path)) is { } f) sets.AddRange(Usable(f.Sets));
            }
            catch (IOException) { }
        }
        return sets;
    }

    private static List<BaselineSet> LoadEmbedded()
    {
        var sets = new List<BaselineSet>();
        var asm = typeof(Baselines).Assembly;
        foreach (var name in asm.GetManifestResourceNames().Where(n => n.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                                                                      && n.Contains(".Baselines.")))
        {
            using var stream = asm.GetManifestResourceStream(name);
            if (stream is null) continue;
            using var reader = new StreamReader(stream);
            if (Parse(reader.ReadToEnd()) is { } f) sets.AddRange(Usable(f.Sets));
        }
        return sets;
    }

    private static IEnumerable<BaselineSet> Usable(IEnumerable<BaselineSet> sets) =>
        sets.Where(s => s.Pages.Count > 0 && s.Pages.All(p => p.HashBytes is not null));

    /// <summary>
    /// Builds a snapshot set from a recorded round: one page per option-key press that had a picture.
    /// </summary>
    public static BaselineSet FromRecording(IReadOnlyList<RecordedAction> actions, string screen, double scale,
                                            string appVersion, DateTime capturedAt)
    {
        var steps = RecordingAnalyzer.MakeSteps(actions, scale);
        var npc = steps.FirstOrDefault(s => s.Kind == StepKind.ClickNPC);
        var set = new BaselineSet
        {
            Screen = screen,
            Scale = scale,
            AppVersion = appVersion,
            CapturedAt = capturedAt.ToString("yyyy-MM-dd HH:mm:ss"),
        };
        foreach (var a in actions)
        {
            if (a.Kind != RecordedActionKind.Key || a.PageHash is null) continue;
            if (set.Floor == 0 && TextMatching.FindFloor(a.Hits) is { } f) set.Floor = f;
            var option = TextMatching.FindDialogOption(a.Key, a.Hits);
            set.Pages.Add(new BaselinePage { Text = option?.Text ?? "", Hash = Convert.ToBase64String(a.PageHash) });
        }
        // The NPC the round was played with: the name label that was clicked, if it was read.
        set.Npc = npc?.NpcNames.LastOrDefault() ?? "";
        return set;
    }

    /// <summary>
    /// The set whose first page looks like <paramref name="look"/> (the dialog's first page on screen),
    /// or null when none is close enough.
    /// </summary>
    public static BaselineSet? MatchFirstPage(IEnumerable<BaselineSet> sets, byte[] look) =>
        sets.Select(s => (Set: s, Distance: s.Pages[0].HashBytes is { } h ? ImageFingerprint.Distance(look, h) : 1.0))
            .Where(x => x.Distance <= ImageFingerprint.MatchThreshold)
            .OrderBy(x => x.Distance)
            .Select(x => x.Set)
            .FirstOrDefault();
}

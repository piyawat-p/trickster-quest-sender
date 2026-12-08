using System.Text.RegularExpressions;

namespace TricksterQuestSender.Core;

public static class AccessibleQuestDialog
{
    private static readonly Regex Choice = new(@"^\s*\[\s*([1-9])\s*\]", RegexOptions.CultureInvariant);
    private static readonly string[] NpcNames = QuestStep.DefaultNpcNames.Split(", ");

    public readonly record struct Control(string Name, bool IsButton, bool Enabled, bool Visible);

    /// <summary>Builds a snapshot from controls inside the game's dialog, in accessibility tree order.</summary>
    public static BrowserDialog Read(Guid session, bool focused, bool dialogOpen, IEnumerable<Control> controls)
    {
        if (!dialogOpen) return new(session, true, focused, false, "", "", []);

        var choices = new List<string>();
        var lines = new List<string>();
        string npc = "", option = "";
        int enabledOnes = 0;
        foreach (var control in controls)
        {
            var name = control.Name.Trim();
            if (!control.Visible || name.Length == 0) continue;
            lines.Add(name);
            if (NpcNames.Contains(name, StringComparer.OrdinalIgnoreCase)) npc = name;
            if (!control.IsButton) continue;
            var match = Choice.Match(name);
            if (!match.Success) continue;
            choices.Add(TextMatching.Normalize(name));
            if (control.Enabled && match.Groups[1].Value == "1")
            {
                enabledOnes++;
                option = name;
            }
        }

        // Dialog body text can be animated. Use the ordered choices as the page identity.
        string signature = string.Join("\n", choices.Prepend(TextMatching.Normalize(npc)));
        return new(session, true, focused, true, signature, enabledOnes == 1 ? option : "", lines.Prepend(npc).ToArray());
    }

    public static bool IsOptionOne(string value)
    {
        var match = Choice.Match(value);
        return match.Success && match.Groups[1].Value == "1";
    }
}

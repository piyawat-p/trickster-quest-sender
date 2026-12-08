namespace TricksterQuestSender.Core;

/// <summary>The currently visible NPC dialog from the paired browser tab.</summary>
public sealed record BrowserDialog(Guid Session, bool Active, bool Focused, bool Open, string Signature, string Option, string[] Lines);

namespace Minerva;

/// <summary>Display preferences the arena and ported modules read.</summary>
[ConfigDisplay(Name = "Arena display")]
public sealed class BossModuleConfig : ConfigNode
{
    /// <summary>On by default: a label on a bright AOE is unreadable without an outline.</summary>
    [PropertyDisplay("Outline arena text")]
    public bool ShowOutlinesAndShadows = true;
}

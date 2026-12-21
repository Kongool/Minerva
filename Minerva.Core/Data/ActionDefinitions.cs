namespace Minerva;

/// <summary>
/// Action ids boss modules name directly, mirroring BossmodReborn's <c>ActionDefinitions</c>. Minerva presses no
/// buttons: an id on <see cref="AIHints.ActionsToExecute"/> is a fact for the rotation plugin.
/// </summary>
public static class ActionDefinitions
{
    /// <summary>Arm's Length — knockback immunity, role action.</summary>
    public static readonly ActionID Armslength = new(ActionType.Spell, 7548u);

    /// <summary>Surecast — knockback immunity, the caster's equivalent.</summary>
    public static readonly ActionID Surecast = new(ActionType.Spell, 7559u);

    public static readonly ActionID IDSprint = new(ActionType.Spell, 3u);

    /// <summary>Pilgrim's Potion, used by the Occult Crescent auto-potion module.</summary>
    public static readonly ActionID IDPotionPilgrim = new(ActionType.Item, 47102u);
}

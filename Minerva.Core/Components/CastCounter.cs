namespace Minerva.Components;

/// <summary>
/// Counts resolved casts of a watched action.
/// Ported from BossmodReborn (BSD-3; see THIRD-PARTY-NOTICES.txt).
/// </summary>
public class CastCounter(ModuleBase module, uint aid) : ModuleComponent(module)
{
    public readonly uint WatchedAction = aid;

    public override void OnEventCast(Actor caster, ActorCastEvent spell)
    {
        if (spell.Action.ID == this.WatchedAction)
            ++this.NumCasts;
    }
}

/// <summary>Like <see cref="CastCounter"/> but counts any of several actions.</summary>
public class CastCounterMulti(ModuleBase module, uint[] aids) : ModuleComponent(module)
{
    public readonly uint[] WatchedActions = aids;

    public override void OnEventCast(Actor caster, ActorCastEvent spell)
    {
        var id = spell.Action.ID;
        for (var i = 0; i < this.WatchedActions.Length; ++i)
        {
            if (id == this.WatchedActions[i])
            {
                ++this.NumCasts;
                return;
            }
        }
    }
}

/// <summary>
/// Casts this module has looked at and decided need no zone drawn, so the replay validator does not list them
/// as uncovered. <paramref name="why"/> is not used at runtime.
/// </summary>
public class IgnoredCasts(ModuleBase module, uint[] aids, string why) : CastCounterMulti(module, aids)
{
    public readonly string Why = why;
}

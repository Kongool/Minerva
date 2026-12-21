namespace Minerva;

/// <summary>
/// What the walk back to uptime aims at. Whether a target stands on the player's own floor needs the game's
/// collision and is handed in as <c>reachable</c>.
/// </summary>
public static class UptimeTargeting
{
    /// <summary>
    /// The enemy to regain uptime on, before the in-the-fight leash is applied, or null for none.
    /// <paramref name="prioritised"/> and <paramref name="engaged"/> are only called when their turn comes: each
    /// remembers its pick to break ties next frame.
    /// </summary>
    public static Actor? Choose(
        AIHints hints,
        Actor? ownTarget,
        Actor? primary,
        bool hasModule,
        bool followOwnTarget,
        Func<Actor?> prioritised,
        Func<Actor, bool> reachable,
        Func<Actor?> engaged)
        => hints.ForcedTarget is { IsDeadOrDestroyed: false } forced ? forced
            : prioritised()
            // The rotation's target, ahead of the boss: when Daedalus retargets onto an add, uptime is on the add.
            ?? (followOwnTarget && IsHostile(ownTarget) && !hints.IsForbiddenTarget(ownTarget!) && reachable(ownTarget!) ? ownTarget
            : primary is { IsDeadOrDestroyed: false } boss && !hints.IsForbiddenTarget(boss) ? boss
            : IsHostile(ownTarget) ? ownTarget
            // Trash, with nothing targeted: follow whatever is already fighting us, as BossmodReborn's AI does.
            : !hasModule ? engaged()
            : null);

    /// <summary>How far a character follows an open-field boss it was already fighting.</summary>
    public const float FollowLeash = 60f;

    /// <summary>
    /// Leash for a fight with no floor: longer for an open-field boss the character was already fighting, since the
    /// boss moves (Frostmane's Head Down carries it 26y).
    /// </summary>
    public static float LeashFor(float plain, bool followedOpenFieldBoss)
        => followedOpenFieldBoss ? MathF.Max(plain, FollowLeash) : plain;

    /// <summary>
    /// Whether the walk to uptime runs at all, or the character only dodges. Melee and tanks always walk. The ranged
    /// band does not when alone or in a solo duty: the mob follows the caster and each step cuts its cast (The
    /// Resonant). Trust and Duty Support NPCs count as a group.
    /// </summary>
    public static bool Walks(Role role, bool soloDuty, int groupMembers)
        => role is Role.Tank or Role.Melee || !soloDuty && groupMembers > 0;

    /// <summary>
    /// A ranged band with no floor, for a solo duty a quest battle script is playing: the character walks in until the
    /// target is in reach and never backs away, since a script has to reach its mobs. Melee and tanks keep their band.
    /// </summary>
    public static RangeBand ApproachOnly(RangeBand band, Role role, bool questSolo)
        => questSolo && role is not (Role.Tank or Role.Melee) ? band with { Min = 0f } : band;

    /// <summary>
    /// The role uptime is judged by while a role-play kit plays the fight: its reach, not the job underneath (Hien's
    /// kit is melee whatever job you queued as). <paramref name="kitRange"/> 0 is no kit.
    /// </summary>
    public static Role KitRole(Role jobRole, float kitRange)
        => kitRange <= 0f ? jobRole : kitRange <= 5f ? Role.Melee : Role.Ranged;

    /// <summary>
    /// The side worth walking to for a positional: none while the enemy is attacking you, since it turns to face you
    /// and the walk never ends (The Will of the Moon: a ninja circling Sadu).
    /// </summary>
    public static Positional PositionalWorthWalking(Positional wanted, Actor target, ulong self)
        => target.TargetID == self ? Positional.Any : wanted;

    /// <summary>
    /// The side a role stands on: melee and tanks take the box's setting (or a rotation's request); everyone else keeps
    /// out of the boss's front, where every frontal cone lands (Eale's Arresting Gaze). Only for a
    /// <paramref name="boss"/>: a caster sent to the flank of corridor trash walks into the wall (Holminster).
    /// </summary>
    public static Positional SideFor(Role role, Positional wanted, bool boss)
        => role is Role.Tank or Role.Melee ? wanted : boss ? Positional.Flank | Positional.Rear : Positional.Any;

    /// <summary>
    /// Whether this character has to start the fight itself: a boss module's target that nothing is fighting yet, with
    /// no other player in the party (Trust and Duty Support NPCs wait for you to pull).
    /// <paramref name="scriptedAndIdle"/>: a solo duty's script named a target already in combat while this character
    /// is not (Spearheading Initiatives).
    /// </summary>
    public static bool Pulls(bool hasModule, bool targetInCombat, int otherPlayers, bool scriptedAndIdle = false)
        => hasModule && (!targetInCombat || scriptedAndIdle) && otherPlayers == 0;

    /// <summary>How near an object to interact with the walk ends, past its hitbox, in yalms: inside the game's interact range.</summary>
    public const float InteractReach = 2f;

    /// <summary>
    /// The walk to an object the fight needs clicked (<see cref="AIHints.InteractWithTarget"/>), or null for none. It
    /// replaces uptime while it lasts. Not in a solo duty. Targetability is not asked: an Empty Vessel spawns untargetable.
    /// </summary>
    public static UptimeGoal? InteractGoal(Actor? target, bool soloDuty)
        => soloDuty || target is not { IsDestroyed: false } t ? null : new UptimeGoal(t.Position, default, t.HitboxRadius + InteractReach);

    /// <summary>
    /// The point on <paramref name="target"/>'s hitbox edge nearest <paramref name="from"/>, or null when that edge is
    /// within a yalm. The edge, since a huge boss's centre often hangs over the void (Shinryu is R22).
    /// </summary>
    public static WPos? HitboxEdge(WPos from, Actor target)
    {
        var to = target.Position - from;
        var reach = MathF.Max(to.Length() - target.HitboxRadius, 0f);
        return reach < 1f ? null : from + (to.Normalized() * reach);
    }

    private static bool IsHostile(Actor? a) => a is { IsDeadOrDestroyed: false, Type: ActorType.Enemy or ActorType.Part, IsAlly: false };
}

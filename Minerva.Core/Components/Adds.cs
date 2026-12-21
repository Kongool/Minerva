namespace Minerva.Components;

/// <summary>
/// Draws the adds of a given OID, exposes them via <see cref="ActiveActors"/>, and ranks them for targeting. Ported from
/// BossmodReborn's Adds (BSD-3; see THIRD-PARTY-NOTICES.txt).
/// </summary>
public class Adds(ModuleBase module, uint oid, int priority = 0, bool forbidDots = false) : ModuleComponent(module)
{
    /// <summary>Named <c>AddOID</c>, not <c>OID</c>: an inherited <c>OID</c> member would shadow every module's <c>OID</c> enum.</summary>
    public readonly uint AddOID = oid;
    public readonly int Priority = priority;
    public readonly bool ForbidDots = forbidDots;

    /// <summary>Every tracked add, alive or not.</summary>
    public List<Actor> Actors => this.Module.Enemies(this.AddOID);

    public List<Actor> ActiveActors
    {
        get
        {
            var result = new List<Actor>();
            foreach (var a in this.Module.Enemies(this.AddOID))
                if (a.IsTargetable && !a.IsDeadOrDestroyed)
                    result.Add(a);
            return result;
        }
    }

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
        => hints.PrioritizeTargetsByOIDAndForbidDOTs(this.AddOID, this.Priority, this.ForbidDots);

    public override void DrawArenaForeground(int pcSlot, Actor pc)
    {
        foreach (var a in this.Module.Enemies(this.AddOID))
            if (!a.IsDeadOrDestroyed)
                this.Arena.ActorMarker(a.Position, a.Rotation, a.HitboxRadius, Colors.Enemy);
    }
}

/// <summary>Adds that shouldn't be targeted but should still be drawn.</summary>
public class AddsPointless(ModuleBase module, uint oid) : Adds(module, oid)
{
    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        foreach (var a in this.Actors)
            hints.SetPriority(a, AIHints.Enemy.PriorityPointless);
    }
}

/// <summary>Draws adds of several OIDs when distinguishing them isn't useful. Ported from BossmodReborn (BSD-3).</summary>
public class AddsMulti(ModuleBase module, uint[] oids, int priority = 0) : ModuleComponent(module)
{
    public readonly uint[] OIDs = oids;
    public readonly int Priority = priority;

    public List<Actor> ActiveActors
    {
        get
        {
            var result = new List<Actor>();
            foreach (var id in this.OIDs)
                foreach (var a in this.Module.Enemies(id))
                    if (a.IsTargetable && !a.IsDeadOrDestroyed)
                        result.Add(a);
            return result;
        }
    }

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        if (this.Priority != 0)
            hints.PrioritizeTargetsByOID(this.OIDs, this.Priority);
    }

    public override void DrawArenaForeground(int pcSlot, Actor pc)
    {
        foreach (var id in this.OIDs)
            foreach (var a in this.Module.Enemies(id))
                if (!a.IsDeadOrDestroyed)
                    this.Arena.ActorMarker(a.Position, a.Rotation, a.HitboxRadius, Colors.Enemy);
    }
}

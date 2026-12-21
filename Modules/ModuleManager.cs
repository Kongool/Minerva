using System;
using System.Collections.Generic;
using System.Reflection;
using Minerva;
using Minerva.GameSync;

namespace Minerva.Modules;

/// <summary>
/// Loads the registered module for a boss present in the current duty and drops it when the fight ends.
/// </summary>
public sealed class ModuleManager : IDisposable
{
    private readonly WorldState world;
    private readonly ModuleRegistry registry;
    private readonly ZoneModuleRegistry zoneRegistry;
    private uint zoneModuleCFC;   // the CFC the current zone module was built for
    private readonly Dictionary<uint, uint> questDuties;   // quest row -> its solo duty's CFC

    public ModuleBase? ActiveModule { get; private set; }
    public ModuleRegistry.Info? ActiveModuleInfo { get; private set; }
    public int RegisteredCount => this.registry.Count;

    /// <summary>
    /// The module for the zone itself, or null. It lives as long as the zone, alongside any boss module.
    /// </summary>
    public ZoneModule? ActiveZoneModule { get; private set; }

    public int RegisteredZoneCount => this.zoneRegistry.Count;

    /// <summary>All registered modules, grouped by duty (CFC id).</summary>
    public IReadOnlyDictionary<uint, List<ModuleRegistry.Info>> ModulesByCFC => this.registry.ByCFC;

    /// <summary>
    /// Whether a zone or boss module covers this quest's solo duty. Takes the quest's row id or its short id
    /// (row minus 65536).
    /// </summary>
    public bool CoversQuestBattle(uint questId)
    {
        var row = questId < 0x10000 ? questId + 0x10000 : questId;
        return this.questDuties.TryGetValue(row, out var cfc)
               && (this.zoneRegistry.For(cfc) != null || this.registry.ByCFC.ContainsKey(cfc));
    }

    public ModuleManager(WorldState world)
    {
        InstallBrokenComponentReporter();
        this.world = world;
        // quest modules are keyed on their quest id; the game data says which duty that is
        var questDuties = this.questDuties = GameData.QuestBattleDuties();
        this.registry = ModuleRegistry.Build(quest => questDuties.TryGetValue(quest, out var cfc) ? cfc : 0u, Assembly.GetExecutingAssembly(), typeof(ModuleRegistry).Assembly);
        this.zoneRegistry = ZoneModuleRegistry.Build(Assembly.GetExecutingAssembly(), typeof(ModuleRegistry).Assembly);
        Service.Log.Information($"Minerva: {this.registry.Count} module(s) and {this.zoneRegistry.Count} zone module(s) registered; {questDuties.Count} quest battle(s) mapped to duties.");
        foreach (var c in this.zoneRegistry.Collisions)
            Service.Log.Warning($"Minerva: zone module collision — {c}");
    }

    public void Update()
    {
        this.UpdateZoneModule();

        // A killed boss's corpse lingers undestroyed, so death is checked separately. A module with its own end runs until it.
        if (this.ActiveModule is { } active && ModuleLifetime.Ended(active.Finished,
                ModuleLifetime.LeftDuty(this.activeCFC, this.activeZone, this.world.CurrentCFCID, this.world.CurrentZone), active.HasOwnEnd,
                active.PrimaryActor.IsDestroyed, this.EncounterOver()))
        {
            this.ActiveModule.Dispose();
            this.ActiveModule = null;
            this.ActiveModuleInfo = null;
        }

        // A boss the whole zone can see (ModuleLifetime.InReach) is only this player's while they are near it.
        if (this.ActiveModule is { } loaded && this.ActiveModuleInfo is { } loadedInfo && this.LocalPlayer() is { } me
            && !ModuleLifetime.InReach(loadedInfo.Attr.Group, loaded.PrimaryActor.Position, me.Position, ModuleLifetime.LetGoYalms))
        {
            Service.Log.Information($"Minerva: dropped module {loaded.GetType().Name}: its boss is {(loaded.PrimaryActor.Position - me.Position).Length():F0}y away.");
            loaded.Dispose();
            this.ActiveModule = null;
            this.ActiveModuleInfo = null;
        }

        // also over a module still running past its boss, and outside any duty (duty 0 holds hunt marks and FATEs)
        if (this.ActiveModule is not { } running
                || ModuleLifetime.MayGiveWay(running.HasOwnEnd, running.PrimaryActor.IsDead, running.PrimaryActor.IsDestroyed))
            this.TryActivate();

        this.ActiveModule?.Update();
    }

    /// <summary>
    /// Rebuilds the zone module only when the CFC changes.
    /// </summary>
    private void UpdateZoneModule()
    {
        var cfc = this.world.CurrentCFCID;
        if (cfc == this.zoneModuleCFC)
        {
            this.ActiveZoneModule?.Update();
            return;
        }

        this.ActiveZoneModule?.Dispose();
        this.ActiveZoneModule = null;
        this.zoneModuleCFC = cfc;

        if (cfc == 0)
            return;

        try
        {
            this.ActiveZoneModule = this.zoneRegistry.Create(this.world, cfc);
            if (this.ActiveZoneModule != null)
                Service.Log.Information($"Minerva: activated zone module {this.ActiveZoneModule.GetType().Name} for CFC {cfc}.");
        }
        catch (Exception ex)
        {
            // a zone module that throws on construction must not take the zone change with it
            Service.Log.Error(ex, $"Minerva: zone module for CFC {cfc} failed to construct.");
            this.ActiveZoneModule = null;
        }
    }

    // where the active module was loaded, for ModuleLifetime.LeftDuty
    private uint activeCFC;
    private uint activeZone;

    private void TryActivate()
    {
        // non-null only for a module running past its boss: it gives way to a live boss other than its own
        var outgoing = this.ActiveModule;
        var candidates = this.registry.ForDuty(this.world.CurrentCFCID);
        var player = this.LocalPlayer()?.Position;
        for (var i = 0; i < candidates.Count; ++i)
        {
            var info = candidates[i];
            foreach (var actor in this.world.Actors)
            {
                // never re-activate on the corpse of a fight that just ended
                if (actor.OID == info.PrimaryActorOID && !actor.IsDestroyed && !(info.Attr.PrimaryActorDeathEndsEncounter && actor.IsDead)
                    && (outgoing == null || (!actor.IsDead && actor.InstanceID != outgoing.PrimaryActor.InstanceID))
                    && ModuleLifetime.InReach(info.Attr.Group, actor.Position, player, ModuleLifetime.ReachYalms))
                {
                    if (outgoing != null)
                    {
                        Service.Log.Information($"Minerva: {outgoing.GetType().Name} gives way to {info.ModuleType.Name} for boss {actor.Name}.");
                        outgoing.Dispose();
                    }

                    this.ActiveModule = info.Create(this.world, actor);
                    this.ActiveModuleInfo = info;
                    this.activeCFC = this.world.CurrentCFCID;
                    this.activeZone = this.world.CurrentZone;
                    Service.Log.Information($"Minerva: activated module {info.ModuleType.Name} for boss {actor.Name}.");
                    return;
                }
            }
        }
    }

    private static void InstallBrokenComponentReporter()
        => ModuleBase.BrokenComponentReporter ??= (module, component, ex) =>
            Service.Log.Error(ex, $"Minerva: {module.GetType().Name}.{component.GetType().Name} threw building AI hints; that component is off for the rest of the encounter, the rest keep running.");

    /// <summary>
    /// True only where the primary actor's death ends the fight: a multi-form boss dies and is replaced.
    /// </summary>
    private bool EncounterOver()
        => this.ActiveModuleInfo?.Attr.PrimaryActorDeathEndsEncounter == true && this.ActiveModule!.PrimaryActor.IsDead;

    /// <summary>The local player's actor (object-table slot 0), or null.</summary>
    public Actor? LocalPlayer()
    {
        var id = Service.ObjectTable[0]?.GameObjectId ?? 0;
        return id != 0 ? this.world.Actors.Find(id) : null;
    }

    public void Dispose()
    {
        this.ActiveModule?.Dispose();
        this.ActiveModule = null;
        this.ActiveModuleInfo = null;
        this.ActiveZoneModule?.Dispose();
        this.ActiveZoneModule = null;
    }
}

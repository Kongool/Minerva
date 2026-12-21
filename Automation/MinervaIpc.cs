using System;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;

namespace Minerva.Automation;

/// <summary>
/// Minerva's provider-side IPC: what other plugins may read out of the active boss module. Shared-data flags for
/// the per-frame reads, call gates for everything else. The main consumer is a rotation plugin (Daedalus).
/// </summary>
internal sealed class MinervaIpc : IDisposable
{
    /// <summary>Shared-data tag: <c>flag[0]</c> is true while any action would punish.</summary>
    public const string MustNotActTag = "minerva.MustNotAct";

    /// <summary>Shared-data tag: <c>flag[0]</c> is true while movement would punish.</summary>
    public const string MustNotMoveTag = "minerva.MustNotMove";

    /// <summary>
    /// Shared-data tag: <c>flag[0]</c> is true while a gaze constrains facing. A rotation should hold: acting turns
    /// the character toward its target.
    /// </summary>
    public const string MustNotTurnTag = "minerva.MustNotTurn";

    private readonly AIManager ai;
    private readonly bool[] mustNotAct;
    private readonly bool[] mustNotMove;
    private readonly bool[] mustNotTurn;

    private readonly ICallGateProvider<bool> isConnected;
    private readonly ICallGateProvider<uint, bool> coversQuestBattle;
    private readonly ICallGateProvider<bool> mustNotActGate;
    private readonly ICallGateProvider<bool> mustNotMoveGate;
    private readonly ICallGateProvider<string> activeModule;
    private readonly ICallGateProvider<bool> bossEngaged;
    private readonly ICallGateProvider<bool> mustNotTurnGate;
    private readonly ICallGateProvider<bool> isSteering;
    private readonly ICallGateProvider<float> safeFacingGate;
    private readonly ICallGateProvider<float> secondsUntilMustNotAct;
    private readonly ICallGateProvider<float> secondsUntilMustNotMove;
    private readonly ICallGateProvider<float> secondsUntilGaze;
    private readonly ICallGateProvider<float> maxCastTime;
    private readonly ICallGateProvider<System.Numerics.Vector3, bool> isPositionSafe;
    private readonly ICallGateProvider<System.Numerics.Vector3, System.Numerics.Vector3, bool> isDashSafe;
    private readonly ICallGateProvider<float> secondsUntilRaidwide;
    private readonly ICallGateProvider<uint> nextRaidwideActionId;
    private readonly ICallGateProvider<float> secondsUntilTankbuster;
    private readonly ICallGateProvider<float> secondsUntilInvulnerability;
    private readonly ICallGateProvider<float> secondsUntilTankbusterOnMe;
    private readonly ICallGateProvider<bool> tankCooldownsOnCall;
    private readonly ICallGateProvider<float> secondsUntilSharedDamage;
    private readonly ICallGateProvider<uint> nextTankbusterTargets;
    private readonly ICallGateProvider<ulong> tankSwapCurrentTank;
    private readonly ICallGateProvider<float> secondsUntilTankSwap;
    private readonly ICallGateProvider<ulong[]> priorityTargets;
    private readonly ICallGateProvider<ulong[]> forbiddenTargets;
    private readonly ICallGateProvider<ulong[]> deprioritizedTargets;
    private readonly ICallGateProvider<ulong> forcedTarget;
    private readonly ICallGateProvider<ulong> interactTarget;
    private readonly ICallGateProvider<bool> wantSprint;
    private readonly ICallGateProvider<(uint, ulong, float, System.Numerics.Vector3, float)[]> roleplayActions;
    private readonly ICallGateProvider<ulong> pullTarget;
    private readonly ICallGateProvider<ulong[]> targetsToInterrupt;
    private readonly ICallGateProvider<ulong[]> targetsToStun;
    private readonly ICallGateProvider<ulong, int> pendingHPDifference;
    private readonly ICallGateProvider<ulong, int> pendingHPRaw;
    private readonly ICallGateProvider<ulong, uint[]> pendingStatuses;
    private readonly ICallGateProvider<int[]> partyPendingHP;
    private readonly ICallGateProvider<int[]> cleanseTargets;
    private readonly ICallGateProvider<ulong, bool> cleansePending;
    private readonly ICallGateProvider<int, double, bool> requestPositional;
    private readonly ICallGateProvider<double, bool> requestHold;
    private readonly ICallGateProvider<System.Numerics.Vector3, float, double, bool> requestStandNear;
    private readonly ICallGateProvider<string[]> listPresets;
    private readonly ICallGateProvider<string> activePreset;
    private readonly ICallGateProvider<string, string, bool> applyPreset;
    private readonly ICallGateProvider<string, bool> releasePreset;
    private readonly ICallGateProvider<string, bool, bool> setAutoDodge;
    private readonly ICallGateProvider<bool> isAutoDodgeEnabled;

    public MinervaIpc(IDalamudPluginInterface pi, AIManager ai, Modules.ModuleManager modules, DodgePresets presets)
    {
        this.ai = ai;

        this.mustNotAct = pi.GetOrCreateData<bool[]>(MustNotActTag, () => [false]);
        this.mustNotMove = pi.GetOrCreateData<bool[]>(MustNotMoveTag, () => [false]);
        this.mustNotTurn = pi.GetOrCreateData<bool[]>(MustNotTurnTag, () => [false]);

        this.isConnected = pi.GetIpcProvider<bool>("Minerva.IsConnected");
        this.isConnected.RegisterFunc(() => true);

        // A quest runner asks this before a solo duty: a module here means the fight can be left to Minerva.
        this.coversQuestBattle = pi.GetIpcProvider<uint, bool>("Minerva.CoversQuestBattle");
        this.coversQuestBattle.RegisterFunc(quest => modules.CoversQuestBattle(quest));

        this.mustNotActGate = pi.GetIpcProvider<bool>("Minerva.MustNotAct");
        this.mustNotActGate.RegisterFunc(() => this.ai.MustNotAct);

        this.mustNotMoveGate = pi.GetIpcProvider<bool>("Minerva.MustNotMove");
        this.mustNotMoveGate.RegisterFunc(() => this.ai.MustNotMove);

        this.activeModule = pi.GetIpcProvider<string>("Minerva.ActiveModule");
        this.activeModule.RegisterFunc(() => modules.ActiveModule?.GetType().Name ?? string.Empty);

        // A module is up from the moment its boss exists. Whether the boss is fighting tells a duty runner the
        // encounter from a trash pack pulled near it (The Ghimlyt Dark's second boss).
        this.bossEngaged = pi.GetIpcProvider<bool>("Minerva.BossEngaged");
        this.bossEngaged.RegisterFunc(() => modules.ActiveModule?.PrimaryActor.InCombat ?? false);

        this.mustNotTurnGate = pi.GetIpcProvider<bool>("Minerva.MustNotTurn");
        this.mustNotTurnGate.RegisterFunc(() => this.ai.FacingConstrained);

        // Whether Minerva's steering is moving the character this frame: a rotation yields its positional hops to it.
        this.isSteering = pi.GetIpcProvider<bool>("Minerva.IsSteering");
        this.isSteering.RegisterFunc(() => this.ai.Movement is Minerva.Automation.MovementController { Steering: true });

        // radians in the game's own convention; NaN when nothing constrains facing
        this.safeFacingGate = pi.GetIpcProvider<float>("Minerva.SafeFacing");
        this.safeFacingGate.RegisterFunc(() => this.ai.SafeFacing?.Rad ?? float.NaN);

        // Lead time: a rotation reading only the present-tense flags has already committed a hardcast that resolves
        // inside the mechanic. Call gates, since a rotation asks at GCD boundaries, not every frame.
        this.secondsUntilMustNotAct = pi.GetIpcProvider<float>("Minerva.SecondsUntilMustNotAct");
        this.secondsUntilMustNotAct.RegisterFunc(() => this.ai.SecondsUntilMustNotAct);

        this.secondsUntilMustNotMove = pi.GetIpcProvider<float>("Minerva.SecondsUntilMustNotMove");
        this.secondsUntilMustNotMove.RegisterFunc(() => this.ai.SecondsUntilMustNotMove);

        // how long until facing is snapshotted
        this.secondsUntilGaze = pi.GetIpcProvider<float>("Minerva.SecondsUntilGaze");
        this.secondsUntilGaze.RegisterFunc(() => this.ai.SecondsUntilGaze);

        // Same name, units and meaning as BossmodReborn's Hints.MaxCastTime.
        this.maxCastTime = pi.GetIpcProvider<float>("Minerva.MaxCastTime");
        this.maxCastTime.RegisterFunc(() => this.ai.MaxCastTime);

        // Not time-aware, matching BossmodReborn: these test the zones that exist now. MaxCastTime says how long a
        // spot stays safe.
        this.isPositionSafe = pi.GetIpcProvider<System.Numerics.Vector3, bool>("Minerva.Hints.IsPositionSafe");
        this.isPositionSafe.RegisterFunc(to => this.ai.IsPositionSafe(to));

        this.isDashSafe = pi.GetIpcProvider<System.Numerics.Vector3, System.Numerics.Vector3, bool>("Minerva.Hints.IsDashSafe");
        this.isDashSafe.RegisterFunc((from, to) => this.ai.IsDashSafe(from, to));

        // Incoming damage, by kind and by target. The target mask has no BossmodReborn equivalent; it lets a consumer
        // decide a tank swap.
        this.secondsUntilRaidwide = pi.GetIpcProvider<float>("Minerva.Hints.SecondsUntilRaidwide");
        this.secondsUntilRaidwide.RegisterFunc(() => this.ai.SecondsUntilRaidwide);

        this.nextRaidwideActionId = pi.GetIpcProvider<uint>("Minerva.Hints.NextRaidwideActionId");
        this.nextRaidwideActionId.RegisterFunc(() => this.ai.NextRaidwideActionId);

        this.secondsUntilTankbuster = pi.GetIpcProvider<float>("Minerva.Hints.SecondsUntilTankbuster");
        this.secondsUntilTankbuster.RegisterFunc(() => this.ai.SecondsUntilTankbuster);

        // Seconds until a hit the local player needs an invulnerability for; NaN when none, or when it is someone else's.
        this.secondsUntilInvulnerability = pi.GetIpcProvider<float>("Minerva.Hints.SecondsUntilInvulnerability");
        this.secondsUntilInvulnerability.RegisterFunc(() => this.ai.SecondsUntilInvulnerability);
        this.secondsUntilTankbusterOnMe = pi.GetIpcProvider<float>("Minerva.Hints.SecondsUntilTankbusterOnMe");
        this.secondsUntilTankbusterOnMe.RegisterFunc(() => this.ai.SecondsUntilTankbusterOnMe);
        this.tankCooldownsOnCall = pi.GetIpcProvider<bool>("Minerva.Hints.TankCooldownsOnCall");
        this.tankCooldownsOnCall.RegisterFunc(() => this.ai.TankCooldownsOnCall);

        this.secondsUntilSharedDamage = pi.GetIpcProvider<float>("Minerva.Hints.SecondsUntilSharedDamage");
        this.secondsUntilSharedDamage.RegisterFunc(() => this.ai.SecondsUntilSharedDamage);

        this.nextTankbusterTargets = pi.GetIpcProvider<uint>("Minerva.Hints.NextTankbusterTargets");
        this.nextTankbusterTargets.RegisterFunc(() => this.ai.NextTankbusterTargets);

        // The tank swap as an identity, so a consumer driving both tanks can act on it.
        this.tankSwapCurrentTank = pi.GetIpcProvider<ulong>("Minerva.Hints.TankSwapCurrentTank");
        this.tankSwapCurrentTank.RegisterFunc(() => this.ai.TankSwapCurrentTank);

        this.secondsUntilTankSwap = pi.GetIpcProvider<float>("Minerva.Hints.SecondsUntilTankSwap");
        this.secondsUntilTankSwap.RegisterFunc(() => this.ai.SecondsUntilTankSwap);

        // Targeting: the rotation only sees a list of hostiles; these say which of them matters.
        this.priorityTargets = pi.GetIpcProvider<ulong[]>("Minerva.Hints.PriorityTargets");
        this.priorityTargets.RegisterFunc(() => this.ai.PriorityTargets);

        this.forbiddenTargets = pi.GetIpcProvider<ulong[]>("Minerva.Hints.ForbiddenTargets");
        this.forbiddenTargets.RegisterFunc(() => this.ai.ForbiddenTargets);

        this.deprioritizedTargets = pi.GetIpcProvider<ulong[]>("Minerva.Hints.DeprioritizedTargets");
        this.deprioritizedTargets.RegisterFunc(() => this.ai.DeprioritizedTargets);

        this.forcedTarget = pi.GetIpcProvider<ulong>("Minerva.Hints.ForcedTarget");
        this.forcedTarget.RegisterFunc(() => this.ai.ForcedTargetId);

        // The object the fight needs clicked (Aulus mal Asina's Empty Vessel). Minerva walks there; the rotation plugin clicks.
        this.interactTarget = pi.GetIpcProvider<ulong>("Minerva.Hints.InteractTarget");
        this.interactTarget.RegisterFunc(() => this.ai.InteractTargetId);

        // The dodge's way out is longer than walking covers before the ground fires: the rotation plugin presses Sprint.
        this.wantSprint = pi.GetIpcProvider<bool>("Minerva.Hints.WantSprint");
        this.wantSprint.RegisterFunc(() => this.ai.WantSprint);

        // The role-play kit's choices, best first: (action id, target instance id, priority, ground position, facing in
        // radians or NaN). For the rotation plugin to press in a role-play quest battle.
        this.roleplayActions = pi.GetIpcProvider<(uint, ulong, float, System.Numerics.Vector3, float)[]>("Minerva.Hints.RoleplayActions");
        this.roleplayActions.RegisterFunc(() => this.ai.RoleplayActions);

        // The boss nobody else will pull: a fight not started, and no other player in the party, only NPCs who wait.
        this.pullTarget = pi.GetIpcProvider<ulong>("Minerva.Hints.PullTarget");
        this.pullTarget.RegisterFunc(() => this.ai.PullTargetId);

        this.targetsToInterrupt = pi.GetIpcProvider<ulong[]>("Minerva.Hints.TargetsToInterrupt");
        this.targetsToInterrupt.RegisterFunc(() => this.ai.TargetsToInterrupt);

        this.targetsToStun = pi.GetIpcProvider<ulong[]>("Minerva.Hints.TargetsToStun");
        this.targetsToStun.RegisterFunc(() => this.ai.TargetsToStun);

        // Damage announced but not yet applied: who was hit and for how much, while the HP bar still reads full.
        this.pendingHPDifference = pi.GetIpcProvider<ulong, int>("Minerva.Hints.PendingHPDifference");
        this.pendingHPDifference.RegisterFunc(id => this.ai.PendingHPDifference(id));

        this.pendingHPRaw = pi.GetIpcProvider<ulong, int>("Minerva.Hints.PendingHPRaw");
        this.pendingHPRaw.RegisterFunc(id => this.ai.PendingHPRaw(id));

        this.pendingStatuses = pi.GetIpcProvider<ulong, uint[]>("Minerva.Hints.PendingStatuses");
        this.pendingStatuses.RegisterFunc(id => this.ai.PendingStatuses(id));

        this.partyPendingHP = pi.GetIpcProvider<int[]>("Minerva.Party.PendingHP");
        this.partyPendingHP.RegisterFunc(() => this.ai.PartyPendingHP());

        // Which party slots the fight says to cleanse, paired with a check for a cleanse in flight: the status stays
        // on the bar until the first one resolves.
        this.cleanseTargets = pi.GetIpcProvider<int[]>("Minerva.Party.CleanseTargets");
        this.cleanseTargets.RegisterFunc(() => this.ai.CleanseTargets);

        this.cleansePending = pi.GetIpcProvider<ulong, bool>("Minerva.Hints.CleansePending");
        this.cleansePending.RegisterFunc(id => this.ai.CleansePending(id));

        // The rotation states which side its next weaponskill wants; the dodge honours it where safety allows.
        // The mask is Positional flags.
        this.requestPositional = pi.GetIpcProvider<int, double, bool>("Minerva.RequestPositional");
        this.requestPositional.RegisterFunc((mask, seconds) =>
        {
            this.ai.RequestPositional((Positional)mask, seconds);
            return true;
        });

        // Stop uptime movement for a moment: the character is out of position deliberately. Danger still overrides it.
        this.requestHold = pi.GetIpcProvider<double, bool>("Minerva.RequestHold");
        this.requestHold.RegisterFunc(seconds =>
        {
            this.ai.RequestHold(seconds);
            return true;
        });

        // Be within this many yalms of that spot, in place of uptime; danger still overrides it. Expires on its own.
        this.requestStandNear = pi.GetIpcProvider<System.Numerics.Vector3, float, double, bool>("Minerva.RequestStandNear");
        this.requestStandNear.RegisterFunc((point, range, seconds) =>
        {
            this.ai.RequestStandNear(new WPos(point.X, point.Z), range, seconds);
            return true;
        });

        // Presets carry what is job-shaped rather than fight-shaped (clearance, positional arc margin). One claimed
        // slot rather than a setter per field, so a plugin's writes cannot be mistaken for the player's own settings.
        this.listPresets = pi.GetIpcProvider<string[]>("Minerva.ListPresets");
        this.listPresets.RegisterFunc(() => presets.All().ConvertAll(p => p.Name).ToArray());

        // never empty: a caller compares this against what it asked for to notice the slot being taken back
        this.activePreset = pi.GetIpcProvider<string>("Minerva.ActivePreset");
        this.activePreset.RegisterFunc(() => presets.Active);

        // false means the name is unknown: create it in Minerva first, or fall back to Default
        this.applyPreset = pi.GetIpcProvider<string, string, bool>("Minerva.ApplyPreset");
        this.applyPreset.RegisterFunc((name, owner) => presets.Apply(name, string.IsNullOrWhiteSpace(owner) ? null : owner));

        // only the holder may release, so a superseded caller cannot undo whatever replaced it
        this.releasePreset = pi.GetIpcProvider<string, bool>("Minerva.ReleasePreset");
        this.releasePreset.RegisterFunc(presets.Release);

        // For callers with no opinion about clearance (a duty runner). True means the slot is the caller's, false
        // means someone else is driving; off hands the slot back.
        this.setAutoDodge = pi.GetIpcProvider<string, bool, bool>("Minerva.SetAutoDodge");
        this.setAutoDodge.RegisterFunc((owner, on) => presets.SetAutoDodge(owner, on));

        // So a caller can verify by re-reading rather than trusting its own return value.
        this.isAutoDodgeEnabled = pi.GetIpcProvider<bool>("Minerva.IsAutoDodgeEnabled");
        this.isAutoDodgeEnabled.RegisterFunc(() => presets.Current().AutoDodgeEnabled);
    }

    /// <summary>Republish the per-frame flags. Called once per framework tick, after the AI update.</summary>
    public void Update()
    {
        this.mustNotAct[0] = this.ai.MustNotAct;
        this.mustNotMove[0] = this.ai.MustNotMove;
        this.mustNotTurn[0] = this.ai.FacingConstrained;
    }

    public void Dispose()
    {
        // leave the shared-data arrays cleared so a consumer that outlives us doesn't hold a stale "stop"
        this.mustNotAct[0] = false;
        this.mustNotMove[0] = false;
        this.mustNotTurn[0] = false;
        this.setAutoDodge.UnregisterFunc();
        this.isAutoDodgeEnabled.UnregisterFunc();
        this.isConnected.UnregisterFunc();
        this.coversQuestBattle.UnregisterFunc();
        this.mustNotActGate.UnregisterFunc();
        this.mustNotMoveGate.UnregisterFunc();
        this.activeModule.UnregisterFunc();
        this.bossEngaged.UnregisterFunc();
        this.mustNotTurnGate.UnregisterFunc();
        this.isSteering.UnregisterFunc();
        this.safeFacingGate.UnregisterFunc();
        this.secondsUntilMustNotAct.UnregisterFunc();
        this.secondsUntilMustNotMove.UnregisterFunc();
        this.secondsUntilGaze.UnregisterFunc();
        this.maxCastTime.UnregisterFunc();
        this.isPositionSafe.UnregisterFunc();
        this.isDashSafe.UnregisterFunc();
        this.secondsUntilRaidwide.UnregisterFunc();
        this.nextRaidwideActionId.UnregisterFunc();
        this.secondsUntilTankbuster.UnregisterFunc();
        this.secondsUntilInvulnerability.UnregisterFunc();
        this.secondsUntilTankbusterOnMe.UnregisterFunc();
        this.tankCooldownsOnCall.UnregisterFunc();
        this.secondsUntilSharedDamage.UnregisterFunc();
        this.nextTankbusterTargets.UnregisterFunc();
        this.tankSwapCurrentTank.UnregisterFunc();
        this.secondsUntilTankSwap.UnregisterFunc();
        this.priorityTargets.UnregisterFunc();
        this.forbiddenTargets.UnregisterFunc();
        this.deprioritizedTargets.UnregisterFunc();
        this.forcedTarget.UnregisterFunc();
        this.interactTarget.UnregisterFunc();
        this.wantSprint.UnregisterFunc();
        this.roleplayActions.UnregisterFunc();
        this.pullTarget.UnregisterFunc();
        this.targetsToInterrupt.UnregisterFunc();
        this.targetsToStun.UnregisterFunc();
        this.pendingHPDifference.UnregisterFunc();
        this.pendingHPRaw.UnregisterFunc();
        this.pendingStatuses.UnregisterFunc();
        this.partyPendingHP.UnregisterFunc();
        this.cleanseTargets.UnregisterFunc();
        this.cleansePending.UnregisterFunc();
        this.requestPositional.UnregisterFunc();
        this.requestHold.UnregisterFunc();
        this.requestStandNear.UnregisterFunc();
        this.listPresets.UnregisterFunc();
        this.activePreset.UnregisterFunc();
        this.applyPreset.UnregisterFunc();
        this.releasePreset.UnregisterFunc();
    }
}

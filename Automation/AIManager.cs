using System;
using System.Collections.Generic;
using System.Numerics;
using Minerva;
using Minerva.GameSync;
using Minerva.Modules;

namespace Minerva.Automation;

/// <summary>
/// Drives the auto-dodge loop: each frame it builds <see cref="AIHints"/> from the active module's
/// components for the local player, runs <see cref="ArenaPathfinder"/>, and exposes the resulting
/// <see cref="SafeSpot"/> for the radar to display. Actual movement is only issued when auto-dodge
/// is explicitly enabled AND a real <see cref="IMovementController"/> is installed — by default it
/// is guidance only (draw the dodge target; the player moves).
/// </summary>
public sealed class AIManager
{
    private readonly WorldState world;
    private readonly ModuleManager modules;
    private readonly Configuration config;

    /// <summary>This frame's uptime target, carried into the recorded decision.</summary>
    private ulong uptimeTargetId;

    /// <summary>Whether a walk back to the range band is under way, which decides where it stops.</summary>
    private readonly BandWalk bandWalk = new();
    private readonly IMovementController movement;
    private readonly AIHints hints = new();
    private readonly AutoHints? autoHints;
    private readonly ArenaFootprint footprint = new();

    /// <summary>
    /// Party roles from Daedalus, so role-keyed mechanics resolve. Nothing else in Minerva writes
    /// PartyRolesConfig, so without this every member is Unassigned and tower/tether logic no-ops.
    /// </summary>
    private readonly DaedalusRosterIPC roster = new();
    private readonly List<WPos> knownVoids = [];
    private readonly KnownGround knownGround = new(); // where anyone has stood: the probe cannot overrule it
    private readonly MeshGroundFeed meshGround = new(); // where the navmesh says the player can walk to (Eureka only)
    private int probeRejectStreak;       // consecutive frames on which the probe rejected a target
    private DateTime probeLastReject;
    private bool floorProbeDistrusted;   // the probe refused every frame on this zone: off until the next one
    private bool floorProbeStoodDown; // tracks the self-calibration state so the stand-down log fires on transition, not every frame
    private bool turningForGaze;      // inside a turn episode: the log and the auto-attack stop fire on entry, not per frame
    private int gazeFaceIssues;       // how many times this episode re-issued the facing (a spin shows up as a big number)
    private DateTime gazeTurnStarted;
    private SafeSpot lastSolve;           // the answer the pathfinder last gave, reused while it still stands
    private DateTime lastSolveAt;
    private ulong lastSolveZones;
    private WPos lastSolvePlayer;
    private bool haveLastSolve;
    private Angle gazeTurnFrom;      // facing when the episode opened, so a turn that never happened says so
    private Angle gazeTurnNow;       // facing this frame, for the same reason: EndGazeTurn has no actor to ask
    private ushort voidsZone;
    private WPos? committedTarget;
    private IReadOnlyList<WPos>? committedRoute;   // the way there, as planned when the destination was chosen ...
    private WPos committedFrom;                     // ... from here
    private DateTime committedAt;
    private Positional requestedPositional;
    private DateTime requestedUntil;
    private DateTime holdUntil;
    private WPos standNearPoint;
    private float standNearRange;
    private DateTime standNearUntil;

    // A critical encounter's ground this frame (CriticalEncounterGround): everything outside its join circle while
    // waiting to join, its floor and wall when shut out of it. Nothing on the far side can be walked to or targeted.
    private ShapeDistance? encounterGround;
    private readonly List<GameData.OpenEncounter> openEncounters = [];
    private readonly HashSet<uint> announcedEncounters = []; // open encounters already written to the log, once each
    private DateTime sprintAskedUntil; // DodgeSprint.Holds: an ask for Sprint stands until then
    private readonly StuckWalk stuckWalk = new();
    private readonly StuckDodge stuckDodge = new();
    private readonly MeshWalk meshWalk = new();          // the mesh's way round walls, for walks not dodging anything
    private readonly MeshEscape meshEscape = new();      // the mesh's way out of danger, where no boss module shapes the floor
    private readonly QuestBattle.IQuestNavigation? mesh; // the navmesh's pathfinder, null when not installed

    public SafeSpot Current { get; private set; } = SafeSpot.Stay;

    /// <summary>True while the active module says any action would punish the local player (Pyretic-style
    /// "stop everything"). Published over IPC for rotation plugins; see <see cref="MinervaIpc"/>.</summary>
    public bool MustNotAct { get; private set; }

    /// <summary>True while the active module says movement would punish the local player.</summary>
    public bool MustNotMove { get; private set; }

    /// <summary>Where a gaze says to face, when one is active and the current facing is unsafe.</summary>
    public Angle? SafeFacing { get; private set; }

    /// <summary>A gaze is active but every facing is forbidden — worth surfacing rather than hiding.</summary>
    public bool FacingImpossible { get; private set; }

    /// <summary>
    /// True while something constrains which way you may face — i.e. a gaze is live.
    /// <para>This exists for rotation plugins. The game's "face target on action" setting means <em>using
    /// almost any ability turns you toward your target</em>, so a rotation that keeps casting during a gaze
    /// turns you back into it however carefully Minerva just turned you away. A rotation cannot know that
    /// from a status list; it can know it from here.</para>
    /// </summary>
    public bool FacingConstrained { get; private set; }

    /// <summary>Seconds until acting starts being punished; 0 while it already is, NaN when none is known.
    /// <para>Exposed for rotation plugins, which need lead time rather than a present-tense flag — see
    /// <see cref="AIHints.NextMustNotAct"/>.</para></summary>
    public float SecondsUntilMustNotAct { get; private set; } = float.NaN;

    /// <summary>Seconds until movement starts being punished; 0 while it already is, NaN when none.</summary>
    public float SecondsUntilMustNotMove { get; private set; } = float.NaN;

    /// <summary>Seconds until the soonest gaze snapshots facing; NaN when none is pending.</summary>
    public float SecondsUntilGaze { get; private set; } = float.NaN;

    /// <summary>
    /// How long the player can stand still and cast from where they are; <see cref="float.MaxValue"/> when
    /// nothing is pending. What a healer needs before committing an eight second raise.
    /// <para>This is the geometric budget from <see cref="AIHints.MaxCastTime"/> <em>and</em> our own intent
    /// to reposition: it reads 0 on any frame the dodge is steering the character. Danger is not the only
    /// reason we move — <c>Regain</c> walks back to uptime with nothing dangerous anywhere — and a consumer
    /// cannot cast through being walked whatever the ground is doing.</para>
    /// </summary>
    public float MaxCastTime { get; private set; } = float.MaxValue;
    /// <summary>
    /// Party roles, from Daedalus's LAN roster. Null reads as everyone unassigned.
    /// <para>Minerva inherited BossmodReborn's role-consuming half and none of the producing half, so
    /// every module's <c>AddAIHints</c> has always been handed <c>Unassigned</c> and anything keyed on a
    /// role — tower soaks, tether pairs, "G1 left, G2 right" — silently never resolved.</para>
    /// </summary>
    public DaedalusRosterIPC? Roster { get; set; }

    public AIHints Hints => this.hints;
    public bool HasSolution { get; private set; }

    /// <summary>The installed movement controller (real or null-object), for status/diagnostics.</summary>
    public IMovementController Movement => this.movement;

    public AIManager(WorldState world, ModuleManager modules, Configuration config, IMovementController? movement = null, Minerva.Generation.IShapeResolver? shapes = null, QuestBattle.IQuestNavigation? mesh = null)
    {
        this.world = world;
        this.modules = modules;
        this.config = config;
        this.movement = movement ?? new NullMovementController();
        this.mesh = mesh;
        this.autoHints = shapes != null ? new AutoHints(world, shapes) : null;
    }

    /// <summary>How far around the player the unscripted-content dodge considers, with no arena to go on.</summary>
    private const float TrashHorizon = 30f;

    /// <summary>The game's Heavy debuff: movement speed down by 40%.</summary>
    private const uint HeavyStatus = 14;

    public void Update()
    {
        this.HasSolution = false;
        this.Current = SafeSpot.Stay;
        this.MustNotAct = false;
        this.MustNotMove = false;
        this.SafeFacing = null;
        this.FacingImpossible = false;
        this.FacingConstrained = false;
        this.SecondsUntilMustNotAct = float.NaN;
        this.SecondsUntilMustNotMove = float.NaN;
        this.SecondsUntilGaze = float.NaN;
        this.MaxCastTime = float.MaxValue;
        this.WantSprint = false;
        this.encounterGround = null;

        var module = this.modules.ActiveModule;
        var pc = this.modules.LocalPlayer();
        if (pc == null)
        {
            this.movement.Stop();
            return;
        }

        this.ObserveFootprint(pc);
        this.roster.Update(DateTime.UtcNow);

        // A module is loaded as soon as its boss exists, often a pack or two before the fight. Until the fight starts
        // (ModuleBase.Pulled, BossmodReborn's rule) or the character is in its arena, this is trash: guessed zones, the
        // ground people stand on, whatever is fighting us -- not the boss's arena, which the trash is outside. The
        // user, 2026-09-30: "once the module loads ai wont dodge trash aoes" (The Ghimlyt Dark: two packs before the
        // Magitek Colossus, "no safe spot" because not in its arena).
        if (InCharge(module, pc))
        {
            module.BuildAIHints(this.world.Party.ViewerSlot(pc.InstanceID), pc, this.hints, this.roster.AssignmentFor(this.world.Party, pc));

            // In a field the guess goes on drawing the casts the module does not know (ModuleBase.LeavesToGuess).
            if (this.config.AutoHintsForTrash && this.autoHints is { } guess && (guess.Count != 0 || guess.GazeCount != 0))
            {
                var field = this.modules.ActiveZoneModule;
                bool Known(uint action) => !module!.LeavesToGuess(action) || field?.ReplacesGuess(action) == true;
                guess.AddForbiddenZones(this.hints, Known);
                guess.AddForbiddenDirections(this.hints, pc.Position, Known);
            }

            // A field boss's floor is a circle drawn on open country: the rocks in it are met, not known (StuckDodge).
            if (module!.OpenField)
                this.stuckDodge.Apply(this.hints, this.world.CurrentTime);
        }
        else if (!this.BuildTrashHints(pc))
        {
            // nothing authored and nothing guessable: stay out of the way rather than invent guidance
            this.movement.Stop();
            this.uptimeTargetId = 0ul;
            this.PullTargetId = 0ul;
            this.bandWalk.Reset();
            this.Publish(this.Decide(false, false, default, DodgeReason.None, DodgeBlocker.NoModule, false));
            return;
        }

        // A zone hazard adds to an encounter rather than replacing it, so this runs after the boss module has filled
        // its zones -- and runs even when there is no boss, which is the whole point: a field effect with no encounter
        // attached has nowhere else to be expressed. Before anything reads the hints, so a zone's kit, target and
        // stand-still count like a module's. A quest battle script is the exception: as in BossmodReborn it stands
        // aside while a boss module runs the fight. Contained, because a zone module lives for the entire visit and
        // one that throws would otherwise do so every frame.
        if (this.modules.ActiveZoneModule is { } zone
            && (zone is not QuestBattle.QuestBattle || this.config.PlaySoloDuties && !InCharge(module, pc)))
        {
            try
            {
                zone.CalculateAIHints(this.world.Party.ViewerSlot(pc.InstanceID), pc, this.hints);
            }
            catch (Exception ex)
            {
                Service.Log.Error(ex, $"Minerva: zone module {zone.GetType().Name} threw building AI hints.");
            }
        }

        // Modules flag invulnerable phases one fight at a time; this covers the ones that do not.
        this.hints.MarkInvincibleByStatus();

        var now = this.world.CurrentTime;

        // Dead: nothing to dodge and nowhere to walk. Korha, Ogre Piece 2026-11-07 17:38: after her death the uptime walk
        // kept heading for the Ogre, and StuckWalk logged it twice. The hints above stay built for the radar. The walk
        // state is dropped too, so a raise starts fresh rather than as a walk that has not moved since the death.
        if (pc.IsDead)
        {
            this.movement.Stop();
            this.uptimeTargetId = 0ul;
            this.PullTargetId = 0ul;
            this.bandWalk.Reset();
            this.committedTarget = null;
            this.committedRoute = null;
            this.stuckWalk.Observe(false, pc.Position, now);
            this.Publish(this.Decide(false, false, default, DodgeReason.None, DodgeBlocker.None, false));
            return;
        }
        this.MustNotAct = this.hints.MustNotAct(now);
        this.MustNotMove = this.hints.MustNotMove(now);
        this.SecondsUntilMustNotAct = Countdown(this.hints.NextMustNotAct(now), now);
        this.SecondsUntilMustNotMove = Countdown(this.hints.NextMustNotMove(now), now);
        this.SecondsUntilGaze = Countdown(this.hints.NextGazeResolve(now), now);
        // Heavy is a real 40% cut (3.6y/s measured against 6.0 on the 2026-09-05 Pallmagia recording); a
        // solve that still assumes full speed picks spots the character cannot reach and calls it steering
        var moveSpeed = pc.FindStatus(HeavyStatus) != null ? ArenaPathfinder.DefaultMoveSpeed * 0.6f : ArenaPathfinder.DefaultMoveSpeed;
        this.MaxCastTime = this.hints.MaxCastTime(now, Math.Clamp(this.config.AutoDodgeSafetyMargin, 0f, 10f), moveSpeed);
        // react earlier (5s look-ahead) and keep the configured clearance from the AOE edge so the dodge
        // actually clears the zone rather than stopping against it
        var margin = Math.Clamp(this.config.AutoDodgeSafetyMargin, 0f, 10f);
        const float horizon = 5f;
        // Give up as little uptime as safety allows, rather than taking the first cell out of the AOE -- and
        // let the role say what uptime means. A tank and a Black Mage do not want the same distance, and
        // scoring both against melee reach is what walks a caster into the boss to save a yard of travel.
        // Dodge-only in a solo duty, and for a caster with no group (UptimeTargeting.Walks). A rotation's stand-near
        // request below is not a band and still applies.
        var soloDuty = GameData.IsSoloDuty(this.world.CurrentCFCID);
        var otherPlayers = this.OtherPlayers(pc);
        // A role-play kit playing the fight (Hien, Y'shtola) decides the role by its reach, and a solo duty it plays is
        // not dodge-only: the kit's buttons need their range (UptimeTargeting.KitRole).
        var kit = this.hints.RoleplayKitRange > 0f;
        var role = UptimeTargeting.KitRole(pc.Role, this.hints.RoleplayKitRange);
        // A quest battle script playing the duty (AIHints.QuestDriven) goes to what it has to fight, ranged roles too:
        // nobody else is coming, and a mob out of cast range is never pulled. The ranged ones only close in
        // (UptimeTargeting.ApproachOnly): backing off a mob that follows is what cost casts in a solo duty.
        var questDriven = this.hints.QuestDriven;
        var walks = UptimeTargeting.Walks(role, soloDuty && !kit && !questDriven, otherPlayers + this.NpcPartyMembers());
        var target = walks ? this.UptimeTarget(module, pc) : null;
        this.uptimeTargetId = target?.InstanceID ?? 0ul;
        // Nobody else will start this fight (UptimeTargeting.Pulls): published for the rotation plugin to open on.
        // Never a boss out in the open (ModuleBase.OpenField): those are not Minerva's to start.
        this.PullTargetId = target != null && UptimeTargeting.Pulls(module is { OpenField: false } || questDriven, target.InCombat, otherPlayers, questDriven && !pc.InCombat) ? target.InstanceID : 0ul;
        // The script's walk to the next room (AIHints.QuestTravel): taken whenever nothing dangerous needs answering,
        // so uptime is not walked meanwhile -- the solve below looks after safety alone.
        var travel = this.config.PlaySoloDuties && this.hints.QuestTravel is { Count: > 0 } ? this.hints.QuestTravel : null;
        // A push a way rather than to a place (BossmodReborn's ForcedMovement): walk out from the side of a stealth run,
        // go to Hien when he is out of reach. Taken as a short walk that way, on the same terms as the script's route.
        if (travel == null && this.hints.ForcedMovement != default)
        {
            var push = this.hints.ForcedMovement.Normalized() * 3f;
            var here = pc.PosRot.XYZ();
            travel = [new Vector3(here.X + push.X, here.Y, here.Z + push.Z)];
        }
        // The band says when to move (outside it) and where to stop (at its preferred distance); BandWalk is what
        // remembers a walk is under way, so crossing back into the band does not end it short of preferred.
        UptimeGoal? goal = null;
        if (this.standNearUntil > now)
        {
            // A rotation has somewhere to be that is not the boss -- a corpse to Phoenix Down, fifteen yalms at
            // most. It replaces uptime outright rather than competing with it: a band pulling back toward the
            // boss is how the character ends up out of range again halfway through an eight-second cast.
            goal = new UptimeGoal(this.standNearPoint, default, this.standNearRange);
            this.bandWalk.Reset();
        }
        else if (travel != null)
        {
            this.bandWalk.Reset();
        }
        else if (UptimeTargeting.InteractGoal(this.hints.InteractWithTarget, soloDuty && !questDriven) is { } interact)
        {
            // Something to click (an Empty Vessel, a fruit, the converter): walk to it, and the rotation plugin clicks
            // once in range (Minerva.Hints.InteractTarget). Recorded as the walk's target so a replay shows where it went.
            goal = interact;
            this.uptimeTargetId = this.hints.InteractWithTarget!.InstanceID;
            this.bandWalk.Reset();
        }
        else if (target != null && !this.hints.UptimeHeld)   // a module can hold uptime: dodge only (AIHints.UptimeHeld)
        {
            // The backline does not START a band walk while the boss is moving: a dash crosses the band's edges leg by
            // leg, and walking after each was the in-and-out that cost casts. One decision once it lands (TargetSettle).
            var settled = this.targetSettle.Settled(target.InstanceID, target.Position, now);
            if (role is not (Role.Tank or Role.Melee) && !settled && !this.bandWalk.Walking)
                goal = null;
            else
                goal = this.bandWalk.Apply(
                    UptimeGoal.For(target, role, UptimeTargeting.PositionalWorthWalking(UptimeTargeting.SideFor(role, this.ActivePositional, InCharge(module, pc) && target == module!.PrimaryActor), target, pc.InstanceID), Math.Clamp(this.config.PositionalArcMarginDeg, 0f, 44f), UptimeTargeting.ApproachOnly(this.BandFor(pc, role, target, InCharge(module, pc)), role, questDriven && soloDuty)),
                    pc.Position,
                    pc.CastInfo != null);
        }
        else
            this.bandWalk.Reset();
        var lead = Math.Clamp(this.config.AutoDodgeClearanceLead, 0f, 5f);

        // Publish a cast budget the steering branch below will honour. That branch cancels a hardcast the moment
        // this spot is imminent within horizon + lead; MaxCastTime above only prices the ground, so on its own it
        // offered casts that were cancelled a frame after they began -- a Pictomancer starting and losing cast
        // after cast through a dense dodge phase (2026-09-14). See CastBudget. Only where that cancel can happen:
        // auto-dodge on and a real controller installed, the same conditions the cancel itself runs under.
        // After the zone module's hints, so a field hazard shortens the budget too.
        if (this.config.AutoDodgeEnabled && this.movement is not NullMovementController)
            this.MaxCastTime = CastBudget.Reconcile(
                this.MaxCastTime,
                this.hints.SecondsUntilDangerAt(pc.Position, now, margin),
                horizon + lead);

        // this character's own taste in landing spots, so the party does not dodge as one block (LandingSpread)
        this.hints.LandingSpread = Math.Clamp(this.config.DodgeLandingSpread, 0f, 5f);
        this.hints.LandingSeed = pc.InstanceID;
        this.Current = this.SolveOrReuse(pc, now, horizon, margin, goal, moveSpeed, lead);
        // the hold has to judge safety on the same clock the solve did, or it keeps a target the solve rejected
        this.Current = this.HoldCommitment(pc, now, now.AddSeconds(horizon + lead), margin, moveSpeed, goal);
        this.Current = this.RejectFloorless(pc, this.Current, now, margin, goal, horizon);
        this.Current = this.KeepMoving(pc, now, margin, horizon + lead);
        this.HasSolution = true;
        this.ResolveFacing(pc, now.AddSeconds(horizon));

        // a stand-still punisher outranks the dodge: moving is what kills you, so hold position
        if (this.MustNotMove)
        {
            this.Publish(this.Decide(this.Current.NeedToMove, this.Current.Found, this.Current.Target,
                this.ReasonFor(pc, goal, now.AddSeconds(horizon + lead), margin), DodgeBlocker.MustNotMove, false));
            this.Current = SafeSpot.Stay;
            this.movement.Stop();
            return;
        }

        // steering is opt-in and only meaningful with a real controller installed
        var steering = this.config.AutoDodgeEnabled && this.Current.NeedToMove && this.Current.Found;

        // Where no boss module shapes the floor, the navmesh is asked for the way out of danger (MeshEscape): the solve's
        // nearest safe spot may be behind a wall or down a dead end, and on the ground it knows it may have found none.
        // A boss out in the open (ModuleBase.OpenField) shapes none either: its floor is the FATE's circle, rocks and all.
        // Ovni, 2026-12-20: Grakur stood against a rock 16y from Ovni, the way out of Concussive Oscillation (24y) lay
        // through it, and he was steered into it for the whole cast (69,965, dead).
        var openGround = module is null or { OpenField: true };
        IReadOnlyList<Vector3>? escape = null;
        if (this.config.AutoDodgeEnabled && this.Current.NeedToMove && openGround && this.mesh != null
            && this.movement is MovementController { UsingNavmesh: true }
            && this.hints.InImminentDanger(pc.Position, now.AddSeconds(horizon + lead), margin))
        {
            escape = this.meshEscape.Route(this.hints, pc.PosRot.XYZ(), this.Current.Found ? this.Current.Target : null, now, now.AddSeconds(horizon + lead),
                margin, moveSpeed, this.mesh.Pathfind);
            if (this.meshEscape.Verdict is { } verdict)
                Service.Log.Information($"Minerva: {pc.Name} at ({pc.Position.X:0.0},{pc.Position.Z:0.0}): {verdict}.");
            steering |= escape != null;
        }
        else
            this.meshEscape.Reset();

        // Stunned, asleep, bound or petrified: the game ignores movement input, so a steer is a lie the
        // whole way down -- the mover reports it is driving and the character does not move (Orthos,
        // 2026-09-06). Say so instead, and leave the facing alone: a gaze still resolves while stunned.
        var incapacitated = steering && Incapacitation.Blocking(pc) != null;
        if (incapacitated)
            steering = false;

        // A hold says the character is out of position on purpose -- Daedalus walking a healer to a corpse
        // 30y from the boss for an eight second raise. Without it the two engines fight over one character:
        // Regain keeps steering back to uptime, the cast never gets its still seconds, and neither side is
        // wrong on its own terms because neither can see the other's intent. Nothing but saying so settles
        // it, which is what this is.
        //
        // Only uptime movement yields. If the ground underfoot is about to kill them the hold is ignored
        // and the dodge runs: a raiser who dies mid-cast has raised nobody, so a hold that could pin someone
        // in an AOE would cost more than the stall it fixes. Narrower than BossmodReborn's AI.PauseMovement
        // on purpose -- that one stops everything, and Daedalus's own note on it admits the risk.
        var held = false;
        if (steering && this.HoldActive && !this.hints.InImminentDanger(pc.Position, now.AddSeconds(horizon + lead), margin))
        {
            steering = false;
            held = true;
        }

        // A duty runner walking a route of its own owns the feet; only danger takes them back. Theseus's wall-to-wall
        // walk to the next pack, Holminster Switch 2026-10-02: Minerva's uptime steer replaced it every tick and the tank
        // stood on the first pack for 22 seconds. A runner that wants the character on the mobs stops its route (Odysseus
        // when attacked mid-quest, Theseus holding a step for combat), and uptime is back. The same terms as a hold.
        var runnerPath = this.movement.ForeignPathRunning;
        var yieldedToRunner = false;
        if (steering && runnerPath && !this.hints.InImminentDanger(pc.Position, now.AddSeconds(horizon + lead), margin))
        {
            steering = false;
            yieldedToRunner = true;
        }

        // A walk that does not move the character (StuckWalk): stand uptime and positional walks down for a moment, so
        // the cast budget comes back and the navmesh stops reporting a walk Daedalus would count as moving. Danger moves.
        var stuck = false;
        if (steering && this.stuckWalk.StandingDown(now) && !this.hints.InImminentDanger(pc.Position, now.AddSeconds(horizon + lead), margin))
        {
            steering = false;
            stuck = true;
        }

        // BossmodReborn stops all movement for the last half second of a gaze: a step turns the character
        // along its walk, and no facing survives that. Ahead of the Competition, 2026-09-05: a half-second
        // dodge walked the character from 169 to 25 degrees off a Holy Sphere, and the gaze landed.
        var gazeHold = false;
        if (steering && GazeHold.Holds(this.SecondsUntilGaze))
        {
            steering = false;
            gazeHold = true;
        }

        // Movement written below the input layer cannot interrupt a hardcast: the character simply does
        // not move (a Sage stood through an eight second raise in a seven second puddle). If the ground is
        // lethal the cast is cancelled, as BossmodReborn's mechanic AI does; if it is not, the cast is left
        // alone and the dodge waits -- an uptime walk is never worth a raise.
        // The one exception is a character well out of its band (BandWalk.CastSlack). It still cannot move until the
        // cast ends, but steering zeroes the cast budget below, so the rotation does not start the next cast and the
        // walk begins the moment this one finishes instead of never.
        var casting = false;
        if (steering && pc.CastInfo != null && this.movement is not NullMovementController)
        {
            if (this.hints.InImminentDanger(pc.Position, now.AddSeconds(horizon + lead), margin))
                GameData.CancelCast();
            else if (!this.bandWalk.MayStartDuringCast)
            {
                steering = false;
                casting = true;

                // A move the fight asks for -- off ground that will fire, or onto a spot it assigns -- lets this cast
                // finish but starts no other, so the walk begins when it ends. Left at the ground's price, the budget
                // offered the next cast, and a caster chained Stone IV after Stone IV while the step into the safe
                // middle never came (The Will of the Moon, 2026-09-30). An uptime walk still yields to casting.
                if (this.hints.Misplaced(pc.Position) || this.hints.SecondsUntilDangerAt(pc.Position, now, margin) <= DoomedGroundSeconds)
                    this.MaxCastTime = 0f;
            }
        }

        // A hard cast cannot begin while we are walking the character, so the budget for one is nothing.
        // AIHints.MaxCastTime cannot know this: it prices the ground, and the ground is fine here --
        // Regain returns to uptime with no danger anywhere, so the geometry says float.MaxValue while the
        // character is being steered. A consumer that trusts that number starts an eight second raise that
        // can never begin: the game refuses it for "moving", nothing says why, and the raise silently never
        // happens for the whole fight. Reported as 0 for the same reason a stand-still punisher is -- the
        // budget really is zero -- and only when a real controller is installed, since the null one
        // computes the dodge for the radar without ever moving anyone.
        if (steering && this.movement is not NullMovementController)
            this.MaxCastTime = 0f;

        // The quest battle's walk, when no danger or assigned spot needs a move: it waits for a cast to finish (and
        // starts no new one meanwhile), for a rotation's hold, a gaze and a cutscene or event, and never runs for a
        // stunned character. Recorded as steering with reason Travel.
        var travelling = false;
        if (!steering && travel != null && this.config.AutoDodgeEnabled && this.movement is not NullMovementController
            && !this.Current.NeedToMove && !this.HoldActive && !runnerPath && !GazeHold.Holds(this.SecondsUntilGaze)
            && Incapacitation.Blocking(pc) == null && !GameData.Occupied())
        {
            this.MaxCastTime = 0f;
            travelling = pc.CastInfo == null;
        }

        // A walk that is not dodging anything has no AOE to bend around, so the solve hands over a straight line, and
        // nothing here knows about walls (MeshWalk: Korha against a rock in Eureka Anemos, 2026-11-17). The mesh does:
        // walk its route when it goes round something and that way is clear. Dodges keep the route they were solved
        // with -- it is shaped by the AOEs, and the mesh knows nothing of them.
        var reason = this.ReasonFor(pc, goal, now.AddSeconds(horizon + lead), margin);
        var meshEligible = steering && this.mesh != null && this.movement is MovementController { UsingNavmesh: true }
            && this.Current.Route is not { Count: > 1 }
            && reason is DodgeReason.Uptime or DodgeReason.Positional or DodgeReason.Positioning;
        IReadOnlyList<Vector3>? meshRoute = null;
        if (meshEligible)
        {
            meshRoute = this.meshWalk.Route(pc.PosRot.XYZ(), this.Current.Target, now, this.mesh!.Pathfind);
            if (meshRoute != null && !MeshWalk.Clear(this.hints, pc.Position, meshRoute, now, margin, moveSpeed))
                meshRoute = null;
        }

        // A dodge that does not move the character (StuckDodge): the heading is a wall, and the next solve goes another way.
        // Only where there is no boss module, or its boss is out in the open: an arena's edge is known to the solve, and
        // inside one a character that will not move is more likely held by the fight (Ogbunabali's sand) than by a wall.
        // Trash and the open world have rooms and rocks the solve knows nothing of.
        if (this.stuckDodge.Observe(steering && this.movement.Busy && openGround && reason is DodgeReason.Danger or DodgeReason.Clearing,
                pc.Position, escape != null ? new WPos(escape[0].X, escape[0].Z) : this.Current.Steer, now))
        {
            this.meshEscape.Replan(); // a mesh route that met something: ask again from here
            Service.Log.Information($"Minerva: the dodge to ({this.Current.Target.X:0.0},{this.Current.Target.Z:0.0}) has not moved {pc.Name} for {StuckDodge.NoProgressSeconds}s at ({pc.Position.X:0.0},{pc.Position.Z:0.0}); that heading is blocked for {StuckDodge.BlockSeconds}s ({this.stuckDodge.Count} blocked).");
        }
        else if (this.stuckDodge.Stalled && this.mesh != null)
        {
            // never moved on this dodge, so no block: but the steer is not moving it, and the mesh may know why
            this.meshEscape.Replan(solveStalled: escape == null);
            Service.Log.Information($"Minerva: the dodge to ({this.Current.Target.X:0.0},{this.Current.Target.Z:0.0}) has not moved {pc.Name} for {StuckDodge.NoProgressSeconds}s at ({pc.Position.X:0.0},{pc.Position.Z:0.0}); the navmesh's own way out is asked for.");
        }

        if (this.stuckWalk.Observe(steering && this.movement is not NullMovementController, pc.Position, now))
        {
            // A straight walk that stuck is asked of the mesh once, from where the character stands, before it stands
            // down; one the mesh was already walking, or a second stick on the same destination, stands down as before.
            if (meshEligible && meshRoute == null && this.meshWalk.Replan())
            {
                this.stuckWalk.Resume();
                Service.Log.Information($"Minerva: the walk to ({this.Current.Target.X:0.0},{this.Current.Target.Z:0.0}) has not moved {pc.Name} for {StuckWalk.NoProgressSeconds}s; asking the navmesh for a way round from ({pc.Position.X:0.0},{pc.Position.Z:0.0}).");
            }
            else
                Service.Log.Information($"Minerva: the walk to ({this.Current.Target.X:0.0},{this.Current.Target.Z:0.0}) has not moved {pc.Name} for {StuckWalk.NoProgressSeconds}s; uptime walks stand down for {StuckWalk.StandDownSeconds}s so the rotation can cast.");
        }

        if (steering && escape != null)
            this.movement.Travel(escape);
        else if (steering && meshRoute != null)
            this.movement.Travel(meshRoute);
        else if (steering)
            // Steer is where to head this frame (used when we drive directly); Route is the whole path,
            // for a navmesh follower that walks what it is given rather than being steered.
            this.movement.MoveTo(this.Current.Steer, this.Current.Route);
        else if (travelling)
            this.movement.Travel(travel!);
        else
            this.movement.Stop();

        if (travelling)
        {
            var next = travel![0];
            this.Publish(this.Decide(true, true, new WPos(next.X, next.Z), DodgeReason.Travel, DodgeBlocker.None, true));
            return;
        }

        var blocker = steering ? DodgeBlocker.None
            : !this.config.AutoDodgeEnabled ? DodgeBlocker.AutoDodgeOff
            : held ? DodgeBlocker.Hold
            : yieldedToRunner ? DodgeBlocker.RunnerPath
            : stuck ? DodgeBlocker.Stuck
            : gazeHold ? DodgeBlocker.Gaze
            : casting ? DodgeBlocker.Casting
            : incapacitated ? DodgeBlocker.Incapacitated
            : this.movement is NullMovementController or MovementController { HookInstalled: false, UsingNavmesh: false } ? DodgeBlocker.NoController
            : DodgeBlocker.None;

        // Out of ground that fires before walking can clear it: ask the rotation plugin for Sprint (DodgeSprint).
        var dodging = steering && this.hints.InImminentDanger(pc.Position, now.AddSeconds(horizon + lead), margin);
        this.WantSprint = DodgeSprint.Holds(
            dodging && DodgeSprint.Wanted(escape != null ? RouteLength(pc.Position, escape) : DodgeSprint.EscapeDistance(pc.Position, this.Current), this.hints.SecondsUntilDangerAt(pc.Position, now, margin), moveSpeed),
            dodging, now, ref this.sprintAskedUntil);

        if (escape != null)
            this.Publish(this.Decide(true, true, new WPos(escape[^1].X, escape[^1].Z), DodgeReason.Danger, blocker, steering));
        else
            this.Publish(this.Decide(this.Current.NeedToMove, this.Current.Found, this.Current.Target, reason, blocker, steering));
    }

    private static float RouteLength(WPos from, IReadOnlyList<Vector3> route)
    {
        var total = 0f;
        foreach (var p in route)
        {
            var q = new WPos(p.X, p.Z);
            total += (q - from).Length();
            from = q;
        }
        return total;
    }

    /// <summary>
    /// The dodge needs Sprint this frame: the way out is longer than walking covers before the ground here fires
    /// (<see cref="DodgeSprint"/>). Published as <c>Minerva.Hints.WantSprint</c> for the rotation plugin to press, and
    /// recorded with the decision.
    /// </summary>
    public bool WantSprint { get; private set; }

    private DodgeDecision published;
    private float foreignRemaining; // what another plugin's path had left when it was first seen (DodgeDecision.ForeignRemaining)

    // the facing half of the decision rides along: whether a gaze was up and whether Minerva answered it
    private DodgeDecision Decide(bool needToMove, bool found, WPos target, DodgeReason reason, DodgeBlocker blocker, bool steering)
    {
        // read once when the path appears and held while it runs, so a walk writes one line and not one a frame
        var foreign = this.movement.ForeignPathRunning;
        if (!foreign)
            this.foreignRemaining = 0f;
        else if (!this.published.ForeignPath)
            this.foreignRemaining = MathF.Round(this.movement.FollowerRemaining);
        return new(needToMove, found, target, reason, blocker, steering)
        {
            ForeignPath = foreign,
            FollowerTaken = this.movement.FollowerTaken,
            ForeignRemaining = this.foreignRemaining,
            GazeUp = this.FacingConstrained,
            Turning = this.SafeFacing != null && this.config.AutoFaceGazes,
            Mover = this.movement.Mode,
            MoverBusy = this.movement.Busy,
            UptimeTargetID = this.uptimeTargetId,
            UptimeTargetKnown = true,
            Sprint = this.WantSprint,
        };
    }

    /// <summary>
    /// Put the decision into the op stream when it changes, so a recording carries what the dodge chose
    /// beside what the world did -- and "why did I eat that" is answered from the log, not from memory.
    /// Executing it on the live world sets <see cref="WorldState.LastDodge"/> and fires Modified, which is
    /// all the recorder listens to; nothing else reads it live.
    /// </summary>
    private void Publish(DodgeDecision decision)
    {
        if (decision == this.published)
            return;
        this.published = decision;
        this.world.Execute(new OpDodgeDecision(decision));
    }

    /// <summary>The one-word reason for this frame's move, derived the way the solver ranks things.</summary>
    private DodgeReason ReasonFor(Actor pc, UptimeGoal? goal, DateTime deadline, float margin)
    {
        if (!this.Current.NeedToMove)
            return DodgeReason.None;
        if (!this.Current.Found)
            return DodgeReason.NoSafeSpot;
        // standing on ground that will fire, though not yet: the move is a step off it, not a dodge
        if (!this.hints.InImminentDanger(pc.Position, deadline, margin)
            && this.hints.SecondsUntilDangerAt(pc.Position, this.world.CurrentTime, margin) <= 30f)
            return DodgeReason.Clearing;
        if (this.hints.InImminentDanger(pc.Position, deadline, margin))
            return DodgeReason.Danger;
        if (this.hints.Misplaced(pc.Position))
            return DodgeReason.Positioning;
        if (goal is { } g)
        {
            if ((pc.Position - g.Target).Length() > g.Range)
                return DodgeReason.Uptime;
            if (!g.Satisfied(pc.Position))
                return DodgeReason.Positional;
        }
        return DodgeReason.Uptime;
    }

    /// <summary>
    /// Instance IDs the active module wants attacked ahead of everything else, best first.
    ///
    /// <para><b>Only actual opinions.</b> Every hostile is seeded at priority 0, so returning the whole
    /// list would hand a consumer an ordering Minerva never meant — and it cannot tell an opinion from a
    /// default. Only enemies a module explicitly raised appear here; when the fight has nothing to say
    /// this is empty, which is the signal to use your own targeting strategy untouched.</para>
    ///
    /// <para>This is the piece a rotation cannot derive: which add to burn before the boss, which two to
    /// bring down together. The module knows because the fight was authored; the rotation sees a list of
    /// hostiles and their HP.</para>
    /// </summary>
    public ulong[] PriorityTargets
    {
        get
        {
            if (!this.HasSolution)
                return [];
            // Among equals: the player's own target first, then the nearest. A consumer takes the first it can reach, so a
            // tie went to whichever came first in the list, and staying on the add already being hit was the consumer's
            // guess. Ogre's Wisps (2026-10-25): three equal adds racing to the boss, the nearest is the one to kill first.
            var pc = this.world.Party.Player();
            var at = pc?.Position ?? this.hints.PlayerPosition;
            var own = pc?.TargetID ?? 0ul;
            var live = new List<(ulong id, int prio, bool own, float distance)>();
            foreach (var e in this.hints.PotentialTargets)
                if (e.Priority > 0)
                    live.Add((e.Actor.InstanceID, e.Priority, e.Actor.InstanceID == own, (e.Actor.Position - at).Length() - e.Actor.HitboxRadius));
            live.Sort(static (a, b) => a.prio != b.prio ? b.prio.CompareTo(a.prio) : a.own != b.own ? b.own.CompareTo(a.own) : a.distance.CompareTo(b.distance));
            var result = new ulong[live.Count];
            for (var i = 0; i < live.Count; ++i)
                result[i] = live[i].id;
            return result;
        }
    }

    /// <summary>
    /// Instance IDs worth attacking, but only once nothing better is left — a module saying "not this one
    /// yet" without forbidding it. Distinct from <see cref="ForbiddenTargets"/>: hitting these is legal,
    /// merely wasteful.
    /// </summary>
    public ulong[] DeprioritizedTargets
    {
        get
        {
            if (!this.HasSolution)
                return [];
            var ids = new List<ulong>();
            foreach (var e in this.hints.PotentialTargets)
                if (e.Priority < 0 && e.Priority > AIHints.Enemy.PriorityInvincible)
                    ids.Add(e.Actor.InstanceID);
            return [.. ids];
        }
    }

    /// <summary>Instance IDs the module says must NOT be attacked — invincible, or forbidden outright.</summary>
    public ulong[] ForbiddenTargets
    {
        get
        {
            if (!this.HasSolution)
                return [];
            var bad = new List<ulong>();
            foreach (var e in this.hints.PotentialTargets)
                if (e.Priority <= AIHints.Enemy.PriorityInvincible)
                    bad.Add(e.Actor.InstanceID);
            return [.. bad];
        }
    }

    /// <summary>
    /// Party slots carrying something the fight wants cleansed. Empty when nothing does.
    ///
    /// <para>Fight-authored: a module marks the slot because it knows this debuff matters here, which a
    /// rotation scanning status ids cannot tell from the dozens that do not.</para>
    /// </summary>
    public int[] CleanseTargets
    {
        get
        {
            if (!this.HasSolution)
                return [];
            var slots = new List<int>();
            for (var i = 0; i < PartyState.MaxSlots; ++i)
                if (this.hints.ShouldCleanse[i])
                    slots.Add(i);
            return [.. slots];
        }
    }

    /// <summary>
    /// Whether a cleanse has already been fired at this actor but has not yet landed.
    ///
    /// <para>Pairs with <see cref="CleanseTargets"/>: without it a boxed party throws several Esunas at one
    /// debuff, because the status is still on the bar until the first one resolves.</para>
    /// </summary>
    public bool CleansePending(ulong instanceId)
        => this.world.Actors.Find(instanceId)?.PendingDispels.Count > 0;

    /// <summary>
    /// The actions the character you are playing in a quest battle should use now, best first -- Y'shtola's Cure II on
    /// Hien before her Stone IV. Decided by the module's kit rotation (<see cref="QuestBattle.UnmanagedRotation"/>);
    /// the rotation plugin presses them. Empty outside a role-play fight.
    /// </summary>
    public (uint ActionId, ulong TargetId, float Priority, Vector3 TargetPos, float FacingRad)[] RoleplayActions
        => this.HasSolution ? QuestBattle.RoleplayRequests.From(this.hints.ActionsToExecute, this.hints.QuestDriven, this.hints.RoleplayKitRange > 0f ? this.world.Client.DutyActions : null) : [];

    /// <summary>Instance ID of the one thing the fight wants attacked, or 0. Outranks priorities.</summary>
    public ulong ForcedTargetId => this.HasSolution && this.hints.ForcedTarget is { IsDeadOrDestroyed: false } f ? f.InstanceID : 0uL;

    /// <summary>Instance ID of the boss this character has to pull because nobody else will, or 0 (see
    /// <see cref="UptimeTargeting.Pulls"/>).</summary>
    public ulong PullTargetId { get; private set; }

    /// <summary>Instance ID of the object the fight wants this character to interact with, or 0: an Empty Vessel to
    /// return to, a fruit to eat, a lever. Minerva presses nothing; the rotation plugin does the clicking.</summary>
    public ulong InteractTargetId => this.HasSolution && this.hints.InteractWithTarget is { IsDestroyed: false } i ? i.InstanceID : 0uL;

    /// <summary>Instance IDs whose current cast the module wants interrupted.</summary>
    public ulong[] TargetsToInterrupt => this.Collect(static e => e.ShouldBeInterrupted);

    /// <summary>Instance IDs the module wants stunned.</summary>
    public ulong[] TargetsToStun => this.Collect(static e => e.ShouldBeStunned);

    private ulong[] Collect(Func<AIHints.Enemy, bool> pick)
    {
        if (!this.HasSolution)
            return [];
        var ids = new List<ulong>();
        foreach (var e in this.hints.PotentialTargets)
            if (pick(e))
                ids.Add(e.Actor.InstanceID);
        return [.. ids];
    }

    /// <summary>
    /// Instance ID of the tank who must hand the boss over, or 0 when no swap is due.
    ///
    /// <para>Whoever this is should drop aggro (Shirk, or simply stop attacking); any other tank should
    /// provoke. BossmodReborn only prints "Provoke!"/"Pass aggro!" at whichever character is being read,
    /// which cannot be acted on when one plugin is driving both tanks — the identity is the decision.</para>
    /// </summary>
    public ulong TankSwapCurrentTank => this.HasSolution ? this.hints.TankSwapCurrentTank : 0uL;

    /// <summary>Seconds until the swap must be done, or NaN when no swap is due / the timing is unknown.</summary>
    public float SecondsUntilTankSwap
    {
        get
        {
            if (!this.HasSolution || this.hints.TankSwapCurrentTank == 0uL || this.hints.TankSwapBy == default)
                return float.NaN;
            return MathF.Max((float)(this.hints.TankSwapBy - this.world.CurrentTime).TotalSeconds, 0f);
        }
    }

    /// <summary>
    /// Net HP change already announced against an actor but not yet drawn — negative for inbound damage.
    ///
    /// <para>The server confirms a resolved action before the client applies it. Inside that window the
    /// hit is a fact: who, and for how much. A healer reacting after the HP bar moves is reacting after
    /// the information was available, which on a raidwide is the difference between a shield landing and
    /// a shield being wasted.</para>
    ///
    /// <para>0 when the actor is unknown or nothing is inbound — those are indistinguishable, and
    /// deliberately so: both mean "no reason to act".</para>
    /// </summary>
    public int PendingHPDifference(ulong instanceId)
        => this.world.Actors.Find(instanceId)?.PendingHPDifference ?? 0;

    /// <summary>An actor's HP once everything announced has landed. Can go below zero, which is how
    /// "this hit is lethal" is answerable before the hit is drawn. 0 when the actor is unknown.</summary>
    public int PendingHPRaw(ulong instanceId)
        => this.world.Actors.Find(instanceId)?.PendingHPRaw ?? 0;

    /// <summary>Status ids announced against an actor but not applied yet.</summary>
    public uint[] PendingStatuses(ulong instanceId)
    {
        var a = this.world.Actors.Find(instanceId);
        if (a == null || a.PendingStatuses.Count == 0)
            return [];
        var ids = new uint[a.PendingStatuses.Count];
        for (var i = 0; i < ids.Length; ++i)
            ids[i] = a.PendingStatuses[i].StatusId;
        return ids;
    }

    /// <summary>
    /// Every party member's HP after announced effects land, indexed by party slot; <c>int.MinValue</c>
    /// for an empty or unresolvable slot.
    ///
    /// <para>Party-shaped because that is the question a healer actually asks — "who is about to be low"
    /// is one call rather than eight, and the answer has to be comparable across members to be useful.
    /// Slots are the game's party-list order; the local player is not reliably slot 0.</para>
    /// </summary>
    public int[] PartyPendingHP()
    {
        var res = new int[PartyState.MaxSlots];
        for (var i = 0; i < PartyState.MaxSlots; ++i)
        {
            var a = this.world.Party.Actor(i);
            res[i] = a != null ? a.PendingHPRaw : int.MinValue;
        }
        return res;
    }

    /// <summary>Seconds until the soonest predicted damage of <paramref name="type"/>, or NaN if none is
    /// known to be coming.</summary>
    private float SecondsUntilDamage(AIHints.PredictedDamageType type)
    {
        if (!this.HasSolution)
            return float.NaN;
        var now = this.world.CurrentTime;
        var soonest = DateTime.MaxValue;
        foreach (var (_, activation, t, _) in this.hints.PredictedDamage)
            if (t == type && activation < soonest)
                soonest = activation;
        return soonest == DateTime.MaxValue ? float.NaN : MathF.Max((float)(soonest - now).TotalSeconds, 0f);
    }

    /// <summary>Seconds until the next raidwide, or NaN. Mitigation timing.</summary>
    public float SecondsUntilRaidwide => this.SecondsUntilDamage(AIHints.PredictedDamageType.Raidwide);

    /// <summary>
    /// The action announcing the raidwide <see cref="SecondsUntilRaidwide"/> times, or 0 when none is coming or
    /// its producer cannot name one. That is the cast on the boss's bar where there is one (for a visual cast
    /// followed by an instant hit, the visual), else the hit itself. A consumer reads it to tell raidwides
    /// apart: Durga's Atomic Ray (49272) is one a familiar's Cover does not take.
    /// </summary>
    public uint NextRaidwideActionId
    {
        get
        {
            if (!this.HasSolution)
                return 0u;
            var soonest = DateTime.MaxValue;
            var action = 0u;
            foreach (var (_, activation, t, a) in this.hints.PredictedDamage)
                if (t == AIHints.PredictedDamageType.Raidwide && activation < soonest)
                {
                    soonest = activation;
                    action = a;
                }
            return action;
        }
    }

    /// <summary>Seconds until the next tankbuster, or NaN.</summary>
    public float SecondsUntilTankbuster => this.SecondsUntilDamage(AIHints.PredictedDamageType.Tankbuster);

    /// <summary>Seconds until the next shared/stack damage, or NaN.</summary>
    public float SecondsUntilSharedDamage => this.SecondsUntilDamage(AIHints.PredictedDamageType.Shared);

    /// <summary>
    /// Party-slot bitmask of who the next tankbuster is aimed at, or 0 when none is known.
    ///
    /// <para>This is the half a tank swap is actually decided from. A timer says "mitigate"; the mask says
    /// "it is aimed at the main tank again, so the off-tank should provoke". Slots are Minerva's party
    /// slots, which are the game's party-list order — note that the local player is NOT reliably slot 0.</para>
    /// </summary>
    public uint NextTankbusterTargets
    {
        get
        {
            if (!this.HasSolution)
                return 0u;
            var soonest = DateTime.MaxValue;
            BitMask mask = default;
            foreach (var (players, activation, t, _) in this.hints.PredictedDamage)
                if (t == AIHints.PredictedDamageType.Tankbuster && activation < soonest)
                {
                    soonest = activation;
                    mask = players;
                }
            return (uint)mask.Raw;
        }
    }

    /// <summary>
    /// Seconds until a hit the LOCAL player can only live through with an invulnerability, or NaN when none is coming
    /// or it is aimed at someone else. Published as Minerva.Hints.SecondsUntilInvulnerability.
    /// <para>A rotation presses its invulnerability on low health, and a hit of several times a tank's health kills
    /// before health is ever low: the Final Verse (Quantum)'s Spinelash did 0.8M-3.4M to the toon in front
    /// (2026-11-26 to 2026-11-28). Unlike the tankbuster timer this one is per player, so a damage dealer's client
    /// answers NaN for the tank's hit.</para>
    /// </summary>
    public float SecondsUntilInvulnerability => this.SecondsUntilDamageOnMe(AIHints.PredictedDamageType.Invulnerability);

    /// <summary>The fight in progress calls the tank's long cooldowns itself (<see cref="AIHints.TankCooldownsOnCall"/>).</summary>
    public bool TankCooldownsOnCall => this.HasSolution && this.hints.TankCooldownsOnCall;

    /// <summary>
    /// Seconds until a tankbuster aimed at the LOCAL player, or NaN when none is coming or it is aimed at someone
    /// else. Published as Minerva.Hints.SecondsUntilTankbusterOnMe.
    /// <para><see cref="SecondsUntilTankbuster"/> answers for anyone's, which is what a healer wants. A tank's own
    /// mitigation wants this one: the Final Verse (Quantum)'s Spinelash is survived on mitigation, the invulnerability
    /// being kept for Manifold Lashings 36s later (the user, 2026-11-28).</para>
    /// </summary>
    public float SecondsUntilTankbusterOnMe => this.SecondsUntilDamageOnMe(AIHints.PredictedDamageType.Tankbuster);

    private float SecondsUntilDamageOnMe(AIHints.PredictedDamageType type)
    {
        if (!this.HasSolution)
            return float.NaN;
        var pc = this.world.Party.Player();
        var slot = pc != null ? this.world.Party.FindSlot(pc.InstanceID) : -1;
        if (slot < 0)
            return float.NaN;
        var soonest = DateTime.MaxValue;
        foreach (var (players, activation, t, _) in this.hints.PredictedDamage)
            if (t == type && players[slot] && activation < soonest)
                soonest = activation;
        return soonest == DateTime.MaxValue ? float.NaN : MathF.Max((float)(soonest - this.world.CurrentTime).TotalSeconds, 0f);
    }

    /// <summary>
    /// Is that world position clear of everything the active module currently forbids? Published over IPC
    /// for consumers deciding where to stand — a revival routine picking a spot to raise from.
    /// <para>Answers about now, not about the length of a cast; pair it with <see cref="MaxCastTime"/>,
    /// which is the one that knows how long the spot stays good.</para>
    /// </summary>
    public bool IsPositionSafe(System.Numerics.Vector3 to)
        => !this.HasSolution || this.hints.IsPositionSafe(new WPos(to.X, to.Z));

    /// <summary>As <see cref="IsPositionSafe"/>, and the straight line there does not leave the arena.</summary>
    public bool IsDashSafe(System.Numerics.Vector3 from, System.Numerics.Vector3 to)
        => !this.HasSolution || this.hints.IsDashSafe(new WPos(from.X, from.Z), new WPos(to.X, to.Z));

    /// <summary>Seconds from now, floored at zero. NaN means "no such thing is coming", which a consumer
    /// tests with a single <c>float.IsNaN</c> rather than agreeing on a sentinel.</summary>
    private static float Countdown(DateTime? at, DateTime now)
        => at is { } t ? MathF.Max((float)(t - now).TotalSeconds, 0f) : float.NaN;

    /// <summary>
    /// What to keep uptime on: whatever the fight says to attack if it says anything, then the boss when a
    /// module names one, otherwise whatever the player has targeted. The last case is the whole of
    /// unscripted content, where the dodge previously had no reason to stay near anything and would
    /// happily leave the pull to sidestep a puddle.
    ///
    /// <para><b>Why the forced target comes first.</b> Some fights are not won by hitting the boss. Tiny
    /// Terror wants a particular arcane sphere killed; the module knows which one and says so on the radar
    /// in words. Before this, that never reached the movement system: <see cref="AIHints.ForcedTarget"/>
    /// was written by several modules and read by nothing, so auto-move kept walking back to the boss and
    /// sat there reporting "no imminent danger" while the objective went untouched. Uptime means uptime on
    /// the right thing.</para>
    ///
    /// <para>A dead or despawned forced target is ignored rather than honoured, so a module that forgets to
    /// clear one cannot strand the player next to a corpse.</para>
    /// </summary>
    private Actor? UptimeTarget(ModuleBase? module, Actor pc)
    {
        // the choice itself lives in Core (UptimeTargeting) so it can be tested; only the floor raycast stays here.
        // Before its fight starts a loaded module is trash: follow what is fighting us, and only with nothing engaged
        // the boss, which is how a Duty Support party's pull gets named (UptimeTargeting.Pulls).
        var pulled = InCharge(module, pc);
        var target = UptimeTargeting.Choose(
            this.hints,
            this.world.Actors.Find(pc.TargetID),
            pulled ? module!.PrimaryActor : null,
            pulled,
            this.config.UptimeFollowsOwnTarget,
            () => this.PrioritisedTarget(pc),
            own => this.ReachableOnThisFloor(pc, own),
            () => this.EngagedTarget(pc)
                ?? (!pulled && module is { OpenField: false, PrimaryActor: { IsDeadOrDestroyed: false } boss } && !this.hints.IsForbiddenTarget(boss) ? boss : null));
        // A boss out in the open that nobody has pulled is not walked up to, the player's own target or not: walking
        // into it is how it gets started (ModuleBase.OpenField).
        if (module is { OpenField: true, Pulled: false } && target == module.PrimaryActor)
            return null;
        return target != null && this.encounterGround?.Contains(target.Position) != true && this.InTheFight(module, pc, target) ? target : null;
    }

    /// <summary>
    /// The enemy the module's priorities say to be on: among the highest-priority legal ones, the player's
    /// own target if it is one (Daedalus applies the same list), else the nearest. Null when nothing is
    /// raised above the default, so an ordinary boss fight still keys on the primary actor.
    /// <para>Alexander, 2026-09-06: Perfect Defense made the boss invincible and four adds priority 1;
    /// Daedalus switched to the adds, and the walk-back kept the character at the boss, so the adds got
    /// three Tomahawks in forty seconds.</para>
    /// </summary>
    private Actor? PrioritisedTarget(Actor pc)
    {
        var best = this.hints.BestPrioritisedTarget(pc.Position, pc.TargetID, this.lastPrioritised);
        this.lastPrioritised = best?.InstanceID ?? 0ul;
        return best;
    }

    /// <summary>
    /// Whether the edge of <paramref name="target"/>'s hitbox can be walked to on the floor the player is on.
    /// Checked at the hitbox edge rather than the centre, because a huge boss (Shinryu is R22, its wings R15) often
    /// has its centre hanging over the void while its edge is well inside the arena. Height alone is the wrong test
    /// for the same reason: a flying boss can be far above the floor and still be the thing to stand under. What
    /// this rejects is a target on another floor or platform, which would otherwise be chased in X/Z straight off an
    /// edge. Rejected means "fall through to the boss", i.e. the behaviour before the own-target rule existed.
    /// </summary>
    private bool ReachableOnThisFloor(Actor pc, Actor target)
    {
        // same trust the dodge's own floor probe gets: where collision misreads the zone, don't let it veto
        if (this.floorProbeDistrusted || GameData.IsDeepDungeon(this.world.CurrentCFCID))
            return true;
        if (UptimeTargeting.HitboxEdge(pc.Position, target) is not { } edge)
            return true;
        var from = new Vector3(pc.PosRot.X, pc.PosRot.Y, pc.PosRot.Z);
        return GameData.PathHasFloor(from, new Vector3(edge.X, pc.PosRot.Y, edge.Z));
    }

    private readonly TargetSettle targetSettle = new();

    /// <summary>The configured band for a role: tanks and melee share one; healers, casters and physical ranged each
    /// have their own in a boss fight and none out of one (<see cref="BacklineBand"/>) -- and a boss-fight band never asks
    /// for more distance from the boss than the rest of the party is keeping.</summary>
    private RangeBand BandFor(Actor pc, Role role, Actor target, bool bossFight)
    {
        if (role is Role.Tank or Role.Melee)
            return new RangeBand(0f, this.config.MeleeBandPreferred, this.config.MeleeBandMax);
        if (!bossFight)
            return RangeBand.TrashReach;   // reach only: following the group here would walk a caster into the pack

        // A role-play kit can make a character ranged whatever its job; it plays as a caster.
        var category = role == pc.Role ? pc.Class.GetClassCategory() : ClassCategory.Caster;
        var band = BacklineBand.For(category, bossFight,
            new RangeBand(this.config.HealerBandMin, this.config.HealerBandPreferred, this.config.HealerBandMax),
            new RangeBand(this.config.CasterBandMin, this.config.CasterBandPreferred, this.config.CasterBandMax),
            new RangeBand(this.config.PhysRangedBandMin, this.config.PhysRangedBandPreferred, this.config.PhysRangedBandMax));
        return band.FollowGroup(RangeBand.GroupDistance(this.GroupPositions(pc), target.Position, target.HitboxRadius));
    }

    /// <summary>How many other players are in the party, living or dead. The alliance is not counted, nor are the
    /// Trust and Duty Support NPCs seated in the party (<see cref="NpcPartyMembers"/> counts those).</summary>
    private int OtherPlayers(Actor pc)
    {
        var n = 0;
        foreach (var member in this.world.Party.WithoutSlot(includeDead: true, excludeAlliance: true, excludeNPCs: true))
            if (member.InstanceID != pc.InstanceID && member.Type == ActorType.Player)
                ++n;
        return n;
    }

    /// <summary>How many NPC party members are here -- Trust and Duty Support, the game's BattleNpc subkind 9
    /// (<see cref="ActorType.Buddy"/>), which Daedalus keys its Trust allies on too. They are a group for the band, but
    /// they do not pull.</summary>
    private int NpcPartyMembers()
    {
        var n = 0;
        foreach (var actor in this.world.Actors)
            if (actor.Type == ActorType.Buddy)
                ++n;
        return n;
    }

    /// <summary>Where the rest of the party stands: players only, living, and this party only -- an alliance in
    /// Bozja or Occult Crescent is not the group a caster should keep with, and neither is an NPC standing in.</summary>
    private List<WPos> GroupPositions(Actor pc)
    {
        var positions = new List<WPos>();
        foreach (var member in this.world.Party.WithoutSlot(includeDead: false, excludeAlliance: true, excludeNPCs: true))
            if (member.InstanceID != pc.InstanceID && member.Type == ActorType.Player)
                positions.Add(member.Position);
        return positions;
    }

    /// <summary>The enemy this picked last frame, so a tie between two mobs standing together stays where it was.</summary>
    private ulong lastPrioritised;

    /// <summary>What to walk to in trash when nothing is targeted: the nearest thing already in the fight.</summary>
    private Actor? EngagedTarget(Actor pc)
    {
        var best = this.hints.BestEngagedTarget(pc.Position, pc.TargetID, this.lastEngaged);
        this.lastEngaged = best?.InstanceID ?? 0ul;
        return best;
    }

    private ulong lastEngaged;

    /// <summary>
    /// How far the dodge will walk to regain uptime when nothing authored says where the fight is. A FATE
    /// that starts nearby puts its boss in the actor table long before it is on screen, and "regain uptime"
    /// on a boss ninety yalms away is a run across the map -- which is what happened. Travel is not the
    /// dodge's job: inside this range you are in the fight, beyond it you are not.
    /// </summary>
    private const float UptimeLeash = TrashHorizon;

    /// <summary>
    /// Uptime is only worth regaining when the character is already in the fight. With an authored arena
    /// that means standing inside it: a boss module activates the moment its boss is in the actor table,
    /// which in the open world is well outside the arena. Without one (trash, or an open-world FATE whose
    /// bound is the FATE ring, which can be a hundred yalms across) it means the target is within the leash.
    /// The danger dodge is untouched either way; this only decides whether to walk <i>towards</i> something.
    /// </summary>
    private static bool InCharge(ModuleBase? module, Actor pc) => module != null && module.InCharge(pc.Position);

    private bool InTheFight(ModuleBase? module, Actor pc, Actor target)
    {
        // the arena is the leash for the boss's fight, or for walking to its boss; trash before it keeps the plain one
        if (module != null && module is not OpenWorldFate && (module.Pulled || target == module.PrimaryActor))
            return module.Bounds.Contains(module.Center, pc.Position);

        // A pulled boss out in the open that this character was already in reach of is followed further: it moves,
        // and a charge leaves the far side of its party past the plain leash (UptimeTargeting.LeashFor).
        var openBoss = module is OpenWorldFate { Pulled: true } && target == module.PrimaryActor;
        var leash = UptimeTargeting.LeashFor(UptimeLeash, openBoss && target.InstanceID == this.followedOpenBoss);
        var inside = (target.Position - pc.Position).LengthSq() <= leash * leash;
        if (openBoss)
            this.followedOpenBoss = inside ? target.InstanceID : 0ul;
        return inside;
    }

    /// <summary>The pulled open-field boss this character was last in the leash of, 0 for none.</summary>
    private ulong followedOpenBoss;

    /// <summary>Every place an actor stands is, by definition, ground. Cheapest possible arena survey.</summary>
    private void ObserveFootprint(Actor pc)
    {
        this.footprint.EnterZone(this.world.CurrentZone);
        if (this.voidsZone != this.world.CurrentZone)
        {
            this.voidsZone = this.world.CurrentZone;
            this.knownVoids.Clear(); // a hole in the last arena says nothing about this one
            this.stuckDodge.Clear();
            this.floorProbeStoodDown = false; // re-evaluate the probe fresh in the new zone (fresh stand-down signal)
            this.floorProbeDistrusted = false;
            this.probeRejectStreak = 0;
            this.knownGround.Reset();
        }

        var playerY = pc.PosRot.Y;
        foreach (var a in this.world.Actors)
        {
            if (a.IsDeadOrDestroyed || a.Type is not (ActorType.Player or ActorType.Enemy or ActorType.Buddy))
                continue;
            this.footprint.Observe(a.Position, a.PosRot.Y - playerY);
            if (MathF.Abs(a.PosRot.Y - playerY) <= ArenaFootprint.SameFloorTolerance)
            {
                this.knownGround.Observe(a.Position);
                // somebody standing in a "hole" settles it: the probe was wrong there
                for (var i = this.knownVoids.Count - 1; i >= 0; --i)
                    if ((this.knownVoids[i] - a.Position).LengthSq() < VoidRadius * VoidRadius)
                        this.knownVoids.RemoveAt(i);
            }
        }
        // last, so ground that filled and started over partway through the loop (KnownGround.Observe) still has the
        // character's own cell this frame
        this.knownGround.Observe(pc.Position);
    }

    /// <summary>How many times a frame we will ask the floor and re-solve before giving up and holding.</summary>
    private const int MaxFloorRetries = 3;

    /// <summary>Remembered holes are marked this wide, so the re-solve steps past rather than one cell over.</summary>
    private const float VoidRadius = 2f;

    /// <summary>Zones do not sprout new holes mid-fight; this is only a cap on unbounded growth.</summary>
    private const int MaxRememberedVoids = 64;

    /// <summary>
    /// Refuse a destination the character would fall from, and remember why.
    /// <para>The probe is the backstop the footprint cannot be: an observed extent is a rectangle, and a
    /// rectangle drawn round a donut arena declares the hole in the middle to be solid. Asking the floor
    /// catches that, and catches a gap on the way as well as at the end.</para>
    /// <para>A hole found once is kept as a temporary obstacle for the rest of the zone. It is a fact about
    /// the map rather than about this moment, so the next solve routes round it without another probe, and
    /// the guess converges instead of rediscovering the same ledge every pull.</para>
    /// </summary>
    private SafeSpot RejectFloorless(Actor pc, SafeSpot spot, DateTime now, float margin, UptimeGoal? goal, float horizon)
    {
        if (!spot.NeedToMove || !spot.Found)
            return spot;

        // Deep dungeons have walls, not ledges: nothing here for the probe to catch, and on 2026-09-06 it
        // held the dodge still inside a Nerve Gas cone instead (Orthos 21-30: "no floor along the path"
        // on every frame of a flat floor). A probe that has already refused every frame is off for the zone.
        if (this.floorProbeDistrusted || GameSync.GameData.IsDeepDungeon(this.world.CurrentCFCID))
            return spot;

        var from = pc.PosRot;

        // Sanity-check the probe against the one spot we know is standable: the one being stood on. If the
        // collision query disagrees with that, it is wrong here -- wrong ray, unloaded geometry, a zone it
        // cannot answer for -- and every cell would read as a hole, which stops the dodge dead. Trusting a
        // broken probe is worse than not having one, so stand down rather than freeze.
        if (!GameSync.GameData.HasFloorAt(from.X, from.Z, from.Y))
        {
            // instrumentation: only log the transition so a live pull can tell "stood down" from "never ran",
            // without spamming a line every frame the probe is miscalibrated for this zone
            if (!this.floorProbeStoodDown)
            {
                Service.Log.Information("Minerva floor probe: STOOD DOWN — no floor detected under the player's own feet (miscalibrated ray or unloaded collision); floor checks disabled until it reads floor again.");
                this.floorProbeStoodDown = true;
            }
            return spot;
        }
        if (this.floorProbeStoodDown)
        {
            Service.Log.Information("Minerva floor probe: RECOVERED — floor detected under the player's feet; floor checks re-enabled.");
            this.floorProbeStoodDown = false;
        }

        for (var attempt = 0; attempt < MaxFloorRetries; ++attempt)
        {
            if (RouteHasFloor(from, spot))
                return spot;

            // instrumentation: the probe caught a ledge — a discrete, low-frequency event worth a line each
            Service.Log.Information($"Minerva floor probe: REJECTED dodge target {spot.Target} — no floor along the path (attempt {attempt + 1}/{MaxFloorRetries}); re-solving around the void.");

            // A ledge is found once and remembered; the next solve routes round it. A probe that refuses
            // frame after frame is misreading the zone (Orthos, 2026-09-06: the same target refused thirty
            // times a second for six seconds while the party walked all over it), and every refusal it
            // remembered is a fake hole. Stand down for the zone and forget them.
            this.probeRejectStreak = (now - this.probeLastReject).TotalSeconds <= 0.25 ? this.probeRejectStreak + 1 : 1;
            this.probeLastReject = now;
            if (this.probeRejectStreak >= 30)
            {
                Service.Log.Information($"Minerva floor probe: STOOD DOWN — {this.probeRejectStreak} refusals in a row on ground nobody fell from; misreading this zone, floor checks off until the next one.");
                this.floorProbeDistrusted = true;
                this.knownVoids.Clear();
                return spot;
            }
            this.RememberVoid(spot.Target);
            this.hints.TemporaryObstacles.Add(new SDCircle(spot.Target, VoidRadius));
            spot = ArenaPathfinder.Solve(this.hints, now, horizonSeconds: horizon, safetyMargin: margin, goal: goal,
                clearanceLead: Math.Clamp(this.config.AutoDodgeClearanceLead, 0f, 5f));
            if (!spot.NeedToMove || !spot.Found)
                return spot;
        }

        // three answers in a row over the void: holding beats walking off, even inside an AOE
        Service.Log.Information("Minerva floor probe: HELD — three floorless answers in a row; holding position rather than dodging off the edge.");
        return SafeSpot.Stay;
    }

    /// <summary>
    /// Is there floor along every leg the character will actually walk?
    ///
    /// <para>Probing the straight line to the destination was right while the mover was handed a single
    /// point. It stopped being right once the route is handed over in full: a path that bends around an
    /// AOE can cross a ledge the chord never touches, and can equally avoid one the chord runs straight
    /// over -- the first walks the character off the edge, the second refuses a destination that was fine.
    /// Falls back to the chord when no route was computed, which is what the direct-steering path walks.</para>
    /// </summary>
    private bool RouteHasFloor(Vector4 from, SafeSpot spot)
    {
        var at = new Vector3(from.X, from.Y, from.Z);
        if (spot.Route is not { Count: > 0 } route)
            return this.SegmentHasFloor(at, new Vector3(spot.Target.X, from.Y, spot.Target.Z));

        for (var i = 0; i < route.Count; ++i)
        {
            var next = new Vector3(route[i].X, from.Y, route[i].Z);
            if (!this.SegmentHasFloor(at, next))
                return false;
            at = next;
        }
        return true;
    }

    /// <summary>One leg of the walk, sampled every four yalms like <see cref="GameSync.GameData.PathHasFloor"/>,
    /// except that a sample on ground somebody has stood on is ground whatever the ray says.</summary>
    private bool SegmentHasFloor(Vector3 from, Vector3 to)
    {
        var dx = to.X - from.X;
        var dz = to.Z - from.Z;
        var dist = MathF.Sqrt((dx * dx) + (dz * dz));
        var steps = Math.Clamp((int)MathF.Ceiling(dist / 4f), 1, 8);
        for (var i = 1; i <= steps; ++i)
        {
            var t = (float)i / steps;
            var x = from.X + (dx * t);
            var z = from.Z + (dz * t);
            if (this.knownGround.Contains(new WPos(x, z)))
                continue;
            if (!GameSync.GameData.HasFloorAt(x, z, from.Y))
                return false;
        }
        return true;
    }

    private void RememberVoid(WPos p)
    {
        for (var i = 0; i < this.knownVoids.Count; ++i)
            if ((this.knownVoids[i] - p).LengthSq() < VoidRadius * VoidRadius)
                return;
        if (this.knownVoids.Count < MaxRememberedVoids)
            this.knownVoids.Add(p);
    }

    /// <summary>Re-apply the holes learned so far. Cleared with the footprint on a zone change.</summary>
    private void ApplyKnownVoids()
    {
        for (var i = 0; i < this.knownVoids.Count; ++i)
            this.hints.TemporaryObstacles.Add(new SDCircle(this.knownVoids[i], VoidRadius));
    }

    /// <summary>
    /// Work out where a gaze wants the character pointed, and turn there when asked to.
    /// <para>Facing is its own axis: a gaze does not care where you stand, and the dodge does not care
    /// where you look, so this runs alongside the pathfinder rather than through it. Turning is only
    /// issued when the current facing is actually unsafe, so a correct facing is never nudged.</para>
    /// </summary>
    /// <summary>How long an unchanged answer may be reused before it is worked out again.</summary>
    private const double ResolveInterval = 0.08d;

    /// <summary>How far the character may drift from where a solve was made before it is redone.</summary>
    private const float ResolveDrift = 1.5f;

    /// <summary>
    /// The pathfinder's answer, worked out afresh only when something that could change it has changed.
    ///
    /// <para>Solving is by far the most expensive thing Minerva does per frame, and it scales with the
    /// square of the arena and the number of zones: Familiar Tactics, 2026-09-19, eight rolling puddles
    /// publishing three lookahead sweeps each -- 36 zones over a 29.5y arena -- costs 31ms a frame, and
    /// there are two clients on the machine. Re-deriving the same answer sixty times a second is what
    /// makes a mechanic-heavy pull unplayable, not the answer itself.</para>
    ///
    /// <para>What forces a fresh solve is anything that can make the old one wrong: a zone appearing,
    /// resolving or changing hands, the character drifting away from where the answer was worked out, or
    /// the chosen spot no longer being safe. Failing all of those it is redone on a deadline anyway, so a
    /// reused answer is never more than a fraction of a second old -- less than the clearance lead the
    /// dodge already leaves itself, and far less than the frame it buys back.</para>
    /// </summary>
    private SafeSpot SolveOrReuse(Actor pc, DateTime now, float horizon, float margin, UptimeGoal? goal, float moveSpeed, float lead)
    {
        var zones = ZoneSignature(this.hints, now);
        var reuse = this.haveLastSolve
            && zones == this.lastSolveZones
            && (now - this.lastSolveAt).TotalSeconds < ResolveInterval
            && (pc.Position - this.lastSolvePlayer).LengthSq() < ResolveDrift * ResolveDrift
            && !(this.lastSolve.Found && this.hints.InImminentDanger(this.lastSolve.Target, now.AddSeconds(horizon + lead), margin));

        if (!reuse)
        {
            this.lastSolve = ArenaPathfinder.Solve(this.hints, now, horizonSeconds: horizon, safetyMargin: margin, goal: goal, moveSpeed: moveSpeed, clearanceLead: lead);
            this.lastSolveAt = now;
            this.lastSolveZones = zones;
            this.lastSolvePlayer = pc.Position;
            this.haveLastSolve = true;
        }

        return this.lastSolve;
    }

    /// <summary>
    /// A cheap stand-in for "the danger has not changed": how many zones there are, roughly how long each
    /// has left, and who owns it. It deliberately does not read the shapes, which are rebuilt every frame
    /// and would never compare equal; a zone that only moves is caught by the deadline instead.
    ///
    /// <para>Time left, not the activation itself. Plenty of components stamp their activation from the
    /// clock on every frame -- Familiar Tactics' puddles publish <c>World.FutureTime(1.5)</c> each time
    /// they are asked -- so an absolute activation is a different number every frame and nothing would
    /// ever match. Quarter-second buckets of the remaining time hold still for those, and still tick over
    /// for a zone whose activation really is fixed, which is the one that needs re-deciding as it nears.</para>
    /// </summary>
    private static ulong ZoneSignature(AIHints hints, DateTime now)
    {
        var s = 1469598103934665603ul ^ (ulong)hints.ForbiddenZones.Count;
        for (var i = 0; i < hints.ForbiddenZones.Count; ++i)
        {
            var z = hints.ForbiddenZones[i];
            var left = Math.Clamp((z.Activation - now).TotalSeconds, -1d, 60d);
            s = (s ^ (ulong)(long)(left * 4d + 8d)) * 1099511628211ul;
            s = (s ^ z.Source) * 1099511628211ul;
        }
        return s;
    }

    /// <summary>How far a keep-moving step goes. Far enough that the character is unambiguously walking,
    /// short enough that it stays in the pocket of floor the dodge already judged safe.</summary>
    private const float PacingStep = 4f;

    /// <summary>Where the last pacing step was sent, so the next one goes somewhere else.</summary>
    private WPos pacingTarget;

    /// <summary>
    /// Walk on the spot when the mechanic punishes standing still.
    ///
    /// <para>This is the other half of a stop-and-go pair. The stop half has always worked, because
    /// holding position is what the dodge does when told not to move; the move half was recorded as a
    /// special mode and then ignored, so the character stood through it -- nothing about the ground was
    /// dangerous, so the solve said stay, and standing is exactly what kills you.</para>
    ///
    /// <para>Only when the solve has nothing better to do: real danger still decides where to go, and a
    /// dodge already under way is already movement. Steps are short and re-aimed as each is reached, and
    /// every candidate is tested against the same danger and bounds the solve used -- pacing must not walk
    /// anyone into an AOE to satisfy a debuff.</para>
    /// </summary>
    private SafeSpot KeepMoving(Actor pc, DateTime now, float margin, float lookahead)
    {
        if (!this.hints.MustKeepMoving(now) || this.Current.NeedToMove)
            return this.Current;

        var deadline = now.AddSeconds(lookahead);
        var arrived = this.pacingTarget != default && (pc.Position - this.pacingTarget).LengthSq() < 1f;
        if (this.pacingTarget != default && !arrived && this.Walkable(this.pacingTarget, deadline, margin))
            return new SafeSpot { NeedToMove = true, Found = true, Target = this.pacingTarget };

        // Eight headings, furthest-from-here first so the character actually travels rather than shuffling
        // between two touching cells.
        var best = default(WPos);
        var bestScore = float.MinValue;
        for (var i = 0; i < 8; ++i)
        {
            var candidate = pc.Position + (new Angle(i * (Angle.TwoPI / 8f)).ToDirection() * PacingStep);
            if (!this.Walkable(candidate, deadline, margin))
                continue;
            var score = this.pacingTarget == default ? 1f : (candidate - this.pacingTarget).Length();
            if (score > bestScore)
            {
                bestScore = score;
                best = candidate;
            }
        }

        if (bestScore == float.MinValue)
            return this.Current;   // boxed in: standing still is bad, walking into an AOE is worse

        this.pacingTarget = best;
        return new SafeSpot { NeedToMove = true, Found = true, Target = best };
    }

    private bool Walkable(WPos p, DateTime deadline, float margin)
        => this.hints.Bounds.Contains(this.hints.Center, p) && !this.hints.InImminentDanger(p, deadline, margin);

    private void ResolveFacing(Actor pc, DateTime deadline)
    {
        this.gazeTurnNow = pc.Rotation;

        if (this.hints.ForbiddenDirections.Count == 0)
        {
            this.EndGazeTurn();
            return;
        }

        this.FacingConstrained = true;

        if (!this.hints.TryFindBestFacing(deadline, pc.Rotation, out var facing, out var gazesHit))
            return;

        // No fully safe heading is a normal late-fight state here, not a failure — Eye to Eye's orbs sit
        // at the arena corners and compress their timings as the fight runs on, until four are looking at
        // once and every heading is covered. Turn to the least-bad one anyway: standing still because
        // nothing is perfect means eating all of them instead of one.
        this.FacingImpossible = gazesHit > 0;

        // already clear: TryFindSafeFacing hands back the preferred facing untouched in that case
        if (facing.AlmostEqual(pc.Rotation, 0.01f))
        {
            this.EndGazeTurn();
            return;
        }

        this.SafeFacing = facing;
        if (!this.config.AutoFaceGazes)
            return;

        // Once per episode, not once per frame. Cancelling the auto-attack is a game call and the turn
        // takes several frames to interpolate, so calling both sixty times a second is how a gaze fight
        // ends up looking like a seizure. Re-issuing the heading IS per frame and has to be: the rotation
        // auto-faces the target on every action and would otherwise turn the character straight back.
        if (!this.turningForGaze)
        {
            this.turningForGaze = true;
            this.gazeFaceIssues = 0;
            this.gazeTurnStarted = this.world.CurrentTime;
            this.gazeTurnFrom = pc.Rotation;
            Service.Log.Information($"Minerva gaze: turning away from {this.hints.ForbiddenDirections.Count} arc(s) to {facing.Deg:0} degrees ({(gazesHit > 0 ? $"no clear heading, {gazesHit} still on us" : "clear heading")}).");
        }

        // Every frame, both of them. Suppressing the auto-attack is not a one-off announcement: the swing
        // re-faces the character at the target it is hitting, so the moment it resumes it undoes the turn,
        // and the log line is the only thing that belonged once per episode. Moving this call out with the
        // logging cost the turn entirely -- Eye to Eye, 2026-09-06: 166 facings issued over 3.8 seconds
        // and the character did not rotate by a single degree, then took the gaze at 7 degrees off it.
        GameData.StopAutoAttack();
        ++this.gazeFaceIssues;
        this.movement.Face(facing);
    }

    /// <summary>Close a turn episode and say how it went: a heading that had to be re-issued hundreds of
    /// times was being fought for, which is what a rotation auto-facing the boss does to a gaze turn.</summary>
    private void EndGazeTurn()
    {
        if (!this.turningForGaze)
            return;
        this.turningForGaze = false;
        var held = (this.world.CurrentTime - this.gazeTurnStarted).TotalSeconds;
        var turned = Math.Abs((this.gazeTurnNow - this.gazeTurnFrom).Normalized().Deg);
        Service.Log.Information($"Minerva gaze: facing released after {held:0.0}s; the heading was re-issued {this.gazeFaceIssues} time(s) and the character turned {turned:0} degree(s).");
    }

    /// <summary>
    /// Ask for a specific side for the next few seconds — a rotation saying "my next GCD wants rear".
    /// <para>Expires on its own rather than needing a matching release: a rotation that swaps target, dies,
    /// or is switched off mid-GCD would otherwise pin the character behind a boss forever. The caller
    /// re-asserts each time it still wants it, which is also what makes a dropped IPC call harmless.</para>
    /// </summary>
    public void RequestPositional(Positional sides, double seconds)
    {
        this.requestedPositional = sides;
        this.requestedUntil = this.world.CurrentTime.AddSeconds(Math.Clamp(seconds, 0d, 30d));
    }

    /// <summary>
    /// Stand still for the next few seconds even though there is uptime to be regained -- a rotation saying
    /// "I walked this healer to a corpse on purpose, stop bringing them back".
    ///
    /// <para>Only uptime movement yields; danger still moves the character. See the call site in
    /// <c>Update</c> for why, and <see cref="MaxCastTime"/>, which stops reading 0 while a hold is honoured
    /// because standing out of uptime is no longer something we are about to undo.</para>
    ///
    /// <para>Expires on its own, like <see cref="RequestPositional"/>, and for the same reason: a caller
    /// that crashes or abandons the cast must not be able to park the character indefinitely. Re-assert
    /// each frame you still want it. A later call replaces the deadline rather than extending it, so a
    /// caller may also shorten its own hold by asking for less.</para>
    /// </summary>
    public void RequestHold(double seconds)
        => this.holdUntil = this.world.CurrentTime.AddSeconds(Math.Clamp(seconds, 0d, 30d));

    /// <summary>
    /// Go and stand within <paramref name="range"/> yalms of a point for the next few seconds -- a rotation
    /// saying "I have to be near that": a dead healer with every healer down, and a Phoenix Down that reaches
    /// fifteen yalms (Appalling Behavior, 2026-09-25: both healers-to-be were out of range and the corpse lay
    /// there for three and a half minutes).
    ///
    /// <para>While it lasts it is the uptime goal, so the character walks in and then stays put rather than
    /// drifting back to the boss. Danger still wins: it is a goal, not a path, and the dodge keeps the character
    /// out of anything about to go off on the way and once there. Expires on its own and is re-asserted, like
    /// <see cref="RequestPositional"/>; asking for 0 seconds releases it.</para>
    /// </summary>
    public void RequestStandNear(WPos point, float range, double seconds)
    {
        this.standNearPoint = point;
        this.standNearRange = Math.Clamp(range, 1f, 30f);
        this.standNearUntil = this.world.CurrentTime.AddSeconds(Math.Clamp(seconds, 0d, 30d));
    }

    /// <summary>Whether a <see cref="RequestHold"/> is in force this frame.</summary>
    public bool HoldActive => this.holdUntil > this.world.CurrentTime;

    /// <summary>The side set in force right now: a live rotation request, else the configured preference.</summary>
    private Positional ActivePositional
        => this.requestedUntil > this.world.CurrentTime ? this.requestedPositional : this.config.DesiredPositional;

    /// <summary>Ground that fires within this many seconds is ground the dodge is leaving: a cast budget is not offered
    /// on it while a move off it waits on the current cast. The solver's own look-ahead for stepping off early.</summary>
    private const float DoomedGroundSeconds = 30f;

    /// <summary>How close counts as having arrived, in yards. Below the solver's one-yard cell.</summary>
    private const float ArrivedRange = 0.5f;

    /// <summary>
    /// How long a chosen destination is kept before a changed picture may replace it. Long enough that a
    /// solve which flips between two answers cannot shuffle the character on the spot, short enough that a
    /// genuinely new mechanic is still answered inside the clearance lead. Ground that is already lethal
    /// underfoot overrides it outright.
    /// </summary>
    private const float MinCommitSeconds = 0.5f;

    /// <summary>
    /// Keep walking to the spot we already chose, as long as it is still safe and we have not reached it.
    /// <para>The solver is stateless and re-rasterises the arena every frame, so as the player moves the
    /// "nearest safe cell" flips between neighbouring cells and the dodge stutters in place. Worse, a player
    /// standing outside an AOE but inside the safety margin satisfies "must move" and then "may stay" on
    /// alternate frames, which reads in game as pulsing — it looks like the AI cannot tell you are already
    /// clear. Committing to a destination until it is reached or genuinely becomes unsafe removes both.</para>
    /// </summary>
    private SafeSpot HoldCommitment(Actor pc, DateTime now, DateTime deadline, float margin, float moveSpeed, UptimeGoal? goal)
    {
        if (!this.Current.NeedToMove || !this.Current.Found)
        {
            this.committedTarget = null;
            this.committedRoute = null;
            return this.Current;
        }

        // A walk back to uptime is kept only while it still leads there (UptimeGoal.Supersedes). Only when nothing
        // threatens the character where it stands: during a dodge the fresh answer nearly always has the better
        // uptime, and trading on that would reopen the shuffle this hold exists to stop.
        var outdated = this.committedTarget is { } was && goal is { } g && g.Supersedes(this.Current.Target, was)
            && !this.hints.InImminentDanger(pc.Position, deadline, margin);

        if (this.committedTarget is { } prev && (prev - pc.Position).Length() > ArrivedRange && !outdated)
        {
            // The destination is still safe, and so is the way to it: keep going, along the route planned to it. The way
            // was the straight line, which crosses whatever the route bends round, so a route round a pool failed it at
            // once, the hold lapsed, and every frame took a fresh answer whose corners sat a yalm off the last. The
            // navmesh path was re-issued each time and the walk never got round: Rosa, 2026-10-25 21:28, planned north
            // of a Liquid Hell pool, drifted toward the end point and went through it. The same route is handed on
            // unchanged, so the follower keeps walking it.
            var ahead = this.committedRoute is { Count: > 0 } route ? ArenaPathfinder.RouteAhead(this.committedFrom, route, pc.Position) : null;
            // and still on the floor from where the character now is, which a knockback can change (RouteStaysOnFloor)
            var onFloor = ArenaPathfinder.RouteStaysOnFloor(this.hints, pc.Position, ahead is { Count: > 0 } ? ahead : [prev]);
            var clear = ahead is { Count: > 0 }
                ? ArenaPathfinder.RouteIsClear(this.hints, pc.Position, ahead, now, margin, moveSpeed)
                : this.WayStillClear(pc.Position, prev, now, margin, moveSpeed);
            if (!this.hints.InImminentDanger(prev, deadline, margin) && !this.hints.Misplaced(prev) && clear && onFloor)
                return this.Held(pc, prev, ahead);

            // Something changed -- but a fresh answer every frame is not a dodge, it is a character
            // shuffling on the spot. Familiar Tactics, 2026-09-06: after reaching one safe spot the solver
            // sent it twenty yalms east, then south, then back, a new target every 0.3s, and it was still
            // oscillating where it started when the cast landed. So hold the destination for a moment
            // longer unless the ground underfoot is the thing that is about to kill us, which always wins.
            if (onFloor && this.world.CurrentTime - this.committedAt < TimeSpan.FromSeconds(MinCommitSeconds)
                && !this.hints.InImminentDanger(pc.Position, deadline, margin)
                && !this.hints.InImminentDanger(prev, deadline, margin) && !this.hints.Misplaced(prev))
                return this.Held(pc, prev, ahead);
        }

        this.committedTarget = this.Current.Target;
        this.committedRoute = this.Current.Route;
        this.committedFrom = pc.Position;
        this.committedAt = this.world.CurrentTime;
        return this.Current;
    }

    /// <summary>The held destination, steered at the next corner of the route committed to, and handing the mover only
    /// the corners still ahead: the same points every frame until one is passed, so the navmesh path is re-issued only
    /// then. Not the whole route: a re-issue (a stall re-issues one) walked back to corners already passed, and Saar,
    /// 2026-10-25 21:41, rocked between (516.4,9.8) and (518.5,7.7) for six seconds short of the way round a pool.
    /// Without a route, straight at the destination as before.</summary>
    private SafeSpot Held(Actor pc, WPos target, List<WPos>? ahead)
    {
        if (ahead is not { Count: > 0 } || this.committedRoute == null)
            return this.Current with { Target = target, Direction = (target - pc.Position).Normalized() };
        var steer = ahead[^1];
        foreach (var corner in ahead)
        {
            if ((corner - pc.Position).Length() > ArrivedRange)
            {
                steer = corner;
                break;
            }
        }
        return this.Current with { Target = target, Direction = (steer - pc.Position).Normalized(), Waypoint = steer, Route = ahead };
    }

    /// <summary>
    /// Is the walk to a committed destination still clear, given when each bit of it fires?
    ///
    /// <para>The commitment exists so the dodge stops re-picking a cell every frame, and it checked that
    /// the destination was still safe -- but never the ground on the way to it. In a phase that spawns
    /// zones in waves, one appears across the path after the decision is made and the character walks
    /// straight through it while the endpoint stays perfectly safe. Ahead of the Competition, 2026-09-06:
    /// one decision at 149.93s, a two-second walk to (-65, 478), and a six-yalm circle spawned at
    /// (-73, 479.5) squarely across it. Two hits, a vulnerability stack each.</para>
    ///
    /// <para>Sampled every couple of yalms rather than swept: the question is only whether some piece of
    /// the walk fires before the character is past it, and the next frame re-solves anyway.</para>
    /// </summary>
    private bool WayStillClear(WPos from, WPos to, DateTime now, float margin, float moveSpeed)
        => this.hints.WalkIsClear(from, to, now, margin, moveSpeed);

    /// <summary>
    /// Hints for content with no module, from enemy cast bars. There is no arena to work with, so the dodge
    /// is given a circle around the player to solve inside — enough room to leave any cast it can see,
    /// without claiming to know where the floor ends.
    /// </summary>
    private bool BuildTrashHints(Actor pc)
    {
        // Built every frame trash mode is on, whether or not anything is telegraphed. It used to stand down when the
        // guesser had nothing to draw -- which is most of a trash pack -- and standing down meant no arena, no enemy
        // list and no uptime goal, so the character simply stopped where it was. BossmodReborn and veyn's BossMod both
        // keep a goal on the current target every frame, which is what makes them follow a mob around; this is the
        // same thing, inside the leash that <see cref="InTheFight"/> already applies.
        // A quest battle script needs the arena, the enemy list and the walk even with guessing off: it is the script,
        // not the guess, that plays the duty.
        var quest = this.config.PlaySoloDuties && this.modules.ActiveZoneModule is QuestBattle.QuestBattle;
        var guess = this.config.AutoHintsForTrash ? this.autoHints : null;
        if (guess == null && !quest)
            return false;

        this.hints.Clear();
        this.hints.PlayerPosition = pc.Position;

        // Prefer the arena we have watched people stand in over a window centred on the player. The window
        // is what walks you off a platform: stand on the edge and half of it is over the drop, so the far
        // side of an edge-hugging AOE reads as clear ground. An arena-centred box has no such far side.
        if (this.footprint.TryEstimate(pc.Position, out var center, out var bounds))
        {
            this.hints.Center = center;
            this.hints.Bounds = bounds;
        }
        else
        {
            this.hints.Center = pc.Position;
            this.hints.Bounds = new ArenaBoundsCircle(TrashHorizon);
        }

        // Whatever the box above says, the only ground we actually know about is ground somebody has stood
        // on. Without this the guess is free to steer into a wall, a ledge, or a critical engagement death
        // barrier, all of which look like clean floor to a rectangle. The party spreads out within seconds,
        // so this costs a little reach on arrival and nothing after that, and standing still for those few
        // seconds is much the cheaper mistake.
        // Not in a solo duty: there is no party to spread out, so the known ground is the character's own trail and
        // every mob off it is behind a wall. The Oracle of Light, newtoon1 2026-10-04: an archer on the slope 14y off
        // the road was Shield Lobbed for 30s and never walked to. The floor probe (RejectFloorless) still refuses a
        // ledge.
        this.hints.WalkableGround = GameData.IsSoloDuty(this.world.CurrentCFCID) ? null : this.knownGround;
        // Footprints alone bent every walk in Eureka along where the party had been (AIHints.WalkableMesh); there the
        // navmesh's reachable ground counts too.
        if (this.hints.WalkableGround != null)
            this.hints.WalkableMesh = this.meshGround.For(this.world.CurrentZone, pc.PosRot.XYZ());

        // Who there is to fight. Nothing else fills this without a module, so the walk back to uptime had only the
        // character's own game target to work from and modules' priority calls had nothing to act on. Enemies out of
        // combat come in as undesirable, so this can never read as "go and pull that" -- and so do those fighting
        // someone outside the party, which in the open world is most of what is in combat.
        this.hints.SeedPotentialTargets(this.world.Actors, id => this.world.Party.FindSlot(id) >= 0);

        if (guess != null && (guess.Count != 0 || guess.GazeCount != 0))
        {
            guess.AddForbiddenZones(this.hints, this.modules.ActiveZoneModule is { } zone ? zone.ReplacesGuess : null);
            guess.AddForbiddenDirections(this.hints, pc.Position);
        }

        this.ApplyKnownVoids();
        this.stuckDodge.Apply(this.hints, this.world.CurrentTime);
        this.ApplyEncounterGround(pc);
        return true;
    }

    /// <summary>
    /// A critical encounter's side of its wall (<see cref="CriticalEncounterGround"/>), as ground the dodge and the walk
    /// may not use: shut out of one that is running, its floor; waiting in one that is open to join, everything outside
    /// its circle.
    /// </summary>
    private void ApplyEncounterGround(Actor pc)
    {
        if (this.modules.ActiveModule is { } module && module.ShutOut(pc.Position))
        {
            this.encounterGround = CriticalEncounterGround.KeepOut(module);
        }
        else if (this.world.CurrentCFCID is 1018 or 1093) // Occult Crescent's two zones: the only join circles known
        {
            GameData.CriticalEncountersOpenToJoin(this.openEncounters);
            if (this.openEncounters.Count == 0)
                this.announcedEncounters.Clear();
            foreach (var open in this.openEncounters)
            {
                var circle = CriticalEncounterGround.JoinCircle(open.Id, open.MarkerCenter);
                if (this.announcedEncounters.Add(open.Id))
                {
                    // beside BOCCHI's [CriticalEncounterGeometry] line, this is what adds an encounter to the table
                    Service.Log.Information($"Minerva: critical encounter '{open.Name}' ({open.Id}) is open to join. Join circle: "
                        + (circle is { } c ? $"({c.Center.X:0.#},{c.Center.Z:0.#}) r={c.Radius:0.#}y, {(CriticalEncounterGround.IsKnown(open.Id) ? "known" : "not known: the smallest, round its map marker")}" : "unknown")
                        + $"; map marker ({open.MarkerCenter.X:0.#},{open.MarkerCenter.Z:0.#}) r={open.MarkerRadius:0.#}.");
                }
                if (circle is { } join && CriticalEncounterGround.KeepIn(join.Center, join.Radius, pc.Position) is { } keepIn)
                {
                    this.encounterGround = keepIn;
                    break;
                }
            }
        }

        if (this.encounterGround != null)
            this.hints.TemporaryObstacles.Add(this.encounterGround);
    }
}

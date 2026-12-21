using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Minerva.Automation;
using Minerva.Generation;

namespace Minerva;

/// <summary>
/// Replays a recording through the matching boss module and reports which enemy casts it drew, hinted or ignored.
/// </summary>
public sealed class ReplayValidator
{
    /// <summary>
    /// <see cref="Drawn"/> produced an AOE, <see cref="Hinted"/> is watched by a non-AOE component,
    /// <see cref="Uncovered"/> was cast but the module did nothing.
    /// </summary>
    public sealed record Result(
        string ModuleName, int EnemyActions,
        IReadOnlyList<uint> Drawn, IReadOnlyList<uint> Hinted,
        IReadOnlyList<uint> UncoveredMechanics, IReadOnlyList<uint> UncoveredVisuals,
        string? ArenaNote)
    {
        /// <summary>Every enemy hit the POV took, each judged against what the dodge knew at that instant.</summary>
        public IReadOnlyList<Hit> Hits { get; init; } = [];

        /// <summary>Whose hits these are: "you" for the recorder, else the player named with --pov.</summary>
        public string PovName { get; init; } = "you";

        /// <summary>What the module drew and what the solver would do with it, at each second asked for with --aoes.</summary>
        public IReadOnlyList<string> Dumps { get; init; } = [];

        /// <summary>How the fight's gazes would have driven facing. Empty when the fight has none.</summary>
        public string GazeNote { get; init; } = "";

        /// <summary>When the dodge asked for Sprint and whether it came. Empty when it never asked.</summary>
        public string SprintNote { get; init; } = "";

        /// <summary>How long a backline player stood in the front of a boss fighting someone else. Empty for tanks and melee.</summary>
        public string FrontNote { get; init; } = "";

        public int Uncovered => this.UncoveredMechanics.Count + this.UncoveredVisuals.Count;

        public string Render(INameResolver? names = null)
        {
            string Join(IReadOnlyList<uint> aids)
            {
                var parts = new List<string>(aids.Count);
                foreach (var a in aids)
                    parts.Add(names?.ActionName(a) is { Length: > 0 } n ? $"{n} ({a})" : a.ToString());
                return string.Join(", ", parts);
            }

            var b = new StringBuilder();
            b.AppendLine($"Validation vs recording — module: {this.ModuleName}");
            b.AppendLine($"Enemy actions cast: {this.EnemyActions}   drawn: {this.Drawn.Count}   hinted: {this.Hinted.Count}   uncovered: {this.Uncovered}");
            if (this.Drawn.Count > 0)
                b.AppendLine("  drawn AOE:  " + Join(this.Drawn));
            if (this.Hinted.Count > 0)
                b.AppendLine("  hint only:  " + Join(this.Hinted));
            // helper casts are only ever mechanics; boss self-casts are usually just visuals
            if (this.UncoveredMechanics.Count > 0)
                b.AppendLine("  UNCOVERED (helper-cast — likely a missed mechanic): " + Join(this.UncoveredMechanics));
            if (this.UncoveredVisuals.Count > 0)
                b.AppendLine("  uncovered (boss visual / single-target — usually fine): " + Join(this.UncoveredVisuals));
            if (this.ArenaNote != null)
                b.AppendLine("  " + this.ArenaNote);
            if (this.Hits.Count > 0)
            {
                b.AppendLine($"  Hits on {this.PovName}: {this.Hits.Count}");
                foreach (var line in HitLines(this.Hits, names))
                    b.AppendLine(line);
            }
            if (this.GazeNote.Length > 0)
                b.AppendLine("  " + this.GazeNote);
            if (this.SprintNote.Length > 0)
                b.AppendLine("  " + this.SprintNote);
            if (this.FrontNote.Length > 0)
                b.AppendLine("  " + this.FrontNote);
            foreach (var d in this.Dumps)
                b.Append(d);
            return b.ToString();
        }
    }

    /// <summary>How many of the same thing, said the same way, before the list says it once with a count.</summary>
    private const int CollapseFrom = 3;

    /// <summary>One line per hit, with repeats of the same cast, caster and explanation collapsed to one counted line.</summary>
    public static List<string> HitLines(IReadOnlyList<Hit> hits, INameResolver? names = null)
    {
        var lines = new List<string>();
        var order = new List<(uint Action, string Caster, string Why)>();
        var groups = new Dictionary<(uint, string, string), (int Count, double First, double Last)>();
        foreach (var h in hits)
        {
            var key = (h.Action, h.Caster, h.Why);
            if (groups.TryGetValue(key, out var g))
            {
                groups[key] = (g.Count + 1, g.First, h.Seconds);
            }
            else
            {
                groups[key] = (1, h.Seconds, h.Seconds);
                order.Add(key);
            }
        }

        var collapsed = new HashSet<(uint, string, string)>();
        foreach (var key in order)
            if (groups[key].Count >= CollapseFrom)
                collapsed.Add(key);

        var written = new HashSet<(uint, string, string)>();
        foreach (var h in hits)
        {
            var key = (h.Action, h.Caster, h.Why);
            var name = names?.ActionName(h.Action) is { Length: > 0 } n ? $"{n} ({h.Action})" : h.Action.ToString();
            if (!collapsed.Contains(key))
            {
                lines.Add($"    {h.Seconds,6:0.0}s  {name} from {h.Caster}: {h.Why}");
                continue;
            }

            if (!written.Add(key))
                continue;
            var g = groups[key];
            lines.Add($"    {g.Count,5}x  {name} from {h.Caster}, {g.First:0.0}s to {g.Last:0.0}s: {h.Why}");
        }

        return lines;
    }

    /// <summary>
    /// One enemy hit on the POV. <see cref="Drawn"/>: the player was inside a drawn AOE in the two seconds before,
    /// since components clear their zones a frame before the damage event.
    /// </summary>
    public sealed record Hit(double Seconds, uint Action, string Caster, bool Drawn, DodgeDecision Decision, float Distance, bool Watched, uint StatusID, float FacingDeg, bool Gaze)
    {
        /// <summary>Instance id of the caster, for matching a status it applies a moment later.</summary>
        public ulong CasterID { get; init; }

        /// <summary>An action of the POV's own that rooted it inside the dodge window, and when. Empty when none did.</summary>
        public string RootedBy { get; init; } = "";

        /// <summary>The hit is on another player: the module's picture is here, their dodge's decisions are not.</summary>
        public bool Foreign { get; init; }

        /// <summary>The same action hit every player present within half a second: a raidwide, whatever the module calls it.</summary>
        public bool PartyWide { get; init; }

        /// <summary>The POV stood in a drawn zone within 0.75s before the hit: in it when it resolved.</summary>
        public bool Inside { get; init; }

        /// <summary>How many players the event resolved on.</summary>
        public int TargetsHit { get; init; }

        /// <summary>It hit at least four players and half of everyone present: meant to land outside the drawing too.</summary>
        public bool Proximity { get; init; }

        /// <summary>A spread the module drew: the cast targets one player and hits everyone in the circle.</summary>
        public bool Spread { get; init; }

        /// <summary>A stack the module drew.</summary>
        public bool Stack { get; init; }

        /// <summary>The spread or stack was on the POV: the cast's main target.</summary>
        public bool Mine { get; init; }

        /// <summary>A bait the module drew on the POV (a limit-cut line): it lands on whoever carries it.</summary>
        public bool Bait { get; init; }

        /// <summary>Whose spread or stack it was, when not the POV's.</summary>
        public string Owner { get; init; } = "";

        /// <summary>The status that had the POV stunned, asleep, bound or petrified when this landed; empty if none.</summary>
        public string Incapacitated { get; init; } = "";

        /// <summary>A knockback component watches this action: the shove is the mechanic.</summary>
        public bool Knockback { get; init; }

        /// <summary>No module was active: the cast-bar guesser was the only dodge.</summary>
        public bool NoModule { get; init; }

        /// <summary>The guesser draws this cast (a ground shape from the sheet, smaller than a raidwide).</summary>
        public bool Guessed { get; init; }

        /// <summary>The game's sheet calls this cast single-target: a tankbuster or an auto-attack, not ground to walk off.</summary>
        public bool SheetSingleTarget { get; init; }

        /// <summary>The game's sheet gives this cast a circle bigger than the arena: undrawable by design.</summary>
        public bool SheetRaidwide { get; init; }

        /// <summary>The sheet's verdict: the shape expression when guessed, else a word such as "raidwide", or empty.</summary>
        public string Sheet { get; init; } = "";

        public string Why => (this.NoModule && this.Guessed ? $"no module here; the cast-bar guesser drew this as {this.Sheet}. " : "") + this.Explain();

        private string Explain()
        {
            {
                var gave = this.StatusID != 0 ? $" It gave you status {this.StatusID}." : "";
                var (you, your, them) = this.Foreign ? ("they", "their", "them") : ("you", "your", "you");
                if (this.NoModule && !this.Guessed)
                    return this.Sheet switch
                    {
                        "single-target" => "no module here; the game's sheet says this is single-target (a tankbuster or an auto-attack), expected on whoever holds it." + gave,
                        "raidwide" => "no module here; the sheet calls this a raidwide-sized circle: nowhere to stand, expected damage." + gave,
                        "instant" => "no module here, and this landed with no cast bar (an instant, or a trap underfoot), so the guesser had nothing to draw from." + gave,
                        "gaze" => $"no module here; the name reads as a gaze, so the guesser turns {you} away from it rather than drawing ground. Nothing to walk out of; whether the turn beat the snapshot is the question." + gave,
                        _ => "no module here, and the game's sheet gives this cast no ground shape, so the guesser could not draw it: a module would be needed." + gave,
                    };
                // an incapacitated character cannot be moved: that answers the hit before any dodge reasoning
                if (this.Incapacitated.Length > 0 && !this.Gaze)
                    return $"{you} were {this.Incapacitated} when it landed, so no dodge could move {them}: the mechanic to answer is whatever applied that, not this one." + gave;
                // a spread or stack is meant to land on its people; the question is only who shared it
                if (this.Spread)
                {
                    var others = this.TargetsHit - 1;
                    if (this.Mine)
                        return (others <= 0
                            ? $"{your} own spread, and it landed on {them} alone: the mechanic done right, expected damage."
                            : $"{your} own spread, and it also caught {others} other player{(others == 1 ? "" : "s")}: the spot chosen was inside their reach, or they walked into it.") + gave;
                    return $"{this.Owner}'s spread caught {them} ({this.TargetsHit} players in it); the circle moves with them, so a late step by either side does this. "
                        + (this.Foreign ? "" : this.Decision.Explain(true, this.Distance)) + gave;
                }
                if (this.Bait && this.Mine)
                {
                    var others = this.TargetsHit - 1;
                    return (others <= 0
                        ? $"{your} own bait, drawn on {them} by the module: it lands on whoever carries it, expected damage."
                        : $"{your} own bait, and it also caught {others} other player{(others == 1 ? "" : "s")}: it was aimed through them.") + gave;
                }
                if (this.Knockback)
                    return $"a knockback the module plans for: the shove itself is expected damage, and {you} {(this.Foreign ? "were" : "were")} still on the arena afterwards or this would be a death, not a hit." + gave;
                if (this.Stack)
                    return (this.TargetsHit >= 2
                        ? $"a stack the module drew, shared by {this.TargetsHit} players: expected damage."
                        : $"a stack the module drew that {you} took alone: nobody else gathered on it.") + gave;
                // drawn, but the POV was not in the drawing when it resolved: the drawing is a core, or is too small
                var outside = !this.Drawn || this.Inside || this.StatusID != 0 ? null
                    : this.Proximity
                        ? $"a proximity AOE: it hit {this.TargetsHit} players at once, at strength falling with distance, and {you} were outside the drawn core when it landed. Expected damage; farther is less."
                        : $"{you} were outside everything the module drew for it when it landed and still took damage: the drawn shape is smaller than the real one, or the hit is a zone the module never drew (module gap).";
                if (this.PartyWide && !this.Gaze && this.StatusID == 0)
                    return "hit everyone in the party at once: a raidwide, expected damage whatever the module calls it.";
                var everyone = this.PartyWide ? " It hit everyone at once and gave everyone a status: a mechanic the whole party failed, not a raidwide." : "";
                if (this.Foreign)
                {
                    if (this.Gaze)
                        return $"a gaze; they were facing it {this.FacingDeg.ToString("0", CultureInfo.InvariantCulture)} degrees off. Their own decisions are on their box's recording.{gave}";
                    // the sheet's verdicts come before "drew nothing": another player's auto-attacks are not module gaps
                    if (!this.Drawn && !this.Watched && this.SheetSingleTarget)
                        return $"the game's sheet says this is single-target (a tankbuster or an auto-attack), expected on whoever holds it.{gave}";
                    if (!this.Drawn && !this.Watched && this.SheetRaidwide)
                        return $"the game's sheet gives this a circle bigger than the arena, so there is no edge to walk out of: expected damage, unless the fight has a shelter to stand in and the module never pointed at it.{gave}";
                    if (!this.Drawn)
                        return "Minerva drew nothing for this: the module has no component for it, so no dodge was possible on any box (module gap)." + gave;
                    if (outside != null)
                        return outside;
                    return "the module drew it and they were inside it when it landed. Why their dodge did not move them is on their box's recording, not this one." + gave + this.RootedBy;
                }
                if (this.Gaze)
                {
                    // a gaze component watches this action: the facing at the event is the whole story
                    var facing = this.FacingDeg.ToString("0", CultureInfo.InvariantCulture);
                    if (this.FacingDeg > 45f)
                        return $"a gaze you were not looking into ({facing} degrees off it), so this is not the gaze landing.{gave}";
                    return $"a gaze you were facing ({facing} degrees off it): " + (this.Decision.GazeUp
                        ? (this.Decision.Turning ? "Minerva was turning you away and the turn did not take." : "Minerva flagged the gaze but Face is off, so it only warned.")
                        : "the decision log carries no gaze flag (recorded before facing was logged, or the module never raised one).") + gave;
                }
                // A cast the sheet calls single-target has no zone to miss.
                if (!this.Drawn && !this.Watched && this.SheetSingleTarget)
                    return $"the game's sheet says this is single-target (a tankbuster or an auto-attack), expected on whoever holds it.{gave}";
                // Nor has a circle that covers the arena (Ultima the High Seraph's Ultimate Illusion, range 80).
                if (!this.Drawn && !this.Watched && this.SheetRaidwide)
                    return $"the game's sheet gives this a circle bigger than the arena, so there is no edge to walk out of: expected damage, unless the fight has a shelter to stand in and the module never pointed at it.{gave}";
                if (this.Watched)
                    return this.StatusID != 0
                        ? $"the module watches this as a non-AOE (raidwide, tankbuster, knockback) and draws no zone for it, yet it gave you status {this.StatusID}: if that is a vulnerability, the zone is missing (module gap)."
                        : "a raidwide or tankbuster the module watches: expected damage, not a dodge miss.";
                if (outside != null)
                    return outside + everyone + this.RootedBy;
                return this.Decision.Explain(this.Drawn, this.Distance) + gave + everyone + this.RootedBy;
            }
        }
    }

    /// <summary>Player actions that root the character for longer than an animation lock, with the measured seconds.</summary>
    private static readonly Dictionary<uint, (string Name, float Seconds)> RootingActions = new()
    {
        [49077] = ("Occult Jump", 2.0f),
        [25753] = ("Primal Rend", 1.1f),
        [7386] = ("Onslaught", 0.7f),
    };

    public static Result Validate(ReplayTimeline timeline, ModuleRegistry registry) => Validate(timeline, registry, 0);

    /// <summary>
    /// Judges the hits for <paramref name="povOverride"/>, another player in the pull, instead of the recorder.
    /// The module's zones are the same for everyone; that player's dodge decisions are not in this recording.
    /// </summary>
    public static Result Validate(ReplayTimeline timeline, ModuleRegistry registry, ulong povOverride, IReadOnlyList<double>? dumpAt = null, IShapeResolver? shapes = null)
    {
        var names = shapes as INameResolver;
        var world = new WorldState(timeline.QPF, timeline.GameVersion);
        // without this the whole validation runs against the wrong character (see ReplayTimeline.PlayerInstanceID)
        world.Party.PlayerInstanceID = timeline.PlayerInstanceID;
        ModuleBase? module = null;
        var watched = new HashSet<uint>();
        var learnt = new HashSet<ModuleComponent>(ReferenceEqualityComparer.Instance);
        var castCount = new SortedDictionary<uint, int>();
        var drawn = new HashSet<uint>();
        var helperCast = new HashSet<uint>(); // AIDs cast by Helpers (0x233C) — only ever mechanics
        ArenaBounds? initialBounds = null;
        bool boundsChanged = false, arenaMarkerSpawned = false;
        List<int> countsBefore = [], countsAfter = []; // reused each op; the timeline is millions of ops long
        var pov = povOverride != 0 ? povOverride : timeline.PlayerInstanceID;
        var foreign = pov != timeline.PlayerInstanceID;
        var povName = "you";
        if (foreign)
        {
            povName = $"0x{pov:X}";
            foreach (var (_, o) in timeline.Ops)
                if (o is ActorState.OpCreate c && c.InstanceID == pov)
                {
                    povName = c.Name;
                    break;
                }
        }
        var start = timeline.StartTicks;
        var hits = new List<Hit>();
        var dumps = new List<string>();
        var nextDump = 0;
        // With no module the live dodge runs on the cast-bar guesser: replay it too. Needs the game's sheets.
        var guess = shapes != null ? new AutoHints(world, shapes) : null;
        var scratch = new AIHints();
        // Facing audit, sampled at 10Hz: a heading that keeps changing means the live plugin re-faces over and over.
        var lastInsideForbiddenTicks = 0L; // the POV stood in ground the module forbade, however it was published
        long gazeFrames = 0, refaceFrames = 0, holdFrames = 0, gazeSamples = 0;
        // Sprint asked for (a run of decisions with the flag) and whether the player then had Sprint up
        var sprintAsks = new List<(double At, bool Came)>();
        var sprintAsking = false;
        long sprintAskTicks = 0;
        // a backline player in the front of the boss fighting someone else, sampled with the gazes
        long frontSamples = 0, frontFightSamples = 0;
        var maxArcs = 0;
        var impossibleFrames = 0L;
        var lastGazeSample = 0L; // 0, not MinValue: subtracting from MinValue wraps
        var castEndDecision = new Dictionary<ulong, DodgeDecision>(); // the decision in force when each caster's cast ended: the hit event arrives after the guess is gone
        long lastSpreadOnMeTicks = 0, lastStackOnMeTicks = 0; // when the POV last carried a spread / stack marker
        long lastBaitOnMeTicks = 0; // when a module last had a bait on the POV
        var lastInsideDrawnTicks = 0L; // when the POV was last inside something the module drew (0, not MinValue: subtracting from MinValue wraps)
        var autos = new HashSet<uint> { 7u, 8u, 870u, 871u, 872u, 873u }; // the generic auto-attacks; the module adds its own
        // A mechanic often has two ids, the boss's telegraph and a helper's damage, sharing one name: join on the name.
        var watchedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var gazes = new HashSet<uint>(); // actions a gaze component watches: a status from one is judged by facing, not by zones
        var knockbacks = new HashSet<uint>(); // actions a knockback component watches: the shove is the mechanic
        var myActions = new List<(long Ticks, uint Action)>(); // the POV's own resolved actions, for the rooting look-back
        var myCasts = new List<(long Start, long End, uint Action, float Total)>(); // the POV's own hardcasts
        var enemyEvents = new List<(long Ticks, uint Action, HashSet<ulong> Players)>(); // who each enemy event hit, for the raidwide test
        var playersSeen = new HashSet<ulong>();
        // "It hit everyone" means the party, not the zone: an Occult Crescent CE has up to forty-eight players.
        var partySeen = new HashSet<ulong>();
        var alivePartyAt = new List<(long Ticks, HashSet<ulong> Ids)>(); // living party members at each enemy event
        var povStatuses = new List<(long Ticks, uint Status, ulong Source)>(); // statuses the POV gained, to attach late ones to their hit
        var castStarts = new Dictionary<(ulong Caster, uint Action), long>(); // when each enemy cast began
        foreach (var (ticks, op) in timeline.Ops)
        {
            // Hits are read before the op applies: the decision and the drawn-AOE memory are what Minerva had.
            if (pov != 0 && op is ActorState.OpCastEvent mine && mine.InstanceID == pov && mine.Value is { } my)
                myActions.Add((ticks, my.Action.ID));
            if (op is ActorState.OpCastEvent any && any.Value is { } anyEv && world.Actors.Find(any.InstanceID) is { IsAlly: false, Type: not (ActorType.Player or ActorType.Pet or ActorType.Chocobo or ActorType.Buddy) })
            {
                var hitPlayers = new HashSet<ulong>();
                foreach (var t in anyEv.Targets)
                    if (playersSeen.Contains(t.ID))
                        hitPlayers.Add(t.ID);
                if (hitPlayers.Count > 0)
                {
                    enemyEvents.Add((ticks, anyEv.Action.ID, hitPlayers));
                    // a raidwide passes over the dead: "everyone" is everyone alive
                    var aliveNow = new HashSet<ulong>();
                    foreach (var id in partySeen)
                        if (world.Actors.Find(id) is { IsDead: false })
                            aliveNow.Add(id);
                    alivePartyAt.Add((ticks, aliveNow));
                }
            }
            if (pov != 0 && op is ActorState.OpCastEvent cev && cev.Value is { } ev && !autos.Contains(ev.Action.ID) && HitsPov(ev, pov, out var statusID)
                && world.Actors.Find(cev.InstanceID) is { } src
                // an allied NPC's spell is not a mechanic: the Scions heal and shield you through a solo duty
                && !src.IsAlly
                && src.Type is not (ActorType.Player or ActorType.Pet or ActorType.Chocobo or ActorType.Buddy))
            {
                var me = world.Actors.Find(pov);
                var d = world.LastDodge;
                var noModule = module == null;
                var guessed = false;
                var sheetText = "";
                var kindHint = shapes?.Resolve(ev.Action.ID);
                var singleTarget = kindHint is { Kind: ShapeKind.SingleTarget };
                var sheetRaidwide = kindHint is { Kind: ShapeKind.Circle } big && !AutoHints.Draws(big);
                if (noModule && shapes != null)
                {
                    var sheet = shapes.Resolve(ev.Action.ID);
                    var wasCast = castStarts.ContainsKey((cev.InstanceID, ev.Action.ID));
                    guessed = wasCast && AutoHints.Draws(sheet);
                    sheetText = guessed ? sheet.ToShapeExpression() ?? sheet.Kind.ToString()
                        : !wasCast && AutoHints.Draws(sheet) ? "instant"
                        : wasCast && AutoHints.LooksLikeGaze(names?.ActionName(ev.Action.ID)) ? "gaze"
                        : sheet.Kind == ShapeKind.SingleTarget ? "single-target"
                        : sheet.Kind == ShapeKind.Circle ? "raidwide" : "";
                    // the guess vanishes a frame before the hit: judge the decision that stood while the zone was drawn
                    if (guessed && castEndDecision.TryGetValue(cev.InstanceID, out var whileDrawn))
                        d = whileDrawn;
                }
                var dist = me != null && d.Found ? (d.Target - me.Position).Length() : 0f;
                // Drawn when this action's cast began, or the POV stood in a drawn zone in the two seconds before: a zone
                // drawn ahead of the cast from a marker or tether does not rise at cast start (Pallmagia's Esoteric Instruction).
                var drawnRecently = drawn.Contains(ev.Action.ID) || ticks - lastInsideDrawnTicks <= 2 * TimeSpan.TicksPerSecond
                    || ticks - lastInsideForbiddenTicks <= 2 * TimeSpan.TicksPerSecond || guessed;
                // in the zone when it resolved, so a hit taken outside the drawn core can be reported as "outside"
                var inside = ticks - lastInsideDrawnTicks <= 3 * TimeSpan.TicksPerSecond / 4;
                var playersHit = 0;
                foreach (var tgt in ev.Targets)
                    if (playersSeen.Contains(tgt.ID))
                        ++playersHit;
                var (isSpread, isStack) = StackSpreadKind(module, ev.Action.ID);
                // an icon-driven spread or stack resolves under an id the component never names: go by the marker a moment ago
                var onMe = ev.MainTargetID == pov;
                if (onMe && ticks - lastSpreadOnMeTicks <= 3 * TimeSpan.TicksPerSecond / 4)
                    isSpread = true;
                if (ticks - lastStackOnMeTicks <= 3 * TimeSpan.TicksPerSecond / 4)
                    isStack = true;
                var owner = onMe ? "" : world.Actors.Find(ev.MainTargetID)?.Name ?? $"0x{ev.MainTargetID:X}";
                // a bait the module put on the POV: it is cleared as it resolves, so "a moment ago" is the test
                var isBait = onMe && ticks - lastBaitOnMeTicks <= 3 * TimeSpan.TicksPerSecond / 4;
                var facingDeg = 180f;
                if (me != null && (src.Position - me.Position).LengthSq() > 0.01f)
                {
                    var dot = me.Rotation.ToDirection().Dot((src.Position - me.Position).Normalized());
                    facingDeg = MathF.Acos(Math.Clamp(dot, -1f, 1f)) * 180f / MathF.PI;
                }
                // the dodge window: from the cast start (or three seconds back for an uncast hit) to the hit
                var windowStart = castStarts.TryGetValue((cev.InstanceID, ev.Action.ID), out var cs) ? cs : ticks - 3 * TimeSpan.TicksPerSecond;
                var rooted = "";
                for (var i = myActions.Count - 1; i >= 0 && myActions[i].Ticks >= windowStart - TimeSpan.TicksPerSecond; --i)
                {
                    if (RootingActions.TryGetValue(myActions[i].Action, out var r))
                    {
                        var at = (myActions[i].Ticks - windowStart) / (double)TimeSpan.TicksPerSecond;
                        rooted = $" Your rotation fired {r.Name} at {at:+0.0;-0.0}s from the cast start, which roots you for about {r.Seconds:0.0}s: the dodge could not move until it ended.";
                        break;
                    }
                }
                // a hardcast of your own overlapping the window: movement written below the input layer does not interrupt it
                for (var i = myCasts.Count - 1; i >= 0 && myCasts[i].Start <= ticks; --i)
                {
                    var c = myCasts[i];
                    if (c.End >= windowStart && c.Start <= ticks && c.Total >= 1f)
                    {
                        var at = (c.Start - windowStart) / (double)TimeSpan.TicksPerSecond;
                        rooted += $" You were hardcasting action {c.Action} ({c.Total:0.0}s) from {at:+0.0;-0.0}s: injected movement cannot interrupt a cast, so the dodge stood still until it ended (Minerva now cancels the cast when the ground is lethal).";
                        break;
                    }
                }
                var sameMechanic = !watched.Contains(ev.Action.ID) && !drawn.Contains(ev.Action.ID)
                    && names?.ActionName(ev.Action.ID) is { Length: > 0 } hitName && watchedNames.Contains(hitName);
                hits.Add(new Hit((ticks - start) / (double)TimeSpan.TicksPerSecond, ev.Action.ID, src.Name, drawnRecently, d, dist, (watched.Contains(ev.Action.ID) || sameMechanic) && !drawn.Contains(ev.Action.ID) && !inside, statusID, facingDeg, gazes.Contains(ev.Action.ID))
                {
                    RootedBy = rooted, Foreign = foreign, CasterID = cev.InstanceID,
                    Inside = inside, TargetsHit = playersHit, Proximity = playersHit >= Math.Max(4, (playersSeen.Count + 1) / 2),
                    Spread = isSpread, Stack = isStack, Mine = onMe, Owner = owner, Bait = isBait,
                    Knockback = knockbacks.Contains(ev.Action.ID),
                    Incapacitated = Incapacitation.Blocking(me) ?? "",
                    NoModule = noModule, Guessed = guessed, Sheet = sheetText, SheetSingleTarget = singleTarget, SheetRaidwide = sheetRaidwide,
                });
            }
            // detect the start of an enemy/helper cast (players are ignored — their skills aren't mechanics)
            uint enemyCastAid = 0;
            var byHelper = false;
            Actor? enemyCaster = null;
            ActorCastInfo? enemyCast = null;
            if (pov != 0 && op is ActorState.OpCastInfo pc && pc.InstanceID == pov)
            {
                if (pc.Value is { } myCast)
                    myCasts.Add((ticks, long.MaxValue, myCast.Action.ID, myCast.TotalTime));
                else if (myCasts.Count > 0 && myCasts[^1].End == long.MaxValue)
                    myCasts[^1] = myCasts[^1] with { End = ticks };
            }
            // Trust and Duty Support NPCs are people here: they share stacks and take raidwides
            if (op is ActorState.OpCreate made && made.Type is ActorType.Player or ActorType.Buddy)
                playersSeen.Add(made.InstanceID);
            if (op is PartyState.OpModify joined && joined.Member.InstanceID != 0)
                partySeen.Add(joined.Member.InstanceID);
            if (pov != 0 && op is ActorState.OpStatus st && st.InstanceID == pov && st.Value.ID != 0)
                povStatuses.Add((ticks, st.Value.ID, st.Value.SourceID));
            if (op is ActorState.OpCastInfo ended && ended.Value == null)
                castEndDecision[ended.InstanceID] = world.LastDodge;
            if (op is ActorState.OpCastInfo ci && ci.Value is { } cast && cast.Action.ID != 0)
            {
                castStarts[(ci.InstanceID, cast.Action.ID)] = ticks;
                var caster = world.Actors.Find(ci.InstanceID);
                // Buddy is Duty Support: their job rotations would all land in the uncovered list.
                if (caster != null && caster.Type is not (ActorType.Player or ActorType.Pet or ActorType.Chocobo or ActorType.Buddy))
                {
                    enemyCastAid = cast.Action.ID;
                    byHelper = caster.Type == ActorType.Helper;
                    enemyCaster = caster;
                    enemyCast = cast;
                }
            }

            DrawCounts(module, countsBefore);
            world.Execute(op);
            if (module == null)
            {
                module = TryActivate(world, registry);
                if (module != null)
                {
                    initialBounds = module.Bounds;
                    autos.UnionWith(AutoAttackIds(module));
                }
            }
            module?.Update();

            // Learnt from each component as it appears: a module with states switches them on as the fight goes.
            if (module != null)
            {
                foreach (var c in module.Components)
                {
                    if (!learnt.Add(c))
                        continue;
                    CollectWatchedActions(c, watched);
                    if (c is Components.GenericGaze g && g.WatchedAction != 0)
                        gazes.Add(g.WatchedAction);
                    if (c is Components.GenericKnockback k && k.WatchedAction != 0)
                        knockbacks.Add(k.WatchedAction);
                }
            }
            DrawCounts(module, countsAfter);
            // a Sprint request opens on the first decision that carries it; it came if Sprint went up within 1.5s
            if (op is OpDodgeDecision dd && !foreign)
            {
                if (dd.Value.Sprint && !sprintAsking)
                {
                    sprintAsking = true;
                    sprintAskTicks = ticks;
                    sprintAsks.Add(((ticks - start) / (double)TimeSpan.TicksPerSecond, false));
                }
                else if (!dd.Value.Sprint)
                {
                    sprintAsking = false;
                }
            }
            if (sprintAsks.Count > 0 && !sprintAsks[^1].Came && ticks - sprintAskTicks <= 3 * TimeSpan.TicksPerSecond / 2
                && op is ActorState.OpStatus sprinted && sprinted.InstanceID == pov && sprinted.Value.ID == SprintStatus)
                sprintAsks[^1] = sprintAsks[^1] with { Came = true };
            if (pov != 0 && module != null && op is WorldState.OpFrameStart && world.Actors.Find(pov) is { } pcFacing
                && ticks - lastGazeSample >= TimeSpan.TicksPerSecond / 10)
            {
                if (pcFacing.Role is not (Role.Tank or Role.Melee) && module.PrimaryActor is { IsDead: false, IsTargetable: true } faced
                    && faced.InCombat && faced.TargetID != pov && faced.TargetID != 0)
                {
                    ++frontFightSamples;
                    var off = pcFacing.Position - faced.Position;
                    if (off.LengthSq() > 0.01f && MathF.Abs((Angle.FromDirection(off) - faced.Rotation).Normalized().Deg) <= 45f)
                        ++frontSamples;
                }
                lastGazeSample = ticks;
                ++gazeSamples;
                var gh = new AIHints();
                module.BuildAIHints(Math.Max(0, world.Party.FindSlot(pov)), pcFacing, gh);
                // A forbidden zone published without a drawable AOE (Tiny Terror's growing spheres) counts as drawn too.
                if (gh.InImminentDanger(pcFacing.Position, world.CurrentTime.AddSeconds(30d), 0f))
                    lastInsideForbiddenTicks = ticks;
                if (gh.ForbiddenDirections.Count > 0)
                {
                    ++gazeFrames;
                    maxArcs = Math.Max(maxArcs, gh.ForbiddenDirections.Count);
                    var horizon = world.CurrentTime.AddSeconds(5d);
                    if (gh.TryFindBestFacing(horizon, pcFacing.Rotation, out var want, out var hit))
                    {
                        if (hit > 0)
                            ++impossibleFrames;
                        // the live plugin issues a Face whenever the wanted heading differs at all
                        if (!want.AlmostEqual(pcFacing.Rotation, 0.01f))
                            ++refaceFrames;
                    }
                    // the dodge's gaze hold: steering stops while a gaze resolves within 0.6s
                    if (gh.NextGazeResolve(world.CurrentTime) is { } soon && (soon - world.CurrentTime).TotalSeconds <= 0.6d)
                        ++holdFrames;
                }
            }
            if (pov != 0 && module != null && op is WorldState.OpFrameStart && world.Actors.Find(pov) is { } pcNow)
            {
                if (InsideAnyAoe(module, pcNow))
                    lastInsideDrawnTicks = ticks;
                var (onSpread, onStack) = MarkedOn(module, pcNow);
                if (onSpread)
                    lastSpreadOnMeTicks = ticks;
                if (onStack)
                    lastStackOnMeTicks = ticks;
                if (BaitedOn(module, pcNow))
                    lastBaitOnMeTicks = ticks;
            }
            else if (pov != 0 && module == null && guess is { Count: > 0 } && op is WorldState.OpFrameStart && world.Actors.Find(pov) is { } pcTrash)
            {
                TrashHints(guess, pcTrash, scratch);
                if (scratch.InImminentDanger(pcTrash.Position, DateTime.MaxValue))
                    lastInsideDrawnTicks = ticks;
            }
            if (dumpAt != null && nextDump < dumpAt.Count && (module != null || guess != null) && op is WorldState.OpFrameStart && ticks - start >= (long)(dumpAt[nextDump] * TimeSpan.TicksPerSecond))
            {
                dumps.Add(DescribeFrame(module, guess, world, pov, (ticks - start) / (double)TimeSpan.TicksPerSecond));
                ++nextDump;
            }

            if (module != null)
            {
                // Reference, not radius: an arena that only swaps its holes (Treno's rocks) keeps the same extent.
                if (!ReferenceEquals(module.Bounds, initialBounds))
                    boundsChanged = true;
                // an environment object appearing near the arena is likely an arena change; a far exit portal is not
                if (op is ActorState.OpCreate created && created.Type == ActorType.EventObj
                    && (new WPos(created.PosRot.X, created.PosRot.Z) - module.Center).LengthSq() <= (module.Bounds.Extent + 15f) * (module.Bounds.Extent + 15f))
                    arenaMarkerSpawned = true;
            }

            if (enemyCastAid != 0)
            {
                castCount[enemyCastAid] = castCount.GetValueOrDefault(enemyCastAid) + 1;
                if (names != null && (watched.Contains(enemyCastAid) || drawn.Contains(enemyCastAid))
                    && names.ActionName(enemyCastAid) is { Length: > 0 } known)
                    watchedNames.Add(known);
                if (module == null && shapes != null)
                {
                    // the guesser's picture of the fight: drawn if it draws it, "hinted" if the sheet says single-target
                    var sh = shapes.Resolve(enemyCastAid);
                    if (AutoHints.Draws(sh))
                        drawn.Add(enemyCastAid);
                    else if (sh.Kind == ShapeKind.SingleTarget)
                        watched.Add(enemyCastAid);
                }
                if (byHelper)
                    helperCast.Add(enemyCastAid);
                if (AnyRose(countsBefore, countsAfter))
                    drawn.Add(enemyCastAid); // some component started showing something for this cast
                else if (module != null && enemyCaster != null && enemyCast != null && AlreadyDrawn(module, enemyCaster, enemyCast, world))
                    drawn.Add(enemyCastAid); // a step of something already on screen: a rotating sequence, a bait
            }
        }

        var drawnList = new List<uint>();
        var hinted = new List<uint>();
        var uncoveredMechanics = new List<uint>();
        var uncoveredVisuals = new List<uint>();
        foreach (var aid in castCount.Keys)
        {
            if (drawn.Contains(aid))
                drawnList.Add(aid);
            else if (watched.Contains(aid))
                hinted.Add(aid);
            else if (names?.ActionName(aid) is { Length: > 0 } n && watchedNames.Contains(n))
                hinted.Add(aid); // the module watches this mechanic under its other id
            else if (helperCast.Contains(aid))
                uncoveredMechanics.Add(aid); // a Helper cast the module ignores is a likely missing mechanic
            else
                uncoveredVisuals.Add(aid);    // a boss self-cast is usually a visual / single-target
        }

        string? arenaNote = boundsChanged
            ? "arena: bounds change mid-fight (handled by the module)"
            : arenaMarkerSpawned
                ? "⚠ arena: environment objects spawned but the module never changed bounds — check for a dynamic arena (Components.ArenaChange)"
                : null;

        // a status the same caster applies within the next second belongs to the hit (Bad Breath's Heavy)
        for (var i = 0; i < hits.Count; ++i)
        {
            var h = hits[i];
            if (h.StatusID != 0)
                continue;
            var at = start + (long)(h.Seconds * TimeSpan.TicksPerSecond);
            foreach (var (t, status, source) in povStatuses)
                if (t >= at && t - at <= TimeSpan.TicksPerSecond && source == h.CasterID)
                {
                    hits[i] = h with { StatusID = status };
                    break;
                }
        }

        // a raidwide arrives as several helper events, each listing a slice of the party; the union tells
        for (var i = 0; i < hits.Count; ++i)
        {
            var h = hits[i];
            var at = start + (long)(h.Seconds * TimeSpan.TicksPerSecond);
            var union = new HashSet<ulong>();
            foreach (var e in enemyEvents)
                if (e.Action == h.Action && Math.Abs(e.Ticks - at) <= TimeSpan.TicksPerSecond / 2)
                    union.UnionWith(e.Players);
            var alive = partySeen;
            var nearest = long.MaxValue;
            foreach (var snapshot in alivePartyAt)
            {
                var gap = Math.Abs(snapshot.Ticks - at);
                if (gap < nearest && snapshot.Ids.Count >= 2)
                {
                    nearest = gap;
                    alive = snapshot.Ids;
                }
            }
            var everyone = alive.Count >= 2 ? alive : playersSeen;
            var hitOfThem = 0;
            foreach (var id in everyone)
                if (union.Contains(id))
                    ++hitOfThem;
            if (everyone.Count >= 2 && hitOfThem >= everyone.Count)
                hits[i] = h with { PartyWide = true };
        }

        return new Result(module?.GetType().Name ?? (guess != null ? "(no module: cast-bar guesser)" : "(no module activated)"), castCount.Count, drawnList, hinted, uncoveredMechanics, uncoveredVisuals, arenaNote) with { Hits = hits, PovName = povName, Dumps = dumps, GazeNote = GazeSummary(gazeFrames, refaceFrames, holdFrames, impossibleFrames, maxArcs, gazeSamples), SprintNote = SprintSummary(sprintAsks), FrontNote = FrontSummary(frontSamples, frontFightSamples) };
    }

    private static ModuleBase? TryActivate(WorldState world, ModuleRegistry registry)
    {
        foreach (var info in registry.ForDuty(world.CurrentCFCID))
            foreach (var actor in world.Actors)
                if (actor.OID == info.PrimaryActorOID && !actor.IsDestroyed)
                    return info.Create(world, actor);
        return null;
    }

    // The module's own auto-attack ids, named AutoAttack in every ported module's AID enum: not mechanics.
    private static IEnumerable<uint> AutoAttackIds(ModuleBase module)
    {
        var ns = module.GetType().Namespace;
        var aid = ns != null ? module.GetType().Assembly.GetType(ns + ".AID") : null;
        if (aid is not { IsEnum: true })
            yield break;
        foreach (var name in Enum.GetNames(aid))
            // "AutoAttack", and the prefixed forms every port uses: BossAutoAttack, HelperAutoAttack, EphemeralAuto
            if (name.Contains("AutoAttack", StringComparison.OrdinalIgnoreCase) || name.EndsWith("Auto", StringComparison.Ordinal))
                yield return Convert.ToUInt32(Enum.Parse(aid, name));
    }

    // a damaging effect on the POV, or a status applied to it (a gaze petrifies without damage), given in statusID
    private static bool HitsPov(ActorCastEvent ev, ulong pov, out uint statusID)
    {
        statusID = 0;
        foreach (var t in ev.Targets)
        {
            if (t.ID != pov)
                continue;
            var damaged = false;
            var anything = false;
            foreach (var raw in t.Effects)
            {
                var eff = new ActionEffect(raw);
                if (eff.Type is ActionEffectType.Damage or ActionEffectType.BlockedDamage or ActionEffectType.ParriedDamage && eff.DamageHealValue > 0)
                    damaged = true;
                else if (eff.Type == ActionEffectType.ApplyStatusEffectTarget && statusID == 0)
                    statusID = eff.Value;
                // Bad Breath (Pallmagia) lands as an unnamed effect type with no damage: anything beyond a miss is a hit
                else if ((byte)eff.Type is not (0 or 1 or 2 or 7 or 8 or 9 or 20 or 27))
                    anything = true;
            }
            return damaged || statusID != 0 || anything;
        }
        return false;
    }

    // What the module drew and what the solver would do with it at one instant.
    // The solve runs with the live AI's defaults (5s horizon, 1y margin, 1s lead, unsprinted speed, no uptime goal).
    private static string DescribeFrame(ModuleBase? module, AutoHints? guess, WorldState world, ulong pov, double seconds)
    {
        var b = new StringBuilder();
        var me = world.Actors.Find(pov);
        var d = world.LastDodge;
        var dist = me != null && d.Found ? (d.Target - me.Position).Length() : 0f;
        b.AppendLine($"  --- drawn at {seconds.ToString("0.00", CultureInfo.InvariantCulture)}s: POV at {(me != null ? Fmt(me.Position) : "?")}; recorded decision: {(d.Known ? d.Describe(dist) : "none yet")} ---");
        if (me == null)
            return b.ToString();
        var slot = Math.Max(0, world.Party.FindSlot(pov));
        if (module == null)
        {
            // no module: the guesser's zones, solved in the live dodge's player-centred window
            foreach (var z in guess!.Active)
            {
                var inIt = z.Shape.Check(me.Position, z.Origin, z.Rotation);
                b.AppendLine($"    guess for action {z.Action}: {z.Shape} at {Fmt(z.Origin)} rot {z.Rotation.Deg.ToString("0", CultureInfo.InvariantCulture)} in {(z.Activation - world.CurrentTime).TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)}s{(inIt ? "  <- you are in it" : "")}");
            }
            var th = new AIHints();
            TrashHints(guess, me, th);
            var tspot = ArenaPathfinder.Solve(th, world.CurrentTime, horizonSeconds: 5f, safetyMargin: 1f, moveSpeed: ArenaPathfinder.DefaultMoveSpeed, clearanceLead: 1f);
            var tv = !tspot.NeedToMove ? "safe, stay" : tspot.Found ? $"move to {Fmt(tspot.Target)}, {(tspot.Target - me.Position).Length().ToString("0.0", CultureInfo.InvariantCulture)}y away" : "wants to move, no safe spot";
            b.AppendLine($"    solver sees {th.ForbiddenZones.Count} guessed zone(s); offline solve (30y window, no footprint): {tv}");
            return b.ToString();
        }
        foreach (var c in module.Components)
        {
            if (c is Components.GenericAOEs g)
            {
                foreach (ref readonly var a in g.ActiveAOEs(slot, me))
                {
                    var inIt = a.Shape.Check(me.Position, a.Origin, a.Rotation);
                    b.AppendLine($"    {c.GetType().Name}: {a.Shape} at {Fmt(a.Origin)} rot {a.Rotation.Deg.ToString("0", CultureInfo.InvariantCulture)} in {(a.Activation - world.CurrentTime).TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)}s{(a.Risky ? "" : " (not risky)")}{(inIt ? "  <- you are in it" : "")}");
                }
            }
            else if (c is Components.GenericStackSpread ss && ss.Active)
                b.AppendLine($"    {c.GetType().Name}: {ss.ActiveStacks.Count} stack(s), {ss.ActiveSpreads.Count} spread(s)");
            else if (c is Components.GenericKnockback k && k.ActiveKnockbacks(slot, me).Length > 0)
                b.AppendLine($"    {c.GetType().Name}: {k.ActiveKnockbacks(slot, me).Length} knockback source(s)");
        }
        var hints = new AIHints();
        module.BuildAIHints(slot, me, hints);
        if (hints.ForbiddenDirections.Count > 0)
        {
            b.AppendLine($"    facing: you are looking {me.Rotation.Deg.ToString("0", CultureInfo.InvariantCulture)} deg");
            foreach (var (centre, half, act) in hints.ForbiddenDirections)
            {
                var off = MathF.Abs((me.Rotation - centre).Normalized().Deg);
                b.AppendLine($"      forbidden arc centred {centre.Deg.ToString("0", CultureInfo.InvariantCulture)} deg +/-{half.Deg.ToString("0", CultureInfo.InvariantCulture)}, resolving in {(act == default ? 0d : (act - world.CurrentTime).TotalSeconds).ToString("0.0", CultureInfo.InvariantCulture)}s; you are {off.ToString("0", CultureInfo.InvariantCulture)} deg off it{(off <= half.Deg ? "  <- LOOKING INTO IT" : "")}");
            }
            if (hints.TryFindBestFacing(world.CurrentTime.AddSeconds(5d), me.Rotation, out var want, out var hit))
            {
                var turn = MathF.Abs((want - me.Rotation).Normalized().Deg);
                b.AppendLine($"      Minerva would face {want.Deg.ToString("0", CultureInfo.InvariantCulture)} deg (a {turn.ToString("0", CultureInfo.InvariantCulture)} deg turn), gazes still on it: {hit}");
            }
        }
        var soonest = double.MaxValue;
        foreach (var z in hints.ForbiddenZones)
            soonest = Math.Min(soonest, (z.Activation - world.CurrentTime).TotalSeconds);
        var spot = ArenaPathfinder.Solve(hints, world.CurrentTime, horizonSeconds: 5f, safetyMargin: 1f, moveSpeed: ArenaPathfinder.DefaultMoveSpeed, clearanceLead: 1f);
        var verdict = !spot.NeedToMove ? "safe, stay" : spot.Found ? $"move to {Fmt(spot.Target)}, {(spot.Target - me.Position).Length().ToString("0.0", CultureInfo.InvariantCulture)}y away" : "wants to move, no safe spot";
        b.AppendLine($"    solver sees {hints.ForbiddenZones.Count} forbidden zone(s){(hints.ForbiddenZones.Count > 0 ? ", soonest in " + Math.Max(soonest, 0).ToString("0.0", CultureInfo.InvariantCulture) + "s" : "")}; offline solve: {verdict}");
        return b.ToString();
    }

    /// <summary>Seconds come from the 10Hz sampling: a share of the fight, not exact clock time.</summary>
    private static string GazeSummary(long gazeFrames, long reface, long hold, long impossible, int maxArcs, long samples)
    {
        if (gazeFrames == 0 || samples == 0)
            return "";
        var b = new StringBuilder();
        b.Append($"gazes: a forbidden facing was up for {gazeFrames / 10.0:0.0}s of {samples / 10.0:0.0}s ({100.0 * gazeFrames / samples:0}% of the fight), up to {maxArcs} arc(s) at once");
        b.Append($"; Minerva would have re-faced on {reface / 10.0:0.0}s of that ({(gazeFrames > 0 ? 100.0 * reface / gazeFrames : 0):0}% of the frames with a gaze up)");
        if (impossible > 0)
            b.Append($"; no fully safe heading existed for {impossible / 10.0:0.0}s");
        b.Append($"; the dodge's gaze hold would have blocked steering for {hold / 10.0:0.0}s");
        return b.ToString();
    }

    /// <summary>The live dodge's hints for trash, minus the footprint.</summary>
    private static void TrashHints(AutoHints guess, Actor me, AIHints into)
    {
        into.Clear();
        into.PlayerPosition = me.Position;
        into.Center = me.Position;
        into.Bounds = new ArenaBoundsCircle(30f);
        guess.AddForbiddenZones(into);
    }

    private static string Fmt(WPos p) => $"({p.X.ToString("0.0", CultureInfo.InvariantCulture)}, {p.Z.ToString("0.0", CultureInfo.InvariantCulture)})";

    // a stack or spread component that owns this action: the hit is the mechanic resolving, judged by who shared it
    private static (bool Spread, bool Stack) StackSpreadKind(ModuleBase? module, uint aid)
    {
        bool spread = false, stack = false;
        if (module != null)
            foreach (var c in module.Components)
                if (c is Components.GenericStackSpread s)
                {
                    var type = s.GetType();
                    if (type.GetField("SpreadAction")?.GetValue(s) is uint sa && sa == aid)
                        spread = true;
                    if (type.GetField("StackAction")?.GetValue(s) is uint ta && ta == aid)
                        stack = true;
                }
        return (spread, stack);
    }

    private static bool InsideAnyAoe(ModuleBase module, Actor me)
    {
        foreach (var c in module.Components)
        {
            if (c is Components.GenericAOEs g)
            {
                foreach (ref readonly var aoe in g.ActiveAOEs(module.Raid.ViewerSlot(me.InstanceID), me))
                    if (aoe.Shape.Check(me.Position, aoe.Origin, aoe.Rotation))
                        return true;
            }
            else if (c is Components.GenericStackSpread ss)
            {
                // a spread or stack circle is drawn ground as much as a cast's zone (Promathia's Comet on the tank)
                foreach (var sp in ss.ActiveSpreads)
                    if (me.Position.InCircle(sp.Target.Position, sp.Radius))
                        return true;
                foreach (var st in ss.ActiveStacks)
                    if (me.Position.InCircle(st.Target.Position, st.Radius))
                        return true;
            }
        }
        return false;
    }

    /// <summary>Is the POV the marked target of an active spread or stack right now (icon-driven ones have no cast id to match).</summary>
    private static (bool Spread, bool Stack) MarkedOn(ModuleBase module, Actor me)
    {
        bool spread = false, stack = false;
        foreach (var c in module.Components)
            if (c is Components.GenericStackSpread ss)
            {
                spread |= ss.IsSpreadTarget(me);
                stack |= ss.IsStackTarget(me);
            }
        return (spread, stack);
    }

    private const uint SprintStatus = 50;

    private static string SprintSummary(List<(double At, bool Came)> asks)
    {
        if (asks.Count == 0)
            return "";
        var came = asks.Count(a => a.Came);
        var when = string.Join(", ", asks.Take(8).Select(a => a.At.ToString("0.0", CultureInfo.InvariantCulture) + "s" + (a.Came ? "" : " (none)")));
        return $"sprint: Minerva asked {asks.Count} time(s) -- {when}; Sprint came within 1.5s for {came} of them";
    }

    private static string FrontSummary(long front, long samples)
    {
        if (samples < 10)
            return "";
        return $"boss's front: {front / 10.0:0.0}s of {samples / 10.0:0.0}s ({100.0 * front / samples:0}%) inside the front 90 degrees of a boss fighting someone else; a backline role keeps out of it";
    }

    private static bool BaitedOn(ModuleBase module, Actor me)
    {
        foreach (var c in module.Components)
            if (c is Components.GenericBaitAway b && b.ActiveBaitsOn(me).Count > 0)
                return true;
        return false;
    }

    /// <summary>
    /// Is this cast a step of something already shown: a rotating sequence (Philia's Cat o' Nine Tails) or a bait drawn
    /// from an icon? Yes when a drawn shape is due within a second of the cast ending, within two yalms of its aim.
    /// A cast at someone is held to that target, or an add's Fire would borrow any shape drawn near the add.
    /// </summary>
    private static bool AlreadyDrawn(ModuleBase module, Actor caster, ActorCastInfo cast, WorldState world)
    {
        var lands = world.CurrentTime.AddSeconds(cast.RemainingTime);
        var aimedAt = cast.TargetID != 0 && cast.TargetID != caster.InstanceID ? world.Actors.Find(cast.TargetID) : null;
        bool Near(WPos origin) => aimedAt != null
            ? (origin - aimedAt.Position).LengthSq() <= 4f
            : (origin - caster.Position).LengthSq() <= 4f || (origin - cast.LocXZ).LengthSq() <= 4f;
        bool Due(DateTime at) => at != default && Math.Abs((at - lands).TotalSeconds) <= 1d;
        foreach (var c in module.Components)
        {
            if (c is Components.GenericAOEs g)
            {
                foreach (var aoe in g.ActiveAOEs(0, module.PrimaryActor))
                    if (Due(aoe.Activation) && Near(aoe.Origin))
                        return true;
            }
            else if (c is Components.GenericBaitAway b)
            {
                foreach (var bait in b.CurrentBaits)
                    if (Due(bait.Activation) && (bait.Source.Position - caster.Position).LengthSq() <= 4f && (aimedAt == null || bait.Target == aimedAt))
                        return true;
            }
        }
        return false;
    }

    private static void DrawCounts(ModuleBase? module, List<int> into)
    {
        into.Clear();
        if (module == null)
            return;
        foreach (var c in module.Components)
            into.Add(c switch
            {
                Components.GenericAOEs g => g.ActiveAOEs(0, module.PrimaryActor).Length,
                Components.GenericStackSpread s => s.ActiveStacks.Count + s.ActiveSpreads.Count,
                Components.GenericKnockback k => k.ActiveKnockbacks(0, module.PrimaryActor).Length,
                _ => 0,
            });
    }

    /// <summary>Did any one component start showing more? Not summed, since one may blank as another lights up;
    /// a slot added mid-fight counts from zero.</summary>
    private static bool AnyRose(List<int> before, List<int> after)
    {
        for (var i = 0; i < after.Count; ++i)
            if (after[i] > (i < before.Count ? before[i] : 0))
                return true;
        return false;
    }

    // Actions watched without a zone (raidwides, tankbusters): any uint field whose name ends in Action.
    private static void CollectWatchedActions(ModuleComponent c, HashSet<uint> watched)
    {
        foreach (var f in c.GetType().GetFields())
        {
            if (f.FieldType == typeof(uint) && f.Name.EndsWith("Action", StringComparison.Ordinal))
                watched.Add((uint)f.GetValue(c)!);
            else if (f.FieldType == typeof(uint[]) && f.Name is "AIDs" or "Actions" or "WatchedActions")
                foreach (var a in (uint[])f.GetValue(c)!)
                    watched.Add(a);
        }
    }
}

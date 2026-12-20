using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Minerva;
using Minerva.Components;
using A = Minerva.PartyRolesConfig.Assignment;

// Minerva.Core self-test. Drives a hand-built op stream through a WorldState and asserts the
// result, with no game and no Dalamud running — the Phase 1 milestone. Returns non-zero on
// failure so it can gate CI/builds later.

var t = new Harness();

// ---------------------------------------------------------------------------
// 1. Geometry sanity (coordinate convention: 0 = south, CCW; +90 = east)
// ---------------------------------------------------------------------------
t.Section("Geometry");
{
    var east = 90f.Degrees().ToDirection();
    t.Near("90deg points east (+X)", east.X, 1f);
    t.Near("90deg has ~0 Z", east.Z, 0f);

    var south = 0f.Degrees().ToDirection();
    t.Near("0deg points south (-Z)", south.Z, 1f); // ToDirection = (sin,cos): 0 -> (0,1)

    var a = new WPos(0f, 0f);
    var b = new WPos(3f, 4f);
    t.Near("distance 3-4-5", (b - a).Length(), 5f);
    t.True("InCircle inside", b.InCircle(a, 5.01f));
    t.True("InCircle outside", !b.InCircle(a, 4.99f));

    var wrapped = 270f.Degrees().Normalized();
    t.Near("270deg normalizes to -90", wrapped.Deg, -90f, 0.01f);
}

// ---------------------------------------------------------------------------
// 1b. Arena bounds shapes: donut ring + arbitrary polygon (varied arena outlines)
// ---------------------------------------------------------------------------
t.Section("Arena bounds shapes");
{
    var c = new WPos(100, 100);

    // Donut ring: contained between inner and outer, excluded in the hole and outside
    var donut = new ArenaBoundsDonut(5f, 20f);
    t.True("donut contains a point on the rim", donut.Contains(c, new WPos(110, 100)));  // 10y from center
    t.True("donut excludes the central hole", !donut.Contains(c, new WPos(103, 100)));   // 3y < inner 5
    t.True("donut excludes outside the rim", !donut.Contains(c, new WPos(125, 100)));    // 25y > outer 20
    t.Near("donut radius is the outer radius", donut.Radius, 20f);
    t.NotNull("donut draws an inner boundary loop", donut.InnerContour(c));

    // Polygon: an L-shape (full square with the top-right quadrant cut out) — exercises concavity
    var poly = new ArenaBoundsPolygon(
        new WDir(-10, -10), new WDir(0, -10), new WDir(0, 0), new WDir(10, 0), new WDir(10, 10), new WDir(-10, 10));
    t.True("polygon contains a solid quadrant", poly.Contains(c, new WPos(95, 95)));      // top-left, inside
    t.True("polygon excludes the cut-out quadrant", !poly.Contains(c, new WPos(105, 95))); // top-right, removed
    t.True("polygon contains the bottom-right", poly.Contains(c, new WPos(105, 105)));    // inside
    t.True("polygon excludes a point outside the hull", !poly.Contains(c, new WPos(130, 100)));
    t.Near("polygon extent is the farthest vertex", poly.Extent, MathF.Sqrt(200f));
    t.Near("and its radius, as BossmodReborn measures it, the furthest along either axis", poly.Radius, 10f);
    t.Eq("polygon contour has one point per vertex", poly.Contour(c).Count, 6);
    t.True("solid arena has no inner loop", new ArenaBoundsCircle(20f).InnerContour(c) == null);
    t.Eq("solid arena has no obstacles", new ArenaBoundsCircle(20f).Obstacles(c).Count, 0);

    // Custom bounds with cut-outs: a Treno-style field of boulders. Every obstacle must be drawable,
    // not just the first — the LoS mechanic is "hide behind one", so a partial draw is a wrong answer.
    var boulders = new ArenaBoundsCustom(
        [new Square(c, 19.5f)],
        [new Polygon(new(90f, 100f), 2f, 16), new Polygon(new(110f, 100f), 2.5f, 16), new Polygon(new(100f, 112f), 1.5f, 16)]);
    t.Eq("custom bounds expose every cut-out", boulders.Obstacles(c).Count, 3);
    // Extent drives the radar's zoom, so it must be the true circumradius, not the bounding-box diagonal:
    // a round field must not claim to be sqrt(2) bigger than it is, while a square's corner is genuinely farthest.
    t.Near("round custom bounds report their own extent", new ArenaBoundsCustom([new Polygon(c, 19.5f, 64)]).Extent, 19.5f, 0.1f);
    t.Near("square custom bounds reach to the corner", new ArenaBoundsCustom([new Square(c, 19.5f)]).Extent, 19.5f * MathF.Sqrt(2f), 0.1f);
    // Radius is what ported modules compare, so it is BossmodReborn's: a square's half-side, not its half-diagonal.
    // Moko the Restless, 2026-10-18: "is the arena still the big one" read 28.3 for a 20y square and was always yes.
    t.Near("a square's radius is its half-side, as BossmodReborn's", new ArenaBoundsSquare(20f).Radius, 20f);
    t.Near("and its extent the corner", new ArenaBoundsSquare(20f).Extent, 20f * MathF.Sqrt(2f), 0.01f);
    t.Near("a rectangle's radius is its longer half-side", new ArenaBoundsRect(10f, 25f).Radius, 25f);
    t.Near("a square custom floor's radius is its half-side too", new ArenaBoundsCustom([new Square(c, 19.5f)]).Radius, 19.5f, 0.1f);
    // the radar draws a custom zone from its combined polygon, so a band keeps its hole: Moko's edge band, a 24.5y square
    // less a 20y one, was painted as the whole square
    var band = new AOEShapeCustom(c, [new Square(c, 24.5f)], [new Square(c, 20f)]);
    t.True("a band's combined polygon is one piece with one hole, anchored where it was built",
        band.Polygon.Parts.Count == 1 && band.Polygon.Parts[0].HoleStarts.Count == 1 && band.PolygonOrigin == c);
    t.True("and inside the hole is not in the zone", !band.Check(c + new WDir(5f, 5f), c, default) && band.Check(c + new WDir(22f, 0f), c, default));
    t.True("custom bounds exclude the third boulder", !boulders.Contains(c, new WPos(100f, 112f)));
    t.True("custom bounds contain open floor", boulders.Contains(c, new WPos(100f, 90f)));
}

// ---------------------------------------------------------------------------
// 2. WorldState op stream: create -> move -> cast -> status -> die -> destroy
// ---------------------------------------------------------------------------
t.Section("WorldState op stream");
{
    var ws = new WorldState(qpf: 10_000_000, gameVersion: "test");

    // event counters prove ops announce their changes
    int added = 0, moved = 0, castStarted = 0, castFinished = 0, statusGain = 0, removed = 0;
    ActorCastEvent? seenCastEvent = null;
    ws.Actors.Added.Subscribe(_ => added++);
    ws.Actors.Moved.Subscribe(_ => moved++);
    ws.Actors.CastStarted.Subscribe(_ => castStarted++);
    ws.Actors.CastFinished.Subscribe((_, _) => castFinished++);
    ws.Actors.StatusGain.Subscribe((_, _) => statusGain++);
    ws.Actors.Removed.Subscribe(_ => removed++);
    ws.Actors.CastEvent.Subscribe((_, ev) => seenCastEvent = ev);

    var opLog = new List<string>();
    ws.Modified.Subscribe(op => opLog.Add(op.ToString()));

    const ulong boss = 0x400000001;
    const ulong player = 0x100000001;

    // frame + zone
    ws.Execute(new WorldState.OpFrameStart(Frame(ws, 0), TimeSpan.Zero));
    ws.Execute(new WorldState.OpZoneChange(zone: 1000, cfcID: 832));
    t.Eq("zone set", ws.CurrentZone, (ushort)1000);
    t.Eq("cfc set", ws.CurrentCFCID, (ushort)832);

    // spawn two actors
    ws.Execute(new ActorState.OpCreate(player, 0x2000, 0, "Hero", 0, ActorType.Player, new Vector4(100, 0, 100, 0), 0.5f, new ActorHPMP(50000, 50000, 0, 10000, 10000), true, true, 0));
    ws.Execute(new ActorState.OpCreate(boss, 0x4115, 1, "Valigarmanda", 12854, ActorType.Enemy, new Vector4(100, 0, 90, 0), 20f, new ActorHPMP(2_000_000, 2_000_000, 0, 0, 0), true, false, 0));
    t.Eq("two actors exist", ws.Actors.Actors.Count, 2);
    t.Eq("added fired twice", added, 2);
    t.NotNull("find boss", ws.Actors.Find(boss));
    t.Eq("boss oid", ws.Actors.Find(boss)!.OID, 0x4115u);

    // party slot 0 -> player, resolves to the live actor
    ws.Execute(new PartyState.OpModify(0, new PartyState.Member(0xC0FFEE, player)));
    t.NotNull("party slot 0 resolves", ws.Party.Actor(0));
    t.Eq("party member is hero", ws.Party.Actor(0)!.Name, "Hero");

    // move boss
    ws.Execute(new ActorState.OpMove(boss, new Vector4(100, 0, 100, MathF.PI)));
    var bossActor = ws.Actors.Find(boss)!;
    t.Near("boss moved to z=100", bossActor.Position.Z, 100f);
    t.Near("boss faces north (pi)", bossActor.Rotation.Rad, MathF.PI, 0.001f);
    t.Eq("moved fired once", moved, 1);

    // start a 5s cast
    var cast = new ActorCastInfo { Action = ActionID.MakeSpell(36158u), TargetID = player, TotalTime = 5f, ElapsedTime = 0f, Rotation = bossActor.Rotation };
    ws.Execute(new ActorState.OpCastInfo(boss, cast));
    t.NotNull("boss is casting", bossActor.CastInfo);
    t.Eq("castStarted fired", castStarted, 1);

    // advance three 1s frames -> cast should be at 3s elapsed
    for (var i = 1; i <= 3; i++)
        ws.Execute(new WorldState.OpFrameStart(Frame(ws, (uint)i, dtSeconds: 1f), TimeSpan.FromSeconds(1)));
    t.Near("cast elapsed ~3s after 3 frames", bossActor.CastInfo!.ElapsedTime, 3f, 0.001f);
    t.Near("cast remaining ~2s", bossActor.CastInfo!.RemainingTime, 2f, 0.001f);

    // a hitching client re-reports the same cast with the progress jumped forward -- the sync sends a
    // fresh cast-info for it, and treating that as a second cast start makes every component draw its
    // zone twice. Double Trouble, 2026-09-19: one Dual Cut pair arrived three times at 15 fps.
    ws.Execute(new ActorState.OpCastInfo(boss, new ActorCastInfo { Action = ActionID.MakeSpell(36158u), TargetID = player, TotalTime = 5f, ElapsedTime = 3.6f, Rotation = bossActor.Rotation }));
    t.Eq("a jumped elapsed time is the same cast, not a new one", castStarted, 1);
    t.Near("the jump is taken", bossActor.CastInfo!.ElapsedTime, 3.6f, 0.001f);

    // and one reported from behind, by a client that hitched, is the same cast too. Moko the Restless, 2026-10-18: a
    // re-report 0.29s behind counted as a second cast, and a 270-degree cone stayed on the arena for the whole fight.
    ws.Execute(new ActorState.OpCastInfo(boss, new ActorCastInfo { Action = ActionID.MakeSpell(36158u), TargetID = player, TotalTime = 5f, ElapsedTime = 3.1f, Rotation = bossActor.Rotation }));
    t.Eq("a re-report half a second behind is the same cast", castStarted, 1);

    // the same action starting over does announce itself: the progress goes back to the beginning
    ws.Execute(new ActorState.OpCastInfo(boss, new ActorCastInfo { Action = ActionID.MakeSpell(36158u), TargetID = player, TotalTime = 5f, ElapsedTime = 0f, Rotation = bossActor.Rotation }));
    t.Eq("a restarted cast is a new cast", castStarted, 2);

    // The next cast of a sequence can arrive before the last is cleared. Phantom Hydra, 2026-10-19: six 0.7s breath
    // visuals back to back from one helper, each at a new angle; one read as the last re-reported, and every cone after
    // it was drawn one out.
    var visual = new ActorCastInfo { Action = ActionID.MakeSpell(47212u), TotalTime = 0.7f, ElapsedTime = 0.7f, Rotation = (-60f).Degrees() };
    ws.Execute(new ActorState.OpCastInfo(boss, visual));
    t.Eq("a visual starts", castStarted, 3);
    ws.Execute(new ActorState.OpCastInfo(boss, new ActorCastInfo { Action = ActionID.MakeSpell(47212u), TotalTime = 0.7f, ElapsedTime = 0.04f, Rotation = 60f.Degrees() }));
    t.Eq("the next one, aimed elsewhere, is a new cast though nothing cleared the last", castStarted, 4);
    ws.Execute(new ActorState.OpCastInfo(boss, new ActorCastInfo { Action = ActionID.MakeSpell(47212u), TotalTime = 0.7f, ElapsedTime = 0.7f, Rotation = 60f.Degrees() }));
    ws.Execute(new ActorState.OpCastInfo(boss, new ActorCastInfo { Action = ActionID.MakeSpell(47212u), TotalTime = 0.7f, ElapsedTime = 0.03f, Rotation = 60f.Degrees() }));
    t.Eq("and one aimed the same way, started over on a short cast, is new too", castStarted, 5);
    ws.Execute(new ActorState.OpCastInfo(boss, new ActorCastInfo { Action = ActionID.MakeSpell(47212u), TotalTime = 0.7f, ElapsedTime = 0.25f, Rotation = 60f.Degrees() }));
    t.Eq("while a re-report a little ahead of that is not", castStarted, 5);

    // cast resolves: fire snapshot event, then clear cast
    ws.Execute(new ActorState.OpCastEvent(boss, new ActorCastEvent(ActionID.MakeSpell(36158u), player, bossActor.Rotation, new Vector3(100, 0, 100), 42)));
    ws.Execute(new ActorState.OpCastInfo(boss, null));
    t.True("cast cleared", bossActor.CastInfo == null);
    t.Eq("castFinished fired", castFinished, 1);
    t.NotNull("cast event observed", seenCastEvent);
    t.True("cast event action matches", seenCastEvent!.Action.IsSpell(36158u));

    // apply a status to the player
    ws.Execute(new ActorState.OpStatus(player, 0, new ActorStatus(1871, 0, ws.FutureTime(15), boss)));
    t.NotNull("player has status", ws.Actors.Find(player)!.FindStatus(1871u));
    t.Eq("statusGain fired", statusGain, 1);

    // The game replaces a status in place, with no removal in between: Iambe's Forward March becomes Forced March in
    // the same slot (recording 2026-08-24). BossmodReborn counts the replaced status as lost; Minerva did not, so a
    // forced march queued on Forward March was never cleared and held the dodge still (Inconstant Gardener, 2026-09-14).
    {
        var lostIds = new List<uint>();
        var slotWorld = new WorldState(10_000_000, "test");
        slotWorld.Execute(new WorldState.OpFrameStart(Frame(slotWorld, 0), TimeSpan.Zero));
        slotWorld.Execute(new ActorState.OpCreate(0x10000001, 0x2000, 0, "Marcher", 0, ActorType.Player, new Vector4(0, 0, 0, 0), 0.5f, default, true, true, 0));
        using var lostSub = slotWorld.Actors.StatusLose.Subscribe((a, i) => lostIds.Add(a.Statuses[i].ID));
        slotWorld.Execute(new ActorState.OpStatus(0x10000001, 7, new ActorStatus(5142, 0, slotWorld.FutureTime(5), 0x40000001)));
        slotWorld.Execute(new ActorState.OpStatus(0x10000001, 7, new ActorStatus(1257, 1, slotWorld.FutureTime(2), 0x40000001)));
        t.True($"a status replaced in its slot counts as lost (lost: {string.Join(",", lostIds)})", lostIds.Count == 1 && lostIds[0] == 5142);
        slotWorld.Execute(new ActorState.OpStatus(0x10000001, 7, new ActorStatus(1257, 2, slotWorld.FutureTime(2), 0x40000001)));
        t.True("the same status refreshed in its slot is not lost", lostIds.Count == 1);
    }

    // snapshot round-trip: rebuild a fresh WorldState from CompareToInitial ops
    var snapshot = ws.CompareToInitial();
    var ws2 = new WorldState(ws.QPF, ws.GameVersion);
    foreach (var op in snapshot)
        ws2.Execute(op);
    t.Eq("snapshot rebuilds actor count", ws2.Actors.Actors.Count, ws.Actors.Actors.Count);
    t.Eq("snapshot rebuilds zone", ws2.CurrentZone, ws.CurrentZone);
    t.NotNull("snapshot rebuilds party slot 0", ws2.Party.Actor(0));
    t.NotNull("snapshot rebuilds player status", ws2.Actors.Find(player)!.FindStatus(1871u));

    // kill + destroy the boss
    ws.Execute(new ActorState.OpDead(boss, true));
    t.True("boss dead", ws.Actors.Find(boss)!.IsDead);
    ws.Execute(new ActorState.OpDestroy(boss));
    t.True("boss removed from world", ws.Actors.Find(boss) == null);
    t.Eq("removed fired", removed, 1);
    t.Eq("one actor left", ws.Actors.Actors.Count, 1);

    // op log captured every mutation as serializable text
    t.True("op log non-empty", opLog.Count > 10);
    Console.WriteLine($"\n  (captured {opLog.Count} serialized ops; sample:)");
    foreach (var line in opLog.Take(6))
        Console.WriteLine($"    {line}");
}

// ---------------------------------------------------------------------------
// 3. Module framework: SimpleAOEs driven by cast start/finish events
// ---------------------------------------------------------------------------
t.Section("Module framework");
{
    var ws = new WorldState(10_000_000, "test");
    ws.Execute(new WorldState.OpFrameStart(Frame(ws, 0), TimeSpan.Zero));

    const ulong boss = 0x400000009;
    ws.Execute(new ActorState.OpCreate(boss, 0x1234, 0, "Dummy", 0, ActorType.Enemy, new Vector4(100, 0, 100, 0), 5f, new ActorHPMP(1000, 1000, 0, 0, 0), true, false, 0));

    var module = new TestModule(ws, ws.Actors.Find(boss)!) { Arena = new NullArena() };
    module.BuildStates(); // activates TestCircleAOE via TestModuleStates
    var comp = module.FindComponent<TestCircleAOE>();
    t.NotNull("component activated by states", comp);

    // no AOE before the cast
    t.Eq("no AOE initially", comp!.ActiveAOEs(0, ws.Actors.Find(boss)!).Length, 0);

    // boss begins the tracked cast -> one AOE, hit-testing a point inside its 5y circle
    var cast = new ActorCastInfo { Action = ActionID.MakeSpell(100u), TotalTime = 5f, Rotation = default, Location = new Vector3(100, 0, 100) };
    ws.Execute(new ActorState.OpCastInfo(boss, cast));
    var aoes = comp.ActiveAOEs(0, ws.Actors.Find(boss)!);
    t.Eq("one AOE after cast start", aoes.Length, 1);
    t.True("point inside AOE detected", aoes[0].Check(new WPos(102, 100)));
    t.True("point outside AOE clear", !aoes[0].Check(new WPos(110, 100)));

    // Knocked off the floor with nothing aimed at you: the solve used to look at the character, find no
    // AOE on them and answer "stay", so anyone a knockback put outside the arena stood there. Quaqua,
    // 2026-09-20: three and a third yalms out for eight seconds, the dodge reporting a spot found and no
    // need to walk to it.
    {
        var lost = new AIHints { Center = new WPos(0, 0), Bounds = new ArenaBoundsCircle(20f), PlayerPosition = new WPos(0, 25) };
        var back = ArenaPathfinder.Solve(lost, DateTime.UtcNow);
        t.True("being off the floor is a reason to move", back.NeedToMove);
        t.True("and the way back in is found", back.Found);
        t.True("which leads onto the floor", back.Target.InCircle(new WPos(0, 0), 20f));

        var home = new AIHints { Center = new WPos(0, 0), Bounds = new ArenaBoundsCircle(20f), PlayerPosition = new WPos(0, 5) };
        t.True("standing on it with nothing aimed at you still means stay", !ArenaPathfinder.Solve(home, DateTime.UtcNow).NeedToMove);
    }

    // a player standing in it should get a risk hint
    var hints = new ModuleComponent.TextHints();
    var inside = new Actor(0x1, 1, 0, "P", 0, ActorType.Player, new Vector4(101, 0, 100, 0));
    module.AddHints(0, inside, hints);
    t.True("player inside gets a hint", hints.Count > 0 && hints[0].risk);

    // cast resolves -> AOE clears
    ws.Execute(new ActorState.OpCastInfo(boss, null));
    t.Eq("AOE cleared after cast finish", comp.ActiveAOEs(0, ws.Actors.Find(boss)!).Length, 0);

    // A cast whose finish never arrives -- the caster despawns, a phase change moves on, the client
    // stutters and one of two reported copies has no event left to claim -- used to leave its zone on the
    // arena for the rest of the fight. Thunder God kept 200-second donuts alive at 380s.
    ws.Execute(new ActorState.OpCastInfo(boss, new ActorCastInfo { Action = ActionID.MakeSpell(100u), TotalTime = 5f, Location = new Vector3(100, 0, 100) }));
    t.Eq("zone up while the cast runs", comp.ActiveAOEs(0, ws.Actors.Find(boss)!).Length, 1);

    // still casting, long past its predicted resolution: a slow cast is not a stale one
    for (var i = 0; i < 9; i++)
        ws.Execute(new WorldState.OpFrameStart(Frame(ws, (uint)(100 + i), dtSeconds: 1f), TimeSpan.FromSeconds(1)));
    module.Update();
    t.Eq("a cast still in flight keeps its zone", comp.ActiveAOEs(0, ws.Actors.Find(boss)!).Length, 1);

    // the caster stops casting without the zone ever being taken off: overdue, and now provably over
    ws.Actors.Find(boss)!.CastInfo = null;
    module.Update();
    t.Eq("an unresolved zone is dropped once the cast is gone", comp.ActiveAOEs(0, ws.Actors.Find(boss)!).Length, 0);

    module.Dispose();
}

// A zone a component keeps after its cast on purpose (an empty OnCastFinished, as BossmodReborn writes it) is not stale.
// Cursed Resurgence, 2026-10-04: the centre puddle was swept three seconds after its cast, and Korha stood in it for six
// ticks of Necrohaze.
t.Section("A zone kept after its cast on purpose is not swept as stale");
{
    var ws = new WorldState(10_000_000, "test");
    ws.Execute(new WorldState.OpFrameStart(Frame(ws, 0), TimeSpan.Zero));
    const ulong boss = 0x40000000A;
    ws.Execute(new ActorState.OpCreate(boss, 0x1234, 0, "Dummy", 0, ActorType.Enemy, new Vector4(100, 0, 100, 0), 5f, new ActorHPMP(1000, 1000, 0, 0, 0), true, false, 0));
    var module = new TestModule(ws, ws.Actors.Find(boss)!) { Arena = new NullArena() };
    module.ActivateComponent<KeptCircleAOE>();
    var kept = module.FindComponent<KeptCircleAOE>()!;
    ws.Execute(new ActorState.OpCastInfo(boss, new ActorCastInfo { Action = ActionID.MakeSpell(101u), TotalTime = 4f, Location = new Vector3(100, 0, 100) }));
    ws.Execute(new ActorState.OpCastInfo(boss, null));
    for (var i = 0; i < 20; i++)
        ws.Execute(new WorldState.OpFrameStart(Frame(ws, (uint)(200 + i), dtSeconds: 1f), TimeSpan.FromSeconds(1)));
    module.Update();
    t.Eq("twenty seconds after its cast, the kept zone is still there", kept.ActiveAOEs(0, ws.Actors.Find(boss)!).Length, 1);
    module.Dispose();
}

// Adds components rank their adds for targeting, as BossmodReborn's do. They drew them and nothing else, so a module's
// "kill these first" never reached Minerva.Hints.PriorityTargets (Ogre's Wisps, 2026-10-25).
t.Section("Adds components rank their adds");
{
    var ws = new WorldState(10_000_000, "test");
    ws.Execute(new WorldState.OpFrameStart(Frame(ws, 0), TimeSpan.Zero));
    const ulong boss = 0x400000010, add = 0x400000011, multi = 0x400000012, pointless = 0x400000013, player = 0x100000014;
    ws.Execute(new ActorState.OpCreate(boss, 0x1234, 0, "Dummy", 0, ActorType.Enemy, new Vector4(100, 0, 100, 0), 5f, new ActorHPMP(1000, 1000, 0, 0, 0), true, false, 0));
    ws.Execute(new ActorState.OpCreate(add, 0x5001, 0, "add", 0, ActorType.Enemy, new Vector4(105, 0, 100, 0), 1f, new ActorHPMP(100, 100, 0, 0, 0), true, false, 0));
    ws.Execute(new ActorState.OpCreate(multi, 0x5002, 0, "multi", 0, ActorType.Enemy, new Vector4(95, 0, 100, 0), 1f, new ActorHPMP(100, 100, 0, 0, 0), true, false, 0));
    ws.Execute(new ActorState.OpCreate(pointless, 0x5003, 0, "pointless", 0, ActorType.Enemy, new Vector4(100, 0, 105, 0), 1f, new ActorHPMP(100, 100, 0, 0, 0), true, false, 0));
    ws.Execute(new ActorState.OpCreate(player, 0, 0, "me", 0, ActorType.Player, new Vector4(100, 0, 95, 0), 0.5f, new ActorHPMP(1000, 1000, 0, 0, 0), true, true, 0));
    var module = new TestModule(ws, ws.Actors.Find(boss)!) { Arena = new NullArena() };
    module.ActivateComponent<TestRankedAdd>();
    module.ActivateComponent<TestRankedMulti>();
    module.ActivateComponent<TestPointlessAdd>();
    var hints = new AIHints();
    module.BuildAIHints(0, ws.Actors.Find(player)!, hints);
    int Prio(ulong id) => hints.PotentialTargets.First(e => e.Actor.InstanceID == id).Priority;
    t.Eq("Adds gives its OID its priority", Prio(add), 2);
    t.True("and forbids DoTs when asked", hints.PotentialTargets.First(e => e.Actor.InstanceID == add).ForbidDOTs);
    t.Eq("AddsMulti gives its OIDs theirs", Prio(multi), 1);
    t.Eq("AddsPointless marks its adds pointless", Prio(pointless), AIHints.Enemy.PriorityPointless);
    module.Dispose();
}

// A component activated after the world is up is told the world as it is, as BossmodReborn does it. Iambe, 2026-10-19:
// Burst learnt its seeds from OnActorCreated, four of them were up before the module, and live it drew nothing for them.
t.Section("A component activated late is told what is already there");
{
    var ws = new WorldState(10_000_000, "test");
    ws.Execute(new WorldState.OpFrameStart(Frame(ws, 0), TimeSpan.Zero));
    const ulong boss = 0x40000000B, seed = 0x40000000C, player = 0x10000000D;
    ws.Execute(new ActorState.OpCreate(boss, 0x1234, 0, "Dummy", 0, ActorType.Enemy, new Vector4(100, 0, 100, 0), 5f, new ActorHPMP(1000, 1000, 0, 0, 0), true, false, 0));
    ws.Execute(new ActorState.OpCreate(seed, 0x4C43, 0, "seed", 0, ActorType.Enemy, new Vector4(105, 0, 100, 0), 0.5f, new ActorHPMP(10, 10, 0, 0, 0), false, false, 0));
    ws.Execute(new ActorState.OpCreate(player, 0, 0, "me", 0, ActorType.Player, new Vector4(95, 0, 100, 0), 0.5f, new ActorHPMP(1000, 1000, 0, 0, 0), true, true, 0));
    ws.Execute(new ActorState.OpCastInfo(seed, new ActorCastInfo { Action = ActionID.MakeSpell(48033u), TotalTime = 2f, Location = new Vector3(105, 0, 100) }));
    var module = new TestModule(ws, ws.Actors.Find(boss)!) { Arena = new NullArena() };
    module.ActivateComponent<WorldProbe>();
    var probe = module.FindComponent<WorldProbe>()!;
    t.True("an actor up before the component is one it knows", probe.Created.Contains(seed));
    t.True("and the cast it is part-way through", probe.Casts.Contains(48033u));
    t.True("and that it cannot be targeted", probe.Untargetable.Contains(seed));
    t.True("but players are not announced as created, as BossmodReborn has it", !probe.Created.Contains(player));
    const ulong later = 0x40000000E;
    ws.Execute(new ActorState.OpCreate(later, 0x4C43, 0, "seed", 0, ActorType.Enemy, new Vector4(110, 0, 100, 0), 0.5f, new ActorHPMP(10, 10, 0, 0, 0), true, false, 0));
    t.True("one that arrives afterwards is heard of as before, and nothing twice",
        probe.Created.Count(id => id == later) == 1 && probe.Created.Count(id => id == seed) == 1);
    module.Dispose();
}

// A component is told the animation bytes of a model-state change. The sync has carried them since 2026-09-06, but the
// modules were handed zeros, so every ported component keyed on them was blind: Loosefrox Inkyjots' Gobbie Bombs, 2026-10-25,
// start their 12y blast when AnimState1 turns 1, and none was ever drawn.
t.Section("A model-state change reaches components with its animation bytes");
{
    var ws = new WorldState(10_000_000, "test");
    ws.Execute(new WorldState.OpFrameStart(Frame(ws, 0), TimeSpan.Zero));
    const ulong boss = 0x400000015, bomb = 0x400000016;
    ws.Execute(new ActorState.OpCreate(boss, 0x1234, 0, "Dummy", 0, ActorType.Enemy, new Vector4(100, 0, 100, 0), 5f, new ActorHPMP(1000, 1000, 0, 0, 0), true, false, 0));
    ws.Execute(new ActorState.OpCreate(bomb, 0x4C69, 0, "bomb", 0, ActorType.Enemy, new Vector4(104, 0, 100, 0), 0.6f, new ActorHPMP(10, 10, 0, 0, 0), true, false, 0));
    var module = new TestModule(ws, ws.Actors.Find(boss)!) { Arena = new NullArena() };
    module.ActivateComponent<ModelStateProbe>();
    ws.Execute(new ActorState.OpModelState(bomb, 3, 1, 2));
    var probe = module.FindComponent<ModelStateProbe>()!;
    t.Eq("the model byte", probe.Last.Model, 3);
    t.Eq("AnimState1", probe.Last.Anim1, 1);
    t.Eq("AnimState2", probe.Last.Anim2, 2);
    module.Dispose();
}

// An interruptible cast marks its caster for the rotation plugin (Minerva.Hints.TargetsToInterrupt / TargetsToStun), as
// BossmodReborn's does. The port kept only the text cue: Ymir's Dreadwash, 2026-10-25, was never asked to be interrupted.
t.Section("An interruptible cast marks its caster to interrupt");
{
    var ws = new WorldState(10_000_000, "test");
    ws.Execute(new WorldState.OpFrameStart(Frame(ws, 0), TimeSpan.Zero));
    const ulong boss = 0x40000001F, caster = 0x400000020, player = 0x100000021;
    ws.Execute(new ActorState.OpCreate(boss, 0x1234, 0, "Dummy", 0, ActorType.Enemy, new Vector4(100, 0, 100, 0), 5f, new ActorHPMP(1000, 1000, 0, 0, 0), true, false, 0));
    ws.Execute(new ActorState.OpCreate(caster, 0x4C95, 0, "Sahagin", 0, ActorType.Enemy, new Vector4(110, 0, 100, 0), 2f, new ActorHPMP(1000, 1000, 0, 0, 0), true, false, 0));
    ws.Execute(new ActorState.OpCreate(player, 0, 0, "me", 0, ActorType.Player, new Vector4(100, 0, 95, 0), 0.5f, new ActorHPMP(1000, 1000, 0, 0, 0), true, true, 0));
    ws.Execute(new ActorState.OpCombat(caster, true));
    var module = new TestModule(ws, ws.Actors.Find(boss)!) { Arena = new NullArena() };
    module.ActivateComponent<TestInterruptible>();
    ws.Execute(new ActorState.OpCastInfo(caster, new ActorCastInfo { Action = ActionID.MakeSpell(48485u), TotalTime = 8f }));
    var hints = new AIHints();
    module.BuildAIHints(0, ws.Actors.Find(player)!, hints);
    var e = hints.PotentialTargets.First(x => x.Actor.InstanceID == caster);
    t.True("the caster is marked to interrupt", e.ShouldBeInterrupted);
    t.True("and to stun when the cast allows it", e.ShouldBeStunned);
    module.Dispose();
}

// A held destination is judged along the route planned to it, not the straight line, which crosses whatever the route
// bends round. Rosa, 2026-10-25 21:28: a route round a Liquid Hell pool failed the straight-line check at once, the
// destination hold lapsed, the navmesh path was re-issued every frame, and the walk drifted into the pool.
t.Section("A held route is judged along its corners, from where the walker is");
{
    var start = new WPos(0, 0);
    IReadOnlyList<WPos> route = [new WPos(5, 8), new WPos(12, 8), new WPos(16, 2)];
    t.Eq("at the start, every corner is ahead", ArenaPathfinder.RouteAhead(start, route, start).Count, 3);
    t.Eq("halfway up the first leg, still every corner", ArenaPathfinder.RouteAhead(start, route, new WPos(2.5f, 4)).Count, 3);
    var past = ArenaPathfinder.RouteAhead(start, route, new WPos(5, 8));
    t.True("on the first corner, it is dropped", past.Count == 2 && past[0] == route[1]);
    var late = ArenaPathfinder.RouteAhead(start, route, new WPos(14.2f, 4.9f));
    t.True("on the last leg, only the end", late.Count == 1 && late[0] == route[2]);

    // a live pool between start and end: the straight walk is not clear, the route round it is
    var hints = new AIHints();
    var now = new DateTime(2026, 10, 25, 21, 0, 0);
    hints.AddForbiddenZone(new SDCircle(new WPos(8, 1), 4f), now);
    t.True("the straight line through the pool is not clear", !hints.WalkIsClear(start, route[^1], now, 1f, 6f));
    t.True("the route round it is", ArenaPathfinder.RouteIsClear(hints, start, route, now, 1f, 6f));
}

// With its primary dead and nothing ranked, the enemies still fighting are ranked, so the dodge and Daedalus go to them.
// Loosefrox, 2026-10-25: Chewchum Popoto stood untargeted 17-19y away for 21s after Loosefrox died.
t.Section("A fight that outlives its primary ranks the enemies still fighting");
{
    var ws = new WorldState(10_000_000, "test");
    ws.Execute(new WorldState.OpFrameStart(Frame(ws, 0), TimeSpan.Zero));
    const ulong boss = 0x40000001B, second = 0x40000001C, idle = 0x40000001D, player = 0x10000001E;
    ws.Execute(new ActorState.OpCreate(boss, 0x1234, 0, "Dummy", 0, ActorType.Enemy, new Vector4(100, 0, 100, 0), 5f, new ActorHPMP(1000, 1000, 0, 0, 0), true, false, 0));
    ws.Execute(new ActorState.OpCreate(second, 0x5005, 0, "second", 0, ActorType.Enemy, new Vector4(110, 0, 100, 0), 5f, new ActorHPMP(1000, 1000, 0, 0, 0), true, false, 0));
    ws.Execute(new ActorState.OpCreate(idle, 0x5006, 0, "idle", 0, ActorType.Enemy, new Vector4(130, 0, 100, 0), 1f, new ActorHPMP(100, 100, 0, 0, 0), true, false, 0));
    ws.Execute(new ActorState.OpCreate(player, 0, 0, "me", 0, ActorType.Player, new Vector4(100, 0, 95, 0), 0.5f, new ActorHPMP(1000, 1000, 0, 0, 0), true, true, 0));
    ws.Execute(new ActorState.OpCombat(second, true));
    var module = new TestModule(ws, ws.Actors.Find(boss)!) { Arena = new NullArena() };
    var hints = new AIHints();
    module.BuildAIHints(0, ws.Actors.Find(player)!, hints);
    int Prio(ulong id) => hints.PotentialTargets.First(e => e.Actor.InstanceID == id).Priority;
    t.Eq("while the primary lives, nothing is raised", Prio(second), 0);
    ws.Execute(new ActorState.OpDead(boss, true));
    module.BuildAIHints(0, ws.Actors.Find(player)!, hints);
    t.Eq("with it dead, the one still fighting is ranked", Prio(second), 1);
    t.Eq("one not engaged is left as it was", Prio(idle), AIHints.Enemy.PriorityUndesirable);
    hints.PotentialTargets.First(e => e.Actor.InstanceID == second).Priority = 3;
    hints.RankSurvivors();
    t.Eq("a ranking the module made is left alone", Prio(second), 3);
    module.Dispose();
}

// A group knockback forgets a shove once its cast is over. It removed only its one watched action, which a group leaves
// unset, so every Shockwave stayed listed all fight (Younger Tablitaur, 2026-10-25).
t.Section("A group knockback drops a shove when its cast ends");
{
    var ws = new WorldState(10_000_000, "test");
    ws.Execute(new WorldState.OpFrameStart(Frame(ws, 0), TimeSpan.Zero));
    const ulong boss = 0x400000019, caster = 0x40000001A;
    ws.Execute(new ActorState.OpCreate(boss, 0x1234, 0, "Dummy", 0, ActorType.Enemy, new Vector4(100, 0, 100, 0), 5f, new ActorHPMP(1000, 1000, 0, 0, 0), true, false, 0));
    ws.Execute(new ActorState.OpCreate(caster, 0x233C, 0, "helper", 0, ActorType.Enemy, new Vector4(105, 0, 85, 0), 0.5f, default, false, false, 0));
    var module = new TestModule(ws, ws.Actors.Find(boss)!) { Arena = new NullArena() };
    module.ActivateComponent<TestKnockbackGroup>();
    var kb = module.FindComponent<TestKnockbackGroup>()!;
    ws.Execute(new ActorState.OpCastInfo(caster, new ActorCastInfo { Action = ActionID.MakeSpell(48202u), TotalTime = 10.5f, Location = new Vector3(105, 0, 85) }));
    t.Eq("listed while it is cast", kb.Casters.Count, 1);
    ws.Execute(new ActorState.OpCastInfo(caster, null));
    t.Eq("gone when the cast ends", kb.Casters.Count, 0);
    module.Dispose();
}

// A tankbuster bait is predicted tankbuster damage on its carrier, so Minerva.Hints.SecondsUntilTankbuster can warn a
// rotation plugin ahead of it (Daedalus Snarls the familiar onto it). Younger Tablitaur's 100-tonze Slash, 2026-10-25:
// the module flagged it tankbuster, BossmodReborn declares it with damageType, and Minerva predicted nothing.
t.Section("A tankbuster bait predicts tankbuster damage on whoever carries it");
{
    var ws = new WorldState(10_000_000, "test");
    ws.Execute(new WorldState.OpFrameStart(Frame(ws, 0), TimeSpan.Zero));
    const ulong boss = 0x400000017, player = 0x100000018;
    ws.Execute(new ActorState.OpCreate(boss, 0x1234, 0, "Dummy", 0, ActorType.Enemy, new Vector4(100, 0, 100, 0), 5f, new ActorHPMP(1000, 1000, 0, 0, 0), true, false, 0));
    ws.Execute(new ActorState.OpCreate(player, 0, 0, "me", 0, ActorType.Player, new Vector4(100, 0, 90, 0), 0.5f, new ActorHPMP(1000, 1000, 0, 0, 0), true, true, 0));
    ws.Execute(new PartyState.OpModify(2, new PartyState.Member(0xA3, player)));
    var module = new TestModule(ws, ws.Actors.Find(boss)!) { Arena = new NullArena() };
    module.ActivateComponent<TestTankbusterBait>();
    module.ActivateComponent<TestPlainBait>();
    ws.Execute(new ActorState.OpIcon(player, 412u, player));
    var hints = new AIHints();
    module.BuildAIHints(2, ws.Actors.Find(player)!, hints);
    var busters = hints.PredictedDamage.Where(p => p.type == AIHints.PredictedDamageType.Tankbuster).ToList();
    t.Eq("one tankbuster predicted", busters.Count, 1);
    t.True("on the carrier's party slot", busters.Count == 1 && busters[0].players.Raw == 1ul << 2);
    t.True("at the bait's resolution", busters.Count == 1 && Math.Abs((busters[0].activation - ws.CurrentTime).TotalSeconds - 9.1) < 0.01);
    module.Dispose();
}

// A raidwide cast is predicted raidwide damage on the party, named by the cast that announces it, as BossmodReborn's
// RaidwideCast records it. The port had dropped the prediction, so Minerva.Hints.SecondsUntilRaidwide never fired; and
// the action id lets a rotation plugin tell Durga's Atomic Ray (which a familiar's Cover does not take) from the rest.
t.Section("A raidwide is predicted on the party, with the action announcing it");
{
    var ws = new WorldState(10_000_000, "test");
    ws.Execute(new WorldState.OpFrameStart(Frame(ws, 0), TimeSpan.Zero));
    const ulong boss = 0x400000022, player = 0x100000023;
    ws.Execute(new ActorState.OpCreate(boss, 0x1234, 0, "Dummy", 0, ActorType.Enemy, new Vector4(100, 0, 100, 0), 5f, new ActorHPMP(1000, 1000, 0, 0, 0), true, false, 0));
    ws.Execute(new ActorState.OpCreate(player, 0, 0, "me", 0, ActorType.Player, new Vector4(100, 0, 90, 0), 0.5f, new ActorHPMP(1000, 1000, 0, 0, 0), true, true, 0));
    ws.Execute(new PartyState.OpModify(2, new PartyState.Member(0xA3, player)));
    var module = new TestModule(ws, ws.Actors.Find(boss)!) { Arena = new NullArena() };
    module.ActivateComponent<TestRaidwide>();
    module.ActivateComponent<TestRaidwideDelay>();

    var hints = new AIHints();
    module.BuildAIHints(2, ws.Actors.Find(player)!, hints);
    t.Eq("nothing predicted before a cast", hints.PredictedDamage.Count, 0);

    ws.Execute(new ActorState.OpCastInfo(boss, new ActorCastInfo { Action = ActionID.MakeSpell(49272u), TotalTime = 13f }));
    hints = new AIHints();
    module.BuildAIHints(2, ws.Actors.Find(player)!, hints);
    var raidwides = hints.PredictedDamage.Where(p => p.type == AIHints.PredictedDamageType.Raidwide).ToList();
    t.Eq("one raidwide predicted", raidwides.Count, 1);
    t.True("on the party", raidwides.Count == 1 && raidwides[0].players[2]);
    t.True("when the cast finishes", raidwides.Count == 1 && Math.Abs((raidwides[0].activation - ws.CurrentTime).TotalSeconds - 13) < 0.01);
    t.True("named by the cast", raidwides.Count == 1 && raidwides[0].action == 49272u);

    // a visual cast followed by an instant hit is named by the visual, the one on the bar
    ws.Execute(new ActorState.OpCastInfo(boss, null));
    ws.Execute(new ActorState.OpCastInfo(boss, new ActorCastInfo { Action = ActionID.MakeSpell(48900u), TotalTime = 5f }));
    hints = new AIHints();
    module.BuildAIHints(2, ws.Actors.Find(player)!, hints);
    raidwides = hints.PredictedDamage.Where(p => p.type == AIHints.PredictedDamageType.Raidwide).ToList();
    t.True("the delayed hit is named by its visual", raidwides.Count == 1 && raidwides[0].action == 48900u);
    t.True("and lands after it", raidwides.Count == 1 && Math.Abs((raidwides[0].activation - ws.CurrentTime).TotalSeconds - 7) < 0.01);
    module.Dispose();
}

// ---------------------------------------------------------------------------
// 4. Reflection registry: discovers [ModuleInfo] modules and instantiates them
// ---------------------------------------------------------------------------
t.Section("Module registry");
{
    var reg = ModuleRegistry.Build(typeof(RegisteredTestModule).Assembly);
    t.True("registry found at least one module", reg.Count >= 1);
    var forCFC = reg.ForCFC(999u);
    t.Eq("module indexed under its CFC id", forCFC.Count, 1);
    t.Eq("registry resolved primary OID", forCFC.Count == 1 ? forCFC[0].PrimaryActorOID : 0u, 0xABCDu);
    t.True("module explicitly marks primary death as completion", forCFC.Count == 1 && forCFC[0].Attr.PrimaryActorDeathEndsEncounter);

    var ws = new WorldState(10_000_000, "test");
    ws.Execute(new WorldState.OpFrameStart(Frame(ws, 0), TimeSpan.Zero));
    const ulong bossId = 0x400000011;
    ws.Execute(new ActorState.OpCreate(bossId, 0xABCD, 0, "RegBoss", 0, ActorType.Enemy, new Vector4(0, 0, 0, 0), 5f, default, true, false, 0));
    var built = forCFC[0].Create(ws, ws.Actors.Find(bossId)!);
    t.NotNull("registry can instantiate the module", built);
    t.NotNull("instantiated module built its component", built.FindComponent<TestCircleAOE>());
    built.Dispose();

    // quest solo duties: the attribute carries the quest id, the game says which duty that is
    var quests = ModuleRegistry.Build(q => q == 70001u ? 4242u : 0u, typeof(RegisteredTestModule).Assembly);
    t.Eq("quest module indexed under the resolved duty", quests.ForCFC(4242u).Count, 1);
    t.Eq("the quest id itself is no longer a key", quests.ForCFC(70001u).Count, 0);
    t.Eq("without a resolver the quest id stays the key (dormant, as before)", reg.ForCFC(70001u).Count, 1);
    var unresolved = ModuleRegistry.Build(q => 0u, typeof(RegisteredTestModule).Assembly);
    t.Eq("a quest the game does not know stays on its quest id", unresolved.ForCFC(70001u).Count, 1);

    // ... and is still found in a duty with no module of its own, by its boss alone (Messenger of the Winds, CFC 646,
    // is instanced content, so the quest lookup never places Garuda's quest 68696)
    t.True("an unplaced quest module is offered in a duty with no modules",
        unresolved.ForDuty(646u).Any(i => i.ModuleType == typeof(QuestProbeModule)));
    t.True("but not in a duty that has modules of its own", !unresolved.ForDuty(999u).Any(i => i.ModuleType == typeof(QuestProbeModule)));
    t.True("nor once the game data has placed it", !quests.ForDuty(646u).Any(i => i.ModuleType == typeof(QuestProbeModule)));
    t.True("offline, with no game data at all, the same fallback applies", reg.ForDuty(646u).Any(i => i.ModuleType == typeof(QuestProbeModule)));

    // a quest id in CFCID without Group = Quest is still a quest (The Resonant's Fordola, quest 68086, CFC 269)
    t.True("a module keyed on a quest id without the Quest group is offered too",
        unresolved.ForDuty(269u).Any(i => i.ModuleType == typeof(QuestIdProbeModule)));
    t.Eq("and placed when the game data knows its duty",
        ModuleRegistry.Build(q => q == 70002u ? 4243u : 0u, typeof(RegisteredTestModule).Assembly).ForCFC(4243u).Count, 1);
}

// ---------------------------------------------------------------------------
// 5. Replay round-trip: record a fight to text, parse it back, compare worlds
// ---------------------------------------------------------------------------
t.Section("Replay round-trip");
{
    // build a small fight and record it
    var live = new WorldState(10_000_000, "test-ver");
    var sw = new System.IO.StringWriter();
    using (var rec = new ReplayRecorder(live, sw))
    {
        live.Execute(new WorldState.OpFrameStart(Frame(live, 0), TimeSpan.Zero));
        live.Execute(new WorldState.OpZoneChange(1234, 826));
        const ulong boss = 0x40000AAAA;
        const ulong player = 0x10000BBBB;
        live.Execute(new ActorState.OpCreate(player, 0x2000, 0, "Adventurer Bob", 0, ActorType.Player, new Vector4(35, 0, -90, 0), 0.5f, new ActorHPMP(9000, 9000, 0, 0, 0), true, true, 0));
        live.Execute(new ActorState.OpCreate(boss, 0x4190, 1, "Prime Punutiy", 12723, ActorType.Enemy, new Vector4(35, 0, -95, 0), 8f, new ActorHPMP(500000, 500000, 0, 0, 0), true, false, 0));
        // a self-targeted 5s cast that resolves
        for (var i = 1; i <= 3; i++)
            live.Execute(new WorldState.OpFrameStart(Frame(live, (uint)i, 1f), TimeSpan.FromSeconds(1)));
        var cast = new ActorCastInfo { Action = ActionID.MakeSpell(36492u), TargetID = boss, TotalTime = 5f, Location = new Vector3(35, 0, -95) };
        live.Execute(new ActorState.OpCastInfo(boss, cast));
        live.Execute(new ActorState.OpStatus(player, 0, new ActorStatus(1871, 0, live.FutureTime(15), boss)));
        live.Execute(new ActorState.OpMove(boss, new Vector4(40, 0, -95, 1.5f)));
        live.Execute(new OpDodgeDecision(new DodgeDecision(true, true, new WPos(37f, -92f), DodgeReason.Danger, DodgeBlocker.None, true) { GazeUp = true, Turning = true, Mover = Mover.NavPath, MoverBusy = true, UptimeTargetID = boss, ForeignPath = true, ForeignRemaining = 21f, FollowerTaken = true }));
        live.Execute(new ActorState.OpCastInfo(boss, null));
    }

    var log = sw.ToString();
    t.True("recording produced lines", log.Split('\n').Length > 8);

    // recorder player-filter: excluding other players keeps the boss but drops non-party players
    {
        var w = new WorldState(10_000_000, "test");
        var fsw = new System.IO.StringWriter();
        const ulong bossId = 0x40000CCCC, meId = 0x10000AAAA, randoId = 0x10000FFFF, myPetId = 0x40000BBBB, randoPetId = 0x40000EEEE;
        using (var rec = new ReplayRecorder(w, fsw, excludeOtherPlayers: true, localPlayerId: meId))
        {
            w.Execute(new WorldState.OpFrameStart(Frame(w, 0), TimeSpan.Zero));
            w.Execute(new ActorState.OpCreate(bossId, 0x4190, 0, "Boss", 0, ActorType.Enemy, new Vector4(0, 0, 0, 0), 8f, default, true, false, 0));
            w.Execute(new ActorState.OpCreate(meId, 0x2000, 1, "Me", 0, ActorType.Player, new Vector4(1, 0, 1, 0), 0.5f, default, true, true, 0));
            w.Execute(new ActorState.OpCreate(randoId, 0x2000, 2, "Rando Player", 0, ActorType.Player, new Vector4(9, 0, 9, 0), 0.5f, default, true, true, 0));
            w.Execute(new ActorState.OpCreate(myPetId, 0x4E00, 3, "My Familiar", 0, ActorType.Pet, new Vector4(2, 0, 1, 0), 0.5f, default, true, true, meId));
            w.Execute(new ActorState.OpCreate(randoPetId, 0x4E00, 5, "Rando Familiar", 0, ActorType.Pet, new Vector4(9, 0, 8, 0), 0.5f, default, true, true, randoId));
            w.Execute(new ActorState.OpMove(randoId, new Vector4(8, 0, 8, 1f))); // noise from another player
            w.Execute(new ActorState.OpMove(bossId, new Vector4(0, 0, 2, 0)));
        }
        var flog = fsw.ToString();

        // A recording started mid-dodge carries the dodge in progress. Rows are written only when the decision changes,
        // so a steer already under way when recording began left no row at all: Lost on the Wind, 2026-09-14, the
        // radar showed the dodge's marker while the recording showed nothing for the first seven seconds.
        var dodging = new WorldState(10_000_000, "test");
        dodging.Execute(new WorldState.OpFrameStart(Frame(dodging, 0), TimeSpan.Zero));
        dodging.Execute(new OpDodgeDecision(new DodgeDecision(true, true, new WPos(3f, 4f), DodgeReason.Danger, DodgeBlocker.None, true)));
        var dsw = new System.IO.StringWriter();
        using (new ReplayRecorder(dodging, dsw))
        {
        }
        t.True("a recording started mid-dodge begins with the dodge in progress", dsw.ToString().Contains(" DODG "));

        t.True("filter keeps the boss", flog.Contains(bossId.ToString("X")));
        t.True("filter keeps the local player", flog.Contains(meId.ToString("X")));
        t.True("filter drops other players (create + moves)", !flog.Contains(randoId.ToString("X")));
        t.True("filter dropped rando's name too", !flog.Contains("Rando Player"));
        t.True("filter keeps the local player's own pet", flog.Contains(myPetId.ToString("X")));
        t.True("filter drops another player's pet", !flog.Contains(randoPetId.ToString("X")));
    }

    // parse it back and attach an analyzer during playback
    ReplayAnalysis? analysis = null;
    var replay = ReplayParser.Replay(new System.IO.StringReader(log), ws => analysis = ReplayAnalysis.Attach(ws));
    var rebuilt = replay.World;

    t.Eq("world version round-trips", rebuilt.GameVersion, "test-ver");
    t.Eq("zone round-trips", rebuilt.CurrentZone, (ushort)1234);
    t.Eq("cfc round-trips", rebuilt.CurrentCFCID, (ushort)826);
    t.Eq("actor count round-trips", rebuilt.Actors.Actors.Count, live.Actors.Actors.Count);

    var bossR = rebuilt.Actors.Find(0x40000AAAA);
    t.NotNull("boss reconstructed", bossR);
    t.Eq("boss name (with spaces) round-trips", bossR!.Name, "Prime Punutiy");
    t.Eq("boss OID round-trips", bossR.OID, 0x4190u);
    t.Near("boss moved position round-trips (x)", bossR.Position.X, 40f);
    t.Near("boss rotation round-trips", bossR.Rotation.Rad, 1.5f, 0.01f);
    t.NotNull("player status round-trips", rebuilt.Actors.Find(0x10000BBBB)!.FindStatus(1871u));
    // the dodge's decision rides in the same stream, so a hit can be explained from the log afterwards
    t.True("dodge decision round-trips", rebuilt.LastDodge is { Known: true, NeedToMove: true, Found: true, Reason: DodgeReason.Danger, Steering: true }
        && rebuilt.LastDodge.Target.AlmostEqual(new WPos(37f, -92f), 0.01f));
    t.True("the facing half of the decision round-trips", rebuilt.LastDodge is { GazeUp: true, Turning: true });
    t.True("the mover half of the decision round-trips", rebuilt.LastDodge is { Mover: Mover.NavPath, MoverBusy: true, MoverKnown: true });
    t.True("the uptime target round-trips", rebuilt.LastDodge.UptimeTargetKnown && rebuilt.LastDodge.UptimeTargetID == 0x40000AAAAul);
    t.True("another plugin's path in the follower round-trips", rebuilt.LastDodge is { ForeignPath: true, ForeignRemaining: 21f, FollowerTaken: true });
    {
        // a decision line written before the follower fields existed reads them as absent
        var before = new WorldState(10_000_000, "before");
        ReplayParser.Replay(new System.IO.StringReader("MINERVA-REPLAY 2 10000000 before 0\n0 DODG 7 571.547 -523.187 1 0 2 1 400023E0\n"), ws => before = ws);
        t.True("a decision line without follower fields reads no foreign path", before.LastDodge is { Known: true, Steering: true, ForeignPath: false, ForeignRemaining: 0f, FollowerTaken: false, MoverBusy: true });
    }
    t.True("a hit taken while another plugin's path ran and Minerva stood still names that path",
        new DodgeDecision(false, true, default, DodgeReason.None, DodgeBlocker.None, false) { Known = true, ForeignPath = true, ForeignRemaining = 21f }.Explain(true, 0f).Contains("another plugin's path"));
    t.True("a steer the follower keeps losing is named",
        new DodgeDecision(true, true, default, DodgeReason.Danger, DodgeBlocker.None, true) { Known = true, Mover = Mover.NavSteer, MoverKnown = true, MoverBusy = true, FollowerTaken = true }.Explain(true, 3f).Contains("losing the steer"));
    {
        // a decision line written before the mover fields existed still parses, with the mover unknown
        var old = new WorldState(10_000_000, "old");
        ReplayParser.Replay(new System.IO.StringReader("MINERVA-REPLAY 2 10000000 old 0\n0 DODG 7 -149.000 -864.000 1 0\n"), ws => old = ws);
        t.True("an older decision line parses without mover fields", old.LastDodge is { Known: true, NeedToMove: true, Steering: true, Mover: Mover.None, MoverBusy: false });
        t.True("an older decision line reads its uptime target as unknown", !old.LastDodge.UptimeTargetKnown && old.LastDodge.UptimeTargetID == 0ul);
    }
    t.True("a steer with an idle mover names the mover", new DodgeDecision(true, true, default, DodgeReason.Danger, DodgeBlocker.None, true) { Known = true, Mover = Mover.NavPath, MoverKnown = true }.Explain(true, 3f).Contains("nothing driving"));
    t.True("a hit while walking for uptime is a zone the module never drew",
        new DodgeDecision(true, true, default, DodgeReason.Uptime, DodgeBlocker.None, true) { Known = true }.Explain(true, 4f).Contains("did not draw"));
    t.True("a gaze hold explains itself", new DodgeDecision(true, true, default, DodgeReason.Danger, DodgeBlocker.Gaze, false) { Known = true }.Explain(true, 3f).Contains("gaze"));
    t.True("a fresh world knows no decision", !new WorldState(1, "x").LastDodge.Known);
    t.True("a hit while stunned is not a dodge failure",
        new DodgeDecision(true, true, default, DodgeReason.Danger, DodgeBlocker.Incapacitated, false) { Known = true }.Explain(true, 5f).Contains("stunned"));
    t.True("a hit with nothing drawn is called a module gap",
        new DodgeDecision(false, false, default, DodgeReason.None, DodgeBlocker.None, false).Explain(false, 0f).Contains("module gap"));
    t.True("a hit while auto-move is off says so",
        new DodgeDecision(true, true, default, DodgeReason.Danger, DodgeBlocker.AutoDodgeOff, false) { Known = true }.Explain(true, 3f).Contains("auto-move is off"));
    t.True("a hit while steering blames the lead, not the module",
        new DodgeDecision(true, true, default, DodgeReason.Danger, DodgeBlocker.None, true) { Known = true }.Explain(true, 3f).Contains("clearance lead"));
    t.True("a hit the dodge judged safe names the margin",
        new DodgeDecision(false, false, default, DodgeReason.None, DodgeBlocker.None, false) { Known = true }.Explain(true, 0f).Contains("margin"));
    t.True("a drawn hit in a recording without decisions says so instead of guessing",
        default(DodgeDecision).Explain(true, 0f).Contains("predates"));
    // the hits report's own wordings for mechanics meant to land (Shantotto, 2026-09-06: a self-spread and a
    // proximity AOE were both reported as dodge failures)
    var safeDecision = new DodgeDecision(false, false, default, DodgeReason.None, DodgeBlocker.None, false) { Known = true };
    ReplayValidator.Hit hit(bool drawn, bool inside, int hitCount, bool spread = false, bool stack = false, bool mine = false, string owner = "", bool proximity = false)
        => new(1.0, 1u, "boss", drawn, safeDecision, 0f, false, 0u, 180f, false) { Inside = inside, TargetsHit = hitCount, Spread = spread, Stack = stack, Mine = mine, Owner = owner, Proximity = proximity };
    t.True("your own spread landing alone is the mechanic done right", hit(true, true, 1, spread: true, mine: true).Why.Contains("alone"));
    t.True("your own spread catching others says so", hit(true, true, 2, spread: true, mine: true).Why.Contains("1 other player"));
    t.True("someone else's spread names them", hit(true, true, 2, spread: true, owner: "Rosa Discord").Why.StartsWith("Rosa Discord's spread"));
    t.True("a shared stack is expected damage", hit(true, true, 3, stack: true).Why.Contains("shared by 3"));
    t.True("a stack taken alone says nobody gathered", hit(true, true, 1, stack: true).Why.Contains("alone"));
    t.True("outside the drawn core with many hit is a proximity AOE", hit(true, false, 16, proximity: true).Why.Contains("proximity"));
    t.True("outside everything drawn with few hit is a shape too small", hit(true, false, 2).Why.Contains("smaller than the real one"));
    t.True("inside the drawn zone still asks the decision", hit(true, true, 2).Why.Contains("margin"));

    // The same thing said over and over buries what is worth reading: a Bozja night reported about a thousand hits,
    // 924 of them trash auto-attacking the tank, each on its own line.
    {
        ReplayValidator.Hit At(double seconds, uint action, bool drawn)
            => new(seconds, action, "mob", drawn, safeDecision, 0f, false, 0u, 180f, false) { SheetSingleTarget = !drawn, TargetsHit = 1 };
        var many = new List<ReplayValidator.Hit>();
        for (var i = 0; i < 20; ++i)
            many.Add(At(10d + i, 111u, false));
        many.Insert(7, At(16.5d, 222u, true));      // the one worth reading, in the middle of them
        var lines = ReplayValidator.HitLines(many);
        t.Eq("twenty of the same become one line, plus the one that differs", lines.Count, 2);
        t.True($"the collapsed line counts them and spans their time ({lines[0].Trim()})",
            lines[0].Contains("20x") && lines[0].Contains("10.0s to 29.0s"));
        t.True("and the different one is still written in full", lines[1].Contains("16.5s"));

        // two of a kind stay as they are: a count would say less than the two lines do
        var few = new List<ReplayValidator.Hit> { At(1d, 111u, false), At(2d, 111u, false) };
        t.Eq("a pair is not worth collapsing", ReplayValidator.HitLines(few).Count, 2);
    }

    // A module draws no zone for a cast that has none. The Thunder God, 2026-09-15: 35 auto-attacks and 12 tankbuster
    // hits on the tank were reported as module gaps, which buried the four hits that were about the dodge.
    var tankbuster = hit(false, false, 1) with { SheetSingleTarget = true };
    t.True($"a single-target hit is not a module gap ({tankbuster.Why})", tankbuster.Why.Contains("single-target") && !tankbuster.Why.Contains("module gap"));
    var arenaWide = hit(false, false, 1) with { SheetRaidwide = true };
    t.True("a circle bigger than the arena is not a module gap either", arenaWide.Why.Contains("no edge to walk out of") && !arenaWide.Why.Contains("module gap"));
    t.True("a cast with a real shape the module missed is still a module gap", hit(false, false, 1).Why.Contains("module gap"));

    // analyzer mined the cast + objects
    t.NotNull("analysis attached", analysis);
    t.True("analysis found the action", analysis!.ActionCount >= 1);
    t.True("analysis found objects", analysis.ObjectCount >= 1);

    var sheet = analysis.Render();
    t.True("fact sheet mentions the AID", sheet.Contains("36492"));
    t.True("fact sheet mentions CFC", sheet.Contains("cfc 826"));
    Console.WriteLine("\n--- fact sheet ---\n" + sheet);

    // interactive-playback timeline: parse the same log into stepped, frame-timestamped ops
    var timeline = ReplayParser.ParseTimeline(new System.IO.StringReader(log));
    t.True("timeline parsed ops", timeline.Ops.Count > 5);
    t.Eq("timeline version round-trips", timeline.GameVersion, "test-ver");
    t.True("timeline ticks are non-decreasing", IsSorted(timeline.Ops));
    t.True("timeline has a positive duration", timeline.DurationTicks > 0);
    t.True("snapshot ops share the fight start time (not 0)", timeline.StartTicks > 0);

    static bool IsSorted(System.Collections.Generic.IReadOnlyList<(long Ticks, WorldState.Operation Op)> ops)
    {
        for (var i = 1; i < ops.Count; ++i)
            if (ops[i].Ticks < ops[i - 1].Ticks)
                return false;
        return true;
    }
}

// ---------------------------------------------------------------------------
// 6. Module generation: facts + shape hints -> compilable module draft
// ---------------------------------------------------------------------------
t.Section("Extractor: correlation, names & phases");
{
    // Drive a synthetic replay through the analyzer so the correlation layer is exercised end-to-end.
    var ws = new WorldState(10_000_000, "test");
    var fi = 0u;
    void Adv(float dt) => ws.Execute(new WorldState.OpFrameStart(Frame(ws, fi++, dt), TimeSpan.FromSeconds(dt)));

    const ulong boss = 0x400000001, boss2 = 0x400000002, h1 = 0x400000010, h2 = 0x400000011;
    const ulong p1 = 0x100000001, p2 = 0x100000002, puddle = 0x400000050;
    var analysis = ReplayAnalysis.Attach(ws);

    Adv(0f); // establishes t0
    ws.Execute(new WorldState.OpZoneChange(1234, 826));
    ws.Execute(new ActorState.OpCreate(boss, 0x4190, 0, "Prime Punutiy", 0, ActorType.Enemy, new Vector4(35, 0, -95, 0), 8f, default, false, false, 0));
    ws.Execute(new ActorState.OpCreate(h1, 0x233C, 1, "", 0, ActorType.Helper, new Vector4(35, 0, -95, 0), 0.5f, default, true, false, 0));
    ws.Execute(new ActorState.OpCreate(h2, 0x233C, 2, "", 0, ActorType.Helper, new Vector4(35, 0, -95, 0), 0.5f, default, true, false, 0));
    ws.Execute(new ActorState.OpCreate(p1, 0x2000, 3, "P1", 0, ActorType.Player, new Vector4(40, 0, -90, 0), 0.5f, default, true, true, 0));
    ws.Execute(new ActorState.OpCreate(p2, 0x2000, 4, "P2", 0, ActorType.Player, new Vector4(30, 0, -90, 0), 0.5f, default, true, true, 0));
    ws.Execute(new ActorState.OpTargetable(boss, true)); // boss becomes targetable -> phase 1

    // helper for firing a self/location cast of a given aid
    void Cast(ulong caster, uint aid, ulong target, Vector3 loc = default)
    {
        ws.Execute(new ActorState.OpCastInfo(caster, new ActorCastInfo { Action = ActionID.MakeSpell(aid), TargetID = target, TotalTime = 5f, Location = loc }));
        ws.Execute(new ActorState.OpCastInfo(caster, null));
    }

    Cast(boss, 100u, boss);                          Adv(1f);   // big self circle (no location) -> raidwide
    Cast(boss, 101u, boss);                          Adv(1f);   // cone -> SimpleAOEs
    Cast(h1, 102u, h1, new Vector3(40, 0, -95));      Adv(1f);   // location circle -> SimpleAOEs
    Cast(boss, 103u, p1);                            Adv(1f);   // tankbuster (same target twice)
    Cast(boss, 103u, p1);                            Adv(1f);
    // simultaneous spread: two casters, same AID, same tick, different players
    ws.Execute(new ActorState.OpCastInfo(h1, new ActorCastInfo { Action = ActionID.MakeSpell(104u), TargetID = p1, TotalTime = 5f }));
    ws.Execute(new ActorState.OpCastInfo(h2, new ActorCastInfo { Action = ActionID.MakeSpell(104u), TargetID = p2, TotalTime = 5f }));
    ws.Execute(new ActorState.OpCastInfo(h1, null));
    ws.Execute(new ActorState.OpCastInfo(h2, null));
    Adv(1f);
    // tether-bait: tether appears, then a player-targeted cast within the window
    ws.Execute(new ActorState.OpTether(p1, new ActorTetherInfo(17, boss)));
    Cast(boss, 105u, p2);                            Adv(10f);  // (advance past the tether window)
    // icon spread: icon on a player, then a player-targeted cast
    ws.Execute(new ActorState.OpIcon(p1, 23u, p1));
    Cast(boss, 106u, p1);                            Adv(1f);
    // exaflare: the same location-targeted cast marches across the arena
    Cast(boss, 108u, boss, new Vector3(35, 0, -95));  Adv(1f);
    Cast(boss, 108u, boss, new Vector3(39, 0, -95));  Adv(1f);
    Cast(boss, 108u, boss, new Vector3(43, 0, -95));  Adv(1f);
    Cast(boss, 108u, boss, new Vector3(47, 0, -95));  Adv(1f);
    // line stack: a rectangle aimed at a player -> everyone lines up to share it
    Cast(boss, 109u, p1);                            Adv(1f);
    // voidzone: a lingering non-casting hazard object
    ws.Execute(new ActorState.OpCreate(puddle, 0x9999, 5, "Gas Cloud", 0, ActorType.Enemy, new Vector4(35, 0, -95, 0), 6f, default, false, false, 0));
    Adv(5f);
    ws.Execute(new ActorState.OpDestroy(puddle));
    // phase 2: a second boss form becomes targetable, then casts
    ws.Execute(new ActorState.OpCreate(boss2, 0x4179, 6, "Prime Punutiy", 0, ActorType.Enemy, new Vector4(35, 0, -95, 0), 8f, default, false, false, 0));
    ws.Execute(new ActorState.OpTargetable(boss2, true)); // -> phase 2
    Cast(boss2, 107u, boss2);                        Adv(1f);

    // stack: pile the party onto P1, then a player-targeted cast resolves with everyone clustered
    const ulong p3 = 0x100000003;
    ws.Execute(new ActorState.OpCreate(p3, 0x2000, 7, "P3", 0, ActorType.Player, new Vector4(80, 0, 80, 0), 0.5f, default, true, true, 0));
    ws.Execute(new ActorState.OpMove(p2, new Vector4(40, 0, -90, 0))); // onto P1 (P1 at 40,-90)
    ws.Execute(new ActorState.OpMove(p3, new Vector4(41, 0, -90, 0)));
    Cast(boss, 300u, p1);                            Adv(1f);
    ws.Execute(new ActorState.OpMove(p2, new Vector4(30, 0, -90, 0))); // disperse again
    ws.Execute(new ActorState.OpMove(p3, new Vector4(80, 0, 80, 0)));

    // gaze: self-cast with the party turned away from the boss (players south of boss, facing south)
    ws.Execute(new ActorState.OpMove(p1, new Vector4(35, 0, -80, 0)));
    ws.Execute(new ActorState.OpMove(p2, new Vector4(37, 0, -80, 0)));
    Cast(boss, 301u, boss);                          Adv(1f);

    // knockback: self-cast near the party, then everyone is shoved radially outward from the boss
    ws.Execute(new ActorState.OpMove(p1, new Vector4(35, 0, -90, MathF.PI))); // near boss, facing it (no gaze)
    ws.Execute(new ActorState.OpMove(p2, new Vector4(37, 0, -90, MathF.PI)));
    Cast(boss, 302u, boss);                          Adv(0.2f);
    ws.Execute(new ActorState.OpMove(p1, new Vector4(35, 0, -78, MathF.PI))); // shoved ~12y out
    ws.Execute(new ActorState.OpMove(p2, new Vector4(37, 0, -78, MathF.PI)));
    Adv(1.2f); // past the knockback settle delay

    // concentric: three different ground casts at the same spot in quick succession -> a bullseye
    Cast(boss, 310u, boss, new Vector3(35, 0, -95));  Adv(0.5f);
    Cast(boss, 311u, boss, new Vector3(35, 0, -95));  Adv(0.5f);
    Cast(boss, 312u, boss, new Vector3(35, 0, -95));  Adv(0.5f);

    // tether-telegraphed AOE: a tether, then a non-player self/location cast with a known shape -> TetherAOEs
    ws.Execute(new ActorState.OpTether(h1, new ActorTetherInfo(55, boss)));
    Cast(h1, 120u, h1, new Vector3(35, 0, -95));      Adv(1f);

    // a nearby player casting their own ability -> must be ignored (open-field noise)
    Cast(p1, 88888u, boss);                          Adv(1f);

    // an environment object spawning mid-fight -> arena-change scaffold in the draft
    ws.Execute(new ActorState.OpCreate(0x400000060, 0x1EBD5C, 8, "Deathwall", 0, ActorType.EventObj, new Vector4(35, 0, -95, 0), 0.5f, default, false, false, 0));
    Adv(1f);

    var input = analysis.BuildGenerationInput();
    t.Eq("boss identified from phase timeline", input.BossOID, 0x4190u);
    t.Eq("two phases detected", input.Phases.Count, 2);

    var gen = new Minerva.Generation.ModuleGenerator(new StubShapeResolver(), new StubNameResolver());
    var result = gen.Generate(input);
    var code = result.Code;

    // names from the (stub) resolver
    // Which boss of this duty the module is for. Several bosses share one CFC -- every boss in Occult
    // Crescent North Horn reports 1093 -- so without this the registry falls back to reading OID.Boss by
    // name, and a draft can activate for the wrong fight or for none.
    t.True("the draft names its boss explicitly", code.Contains("PrimaryActorOID = 0x4190u"));

    // ...and two bosses from one duty have to be able to coexist: same file name, same namespace or same
    // class name and the second draft either overwrites the first or refuses to compile beside it
    t.True("the class is named after the boss, not the duty", code.Contains("class D826PrimePunutiy("));
    t.True("and so is the namespace", code.Contains("namespace Minerva.Generated.D826PrimePunutiy;"));
    t.True("as is the file it is written to", input.DraftFileName() == "D826PrimePunutiy.generated.cs");

    t.True("AID enum uses real action names", code.Contains("PunutiyPress = 100"));
    t.True("component class uses the action name", code.Contains("sealed class Hydrowave"));
    // correlation-based classification
    t.True("big self circle -> RaidwideCast", code.Contains("Components.RaidwideCast(module, (uint)AID.PunutiyPress)"));
    // A circle too big to escape is a raidwide wherever it is aimed. Requiring self-targeting let Arch
    // Kelpie's 60y location-targeted Water IV through as an ordinary AOE, which forbids the whole floor.
    t.True("a circle larger than the arena is never an avoidable AOE",
        !code.Contains("SimpleAOEs(module, (uint)AID.PunutiyPress"));
    t.True("cone -> SimpleAOEs", code.Contains("Components.SimpleAOEs(module, (uint)AID.Hydrowave, new AOEShapeCone("));
    t.True("same-target repeat -> tankbuster", code.Contains("IceTalon: tankbuster"));
    t.True("simultaneous player casts -> SpreadFromCastTargets", code.Contains("Components.SpreadFromCastTargets(module, (uint)AID.CalamitousCry"));
    t.True("preceding tether -> BaitAwayTethers", code.Contains("Components.BaitAwayTethers(module, 17u)"));
    t.True("preceding icon -> SpreadFromIcon", code.Contains("Components.SpreadFromIcon(module, 23u"));
    // voidzone from a lingering hazard object
    t.True("lingering object -> Voidzone", code.Contains("Components.Voidzone(module,") && code.Contains("OID.GasCloud"));
    // marching location casts flagged as an exaflare (still drawn as SimpleAOEs, annotated for upgrade)
    t.True("marching location casts -> exaflare annotation", code.Contains("exaflare?") && code.Contains("(uint)AID.CeruleumVent"));
    // player-targeted rectangle -> line stack
    t.True("player-targeted rect -> LineStack", code.Contains("Components.LineStack(module, (uint)AID.WingBlade"));
    // party piled on the marked player -> stack (not spread)
    t.True("party clustered on target -> StackWithCastTargets", code.Contains("Components.StackWithCastTargets(module, (uint)AID.BallLightning"));
    // self-cast with the party facing away -> gaze
    t.True("players facing away -> Gaze", code.Contains("Components.Gaze(module, (uint)AID.Petrifaction)"));
    // party shoved radially outward -> knockback
    t.True("radial shove -> SimpleKnockbacks", code.Contains("Components.SimpleKnockbacks(module, (uint)AID.Shockwave"));
    // same-origin rapid ground casts -> concentric bullseye annotation
    t.True("same-origin bullseye -> concentric annotation", code.Contains("concentric?"));
    // other players' abilities are filtered out of the action list
    t.True("other players' casts are ignored", !code.Contains("88888"));
    // tether-preceded non-player cast -> a tether-driven AOE component
    t.True("tether-preceded cast -> TetherAOEs", code.Contains("Components.TetherAOEs(module, 55u, (uint)AID.ChainLightning"));
    // mid-fight environment object -> arena-change scaffold (commented, author fills the bounds)
    t.True("environment object -> ArenaChange scaffold", code.Contains("Components.ArenaChange") && code.Contains("arena may change"));
    // phases emitted as a real state machine with a transition condition
    t.True("state machine emits named phases", code.Contains("this.Phase(\"P1\")") && code.Contains("this.Phase(\"P2\")"));
    t.True("phase transition keys off the next boss becoming targetable", code.Contains(".TransitionOnTargetable((uint)OID.PrimePunutiy)"));
    t.True("has ModuleInfo with the CFC", code.Contains("[ModuleInfo(CFCID = 826u"));

    Console.WriteLine("\n--- fact sheet ---\n" + analysis.Render());
    Console.WriteLine("--- extraction report ---\n" + result.Report);

    // dump the generated module for the compile smoke-test (env-gated so normal runs don't write files)
    var dump = Environment.GetEnvironmentVariable("MINERVA_DUMP");
    if (!string.IsNullOrEmpty(dump))
        System.IO.File.WriteAllText(dump, code);
}

// ---------------------------------------------------------------------------
// 7. Auto-dodge: forbidden zones -> nearest safe spot
// ---------------------------------------------------------------------------
t.Section("Auto-dodge pathfinding");
{
    var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    var center = new WPos(100f, 100f);
    var hints = new AIHints { Center = center, Bounds = new ArenaBoundsSquare(20f) };

    // player standing in the open, no danger -> stay put
    hints.PlayerPosition = center;
    var stay = ArenaPathfinder.Solve(hints, now);
    t.True("no danger -> no need to move", !stay.NeedToMove);

    // two waves two seconds apart that together cover the whole floor inside the horizon (Alexander's Divine
    // Arrow lines, 2026-09-06): dodge the first wave now rather than freeze on "no safe spot"
    var waves = new AIHints { Center = center, Bounds = new ArenaBoundsSquare(20f), PlayerPosition = center };
    waves.AddForbiddenZone(new AOEShapeCircle(30f), center - new WDir(15f, 0f), default, now.AddSeconds(2));
    waves.AddForbiddenZone(new AOEShapeCircle(30f), center + new WDir(15f, 0f), default, now.AddSeconds(4));
    var staged = ArenaPathfinder.Solve(waves, now, horizonSeconds: 5f);
    t.True("two waves covering everything: still moves", staged.NeedToMove && staged.Found);
    t.True("two waves covering everything: clears the first wave", staged.Found && (staged.Target - (center - new WDir(15f, 0f))).Length() > 30f);

    // Standing in a zone that is not imminent yet: step off it now, while the step is short. Pallmagia,
    // 2026-09-06 -- eight seconds of standing still, then a 15-yalm run with 0.7s to spare.
    {
        var here = new WPos(100f, 100f);
        var doomed = new AIHints { Center = here, Bounds = new ArenaBoundsSquare(20f), PlayerPosition = here };
        // a big zone: getting clear is a long walk, so it starts now rather than at the last second
        doomed.AddForbiddenZone(new AOEShapeCircle(16f), here, default, now.AddSeconds(9d));
        var drift = ArenaPathfinder.Solve(doomed, now, horizonSeconds: 5f, safetyMargin: 1f);
        t.True("a long escape from ground that fires in nine seconds starts now", drift.NeedToMove && drift.Found);
        t.True("and goes just clear of it", (drift.Target - here).Length() is > 16f and < 30f);

        // a small one: stepping out at the last moment is fine, and the horizon is trusted to do it
        var small = new AIHints { Center = here, Bounds = new ArenaBoundsSquare(20f), PlayerPosition = here };
        small.AddForbiddenZone(new AOEShapeCircle(6f), here, default, now.AddSeconds(9d));
        t.True("a short escape waits for the horizon", !ArenaPathfinder.Solve(small, now, horizonSeconds: 5f, safetyMargin: 1f).NeedToMove);

        // scenery does not count: a permanent voidzone must not have the character drifting for ever
        var scenery = new AIHints { Center = here, Bounds = new ArenaBoundsSquare(20f), PlayerPosition = here };
        scenery.AddForbiddenZone(new AOEShapeCircle(6f), here, default, DateTime.MaxValue);
        t.True("ground that fires in an hour is not worth moving for", !ArenaPathfinder.Solve(scenery, now, horizonSeconds: 5f, safetyMargin: 1f).NeedToMove);
    }

    // Uptime never walks through a telegraph to get back to the boss. Reported 2026-09-06: "after the
    // knock back i walked through the aoe to get back to the boss".
    {
        var boss = new WPos(100f, 100f);
        var knocked = new WPos(100f, 124f);            // 24y out, well beyond melee range
        var back = new AIHints { Center = boss, Bounds = new ArenaBoundsSquare(30f), PlayerPosition = knocked };
        var target = new Actor(0x20, 32, 0, "boss", 0, ActorType.Enemy, new Vector4(boss.X, 0f, boss.Z, 0f));
        var melee = UptimeGoal.For(target, Role.Melee);

        // A backline job standing on top of the boss used to satisfy uptime as well as standing at range did, so
        // nothing walked it back out once a dodge, a knockback or another plugin had put it there -- and under the
        // boss every centred AOE nudges it again, which is a caster casting nothing (user, 2026-09-19: "PCT is
        // standing under the mob", "once at 0 micro adjustments cause no dps").
        {
            var hitbox = target.HitboxRadius;
            var caster = UptimeGoal.For(target, Role.Ranged);
            t.True($"a caster's band has a floor ({caster.MinRange:0.0}y) and a ceiling ({caster.Range:0.0}y)",
                caster.MinRange > hitbox && caster.Range > caster.MinRange + 5f);
            t.Near("the floor sits the band's minimum off the hitbox", caster.MinRange - hitbox, RangeBand.Ranged.Min);
            t.Eq("melee has no floor", UptimeGoal.For(target, Role.Melee).MinRange, 0f);
            t.Eq("nor does a backline band whose minimum is set to zero",
                UptimeGoal.For(target, Role.Ranged, band: new RangeBand(0f, 12f, 15f)).MinRange, 0f);
            t.True("standing on the boss is out of position for a caster", caster.ExcessRange(boss) > 0f);
            t.True("and in position for melee", melee.ExcessRange(boss) == 0f);

            SafeSpot Walk(WPos from, UptimeGoal g)
            {
                var h = new AIHints { Center = boss, Bounds = new ArenaBoundsSquare(30f), PlayerPosition = from };
                return ArenaPathfinder.Solve(h, now, goal: g, moveSpeed: ArenaPathfinder.DefaultMoveSpeed);
            }

            var under = Walk(boss + new WDir(0.5f, 0f), caster);
            var outTo = (under.Target - boss).Length();
            t.True($"a caster under the boss walks back out (to {outTo:0.0}y, floor {caster.MinRange:0.0})",
                under.NeedToMove && under.Found && outTo >= caster.MinRange);
            t.True($"and aims for its preferred ring, not the floor, so the boss's next step does not start it again ({outTo:0.0} vs ring {caster.AimLow:0.0}-{caster.AimHigh:0.0})",
                outTo >= caster.AimLow && outTo <= caster.AimHigh);
            t.True("a caster already at range stays", !Walk(boss + new WDir(0f, 11f), caster).NeedToMove);
            t.True("a melee on the boss stays", !Walk(boss + new WDir(0.5f, 0f), melee).NeedToMove);
        }

        // nothing in the way: walk back
        // Which enemy to be on, in trash. Veyn's BossMod counts anything within three yalms as equally close and breaks
    // the tie on "is this what you are already fighting", because otherwise the pick flips between two mobs standing
    // together, sometimes every frame. BossmodReborn is stickier still: it keeps its current target while that target
    // is still worth hitting.
    {
        static Actor Mob(ulong id, float x, float z, bool combat = true)
            => new(id, 0x100u, (int)id, "mob", 0u, ActorType.Enemy, new Vector4(x, 0f, z, 0f), 1f) { InCombat = combat };
        var me = new WPos(0f, 0f);
        var near = Mob(1, 2f, 0f);
        var alsoNear = Mob(2, 0f, 3.4f);
        var far = Mob(3, 20f, 0f);

        var pack = new AIHints();
        pack.SeedPotentialTargets([near, alsoNear, far]);
        t.Eq("every mob in combat is a potential target", pack.PotentialTargets.Count, 3);
        var idle = new AIHints();
        idle.SeedPotentialTargets([Mob(4, 1f, 1f, combat: false)]);
        t.Eq("a mob out of combat is not one to pull", idle.PotentialTargets[0].Priority, AIHints.Enemy.PriorityUndesirable);

        // The Decaying Gourmand, 2026-10-11: the Voracious Maw that holds whoever was eaten is a part of the boss, not
        // an enemy of its own kind, and it has to die first.
        static Actor Part(ulong id, bool targetable = true)
            => new(id, 0xA81u, (int)id, "maw", 0u, ActorType.Part, new Vector4(0f, 0f, 2f, 0f), 2.85f) { InCombat = true, IsTargetable = targetable };
        var eaten = new AIHints();
        eaten.SeedPotentialTargets([near, Part(20)]);
        t.Eq("a boss's part is a potential target too", eaten.PotentialTargets.Count, 2);
        eaten.SetPriority(eaten.PotentialTargets[1].Actor, 2);
        t.True("and the one a module can put first", eaten.BestPrioritisedTarget(me, near.InstanceID, 0ul) is { InstanceID: 20ul });
        var notYet = new AIHints();
        notYet.SeedPotentialTargets([Part(21, targetable: false)]);
        t.Eq("but not while it cannot be targeted", notYet.PotentialTargets.Count, 0);

        // nothing raised above the default: the caller keeps its own boss
        t.True("no priorities means no answer", pack.BestPrioritisedTarget(me, 0ul, 0ul) == null);

        foreach (var e in pack.PotentialTargets)
            e.Priority = 1;
        t.Eq("with no target of your own, the nearest wins", pack.BestPrioritisedTarget(me, 0ul, 0ul)!.InstanceID, near.InstanceID);
        t.Eq("the one you are already fighting wins a tie inside three yalms", pack.BestPrioritisedTarget(me, alsoNear.InstanceID, 0ul)!.InstanceID, alsoNear.InstanceID);
        t.Eq("and the previous choice wins it next", pack.BestPrioritisedTarget(me, 0ul, alsoNear.InstanceID)!.InstanceID, alsoNear.InstanceID);
        t.Eq("but a mob far away does not win it, whatever you have targeted", pack.BestPrioritisedTarget(me, far.InstanceID, far.InstanceID)!.InstanceID, near.InstanceID);

        // the clamp is what stops the flapping: a step that changes which mob is nearest must not change the answer
        var stepped = new WPos(0f, 2.9f);
        t.Eq("a step that swaps which is nearest does not swap the target", pack.BestPrioritisedTarget(stepped, 0ul, near.InstanceID)!.InstanceID, near.InstanceID);

        // and in trash nothing raises anything, so "who is already fighting us" is the question that has an answer
        var trash = new AIHints();
        trash.SeedPotentialTargets([near, alsoNear, far, Mob(9, 1f, 1f, combat: false)]);
        t.True("no priorities still means no prioritised target", trash.BestPrioritisedTarget(me, 0ul, 0ul) == null);
        t.Eq("but the nearest mob already in the fight is one to walk to", trash.BestEngagedTarget(me, 0ul, 0ul)!.InstanceID, near.InstanceID);
        t.Eq("keeping the one you are on", trash.BestEngagedTarget(me, alsoNear.InstanceID, 0ul)!.InstanceID, alsoNear.InstanceID);
        var passiveOnly = new AIHints();
        passiveOnly.SeedPotentialTargets([Mob(10, 2f, 2f, combat: false)]);
        t.True("a mob minding its own business is never walked to", passiveOnly.BestEngagedTarget(me, 0ul, 0ul) == null);

        // Out in the open, in combat is not in combat with us. Rosa, Occult Crescent, 2026-10-19: with no module loaded
        // she ran from one stranger's mob to the next. Trash asks whose the mob's target is.
        const ulong usId = 0x1001ul, strangerId = 0x2002ul;
        var onStranger = Mob(11, 2f, 0f);
        onStranger.TargetID = strangerId;
        var onUs = Mob(12, 12f, 0f);
        onUs.TargetID = usId;
        var field = new AIHints();
        field.SeedPotentialTargets([onStranger, onUs], id => id == usId);
        t.Eq("a mob fighting a stranger is passive", field.PotentialTargets[0].Priority, AIHints.Enemy.PriorityUndesirable);
        t.Eq("so the walk goes to the one fighting us, though it is further", field.BestEngagedTarget(me, 0ul, 0ul)!.InstanceID, onUs.InstanceID);
        var strangersOnly = new AIHints();
        strangersOnly.SeedPotentialTargets([onStranger], id => id == usId);
        t.True("and with only strangers' fights about, nothing is walked to", strangersOnly.BestEngagedTarget(me, 0ul, 0ul) == null);
        var inModule = new AIHints();
        inModule.SeedPotentialTargets([onStranger]);
        t.Eq("a module fight keeps plain in-combat: a public boss is often on a stranger", inModule.PotentialTargets[0].Priority, 0);
    }

    // Invincibility read off the statuses, for the fights whose module never flagged the phase. The walk back to
    // uptime is what this protects: without it a character is marched to a boss that cannot be damaged while the
    // rotation is busy on the add that can.
    {
        static Actor Mob(ulong id, bool targetable = true)
            => new(id, 0x100u, (int)id, "mob", 0u, ActorType.Enemy, new Vector4(2f, 0f, 0f, 0f), 1f) { InCombat = true, IsTargetable = targetable };
        var soon = DateTime.UtcNow.AddSeconds(10d);

        foreach (var sid in new uint[] { 325u, 775u, 671u, 4410u, 4875u })
        {
            var warded = Mob(1);
            warded.Statuses[0] = new ActorStatus(sid, 0, soon, 2ul);
            var marked = new AIHints();
            marked.SeedPotentialTargets([warded]);
            marked.MarkInvincibleByStatus();
            t.Eq($"status {sid} means there is no uptime to walk to", marked.PotentialTargets[0].Priority, AIHints.Enemy.PriorityInvincible);
        }

        // Shinryu Paradox: the body goes untargetable when the Hollow King spawns but stays in the world for
        // another fifty-three seconds, and as the primary actor it kept winning the walk back to uptime. The seeding
        // never admits an untargetable actor, which is why the uptime walk has to ask Forbidden() about targetability
        // itself rather than find the actor flagged in this list.
        var gone = Mob(2, targetable: false);
        var left = new AIHints();
        left.SeedPotentialTargets([gone]);
        t.Eq("an untargetable actor never becomes a potential target", left.PotentialTargets.Count, 0);

        // one that was seeded and then went untargetable before the marking is still caught
        var fading = Mob(7);
        var mid = new AIHints();
        mid.SeedPotentialTargets([fading]);
        fading.IsTargetable = false;
        mid.MarkInvincibleByStatus();
        t.Eq("one that stops being targetable after seeding is marked invincible", mid.PotentialTargets[0].Priority, AIHints.Enemy.PriorityInvincible);

        // the exclusions are deliberate and worth pinning, because both look like invincibility from a distance
        var cutscene = Mob(3);
        cutscene.Statuses[0] = new ActorStatus(1570u, 0, soon, 2ul);   // the player-side cutscene invulnerability
        var ward = Mob(4);
        ward.Statuses[0] = new ActorStatus(1125u, 0, soon, 2ul);       // a directional ward: not total
        var fine = new AIHints();
        fine.SeedPotentialTargets([cutscene, ward]);
        fine.MarkInvincibleByStatus();
        t.True("the cutscene invulnerability and a directional ward are left alone",
            fine.PotentialTargets[0].Priority > AIHints.Enemy.PriorityInvincible && fine.PotentialTargets[1].Priority > AIHints.Enemy.PriorityInvincible);

        // forbidden is the stronger statement of the two: a module that banned a target outright keeps that ban
        var banned = Mob(5);
        banned.Statuses[0] = new ActorStatus(325u, 0, soon, 2ul);
        var strict = new AIHints();
        strict.SeedPotentialTargets([banned]);
        strict.PotentialTargets[0].Priority = AIHints.Enemy.PriorityForbidden;
        strict.MarkInvincibleByStatus();
        t.Eq("a forbidden target is not softened to merely invincible", strict.PotentialTargets[0].Priority, AIHints.Enemy.PriorityForbidden);

        // and the ordinary case: nothing to say about a mob you can hit
        var plain = Mob(6);
        var normal = new AIHints();
        normal.SeedPotentialTargets([plain]);
        var before = normal.PotentialTargets[0].Priority;
        normal.MarkInvincibleByStatus();
        t.Eq("a mob with nothing on it keeps the priority it had", normal.PotentialTargets[0].Priority, before);
    }

    // What the walk back to uptime aims at. The rule that matters most is the new one: when the rotation retargets
    // onto an add, the add is where uptime is, not the boss the module is keyed on. Everything around it is the
    // order the rest of the chain falls through in, and which targets it refuses.
    {
        static Actor Foe(ulong id, float x = 0f, float z = 10f, float radius = 1f, bool targetable = true)
            => new(id, 0x200u, (int)id, "foe", 0u, ActorType.Enemy, new Vector4(x, 0f, z, 0f), radius) { InCombat = true, IsTargetable = targetable };
        var soon = DateTime.UtcNow.AddSeconds(10d);
        var nobody = (Func<Actor?>)(() => null);
        var everywhere = (Func<Actor, bool>)(_ => true);

        Actor? Pick(AIHints h, Actor? own, Actor? primary, bool follow = true, Func<Actor?>? prioritised = null,
                    Func<Actor, bool>? reachable = null, Func<Actor?>? engaged = null, bool hasModule = true)
            => UptimeTargeting.Choose(h, own, primary, hasModule, follow, prioritised ?? nobody, reachable ?? everywhere, engaged ?? nobody);

        var keyed = Foe(1);
        var add = Foe(2, x: 15f);
        var fight = new AIHints();
        fight.SeedPotentialTargets([keyed, add]);

        t.Eq("an ordinary fight with nothing targeted keys on the boss", Pick(fight, null, keyed)!.InstanceID, keyed.InstanceID);
        t.Eq("the rotation's target is where uptime is, ahead of the boss", Pick(fight, add, keyed)!.InstanceID, add.InstanceID);
        t.Eq("unless the setting is off, when the boss keeps it", Pick(fight, add, keyed, follow: false)!.InstanceID, keyed.InstanceID);

        var forcedFight = new AIHints { ForcedTarget = keyed };
        forcedFight.SeedPotentialTargets([keyed, add]);
        t.Eq("a target the module forces beats your own", Pick(forcedFight, add, keyed)!.InstanceID, keyed.InstanceID);
        t.Eq("the module's priority beats your own", Pick(fight, add, keyed, prioritised: () => keyed)!.InstanceID, keyed.InstanceID);

        // refusals: each falls through to the boss rather than walking somewhere pointless
        var warded = Foe(3, x: 15f);
        warded.Statuses[0] = new ActorStatus(325u, 0, soon, 1ul);
        var wardFight = new AIHints();
        wardFight.SeedPotentialTargets([keyed, warded]);
        wardFight.MarkInvincibleByStatus();
        t.Eq("an invincible target of your own is not followed", Pick(wardFight, warded, keyed)!.InstanceID, keyed.InstanceID);
        t.Eq("nor is one on another floor", Pick(fight, add, keyed, reachable: _ => false)!.InstanceID, keyed.InstanceID);
        var friend = new Actor(4, 0x300u, 4, "friend", 0u, ActorType.Enemy, new Vector4(5f, 0f, 5f, 0f), 1f, ally: true);
        t.Eq("nor an ally", Pick(fight, friend, keyed)!.InstanceID, keyed.InstanceID);
        var corpse = Foe(5, x: 15f);
        corpse.IsDead = true;
        t.Eq("nor a corpse", Pick(fight, corpse, keyed)!.InstanceID, keyed.InstanceID);

        // Shinryu Paradox: the body is untargetable but still the primary actor; the Hollow King is what you are on
        var body = Foe(6, radius: 22f, targetable: false);
        var king = Foe(7, x: 12f);
        var paradox = new AIHints();
        paradox.SeedPotentialTargets([body, king]);
        t.Eq("an untargetable boss loses to the one you are fighting", Pick(paradox, king, body)!.InstanceID, king.InstanceID);
        t.Eq("even with the setting off, because the boss is forbidden", Pick(paradox, king, body, follow: false)!.InstanceID, king.InstanceID);
        t.True("and with nothing targeted there is nothing to walk to", Pick(paradox, null, body) == null);

        // the last line takes your target without asking whether it is forbidden: an invincible boss you are still
        // targeting is walked to, as it was before the own-target rule existed
        var walled = Foe(8);
        walled.Statuses[0] = new ActorStatus(325u, 0, soon, 1ul);
        var wallFight = new AIHints();
        wallFight.SeedPotentialTargets([walled]);
        wallFight.MarkInvincibleByStatus();
        t.Eq("an invincible boss you still have targeted is still the target", Pick(wallFight, walled, walled)!.InstanceID, walled.InstanceID);

        // trash: no module, nothing targeted, so whatever is already fighting us
        var brawler = Foe(9, x: 3f);
        t.Eq("in trash with nothing targeted, the mob already fighting you", Pick(fight, null, null, engaged: () => brawler, hasModule: false)!.InstanceID, brawler.InstanceID);
        t.True("but a boss fight never falls back to it", Pick(fight, null, null, engaged: () => brawler) == null);

        // the two remembered picks must only be asked when it is their turn: each one records what it chose so that
        // a tie next frame stays put, and asking out of turn would overwrite that memory with a pick that lost
        var askedPriority = false;
        Pick(forcedFight, add, keyed, prioritised: () => { askedPriority = true; return null; });
        t.True("the priority pick is not consulted when a target is forced", !askedPriority);
        var askedEngaged = false;
        Pick(fight, add, keyed, engaged: () => { askedEngaged = true; return null; }, hasModule: false);
        t.True("the engaged pick is not consulted when you have a target", !askedEngaged);
    }

    // The floor test walks to the edge of the hitbox, not the centre: a boss as big as Shinryu hangs its centre over
    // the void while its edge is well inside the arena, and testing the centre would call it unreachable.
    {
        var huge = new Actor(1, 0x400u, 1, "huge", 0u, ActorType.Enemy, new Vector4(0f, 0f, 30f, 0f), 22f);
        var hitboxEdge = UptimeTargeting.HitboxEdge(new WPos(0f, 0f), huge);
        t.True("a player thirty yalms from an R22 boss tests the ground eight yalms out, not thirty",
            hitboxEdge is { } e && e.AlmostEqual(new WPos(0f, 8f), 0.01f));
        t.True("a player already at the edge has nothing to test", UptimeTargeting.HitboxEdge(new WPos(0f, 7.5f), huge) == null);
        t.True("nor does a player inside the hitbox", UptimeTargeting.HitboxEdge(new WPos(0f, 20f), huge) == null);
    }

    t.True("uptime walks back when the way is clear",
            ArenaPathfinder.Solve(back, now, goal: melee).NeedToMove);

        // a wall of fire across the middle, firing before the character could be through it
        var blocked = new AIHints { Center = boss, Bounds = new ArenaBoundsSquare(30f), PlayerPosition = knocked };
        blocked.AddForbiddenZone(new AOEShapeRect(40f, 4f), new WPos(80f, 112f), 90f.Degrees(), now.AddSeconds(1.5d));
        var held = ArenaPathfinder.Solve(blocked, now, goal: melee);
        t.True("and stands still rather than crossing one that is about to fire", !held.NeedToMove);

        // Ground already live never clears, so where the module asks (AIHints.WalkBackAroundLiveGround) it is walked
        // round, not waited out. Loosefrox, 2026-11-07 (replayed): the line back to the boss crossed a quicksand pit, and
        // the character stood 22s behind it.
        AIHints Pit(bool around)
        {
            var h = new AIHints { Center = boss, Bounds = new ArenaBoundsSquare(30f), PlayerPosition = knocked, WalkBackAroundLiveGround = around };
            h.AddForbiddenZone(new SDCircle(new WPos(100f, 112f), 4f));
            return h;
        }
        var pit = Pit(true);
        var round = ArenaPathfinder.Solve(pit, now, goal: melee, moveSpeed: ArenaPathfinder.DefaultMoveSpeed);
        t.True($"and a live pit across the way is walked round where the module asks ({round.Steer.X:0.0},{round.Steer.Z:0.0})",
            round.NeedToMove && round.Route is { Count: > 1 } && ArenaPathfinder.RouteIsClear(pit, knocked, round.Route, now, 0f, ArenaPathfinder.DefaultMoveSpeed));
        t.True("and stood behind where it does not, as before",
            !ArenaPathfinder.Solve(Pit(false), now, goal: melee, moveSpeed: ArenaPathfinder.DefaultMoveSpeed).NeedToMove);
    }

    // The way out of an AOE must not be blocked by that same AOE. Elm Gigas, 2026-09-06: the commitment
    // asked whether the walk was still clear, the samples nearest the character were inside the circle it
    // was escaping, the answer came back no, and the destination was re-picked every frame for the whole
    // dodge -- 116 target jumps over eight yalms, 75 of them straight back again.
    {
        var middle = new WPos(100f, 100f);
        var speed = ArenaPathfinder.DefaultMoveSpeed;

        var escaping = new AIHints { Center = middle, Bounds = new ArenaBoundsSquare(30f), PlayerPosition = middle };
        escaping.AddForbiddenZone(new AOEShapeCircle(10f), middle, default, now.AddSeconds(0.5d));
        t.True("walking out of a circle that is about to fire is a clear walk",
            escaping.WalkIsClear(middle, middle + new WDir(14f, 0f), now, 1f, speed));

        // the guard the escape clause must not remove: a different zone across the path still blocks it
        var ambush = new AIHints { Center = middle, Bounds = new ArenaBoundsSquare(30f), PlayerPosition = middle };
        ambush.AddForbiddenZone(new AOEShapeCircle(10f), middle, default, now.AddSeconds(0.5d));
        ambush.AddForbiddenZone(new AOEShapeCircle(3f), middle + new WDir(12f, 0f), default, now.AddSeconds(0.5d));
        t.True("a second zone across the escape route still blocks it",
            !ambush.WalkIsClear(middle, middle + new WDir(14f, 0f), now, 1f, speed));

        // and the same zone further along, which the walk never leaves, is still an objection when it is
        // reached only after it fires
        var reaching = new AIHints { Center = middle, Bounds = new ArenaBoundsSquare(30f), PlayerPosition = middle };
        reaching.AddForbiddenZone(new AOEShapeCircle(4f), middle + new WDir(20f, 0f), default, now.AddSeconds(0.5d));
        t.True("ground that fires before the walk reaches it is not clear",
            !reaching.WalkIsClear(middle, middle + new WDir(22f, 0f), now, 1f, speed));
    }

    // Two waves inside the horizon: the near one is about to land and the far one is four seconds out.
    // Answer the near one from somewhere reachable rather than the pair from somewhere that is not.
    // Dark Artistry, 2026-09-06: Long-dead Explorers in waves three seconds apart, the second wave armed
    // 0.6s before the first landed, and the dodge switched to a cell sixteen yalms away and died walking.
    {
        var origin = new WPos(0f, 0f);
        var standing = new WPos(7f, 0f);      // inside the near circle, two yalms from its edge
        var staggered = new AIHints { Center = origin, Bounds = new ArenaBoundsSquare(30f), PlayerPosition = standing };
        staggered.AddForbiddenZone(new AOEShapeCircle(8f), origin, default, now.AddSeconds(1.2d));
        staggered.AddForbiddenZone(new AOEShapeCircle(20f), origin, default, now.AddSeconds(4d));

        var answer = ArenaPathfinder.Solve(staggered, now, horizonSeconds: 5f, safetyMargin: 1f,
            moveSpeed: ArenaPathfinder.DefaultMoveSpeed);
        t.True("a spot is chosen", answer.NeedToMove && answer.Found);

        var walk = (answer.Target - standing).Length();
        var reach = 1.2f * ArenaPathfinder.DefaultMoveSpeed;
        t.True($"and it is one the character can reach before the near wave lands (walk {walk:0.0}y in {reach:0.0}y)", walk <= reach);
        t.True($"and it is clear of the near wave ({(answer.Target - origin).Length():0.0}y from its centre, radius 8)",
            (answer.Target - origin).Length() >= 9f);
        // the far wave is not answered here, and should not be: the next solve has three seconds for it
        t.True("the twenty-yalm wave is not what this solve walked to", (answer.Target - origin).Length() < 21f);
    }

    // With no module the arena is a guess, and a rectangle fitted round a real arena includes ground that
    // is not there. Occult Crescent, 2026-09-07: a toon was steered out of a critical engagement and into
    // its death barrier. Ground nobody has stood on is not offered.
    {
        var middleOfFloor = new WPos(0f, 0f);
        var walked = new KnownGround();
        for (var x = -6f; x <= 6f; x += 1f)
            for (var z = -6f; z <= 6f; z += 1f)
                walked.Observe(new WPos(x, z));

        var guess = new AIHints { Center = middleOfFloor, Bounds = new ArenaBoundsSquare(30f), PlayerPosition = middleOfFloor };
        t.True("with no guard a guessed arena offers ground nobody has seen", !guess.InObstacle(new WPos(25f, 25f)));

        guess.WalkableGround = walked;
        t.True("ground the party has stood on stays available", !guess.InObstacle(middleOfFloor));
        t.True("and so does the cell just past its edge", !guess.InObstacle(new WPos(7.5f, 0f)));
        t.True("ground nobody has walked is an obstacle", guess.InObstacle(new WPos(25f, 25f)));

        // and the solver honours it: an AOE on the party pushes to the edge of walked ground, not past it
        guess.AddForbiddenZone(new AOEShapeCircle(4f), middleOfFloor, default, now.AddSeconds(1d));
        var spot = ArenaPathfinder.Solve(guess, now, horizonSeconds: 5f, safetyMargin: 1f,
            moveSpeed: ArenaPathfinder.DefaultMoveSpeed);
        t.True("a dodge is still found on walked ground", spot.NeedToMove && spot.Found);
        t.True($"and it stays on it ({spot.Target.X:0.0},{spot.Target.Z:0.0})", walked.Near(spot.Target));
    }

    // Footprints alone bent every walk in an open zone. Eureka Hydatos, 2026-12-12: Korha walked an L to an Unfound Ogre
    // across open grass, because the straight line crossed ground nobody had stood on. Where the navmesh's reachable
    // ground counts too, the walk is straight; and with an AOE in the way it keeps only the corners that go round it.
    {
        static (float Walked, int Corners, bool Collinear) Measure(WPos from, List<WPos> path)
        {
            var walked = 0f;
            var prev = from;
            foreach (var q in path)
            {
                walked += (q - prev).Length();
                prev = q;
            }
            var pts = new List<WPos> { from };
            pts.AddRange(path);
            var collinear = false;
            for (var i = 1; i + 1 < pts.Count; ++i)
            {
                var a = pts[i] - pts[i - 1];
                var b = pts[i + 1] - pts[i];
                if (a.Length() > 0f && b.Length() > 0f && MathF.Abs((a.X * b.Z) - (a.Z * b.X)) / (a.Length() * b.Length()) < 0.05f)
                    collinear = true;
            }
            return (walked, path.Count - 1, collinear);
        }

        var start = new WPos(0f, 0f);
        var ogre = new WPos(16f, 16f);
        var footprints = new KnownGround();
        for (var x = 0f; x <= 16f; x += 1f)
            footprints.Observe(new WPos(x, 0f));      // along the road east ...
        for (var z = 0f; z <= 16f; z += 1f)
            footprints.Observe(new WPos(16f, z));     // ... then north to the ogre

        // the mesh: every cell from -30 to 30 reachable, as one ReachableCells answer at the footprints' cell size
        const int width = 30;
        var columns = Enumerable.Range(0, width * width).ToArray();
        var states = Enumerable.Repeat((byte)1, columns.Length).ToArray();
        var mesh = MeshGround.FromGrid(827, now, new System.Numerics.Vector2(-30f, -30f), KnownGround.Cell, width, width, columns, states)!;

        AIHints Field(bool withMesh) => new()
        {
            Center = start,
            Bounds = new ArenaBoundsCircle(30f),
            PlayerPosition = start,
            WalkableGround = footprints,
            WalkableMesh = withMesh ? mesh : null,
        };

        var bent = new RouteGrid(Field(false), now.AddSeconds(5d), start, 1f, 1f, now, ArenaPathfinder.DefaultMoveSpeed).Route(start, ogre);
        var (bentWalked, _, _) = Measure(start, bent);
        t.True($"footprints alone walk the L to the ogre ({bentWalked:0.0}y for {(ogre - start).Length():0.0})", bentWalked > (ogre - start).Length() * 1.1f);

        var straight = new RouteGrid(Field(true), now.AddSeconds(5d), start, 1f, 1f, now, ArenaPathfinder.DefaultMoveSpeed).Route(start, ogre);
        var (straightWalked, straightCorners, _) = Measure(start, straight);
        t.True($"with the mesh's ground the walk is straight ({straight.Count} point(s), {straightWalked:0.0}y)", straightCorners == 0 && straightWalked <= (ogre - start).Length() + 0.5f);

        var puddle = Field(true);
        puddle.AddForbiddenZone(new AOEShapeCircle(4f), new WPos(8f, 8f));
        var round = new RouteGrid(puddle, now.AddSeconds(5d), start, 1f, 1f, now, ArenaPathfinder.DefaultMoveSpeed).Route(start, ogre);
        var (roundWalked, roundCorners, roundCollinear) = Measure(start, round);
        t.True($"an AOE in the way takes few corners round it ({roundCorners} corner(s), {roundWalked:0.0}y)", roundCorners is >= 1 and <= 3 && roundWalked < 30f);
        t.True("and none of them on a straight line", !roundCollinear);

        // and outside Eureka the mesh is not used
        t.True("the mesh stands in for footprints in Eureka only", MeshGround.UsedIn(827) && !MeshGround.UsedIn(1252));
        t.True("an answer whose arrays disagree is no answer", MeshGround.FromGrid(827, now, default, 2f, 2, 2, [0, 1], [1]) == null
            && MeshGround.FromGrid(827, now, default, 2f, 2, 2, [4], [1]) == null);
    }

    // Room is scored, not merely tested. Accept No Imitators, 2026-09-07: three 90-degree cones from the
    // arena centre leave three 30-degree wedges, and a wedge is only as wide as its radius allows. Every
    // cell in one passed the safety margin, so the dodge took the nearest, which was the narrowest, and the
    // tank was clipped three times threading a gap barely wider than itself.
    {
        var origin = new WPos(0f, 0f);
        var wedge = new AIHints { Center = origin, Bounds = new ArenaBoundsCircle(25f), PlayerPosition = new WPos(0f, 4f) };
        // two 90-degree cones centred at +/-60 degrees, leaving a 30-degree gap along +Z
        wedge.AddForbiddenZone(new AOEShapeCone(60f, 45f.Degrees()), origin, 60f.Degrees(), now.AddSeconds(2d));
        wedge.AddForbiddenZone(new AOEShapeCone(60f, 45f.Degrees()), origin, (-60f).Degrees(), now.AddSeconds(2d));

        t.True("clearance grows with distance along the wedge",
            wedge.ClearanceAt(new WPos(0f, 12f), now.AddSeconds(5d), 8f) > wedge.ClearanceAt(new WPos(0f, 4f), now.AddSeconds(5d), 8f));
        t.Near("and it is zero inside a cone", wedge.ClearanceAt(new WPos(5.2f, 3f), now.AddSeconds(5d), 8f), 0f, 0.01f);

        // What clearance scoring does NOT do, recorded so nobody re-derives it. Making the dodge prefer
        // the roomier side needs a weight around 2.9 in Accept No Imitators geometry, and Pallmagia starts
        // losing melee range at 3.0 (the assertion further down). There is no global weight that does both,
        // so this is a tie-break between comparable cells and never buys room with range. The rotating
        // wedge wants the character to orbit with the gap, which is a per-mechanic behaviour.
        var pinch = new AIHints { Center = origin, Bounds = new ArenaBoundsSquare(25f), PlayerPosition = origin };
        pinch.AddForbiddenZone(new AOEShapeRect(40f, 1f), new WPos(0f, -20f), default, now.AddSeconds(1.5d));
        pinch.AddForbiddenZone(new AOEShapeRect(40f, 1f), new WPos(5f, -20f), default, now.AddSeconds(1.5d));
        t.True("a corridor between two walls measures tighter than open floor",
            pinch.ClearanceAt(new WPos(3f, 0f), now.AddSeconds(6d), 8f) < pinch.ClearanceAt(new WPos(-3f, 0f), now.AddSeconds(6d), 8f));
        t.True("and a dodge off the wall underfoot is still found",
            ArenaPathfinder.Solve(pinch, now, horizonSeconds: 5f, safetyMargin: 1f, moveSpeed: ArenaPathfinder.DefaultMoveSpeed) is { NeedToMove: true, Found: true });

        // but room is a tie-break, not a reason to abandon range: with a goal at the origin the walk stops
        // at the band rather than running to the widest ground available
        var roomVsRange = new AIHints { Center = origin, Bounds = new ArenaBoundsCircle(25f), PlayerPosition = new WPos(0f, 4f) };
        roomVsRange.AddForbiddenZone(new AOEShapeCone(60f, 45f.Degrees()), origin, 60f.Degrees(), now.AddSeconds(2d));
        roomVsRange.AddForbiddenZone(new AOEShapeCone(60f, 45f.Degrees()), origin, (-60f).Degrees(), now.AddSeconds(2d));
        var tank = new UptimeGoal(origin, default, 5.6f);
        var held = ArenaPathfinder.Solve(roomVsRange, now, horizonSeconds: 5f, safetyMargin: 1f, goal: tank,
            moveSpeed: ArenaPathfinder.DefaultMoveSpeed);
        var at = held.NeedToMove ? held.Target : roomVsRange.PlayerPosition;
        t.True($"and stops at the edge of its band rather than chasing room ({(at - origin).Length():0.0}y)",
            (at - origin).Length() <= tank.Range + 1.5f);
    }

    // Soaking a moving orb means standing on its path, now. The Porta Decumana, 2026-09-12: phase two's
    // Aetheroplasm orbs were never soaked, because the soak was ported as a one-yalm box activating at
    // DateTime.MaxValue -- never imminent, and too small to stand in at a one-yalm margin.
    {
        var bossAt = new WPos(0f, 0f);
        var ultima = new Actor(900, 0x3900, 0, "The Ultima Weapon", 0, ActorType.Enemy, new Vector4(bossAt.X, 0f, bossAt.Z, 0f), 6f);
        var orb = new Actor(901, 0x3902, 0, "Aetheroplasm", 0, ActorType.Enemy, new Vector4(0f, 0f, -16f, 0f), 1f); // south, rolling +Z at the boss
        var standing = new WPos(7f, -8f);

        // the ported form, recorded so the reason is not rediscovered
        var box = new SDIntersection([new SDInvertedRect(orb.Position + (0.5f * orb.Rotation.ToDirection()), new WDir(0f, 1f), 0.5f, 0.5f, 0.5f)]);
        var never = new AIHints { Center = bossAt, Bounds = new ArenaBoundsCircle(19.5f), PlayerPosition = standing };
        never.AddForbiddenZone(box, DateTime.MaxValue);
        // (Since the positioning rule, a MaxValue "stand here" zone is honoured -- but this box's deepest point
        // is half a yalm from its edge, under the 0.71 the solver's grid is guaranteed to land inside.)
        t.Eq("the ported MaxValue box is recognised as a positioning instruction", never.PositioningZones.Count, 1);
        var tooSmall = new AIHints { Center = bossAt, Bounds = new ArenaBoundsCircle(19.5f), PlayerPosition = standing };
        tooSmall.AddForbiddenZone(box, now);
        t.True("and a one-yalm box has no cell clear of a one-yalm margin", !ArenaPathfinder.Solve(tooSmall, now, horizonSeconds: 5f, safetyMargin: 1f).Found);

        // the intercept path
        var soak = Minerva.Components.OrbIntercept.Zone([orb], ultima);
        t.True("an orb produces a soak zone", soak != null);
        var soakHints = new AIHints { Center = bossAt, Bounds = new ArenaBoundsCircle(19.5f), PlayerPosition = standing };
        soakHints.AddForbiddenZone(soak!, now);
        var go = ArenaPathfinder.Solve(soakHints, now, horizonSeconds: 5f, safetyMargin: 1f, moveSpeed: ArenaPathfinder.DefaultMoveSpeed);
        t.True("a character off the path is sent to it", go.NeedToMove && go.Found);
        t.True($"onto the line the orb rolls along, close enough to be run over (x {go.Target.X:0.0})", MathF.Abs(go.Target.X) <= 1.5f);
        t.True($"ahead of the orb, not behind it (z {go.Target.Z:0.0})", go.Target.Z > orb.Position.Z);
        t.True($"and short of the boss it is rolling into (z {go.Target.Z:0.0})", go.Target.Z < -ultima.HitboxRadius);

        var there = new AIHints { Center = bossAt, Bounds = new ArenaBoundsCircle(19.5f), PlayerPosition = new WPos(0f, -12f) };
        there.AddForbiddenZone(soak!, now);
        t.True("a character already on the path stays there", !ArenaPathfinder.Solve(there, now, horizonSeconds: 5f, safetyMargin: 1f).NeedToMove);
    }

    // "Stand here" instructions ported from BossmodReborn arrive as an inverted zone at DateTime.MaxValue,
    // which BossmodReborn reads as "always, but no hurry". 46 such calls across the modules (swept
    // 2026-09-12), every one invisible to this solver because MaxValue is past every deadline. The rule:
    // an unbounded zone at MaxValue is a positioning instruction. It steers the dodge and the walk back to
    // uptime, is measured without the safety margin, and is dropped before it can cost a real dodge. It is
    // not danger: it cancels no cast, overrides no hold, and moves no cast budget.
    {
        var arena = new WPos(0f, 0f);
        var spotAt = new WPos(10f, 0f);
        var rule = now.AddSeconds(6d);

        var spot = new AIHints { Center = arena, Bounds = new ArenaBoundsCircle(20f), PlayerPosition = arena };
        spot.AddForbiddenZone(new SDInvertedCircle(spotAt, 3f), DateTime.MaxValue);
        var toSpot = ArenaPathfinder.Solve(spot, now, horizonSeconds: 5f, safetyMargin: 1f, moveSpeed: ArenaPathfinder.DefaultMoveSpeed);
        t.True($"a stand-here zone at MaxValue sends the character to it ({toSpot.Target.X:0.0},{toSpot.Target.Z:0.0})",
            toSpot.NeedToMove && toSpot.Found && (toSpot.Target - spotAt).Length() < 3f);

        var tiny = new AIHints { Center = arena, Bounds = new ArenaBoundsCircle(20f), PlayerPosition = arena };
        tiny.AddForbiddenZone(new SDInvertedCircle(spotAt, 1f), DateTime.MaxValue);
        var toTiny = ArenaPathfinder.Solve(tiny, now, horizonSeconds: 5f, safetyMargin: 1f, moveSpeed: ArenaPathfinder.DefaultMoveSpeed);
        t.True($"a one-yalm spot is standable, because positioning is not measured with the damage margin ({toTiny.Target.X:0.0},{toTiny.Target.Z:0.0})",
            toTiny.NeedToMove && toTiny.Found && (toTiny.Target - spotAt).Length() < 1f);

        // detected by shape, not by class: the orb-soak idiom is an intersection of inverted rects
        var boxes = new AIHints { Center = arena, Bounds = new ArenaBoundsCircle(20f), PlayerPosition = arena };
        boxes.AddForbiddenZone(new SDIntersection([new SDInvertedRect(new WPos(8f, 0f), new WDir(0f, 1f), 2f, 2f, 2f)]), DateTime.MaxValue);
        var toBox = ArenaPathfinder.Solve(boxes, now, horizonSeconds: 5f, safetyMargin: 1f, moveSpeed: ArenaPathfinder.DefaultMoveSpeed);
        t.True($"an intersection of inverted boxes at MaxValue is a positioning instruction too ({toBox.Target.X:0.0},{toBox.Target.Z:0.0})",
            toBox.NeedToMove && toBox.Found && MathF.Abs(toBox.Target.X - 8f) < 2f && MathF.Abs(toBox.Target.Z) < 2f);

        // the walk back to uptime keeps to the assigned ground
        var held = new AIHints { Center = arena, Bounds = new ArenaBoundsCircle(20f), PlayerPosition = arena };
        held.AddForbiddenZone(new SDInvertedCircle(arena, 4f), DateTime.MaxValue);
        var farBoss = new UptimeGoal(new WPos(15f, 0f), default, 3f);
        var back = ArenaPathfinder.Solve(held, now, horizonSeconds: 5f, safetyMargin: 1f, goal: farBoss, moveSpeed: ArenaPathfinder.DefaultMoveSpeed);
        t.True($"uptime does not walk the character off its assigned ground ({back.Target.X:0.0},{back.Target.Z:0.0})",
            !back.NeedToMove || (back.Target - arena).Length() < 4f);

        // guards: none of this is danger
        t.True("being off the spot is not imminent danger, so no cast is cancelled and no hold overridden",
            !spot.InImminentDanger(arena, rule, 1f));
        t.True("and it does not shrink the cast budget", spot.MaxCastTime(now, 1f, ArenaPathfinder.DefaultMoveSpeed) > 60f);

        var farTier = new AIHints { Center = arena, Bounds = new ArenaBoundsCircle(20f), PlayerPosition = arena };
        farTier.AddForbiddenZone(new SDCapsule(new WPos(-2f, 0f), new WDir(1f, 0f), 6f, 2f), DateTime.MaxValue);
        t.True("a bounded zone at MaxValue still means never: a voidzone's far tier moves nobody",
            !ArenaPathfinder.Solve(farTier, now, horizonSeconds: 5f, safetyMargin: 1f).NeedToMove);

        var clash = new AIHints { Center = arena, Bounds = new ArenaBoundsCircle(20f), PlayerPosition = spotAt };
        clash.AddForbiddenZone(new SDInvertedCircle(spotAt, 3f), DateTime.MaxValue);
        clash.AddForbiddenZone(new AOEShapeCircle(6f), spotAt, default, now.AddSeconds(1.5d));
        var escape = ArenaPathfinder.Solve(clash, now, horizonSeconds: 5f, safetyMargin: 1f, moveSpeed: ArenaPathfinder.DefaultMoveSpeed);
        t.True($"and a positioning spot under a real AOE never costs the dodge ({escape.Target.X:0.0},{escape.Target.Z:0.0})",
            escape.NeedToMove && escape.Found && (escape.Target - spotAt).Length() > 6f);

        // A spot the module wants held late (AIHints.HoldPositioningLate) is kept while the walk out still makes it, lead
        // included, rather than dropped as soon as what it stands in comes within the horizon. The Chewchum bomb push
        // (2026-11-07): the spot behind the bomb is inside Sand Breath, and the horizon left two seconds of six to push in.
        AIHints Late(double landsIn, bool hold)
        {
            var h = new AIHints { Center = arena, Bounds = new ArenaBoundsCircle(20f), PlayerPosition = arena, HoldPositioningLate = hold };
            h.AddForbiddenZone(new SDInvertedCircle(arena, 0.8f), DateTime.MaxValue);
            h.AddForbiddenZone(new AOEShapeCircle(8f), arena, default, now.AddSeconds(landsIn));
            return h;
        }
        SafeSpot LateSolve(AIHints h) => ArenaPathfinder.Solve(h, now, horizonSeconds: 5f, safetyMargin: 1f, moveSpeed: ArenaPathfinder.DefaultMoveSpeed, clearanceLead: 1f);
        var unheld = LateSolve(Late(4d, false));
        t.True($"without it, a spot inside a circle landing in 4s is left at once ({unheld.Target.X:0.0},{unheld.Target.Z:0.0})",
            unheld.NeedToMove && (unheld.Target - arena).Length() > 8f);
        var kept = LateSolve(Late(4d, true));
        t.True($"held late, it is kept while the 9y walk out (1.5s) still fits after the lead and a half-second hold ({kept.Target.X:0.0},{kept.Target.Z:0.0})",
            !kept.NeedToMove || (kept.Target - arena).Length() < 0.8f);
        var tooLate = LateSolve(Late(2.5d, true));
        t.True($"and left once it does not: 2.5s out, 1s lead and 0.5s hold leave 1s for 1.5s of walking ({tooLate.Target.X:0.0},{tooLate.Target.Z:0.0})",
            tooLate.NeedToMove && (tooLate.Target - arena).Length() > 8f);
    }

    // Seven modules copied BossmodReborn's orb soak: a one-yalm box half a yalm ahead of each orb. Even read as
    // a positioning instruction it is too small for the solver's one-yalm grid. The replacement is a circle
    // of the orb's radius at the same centre: always standable, and anywhere in it touches the orb.
    {
        var orbAt = new WPos(6f, 0f);
        var orbFacing = 90f.Degrees();                     // facing +X
        var orb = new Actor(950, 0x4162, 0, "Aura Sphere", 0, ActorType.Enemy, new Vector4(orbAt.X, 0f, orbAt.Z, orbFacing.Rad), 1f);
        var ahead = orb.Position + (0.5f * orb.Rotation.ToDirection());

        var oldBox = new SDInvertedRect(ahead, new WDir(0f, 1f), 0.5f, 0.5f, 0.5f);
        var touch = Minerva.Components.OrbIntercept.Touch(orb);
        t.True($"the copied box is under what the grid can always land in (deepest point {oldBox.Distance(ahead):0.00}y)", oldBox.Distance(ahead) < 0.71f);
        t.True($"the touch circle is not ({touch.Distance(ahead):0.00}y)", touch.Distance(ahead) >= 0.71f);

        // every point the circle allows is in contact: sample its rim
        var worst = 0f;
        for (var i = 0; i < 32; ++i)
        {
            var rim = ahead + (new Angle(i * (Angle.TwoPI / 32f)).ToDirection() * (orb.HitboxRadius - 0.001f));
            worst = MathF.Max(worst, (rim - orb.Position).Length());
        }
        t.True($"and anywhere in it touches the orb (furthest {worst:0.00}y, reach {orb.HitboxRadius + 0.5f:0.00}y)", worst <= orb.HitboxRadius + 0.5f + 0.01f);

        var soakHere = new AIHints { Center = new WPos(0f, 0f), Bounds = new ArenaBoundsCircle(20f), PlayerPosition = new WPos(-6f, 4f) };
        soakHere.AddForbiddenZone(new SDIntersection([touch]), DateTime.MaxValue);
        var went = ArenaPathfinder.Solve(soakHere, now, horizonSeconds: 5f, safetyMargin: 1f, moveSpeed: ArenaPathfinder.DefaultMoveSpeed);
        t.True($"a soak built from it at MaxValue walks the character into contact ({(went.Target - orb.Position).Length():0.00}y from the orb)",
            went.NeedToMove && went.Found && (went.Target - orb.Position).Length() <= orb.HitboxRadius + 0.5f);
    }

    // A wave that fires inside the clearance lead is still a stage. Quarried Away, 2026-09-13: two waves of
    // three 60-degree cones from the boss, three seconds apart, covering every direction between them. At
    // 113.8s Korha stood in a gap of the first wave (one second left) inside a cone of the second, and the
    // dodge walked twelve yalms through a first-wave cone to escape the second; the first landed on the way.
    // The right answer is to stay out of the wave that is about to fire, and move once it has.
    {
        var boss = new WPos(0f, 0f);
        var coneWaves = new AIHints { Center = boss, Bounds = new ArenaBoundsCircle(20f) };
        foreach (var deg in new[] { 60f, 180f, -60f })
            coneWaves.AddForbiddenZone(new AOEShapeCone(40f, 30f.Degrees()), boss, deg.Degrees(), now.AddSeconds(0.8d));
        foreach (var deg in new[] { 0f, 120f, -120f })
            coneWaves.AddForbiddenZone(new AOEShapeCone(40f, 30f.Degrees()), boss, deg.Degrees(), now.AddSeconds(3.8d));
        var gap = boss + (new Angle((-114f).Degrees().Rad).ToDirection() * 6.5f);  // clear of wave one, inside wave two
        coneWaves.PlayerPosition = gap;
        t.True("the test stands in a first-wave gap", !coneWaves.InImminentDanger(gap, now.AddSeconds(0.8d), 1f));

        var answer = ArenaPathfinder.Solve(coneWaves, now, horizonSeconds: 5f, safetyMargin: 1f,
            moveSpeed: ArenaPathfinder.DefaultMoveSpeed, clearanceLead: 1f);
        t.True($"the dodge holds its gap until the first wave has fired (target {answer.Target.X:0.0},{answer.Target.Z:0.0}, move {answer.NeedToMove})",
            !answer.NeedToMove);
    }

    // ...but only when holding protects you. Forbidden Folios' Blot, 2026-09-14 (Saar): columns of 15-yalm circles
    // fire two seconds apart. Saar stood clear of the next column and inside the one after it, and a gap clear of
    // both was 14 yalms away -- 2.3s of walking with 3.2s left. The one-second lead cut the budget to 13 yalms,
    // so the staged rung answered "you are clear of the next column, stay", and the walk out of the column after
    // it started two seconds too late: 3.9 yalms short. Geometry from the recording, relative to the arena centre.
    {
        var folio = new AIHints { Center = new WPos(0f, 0f), Bounds = new ArenaBoundsCircle(24.5f), PlayerPosition = new WPos(13.5f, -2.3f) };
        foreach (var z in new[] { -15f, 0f, 15f })
        {
            folio.AddForbiddenZone(new AOEShapeCircle(15f), new WPos(-15f, z), default, now.AddSeconds(1.13d));   // the next column
            folio.AddForbiddenZone(new AOEShapeCircle(15f), new WPos(15f, z), default, now.AddSeconds(3.18d));    // the one after
        }
        var blot = ArenaPathfinder.Solve(folio, now, horizonSeconds: 5f, safetyMargin: 1f,
            moveSpeed: ArenaPathfinder.DefaultMoveSpeed, clearanceLead: 1f);
        t.True($"clear of the next wave and inside the one after, the dodge walks to ground clear of both (target {blot.Target.X:0.0},{blot.Target.Z:0.0}, move {blot.NeedToMove})",
            blot.NeedToMove && blot.Found && !folio.InImminentDanger(blot.Target, now.AddSeconds(5d)));

        // Earlier in the same pull, 99.4s: leaving the centre column (5.5s), west was 12.5 yalms and east 17.5. West
        // is the next column (7.5s), just past the horizon, so it looked as good, and it was a trap: once that column
        // entered the horizon there was no way off it that did not cross the centre column first.
        var early = new AIHints { Center = new WPos(0f, 0f), Bounds = new ArenaBoundsCircle(24.5f), PlayerPosition = new WPos(-3.6f, -0.6f) };
        foreach (var z in new[] { -15f, 0f, 15f })
        {
            early.AddForbiddenZone(new AOEShapeCircle(15f), new WPos(0f, z), default, now.AddSeconds(5.51d));
            early.AddForbiddenZone(new AOEShapeCircle(15f), new WPos(-15f, z), default, now.AddSeconds(7.53d));
        }
        var side = ArenaPathfinder.Solve(early, now, horizonSeconds: 5f, safetyMargin: 1f,
            moveSpeed: ArenaPathfinder.DefaultMoveSpeed, clearanceLead: 1f);
        t.True($"between two sides, the dodge takes the one that is not about to fire next (target {side.Target.X:0.0},{side.Target.Z:0.0})",
            side.Found && !early.InImminentDanger(side.Target, now.AddSeconds(8d)));
    }

    // Shortening a route must not undo the detour the route was made of. Cursed Resurgence, 2026-09-13: the
    // grid went round a standing puddle, then the simplifier -- which only asked whether a straight line hit a
    // wall -- replaced the whole path with one straight step through the puddle, and the navmesh walked it.
    // Twice in one pull, 2.3 and 4.9 yalms deep.
    {
        var floor = new WPos(0f, 0f);
        var puddleAt = new WPos(5f, 0f);
        var puddleHints = new AIHints { Center = floor, Bounds = new ArenaBoundsSquare(20f), PlayerPosition = floor };
        puddleHints.AddForbiddenZone(new AOEShapeCircle(3f), puddleAt);                    // standing, lethal now
        var grid = new RouteGrid(puddleHints, now.AddSeconds(5d), floor, 1f, 1f, now, ArenaPathfinder.DefaultMoveSpeed);
        var path = grid.Route(floor, new WPos(10f, 0f));

        var deepest = float.MaxValue;
        var from = floor;
        foreach (var q in path)
        {
            for (var k = 1; k <= 40; ++k)
                deepest = MathF.Min(deepest, (from + ((q - from) * (k / 40f)) - puddleAt).Length() - 3f);
            from = q;
        }
        t.True($"the walked route stays out of the puddle it was planned around ({path.Count} point(s), closest {deepest:0.0}y from its edge)", deepest > 0f);

        // and a clean straight line still collapses to one step
        var open = new AIHints { Center = floor, Bounds = new ArenaBoundsSquare(20f), PlayerPosition = floor };
        var openGrid = new RouteGrid(open, now.AddSeconds(5d), floor, 1f, 1f, now, ArenaPathfinder.DefaultMoveSpeed);
        var openPath = openGrid.Route(floor, new WPos(10f, 0f));
        var walked = 0f;
        var prev = floor;
        foreach (var q in openPath)
        {
            walked += (q - prev).Length();
            prev = q;
        }
        t.True($"open ground still simplifies to a straight walk ({walked:0.00}y for 10)", walked <= 10.2f);
    }

    // A stage only counts if it protects from something. Lost on the Wind, 2026-09-14: Wind Blade from the arena edge
    // covers everything but the band behind the boss, 35 yalms from the melee group -- not reachable in the budget.
    // Two small wind arcs landing sooner were offered as stages; the character was in neither, and the staged answer
    // was "clear of the arcs": a spot in the middle of the cone. The search with no budget, which would at least have
    // headed for the band, was never reached. Geometry from the recording, relative to the arena centre.
    {
        var wind = new AIHints { Center = new WPos(0f, 0f), Bounds = new ArenaBoundsCircle(24f), PlayerPosition = new WPos(-1f, 15.8f) };
        wind.AddForbiddenZone(new AOEShapeCone(60f, 90f.Degrees()), new WPos(0f, -16f), default, now.AddSeconds(5.4d));   // Wind Blade, facing the centre
        wind.AddForbiddenZone(new AOEShapeDonut(24f, 30f), new WPos(0f, 0f));                                            // the death wall
        wind.AddForbiddenZone(new AOEShapeCircle(4f), new WPos(18f, 4f), default, now.AddSeconds(1.1d));                 // wind arcs, elsewhere
        wind.AddForbiddenZone(new AOEShapeCircle(4f), new WPos(18f, 4f), default, now.AddSeconds(3d));
        var blade = ArenaPathfinder.Solve(wind, now, horizonSeconds: 5f, safetyMargin: 1.5f,
            moveSpeed: ArenaPathfinder.DefaultMoveSpeed, clearanceLead: 1f);
        t.True($"out of reach of safety, the dodge heads for it rather than answering a stage it is not in (target {blade.Target.X:0.0},{blade.Target.Z:0.0})",
            blade.Found && !wind.InImminentDanger(blade.Target, now.AddSeconds(6d)));
    }

    // Outside the arena, the way back in crosses ground outside the arena. Lost on the Wind, 2026-09-14: 1.8 yalms into
    // the death wall, every cell around the character was out of bounds and so solid to the route, nothing inside was
    // reachable, and the dodge answered with the character's own spot.
    {
        var outside = new WPos(25.5f, 0f);
        var wallHints = new AIHints { Center = new WPos(0f, 0f), Bounds = new ArenaBoundsCircle(24f), PlayerPosition = outside };
        wallHints.AddForbiddenZone(new AOEShapeDonut(24f, 30f), new WPos(0f, 0f));
        var back = ArenaPathfinder.Solve(wallHints, now, horizonSeconds: 5f, safetyMargin: 1f,
            moveSpeed: ArenaPathfinder.DefaultMoveSpeed, clearanceLead: 1f);
        t.True($"a character outside the arena is walked back in (target {back.Target.X:0.0},{back.Target.Z:0.0}, found {back.Found})",
            back.NeedToMove && back.Found && (back.Target - new WPos(0f, 0f)).Length() < 23f);
    }

    // ... but only IN. From outside, outside ground is the way back and nothing else. Appalling Behavior, 2026-09-26:
    // Saar 0.8y past the 18y floor, a circle about to fire between him and the safe spot along the edge, and the route
    // ran round it along the outside at 19-20.5y -- through the barrier's ring.
    {
        // the recorded geometry, relative to the arena centre: an 18y floor; Saar at (4.6, -18.2); a cone from the south
        // edge that had already gone off and was still drawn; the 30y circle from the east edge he was standing in
        var start = new WPos(4.6f, -18.2f);
        var rim = new AIHints { Center = new WPos(0f, 0f), Bounds = new ArenaBoundsCircle(18f), PlayerPosition = start };
        rim.AddForbiddenZone(new AOEShapeCone(50f, 50f.Degrees()), new WPos(0f, -20f), 0f.Degrees(), now.AddSeconds(-5.2d));
        rim.AddForbiddenZone(new AOEShapeCircle(30f), new WPos(20f, 0f), default, now.AddSeconds(2.4d));
        var rimGrid = new RouteGrid(rim, now.AddSeconds(5d), start, 1f, 1f, now, ArenaPathfinder.DefaultMoveSpeed);
        var rimRoute = rimGrid.Route(start, new WPos(-6.8f, -15.8f));
        var deepest = rimRoute.Count == 0 ? float.MaxValue : rimRoute.Max(p => p.ToVec2().Length());
        t.True($"from just outside the floor, the route never goes further out than it started (deepest {deepest:0.0}y, started {start.ToVec2().Length():0.0}y)",
            rimRoute.Count > 0 && deepest <= start.ToVec2().Length() + 0.01f);
    }

    // The same, while escaping something that fires before the walk is over. Claret Dragon, 2026-09-14: Rosa
    // ran out of a breath cone through the edge of a standing haze. Every yalm of that escape is priced as
    // lethal, so a straight line that trades cone ground for haze ground cost the simplifier nothing, and one
    // cell of slack at the lethal price let it through. Geometry from the recording, relative to where she stood.
    {
        var start = new WPos(0f, 0f);
        var hazeAt = new WPos(2.3f, -10.1f);
        var escape = new AIHints { Center = start, Bounds = new ArenaBoundsSquare(30f), PlayerPosition = start };
        escape.AddForbiddenZone(new AOEShapeCircle(14f), start, default, now.AddSeconds(0.2d));   // the breath, as a solve with a 1s lead sees it
        foreach (var at in new[] { hazeAt, new WPos(12.3f, 0f), new WPos(22.3f, -10.1f), new WPos(2.3f, -20.1f), new WPos(12.3f, -20.1f) })
            escape.AddForbiddenZone(new AOEShapeCircle(5f), at);                                  // standing hazes
        var escapeGrid = new RouteGrid(escape, now.AddSeconds(5d), start, 1f, 1f, now, ArenaPathfinder.DefaultMoveSpeed);
        var escapeRoute = escapeGrid.Route(start, new WPos(9f, -12.4f));

        var closest = float.MaxValue;
        var prevPoint = start;
        foreach (var q in escapeRoute)
        {
            for (var k = 1; k <= 40; ++k)
                closest = MathF.Min(closest, (prevPoint + ((q - prevPoint) * (k / 40f)) - hazeAt).Length() - 5f);
            prevPoint = q;
        }
        t.True($"escaping lethal ground does not cut through a puddle on the way out ({escapeRoute.Count} point(s), closest {closest:0.0}y from its edge)", closest > 0f);

        // and the search itself: here the shortest way out of a band that is about to fire runs through a haze
        // inside it, and with both priced lethal at the same rate the search went that way, 2.9 yalms deep
        var straightOut = new AIHints { Center = start, Bounds = new ArenaBoundsSquare(30f), PlayerPosition = start };
        var hazeAhead = new WPos(0f, -5f);
        straightOut.AddForbiddenZone(new AOEShapeRect(8f, 30f, 8f), start, default, now.AddSeconds(0.2d));
        straightOut.AddForbiddenZone(new AOEShapeCircle(3f), hazeAhead);
        var outGrid = new RouteGrid(straightOut, now.AddSeconds(5d), start, 1f, 1f, now, ArenaPathfinder.DefaultMoveSpeed);
        var outRoute = outGrid.Route(start, new WPos(0f, -16f));
        closest = float.MaxValue;
        prevPoint = start;
        foreach (var q in outRoute)
        {
            for (var k = 1; k <= 40; ++k)
                closest = MathF.Min(closest, (prevPoint + ((q - prevPoint) * (k / 40f)) - hazeAhead).Length() - 3f);
            prevPoint = q;
        }
        t.True($"ground under two lethal zones costs more than ground under one ({outRoute.Count} point(s), closest {closest:0.0}y from the haze)", closest > 0f);
    }

    // A route may cross a telegraph that fires long after you are through it, and must not cross one that
    // fires while you are still in it. Pallmagia, 2026-09-06: escaping a 30-yalm circle, the path ran
    // straight through a cone with 0.7s left because six yalms of penalty was cheaper than going round.
    {
        var wallCentre = new WPos(100f, 100f);
        var wall = new AOEShapeRect(20f, 2f);   // a wall at x = 100, from z = 100 north
        var from = new WPos(94f, 105f);
        var to = new WPos(106f, 105f);

        // Checks the legs, not just the corners. Until 2026-09-13 this looked only at the route's points, and passed
        // a route that was one straight step 1.98 yalms through the wall: the simplifier had thrown the detour away
        // and no point landed inside. Half a cell of tolerance, since this grid is a yalm and runs with no margin.
        var wallSd = new AOEShapeRect(20f, 2f).Distance(wallCentre, default);
        bool CrossesTheWall(List<WPos> route)
        {
            var prev = from;
            foreach (var p in route)
            {
                for (var k = 0; k <= 100; ++k)
                    if (wallSd.Distance(prev + ((p - prev) * (k / 100f))) < -0.5f)
                        return true;
                prev = p;
            }
            return false;
        }

        var soonHints = new AIHints { Center = wallCentre, Bounds = new ArenaBoundsSquare(20f), PlayerPosition = from };
        soonHints.AddForbiddenZone(wall, wallCentre, default, now.AddSeconds(0.2d));
        var soon = new RouteGrid(soonHints, now.AddSeconds(5d), from, 1f, 0f, now, ArenaPathfinder.DefaultMoveSpeed);
        t.True("a wall that fires immediately is routed around", !CrossesTheWall(soon.Route(from, to)));

        var laterHints = new AIHints { Center = wallCentre, Bounds = new ArenaBoundsSquare(20f), PlayerPosition = from };
        laterHints.AddForbiddenZone(wall, wallCentre, default, now.AddSeconds(4.5d));
        var afterwards = new RouteGrid(laterHints, now.AddSeconds(5d), from, 1f, 0f, now, ArenaPathfinder.DefaultMoveSpeed);
        // and going round is what it costs: the detour is never shorter than the route that may cross
        static float Length(List<WPos> route, WPos start)
        {
            var total = 0f;
            var at = start;
            foreach (var p in route)
            {
                total += (p - at).Length();
                at = p;
            }
            return total;
        }
        t.True("routing around a live wall costs distance, it does not save it",
            Length(soon.Route(from, to), from) >= Length(afterwards.Route(from, to), from) - 0.01f);
    }

    // The clearance lead buys margin; it does not make a telegraph the walk clears in real time the hit. Wyvern Piece,
    // Korha 2026-10-24: the way round a Liquid Hell pool ran through a Buffet line she would have left 2.1s before it
    // fired; under her 1.7s lead its last cells counted as walking into it, at ten times a step of pool, and the route
    // went through the middle of the pool.
    {
        var centre = new WPos(100f, 100f);
        var from = new WPos(96f, 100f);
        var to = new WPos(104f, 100f);
        var pool = new AOEShapeRect(32f, 3f);   // live ground, x 97..103, from the south edge to z = 111
        var poolOrigin = new WPos(100f, 79f);
        var line = new AOEShapeRect(40f, 4.5f); // across the arena, z 111..120: the only way round the pool
        var lineOrigin = new WPos(80f, 115.5f);
        var lead = 1.7d;
        RouteGrid Grid(double lineFiresIn)
        {
            var h = new AIHints { Center = centre, Bounds = new ArenaBoundsSquare(20f), PlayerPosition = from };
            h.AddForbiddenZone(pool, poolOrigin, default, now.AddSeconds(-1d));
            h.AddForbiddenZone(line, lineOrigin, 90f.Degrees(), now.AddSeconds(lineFiresIn));
            return new RouteGrid(h, now.AddSeconds(lead + 5d), from, 1f, 0f, now.AddSeconds(lead), ArenaPathfinder.DefaultMoveSpeed, now);
        }
        var poolSd = pool.Distance(poolOrigin, default);
        bool ThroughThePool(List<WPos> route)
        {
            var prev = from;
            foreach (var p in route)
            {
                for (var k = 0; k <= 100; ++k)
                    if (poolSd.Distance(prev + ((p - prev) * (k / 100f))) < -0.5f)
                        return true;
                prev = p;
            }
            return false;
        }

        // the way round leaves the line about 2.8s in; it fires at 4.4s, so only the lead makes its last cells late
        var leadOnly = Grid(4.4d);
        t.True("a line the walk leaves in real time is crossed to go round a pool, not walked through the pool",
            !ThroughThePool(leadOnly.Route(from, to)));
        t.True("and the way round is no hit, only late by the lead", leadOnly.TryCellOf(to, out var tx, out var tz) && !leadOnly.WalksIntoAHit(tx, tz) && leadOnly.LateByTheLead(tx, tz));
        // fired before the walk is across it by the real clock, the line is the hit, and the pool is the cheaper way
        t.True("a line that fires on the walk in real time is still the hit: the route takes the pool",
            ThroughThePool(Grid(2.5d).Route(from, to)));

        // and one firing inside the lead is timed by the real clock as well, not read as a whole lead away (Abductor,
        // replayed 2026-10-24: a walk through an Aerosnare cone 0.16s from firing passed as no hit)
        var wallHints = new AIHints { Center = centre, Bounds = new ArenaBoundsSquare(20f), PlayerPosition = from };
        wallHints.AddForbiddenZone(new AOEShapeRect(40f, 1f), new WPos(98f, 80f), default, now.AddSeconds(0.4d));   // x 97..99, the whole floor
        var wallGrid = new RouteGrid(wallHints, now.AddSeconds(lead + 5d), from, 1f, 0f, now.AddSeconds(lead), ArenaPathfinder.DefaultMoveSpeed, now);
        t.True("a line firing inside the lead is still the hit", wallGrid.TryCellOf(to, out var wx, out var wz) && wallGrid.WalksIntoAHit(wx, wz));
    }

    // the trash-mode arena estimate follows the party: a box learned in the last room is forgotten the
    // moment the player is no longer inside it (Eureka Orthos, 2026-09-06)
    var footprint = new ArenaFootprint();
    footprint.EnterZone(1);
    for (var i = 0; i < 30; ++i)
        footprint.Observe(new WPos(90f + (i % 3) * 10f, 90f + (i % 5) * 5f));
    t.True("a wide enough footprint is an arena when the player is inside it", footprint.TryEstimate(new WPos(100f, 100f), out var fpCenter, out _) && (fpCenter - new WPos(100f, 100f)).Length() < 1f);
    t.True("the same footprint is forgotten when the player has left it", !footprint.TryEstimate(new WPos(300f, 300f), out _, out _) && footprint.Samples == 0);

    // standing inside the margin band is not "settled": the margin the search used is the bar for holding too
    // (Orthos 2026-09-06: held at 8.1-8.7y from an 8y circle with a 1.5y margin, hit at 8.5)
    var band = new AIHints { Center = center, Bounds = new ArenaBoundsSquare(20f), PlayerPosition = center + new WDir(8.3f, 0f) };
    band.AddForbiddenZone(new AOEShapeCircle(8f), center, default, now.AddSeconds(2));
    var bandSpot = ArenaPathfinder.Solve(band, now, horizonSeconds: 5f, safetyMargin: 1.5f);
    t.True("inside the margin band the dodge still moves", bandSpot.NeedToMove && bandSpot.Found);
    t.True("and moves to a cell that clears the margin", (bandSpot.Target - center).Length() >= 9.5f - 0.01f);

    // ground somebody stood on is remembered by cell and forgotten with the zone
    var ground = new KnownGround();
    ground.Observe(new WPos(100.4f, 100.9f));
    t.True("a stood-on cell is known ground", ground.Contains(new WPos(101.5f, 101.5f)) && ground.Count == 1);
    t.True("the next cell over is not", !ground.Contains(new WPos(103f, 100f)));
    ground.Reset();
    t.True("a zone change forgets it", !ground.Contains(new WPos(101f, 101f)) && ground.Count == 0);
    // full, it starts over rather than stop learning: Occult Crescent 2026-11-15, an hour into one zone the ground under
    // every toon read as wall outside a fight
    for (var i = 0; i < KnownGround.MaxCells; ++i)
        ground.Observe(new WPos(-10000f + (2f * (i % 1000)), -10000f + (2f * (i / 1000))));
    t.True("filled to its cap", ground.Count == KnownGround.MaxCells);
    ground.Observe(new WPos(645f, 658f));
    t.True("new ground past the cap is still learned", ground.Contains(new WPos(645f, 658f)) && ground.Near(new WPos(645.5f, 658.5f)));
    t.True("and the old is let go", ground.Count == 1);


    // a guessed donut's hole errs small: too large paints lethal ground safe and killed a samurai on the
    // Orthochimera's Dragon's Voice (30y donut, real hole <= 9.9, old estimate 12), 2026-09-06
    t.True("a 30y donut's guessed hole stays under the real one", Minerva.Generation.CastTypeShapes.DonutInner(30f) <= 8f);
    t.True("a huge donut does not get a huge hole", Minerva.Generation.CastTypeShapes.DonutInner(40f) <= Minerva.Generation.CastTypeShapes.DonutInnerMax);
    t.True("a small donut's hole scales down", Minerva.Generation.CastTypeShapes.DonutInner(12f) <= 3f);

    // A custom shape built from an injected polygon (Ruby Reflection and its kind) must draw and forbid,
    // not merely answer Check: A Beast Unleashed, 2026-09-06 -- an empty radar, "GTFO from AOE" in text,
    // and the dodge idle because the distance field was built from an empty shape list.
    {
        var centre = new WPos(200f, 200f);
        var square = new List<WDir> { new(-5f, -5f), new(5f, -5f), new(5f, 5f), new(-5f, 5f) };
        var poly = new RelSimplifiedComplexPolygon([new RelPolygonWithHoles(square)]);
        var custom = new AOEShapeCustom(centre, [], skipPolygonInit: true);
        custom.ReplacePolygon(poly, centre);

        t.True("an injected polygon still answers Check", custom.Check(centre, centre, default));
        t.True("and is outside it beyond the square", !custom.Check(centre + new WDir(9f, 0f), centre, default));
        var loops = custom.Contours(centre, default);
        t.True("an injected polygon has a contour to draw", loops.Count == 1 && loops[0].Count == 4);
        var sd = custom.Distance(centre, default);
        t.True("and a distance field that forbids its inside", sd.Distance(centre) <= 0f);
        t.True("while leaving the ground outside it alone", sd.Distance(centre + new WDir(9f, 0f)) > 0f);
    }

    // a gaze is answered by facing, and in unscripted content only the action's name says it is one
    t.True("a hex eye reads as a gaze", Minerva.Automation.AutoHints.LooksLikeGaze("Double Hex Eye"));
    t.True("so does a gaze and a glare", Minerva.Automation.AutoHints.LooksLikeGaze("Chilling Glare") && Minerva.Automation.AutoHints.LooksLikeGaze("Baleful Gaze"));
    t.True("an ordinary AOE does not", !Minerva.Automation.AutoHints.LooksLikeGaze("Knowing Gleam") && !Minerva.Automation.AutoHints.LooksLikeGaze("Body Slam"));
    t.True("nothing named is not a gaze", !Minerva.Automation.AutoHints.LooksLikeGaze(null));
    // the state, not the status name, so a report reads as a sentence
    {
        var stunned = new Actor(0xE, 14, 0, "S", 0, ActorType.Player, new Vector4(100, 0, 100, 0));
        t.True("a free actor is not incapacitated", Incapacitation.Blocking(stunned) == null);
        stunned.Statuses[0].ID = 149u;
        t.Eq("a stunned actor reports the state", Incapacitation.Blocking(stunned), "stunned");
    }

    // what the cast-bar guesser draws, one rule shared with the replay validator
    t.True("guesser draws a ground circle", Minerva.Automation.AutoHints.Draws(new Minerva.Generation.ShapeHint(Minerva.Generation.ShapeKind.Circle, Radius: 8f)));
    t.True("guesser draws a cone", Minerva.Automation.AutoHints.Draws(new Minerva.Generation.ShapeHint(Minerva.Generation.ShapeKind.Cone, Radius: 12f, HalfAngleDeg: 45f)));
    t.True("guesser skips a raidwide-sized circle", !Minerva.Automation.AutoHints.Draws(new Minerva.Generation.ShapeHint(Minerva.Generation.ShapeKind.Circle, Radius: 30f)));

    // Eureka Anemos, 2026-11-16: Gardenkeeper's Neck Splinter is the sheet's CastType 5, "6" measured from the mob's
    // edge (R2.55). Drawn as a 6y circle, the dodge stopped Korha 7.2y from it and the hit landed.
    {
        var ek = new WorldState(qpf: 10_000_000, gameVersion: "test");
        ek.Execute(new WorldState.OpFrameStart(Frame(ek, 0), TimeSpan.Zero));
        const ulong keeper = 0x400000003, small = 0x400000004;
        ek.Execute(new ActorState.OpCreate(keeper, 0x200B, 0, "Gardenkeeper", 0, ActorType.Enemy, new Vector4(0, 0, 0, 0), 2.55f, new ActorHPMP(1000, 1000, 0, 0, 0), true, false, 0));
        ek.Execute(new ActorState.OpCreate(small, 0x200C, 0, "Imp", 0, ActorType.Enemy, new Vector4(50, 0, 0, 0), 2.55f, new ActorHPMP(1000, 1000, 0, 0, 0), true, false, 0));
        var guess = new Minerva.Automation.AutoHints(ek, new StubShapeResolver());
        ek.Execute(new ActorState.OpCastInfo(keeper, new ActorCastInfo { Action = ActionID.MakeSpell(10569u), TotalTime = 3f, Rotation = default }));
        ek.Execute(new ActorState.OpCastInfo(small, new ActorCastInfo { Action = ActionID.MakeSpell(102u), TotalTime = 3f, Rotation = default }));
        var h = new AIHints { Center = new WPos(25f, 0f), Bounds = new ArenaBoundsCircle(60f) };
        guess.AddForbiddenZones(h);
        t.True("a circle measured from the caster's edge reaches past its sheet range by the caster's radius",
            !h.IsPositionSafe(new WPos(7.2f, 0f)) && h.IsPositionSafe(new WPos(0f, 9f)));
        t.True("a plain circle of the same range does not", h.IsPositionSafe(new WPos(57.2f, 0f)) && !h.IsPositionSafe(new WPos(55.5f, 0f)));
    }

    // Pilgrim's Traverse: Right-sided Shockwave's cast faces the half it hits (2026-11-22, Forgiven Riot: a cast at
    // -53 on a mob facing -143). A zone module's corrections draw that half down the cast and, once it lands, the hit
    // that follows on the mob's other side, from its facing, until that one lands too; the guess has no second hit.
    {
        var pt = new WorldState(qpf: 10_000_000, gameVersion: "test");
        pt.Execute(new WorldState.OpFrameStart(Frame(pt, 0), TimeSpan.Zero));
        const ulong riot = 0x400000002;
        // facing south (+z), so its right hand is west (-x)
        pt.Execute(new ActorState.OpCreate(riot, 0x4923, 0, "Forgiven Riot", 0, ActorType.Enemy, new Vector4(0, 0, 0, 0), 1f, new ActorHPMP(1000, 1000, 0, 0, 0), true, false, 0));
        var guess = new Minerva.Automation.AutoHints(pt, new StubShapeResolver());
        using var fix = new Minerva.Automation.CastCorrections(pt, new Dictionary<uint, Minerva.Automation.CastCorrections.Entry>
        {
            [42214u] = new(a => new AOEShapeCone(30f + a.HitboxRadius, 90f.Degrees()),
                new Minerva.Automation.CastCorrections.FollowUp(a => new AOEShapeCone(30f + a.HitboxRadius, 90f.Degrees(), 90f.Degrees()), 4d, EndedBy: 42217u)),
        });
        AIHints Hints(bool corrected)
        {
            var h = new AIHints { Center = new WPos(0f, 0f), Bounds = new ArenaBoundsCircle(60f) };
            guess.AddForbiddenZones(h, corrected ? fix.Replaces : null);
            if (corrected)
                fix.AddForbiddenZones(h);
            return h;
        }
        var ahead = new WPos(3f, 10f);
        var right = new WPos(-10f, -1f);
        var left = new WPos(10f, -1f);
        // the cast faces the mob's right (west), as the game sends it
        pt.Execute(new ActorState.OpCastInfo(riot, new ActorCastInfo { Action = ActionID.MakeSpell(42214u), TotalTime = 5f, Rotation = (-90f).Degrees() }));
        t.True("the guess alone draws it down the cast too, with no second hit", !Hints(false).IsPositionSafe(right) && Hints(false).IsPositionSafe(left));
        var during = Hints(true);
        t.True("corrected, it is on the mob's right", !during.IsPositionSafe(right));
        t.True("and its left and front-left are clear", during.IsPositionSafe(left) && during.IsPositionSafe(ahead));
        pt.Execute(new ActorState.OpCastEvent(riot, new ActorCastEvent(ActionID.MakeSpell(42214u), 0, default, default, 1)));
        pt.Execute(new ActorState.OpCastInfo(riot, null));
        var after = Hints(true);
        t.True("once it lands the second hit is on the left, and the right is clear", !after.IsPositionSafe(left) && after.IsPositionSafe(right));
        pt.Execute(new ActorState.OpCastEvent(riot, new ActorCastEvent(ActionID.MakeSpell(42217u), 0, default, default, 2)));
        t.Eq("and the second hit landing ends it", fix.Count, 0);

        // a follow-up that repeats lasts until its last landing; one whose own action is not known lasts its seconds
        using var more = new Minerva.Automation.CastCorrections(pt, new Dictionary<uint, Minerva.Automation.CastCorrections.Entry>
        {
            [44759u] = new(_ => new AOEShapeCone(8f, 90f.Degrees()), new Minerva.Automation.CastCorrections.FollowUp(_ => new AOEShapeCone(8f, 90f.Degrees()), 8d, EndedBy: 44760u, Count: 3)),
            [44347u] = new(_ => new AOEShapeCircle(5f), new Minerva.Automation.CastCorrections.FollowUp(_ => new AOEShapeCircle(5f), 2.5d)),
        });
        pt.Execute(new ActorState.OpCastEvent(riot, new ActorCastEvent(ActionID.MakeSpell(44759u), 0, default, default, 3)));
        pt.Execute(new ActorState.OpCastEvent(riot, new ActorCastEvent(ActionID.MakeSpell(44760u), 0, default, default, 4)));
        pt.Execute(new ActorState.OpCastEvent(riot, new ActorCastEvent(ActionID.MakeSpell(44760u), 0, default, default, 5)));
        t.Eq("two of three repeats in, it is still drawn", more.Count, 1);
        pt.Execute(new ActorState.OpCastEvent(riot, new ActorCastEvent(ActionID.MakeSpell(44760u), 0, default, default, 6)));
        t.Eq("the third ends it", more.Count, 0);
        pt.Execute(new ActorState.OpCastEvent(riot, new ActorCastEvent(ActionID.MakeSpell(44347u), 0, default, default, 7)));
        pt.Execute(new WorldState.OpFrameStart(Frame(pt, 1, dtSeconds: 3f), TimeSpan.FromSeconds(3)));
        more.AddForbiddenZones(new AIHints());
        t.Eq("a timed follow-up is gone after its seconds", more.Count, 0);
    }

    // The edge tabs, ported from Daedalus's dock with its tests: which panel is out and when it closes, what a click
    // pins, the sideways label's geometry, and the layout shared with Daedalus's and Charon's docks on one edge.
    {
        var dockTabs = new[] { "main" };
        var delay = TimeSpan.FromMilliseconds(450);
        var dockT0 = new DateTime(2026, 10, 18, 12, 0, 0, DateTimeKind.Utc);

        var hover = new Minerva.Ui.DockHover();
        hover.Update("main", false, dockT0, delay, dockTabs);
        t.Eq("pointing at a tab opens it", hover.Open, "main");
        hover.Update(null, false, dockT0.AddMilliseconds(200), delay, dockTabs);
        t.Eq("leaving it keeps it open for the delay", hover.Open, "main");
        hover.Update(null, false, dockT0.AddMilliseconds(500), delay, dockTabs);
        t.True("and then closes it", hover.Open == null);

        var busy = new Minerva.Ui.DockHover();
        busy.Update("main", false, dockT0, delay, dockTabs);
        busy.Update(null, true, dockT0.AddSeconds(5), delay, dockTabs);
        busy.Update(null, false, dockT0.AddSeconds(5.2), delay, dockTabs);
        t.Eq("a panel in use stays out", busy.Open, "main");

        var pin = new Minerva.Ui.DockHover();
        pin.Click("main");
        pin.Update(null, false, dockT0.AddMinutes(5), delay, dockTabs);
        t.True("a click pins the panel open", pin.Open == "main" && pin.Pinned == "main");
        pin.Click("main");
        pin.Update(null, false, dockT0.AddMinutes(10), delay, dockTabs);
        t.True("and a second click lets it go", pin.Open == null && pin.Pinned == null);

        var hidden = new Minerva.Ui.DockHover();
        hidden.Click("main");
        hidden.Update(null, false, dockT0, delay, Array.Empty<string>());
        t.True("a tab no longer shown takes its panel and its pin with it", hidden.Open == null && hidden.Pinned == null);

        // the radar's tab held out while a module is loaded: it stays past the delay, comes back after another tab is
        // looked at, and goes back to its tab after the release, not under the pointer; a pin of the user's outlasts it
        var radar = new[] { "radar", "main" };
        var held = new Minerva.Ui.DockHover();
        held.Hold("radar");
        held.Update(null, false, dockT0.AddMinutes(5), delay, radar);
        t.Eq("a held panel stays out with nobody pointing at it", held.Open, "radar");
        held.Update("main", false, dockT0.AddMinutes(6), delay, radar);
        held.Update(null, false, dockT0.AddMinutes(7), delay, radar);
        t.Eq("and comes back after another tab is looked at", held.Open, "radar");
        held.Release("radar");
        held.Update(null, true, dockT0.AddMinutes(8), delay, radar);
        t.Eq("released, it does not shut under the pointer", held.Open, "radar");
        held.Update(null, false, dockT0.AddMinutes(9), delay, radar);
        t.True("and then goes back to its tab", held.Open == null && held.Held == null);
        var pinnedHold = new Minerva.Ui.DockHover();
        pinnedHold.Hold("radar");
        pinnedHold.Click("radar");
        pinnedHold.Release("radar");
        pinnedHold.Update(null, false, dockT0.AddMinutes(5), delay, radar);
        t.Eq("a panel the user pinned stays after the release", pinnedHold.Open, "radar");
        var hiddenHold = new Minerva.Ui.DockHover();
        hiddenHold.Hold("radar");
        hiddenHold.Update(null, false, dockT0, delay, new[] { "main" });
        t.True("a held tab that stops being shown lets its hold go", hiddenHold.Held == null && hiddenHold.Open == null);

        var pivot = new Vector2(100f, 100f);
        t.True("a label turns a quarter anticlockwise, right becoming up",
            Minerva.Ui.DockMath.TurnUp(new Vector2(110f, 100f), pivot) == new Vector2(100f, 90f)
            && Minerva.Ui.DockMath.TurnUp(new Vector2(100f, 110f), pivot) == new Vector2(110f, 100f));
        var textSize = new Vector2(80f, 16f);
        var corner = Minerva.Ui.DockMath.PivotFor(new Vector2(10f, 20f), textSize);
        var drawnAt = new Vector2(8f, 8f);
        t.True("and lands in the box asked, reading bottom to top",
            Minerva.Ui.DockMath.TurnUpAndPlace(drawnAt, drawnAt, corner) == new Vector2(10f, 100f)
            && Minerva.Ui.DockMath.TurnUpAndPlace(drawnAt + textSize, drawnAt, corner) == new Vector2(26f, 20f));

        // Where tabs go: every plugin's publish to one shared list (Daedalus's and Charon's rules, ported with their
        // tests), each where it was put, nudged apart only when they would overlap.
        const long dockNow = 100_000;
        static Minerva.Ui.DockSlot Slot(string key, float length, int order, float along = 0.5f, int edge = 0, long seen = 100_000)
            => new(key, edge, along, length, order, seen);
        static Dictionary<string, float> Lay(params Minerva.Ui.DockSlot[] slots) => Minerva.Ui.DockLayout.Resolve(0, slots, dockNow, 0f, 1000f);

        t.Near("a tab alone is centred", Lay(Slot("Minerva/main", 100f, 3001))["Minerva/main"], 450f);
        var shared = Lay(Slot("Minerva/radar", 200f, 3000), Slot("Daedalus/main", 100f, 1000));
        var sharedTop = (1000f - (100f + Minerva.Ui.DockLayout.GroupGap + 200f)) / 2f;
        t.True("tabs wanting the same spot stack centred, Daedalus's first",
            shared["Daedalus/main"] == sharedTop && shared["Minerva/radar"] == sharedTop + 100f + Minerva.Ui.DockLayout.GroupGap);
        var own = Lay(Slot("Minerva/radar", 100f, 3000), Slot("Minerva/main", 100f, 3001));
        t.Near("one plugin's own tabs sit closer than two plugins'", own["Minerva/main"], own["Minerva/radar"] + 100f + Minerva.Ui.DockLayout.TabGap);
        t.Near("a tab put somewhere stays there", Lay(Slot("Minerva/main", 100f, 3001, along: 0.2f))["Minerva/main"], 150f);
        var apart = Lay(Slot("Minerva/radar", 100f, 3000, along: 0.1f), Slot("Charon/Floor", 100f, 2001, along: 0.9f));
        t.True("tabs put far apart stay put", apart["Minerva/radar"] == 50f && apart["Charon/Floor"] == 850f);
        var dropped = Lay(Slot("Daedalus/main", 100f, 1000, along: 0.30f), Slot("Minerva/radar", 100f, 3000, along: 0.32f));
        t.True("a tab dropped on another nudges both apart, end to end, centred on both wishes",
            dropped["Minerva/radar"] == dropped["Daedalus/main"] + 100f + Minerva.Ui.DockLayout.GroupGap
            && MathF.Abs((dropped["Daedalus/main"] + dropped["Minerva/radar"] + 100f) / 2f - 310f) < 0.01f);
        t.True("a tab at either end stays on screen",
            Lay(Slot("Minerva/main", 100f, 3001, along: 1f))["Minerva/main"] == 900f && Lay(Slot("Minerva/main", 100f, 3001, along: 0f))["Minerva/main"] == 0f);
        Minerva.Ui.DockSlot[] twoEdges = [Slot("Minerva/radar", 100f, 3000, edge: 0), Slot("Minerva/main", 200f, 3001, edge: 1)];
        t.True("tabs on other edges do not push each other",
            Minerva.Ui.DockLayout.Resolve(0, twoEdges, dockNow, 0f, 1000f)["Minerva/radar"] == 450f
            && Minerva.Ui.DockLayout.Resolve(1, twoEdges, dockNow, 0f, 1000f)["Minerva/main"] == 400f);
        var stale = Lay(Slot("Daedalus/main", 100f, 1000, seen: dockNow - Minerva.Ui.DockLayout.StaleMs - 1), Slot("Minerva/main", 200f, 3001));
        t.True("a tab that stopped publishing drops out and the rest close up", !stale.ContainsKey("Daedalus/main") && stale["Minerva/main"] == 400f);
        var ties = Lay(Slot("Zeta/a", 100f, 1000), Slot("Alpha/a", 100f, 1000));
        t.True("full ties are settled by key, so every plugin computes the same layout", ties["Alpha/a"] < ties["Zeta/a"]);
        t.Near("a run longer than the screen starts at its top", Lay(Slot("Daedalus/main", 800f, 1000), Slot("Minerva/main", 800f, 3001))["Daedalus/main"], 0f);
        t.Eq("the owner is the key before the slash", Slot("Charon/Floor", 1f, 0).Owner, "Charon");
        t.Eq("the share tag is the one Daedalus and Charon use now", Minerva.Ui.DockLayout.ShareTag, "EdgeDock.Layout.v2");

        // Where a dragged tab lands and how a tab and its panel sit on each edge, on a 1920x1080 screen.
        var workPos = Vector2.Zero;
        var workSize = new Vector2(1920f, 1080f);
        t.True("a dropped tab lands on the nearest edge",
            Minerva.Ui.DockMath.NearestEdge(new Vector2(20f, 540f), workPos, workSize) == Minerva.Ui.DockEdge.Left
            && Minerva.Ui.DockMath.NearestEdge(new Vector2(1900f, 540f), workPos, workSize) == Minerva.Ui.DockEdge.Right
            && Minerva.Ui.DockMath.NearestEdge(new Vector2(960f, 15f), workPos, workSize) == Minerva.Ui.DockEdge.Top
            && Minerva.Ui.DockMath.NearestEdge(new Vector2(960f, 1070f), workPos, workSize) == Minerva.Ui.DockEdge.Bottom
            && Minerva.Ui.DockMath.NearestEdge(new Vector2(300f, 900f), workPos, workSize) == Minerva.Ui.DockEdge.Bottom);
        t.True("top and bottom run along the edge, left and right stand up it",
            Minerva.Ui.DockMath.IsHorizontal(Minerva.Ui.DockEdge.Top) && Minerva.Ui.DockMath.IsHorizontal(Minerva.Ui.DockEdge.Bottom)
            && !Minerva.Ui.DockMath.IsHorizontal(Minerva.Ui.DockEdge.Left) && !Minerva.Ui.DockMath.IsHorizontal(Minerva.Ui.DockEdge.Right));
        var dropAt = new Vector2(480f, 270f);
        t.True("the drop spot is measured down the sides and across the top and bottom",
            MathF.Abs(Minerva.Ui.DockMath.AlongFraction(Minerva.Ui.DockEdge.Left, dropAt, workPos, workSize) - 0.25f) < 0.001f
            && MathF.Abs(Minerva.Ui.DockMath.AlongFraction(Minerva.Ui.DockEdge.Top, dropAt, workPos, workSize) - 0.25f) < 0.001f
            && Minerva.Ui.DockMath.AlongFraction(Minerva.Ui.DockEdge.Bottom, new Vector2(5000f, 0f), workPos, workSize) == 1f);
        t.True("each tab hugs its edge",
            Minerva.Ui.DockMath.TabRect(Minerva.Ui.DockEdge.Left, 300f, 90f, 34f, workPos, workSize) == (new Vector2(0f, 300f), new Vector2(34f, 90f))
            && Minerva.Ui.DockMath.TabRect(Minerva.Ui.DockEdge.Right, 300f, 90f, 34f, workPos, workSize) == (new Vector2(1886f, 300f), new Vector2(34f, 90f))
            && Minerva.Ui.DockMath.TabRect(Minerva.Ui.DockEdge.Top, 300f, 90f, 34f, workPos, workSize) == (new Vector2(300f, 0f), new Vector2(90f, 34f))
            && Minerva.Ui.DockMath.TabRect(Minerva.Ui.DockEdge.Bottom, 300f, 90f, 34f, workPos, workSize) == (new Vector2(300f, 1046f), new Vector2(90f, 34f)));
        var panel = new Vector2(400f, 460f);
        t.True("the panel opens on the screen side of its tab",
            Minerva.Ui.DockMath.PanelPlacement(Minerva.Ui.DockEdge.Left, new Vector2(0f, 400f), new Vector2(34f, 90f), panel, workPos, workSize, 6f) == (new Vector2(40f, 400f), Vector2.Zero)
            && Minerva.Ui.DockMath.PanelPlacement(Minerva.Ui.DockEdge.Right, new Vector2(1886f, 400f), new Vector2(34f, 90f), panel, workPos, workSize, 6f) == (new Vector2(1880f, 400f), new Vector2(1f, 0f))
            && Minerva.Ui.DockMath.PanelPlacement(Minerva.Ui.DockEdge.Top, new Vector2(800f, 0f), new Vector2(90f, 34f), panel, workPos, workSize, 6f) == (new Vector2(800f, 40f), Vector2.Zero)
            && Minerva.Ui.DockMath.PanelPlacement(Minerva.Ui.DockEdge.Bottom, new Vector2(800f, 1046f), new Vector2(90f, 34f), panel, workPos, workSize, 6f) == (new Vector2(800f, 1040f), new Vector2(0f, 1f)));
        t.True("a panel near the end of its edge slides back on screen",
            Minerva.Ui.DockMath.PanelPlacement(Minerva.Ui.DockEdge.Top, new Vector2(1800f, 0f), new Vector2(90f, 34f), panel, workPos, workSize, 6f).Pos.X == 1920f - 400f - 4f
            && Minerva.Ui.DockMath.PanelPlacement(Minerva.Ui.DockEdge.Left, new Vector2(0f, 1000f), new Vector2(34f, 90f), panel, workPos, workSize, 6f).Pos.Y == 1080f - 460f - 4f);
    }
    t.True("guesser skips single-target and unknown", !Minerva.Automation.AutoHints.Draws(new Minerva.Generation.ShapeHint(Minerva.Generation.ShapeKind.SingleTarget)) && !Minerva.Automation.AutoHints.Draws(Minerva.Generation.ShapeHint.Unknown));

    // a big circle AOE lands right on the player -> must dodge out of it
    hints.AddForbiddenZone(new AOEShapeCircle(8f), center, default, now.AddSeconds(2));
    hints.PlayerPosition = center;
    var dodge = ArenaPathfinder.Solve(hints, now);
    t.True("in AOE -> need to move", dodge.NeedToMove);
    t.True("found a safe spot", dodge.Found);
    t.True("safe spot is outside the AOE", !new AOEShapeCircle(8f).Check(dodge.Target, center, default));
    t.True("safe spot is inside arena bounds", hints.Bounds.Contains(center, dodge.Target));
    t.True("dodge direction points away from center", WDir.Dot(dodge.Direction, (dodge.Target - center).Normalized()) > 0.5f);

    // REGRESSION: the solve must keep moving until it is actually clear of the AOE, not stop the instant
    // the player's centre crosses the boundary. Reported in-game as "starts to avoid but doesn't fully
    // leave the AOE" — the early-out tested danger with no margin while target selection required one.
    var edge = new AIHints { Center = center, Bounds = new ArenaBoundsSquare(20f) };
    edge.AddForbiddenZone(new AOEShapeCircle(8f), center, default, now.AddSeconds(2));
    edge.PlayerPosition = center + new WDir(8.05f, 0f); // 0.05y outside the AOE edge
    var atEdge = ArenaPathfinder.Solve(edge, now, safetyMargin: 2.5f);
    t.True("just outside the AOE edge still counts as needing to move", atEdge.NeedToMove);
    t.True("edge case still finds a spot", atEdge.Found);
    t.True("that spot clears the AOE by the safety margin",
        (atEdge.Target - center).Length() >= 8f + 2.5f - 0.01f);

    // ...but once genuinely clear by the margin, hold position (no jitter)
    var clear = new AIHints { Center = center, Bounds = new ArenaBoundsSquare(20f) };
    clear.AddForbiddenZone(new AOEShapeCircle(8f), center, default, now.AddSeconds(2));
    clear.PlayerPosition = center + new WDir(12f, 0f); // 4y clear, beyond the 2.5y margin
    t.True("clear by more than the margin -> hold position",
        !ArenaPathfinder.Solve(clear, now, safetyMargin: 2.5f).NeedToMove);

    // REGRESSION GUARD for the MaxCastTime clamp in AIManager.Update.
    //
    // These two assertions are the whole reason that clamp exists, so keep them together: with a goal in
    // play and NOTHING dangerous anywhere, Regain still walks the character back to uptime, while the
    // geometric MaxCastTime truthfully reports "stand here as long as you like". Both are correct on their
    // own and together they mislead a rotation plugin, which reads MaxCastTime as the budget a hard cast
    // has to fit inside and then cannot start one because the character is being steered. AIManager
    // reconciles them by reporting 0 while it steers; if this pair ever stops holding, that clamp is
    // either unnecessary or has moved, and it should not survive unexplained.
    var regain = new AIHints { Center = center, Bounds = new ArenaBoundsSquare(20f) };
    regain.PlayerPosition = center + new WDir(18f, 0f);        // well outside melee reach of a boss at centre
    var uptime = new UptimeGoal(center, default, 2.6f);        // melee band, no positional required
    var walkBack = ArenaPathfinder.Solve(regain, now, goal: uptime);
    t.True("no danger at all, but out of uptime -> Regain still moves us", walkBack.NeedToMove);
    t.True("and it has somewhere to go", walkBack.Found);
    t.True("meanwhile the geometry says we may cast forever, because the ground IS safe",
        regain.MaxCastTime(now) == float.MaxValue);

    // ...which is also the escape hatch. AIManager.RequestHold lets Daedalus say "she is at that corpse on
    // purpose", and the clamp above stands down -- but only where the ground allows, and THIS is the
    // predicate that decides. Danger outranks a hold, because a raiser who dies mid-cast has raised nobody.
    // The branch itself lives in AIManager, which is Dalamud-bound and out of reach from here; what is
    // testable is that the question it asks separates the two cases, so pin that.
    t.True("nothing underfoot -> a hold may be honoured and the cast may start",
        !regain.InImminentDanger(regain.PlayerPosition, now.AddSeconds(5f), 1f));

    var holdDenied = new AIHints { Center = center, Bounds = new ArenaBoundsSquare(20f) };
    holdDenied.PlayerPosition = center + new WDir(18f, 0f);
    holdDenied.AddForbiddenZone(new AOEShapeCircle(6f), holdDenied.PlayerPosition, default, now.AddSeconds(3));
    t.True("an AOE landing on the corpse -> the same hold is overridden and we move",
        holdDenied.InImminentDanger(holdDenied.PlayerPosition, now.AddSeconds(5f), 1f));

    // The other half: once uptime is satisfied there is no walk, and the two answers agree again.
    var satisfied = new AIHints { Center = center, Bounds = new ArenaBoundsSquare(20f) };
    satisfied.PlayerPosition = center + new WDir(2f, 0f);      // inside the melee band
    t.True("inside the uptime band -> nothing to regain",
        !ArenaPathfinder.Solve(satisfied, now, goal: new UptimeGoal(center, default, 2.6f)).NeedToMove);

    // THE CAST BUDGET HAS TO AGREE WITH THE CAST CANCEL (2026-09-14, Pictomancer stutter-stepping under heavy
    // dodging). Two clocks in AIManager answered the same question differently. MaxCastTime prices the ground:
    // time until the AOE lands, less the walk out. The cast-cancel in the steering branch looks further ahead:
    // it calls GameData.CancelCast() the moment this spot is InImminentDanger within horizon (5s) + clearance
    // lead (default 1s). So an AOE landing five seconds out published a ~4.7s budget -- Daedalus started a 2.5s
    // cast against it -- and the very next frame Minerva cancelled that cast and stepped. With AOEs arriving
    // every few seconds that is a cast started and cancelled over and over: the stutter step.
    {
        const float margin = 1f, dodgeLookahead = 5f + 1f;          // Configuration defaults: margin 1y, lead 1s
        const float castWindow = 2.5f + 0.5f;                       // a caster GCD plus Daedalus's own margin
        var stutter = new AIHints { Center = center, Bounds = new ArenaBoundsSquare(20f) };
        stutter.PlayerPosition = center + new WDir(5.5f, 0f);       // half a yalm inside a 6y circle
        stutter.AddForbiddenZone(new AOEShapeCircle(6f), center + new WDir(11f, 0f), default, now.AddSeconds(5));

        var geometric = stutter.MaxCastTime(now, margin, ArenaPathfinder.DefaultMoveSpeed);
        t.True("the geometric budget alone admits a caster GCD", geometric >= castWindow);
        t.True("...while the cancel rule already fires on this spot",
            stutter.InImminentDanger(stutter.PlayerPosition, now.AddSeconds(dodgeLookahead), margin));

        // The fix: publish the smaller of the two. That cast is now refused before it starts.
        var budget = CastBudget.Reconcile(geometric,
            stutter.SecondsUntilDangerAt(stutter.PlayerPosition, now, margin), dodgeLookahead);
        t.True("reconciled, the budget no longer admits a cast the dodge would cancel", budget < castWindow);

        // Where a cast does fit, it fits exactly up to the cancel and no further -- same zone, landing later.
        var laterZone = new AIHints { Center = center, Bounds = new ArenaBoundsSquare(20f) };
        laterZone.PlayerPosition = stutter.PlayerPosition;
        laterZone.AddForbiddenZone(new AOEShapeCircle(6f), center + new WDir(11f, 0f), default, now.AddSeconds(10));
        var fits = CastBudget.Reconcile(
            laterZone.MaxCastTime(now, margin, ArenaPathfinder.DefaultMoveSpeed),
            laterZone.SecondsUntilDangerAt(laterZone.PlayerPosition, now, margin), dodgeLookahead);
        t.Near("the budget is the time until the cancel rule would fire", fits, 10f - dodgeLookahead, 0.05f);
        t.True("a cast ending just inside that budget is never cancelled",
            !laterZone.InImminentDanger(laterZone.PlayerPosition, now.AddSeconds(fits - 0.05f + dodgeLookahead), margin));
        t.True("and one running just past it would have been",
            laterZone.InImminentDanger(laterZone.PlayerPosition, now.AddSeconds(fits + 0.05f + dodgeLookahead), margin));

        // Nothing pending here keeps the budget unlimited, and a long walk out still wins when it is the smaller.
        t.True("with nothing coming the budget stays unlimited",
            CastBudget.Reconcile(float.MaxValue, float.MaxValue, dodgeLookahead) == float.MaxValue);
        t.Near("the walk-out cost still wins when it is the tighter limit",
            CastBudget.Reconcile(3f, 20f, dodgeLookahead), 3f);
        t.Near("a spot already inside the look-ahead affords no cast at all",
            CastBudget.Reconcile(9f, 4f, dodgeLookahead), 0f);
    }

    // The safety margin is a configurable knob (Configuration.AutoDodgeSafetyMargin, default 1y).
    // At 0 the dodge stops the moment it leaves the shape — geometrically safe, but with no allowance
    // for hitbox radius or latency, which is what the UI warning is about.
    var zeroMargin = new AIHints { Center = center, Bounds = new ArenaBoundsSquare(20f) };
    zeroMargin.AddForbiddenZone(new AOEShapeCircle(8f), center, default, now.AddSeconds(2));
    zeroMargin.PlayerPosition = center + new WDir(8.05f, 0f); // barely outside the edge
    t.True("margin 0 -> stops as soon as the shape is cleared",
        !ArenaPathfinder.Solve(zeroMargin, now, safetyMargin: 0f).NeedToMove);
    t.True("margin 1 -> still moving at the same spot",
        ArenaPathfinder.Solve(zeroMargin, now, safetyMargin: 1f).NeedToMove);

    // a larger margin pushes the destination correspondingly further out
    zeroMargin.PlayerPosition = center;
    var m1 = ArenaPathfinder.Solve(zeroMargin, now, safetyMargin: 1f);
    var m4 = ArenaPathfinder.Solve(zeroMargin, now, safetyMargin: 4f);
    t.True("bigger margin -> destination further from the AOE",
        (m4.Target - center).Length() > (m1.Target - center).Length());

    // Constrained arena: a donut whose safe centre is smaller than the safety margin. The margin can
    // never be satisfied there, so the solve must settle on the safe spot rather than twitch forever.
    var donut = new AIHints { Center = center, Bounds = new ArenaBoundsSquare(20f) };
    donut.AddForbiddenZone(new AOEShapeDonut(3f, 30f), center, default, now.AddSeconds(2));
    donut.PlayerPosition = center; // dead centre of a 3y safe hole, margin 2.5y
    var inHole = ArenaPathfinder.Solve(donut, now, safetyMargin: 2.5f);
    t.True("safe hole smaller than the margin -> settle, don't twitch", !inHole.NeedToMove);

    // ...but from inside the donut ring, it must still run to that hole
    donut.PlayerPosition = center + new WDir(10f, 0f);
    var toHole = ArenaPathfinder.Solve(donut, now, safetyMargin: 2.5f);
    t.True("inside the donut ring -> move", toHole.NeedToMove);
    t.True("moves toward the safe hole", (toHole.Target - center).Length() < 3f);

    // a far-future AOE shouldn't trigger movement yet (outside the 3s horizon)
    var later = new AIHints { Center = center, Bounds = new ArenaBoundsSquare(20f), PlayerPosition = center };
    later.AddForbiddenZone(new AOEShapeCircle(8f), center, default, now.AddSeconds(10));
    t.True("far-future AOE ignored within horizon", !ArenaPathfinder.Solve(later, now).NeedToMove);

    // whole arena covered -> honestly report no safe spot
    var trapped = new AIHints { Center = center, Bounds = new ArenaBoundsSquare(20f), PlayerPosition = center };
    trapped.AddForbiddenZone(new AOEShapeCircle(60f), center, default, now.AddSeconds(1));
    var noSpot = ArenaPathfinder.Solve(trapped, now);
    t.True("fully covered -> need to move", noSpot.NeedToMove);
    t.True("fully covered -> no safe spot found", !noSpot.Found);

    // TemporaryObstacles are avoided just like forbidden zones (they have no activation time)
    var withObstacle = new AIHints { Center = center, Bounds = new ArenaBoundsSquare(20f), PlayerPosition = center };
    withObstacle.AddForbiddenZone(new AOEShapeCircle(8f), center, default, now.AddSeconds(2));
    withObstacle.TemporaryObstacles.Add(new SDCircle(center + new WDir(12f, 0f), 6f)); // a wall to the east
    var obDodge = ArenaPathfinder.Solve(withObstacle, now);
    t.True("dodge avoids the standing obstacle", !withObstacle.InObstacle(obDodge.Target));
    t.True("dodge still escapes the AOE", !new AOEShapeCircle(8f).Check(obDodge.Target, center, default));

    // GoalZones gently bias the chosen safe spot: with two equidistant escape sides, prefer the goal side
    var withGoal = new AIHints { Center = center, Bounds = new ArenaBoundsSquare(20f), PlayerPosition = center };
    withGoal.AddForbiddenZone(new AOEShapeCircle(8f), center, default, now.AddSeconds(2));
    withGoal.GoalZones.Add(AIHints.GoalSingleTarget(center + new WDir(0f, 12f), 4f, 1f)); // goal to the south (+Z)
    var goalDodge = ArenaPathfinder.Solve(withGoal, now);
    t.True("goal bias pulls the dodge toward the goal side", goalDodge.Target.Z > center.Z);

    // component -> AIHints wiring: a SimpleAOEs feeds the dodge engine through the module
    var ws = new WorldState(10_000_000, "test");
    ws.Execute(new WorldState.OpFrameStart(Frame(ws, 0), TimeSpan.Zero));
    const ulong dummy = 0x400000099;
    ws.Execute(new ActorState.OpCreate(dummy, 0x1234, 0, "Dummy", 0, ActorType.Enemy, new Vector4(100, 0, 100, 0), 5f, default, true, false, 0));
    var module = new TestModule(ws, ws.Actors.Find(dummy)!) { Arena = new NullArena() };
    module.BuildStates();
    var cast = new ActorCastInfo { Action = ActionID.MakeSpell(100u), TotalTime = 5f, Location = new Vector3(100, 0, 100) };
    ws.Execute(new ActorState.OpCastInfo(dummy, cast));
    var player = new Actor(0x1, 1, 0, "P", 0, ActorType.Player, new Vector4(100, 0, 100, 0));
    var built = new AIHints();
    module.BuildAIHints(0, player, built);
    t.True("component fed a forbidden zone into AIHints", built.ForbiddenZones.Count == 1);
    // 5s cast: no dodge yet at the 3s horizon (correct), but dodge once it's imminent (6s horizon)
    t.True("module-driven: 5s cast not yet imminent at 3s horizon", !ArenaPathfinder.Solve(built, ws.CurrentTime).NeedToMove);
    t.True("module-driven: dodge triggers once imminent", ArenaPathfinder.Solve(built, ws.CurrentTime, horizonSeconds: 6f).NeedToMove);
    module.Dispose();
}

// Forced march, aimed. The walk goes the way the character faces when it starts, turned by the march's own
// direction, so the facing decides where it ends. Iambe, 2026-09-25: eight walks, all outward, two off the FATE.
t.Section("Forced march aim");
{
    var ws = new WorldState(10_000_000, "test");
    ws.Execute(new WorldState.OpFrameStart(Frame(ws, 0), TimeSpan.Zero));
    const ulong lordId = 0x400000071;
    ws.Execute(new ActorState.OpCreate(lordId, 0x1234, 0, "Boss", 0, ActorType.Enemy, new Vector4(100, 0, 100, 0), 2f, default, true, false, 0));
    var module = new TestModule(ws, ws.Actors.Find(lordId)!) { Arena = new NullArena() };   // square half-20 at (100, 100)
    var starts = ws.CurrentTime.AddSeconds(4d);
    var west = -90f.Degrees();
    const float walk = 12f;                                                                     // 2s at the default 6 y/s

    Actor Marcher(ulong id, float x, float z, Angle facing)
        => new(id, 0, 0, "P", 0, ActorType.Player, new Vector4(x, 0f, z, facing.Rad));
    WPos EndOf(Actor who, Angle facing, Angle turn) => who.Position + (walk * (facing + turn).ToDirection());
    bool OnTheFloor(WPos p) => MathF.Abs(p.X - 100f) <= 20f && MathF.Abs(p.Z - 100f) <= 20f;
    (Angle Centre, Angle Half, DateTime At)? Published(Minerva.Components.GenericForcedMarch march, Actor who)
    {
        var h = new AIHints();
        march.AddAIHints(0, who, default, h);
        return h.ForbiddenDirections.Count > 0 ? h.ForbiddenDirections[0] : null;
    }

    // backing into the east wall: facing the boss with About Face walks straight off the floor
    var backed = Marcher(0x100000071, 112f, 100f, west);
    var march = new Minerva.Components.GenericForcedMarch(module);
    march.AddForcedMovement(backed, 180f.Degrees(), 2f, starts);
    t.True("as it stands, the walk leaves the floor", !OnTheFloor(EndOf(backed, west, 180f.Degrees())));
    var aim = march.AimFacing(0, backed, march.State[backed.InstanceID], starts);
    t.True($"so another facing is chosen ({aim?.Deg:0} deg), whose walk stays on it",
        aim is { } a && OnTheFloor(EndOf(backed, a, 180f.Degrees())));
    t.True("with twenty degrees either side that stay on it too, not the first facing that just does",
        aim is { } a1 && new[] { -20f, -10f, 10f, 20f }.All(off => OnTheFloor(EndOf(backed, a1 + off.Degrees(), 180f.Degrees()))));
    var arc = Published(march, backed);
    t.True("and every other facing is forbidden until the walk begins",
        arc is { } f && f.At == starts && aim is { } a2 && MathF.Abs((f.Centre - a2 - 180f.Degrees()).Normalized().Deg) < 0.01f);
    // the arc goes through the same turn a gaze does, which stops a margin inside the edge of what is allowed
    var turnHints = new AIHints();
    march.AddAIHints(0, backed, default, turnHints);
    t.True("which turns the character onto the aim itself, not a gaze margin short of it",
        turnHints.TryFindBestFacing(starts, backed.Rotation, out var turnedTo, out var arcsHit) && arcsHit == 0
        && aim is { } a3 && MathF.Abs((turnedTo - a3).Normalized().Deg) < 0.5f);
    var nearly = aim is { } a4 ? a4 + 5f.Degrees() : default;
    t.True("and a facing already near it is brought onto it",
        turnHints.TryFindBestFacing(starts, nearly, out var nudged, out _) && aim is { } a5 && MathF.Abs((nudged - a5).Normalized().Deg) < 0.5f);

    // already fine: keep the facing, no turn asked for
    var centred = Marcher(0x100000072, 100f, 100f, 0f.Degrees());
    march.AddForcedMovement(centred, 180f.Degrees(), 2f, starts);
    t.True("a walk that is already safe keeps the facing it has",
        march.AimFacing(0, centred, march.State[centred.InstanceID], starts) is { } kept && MathF.Abs(kept.Deg) < 0.01f);

    // Iambe: the boss's own circle lands after the walk, and the edge is behind the character
    var odeMarch = new OdeMarch(module);
    var nearEdge = Marcher(0x100000073, 112f, 100f, west);
    odeMarch.AddForcedMovement(nearEdge, 180f.Degrees(), 2f, starts);
    var odeAim = odeMarch.AimFacing(0, nearEdge, odeMarch.State[nearEdge.InstanceID], starts);
    var landed = odeAim is { } oa ? EndOf(nearEdge, oa, 180f.Degrees()) : default;
    t.True($"with the edge behind and the boss's circle ahead, the walk clears the circle and stays on the floor (ends {(landed - new WPos(100f, 100f)).Length():0.0}y from the boss)",
        odeAim != null && OnTheFloor(landed) && (landed - new WPos(100f, 100f)).Length() >= OdeMarch.Reach);
    t.True("which walking straight away from the boss would not have done", !OnTheFloor(EndOf(nearEdge, west, 180f.Degrees())));

    // already off the floor when the walk starts: every walk leaves some of it outside, so judge where it ends
    var strayed = Marcher(0x100000078, 121f, 100f, west);
    march.AddForcedMovement(strayed, 180f.Degrees(), 2f, starts);
    var back = march.AimFacing(0, strayed, march.State[strayed.InstanceID], starts);
    t.True($"a character already off the floor is aimed back onto it ({back?.Deg:0} deg), not left to walk further out",
        !OnTheFloor(EndOf(strayed, west, 180f.Degrees())) && back is { } b1 && OnTheFloor(EndOf(strayed, b1, 180f.Degrees())));

    // when not to speak
    var walking = Marcher(0x100000074, 100f, 100f, 0f.Degrees());
    march.AddForcedMovement(walking, 180f.Degrees(), 2f, starts);
    march.ActivateForcedMovement(walking, ws.CurrentTime.AddSeconds(2d));
    t.True("nothing once the walk has begun: the game owns the facing", Published(march, walking) == null);
    t.True("nothing with no march pending", Published(march, Marcher(0x100000075, 100f, 100f, 0f.Degrees())) == null);
    var absolute = new Minerva.Components.GenericForcedMarch(module) { OverrideDirection = true };
    var fixedDir = Marcher(0x100000076, 112f, 100f, west);
    absolute.AddForcedMovement(fixedDir, 90f.Degrees(), 2f, starts);
    t.True("and nothing for a march whose direction ignores facing", Published(absolute, fixedDir) == null);
    var hemmed = Marcher(0x100000077, 100f, 100f, 0f.Degrees());
    var cage = new CageMarch(module);
    cage.AddForcedMovement(hemmed, 180f.Degrees(), 2f, starts);
    t.True("nor when no facing is safe: no least-bad answer dressed as a solution", Published(cage, hemmed) == null);
    module.Dispose();
}

// Rotating sequences survive steps that arrive out of order. Imbalanced Diet's Spinning Inhale, 2026-09-26: 45 and 60
// came in the same frame in that order, the strict match refused every step after, and the sequence's cones -- and
// the module's "stay by the middle" hint -- stayed up for the rest of the fight.
t.Section("Rotating AOE sequences");
{
    var ws = new WorldState(10_000_000, "test");
    ws.Execute(new WorldState.OpFrameStart(Frame(ws, 0), TimeSpan.Zero));
    const ulong rotId = 0x400000081;
    ws.Execute(new ActorState.OpCreate(rotId, 0x1234, 0, "Boss", 0, ActorType.Enemy, new Vector4(100, 0, 100, 0), 2f, default, true, false, 0));
    var module = new TestModule(ws, ws.Actors.Find(rotId)!) { Arena = new NullArena() };
    var origin = new WPos(100f, 100f);
    var cone = new AOEShapeCone(30f, 15f.Degrees());
    var now = ws.CurrentTime;

    var inOrder = new Minerva.Components.GenericRotatingAOE(module);
    inOrder.Sequences.Add(new(cone, origin, 0f.Degrees(), -15f.Degrees(), now, 0.2d, 5));
    foreach (var deg in new[] { 0f, -15f, -30f, -45f, -60f })
        inOrder.AdvanceSequence(origin, deg.Degrees(), now);
    t.Eq("in order, a sequence finishes exactly as before", inOrder.Sequences.Count, 0);

    var swapped = new Minerva.Components.GenericRotatingAOE(module);
    swapped.Sequences.Add(new(cone, origin, 0f.Degrees(), -15f.Degrees(), now, 0.2d, 5));
    var accepted = new[] { 0f, -15f, -45f, -30f, -60f }.Select(deg => swapped.AdvanceSequence(origin, deg.Degrees(), now)).ToArray();
    t.Eq("two steps swapped within a frame still finish the sequence", swapped.Sequences.Count, 0);
    t.True("with the late step ignored rather than miscounted", accepted.SequenceEqual(new[] { true, true, true, false, true }));

    var twin = new Minerva.Components.GenericRotatingAOE(module);
    twin.Sequences.Add(new(cone, origin, 0f.Degrees(), -15f.Degrees(), now, 0.2d, 4));   // turning one way
    twin.Sequences.Add(new(cone, origin, -30f.Degrees(), 15f.Degrees(), now, 0.2d, 4));  // and the other, from the same spot
    twin.AdvanceSequence(origin, (-30f).Degrees(), now);
    t.True("an exact match on one sequence wins over the lookahead of another at the same origin",
        MathF.Abs(twin.Sequences[0].Rotation.Deg - 0f) < 0.01f && MathF.Abs(twin.Sequences[1].Rotation.Deg - (-15f)) < 0.01f);

    var far = new Minerva.Components.GenericRotatingAOE(module);
    far.Sequences.Add(new(cone, origin, 0f.Degrees(), -15f.Degrees(), now, 0.2d, 10));
    t.True("but a cast three steps ahead is not taken for this sequence", !far.AdvanceSequence(origin, (-45f).Degrees(), now) && far.Sequences[0].NumRemainingCasts == 10);
    module.Dispose();
}

// Occult Crescent's barriers kill, and a module's floor is the barrier: the dodge keeps two yalms inside it.
t.Section("A barrier floor is dodged from two yalms in");
{
    t.Near("an Occult Crescent critical engagement gets the margin",
        ModuleBase.DefaultBarrierMargin(new ModuleInfoAttribute { Group = ModuleGroup.CriticalEngagement, CFCID = 1093u }), 2f);
    t.Near("in either zone", ModuleBase.DefaultBarrierMargin(new ModuleInfoAttribute { Group = ModuleGroup.CriticalEngagement, CFCID = 1018u }), 2f);
    t.Near("a Bozja one does not", ModuleBase.DefaultBarrierMargin(new ModuleInfoAttribute { Group = ModuleGroup.CriticalEngagement, CFCID = 735u }), 0f);
    t.Near("nor an ordinary duty", ModuleBase.DefaultBarrierMargin(new ModuleInfoAttribute { CFCID = 1093u }), 0f);

    var c = new WPos(238f, 352f);
    t.True("a square shrinks on every side", new ArenaBoundsSquare(20f).Inset(2f) is ArenaBoundsSquare { HalfWidth: 18f });
    // Malacoda's floor: a 20y square turned 45 degrees, the boss on the middle of an edge at (14.1, 14.1)
    var diamond = new ArenaBoundsSquare(20f, 45f.Degrees());
    t.True("a turned square ends at its edge, not at the upright square's corner", !diamond.Contains(c, c + new WDir(12.5f, 18.7f)));
    t.True("and reaches its own corner", diamond.Contains(c, c + new WDir(27f, 0f)) && !new ArenaBoundsSquare(20f).Contains(c, c + new WDir(27f, 0f)));
    t.True("its outline is the diamond", diamond.Contour(c).All(p => MathF.Abs((p - c).Length() - 28.2843f) < 0.01f && MathF.Min(MathF.Abs(p.X - c.X), MathF.Abs(p.Z - c.Z)) < 0.01f));
    t.True("shrinking keeps the turn", diamond.Inset(2f) is ArenaBoundsSquare { HalfWidth: 18f } inner && !inner.Contains(c, c + new WDir(13.5f, 13.5f)) && inner.Contains(c, c + new WDir(12f, 12f)));
    t.True("an upright square is unchanged", new ArenaBoundsSquare(20f).Contour(c) is [var p0, _, var p2, _] && p0 == new WPos(c.X - 20f, c.Z - 20f) && p2 == new WPos(c.X + 20f, c.Z + 20f));
    t.Near("a circle by its radius", new ArenaBoundsCircle(24f).Inset(2f).Radius, 22f);
    var custom = new ArenaBoundsCustom([new Polygon(c, 24.5f, 32)], [new Rectangle(c + new WDir(0f, 10f), 2f, 2f)]);
    var shrunk = custom.Inset(2f);
    t.True("a custom floor's polygon shrinks about its centre",
        !shrunk.Contains(c, c + new WDir(0f, -23f)) && shrunk.Contains(c, c + new WDir(0f, -21.5f)) && custom.Contains(c, c + new WDir(0f, -23f)));
    t.True("and its obstacle stays where it was", !shrunk.Contains(c, c + new WDir(0f, 10f)));

    var ws = new WorldState(10_000_000, "test");
    ws.Execute(new WorldState.OpFrameStart(Frame(ws, 0), TimeSpan.Zero));
    ws.Execute(new ActorState.OpCreate(0x400000091, 0x1234, 0, "Boss", 0, ActorType.Enemy, new Vector4(238, 0, 352, 0), 2f, default, true, false, 0));
    var boss = ws.Actors.Find(0x400000091)!;
    var walled = new WalledModule(ws, boss) { Arena = new NullArena() };
    var built = new AIHints();
    walled.BuildAIHints(0, boss, built);
    var first = built.Bounds;
    walled.BuildAIHints(0, boss, built);
    t.True("the module's hints carry the inset floor, and the radar's is untouched",
        first is ArenaBoundsSquare { HalfWidth: 18f } && walled.Bounds is ArenaBoundsSquare { HalfWidth: 20f });
    t.True("the same inset object frame after frame, so the rasterised floor is kept", ReferenceEquals(first, built.Bounds));
    walled.Bounds = new ArenaBoundsCircle(25f);
    walled.BuildAIHints(0, boss, built);
    t.Near("a floor swapped mid-fight is inset too", built.Bounds.Radius, 23f);
    walled.Dispose();

    // Atlas Carbuncle, 2026-09-26, 166.6s: ten Topaz Ray circles (r4) go down, one over Saar at (+2.0, +16.6) from the
    // centre of the 20y square. The solve took the nearest clear cell, 0.3y inside the barrier.
    var now = DateTime.Now;
    var rays = new (float X, float Z)[] { (-15.0f, 9.0f), (-15.0f, -1.0f), (-5.0f, 5.0f), (15.5f, 15.5f), (-1.0f, -5.0f),
        (15.0f, -1.0f), (5.0f, 15.0f), (-14.5f, -15.5f), (1.0f, -15.0f), (-9.0f, 15.0f) };
    SafeSpot SolveTopaz(ArenaBounds floor)
    {
        var hints = new AIHints { Center = c, Bounds = floor, PlayerPosition = c + new WDir(2.0f, 16.6f) };
        foreach (var r in rays)
            hints.AddForbiddenZone(new AOEShapeCircle(4f), c + new WDir(r.X, r.Z), default, now.AddSeconds(3d));
        return ArenaPathfinder.Solve(hints, now, horizonSeconds: 5f, safetyMargin: 0.5f);
    }
    var bare = SolveTopaz(new ArenaBoundsSquare(20f));
    var kept = SolveTopaz(new ArenaBoundsSquare(20f).Inset(ModuleBase.OccultCrescentBarrierMargin));
    t.True($"Topaz Ray: the bare floor's answer hugs the barrier ({MathF.Abs(bare.Target.Z - c.Z):0.0}y out)", bare.Found && MathF.Abs(bare.Target.Z - c.Z) > 18.5f);
    t.True($"and with the margin it stays two yalms in ({MathF.Max(MathF.Abs(kept.Target.X - c.X), MathF.Abs(kept.Target.Z - c.Z)):0.0}y out)",
        kept.Found && MathF.Abs(kept.Target.X - c.X) <= 18f + 0.01f && MathF.Abs(kept.Target.Z - c.Z) <= 18f + 0.01f);
}

// ---------------------------------------------------------------------------
// 8. Mechanic component library (spread / stack / voidzone / gaze / knockback)
// ---------------------------------------------------------------------------
t.Section("Component library");
{
    var ws = new WorldState(10_000_000, "test");
    ws.Execute(new WorldState.OpFrameStart(Frame(ws, 0), TimeSpan.Zero));
    const ulong boss = 0x400000001, p1 = 0x100000001, p2 = 0x100000002, puddle = 0x400000050;
    ws.Execute(new ActorState.OpCreate(boss, 0x1234, 0, "Boss", 0, ActorType.Enemy, new Vector4(100, 0, 100, 0), 5f, default, true, false, 0));
    ws.Execute(new ActorState.OpCreate(p1, 0x2000, 0, "P1", 0, ActorType.Player, new Vector4(100, 0, 105, 0), 0.5f, default, true, true, 0));
    ws.Execute(new ActorState.OpCreate(p2, 0x2000, 0, "P2", 0, ActorType.Player, new Vector4(101, 0, 105, 0), 0.5f, default, true, true, 0));
    var module = new TestModule(ws, ws.Actors.Find(boss)!) { Arena = new NullArena() };
    var actorP1 = ws.Actors.Find(p1)!;
    var actorP2 = ws.Actors.Find(p2)!;

    // Line of sight: a boss self-casting reports no target location, so the safe zone must still radiate
    // from the boss. Computed from (0,0) instead, the shadows arrive as bands across the arena and point the
    // player at cover that is not there.
    {
        const ulong rock = 0x400000060;
        ws.Execute(new ActorState.OpCreate(rock, 0x3000, 0, "Rock", 0, ActorType.Enemy, new Vector4(100, 0, 110, 0), 2f, default, true, false, 0));
        var los = new TestLineOfSight(module, 600u, [ws.Actors.Find(rock)!]);
        // ActiveCaster reads the actor's live CastInfo, so the cast has to exist on the world, not just be
        // handed to the component. A self-cast carries no target location — that is the whole point here.
        var losCast = new ActorCastInfo { Action = ActionID.MakeSpell(600u), TargetID = boss, TotalTime = 5f };
        ws.Execute(new ActorState.OpCastInfo(boss, losCast));
        los.OnCastStarted(ws.Actors.Find(boss)!, losCast);
        t.True("line of sight radiates from the caster", los.Origin == new WPos(100f, 100f));

        // directly behind the rock, on the far side from the boss, is the one safe spot
        var behind = new WPos(100f, 118f);
        var exposed = new WPos(112f, 100f);
        var zone = los.Safezones.Count != 0 ? los.Safezones[0] : default;
        t.True("a safe zone was produced", los.Safezones.Count == 1);
        t.True("behind the rock is safe", !zone.Shape.Check(behind, zone.Origin, zone.Rotation));
        t.True("open ground is not", zone.Shape.Check(exposed, zone.Origin, zone.Rotation));
    }

    // Spread: cast targets P1; P2 stands 1y away (< 6y radius) -> both warned
    var spread = new Minerva.Components.SpreadFromCastTargets(module, 500u, 6f);
    spread.OnCastStarted(ws.Actors.Find(boss)!, new ActorCastInfo { Action = ActionID.MakeSpell(500u), TargetID = p1, TotalTime = 5f });
    t.True("spread registered a target", spread.IsSpreadTarget(actorP1));
    var sh = new ModuleComponent.TextHints();
    spread.AddHints(0, actorP2, sh);
    t.True("spread warns a nearby non-target", sh.Count > 0);
    spread.OnCastFinished(ws.Actors.Find(boss)!, new ActorCastInfo { Action = ActionID.MakeSpell(500u), TargetID = p1 });
    t.True("spread cleared on finish", !spread.IsSpreadTarget(actorP1));

    // Stack: cast targets P1; P2 is far -> told to stack
    ws.Execute(new ActorState.OpMove(p2, new Vector4(115, 0, 105, 0))); // far from P1
    var stack = new Minerva.Components.StackWithCastTargets(module, 501u, 6f);
    stack.OnCastStarted(ws.Actors.Find(boss)!, new ActorCastInfo { Action = ActionID.MakeSpell(501u), TargetID = p1, TotalTime = 5f });
    var st = new ModuleComponent.TextHints();
    stack.AddHints(0, ws.Actors.Find(p2)!, st);
    t.True("stack tells a far player to stack", st.Count > 0 && st[0].text == "Stack!");

    // The AI side of it: a stack on P1 pulls P2 in (everything outside P1's circle is forbidden) and sends P1
    // toward a clean teammate. Alexander 2026-09-06: eight toons ignored every Mega Holy because this hint
    // did not exist -- the port only kept players out of stacks they were barred from.
    ws.Execute(new PartyState.OpModify(0, new PartyState.Member(0xA1, p1)));
    ws.Execute(new PartyState.OpModify(1, new PartyState.Member(0xA2, p2)));
    var stackHints = new AIHints { Center = module.Center, Bounds = module.Bounds, PlayerPosition = actorP2.Position };
    stack.AddAIHints(1, actorP2, PartyRolesConfig.Assignment.Unassigned, stackHints);
    t.True("a stack on someone else forbids the ground outside it", stackHints.ForbiddenZones.Count == 1 && stackHints.InImminentDanger(new WPos(115f, 105f), DateTime.MaxValue));
    t.True("inside the stack circle is allowed", !stackHints.InImminentDanger(new WPos(101f, 105f), DateTime.MaxValue));
    var carrierHints = new AIHints { Center = module.Center, Bounds = module.Bounds, PlayerPosition = actorP1.Position };
    stack.AddAIHints(0, actorP1, PartyRolesConfig.Assignment.Unassigned, carrierHints);
    t.True("the carrier is sent toward a clean teammate", carrierHints.ForbiddenZones.Count == 1 && !carrierHints.InImminentDanger(new WPos(114f, 105f), DateTime.MaxValue) && carrierHints.InImminentDanger(new WPos(100f, 105f), DateTime.MaxValue));

    // Voidzone: a puddle actor exists -> forbidden zone + hint when standing in it
    ws.Execute(new ActorState.OpCreate(puddle, 0x9999, 0, "Puddle", 0, ActorType.Enemy, new Vector4(100, 0, 100, 0), 1f, default, true, false, 0));
    var voidzone = new Minerva.Components.Voidzone(module, 6f, 0x9999u);
    var vh = new AIHints { Center = module.Center, Bounds = module.Bounds };
    voidzone.AddAIHints(0, actorP1, PartyRolesConfig.Assignment.Unassigned, vh);
    t.Eq("voidzone contributes a forbidden zone", vh.ForbiddenZones.Count, 1);
    var vt = new ModuleComponent.TextHints();
    var inPuddle = new Actor(0x9, 9, 0, "X", 0, ActorType.Player, new Vector4(100, 0, 102, 0)); // 2y from puddle center
    voidzone.AddHints(0, inPuddle, vt);
    t.True("voidzone warns a player standing in it", vt.Count > 0);

    // a walking hazard (a Voidzone with a movement hint) forbids the lane ahead of it, not just the ground under it
    var walker = new Actor(0xC, 12, 0, "Head", 0, ActorType.Enemy, new Vector4(100, 0, 100, 0)); // rotation 0 = facing +Z
    var walking = new Minerva.Components.Voidzone(module, 2f, _ => new[] { walker }, 6f);
    var wh = new AIHints { Center = module.Center, Bounds = module.Bounds };
    walking.AddAIHints(0, actorP1, PartyRolesConfig.Assignment.Unassigned, wh);
    t.True("a walking hazard forbids four reaches ahead", wh.ForbiddenZones.Count == 4);
    t.True("the lane ahead of it is forbidden", wh.InImminentDanger(new WPos(100f, 104f), DateTime.MaxValue));
    t.True("behind it is not", !wh.InImminentDanger(new WPos(100f, 95f), DateTime.MaxValue));

    // Gaze: facing check
    var gaze = new Minerva.Components.Gaze(module, 502u);
    var facing = new Actor(0xA, 10, 0, "F", 0, ActorType.Player, new Vector4(100, 0, 110, 0)); // south of boss
    // rotation 0 = facing south (+Z); boss is north (-Z) -> facing AWAY from boss
    t.True("player facing away from source is safe", !Minerva.Components.Gaze.FacingToward(facing, new WPos(100, 100)));
    var facingBoss = new Actor(0xB, 11, 0, "F2", 0, ActorType.Player, new Vector4(100, 0, 110, MathF.PI)); // rotation pi = facing north
    t.True("player facing the source is flagged", Minerva.Components.Gaze.FacingToward(facingBoss, new WPos(100, 100)));

    // The tolerance is the game's own +/-45 degrees, not a front hemisphere. Testing dot > 0 called a
    // source 80 degrees off "looking at it" -- so the text said look away while this component's own
    // forbidden arc, which has always been 45, considered that facing perfectly fine.
    static Actor Turned(float deg) => new(0xD, 13, 0, "T", 0, ActorType.Player, new Vector4(100, 0, 110, deg * MathF.PI / 180f));
    var source = new WPos(100, 100); // due north of the player, so facing north (180 deg) looks straight at it
    t.True("30 degrees off the source still counts as looking at it", Minerva.Components.Gaze.FacingToward(Turned(150f), source));
    t.True("and 30 the other way", Minerva.Components.Gaze.FacingToward(Turned(210f), source));
    t.True("60 degrees off does not", !Minerva.Components.Gaze.FacingToward(Turned(120f), source));
    t.True("nor 60 the other way", !Minerva.Components.Gaze.FacingToward(Turned(240f), source));
    t.True("and side-on is clear", !Minerva.Components.Gaze.FacingToward(Turned(90f), source));

    // Knockback: predicted landing off the arena (AwayFromSource pushes east past the wall)
    var nearEdge = new Actor(0xC, 12, 0, "E", 0, ActorType.Player, new Vector4(115, 0, 100, 0)); // 15y east of center, arena half=20
    var landing = Minerva.Components.GenericKnockback.AwayFromSource(nearEdge.Position, new WPos(100, 100), 15f); // pushed to x=130 -> off (max 120)
    t.True("knockback predicts off-arena landing", !module.Bounds.Contains(module.Center, landing));

    // Concentric: inner circle then outer donut -> one dangerous ring at a time, centre-safe after advance
    var concentric = new Minerva.Components.ConcentricAOEs(module, [new AOEShapeCircle(5f), new AOEShapeDonut(5f, 10f)]);
    concentric.AddSequence(new WPos(100, 100));
    var ring1 = concentric.ActiveAOEs(0, actorP1);
    t.Eq("concentric shows one ring at a time", ring1.Length, 1);
    t.True("concentric inner ring hits the centre", ring1[0].Check(new WPos(100, 100)));
    concentric.AdvanceSequence(new WPos(100, 100));
    var ring2 = concentric.ActiveAOEs(0, actorP1);
    t.Eq("concentric advanced to the next ring", ring2.Length, 1);
    t.True("concentric outer donut leaves the centre safe", !ring2[0].Check(new WPos(100, 100)));
    concentric.AdvanceSequence(new WPos(100, 100));
    t.Eq("concentric clears after its last ring", concentric.ActiveAOEs(0, actorP1).Length, 0);

    // Exaflare: first cast spawns a marching line; a matching cast steps it forward
    ws.Execute(new ActorState.OpMove(boss, new Vector4(100, 0, 100, 0))); // face south (+Z)
    var exaBoss = ws.Actors.Find(boss)!;
    var exa = new Minerva.Components.SimpleExaflare(module, radius: 4f, aidFirst: 600u, aidRest: 601u, distance: 5f, timeToMove: 1d, explosionsLeft: 3, maxShown: 2);
    exa.OnCastStarted(exaBoss, new ActorCastInfo { Action = ActionID.MakeSpell(600u), TotalTime = 5f, Location = new Vector3(100, 0, 100) });
    t.True("exaflare spawned a marching line", exa.Active);
    var exaAoes = exa.ActiveAOEs(0, actorP1);
    t.True("exaflare draws the imminent explosion (plus preview)", exaAoes.Length >= 1);
    t.True("exaflare imminent explosion is risky", exaAoes[0].Risky);
    exa.OnCastFinished(exaBoss, new ActorCastInfo { Action = ActionID.MakeSpell(600u), Location = new Vector3(100, 0, 100) });
    t.True("exaflare still marching after one step", exa.Active);

    // LineStack: rectangle from boss through P1; off-line players must stack in, in-line players are clear.
    // No marker AID/icon => the resolve cast is its own telegraph (the legacy cast-driven path).
    var lsBoss = ws.Actors.Find(boss)!;
    var lineStack = new Minerva.Components.LineStack(module, aidMarker: default, 700u, range: 50f, halfWidth: 2f);
    lineStack.OnCastStarted(lsBoss, new ActorCastInfo { Action = ActionID.MakeSpell(700u), TargetID = p1, TotalTime = 5f });
    t.Eq("line stack registered a target", lineStack.ActiveBaits.Count, 1);
    var lsFar = new ModuleComponent.TextHints();
    var offLine = new Actor(0xD, 13, 0, "O", 0, ActorType.Player, new Vector4(115, 0, 100, 0)); // 15y to the side of the +Z line
    lineStack.AddHints(0, offLine, lsFar);
    t.True("line stack warns a player off the line", lsFar.Count > 0 && lsFar[0].risk);
    var lsOn = new ModuleComponent.TextHints();
    var onLine = new Actor(0xE, 14, 0, "N", 0, ActorType.Player, new Vector4(100, 0, 108, 0)); // on the line beyond P1
    lineStack.AddHints(0, onLine, lsOn);
    t.True("line stack clears a player standing in the line", lsOn.Count > 0 && !lsOn[0].risk);
    lineStack.OnCastFinished(lsBoss, new ActorCastInfo { Action = ActionID.MakeSpell(700u), TargetID = p1 });
    t.Eq("line stack clears when the resolve cast lands", lineStack.ActiveBaits.Count, 0);
    t.Eq("line stack counted the resolve", lineStack.NumCasts, 1);

    // Marker-cast path: a telegraph AID marks the target, the resolve AID clears it
    var marked = new Minerva.Components.LineStack(module, aidMarker: 701u, 702u, activationDelay: 5d, range: 50f, halfWidth: 2f);
    marked.OnCastStarted(lsBoss, new ActorCastInfo { Action = ActionID.MakeSpell(702u), TargetID = p1, TotalTime = 5f });
    t.Eq("marker-driven line stack ignores the resolve cast start", marked.ActiveBaits.Count, 0);
    marked.OnEventCast(lsBoss, new ActorCastEvent(ActionID.MakeSpell(701u), p1, default, default, 0));
    t.Eq("marker cast registers the stack", marked.ActiveBaits.Count, 1);
    marked.OnEventCast(lsBoss, new ActorCastEvent(ActionID.MakeSpell(702u), p1, default, default, 0));
    t.Eq("resolve cast clears the marked stack", marked.ActiveBaits.Count, 0);

    // Icon path + markerIsFinalTarget: false — resolves are counted off the queue instead of matched by target
    var iconStack = new Minerva.Components.LineStack(module, iconID: 42u, 703u, 5d, 50f, 2f, markerIsFinalTarget: false);
    iconStack.OnEventIcon(lsBoss, 42u, p1);
    t.Eq("icon registers the stack", iconStack.ActiveBaits.Count, 1);
    iconStack.OnEventCast(lsBoss, new ActorCastEvent(ActionID.MakeSpell(703u), 0xDEAD, default, default, 0)); // unrelated target
    t.Eq("counted resolve clears regardless of target", iconStack.ActiveBaits.Count, 0);

    // The AI side of a line stack: off the line is forbidden, on it is not; holding the marker sends you to a teammate.
    // Holminster's Philia, Saar 2026-10-05: Into the Light marked Alisaie's Avatar twice, Saar outside the line both times.
    var intoTheLight = new Minerva.Components.LineStack(module, aidMarker: 704u, 705u, activationDelay: 5d, range: 50f, halfWidth: 2f);
    intoTheLight.OnEventCast(lsBoss, new ActorCastEvent(ActionID.MakeSpell(704u), p1, default, default, 0));
    var lineHints = new AIHints { Center = module.Center, Bounds = module.Bounds, PlayerPosition = actorP2.Position };
    intoTheLight.AddAIHints(1, actorP2, PartyRolesConfig.Assignment.Unassigned, lineHints);
    t.True("a line stack on someone else forbids the ground off the line",
        lineHints.ForbiddenZones.Count == 1 && lineHints.InImminentDanger(new WPos(115f, 105f), DateTime.MaxValue));
    t.True("on the line is allowed", !lineHints.InImminentDanger(new WPos(100.5f, 110f), DateTime.MaxValue));
    var holderHints = new AIHints { Center = module.Center, Bounds = module.Bounds, PlayerPosition = actorP1.Position };
    intoTheLight.AddAIHints(0, actorP1, PartyRolesConfig.Assignment.Unassigned, holderHints);
    t.True("the marked one is sent to a teammate", holderHints.ForbiddenZones.Count == 1
        && !holderHints.InImminentDanger(actorP2.Position, DateTime.MaxValue) && holderHints.InImminentDanger(new WPos(100f, 120f), DateTime.MaxValue));

    // StayMove -> SpecialModes: a stand-still punisher must be machine-readable, not just a text hint,
    // so the auto-dodge holds position and rotation plugins can stop casting (Minerva.MustNotAct IPC).
    var stayMod = new TestModule(ws, ws.Actors.Find(boss)!) { Arena = new NullArena() };
    var stay = new StayMoveProbe(stayMod);
    var stayHints = new AIHints();
    var nowStay = ws.CurrentTime;
    stay.AddAIHints(0, actorP1, PartyRolesConfig.Assignment.Unassigned, stayHints);
    t.True("no special mode without a requirement", !stayHints.MustNotAct(nowStay) && !stayHints.MustNotMove(nowStay));

    stayHints.SpecialModes.Clear();
    stay.Set(0, Minerva.Components.StayMove.Requirement.Stay, nowStay);
    stay.AddAIHints(0, actorP1, PartyRolesConfig.Assignment.Unassigned, stayHints);
    t.Eq("Stay maps to the Pyretic special mode", stayHints.ActiveSpecialMode(nowStay), AIHints.SpecialMode.Pyretic);
    t.True("Stay forbids acting", stayHints.MustNotAct(nowStay));
    t.True("Stay forbids moving", stayHints.MustNotMove(nowStay));

    stayHints.SpecialModes.Clear();
    stay.Set(0, Minerva.Components.StayMove.Requirement.Stay2, nowStay);
    stay.AddAIHints(0, actorP1, PartyRolesConfig.Assignment.Unassigned, stayHints);
    t.True("Stay2 forbids moving but allows acting", stayHints.MustNotMove(nowStay) && !stayHints.MustNotAct(nowStay));

    stayHints.SpecialModes.Clear();
    stay.Set(0, Minerva.Components.StayMove.Requirement.Stay, nowStay.AddSeconds(5d));
    stay.AddAIHints(0, actorP1, PartyRolesConfig.Assignment.Unassigned, stayHints);
    t.True("a mode that has not activated yet is not in force", !stayHints.MustNotAct(nowStay));
    stayMod.Dispose();

    // ArenaChange: the bounds swap when a trigger actor spawns
    var shrinking = new TestModule(ws, ws.Actors.Find(boss)!) { Arena = new NullArena() };
    var arenaChange = new Minerva.Components.ArenaChange(shrinking, new ArenaBoundsCircle(10f), triggerOID: 0xDEAD);
    t.True("arena unchanged before the trigger", shrinking.Bounds.Radius > 15f);
    arenaChange.OnActorCreated(new Actor(0xF1, 0xDEAD, 0, "Wall", 0, ActorType.EventObj, new Vector4(0, 0, 0, 0)));
    t.True("arena change applied on trigger spawn", arenaChange.Applied);
    t.Near("arena bounds swapped to the new shape", shrinking.Bounds.Radius, 10f);
    shrinking.Dispose();

    // imminent-danger coloring: an AOE about to resolve is drawn brighter than a far-future one
    var now0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    var soon = new AOEInstance(new AOEShapeCircle(5f), new WPos(0, 0), default, now0.AddSeconds(1));
    var later = new AOEInstance(new AOEShapeCircle(5f), new WPos(0, 0), default, now0.AddSeconds(10));
    t.Eq("imminent AOE uses the bright colour", Minerva.Components.GenericAOEs.ColorFor(soon, now0), Colors.AOEImminent);
    t.Eq("far-future AOE uses the normal colour", Minerva.Components.GenericAOEs.ColorFor(later, now0), Colors.AOE);

    // ShapeHint -> real AOEShape (drives the no-compile draft preview)
    var coneShape = new Minerva.Generation.ShapeHint(Minerva.Generation.ShapeKind.Cone, Radius: 60f, HalfAngleDeg: 15f).ToShape();
    t.True("cone hint builds an AOEShapeCone", coneShape is AOEShapeCone { Radius: 60f });
    t.True("donut hint builds an AOEShapeDonut", new Minerva.Generation.ShapeHint(Minerva.Generation.ShapeKind.Donut, Radius: 40f, InnerRadius: 6f).ToShape() is AOEShapeDonut);
    t.True("unknown hint builds no shape", Minerva.Generation.ShapeHint.Unknown.ToShape() == null);

    module.Dispose();
}

// ---------------------------------------------------------------------------
// 9. Extractor: HP-gated phase boundary (boss disengages at an HP %, then returns)
// ---------------------------------------------------------------------------
t.Section("Extractor: HP-gated phase");
{
    var ws = new WorldState(10_000_000, "test");
    var fi = 0u;
    void Adv(float dt) => ws.Execute(new WorldState.OpFrameStart(Frame(ws, fi++, dt), TimeSpan.FromSeconds(dt)));
    const ulong boss = 0x400000301;
    var analysis = ReplayAnalysis.Attach(ws);

    Adv(0f);
    ws.Execute(new WorldState.OpZoneChange(1234, 826));
    ws.Execute(new ActorState.OpCreate(boss, 0x4190, 0, "Prime Punutiy", 0, ActorType.Enemy, new Vector4(35, 0, -95, 0), 8f, new ActorHPMP(1000, 1000, 0, 0, 0), false, false, 0));
    ws.Execute(new ActorState.OpTargetable(boss, true)); // phase 1

    void Cast(uint aid)
    {
        ws.Execute(new ActorState.OpCastInfo(boss, new ActorCastInfo { Action = ActionID.MakeSpell(aid), TargetID = boss, TotalTime = 5f }));
        ws.Execute(new ActorState.OpCastInfo(boss, null));
    }

    Cast(100u); Adv(1f);
    // boss drops to 50%, disengages (untargetable) for an intermission, then returns -> HP-gated phase
    ws.Execute(new ActorState.OpHPMP(boss, new ActorHPMP(500, 1000, 0, 0, 0)));
    ws.Execute(new ActorState.OpTargetable(boss, false)); Adv(2f);
    ws.Execute(new ActorState.OpTargetable(boss, true));  Adv(1f);
    Cast(101u); Adv(1f);

    var input = analysis.BuildGenerationInput();
    t.Eq("two phases detected via HP gate", input.Phases.Count, 2);
    t.Eq("phase 2 is HP-gated", input.Phases[1].Trigger, Minerva.Generation.PhaseTrigger.PrimaryHP);
    t.Near("HP gate captured at 50%", input.Phases[1].TriggerHP, 0.5f);

    var code = new Minerva.Generation.ModuleGenerator(new StubShapeResolver(), new StubNameResolver()).Generate(input).Code;
    t.True("HP gate -> TransitionOnPrimaryHP", code.Contains(".TransitionOnPrimaryHP(0.5f)"));
    t.True("still emits two named phases", code.Contains("this.Phase(\"P1\")") && code.Contains("this.Phase(\"P2\")"));
}

// ---------------------------------------------------------------------------
// 9b. Extractor: map-effect phase boundary (a one-shot arena change starts a phase)
// ---------------------------------------------------------------------------
t.Section("Extractor: map-effect phase");
{
    var ws = new WorldState(10_000_000, "test");
    var fi = 0u;
    void Adv(float dt) => ws.Execute(new WorldState.OpFrameStart(Frame(ws, fi++, dt), TimeSpan.FromSeconds(dt)));
    const ulong boss = 0x400000401;
    var analysis = ReplayAnalysis.Attach(ws);

    Adv(0f);
    ws.Execute(new WorldState.OpZoneChange(1234, 826));
    ws.Execute(new ActorState.OpCreate(boss, 0x4190, 0, "Prime Punutiy", 0, ActorType.Enemy, new Vector4(35, 0, -95, 0), 8f, new ActorHPMP(1000, 1000, 0, 0, 0), false, false, 0));
    ws.Execute(new ActorState.OpTargetable(boss, true)); // phase 1

    void Cast(uint aid)
    {
        ws.Execute(new ActorState.OpCastInfo(boss, new ActorCastInfo { Action = ActionID.MakeSpell(aid), TargetID = boss, TotalTime = 5f }));
        ws.Execute(new ActorState.OpCastInfo(boss, null));
    }

    Cast(100u); Adv(3f);
    // a recurring telegraph tile (index 9) toggles several times -> NOT a phase boundary
    ws.Execute(new WorldState.OpMapEffect(9, 1)); Adv(1f);
    ws.Execute(new WorldState.OpMapEffect(9, 0)); Adv(1f);
    ws.Execute(new WorldState.OpMapEffect(9, 1)); Adv(2f);
    // a one-shot arena change mid-fight (index 5, state 3) -> phase boundary
    ws.Execute(new WorldState.OpMapEffect(5, 3)); Adv(1f);
    Cast(101u); Adv(1f);

    var input = analysis.BuildGenerationInput();
    t.Eq("map effect adds a second phase", input.Phases.Count, 2);
    t.Eq("recurring tile did not add phases", input.Phases[1].Trigger, Minerva.Generation.PhaseTrigger.MapEffect);
    t.Eq("captured the map-effect index", input.Phases[1].TriggerMapIndex, (byte)5);
    t.Eq("captured the map-effect state", input.Phases[1].TriggerMapState, 3u);

    var code = new Minerva.Generation.ModuleGenerator(new StubShapeResolver(), new StubNameResolver()).Generate(input).Code;
    t.True("map-effect gate -> TransitionOnMapEffect", code.Contains(".TransitionOnMapEffect((byte)5, 3u)"));
}

// ---------------------------------------------------------------------------
// 9c. Extractor: boss = biggest casting enemy (not the spammy add) + tether-driven AOEs
// ---------------------------------------------------------------------------
t.Section("Extractor: boss detection + tether AOEs");
{
    var ws = new WorldState(10_000_000, "test");
    var fi = 0u;
    void Adv(float dt) => ws.Execute(new WorldState.OpFrameStart(Frame(ws, fi++, dt), TimeSpan.FromSeconds(dt)));
    const ulong bossBig = 0x400000701, addSmall = 0x400000702;
    var analysis = ReplayAnalysis.Attach(ws);

    Adv(0f);
    ws.Execute(new WorldState.OpZoneChange(1234, 1018));
    ws.Execute(new ActorState.OpCreate(bossBig, 0x46E1, 0, "Boss", 0, ActorType.Enemy, new Vector4(0, 0, 0, 0), 5f, default, true, false, 0)); // big hitbox
    ws.Execute(new ActorState.OpCreate(addSmall, 0x46E2, 1, "Add", 0, ActorType.Enemy, new Vector4(0, 0, 0, 0), 2f, default, true, false, 0)); // small hitbox

    void Cast(ulong c, uint aid)
    {
        ws.Execute(new ActorState.OpCastInfo(c, new ActorCastInfo { Action = ActionID.MakeSpell(aid), TargetID = c, TotalTime = 3f }));
        ws.Execute(new ActorState.OpCastInfo(c, null));
    }

    Cast(bossBig, 200u); Adv(1f);                     // the boss casts once
    for (var i = 0; i < 6; i++) { Cast(addSmall, 201u); Adv(0.5f); } // the add spams six casts

    t.Eq("boss = biggest casting enemy, not the spammy add", analysis.BuildGenerationInput().BossOID, 0x46E1u);

    // TetherAOEs component: a tether drops an AOE on the target; the matching cast clears it
    var mod = new TestModule(ws, ws.Actors.Find(bossBig)!) { Arena = new NullArena() };
    var tether = new Minerva.Components.TetherAOEs(mod, 303u, 500u, new AOEShapeCircle(16f));
    ws.Execute(new ActorState.OpTether(addSmall, new ActorTetherInfo(303, bossBig))); // add tethered to the boss (target)
    var addSmallActor = ws.Actors.Find(addSmall)!;
    tether.OnTethered(addSmallActor, in addSmallActor.Tether);
    t.Eq("tether drops an AOE on the target", tether.ActiveAOEs(0, ws.Actors.Find(addSmall)!).Length, 1);
    tether.OnCastFinished(ws.Actors.Find(bossBig)!, new ActorCastInfo { Action = ActionID.MakeSpell(500u) });
    t.Eq("the target's cast clears the tether AOE", tether.ActiveAOEs(0, ws.Actors.Find(addSmall)!).Length, 0);
    mod.Dispose();
}

// ---------------------------------------------------------------------------
// 9c-bis. Components: CastCounter + SimpleAOEGroups (BMR-ported AOE family)
// ---------------------------------------------------------------------------
t.Section("Components: CastCounter + SimpleAOEGroups");
{
    var ws = new WorldState(10_000_000, "test");
    ws.Execute(new WorldState.OpFrameStart(Frame(ws, 0, 0f), TimeSpan.Zero));
    const ulong boss = 0x400000801, helper = 0x400000802;
    ws.Execute(new ActorState.OpCreate(boss, 0x1000, 0, "Boss", 0, ActorType.Enemy, new Vector4(0, 0, 0, 0), 5f, default, true, false, 0));
    ws.Execute(new ActorState.OpCreate(helper, 0x1001, 1, "Helper", 0, ActorType.Helper, new Vector4(10, 0, 10, 0), 0.5f, default, true, false, 0));
    var bossActor = ws.Actors.Find(boss)!;
    var helperActor = ws.Actors.Find(helper)!;
    var mod = new TestModule(ws, bossActor) { Arena = new NullArena() };

    ActorCastInfo MkCast(uint aid) => new() { Action = ActionID.MakeSpell(aid), TargetID = boss, TotalTime = 3f, Location = new Vector3(10, 0, 10) };

    // SimpleAOEGroups: two different action ids share one 6y circle; each caster is a distinct actor
    var grp = new Minerva.Components.SimpleAOEGroups(mod, [700u, 701u], 6f);
    grp.OnCastStarted(bossActor, MkCast(700u));
    grp.OnCastStarted(helperActor, MkCast(701u));
    t.Eq("group tracks both watched actions", grp.ActiveAOEs(0, bossActor).Length, 2);
    grp.OnCastStarted(bossActor, MkCast(999u)); // unwatched
    t.Eq("group ignores an unwatched action", grp.ActiveAOEs(0, bossActor).Length, 2);
    grp.OnCastFinished(bossActor, MkCast(700u));
    t.Eq("finishing one caster's cast clears one AOE", grp.ActiveAOEs(0, bossActor).Length, 1);

    // CastCounter only tallies resolved casts of its watched action
    var cc = new Minerva.Components.CastCounter(mod, 700u);
    cc.OnEventCast(bossActor, new ActorCastEvent(ActionID.MakeSpell(700u), boss, default, default, 0));
    cc.OnEventCast(bossActor, new ActorCastEvent(ActionID.MakeSpell(701u), boss, default, default, 0));
    t.Eq("cast counter counts only its watched action", cc.NumCasts, 1);

    // CastTowers: a cast spawns a soak tower; a forbidden soaker gets a forbidden zone + GTFO hint
    var towers = new Minerva.Components.CastTowers(mod, 800u, 4f);
    towers.OnCastStarted(helperActor, new ActorCastInfo { Action = ActionID.MakeSpell(800u), TargetID = helper, TotalTime = 5f, Location = new Vector3(10, 0, 10) });
    t.Eq("cast spawns a tower", towers.Towers.Count, 1);
    towers.Towers[0] = towers.Towers[0] with { ForbiddenSoakers = BitMask.Build(0) }; // player in slot 0 is forbidden
    var inTower = new Actor(0xD, 13, 0, "T", 0, ActorType.Player, new Vector4(10, 0, 10, 0)); // standing in the tower
    var th = new ModuleComponent.TextHints();
    towers.AddHints(0, inTower, th);
    t.True("forbidden soaker told to GTFO from tower", th.Exists(h => h.text.Contains("GTFO from tower")));
    var thints = new AIHints { Center = mod.Center, Bounds = mod.Bounds };
    towers.AddAIHints(0, inTower, PartyRolesConfig.Assignment.Unassigned, thints);
    t.Eq("forbidden tower becomes a forbidden zone", thints.ForbiddenZones.Count, 1);
    towers.OnCastFinished(helperActor, new ActorCastInfo { Action = ActionID.MakeSpell(800u) });
    t.Eq("finishing the cast clears the tower", towers.Towers.Count, 0);

    // BaitAwayCast: a cast marks its target as the baiter; a non-target standing in the AOE is warned
    var bait = new Minerva.Components.BaitAwayCast(mod, 810u, new AOEShapeCircle(5f), centerAtTarget: true);
    bait.OnCastStarted(bossActor, new ActorCastInfo { Action = ActionID.MakeSpell(810u), TargetID = helper, TotalTime = 5f });
    t.True("cast marks its target as a baiter", bait.IsBaitTarget(helperActor));
    var nearBaiter = new Actor(0xE, 14, 0, "N", 0, ActorType.Player, new Vector4(11, 0, 10, 0)); // 1y from the baiter (< 5y)
    var bh = new ModuleComponent.TextHints();
    bait.AddHints(0, nearBaiter, bh);
    t.True("a non-target clipped by the bait is warned", bh.Exists(h => h.text.Contains("GTFO from baited aoe")));
    bait.OnCastFinished(bossActor, new ActorCastInfo { Action = ActionID.MakeSpell(810u), TargetID = helper });
    t.Eq("finishing the cast clears the bait", bait.CurrentBaits.Count, 0);

    // RaidwideCastDelay: a visual cast arms a delayed raidwide cue; the AOE event disarms it
    var rw = new Minerva.Components.RaidwideCastDelay(mod, 820u, 821u, 3d, "Raidwide incoming");
    rw.OnCastStarted(bossActor, new ActorCastInfo { Action = ActionID.MakeSpell(820u), TargetID = boss, TotalTime = 2f });
    var gh = new ModuleComponent.GlobalHints();
    rw.AddGlobalHints(gh);
    t.True("armed raidwide shows a global hint", gh.Contains("Raidwide incoming"));
    rw.OnEventCast(bossActor, new ActorCastEvent(ActionID.MakeSpell(821u), boss, default, default, 0));
    var gh2 = new ModuleComponent.GlobalHints();
    rw.AddGlobalHints(gh2);
    t.True("resolved raidwide clears the hint", gh2.Count == 0);

    // GenericRotatingAOE: a rotating cone sequence shows the imminent cast and steps rotation on advance
    var rot = new Minerva.Components.GenericRotatingAOE(mod);
    rot.Sequences.Add(new Minerva.Components.GenericRotatingAOE.Sequence(new AOEShapeCone(20f, 45f.Degrees()), new WPos(0, 0), 0f.Degrees(), 90f.Degrees(), ws.CurrentTime, 2d, 3, 2));
    rot.Update();
    t.True("rotating sequence shows at least the imminent AOE", rot.ActiveAOEs(0, bossActor).Length >= 1);
    rot.AdvanceSequence(0, ws.CurrentTime);
    t.Eq("advancing the sequence steps rotation by the increment", rot.Sequences[0].Rotation.Rad, 90f.Degrees().Rad);

    // CastGaze: a cast spawns an eye; a player facing it is told to look away
    var gaze = new Minerva.Components.CastGaze(mod, 830u);
    gaze.OnCastStarted(bossActor, new ActorCastInfo { Action = ActionID.MakeSpell(830u), TargetID = boss, TotalTime = 4f, Location = new Vector3(0, 0, 10) });
    var facingEye = new Actor(0xF, 15, 0, "F", 0, ActorType.Player, new Vector4(0, 0, 0, 0)); // at origin, facing +Z (south=0) toward the eye at z=10
    var gzh = new ModuleComponent.TextHints();
    gaze.AddHints(0, facingEye, gzh);
    t.True("a player facing the gaze is warned", gzh.Exists(h => h.text.Contains("Turn away")));

    // CastSharedTankbuster: a cast marks a shared buster on its target
    var stb = new Minerva.Components.CastSharedTankbuster(mod, 840u, 6f);
    stb.OnCastStarted(bossActor, new ActorCastInfo { Action = ActionID.MakeSpell(840u), TargetID = helper, TotalTime = 5f });
    t.True("shared tankbuster is active after the cast", stb.Active);
    var stbh = new ModuleComponent.TextHints();
    stb.AddHints(0, helperActor, stbh);
    t.True("shared tankbuster warns its target to stack", stbh.Exists(h => h.text.Contains("Shared tankbuster")));
    stb.OnCastFinished(bossActor, new ActorCastInfo { Action = ActionID.MakeSpell(840u), TargetID = helper });
    t.True("shared tankbuster clears when the cast finishes", !stb.Active);

    // VoidzoneAtCastTarget: predicts an AOE at the cast target until the voidzone actor is present
    var vz = new Minerva.Components.VoidzoneAtCastTarget(mod, 6f, 850u, _ => System.Array.Empty<Actor>());
    vz.OnCastStarted(helperActor, new ActorCastInfo { Action = ActionID.MakeSpell(850u), TargetID = boss, TotalTime = 4f, Location = new Vector3(5, 0, 5) });
    t.Eq("voidzone predicts one AOE from the active cast", vz.ActiveAOEs(0, bossActor).Length, 1);
    vz.OnCastFinished(helperActor, new ActorCastInfo { Action = ActionID.MakeSpell(850u) });
    t.Eq("voidzone prediction clears when the cast finishes (no source actor yet)", vz.ActiveAOEs(0, bossActor).Length, 0);
    mod.Dispose();
}

// ---------------------------------------------------------------------------
// 9c-ter. Phase 3: custom mesh shapes + arenas (BMR-ported ArenaBoundsCustom / AOEShapeCustom)
// ---------------------------------------------------------------------------
t.Section("Extractor: cone angles from omen paths");
{
    // Real Omen.Path samples from the Action sheet. The filename carries the TOTAL angle; AOEShapeCone
    // wants the half-angle, so each of these must come back halved.
    t.Near("gl_fan120 is a 60-degree half-cone", Minerva.Generation.OmenPath.ConeHalfAngleDeg("gl_fan120_1bf") ?? -1f, 60f);
    t.Near("gl_fan060 is a 30-degree half-cone", Minerva.Generation.OmenPath.ConeHalfAngleDeg("gl_fan060_1bf") ?? -1f, 30f);
    t.Near("er_gl_fan090 resolves through the prefix", Minerva.Generation.OmenPath.ConeHalfAngleDeg("er_gl_fan090_1bf") ?? -1f, 45f);
    t.Near("m0070_fan180 is a half-room cleave", Minerva.Generation.OmenPath.ConeHalfAngleDeg("m0070_fan180_0h") ?? -1f, 90f);
    t.Near("gl_fan270 handles reflex angles", Minerva.Generation.OmenPath.ConeHalfAngleDeg("gl_fan270_1005af") ?? -1f, 135f);
    t.Near("a bare two-digit angle still resolves", Minerva.Generation.OmenPath.ConeHalfAngleDeg("x6r2_b3_fan54_01k1") ?? -1f, 27f);

    // fan01/fan02 are bespoke omen sequence numbers, not angles — a 0.5-degree cone would be nonsense
    t.True("fan01 is an index, not an angle", Minerva.Generation.OmenPath.ConeHalfAngleDeg("m0532om_fan01x") == null);
    t.True("a circle omen names no angle", Minerva.Generation.OmenPath.ConeHalfAngleDeg("general_1bf") == null);
    t.True("an empty path resolves to nothing", Minerva.Generation.OmenPath.ConeHalfAngleDeg("") == null);
    t.True("a null path resolves to nothing", Minerva.Generation.OmenPath.ConeHalfAngleDeg(null) == null);
}

t.Section("Module enemy tracking");
{
    // Modules capture these lists once, in a readonly field, following BMR's idiom. A snapshot therefore
    // freezes at activation: anything spawning later never appears. On Treno that left four of thirteen
    // boulders casting no line-of-sight shadow, so they looked like cover the radar refused to mark safe.
    var ws = new WorldState(10_000_000, "test");
    ws.Execute(new WorldState.OpFrameStart(Frame(ws, 0), TimeSpan.Zero));
    const ulong boss = 0x400000001, rock1 = 0x400000010, rock2 = 0x400000011;
    ws.Execute(new ActorState.OpCreate(boss, 0x1234, 0, "Boss", 0, ActorType.Enemy, new Vector4(0, 0, 0, 0), 5f, default, true, false, 0));
    ws.Execute(new ActorState.OpCreate(rock1, 0x5001, 0, "Rock", 0, ActorType.Enemy, new Vector4(10, 0, 0, 0), 2f, default, true, false, 0));
    var mod = new TestModule(ws, ws.Actors.Find(boss)!) { Arena = new NullArena() };

    var rocks = mod.Enemies([0x5001u, 0x5002u]); // captured now, as a module would
    t.Eq("captures what already exists", rocks.Count, 1);

    ws.Execute(new ActorState.OpCreate(rock2, 0x5002, 0, "Rock", 0, ActorType.Enemy, new Vector4(-10, 0, 0, 0), 2f, default, true, false, 0));
    t.Eq("a later spawn joins the captured list", rocks.Count, 2);

    ws.Execute(new ActorState.OpDestroy(rock1));
    t.Eq("a destroyed actor leaves it", rocks.Count, 1);

    t.True("the same OID set hands back the same list", ReferenceEquals(mod.Enemies([0x5002u, 0x5001u]), rocks));
    t.Eq("an unrelated OID tracks separately", mod.Enemies([0x9999u]).Count, 0);
}

t.Section("Encounter teardown");
{
    // A killed boss lingers as a corpse, so "destroyed" never fires promptly. Without a death check the
    // module keeps running over a finished fight and its components keep painting stale AOEs.
    var ws = new WorldState(10_000_000, "test");
    ws.Execute(new WorldState.OpFrameStart(Frame(ws, 0), TimeSpan.Zero));
    ws.Execute(new WorldState.OpZoneChange(1, 999));
    const ulong boss = 0x400000001;
    ws.Execute(new ActorState.OpCreate(boss, 0xABCDu, 0, "Boss", 0, ActorType.Enemy, new Vector4(0, 0, 0, 0), 5f, default, true, false, 0));

    var reg = ModuleRegistry.Build(typeof(ValidateProbeModule).Assembly);
    var info = reg.ForCFC(999u)[0];
    t.True("the probe module ends on primary death", info.Attr.PrimaryActorDeathEndsEncounter);

    var actor = ws.Actors.Find(boss)!;
    t.True("a live boss is not a finished encounter", !actor.IsDead && !actor.IsDestroyed);
    ws.Execute(new ActorState.OpDead(boss, true));
    t.True("a dead boss is still present, not destroyed", actor.IsDead && !actor.IsDestroyed);
}

// A module that says when its fight ends runs until then, not until its first actor dies (Hope on the Waves, 2026-09-28).
t.Section("A module runs until its own end");
{
    t.True("a module with no end of its own ends when its boss despawns", ModuleLifetime.Ended(false, false, hasOwnEnd: false, primaryDestroyed: true, primaryDeathEndsIt: false));
    t.True("or dies, where that ends the encounter", ModuleLifetime.Ended(false, false, hasOwnEnd: false, primaryDestroyed: false, primaryDeathEndsIt: true));
    t.True("one with its own end outlives its boss", !ModuleLifetime.Ended(false, false, hasOwnEnd: true, primaryDestroyed: true, primaryDeathEndsIt: true));
    t.True("until that end comes", ModuleLifetime.Ended(finished: true, false, hasOwnEnd: true, primaryDestroyed: false, primaryDeathEndsIt: false));
    t.True("and leaving the duty ends any module", ModuleLifetime.Ended(false, leftDuty: true, hasOwnEnd: true, primaryDestroyed: false, primaryDeathEndsIt: false));
    t.True("running past its boss, it gives way to another", ModuleLifetime.MayGiveWay(hasOwnEnd: true, primaryDead: true, primaryDestroyed: false));
    t.True("but not while its boss lives", !ModuleLifetime.MayGiveWay(hasOwnEnd: true, primaryDead: false, primaryDestroyed: false));

    // Eureka shows a spawned notorious monster to the whole zone (Lesath, 2026-12-08: loaded from over 1000y away)
    var lesathAt = new WPos(-440f, -515f);
    t.True("a notorious monster across the zone does not load its module",
        !ModuleLifetime.InReach(ModuleGroup.EurekaNM, lesathAt, new WPos(660f, -105f), ModuleLifetime.ReachYalms));
    t.True("within a hundred yalms it does",
        ModuleLifetime.InReach(ModuleGroup.EurekaNM, lesathAt, new WPos(-440f, -416f), ModuleLifetime.ReachYalms));
    t.True("loaded, it is kept a little past that",
        ModuleLifetime.InReach(ModuleGroup.EurekaNM, lesathAt, new WPos(-440f, -400f), ModuleLifetime.LetGoYalms)
        && !ModuleLifetime.InReach(ModuleGroup.EurekaNM, lesathAt, new WPos(-440f, -400f), ModuleLifetime.ReachYalms));
    t.True("and dropped beyond", !ModuleLifetime.InReach(ModuleGroup.EurekaNM, lesathAt, new WPos(-440f, -390f), ModuleLifetime.LetGoYalms));
    t.True("with no player to measure from it does not load", !ModuleLifetime.InReach(ModuleGroup.EurekaNM, lesathAt, null, ModuleLifetime.ReachYalms));
    t.True("a duty's boss loads from anywhere, as before",
        ModuleLifetime.InReach(ModuleGroup.CFC, lesathAt, new WPos(660f, -105f), ModuleLifetime.ReachYalms)
        && ModuleLifetime.InReach(ModuleGroup.CFC, lesathAt, null, ModuleLifetime.ReachYalms));

    var ws = new WorldState(10_000_000, "test");
    ws.Execute(new WorldState.OpFrameStart(Frame(ws, 0), TimeSpan.Zero));
    ws.Execute(new ActorState.OpCreate(0x4000000A1, 0xA1u, 0, "Centurion", 0, ActorType.Enemy, new Vector4(0, 0, 0, 0), 1.5f, default, true, false, 0));
    var owned = new EndsOnFlagModule(ws, ws.Actors.Find(0x4000000A1)!) { Arena = new NullArena() };
    owned.BuildStates();
    t.True("the last phase's end condition is seen", owned.HasOwnEnd);
    owned.Update();
    t.True("and it has not ended while the condition is false", !owned.Finished);
    EndsOnFlagModuleStates.Over = true;
    owned.Update();
    t.True("it finishes when the condition holds", owned.Finished);
    EndsOnFlagModuleStates.Over = false;
    owned.Dispose();

    var plain = new TestModule(ws, ws.Actors.Find(0x4000000A1)!) { Arena = new NullArena() };
    plain.BuildStates();
    t.True("a module with no end condition has no end of its own", !plain.HasOwnEnd);
    plain.Dispose();
}

// A module's own AI hints (CalculateModuleAIHints) reach the hints: 262 ported overrides rank targets, and nothing
// called them until 2026-09-28 (His Forgotten Home: "need to kill adds first").
t.Section("A module's own AI hints are applied");
{
    var ws = new WorldState(10_000_000, "test");
    ws.Execute(new WorldState.OpFrameStart(Frame(ws, 0), TimeSpan.Zero));
    ws.Execute(new ActorState.OpCreate(0x4000000B1, 0xB1u, 0, "Captain", 0, ActorType.Enemy, new Vector4(0, 0, 0, 0), 1.5f, default, true, false, 0));
    ws.Execute(new ActorState.OpCreate(0x4000000B2, 0xB2u, 1, "Softshell", 0, ActorType.Enemy, new Vector4(5, 0, 0, 0), 1.6f, default, true, false, 0));
    ws.Execute(new ActorState.OpCombat(0x4000000B1, true));
    ws.Execute(new ActorState.OpCombat(0x4000000B2, true));
    var captain = ws.Actors.Find(0x4000000B1)!;
    var ranked = new AddsFirstModule(ws, captain) { Arena = new NullArena() };
    ranked.BuildStates();
    var hints = new AIHints();
    ranked.BuildAIHints(0, captain, hints);
    t.True("the module's own ranking reaches the hints", hints.PotentialTargets.Any(e => e.Actor.OID == 0xB2u && e.Priority == 2));
    ranked.Dispose();

    var broken = new ThrowingHintsModule(ws, captain) { Arena = new NullArena() };
    broken.BuildStates();
    var hints2 = new AIHints();
    var threw = false;
    try { broken.BuildAIHints(0, captain, hints2); broken.BuildAIHints(0, captain, hints2); }
    catch (Exception) { threw = true; }
    t.True("a module whose own hints throw does not take the tick down", !threw);
    t.Eq("and is only asked once", ThrowingHintsModule.Calls, 1);
    broken.Dispose();
}

// Trust and Duty Support NPCs are the party when the game's party list is empty, as BossmodReborn seats them (the Burn,
// 2026-09-28: nothing party-aware saw Yugiri, Y'shtola or Alisaie).
t.Section("NPC party members are seated");
{
    var empty = new PartyState.Member[PartyState.MaxSlots];
    empty[0] = new PartyState.Member(0, 0x10);
    var seats = PartyState.SeatNpcMembers(empty, [0xA1ul, 0xA2ul, 0xA3ul]);
    t.True("new NPC members take the free slots in order", seats[0] == 0xA1ul && seats[1] == 0xA2ul && seats[2] == 0xA3ul && seats[3] == 0ul);

    var seated = (PartyState.Member[])empty.Clone();
    seated[1] = new PartyState.Member(0, 0xA1);
    seated[2] = new PartyState.Member(0, 0xA2);
    seated[3] = new PartyState.Member(0, 0xA3);
    var after = PartyState.SeatNpcMembers(seated, [0xA3ul, 0xA1ul]);
    t.True("a seated member keeps its slot and one that has gone frees it", after[0] == 0xA1ul && after[1] == 0ul && after[2] == 0xA3ul);
    var refill = PartyState.SeatNpcMembers(seated, [0xA1ul, 0xA3ul, 0xA4ul]);
    t.True("a newcomer takes the freed slot", refill[0] == 0xA1ul && refill[1] == 0xA4ul && refill[2] == 0xA3ul);

    var many = new List<ulong>();
    for (var i = 0; i < 10; ++i)
        many.Add(0xB0ul + (ulong)i);
    t.Eq("no more than the seven free slots are filled", PartyState.SeatNpcMembers(empty, many).Count(id => id != 0), PartyState.MaxSlots - 1);
}

// The baiter of a cone or line keeps it off the rest of the party (the Mist Dragon's Frost Breath, the Burn, 2026-09-28).
t.Section("A cone bait is kept off the party");
{
    var ws = new WorldState(10_000_000, "test");
    ws.Execute(new WorldState.OpFrameStart(Frame(ws, 0), TimeSpan.Zero));
    ws.Execute(new ActorState.OpCreate(0x4000000C1, 0xC1u, 0, "Dragon", 0, ActorType.Enemy, new Vector4(0, 0, 0, 0), 3f, default, true, false, 0));
    ws.Execute(new ActorState.OpCreate(0x100000C2, 0u, 1, "Tank", 0, ActorType.Player, new Vector4(0, 0, 10, 0), 0.5f, default, true, false, 0));
    ws.Execute(new ActorState.OpCreate(0x4000000C3, 0xC3u, 2, "Yugiri", 0, ActorType.Buddy, new Vector4(5, 0, 9, 0), 0.5f, default, true, true, 0));
    ws.Execute(new ActorState.OpCreate(0x4000000C4, 0xC4u, 3, "Fallen", 0, ActorType.Buddy, new Vector4(0, 0, -10, 0), 0.5f, default, true, true, 0));
    ws.Execute(new PartyState.OpModify(0, new PartyState.Member(0, 0x100000C2)));
    ws.Execute(new PartyState.OpModify(1, new PartyState.Member(0, 0x4000000C3)));
    ws.Execute(new PartyState.OpModify(2, new PartyState.Member(0, 0x4000000C4)));
    var dragon = ws.Actors.Find(0x4000000C1)!;
    var tank = ws.Actors.Find(0x100000C2)!;
    ws.Execute(new ActorState.OpDead(0x4000000C4, true));
    var mod = new TestModule(ws, dragon) { Arena = new NullArena() };
    var breath = new Minerva.Components.GenericBaitAway(mod);
    breath.CurrentBaits.Add(new(dragon, tank, new AOEShapeCone(21f, 60f.Degrees()), ws.FutureTime(4d)));
    var h = new AIHints();
    breath.AddAIHints(0, tank, PartyRolesConfig.Assignment.Unassigned, h);
    bool Forbidden(float x, float z) => h.ForbiddenZones.Any(f => f.ShapeDistance.Contains(new WPos(x, z)));
    t.True("where the cone would take the NPC in, the baiter may not stand", Forbidden(0, 10));
    t.True("well round the boss from the NPC it may", !Forbidden(-10, 3));
    t.True("a dead member's direction is left open", !Forbidden(0, -10));
    t.Eq("one direction is forbidden per living member", h.ForbiddenZones.Count, 1);

    var line = new Minerva.Components.GenericBaitAway(mod);
    line.CurrentBaits.Add(new(dragon, tank, new AOEShapeRect(40f, 3f), ws.FutureTime(6d)));
    var hl = new AIHints();
    line.AddAIHints(0, tank, PartyRolesConfig.Assignment.Unassigned, hl);
    t.True("a line bait keeps the NPC out of its width", hl.ForbiddenZones.Any(f => f.ShapeDistance.Contains(new WPos(10f, 18f))));
    t.True("but not more than its width", !hl.ForbiddenZones.Any(f => f.ShapeDistance.Contains(new WPos(0f, 10f))));

    var other = new Minerva.Components.GenericBaitAway(mod);
    var yugiri = ws.Actors.Find(0x4000000C3)!;
    other.CurrentBaits.Add(new(dragon, yugiri, new AOEShapeCone(21f, 60f.Degrees()), ws.FutureTime(4d)));
    var ho = new AIHints();
    other.AddAIHints(0, tank, PartyRolesConfig.Assignment.Unassigned, ho);
    t.True("someone else's cone is still avoided as before", ho.ForbiddenZones.Count == 1 && ho.ForbiddenZones[0].ShapeDistance.Contains(new WPos(5f, 9f)));
    mod.Dispose();
}

// A bait that a pet shares is kept off the player's own pet too, where the component asks for it. Under Snarl's Cover a
// Crucible familiar takes both its own hit and the beastmaster's, so a Thunderbolt carried through it lands on it twice
// (Daedalus research, 2026-10-26). Other players' pets and components that do not ask are left alone.
t.Section("A shared bait is kept off the player's own pet");
{
    var ws = new WorldState(10_000_000, "test");
    ws.Execute(new WorldState.OpFrameStart(Frame(ws, 0), TimeSpan.Zero));
    const ulong boss = 0x4000000D1, me = 0x100000D2, pet = 0x4000000D3, rando = 0x100000D4, randoPet = 0x4000000D5;
    ws.Execute(new ActorState.OpCreate(boss, 0xD1u, 0, "Guttler", 0, ActorType.Enemy, new Vector4(0, 0, 0, 0), 3f, default, true, false, 0));
    ws.Execute(new ActorState.OpCreate(me, 0u, 1, "Me", 0, ActorType.Player, new Vector4(0, 0, -10, 0), 0.5f, default, true, true, 0));
    ws.Execute(new ActorState.OpCreate(pet, 0xD3u, 2, "Familiar", 0, ActorType.Pet, new Vector4(0, 0, 4, 0), 1f, default, true, true, me));
    ws.Execute(new ActorState.OpCreate(rando, 0u, 3, "Rando", 0, ActorType.Player, new Vector4(30, 0, 30, 0), 0.5f, default, true, true, 0));
    ws.Execute(new ActorState.OpCreate(randoPet, 0xD3u, 4, "Rando Familiar", 0, ActorType.Pet, new Vector4(-6, 0, 0, 0), 1f, default, true, true, rando));
    ws.Execute(new PartyState.OpModify(0, new PartyState.Member(0, me)));
    var guttler = ws.Actors.Find(boss)!;
    var player = ws.Actors.Find(me)!;
    var mod = new TestModule(ws, guttler) { Arena = new NullArena() };

    var shared = new TestPetBait(mod);
    shared.CurrentBaits.Add(new(guttler, player, new AOEShapeRect(50f, 3f), ws.FutureTime(5d)));
    var h = new AIHints();
    shared.AddAIHints(0, player, PartyRolesConfig.Assignment.Unassigned, h);
    bool Forbidden(AIHints hints, float x, float z) => hints.ForbiddenZones.Any(f => f.ShapeDistance.Contains(new WPos(x, z)));
    t.True("the line may not be carried through the familiar", Forbidden(h, 0, 10));
    t.True("well round the boss from it, it may", !Forbidden(h, 10, 0));
    t.True("another player's pet is not ours to protect", !Forbidden(h, -10, 0));

    var plain = new Minerva.Components.GenericBaitAway(mod);
    plain.CurrentBaits.Add(new(guttler, player, new AOEShapeRect(50f, 3f), ws.FutureTime(5d)));
    var hp = new AIHints();
    plain.AddAIHints(0, player, PartyRolesConfig.Assignment.Unassigned, hp);
    t.True("a bait that does not ask leaves the pet out of it", !Forbidden(hp, 0, 10));

    ws.Execute(new ActorState.OpDead(pet, true));
    var hd = new AIHints();
    shared.AddAIHints(0, player, PartyRolesConfig.Assignment.Unassigned, hd);
    t.True("a dead familiar is not steered round", !Forbidden(hd, 0, 10));
    mod.Dispose();
}

// A chasing AOE steps 3.5 yalms toward its target each second, so the chased player has to stay a step and a radius
// from where it last landed. The zone BossmodReborn draws for them was pushed back along their facing, which keeps them
// ahead only while they keep running; Minerva's dodge stops once it is safe, and facing away it parked 7 yalms from the
// last puddle while the next one, landing 3.5 closer, reached 10. Zu's Airy Pursuit, 2026-10-31: three hits and a death.
t.Section("A chasing AOE never catches a player the dodge moves");
{
    var ws = new WorldState(10_000_000, "test");
    ws.Execute(new WorldState.OpFrameStart(Frame(ws, 0), TimeSpan.Zero));
    const ulong boss = 0x4000000F1, me = 0x100000F2;
    ws.Execute(new ActorState.OpCreate(boss, 0xF1u, 0, "Zu", 0, ActorType.Enemy, new Vector4(100, 0, 100, 0), 3f, default, true, false, 0));
    ws.Execute(new ActorState.OpCreate(me, 0u, 1, "Me", 0, ActorType.Player, new Vector4(100, 0, 104, 0), 0.5f, default, true, true, 0));
    ws.Execute(new PartyState.OpModify(0, new PartyState.Member(0, me)));
    var mod = new TestModule(ws, ws.Actors.Find(boss)!) { Arena = new NullArena() };
    var chase = new Minerva.Components.StandardChasingAOEs(mod, 6f, 1u, 2u, 3.5f, 1d, 6);
    var player = ws.Actors.Find(me)!;
    chase.Chasers.Add(new(new AOEShapeCircle(6f), player, player.Position, 0f, 7, ws.FutureTime(3d), 1d));
    int hits = 0, steps = 0;
    uint frame = 1;
    for (var i = 0; i < 150 && chase.Chasers.Count > 0; ++i)
    {
        ws.Execute(new WorldState.OpFrameStart(Frame(ws, frame++, 0.1f), TimeSpan.Zero));
        var c = chase.Chasers[0];
        if (ws.CurrentTime >= c.NextActivation)
        {
            var lands = c.PredictedPosition();
            if ((player.Position - lands).Length() <= 6f + player.HitboxRadius)
                ++hits;
            ++steps;
            chase.Advance(lands, 3.5f, ws.CurrentTime);
            continue;
        }
        var h = new AIHints { Center = mod.Center, Bounds = mod.Bounds, PlayerPosition = player.Position };
        chase.AddAIHints(0, player, PartyRolesConfig.Assignment.Unassigned, h);
        var spot = ArenaPathfinder.Solve(h, ws.CurrentTime, horizonSeconds: 5f, safetyMargin: 1f, moveSpeed: ArenaPathfinder.DefaultMoveSpeed, clearanceLead: 1f);
        if (spot.NeedToMove)
        {
            var d = spot.Steer - player.Position;
            var len = d.Length();
            if (len > 0.01f)
            {
                var np = player.Position + d / len * MathF.Min(len, 0.6f);
                ws.Execute(new ActorState.OpMove(me, new Vector4(np.X, 0, np.Z, Angle.FromDirection(d).Rad)));
            }
        }
    }
    t.True($"seven explosions land, none on the player (hit {hits} of {steps})", steps == 7 && hits == 0);
    mod.Dispose();
}

// Divine Favor (Forgiven Treachery, Pilgrim's Traverse floor 30): eight explosions of radius 4, each 3.5 yalms toward the
// target every 0.6s, which is running speed. Kept clear of the next explosion only, the chased toon cleared the first
// puddle, stood still until the next landed, and was caught by the second and every one after: Korha twice and Saar once,
// 2026-11-21. With a lead it is kept clear of every explosion still to come, so it runs from the first cast and stops
// only where the chaser can no longer reach. The hit is judged on where the player was 0.3s earlier, as the server does.
t.Section("A chaser at running speed never catches a player who keeps a lead");
{
    foreach (var (sx, sz, name) in new[] { (-310.0f, -302.7f, "west platform"), (-295.5f, -284.4f, "ring"), (-300.5f, -287.5f, "bridge") })
    {
        var ws = new WorldState(10_000_000, "test");
        var t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        uint frame = 0;
        ws.Execute(new WorldState.OpFrameStart(new FrameState(t0, 0, frame++, 0f, 0f, 1f), TimeSpan.Zero));
        const ulong boss = 0x4000000F1, me = 0x100000F2;
        ws.Execute(new ActorState.OpCreate(boss, 0x4609u, 0, "Forgiven Treachery", 0, ActorType.Enemy, new Vector4(-300, 0, -300, 0), 14f, default, true, false, 0));
        ws.Execute(new ActorState.OpCreate(me, 0u, 1, "Me", 0, ActorType.Player, new Vector4(sx, 0, sz, 0), 0.5f, default, true, true, 0));
        ws.Execute(new PartyState.OpModify(0, new PartyState.Member(0, me)));
        var floor = TreacheryFloor();
        var mod = new FloorModule(ws, ws.Actors.Find(boss)!, floor.Center, floor) { Arena = new NullArena() };
        var chase = new Minerva.Components.StandardChasingAOEs(mod, 4f, 1u, 2u, 3.5f, 0.6d, 8) { LeadSteps = 8 };
        var player = ws.Actors.Find(me)!;
        chase.Chasers.Add(new(new AOEShapeCircle(4f), player, player.Position, 0f, 8, ws.FutureTime(2.7d), 0.6d));
        double[] gaps = [0.72, 0.5, 0.62, 0.57, 0.64, 0.60, 0.56];   // as recorded
        var landing = 0;
        var next = t0.AddSeconds(2.7);
        var history = new List<(DateTime At, WPos Pos)>();
        var hits = 0;
        var stoppedEarly = false;
        var midChase = float.MaxValue;
        var now = t0;
        WPos? steer = null;   // a solve acts a frame later
        for (var i = 0; i < 400 && chase.Chasers.Count > 0; ++i)
        {
            now = now.AddSeconds(0.05);
            ws.Execute(new WorldState.OpFrameStart(new FrameState(now, 0, frame++, 0.05f, 0.05f, 1f), TimeSpan.Zero));
            history.Add((now, player.Position));
            if (now >= next)
            {
                var lands = chase.Chasers[0].PredictedPosition();
                var seen = history.LastOrDefault(h => h.At <= now.AddSeconds(-0.3), history[0]).Pos;
                var gap = (seen - lands).Length();
                if (gap <= 4f)
                    ++hits;
                if (landing is >= 1 and <= 5)
                    midChase = MathF.Min(midChase, gap);
                chase.Advance(lands, 3.5f, now);
                next = landing < gaps.Length ? now.AddSeconds(gaps[landing]) : DateTime.MaxValue;
                ++landing;
            }
            if (steer is { } to)
            {
                var d = to - player.Position;
                var len = d.Length();
                if (len > 0.01f)
                {
                    var np = player.Position + (d / len * MathF.Min(len, 0.3f));
                    ws.Execute(new ActorState.OpMove(me, new Vector4(np.X, 0, np.Z, Angle.FromDirection(d).Rad)));
                }
            }
            if (chase.Chasers.Count == 0)
                break;
            var h2 = new AIHints { Center = mod.Center, Bounds = mod.Bounds, PlayerPosition = player.Position };
            chase.AddAIHints(0, player, PartyRolesConfig.Assignment.Unassigned, h2);
            var spot = ArenaPathfinder.Solve(h2, now, horizonSeconds: 5f, safetyMargin: 1f, moveSpeed: ArenaPathfinder.DefaultMoveSpeed, clearanceLead: 2f);
            steer = spot.NeedToMove ? spot.Steer : null;
            if (!spot.NeedToMove && landing < 4)
                stoppedEarly = true;
        }
        t.True($"from the {name}: eight explosions, none on the player (hit {hits} of {landing})", landing == 8 && hits == 0);
        t.True($"from the {name}: it runs until the fourth explosion has landed without a stop", !stoppedEarly);
        t.True($"from the {name}: the chaser stays well behind while it comes ({midChase:0.0}y at the closest)", midChase >= 8f);
        mod.Dispose();
    }
}

// The grid knows the floor at cell centres. Where a round platform meets a ring, two neighbouring centres are both floor
// with the notch between them, and a search that steps cell to cell walked through it. Forgiven Treachery, 2026-11-21:
// Saar's way off the west platform ran through that notch; he stood pressed into the corner for 6.6s and took the cone he
// was leaving, and Korha did the same at the east platform. Every leg of every route is walked here in twentieths of a
// yalm. What is left is a leg grazing a corner between the quarter-yalm samples of the straight-line test.
t.Section("A route does not step between two floor cells across the floor's edge");
{
    var floor = TreacheryFloor();
    var starts = new List<WPos> { new(-312.25f, -303.57f), new(-287.94f, -308.12f) };   // where Saar and Korha stood
    for (var x = -330f; x <= -270f; x += 6f)
        for (var z = -330f; z <= -270f; z += 6f)
            if (floor.Contains(floor.Center, new WPos(x + 0.37f, z + 0.21f)))
                starts.Add(new WPos(x + 0.37f, z + 0.21f));
    var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    var routes = 0;
    var worst = 0f;
    foreach (var s in starts)
    {
        var h = new AIHints { Center = floor.Center, Bounds = floor, PlayerPosition = s };
        var grid = new RouteGrid(h, now.AddSeconds(7), s, 1f, 1f, now.AddSeconds(2), ArenaPathfinder.DefaultMoveSpeed, now);
        for (var gz = 0; gz < grid.Height; ++gz)
        {
            for (var gx = 0; gx < grid.Width; ++gx)
            {
                if (grid.Outside(gx, gz) || grid.CostAt(gx, gz) is float.MaxValue or float.PositiveInfinity)
                    continue;
                var to = grid.Center(gx, gz);
                if ((to - s).Length() < 1.5f)
                    continue;
                ++routes;
                var from = s;
                foreach (var corner in grid.Route(s, to))
                {
                    var leg = corner - from;
                    var n = Math.Max(1, (int)MathF.Ceiling(leg.Length() / 0.05f));
                    var run = 0f;
                    for (var i = 1; i <= n; ++i)
                    {
                        run = floor.Contains(floor.Center, from + (leg * ((float)i / n))) ? 0f : run + (leg.Length() / n);
                        worst = MathF.Max(worst, run);
                    }
                    from = corner;
                }
            }
        }
    }
    t.True($"{routes} routes from {starts.Count} spots: no leg is off the floor for more than 0.3y (worst {worst:0.00}y)", routes > 5000 && worst <= 0.3f);
    t.True("the floor has such steps to refuse", floor.BrokenSteps != null);
    var square = new ArenaBoundsSquare(20f);
    square.CopyOutsideMask(new WPos(100f, 100f), new WPos(79f, 79f), 1f, 43, 43, new bool[43 * 43]);
    t.True("a square floor has none", square.BrokenSteps == null);
}

// A custom floor is answered two ways: Contains tests its pieces, and the combined polygon is what the radar masks zones
// with and what a pulled-in floor is built from. They disagreed on 15 of the 468 ported custom floors (2026-11-21). A
// ring's outline is its outer circle, so as a polygon it was a disc: Forgiven Treachery's floor had no hole and the
// radar painted zones across the middle. Pieces whose outlines go round opposite ways cancelled where they overlapped.
// A round shape's outline ends where it began, and that edge of no length came back as a piece of no area or threw in
// the boundary index. BossmodReborn's third array, the islands put back after the holes are cut, was dropped.
t.Section("A custom floor's polygon is the floor its pieces make");
{
    static (int Agree, int Total) Compare(ArenaBoundsCustom floor)
    {
        var c = floor.Center;
        var poly = floor.Polygon;
        poly.InitPolygonIndex();
        int agree = 0, total = 0;
        for (var x = -floor.Extent - 2f; x <= floor.Extent + 2f; x += 0.5f)
        {
            for (var z = -floor.Extent - 2f; z <= floor.Extent + 2f; z += 0.5f)
            {
                var at = c + new WDir(x + 0.13f, z + 0.07f);
                ++total;
                if (floor.Contains(c, at) == poly.Contains(at - c))
                    ++agree;
            }
        }
        return (agree, total);
    }

    // Forgiven Treachery as BossmodReborn writes it, less the hitbox flag: a walkway, two platforms, two bridges
    var ring = new ArenaBoundsCustom([new DonutV(new WPos(-300f, -300f), 14f, 19f, 128), new Polygon(new(-283.51849f, -300f), 7.5f, 64),
        new Polygon(new(-316.48102f, -300f), 7.5f, 64), new Rectangle(new(-300f, -281.5f), 5f, 9.5f), new Rectangle(new(-300f, -318.5f), 5f, 9.5f)]);
    t.True($"a walkway with platforms and bridges is one piece with one hole ({ring.Polygon.Parts.Count} piece(s), {ring.Polygon.Parts[0].HoleStarts.Count} hole(s))",
        ring.Polygon.Parts.Count == 1 && ring.Polygon.Parts[0].HoleStarts.Count == 1);
    var (agree, total) = Compare(ring);
    t.True($"its polygon and its pieces agree ({agree} of {total} points)", agree >= total * 0.995f);

    // a rectangle across a circle, which go round opposite ways as written
    var crossed = new ArenaBoundsCustom([new Circle(new WPos(100f, 100f), 10f), new Rectangle(new WPos(100f, 100f), 15f, 2f)]);
    (agree, total) = Compare(crossed);
    t.True($"a rectangle laid across a circle does not cut a hole in it ({agree} of {total} points agree, {crossed.Polygon.Parts.Count} piece(s))",
        agree >= total * 0.995f && crossed.Polygon.Parts.Count == 1);

    // a flat-topped hexagon: an edge a rounding step tall along the top of the outline
    var hexagon = new ArenaBoundsCustom([new Polygon(new WPos(100f, 100f), 10.7f, 6, 30f.Degrees())]);
    (agree, total) = Compare(hexagon);
    t.True($"a flat-topped hexagon is indexed without throwing ({agree} of {total} points agree)", agree >= total * 0.995f);
    t.True("a circle is one piece, with no sliver where its outline closes", new ArenaBoundsCustom([new Circle(new WPos(100f, 100f), 22f)]).Polygon.Parts.Count == 1);

    // an island put back in the middle of a hole
    var island = new ArenaBoundsCustom([new Circle(new WPos(100f, 100f), 20f)], [new Circle(new WPos(100f, 100f), 10f)], [new Circle(new WPos(100f, 100f), 4f)]);
    t.True("an island put back in a hole is floor", island.Contains(island.Center, new WPos(100f, 100f)) && island.Contains(island.Center, new WPos(102f, 101f)));
    t.True("the hole round it is not", !island.Contains(island.Center, new WPos(107f, 100f)));
    t.True("and the floor outside the hole is", island.Contains(island.Center, new WPos(115f, 100f)));
    (agree, total) = Compare(island);
    t.True($"the polygon has the island too ({agree} of {total} points agree)", agree >= total * 0.995f);

    // pulled in, the outline moves and the hole in the middle stays where it is
    var inset = (ArenaBoundsCustom)ring.Inset(1f);
    t.True("pulled in a yalm, the middle of the walkway is still floor", inset.Contains(inset.Center, new WPos(-300f + 11.5f, -300f + 11.5f)));
    t.True("the hole is not", !inset.Contains(inset.Center, new WPos(-300f, -300f)) && !inset.Contains(inset.Center, new WPos(-304.2f, -304.2f)));
    t.True("the walkway's outer yalm is not", !inset.Contains(inset.Center, new WPos(-300f + 13.1f, -300f + 13.1f)));
    t.True("and its inner edge has not moved", inset.Contains(inset.Center, new WPos(-300f + 10.0f, -300f + 10.0f)));
}

// BossmodReborn's hitbox flags were taken and ignored, so a floor drawn to the walls was half a yalm wider than a
// character's centre can go. Forgiven Treachery, 2026-11-21: walkway out to 19 as written, every recorded position
// within 18.54; platforms 7.5 as written, 7.03 recorded; bridges out to 28, 27.6 recorded. As BossmodReborn does it,
// every edge moves, holes included, and the corners are rounded. That walkway's inner edge is the one number the
// recording disagrees with (BossmodReborn's 14 becomes 14.5 and the toons stand at 14.0), so the module writes 13.5.
t.Section("The hitbox flags move every edge of a custom floor half a yalm");
{
    var floor = TreacheryFloor();
    var c = floor.Center;
    var k = MathF.Sqrt(0.5f);
    bool Ring(float r) => floor.Contains(c, new WPos(-300f + (r * k), -300f + (r * k)));
    t.True("the walkway's outer edge is at 18.5", Ring(18.3f) && !Ring(18.7f));
    t.True("its inner edge, written at 13.5, is at 14", Ring(14.2f) && !Ring(13.8f));
    t.True("a platform reaches 7 from its centre", floor.Contains(c, new WPos(-316.48f - 6.8f, -300f)) && !floor.Contains(c, new WPos(-316.48f - 7.2f, -300f)));
    t.True("on its side toward the boss too, inside the walkway", floor.Contains(c, new WPos(-316.48f + 6.8f, -300f)) && !floor.Contains(c, new WPos(-316.48f + 7.2f, -300f)));
    t.True("a bridge is 4.5 wide either side", floor.Contains(c, new WPos(-300f + 4.3f, -275f)) && !floor.Contains(c, new WPos(-300f + 4.7f, -275f)));
    t.True("and ends at 27.5", floor.Contains(c, new WPos(-300f, -300f + 27.3f)) && !floor.Contains(c, new WPos(-300f, -300f + 27.7f)));
    t.True("the hole in the middle is still a hole", !floor.Contains(c, new WPos(-300f, -300f)) && !floor.Contains(c, new WPos(-304.2f, -304.2f)));
    t.True("it is one outline with one hole", floor.UnionShapes.Length == 1 && floor.DifferenceShapes.Length == 1);

    var pitted = new ArenaBoundsCustom([new Rectangle(new WPos(100f, 100f), 10f, 10f)], [new Circle(new WPos(100f, 100f), 3f)], AdjustForHitboxInwards: true);
    t.True("inwards, a square of 10 reaches 9.5", pitted.Contains(pitted.Center, new WPos(109.3f, 100f)) && !pitted.Contains(pitted.Center, new WPos(109.7f, 100f)));
    t.True("and a hole of 3 in it widens to 3.5", !pitted.Contains(pitted.Center, new WPos(103.3f, 100f)) && pitted.Contains(pitted.Center, new WPos(103.7f, 100f)));

    var grown = new ArenaBoundsCustom([new Rectangle(new WPos(100f, 100f), 10f, 10f)], [new Circle(new WPos(100f, 100f), 3f)], AdjustForHitboxOutwards: true);
    t.True("outwards, it reaches 10.5", grown.Contains(grown.Center, new WPos(110.3f, 100f)) && !grown.Contains(grown.Center, new WPos(110.7f, 100f)));
    t.True("and the grid is asked for that far", grown.Extent >= 10.5f);
    t.True("and the hole closes to 2.5", !grown.Contains(grown.Center, new WPos(102.3f, 100f)) && grown.Contains(grown.Center, new WPos(102.7f, 100f)));

    // a floor in two rings, one inside the other's hole: the inner one is an island
    var nested = new ArenaBoundsCustom([new Circle(new WPos(100f, 100f), 20f)], [new Donut(new WPos(100f, 100f), 8f, 12f)], AdjustForHitboxInwards: true);
    t.True("a piece of floor inside a hole is kept", nested.Contains(nested.Center, new WPos(100f, 100f)) && nested.Contains(nested.Center, new WPos(107.3f, 100f)));
    t.True("the gap round it is half a yalm wider each side", !nested.Contains(nested.Center, new WPos(107.7f, 100f)) && !nested.Contains(nested.Center, new WPos(112.3f, 100f)) && nested.Contains(nested.Center, new WPos(112.7f, 100f)));

    var plain = new ArenaBoundsCustom([new Rectangle(new WPos(100f, 100f), 10f, 10f)]);
    t.True("with neither flag the floor is as written", plain.Contains(plain.Center, new WPos(109.9f, 100f)) && !plain.Contains(plain.Center, new WPos(110.1f, 100f)) && plain.UnionShapes[0] is Rectangle);
}

// BossmodReborn says "stand inside this" by handing an AOE its shape's inverted distance, and reads every AOE by the
// distance it carries. Minerva read the shape, so such a zone forbade the very ground it marked safe. Ogbunabali
// (Pilgrim's Traverse floor 50), 2026-11-22: for the two seconds before Biting Wind the quicksand that stops the push
// was forbidden and the rocks were not; every toon was on a rock for all seven winds recorded and was thrown.
t.Section("An AOE that carries its own distance is forbidden by it");
{
    var circle = new AOEShapeCircle(5f);
    var o = new WPos(100f, 100f);
    var plain = new AIHints { Center = o, Bounds = new ArenaBoundsCircle(30f) };
    plain.AddForbiddenZone(new AOEInstance(circle, o));
    t.True("a plain AOE forbids its shape", !plain.IsPositionSafe(new WPos(102f, 100f)) && plain.IsPositionSafe(new WPos(108f, 100f)));
    var inside = new AIHints { Center = o, Bounds = new ArenaBoundsCircle(30f) };
    inside.AddForbiddenZone(new AOEInstance(circle, o, shapeDistance: circle.InvertedDistance(o, default)));
    t.True("one handed its inverted distance forbids everything but its shape", inside.IsPositionSafe(new WPos(102f, 100f)) && !inside.IsPositionSafe(new WPos(108f, 100f)));
}

// A cleave swung at the player is kept off the player's own pet, where the component asks for it. Guttler swings at the
// beastmaster about half the time, and the familiar standing beside it was cleaved too (the user, 2026-10-31).
t.Section("A cleave at the player is kept off the player's own pet");
{
    var ws = new WorldState(10_000_000, "test");
    ws.Execute(new WorldState.OpFrameStart(Frame(ws, 0), TimeSpan.Zero));
    const ulong boss = 0x4000000E1, me = 0x100000E2, pet = 0x4000000E3, rando = 0x100000E4, randoPet = 0x4000000E5;
    ws.Execute(new ActorState.OpCreate(boss, 0xE1u, 0, "Guttler", 0, ActorType.Enemy, new Vector4(0, 0, 0, 0), 3f, default, true, false, 0));
    ws.Execute(new ActorState.OpCreate(me, 0u, 1, "Me", 0, ActorType.Player, new Vector4(0, 0, -5, 0), 0.5f, default, true, true, 0));
    ws.Execute(new ActorState.OpCreate(pet, 0xE3u, 2, "Familiar", 0, ActorType.Pet, new Vector4(1, 0, -5, 0), 1f, default, true, true, me));
    ws.Execute(new ActorState.OpCreate(rando, 0u, 3, "Rando", 0, ActorType.Player, new Vector4(30, 0, 30, 0), 0.5f, default, true, true, 0));
    ws.Execute(new ActorState.OpCreate(randoPet, 0xE3u, 4, "Rando Familiar", 0, ActorType.Pet, new Vector4(5, 0, 0, 0), 1f, default, true, true, rando));
    ws.Execute(new PartyState.OpModify(0, new PartyState.Member(0, me)));
    ws.Execute(new ActorState.OpTarget(boss, me));
    var guttler = ws.Actors.Find(boss)!;
    var player = ws.Actors.Find(me)!;
    var mod = new TestModule(ws, guttler) { Arena = new NullArena() };
    bool Forbidden(AIHints hints, float x, float z) => hints.ForbiddenZones.Any(f => f.ShapeDistance.Contains(new WPos(x, z)));

    var cleave = new TestPetCleave(mod);
    var h = new AIHints();
    cleave.AddAIHints(0, player, PartyRolesConfig.Assignment.Unassigned, h);
    t.True("the swing may not be aimed through the familiar", Forbidden(h, 0, -5));
    t.True("off its side, it may", !Forbidden(h, -5, 0));
    t.True("another player's pet is not ours to protect", !Forbidden(h, 8, 0));

    var plain = new Minerva.Components.Cleave(mod, 49714u, new AOEShapeCone(9f, 55f.Degrees()));
    var hp = new AIHints();
    plain.AddAIHints(0, player, PartyRolesConfig.Assignment.Unassigned, hp);
    t.True("a cleave that does not ask leaves the pet out of it", !Forbidden(hp, 0, -5));

    ws.Execute(new ActorState.OpMove(pet, new Vector4(0.5f, 0, -0.5f, 0)));
    var hc = new AIHints();
    cleave.AddAIHints(0, player, PartyRolesConfig.Assignment.Unassigned, hc);
    t.True("a familiar over the boss's centre is in every swing, so it steers nothing", !Forbidden(hc, 0, -5) && !Forbidden(hc, 5, 0));

    // the familiar's 1-yalm hitbox 4 yalms out widens the 55-degree swing by 14.5 degrees on each side
    ws.Execute(new ActorState.OpMove(pet, new Vector4(0, 0, -4, 0)));
    var hw = new AIHints();
    cleave.AddAIHints(0, player, PartyRolesConfig.Assignment.Unassigned, hw);
    var off62 = 62f * MathF.PI / 180f;
    var off80 = 80f * MathF.PI / 180f;
    t.True("62 degrees off the familiar still clips its hitbox", Forbidden(hw, 5 * MathF.Sin(off62), -5 * MathF.Cos(off62)));
    t.True("80 degrees off clears it", !Forbidden(hw, 5 * MathF.Sin(off80), -5 * MathF.Cos(off80)));
    ws.Execute(new ActorState.OpMove(pet, new Vector4(1, 0, -5, 0)));

    ws.Execute(new ActorState.OpTarget(boss, pet));
    var hpet = new AIHints();
    cleave.AddAIHints(0, player, PartyRolesConfig.Assignment.Unassigned, hpet);
    t.True("when the familiar holds the boss, the player stays out of the swing at it", Forbidden(hpet, 0, -5));
    t.True("and may stand off its side", !Forbidden(hpet, -5, 0));

    // a cleave that gives way stands down while another component's zone is timed to land (Ymir's Tsunami, replayed)
    var yielding = new TestYieldingCleave(mod);
    var hm = new AIHints();
    hm.AddForbiddenZone(new AOEShapeCircle(3f), new WPos(15, 15), default, ws.FutureTime(4d));
    yielding.AddAIHints(0, player, PartyRolesConfig.Assignment.Unassigned, hm);
    t.True("with a mechanic due, the cleave adds nothing", hm.ForbiddenZones.Count == 1 && !Forbidden(hm, 0, -5));
    var ho = new AIHints();
    ho.AddForbiddenZone(new AOEShapeCircle(3f), new WPos(15, 15), default, ws.CurrentTime.AddSeconds(-0.2d));
    yielding.AddAIHints(0, player, PartyRolesConfig.Assignment.Unassigned, ho);
    t.True("nor while one is overdue: the bar has ended, the hit has not landed (Gyrocleave)", ho.ForbiddenZones.Count == 1);
    var hq = new AIHints();
    hq.AddForbiddenZone(new AOEShapeCircle(3f), new WPos(15, 15));
    hq.AddForbiddenZone(new SDInvertedCircle(new WPos(15, -15), 2f), DateTime.MaxValue);
    yielding.AddAIHints(0, player, PartyRolesConfig.Assignment.Unassigned, hq);
    t.True("scenery and a spot to stand on are not mechanics: it still steers", Forbidden(hq, 0, -5));
    var hw2 = new AIHints { PlayerPosition = player.Position };
    hw2.AddForbiddenZone(new SDInvertedCircle(new WPos(15, -15), 2f));
    yielding.AddAIHints(0, player, PartyRolesConfig.Assignment.Unassigned, hw2);
    t.True("on the way to a spot it must reach (an untimed zone holds it), the cleave adds nothing", hw2.ForbiddenZones.Count == 1);
    mod.Dispose();
}

// BossmodReborn's GetActor(uint) finds an actor by OID; ported modules call it 132 times. Minerva only had the
// instance-id overload, so each call found nothing (2026-09-29).
t.Section("GetActor finds an actor by OID");
{
    var ws = new WorldState(10_000_000, "test");
    ws.Execute(new WorldState.OpFrameStart(Frame(ws, 0), TimeSpan.Zero));
    ws.Execute(new ActorState.OpCreate(0x4000000D1, 0xD1u, 0, "Boss", 0, ActorType.Enemy, new Vector4(0, 0, 0, 0), 1f, default, true, false, 0));
    ws.Execute(new ActorState.OpCreate(0x4000000D2, 0x24A2u, 1, "Daidukul", 0, ActorType.Enemy, new Vector4(5, 0, 0, 0), 0.5f, default, true, false, 0));
    var mod = new TestModule(ws, ws.Actors.Find(0x4000000D1)!) { Arena = new NullArena() };
    t.True("an OID finds the actor of that OID", mod.GetActor(0x24A2u)?.InstanceID == 0x4000000D2);
    t.True("an absent OID finds nothing", mod.GetActor(0x9999u) == null);
    t.True("an instance id still finds by instance id", mod.GetActor(0x4000000D2ul)?.OID == 0x24A2u);
    mod.Dispose();
}

// A quest battle's kit rotation decides what the character you play presses; Minerva publishes the role-play actions
// and the rotation plugin presses them (the user, 2026-09-29: "full kits for all the solo fights").
t.Section("Role-play kit rotations");
{
    var ws = new WorldState(10_000_000, "test");
    ws.Execute(new WorldState.OpFrameStart(Frame(ws, 0), TimeSpan.Zero));
    ws.Execute(new ActorState.OpCreate(0x4000000E1, 0xE1u, 0, "Magnai", 0, ActorType.Enemy, new Vector4(0, 0, 10, 0), 1f, default, true, false, 0));
    ws.Execute(new ActorState.OpCreate(0x4000000E2, 0xE2u, 1, "Staff", 0, ActorType.Enemy, new Vector4(0, 0, 20, 0), 1f, default, true, false, 0));
    ws.Execute(new ActorState.OpCreate(0x4000000E3, 0xE3u, 2, "Near", 0, ActorType.Enemy, new Vector4(0, 0, 3, 0), 1f, default, true, false, 0));
    ws.Execute(new ActorState.OpCreate(0x100000E4, 0u, 3, "Yshtola", 0, ActorType.Player, new Vector4(0, 0, 0, 0), 0.5f, default, true, false, 0));
    foreach (var id in new ulong[] { 0x4000000E1, 0x4000000E2, 0x4000000E3 })
        ws.Execute(new ActorState.OpCombat(id, true));
    var magnai = ws.Actors.Find(0x4000000E1)!;
    var pc = ws.Actors.Find(0x100000E4)!;
    var mod = new KitModule(ws, magnai) { Arena = new NullArena() };
    mod.BuildStates();
    var h = new AIHints();
    mod.BuildAIHints(0, pc, h);
    var asked = Minerva.QuestBattle.RoleplayRequests.From(h.ActionsToExecute);
    t.True("the rotation aims at the highest priority, not the nearest", asked.Any(a => a.ActionId == (uint)Roleplay.AID.StoneIVSeventhDawn && a.TargetId == 0x4000000E2));
    t.True("and makes it the forced target", h.ForcedTarget?.InstanceID == 0x4000000E2);
    t.True("a heal it asked for first comes first", asked.Length > 0 && asked[0].ActionId == (uint)Roleplay.AID.CureIISeventhDawn);
    t.True("the module-and-world constructor is used", KitRotation.Built == 1);
    t.True("Arm's Length on the same queue is not a role-play action, so it is not published",
        h.ActionsToExecute.Entries.Any(e => e.action.ID == ActionDefinitions.Armslength.ID) && asked.All(a => a.ActionId != ActionDefinitions.Armslength.ID));
    var q = new ActionQueue();
    q.Push(ActionID.MakeSpell(Roleplay.AID.StoneIVSeventhDawn), pc, 3000f);
    q.Push(ActionID.MakeSpell(Roleplay.AID.Aetherwell), pc, 3500f);
    q.Push(ActionID.MakeSpell(Roleplay.AID.AeroIISeventhDawn), pc, 3000f);
    var ordered = Minerva.QuestBattle.RoleplayRequests.From(q);
    t.True("best priority first, ties in the order asked", ordered.Select(a => a.ActionId).SequenceEqual(new[] { (uint)Roleplay.AID.Aetherwell, (uint)Roleplay.AID.StoneIVSeventhDawn, (uint)Roleplay.AID.AeroIISeventhDawn }));
    t.True("no facing is NaN, not north", float.IsNaN(ordered[0].FacingRad));
    mod.Dispose();
}

// A stage is only a plan if the character can get out of what fires right after it. The Ghimlyt Dark, 2026-09-29: clear
// of two Ceruleum Tank bursts due in 2.05s, 2.5 yalms inside Angry Salamander due in 2.10s; the solver held there.
t.Section("A stage does not hold you inside what fires right after it");
{
    var now = new DateTime(2026, 9, 29, 21, 42, 30, DateTimeKind.Utc);
    var pov = new WPos(371.5f, -247.2f);
    var hints = new AIHints { Center = new WPos(371f, -265f), Bounds = new ArenaBoundsCircle(19.5f), PlayerPosition = pov };
    var line = new WPos(371f, -242f);
    hints.AddForbiddenZone(new AOEShapeRect(45.6f, 3f), line, Angle.FromDirection(new WDir(0f, -1f)), now.AddSeconds(2.10));
    var tankW = new WPos(362.5f, -256.6f);
    var tankE = new WPos(379.5f, -256.6f);
    hints.AddForbiddenZone(new AOEShapeCircle(11f), tankW, default, now.AddSeconds(2.05));
    hints.AddForbiddenZone(new AOEShapeCircle(11f), tankE, default, now.AddSeconds(2.05));
    hints.AddForbiddenZone(new AOEShapeCircle(11f), new WPos(371f, -253f), default, now.AddSeconds(4.55));
    var spot = ArenaPathfinder.Solve(hints, now, horizonSeconds: 5f, safetyMargin: 1f, moveSpeed: 6f, clearanceLead: 1f);
    t.True("it moves", spot.NeedToMove && spot.Found);
    t.True("out of the line", MathF.Abs(spot.Target.X - line.X) > 3f || spot.Target.Z > line.Z);
    t.True("without stepping into the tanks", (spot.Target - tankW).Length() > 11f && (spot.Target - tankE).Length() > 11f);
    t.True("and it is a step, not a run across the arena", (spot.Target - pov).Length() < 8f);
}

// A module loads when its boss exists, often packs early; it runs the AI once its fight starts (its own CheckPull, as
// BossmodReborn) or once the player is in its arena. The Ghimlyt Dark, 2026-09-30: "once the module loads ai wont dodge
// trash aoes".
t.Section("A module runs the AI from its pull or its arena");
{
    var ws = new WorldState(10_000_000, "test");
    ws.Execute(new WorldState.OpFrameStart(Frame(ws, 0), TimeSpan.Zero));
    ws.Execute(new ActorState.OpCreate(0x4000000F1, 0xF1u, 0, "Colossus", 0, ActorType.Enemy, new Vector4(0, 0, 0, 0), 3f, default, true, false, 0));
    ws.Execute(new ActorState.OpCreate(0x100000F2, 0u, 1, "Miso", 0, ActorType.Player, new Vector4(0, 0, 60, 0), 0.5f, default, true, false, 0));
    ws.Execute(new PartyState.OpModify(0, new PartyState.Member(0, 0x100000F2)));
    ws.Party.PlayerInstanceID = 0x100000F2;
    var boss = ws.Actors.Find(0x4000000F1)!;
    var pc = ws.Actors.Find(0x100000F2)!;

    var arena = new ArenaPullModule(ws, boss) { Arena = new NullArena() };
    arena.BuildStates();
    arena.Update();
    t.True("loaded two packs early, it does not run the AI from outside its arena", !arena.InCharge(pc.Position));
    ws.Execute(new ActorState.OpCombat(0x4000000F1, true));
    arena.Update();
    t.True("its own pull test waits for the player in the arena", !arena.Pulled);
    ws.Execute(new ActorState.OpMove(0x100000F2, new Vector4(0, 0, 10, 0)));
    t.True("in its arena it runs the AI", arena.InCharge(pc.Position));
    arena.Update();
    t.True("and the fight starts by its own rule", arena.Pulled);
    ws.Execute(new ActorState.OpMove(0x100000F2, new Vector4(0, 0, 60, 0)));
    arena.Update();
    t.True("the pull latches: knocked out of the arena, it still runs the AI", arena.InCharge(pc.Position));
    arena.Dispose();

    var broken = new ThrowingPullModule(ws, boss) { Arena = new NullArena() };
    broken.BuildStates();
    var threw = false;
    try { broken.Update(); } catch (Exception) { threw = true; }
    t.True("a pull test that throws does not take the tick down", !threw);
    t.True("and falls back to the boss in combat", broken.Pulled);
    broken.Dispose();

    ws.Execute(new ActorState.OpCombat(0x4000000F1, false));
    ws.Execute(new ActorState.OpTargetable(0x4000000F1, false));
    var plain = new TestModule(ws, boss) { Arena = new NullArena() };
    plain.BuildStates();
    ws.Execute(new ActorState.OpCombat(0x4000000F1, true));
    plain.Update();
    t.True("by default an untargetable boss in combat has not been pulled", !plain.Pulled);
    ws.Execute(new ActorState.OpTargetable(0x4000000F1, true));
    plain.Update();
    t.True("targetable and in combat, it has", plain.Pulled);
    plain.Dispose();
}

// A recording started before the player is known (a solo duty, recorded from zone-in) dropped the player as "another
// player" for the whole of it: The Will of the Moon, 2026-09-30, no position and no cast of the character played.
t.Section("A recording started before the player is known still records the player");
{
    var w = new WorldState(10_000_000, "test");
    var sw = new System.IO.StringWriter();
    const ulong me = 0x10055C3A, stranger = 0x10000FFFF;
    using (new ReplayRecorder(w, sw, excludeOtherPlayers: true, localPlayerId: 0))
    {
        w.Execute(new WorldState.OpFrameStart(Frame(w, 0), TimeSpan.Zero));
        w.Execute(new ActorState.OpCreate(me, 0, 0, "Grakur", 0, ActorType.Player, new Vector4(1, 0, 1, 0), 0.5f, new ActorHPMP(100, 100, 0, 0, 0), true, true, 0));
        w.Execute(new ActorState.OpCreate(stranger, 0, 1, "Stranger", 0, ActorType.Player, new Vector4(9, 0, 9, 0), 0.5f, default, true, true, 0));
        w.Execute(new PartyState.OpModify(0, new PartyState.Member(0, me)));
        w.Execute(new ActorState.OpMove(me, new Vector4(5, 0, 6, 0)));
        w.Execute(new ActorState.OpMove(stranger, new Vector4(8, 0, 8, 0)));
    }
    var log = sw.ToString();
    t.True("the player is written once seated", log.Contains("ACT+ 10055C3A"));
    t.True("and followed from there", log.Contains("MOVE 10055C3A"));
    t.True("a stranger is still left out", !log.Contains("10000FFFF"));
    var replay = ReplayParser.ParseTimeline(new System.IO.StringReader(log));
    var rw = new WorldState(replay.QPF, replay.GameVersion);
    foreach (var (_, op) in replay.Ops)
        rw.Execute(op);
    t.True("and replays where it went", rw.Actors.Find(me) is { } back && MathF.Abs(back.Position.X - 5f) < 0.01f && MathF.Abs(back.Position.Z - 6f) < 0.01f);
    t.Eq("with no player in the header, the parser takes whoever sits in slot 0", replay.PlayerInstanceID, me);
}

t.Section("Gaze facing hints");
{
    // A gaze is the one mechanic where position does not matter and facing is everything, so the arc has to
    // be published or nothing but the player's own eyes can act on it.
    var ws = new WorldState(10_000_000, "test");
    ws.Execute(new WorldState.OpFrameStart(Frame(ws, 0), TimeSpan.Zero));
    const ulong boss = 0x400000001, p1 = 0x100000001;
    ws.Execute(new ActorState.OpCreate(boss, 0x1234, 0, "Boss", 0, ActorType.Enemy, new Vector4(0, 0, 10, 0), 5f, default, true, false, 0));
    ws.Execute(new ActorState.OpCreate(p1, 0x2000, 0, "P1", 0, ActorType.Player, new Vector4(0, 0, 0, 0), 0.5f, default, true, true, 0));
    var module = new TestModule(ws, ws.Actors.Find(boss)!) { Arena = new NullArena() };
    var pc = ws.Actors.Find(p1)!;

    var gaze = new TestGaze(module, new WPos(0f, 10f), inverted: false);
    var hints = new AIHints();
    gaze.AddAIHints(0, pc, PartyRolesConfig.Assignment.Unassigned, hints);
    t.Eq("a gaze publishes one forbidden arc", hints.ForbiddenDirections.Count, 1);
    // the eye is due south of the player (+Z), which is angle 0 in the game convention
    t.Near("the arc points at the eye", hints.ForbiddenDirections[0].center.Deg, 0f, 0.5f);
    t.Near("a normal gaze forbids 45 degrees either side", hints.ForbiddenDirections[0].halfWidth.Deg, 45f, 0.5f);

    // an inverted eye is the same statement turned inside out: only facing it is allowed
    var look = new TestGaze(module, new WPos(0f, 10f), inverted: true);
    var hints2 = new AIHints();
    look.AddAIHints(0, pc, PartyRolesConfig.Assignment.Unassigned, hints2);
    t.Near("an inverted gaze points away from the eye", MathF.Abs(hints2.ForbiddenDirections[0].center.Deg), 180f, 0.5f);
    t.Near("an inverted gaze forbids 135 degrees either side", hints2.ForbiddenDirections[0].halfWidth.Deg, 135f, 0.5f);

    // --- Eye to Eye (North Horn): the boss gazes from the centre while orbs gaze from around the arena,
    // with each cast overlapping the next by about a second. One eye is trivial; the overlap is the mechanic.
    var seer = new WPos(0f, 0f);                        // EvilSeer, centre
    var orbEast = new WPos(18f, 0f);
    var orbWest = new WPos(-18f, 0f);
    var orbNorth = new WPos(0f, -18f);
    var stand = new WPos(6f, 6f);                       // player, south-east of the boss
    var t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    // staggered 5s casts, each starting 4s after the last -> a 1s overlap between consecutive pairs
    var overlapping = new AIHints();
    void Eye(WPos at, double resolvesIn)
    {
        var toEye = Angle.FromDirection(at - stand);
        overlapping.ForbiddenDirections.Add((toEye, 45f.Degrees(), t0.AddSeconds(resolvesIn)));
    }

    Eye(seer, 5d);       // SeeNoEvil from the boss
    Eye(orbEast, 6d);    // SinisterSight, overlapping the tail of the first
    Eye(orbWest, 7d);
    Eye(orbNorth, 8d);

    t.Eq("four overlapping gazes publish four arcs", overlapping.ForbiddenDirections.Count, 4);

    // A turn away from a gaze has to clear it by a real margin, not by a degree: the rotation turns the
    // character back, the turn interpolates, and the game snapshots on its own clock. Eye to Eye,
    // 2026-09-06: a 46-degree turn off a 45-degree arc petrified the user on almost every cycle.
    {
        var one = new AIHints();
        var eyeAt = 30f.Degrees();
        one.ForbiddenDirections.Add((eyeAt, 45f.Degrees(), t0.AddSeconds(3d)));
        t.True("a safe heading exists", one.TryFindSafeFacing(t0.AddSeconds(5d), eyeAt, out _));
        t.True("a heading is found", one.TryFindBestFacing(t0.AddSeconds(5d), eyeAt, out var away, out var hit) && hit == 0);
        var off = MathF.Abs((away - eyeAt).Normalized().Deg);
        t.True($"and it clears the arc by more than a degree (got {off:0} deg off a 45 deg arc)", off >= 45f + 20f);
        // A facing one degree outside the arc is improved during the cast, not left to be twitched back in:
        // Phantom Hydra, 2026-09-06, a five-second gaze and the turn began 0.7s before the snapshot.
        var marginal = eyeAt + 46f.Degrees();
        one.TryFindBestFacing(t0.AddSeconds(5d), marginal, out var improved, out _);
        var clearance = MathF.Abs((improved - eyeAt).Normalized().Deg) - 45f;
        t.True($"a barely-clear facing is widened during the cast (clearance {clearance:0} deg)", clearance >= 20f);

        // a facing that already has room is left alone rather than spun to the far side
        var comfortable = eyeAt + 150f.Degrees();
        one.TryFindBestFacing(t0.AddSeconds(5d), comfortable, out var kept, out _);
        t.True("a facing with room to spare is not turned", kept.AlmostEqual(comfortable, 0.01f));
    }

    // only the boss gaze has resolved by t+5: turning away from it is enough, and it is a real turn
    var facingBoss = Angle.FromDirection(seer - stand);
    t.True("with one gaze live there is a safe facing",
        overlapping.TryFindSafeFacing(t0.AddSeconds(5d), facingBoss, out var early));
    t.True("and it is not still pointing at the eye", MathF.Abs((early - facingBoss).Normalized().Deg) > 44f);

    // by t+8 all four are live, from the centre and three sides at once
    var allLive = overlapping.TryFindSafeFacing(t0.AddSeconds(8d), facingBoss, out var late);
    t.True("with all four live a facing still exists", allLive);
    foreach (var (center, halfWidth, _) in overlapping.ForbiddenDirections)
        t.True($"the chosen facing clears the arc at {center.Deg:f0}deg",
            MathF.Abs((late - center).Normalized().Rad) > halfWidth.Rad);

    // and the honest case: eyes boxing the player in from four quarters leave nothing legal
    var boxed = new AIHints();
    for (var deg = 0; deg < 360; deg += 90)
        boxed.ForbiddenDirections.Add((deg.Degrees(), 45f.Degrees(), t0));
    t.True("four 90-degree arcs cover the circle, so no facing is safe",
        !boxed.TryFindSafeFacing(t0, default, out _));

    // compass bearings are not the game's angles: 0 is north clockwise, the engine's 0 is south. Typing
    // "face 90" must point east whatever the engine calls that, so the conversion gets pinned down here.
    static Angle Compass(float deg) => new((180f - deg) * (MathF.PI / 180f));
    t.True("north points at -Z", Compass(0f).ToDirection().Z < -0.99f);
    t.True("east points at +X", Compass(90f).ToDirection().X > 0.99f);
    t.True("south points at +Z", Compass(180f).ToDirection().Z > 0.99f);
    t.True("west points at -X", Compass(270f).ToDirection().X < -0.99f);
}

t.Section("Analytic shape distance");
{
    // The annular-sector distance is hand-derived, so check it against the polygon walk it replaces. The
    // contour is a 60-segment approximation, so they agree to about a chord width, not exactly.
    var seg = new DonutSegment(new WPos(0f, 0f), 6f, 30f, (-20f).Degrees(), 20f.Degrees());
    var contour = seg.ContourWorld();
    var worst = 0f;
    for (var x = -35f; x <= 35f; x += 2.5f)
    {
        for (var z = -35f; z <= 35f; z += 2.5f)
        {
            var p = new WPos(x, z);
            var byPolygon = float.MaxValue;
            for (int i = 0, j = contour.Count - 1; i < contour.Count; j = i++)
            {
                var a = contour[j];
                var ab = contour[i] - a;
                var lenSq = ab.LengthSq();
                var tt = lenSq > 1e-6f ? Math.Clamp(WDir.Dot(p - a, ab) / lenSq, 0f, 1f) : 0f;
                byPolygon = MathF.Min(byPolygon, (p - (a + (ab * tt))).Length());
            }

            if (seg.Contains(p))
                byPolygon = -byPolygon;
            worst = MathF.Max(worst, MathF.Abs(seg.SignedDistance(p) - byPolygon));
        }
    }

    t.True($"sector distance matches its polygon (worst {worst:f2}y)", worst < 0.35f);
    t.True("inside the sector reads negative", seg.SignedDistance(new WPos(0f, 18f)) < 0f);
    t.True("outside the wedge reads positive", seg.SignedDistance(new WPos(18f, 0f)) > 0f);
    t.True("inside the hole reads positive", seg.SignedDistance(new WPos(0f, 2f)) > 0f);
    t.Near("a circle's distance is exact", new Circle(new WPos(0f, 0f), 5f).SignedDistance(new WPos(0f, 8f)), 3f);
}

t.Section("Auto-dodge uptime preference");
{
    // A cone from the boss covering the west. Both east cells are safe, but one hugs the boss and one is at
    // the far wall — the dodge should keep melee range rather than take the first safe cell it finds.
    var boss = new WPos(0f, 0f);
    var hints = new AIHints
    {
        Center = boss,
        Bounds = new ArenaBoundsCircle(20f),
        PlayerPosition = new WPos(-3f, 0f), // stood in the cone, west of the boss
    };
    var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    hints.AddForbiddenZone(new AOEShapeCone(25f, 80f.Degrees()), boss, (-90f).Degrees(), now.AddSeconds(2));

    var withUptime = ArenaPathfinder.Solve(hints, now, horizonSeconds: 5f, goal: new UptimeGoal(boss, default, 2.6f));
    var without = ArenaPathfinder.Solve(hints, now, horizonSeconds: 5f);
    t.True("uptime solve moves", withUptime.NeedToMove && withUptime.Found);
    t.True("without an uptime target it still solves", without.NeedToMove && without.Found);
    t.True("uptime keeps the dodge nearer the boss",
        (withUptime.Target - boss).Length() <= (without.Target - boss).Length() + 0.01f);
    t.True("the uptime spot is genuinely safe", !hints.InImminentDanger(withUptime.Target, now.AddSeconds(5)));

    // --- and once the danger passes, close the distance again. Solving only for safety leaves the character
    // parked wherever the last AOE pushed them; BMR gets the walk back for free because its goal zones are
    // never removed, only overridden.
    var clear = new AIHints
    {
        Center = boss,
        Bounds = new ArenaBoundsCircle(20f),
        PlayerPosition = new WPos(0f, 15f),   // 15y out, nothing incoming
    };
    var back = ArenaPathfinder.Solve(clear, now, horizonSeconds: 5f, goal: new UptimeGoal(boss, default, 5f));
    t.True("with nothing incoming it walks back toward the boss", back.NeedToMove && back.Found);
    t.True("and stops within reach", (back.Target - boss).Length() <= 5f);
    t.True("moving inward, not outward", (back.Target - boss).Length() < (clear.PlayerPosition - boss).Length());

    // already in range: stay put rather than jitter toward the exact centre
    var near = new AIHints { Center = boss, Bounds = new ArenaBoundsCircle(20f), PlayerPosition = new WPos(0f, 3f) };
    t.True("in range already means stay", !ArenaPathfinder.Solve(near, now, 5f, 1f, 0f, new UptimeGoal(boss, default, 5f)).NeedToMove);

    // reachability: a cell we cannot cross to before the cast lands is not a candidate
    var tight = new AIHints { Center = boss, Bounds = new ArenaBoundsCircle(30f), PlayerPosition = boss };
    tight.AddForbiddenZone(new AOEShapeCircle(6f), boss, default, now.AddSeconds(0.5d));   // half a second to clear 6y
    var rushed = ArenaPathfinder.Solve(tight, now, horizonSeconds: 5f, moveSpeed: 6f);
    t.True("under time pressure it still moves", rushed.NeedToMove);
    // 0.5s at 6 y/s is 3y of travel, so a 6y zone cannot be cleared -- it must fall back rather than freeze
    t.True("and falls back to the best it can do rather than standing still", rushed.Found);

    var roomy = new AIHints { Center = boss, Bounds = new ArenaBoundsCircle(30f), PlayerPosition = boss };
    roomy.AddForbiddenZone(new AOEShapeCircle(6f), boss, default, now.AddSeconds(4d));     // plenty of time
    var relaxed = ArenaPathfinder.Solve(roomy, now, horizonSeconds: 5f, moveSpeed: 6f);
    t.True("with time to spare it clears the zone properly", (relaxed.Target - boss).Length() > 6f);

    // positional: with a rear preference the walk back should end up behind the target, not in front
    var facingNorth = 180f.Degrees();      // boss faces -Z
    var flanked = new AIHints { Center = boss, Bounds = new ArenaBoundsCircle(20f), PlayerPosition = new WPos(0f, -14f) };
    var rear = ArenaPathfinder.Solve(flanked, now, 5f, 1f, 0f, new UptimeGoal(boss, facingNorth, 5f, Positional.Rear));
    t.True("a rear positional is respected on the way back",
        new UptimeGoal(boss, facingNorth, 5f, Positional.Rear).Satisfied(rear.Target));

    // the geometry itself, independent of the solver
    var goalRear = new UptimeGoal(boss, facingNorth, 5f, Positional.Rear);
    t.True("behind a north-facing target is south of it", goalRear.Satisfied(new WPos(0f, 3f)));
    t.True("in front of it is not", !goalRear.Satisfied(new WPos(0f, -3f)));
    var goalFlank = new UptimeGoal(boss, facingNorth, 5f, Positional.Flank);
    t.True("beside it counts as flank", goalFlank.Satisfied(new WPos(3f, 0f)));
    t.True("behind it does not count as flank", !goalFlank.Satisfied(new WPos(0f, 3f)));

    // the set: most melee accept rear OR flank and only care about not standing in front. Boxing has no
    // free hand for BMR's hold-to-allow-a-second-positional key, so both have to be expressible at once.
    var either = new UptimeGoal(boss, facingNorth, 5f, Positional.Rear | Positional.Flank);
    t.True("rear satisfies a rear-or-flank set", either.Satisfied(new WPos(0f, 3f)));
    t.True("flank satisfies it too", either.Satisfied(new WPos(3f, 0f)));
    t.True("front still does not", !either.Satisfied(new WPos(0f, -3f)));

    // The point of the margin: stand just inside the arc, not at its centre. BossmodReborn parks you dead
    // rear, which is 45 degrees of travel from the flank; Monk has one oGCD between its flank and rear hits
    // and cannot afford that trip, so the preferred stand is 15 degrees into the rear instead of 45.
    var switchable = new UptimeGoal(boss, facingNorth, 5f, Positional.Rear | Positional.Flank);
    // borders are measured off the TARGET's facing: a north-facing boss has its rear at +Z, so the
    // flank/rear line sits at absolute 45 degrees and dead-rear is straight south of it
    var onTheLine = boss + new WDir(2.12f, 2.12f);                     // rel 135deg -- exactly on the border
    var justInsideRear = boss + new WDir(1.5f, 2.6f);                  // rel 150deg -- the 15deg margin
    var deepRear = new WPos(0f, 3f);                                   // rel 180deg -- as deep as rear goes
    t.Near("the preferred stand is the margin inside the arc, not its centre", switchable.DegreesFromPreferredStand(justInsideRear) ?? -1f, 0f, 1.5f);
    t.Near("the border itself is one margin away", switchable.DegreesFromPreferredStand(onTheLine) ?? -1f, 15f, 1.5f);
    t.Near("dead rear is twice that -- what BMR would have picked", switchable.DegreesFromPreferredStand(deepRear) ?? -1f, 30f, 1.5f);

    // a single side still has a preferred stand: the margin inside its own border, so a later request for
    // the neighbouring arc is a 15 degree turn rather than a 45 degree one
    var rearOnly = new UptimeGoal(boss, facingNorth, 5f, Positional.Rear);
    t.Near("one side still prefers the near edge of its arc", rearOnly.DegreesFromPreferredStand(justInsideRear) ?? -1f, 0f, 1.5f);
    t.Near("and dead rear is the worse of the two", rearOnly.DegreesFromPreferredStand(deepRear) ?? -1f, 30f, 1.5f);

    // The switch itself, through the solver. Asked for the OTHER side from the rear anchor, the nearest cell
    // that merely satisfies the flank sits a step past the border -- and the boss's next turn puts you back
    // on the rear. The regain has to land past the floor (a third of the margin), inside the band the
    // margin bounds, on the same side of the boss it started: anywhere in that band is a positional the
    // game will credit, and the shallower the landing the shorter the switch back.
    // The floor is a walking distance, read back as degrees at this target's stand radius: 0.4s of
    // running. At five yalms that is more than the whole band, so the floor IS the margin -- deep is free
    // on a small mob. At eighteen yalms (a boss with a huge hitbox) the same walk is under eight degrees,
    // so the floor drops to keep the switch back inside a GCD -- and never below a third of the margin.
    t.Near("small target: the floor rises to the margin -- the whole band is a yalm and a half", rearOnly.MinimumDepthDeg, 15f, 0.01f);
    var bigTarget = new UptimeGoal(boss, facingNorth, 18f, Positional.Rear);
    t.Near("huge hitbox: the floor drops to what 0.4s of running buys", bigTarget.MinimumDepthDeg, 7.6f, 0.2f);
    t.Near("but never below a third of the margin", new UptimeGoal(boss, facingNorth, 60f, Positional.Rear).MinimumDepthDeg, 5f, 0.01f);
    var pastTheFloor = boss + new WDir(9.5f, 14.1f);                   // rel ~146deg, 11deg inside rear, 17y out
    t.True("past the floor counts as held", bigTarget.SatisfiedInside(pastTheFloor));
    t.True("the border itself does not", !bigTarget.SatisfiedInside(boss + new WDir(12f, 12f)));
    t.True("nor does a hair inside it", !bigTarget.SatisfiedInside(boss + new WDir(11.3f, 12.7f)));  // rel ~138deg
    t.True("on the small target, eleven degrees is not yet the floor", !rearOnly.SatisfiedInside(boss + new WDir(1.7f, 2.5f)));
    var flankOnly = new UptimeGoal(boss, facingNorth, 5f, Positional.Flank);
    var fromRear = new AIHints { Center = boss, Bounds = new ArenaBoundsCircle(20f), PlayerPosition = justInsideRear };
    var toFlank = ArenaPathfinder.Solve(fromRear, now, 5f, 1f, 0f, flankOnly);
    t.True("rear -> flank moves", toFlank.NeedToMove && toFlank.Found);
    t.True("and lands past the floor of the flank, not a step past the border", flankOnly.SatisfiedInside(toFlank.Target));
    t.True("but well short of the flank's centre -- the switch back stays short",
        MathF.Abs((Angle.FromDirection(toFlank.Target - boss) - facingNorth).Normalized().Deg) > 95f);
    t.True("on the same side of the boss it started, not round the far side", toFlank.Target.X > 0f);
    var justInsideFlank = boss + new WDir(2.6f, 1.5f);                   // rel 120deg -- the flank anchor
    var fromFlank = new AIHints { Center = boss, Bounds = new ArenaBoundsCircle(20f), PlayerPosition = justInsideFlank };
    var toRear = ArenaPathfinder.Solve(fromFlank, now, 5f, 1f, 0f, rearOnly);
    t.True("flank -> rear lands past the floor of the rear", toRear.NeedToMove && toRear.Found && rearOnly.SatisfiedInside(toRear.Target));
    t.True("and well short of dead rear",
        MathF.Abs((Angle.FromDirection(toRear.Target - boss) - facingNorth).Normalized().Deg) < 170f);
    t.True("on the same side too", toRear.Target.X > 0f);
    t.True("already inside the margin: a rear request leaves you alone",
        !ArenaPathfinder.Solve(new AIHints { Center = boss, Bounds = new ArenaBoundsCircle(20f), PlayerPosition = justInsideRear }, now, 5f, 1f, 0f, rearOnly).NeedToMove);

    // a zero margin is BMR's behaviour, kept reachable for jobs that would rather sit dead centre
    var centred = new UptimeGoal(boss, facingNorth, 5f, Positional.Rear, 0f);
    t.Near("a zero margin puts the ideal back on the border", centred.DegreesFromPreferredStand(onTheLine) ?? -1f, 0f, 1.5f);

    // no side asked for means nothing to prefer
    var noSide = new UptimeGoal(boss, facingNorth, 5f);
    t.True("no positional means no preferred stand", noSide.DegreesFromPreferredStand(deepRear) == null);

    var anySide = new UptimeGoal(boss, facingNorth, 5f, Positional.Any);
    t.True("an empty set accepts the front", anySide.Satisfied(new WPos(0f, -3f)));
    t.True("an empty set accepts the rear", anySide.Satisfied(new WPos(0f, 3f)));

    // and never walk into something to regain uptime
    var blocked = new AIHints { Center = boss, Bounds = new ArenaBoundsCircle(20f), PlayerPosition = new WPos(0f, 15f) };
    blocked.AddForbiddenZone(new AOEShapeCircle(9f), boss, default, now.AddSeconds(2));
    t.True("a dangerous way back means stay", !ArenaPathfinder.Solve(blocked, now, 5f, 1f, 0f, new UptimeGoal(boss, default, 5f)).NeedToMove);
}

t.Section("Packet coordinate decoding");
{
    // The wire format is unsigned 16-bit fixed point spanning +/-1000 yalms. Getting this wrong would place
    // every cast somewhere plausible-looking but wrong, which is far worse than placing it nowhere.
    static Vector3 Decode(ushort x, ushort y, ushort z)
        => new((x * (2000f / 65535f)) - 1000f, (y * (2000f / 65535f)) - 1000f, (z * (2000f / 65535f)) - 1000f);

    t.Near("zero decodes to the negative extreme", Decode(0, 0, 0).X, -1000f);
    t.Near("max decodes to the positive extreme", Decode(65535, 65535, 65535).X, 1000f);
    t.Near("midpoint decodes to the origin", Decode(32768, 32768, 32768).X, 0f, 0.05f);
    var treno = Decode(35520, 32768, 44892); // (84 + 1000) / (2000/65535) = 35520
    t.Near("a real arena coordinate round-trips", treno.X, 84f, 0.1f);
}

t.Section("An open-world FATE is bounded by the FATE");
{
    // A foray FATE has no sealed arena: you can walk out, and out means out of the encounter. So the
    // bound is not there to say what is possible, it is there to keep the dodge in the fight.
    // BossmodReborn does not bound its open-world modules at all, and its AI will occasionally dodge a
    // mechanic by leaving the FATE. The game states a centre and radius; there is no need to guess.
    var f = new FateState(1234u, new WPos(100f, 200f), 45f);
    t.True("a stated FATE is active", f.Active);
    t.True("its centre is inside it", f.Contains(f.Center));
    t.True("just inside the edge counts", f.Contains(new WPos(100f + 44f, 200f)));
    t.True("just outside does not", !f.Contains(new WPos(100f + 46f, 200f)));

    var none = default(FateState);
    t.True("no FATE reads as inactive", !none.Active);
    t.True("and contains nothing", !none.Contains(new WPos(0f, 0f)));

    // it has to survive a recording: a replay begun mid-FATE must open knowing the boundary, exactly as
    // it must know an arena change that already happened
    var ws = new WorldState(10_000_000, "test");
    ws.Execute(new WorldState.OpActiveFate(f));
    t.Eq("the world remembers the radius", ws.ActiveFate.Radius, 45f);

    var replayed = new WorldState(10_000_000, "test");
    foreach (var op in ws.CompareToInitial())
        replayed.Execute(op);
    t.Eq("and the opening snapshot carries it", replayed.ActiveFate.Radius, 45f);
    t.Eq("with the right id", replayed.ActiveFate.ID, 1234u);

    // and a recording must read it back: the parser used to skip the line, so every offline check of a FATE
    // module ran against a circle following the boss
    var fateOut = new StringWriter();
    var fateWs = new WorldState(10_000_000, "test");
    using (new ReplayRecorder(fateWs, fateOut))
    {
        fateWs.Execute(new WorldState.OpFrameStart(new FrameState { Timestamp = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) }, TimeSpan.FromSeconds(1)));
        fateWs.Execute(new WorldState.OpActiveFate(new FateState(2079u, new WPos(-170f, -500f), 30f)));
    }
    var fateBack = ReplayParser.ParseTimeline(new StringReader(fateOut.ToString())).Ops.Select(o => o.Op).OfType<WorldState.OpActiveFate>().LastOrDefault();
    t.True("a recorded FATE parses back", fateBack?.Fate == new FateState(2079u, new WPos(-170f, -500f), 30f));

    // The game reports the FATE the player stands in, so stepping out of it blanks the report -- and the
    // module used to fall back to a circle round the boss at exactly the moment the way back was wanted.
    var owf = new WorldState(10_000_000, "test");
    owf.Execute(new WorldState.OpFrameStart(Frame(owf, 0), TimeSpan.Zero));
    owf.Execute(new ActorState.OpCreate(0x400000091, 0x1234, 0, "Boss", 0, ActorType.Enemy, new Vector4(-160f, 0, -500f, 0), 3f, default, true, false, 0));
    var fateBoss = owf.Actors.Find(0x400000091)!;
    var fateModule = new FateProbeModule(owf, fateBoss) { Arena = new NullArena() };
    owf.Execute(new WorldState.OpActiveFate(new FateState(2079u, new WPos(-170f, -500f), 30f)));
    fateModule.Update();
    t.True("inside the FATE, the bound is the FATE", fateModule.Center == new WPos(-170f, -500f));
    owf.Execute(new WorldState.OpActiveFate(default));
    owf.Execute(new ActorState.OpMove(0x400000091, new Vector4(-150f, 0, -500f, 0)));
    fateModule.Update();
    t.True("stepping out of it keeps the FATE, rather than a circle round the boss", fateModule.Center == new WPos(-170f, -500f));
    t.True("at the FATE's radius", fateModule.Bounds is ArenaBoundsCircle { Radius: 30f });

    // but only a FATE the boss was in: a player stood in some other FATE when the module woke says nothing
    // about where this fight is
    var elsewhere = new WorldState(10_000_000, "test");
    elsewhere.Execute(new WorldState.OpFrameStart(Frame(elsewhere, 0), TimeSpan.Zero));
    elsewhere.Execute(new ActorState.OpCreate(0x400000092, 0x1234, 0, "Boss", 0, ActorType.Enemy, new Vector4(0f, 0, 0f, 0), 3f, default, true, false, 0));
    var otherModule = new FateProbeModule(elsewhere, elsewhere.Actors.Find(0x400000092)!) { Arena = new NullArena() };
    elsewhere.Execute(new WorldState.OpActiveFate(new FateState(77u, new WPos(200f, 200f), 30f)));
    otherModule.Update();
    elsewhere.Execute(new WorldState.OpActiveFate(default));
    otherModule.Update();
    t.True("so leaving a FATE the boss was never in goes back to following the boss", otherModule.Center == new WPos(0f, 0f));
    fateModule.Dispose();
    otherModule.Dispose();
}

t.Section("Dragged-in trash is not a voidzone");
{
    // A foray FATE is not sealed: players walk in and out and drag aggro with them, so trash ends up
    // standing inside the boss's cast radius for the whole fight. Every one of those passed the voidzone
    // test -- not the boss, never casts, plausible hitbox, present throughout, ActorType.Enemy -- and three
    // per draft were emitted as Components.Voidzone, telling the dodge to avoid a wandering mob.
    // A critical engagement seals its arena, so its actor list needs no such filter; the rule below is
    // what makes one classifier safe for both.
    var ws = new WorldState(10_000_000, "test");
    var analysis = ReplayAnalysis.Attach(ws);
    var t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    void Tick(double s) => ws.Execute(new WorldState.OpFrameStart(new FrameState { Timestamp = t0.AddSeconds(s) }, TimeSpan.FromSeconds(1)));

    Tick(0);
    ws.Execute(new WorldState.OpZoneChange(1346, 1093));
    ws.Execute(new ActorState.OpCreate(0x1, 0x4B1Fu, 0, "Boss", 0u, ActorType.Enemy, new Vector4(0, 0, 0, 0), 5f, default, true, false, 0));
    ws.Execute(new ActorState.OpHPMP(0x1, new ActorHPMP(15_000_000, 15_000_000, 0, 0, 0)));

    // a real hazard: spawns, sits there, never casts, and has no health bar at all
    ws.Execute(new ActorState.OpCreate(0x2, 0x4D57u, 0, "Poison Cloud", 0u, ActorType.Enemy, new Vector4(5, 0, 5, 0), 1.7f, default, true, false, 0));
    // dragged-in trash: identical in every respect the old test looked at, except it has 800k HP
    ws.Execute(new ActorState.OpCreate(0x3, 0x4E13u, 0, "Crescent Opken", 0u, ActorType.Enemy, new Vector4(9, 0, 9, 0), 1.69f, default, true, false, 0));
    ws.Execute(new ActorState.OpHPMP(0x3, new ActorHPMP(779_562, 779_562, 0, 0, 0)));

    Tick(1);
    ws.Execute(new ActorState.OpCastInfo(0x1, new ActorCastInfo { Action = ActionID.MakeSpell(47383u), TargetID = 0x1, TotalTime = 4.7f, Location = new Vector3(0, 0, 0) }));
    Tick(6);
    ws.Execute(new ActorState.OpCastInfo(0x1, null));

    // both expire late in the fight: lifetime is part of the voidzone test, and an actor that is never
    // destroyed has none, so leaving them alive would make the fixture prove nothing
    Tick(25);
    ws.Execute(new ActorState.OpDestroy(0x2));
    ws.Execute(new ActorState.OpDestroy(0x3));
    Tick(30);

    var input = analysis.BuildGenerationInput();
    var cloud = input.Objects.FirstOrDefault(o => o.OID == 0x4D57u);
    var trash = input.Objects.FirstOrDefault(o => o.OID == 0x4E13u);
    t.True("both non-casters were seen", cloud != null && trash != null);
    t.True("a hazard with no health bar is a voidzone candidate", cloud!.VoidzoneCandidate);
    t.True("a mob with 800k HP is not", !trash!.VoidzoneCandidate);
}

t.Section("No two modules claim the same boss");
{
    // Silent when it happens and total when it matters: the registry takes whichever it reaches first, so
    // one module's mechanics are simply never drawn. Found for real when a batch port of BossmodReborn's
    // Occult Crescent set landed AllureOfTheOccult and ARottenAffair beside hand-written modules for the
    // same two bosses -- BMR names those after the FATE, Minerva had named them after the boss, and a
    // search by either name missed the other.
    var reg = ModuleRegistry.Build(typeof(ValidateProbeModule).Assembly);
    var clashes = reg.Collisions();
    if (clashes.Count != 0)
        foreach (var (cfc, oid, names) in clashes)
            Console.WriteLine($"    CFC {cfc} boss 0x{oid:X}: {string.Join(", ", names)}");
    t.Eq("the test assembly has no colliding modules", clashes.Count, 0);
}

t.Section("Which boss the module activates on");
{
    // Occult Crescent puts every boss in the zone on one CFC, and its FATEs run concurrently, so several
    // candidates can be standing around at once. Taking the first one found activated Metamorph -- idle
    // beside the party, 115M HP, zero casts all fight -- for a recording of a Machetaur pull.
    var reg = ModuleRegistry.Build(typeof(ValidateProbeModule).Assembly);
    var cands = reg.ForCFC(9001u);
    t.True("the probe duty has a candidate", cands.Count == 1);

    var oid = cands[0].PrimaryActorOID;
    static Actor Boss(ulong id, uint oid, float x, bool inCombat)
    {
        var a = new Actor(id, oid, -1, $"b{id}", 0u, ActorType.Enemy, new Vector4(x, 0f, 0f, 0f), 5f,
            new ActorHPMP { CurHP = 100, MaxHP = 100 }, true, false);
        a.InCombat = inCombat;
        return a;
    }

    var near = Boss(1, oid, 5f, inCombat: false);
    var far = Boss(2, oid, 40f, inCombat: false);
    var farEngaged = Boss(3, oid, 40f, inCombat: true);
    var me = new WPos(0f, 0f);

    // nothing to go on but distance
    t.True("the nearer boss wins when neither is fighting",
        ModuleRegistry.PickActivation(cands, [far, near], me)?.Boss.InstanceID == 1ul);

    // a boss that is fighting beats one that is merely there, even further away
    t.True("a fighting boss beats an idle nearer one",
        ModuleRegistry.PickActivation(cands, [near, farEngaged], me)?.Boss.InstanceID == 3ul);

    // ...but "in combat" cannot tell your fight from someone else's, so your own target outranks it
    t.True("the boss you have targeted wins over one merely in combat",
        ModuleRegistry.PickActivation(cands, [near, farEngaged], me, playerTarget: 1ul)?.Boss.InstanceID == 1ul);

    // activation before the pull still works -- requiring combat would delay the radar to first damage
    t.True("an idle boss still activates when it is the only one",
        ModuleRegistry.PickActivation(cands, [near], me) != null);

    // a corpse must not re-activate the module that just ended on it
    var dead = Boss(4, oid, 1f, inCombat: false);
    dead.IsDead = true;
    var pick = ModuleRegistry.PickActivation(cands, [dead, far], me);
    t.True("a dead boss is skipped when its death ends the encounter",
        !cands[0].Attr.PrimaryActorDeathEndsEncounter || pick?.Boss.InstanceID == 2ul);

    t.True("no candidate present means no activation", ModuleRegistry.PickActivation(cands, [], me) == null);
}

t.Section("Line-of-sight blockers as obstacles");
{
    // A probe standing in for a real module's component: the shadows are the safe ground, the blockers are
    // the objects casting them, and whether you may stand inside one is what decides whether the dodge is
    // allowed to walk through it.
    var origin = new WPos(0f, 0f);
    (WPos, float)[] rocks = [(new WPos(8f, 0f), 2f), (new WPos(-8f, 0f), 2f)];

    static AIHints Hint() => new() { Center = new WPos(0f, 0f), Bounds = new ArenaBoundsCircle(30f), PlayerPosition = new WPos(0f, 12f) };

    // default: standing inside a blocker is explicitly safe, so it must NOT become an obstacle -- fencing
    // the character out of ground the same component just called safe is worse than not knowing about it
    var standable = new LoSProbe(2001u, blockersImpassable: false, safeInsideHitbox: true);
    standable.Modify(origin, rocks);
    var h1 = Hint();
    standable.AddAIHints(0, null!, PartyRolesConfig.Assignment.Unassigned, h1);
    t.Eq("a standable blocker adds no obstacle", h1.TemporaryObstacles.Count, 0);

    // declared impassable: now the dodge has to go round
    var solid = new LoSProbe(2002u, blockersImpassable: true, safeInsideHitbox: true);
    solid.Modify(origin, rocks);
    var h2 = Hint();
    solid.AddAIHints(0, null!, PartyRolesConfig.Assignment.Unassigned, h2);
    t.Eq("an impassable blocker becomes one", h2.TemporaryObstacles.Count, 2);
    t.True("its centre is solid", h2.InObstacle(new WPos(8f, 0f)));
    t.True("and clear ground beside it is not", !h2.InObstacle(new WPos(8f, 6f)));

    // not-safe-inside is the same claim by another name
    var notSafe = new LoSProbe(2003u, blockersImpassable: false, safeInsideHitbox: false);
    notSafe.Modify(origin, rocks);
    var h3 = Hint();
    notSafe.AddAIHints(0, null!, PartyRolesConfig.Assignment.Unassigned, h3);
    t.Eq("a blocker you cannot stand in is also an obstacle", h3.TemporaryObstacles.Count, 2);

    // and the routing actually uses them
    var routed = ArenaPathfinder.Solve(h2, DateTime.Now, 5f, 1f, 0f);
    t.True("the solve respects them", !h2.InObstacle(routed.Steer));

    // The whole point, in Treno's shape: the safe ground is the shadow BEHIND a rock, so the rock is
    // between the player and where they must be. Going there means going around.
    var rock = new WPos(0f, 0f);
    var behind = new AIHints { Center = rock, Bounds = new ArenaBoundsCircle(30f), PlayerPosition = new WPos(0f, -10f) };
    behind.TemporaryObstacles.Add(new SDCircle(rock, 3f));
    // everything is lethal except a small pocket directly behind the rock
    behind.AddForbiddenZone(new SDInvertedCircle(new WPos(0f, 6f), 3f), DateTime.Now.AddSeconds(3));

    var hide = ArenaPathfinder.Solve(behind, DateTime.Now, 5f, 1f, 0f);
    t.True("it reaches the shadow", hide.Found && (hide.Target - new WPos(0f, 6f)).Length() <= 3f);
    t.True("without steering into the rock", !behind.InObstacle(hide.Steer));

    // a straight line from player to shadow passes through the rock, so the first move must be off-axis
    var straight = (hide.Target - behind.PlayerPosition).Normalized();
    var chosen = (hide.Steer - behind.PlayerPosition).Normalized();
    t.True("the straight line would have gone through it",
        !new RouteGrid(behind, DateTime.Now.AddSeconds(5), behind.PlayerPosition, 1f, 0f)
            .Walkable(behind.PlayerPosition, hide.Target));
    t.True("so the first move is aimed to one side of it", straight.Dot(chosen) < 0.95f);
}

t.Section("A recording opens with the world as it stands");
{
    // Thundergust Griffin shrinks its arena from 29.5 to 20 yalms when its first raidwide resolves, via a
    // map effect. Map effects are events: a recording started after that one fired never learns it
    // happened, so the replay runs the whole fight against a floor thirty percent larger than the real
    // one -- and nothing downstream can tell. Confirmed from recordings: seven Griffin logs carry both
    // 0x00020001 (shrink) and 0x00080004 (restore); the one begun mid-fight carries only the restore.
    var ws = new WorldState(10_000_000, "test");
    ws.Execute(new WorldState.OpZoneChange(1314, 1064));
    ws.Execute(new WorldState.OpMapEffect(0x17, 0x00020001u));
    ws.Execute(new WorldState.OpMapEffect(0x05, 0x00010001u));

    t.Eq("the state is retained, not just fired", ws.MapEffectStates.Count, 2);
    t.Eq("and it is the latest value", ws.MapEffectStates[0x17], 0x00020001u);

    // a later change to the same index replaces rather than accumulates
    ws.Execute(new WorldState.OpMapEffect(0x17, 0x00080004u));
    t.Eq("still two indices", ws.MapEffectStates.Count, 2);
    t.Eq("with the newer state", ws.MapEffectStates[0x17], 0x00080004u);

    // the snapshot a new recording opens with has to carry them
    var snapshot = ws.CompareToInitial();
    var effects = snapshot.OfType<WorldState.OpMapEffect>().ToList();
    t.Eq("the opening snapshot replays both effects", effects.Count, 2);
    t.True("including the arena's current shape",
        effects.Any(e => e.Index == 0x17 && e.State == 0x00080004u));

    // and replaying that snapshot into a fresh world reproduces the state
    var replayed = new WorldState(10_000_000, "test");
    foreach (var op in snapshot)
        replayed.Execute(op);
    t.Eq("a world rebuilt from the snapshot agrees", replayed.MapEffectStates[0x17], 0x00080004u);
}

t.Section("Routing around obstacles");
{
    var now = DateTime.Now;
    var c = new WPos(0f, 0f);

    // A wall between the player and the only safe ground. Straight-line scoring picks the safe cell and
    // steers at it -- through the wall. This is the Treno shape: hide behind a boulder, where the very
    // thing casting the safe shadow is the thing in the way.
    var walled = new AIHints { Center = c, Bounds = new ArenaBoundsSquare(20f), PlayerPosition = new WPos(0f, -12f) };
    walled.TemporaryObstacles.Add(new SDRect(c, new WDir(1f, 0f), 8f, 8f, 2.5f)); // a wall running east-west
    walled.AddForbiddenZone(new AOEShapeCircle(6f), new WPos(0f, -12f), default, now.AddSeconds(3));

    var routed = ArenaPathfinder.Solve(walled, now, 5f, 1f, 0f);
    t.True("it finds somewhere to go", routed.Found && routed.NeedToMove);
    t.True("the destination is not inside the wall", !walled.InObstacle(routed.Target));
    t.True("and neither is the point it steers at", !walled.InObstacle(routed.Steer));

    // the steering point is what makes it go round rather than into: it must be reachable in a straight
    // line from where the character actually is
    var grid = new RouteGrid(walled, now.AddSeconds(5), walled.PlayerPosition, 1f, 0f);
    t.True("the steering point is reachable without crossing anything solid",
        grid.Walkable(walled.PlayerPosition, routed.Steer));

    // a cell walled off from every approach is not a destination, however near it looks
    var boxed = new AIHints { Center = c, Bounds = new ArenaBoundsSquare(20f), PlayerPosition = new WPos(0f, -12f) };
    foreach (var (o, d) in new[]
    {
        (new WPos(0f, 4f), new WDir(1f, 0f)), (new WPos(0f, -4f), new WDir(1f, 0f)),
        (new WPos(4f, 0f), new WDir(0f, 1f)), (new WPos(-4f, 0f), new WDir(0f, 1f)),
    })
    {
        boxed.TemporaryObstacles.Add(new SDRect(o, d, 4.5f, 4.5f, 1f)); // four walls forming a sealed box
    }

    var sealedGrid = new RouteGrid(boxed, now.AddSeconds(5), boxed.PlayerPosition, 1f, 0f);
    t.True("the player's own cell is reachable", sealedGrid.TryCellOf(boxed.PlayerPosition, out var px, out var pz) && !float.IsInfinity(sealedGrid.CostAt(px, pz)));
    t.True("but the sealed interior is not", sealedGrid.TryCellOf(c, out var ix, out var iz) && float.IsInfinity(sealedGrid.CostAt(ix, iz)));

    // open ground must be unchanged: no route, no detour, steer straight at it
    var open = new AIHints { Center = c, Bounds = new ArenaBoundsSquare(20f), PlayerPosition = c };
    open.AddForbiddenZone(new AOEShapeCircle(6f), c, default, now.AddSeconds(3));
    var plain = ArenaPathfinder.Solve(open, now, 5f, 1f, 0f);
    t.True("on open ground the steer point is the destination", plain.Steer.AlmostEqual(plain.Target, 0.01f));

    // danger is crossable, just expensive -- otherwise a line-of-sight fight, where everything except a
    // few shadows is forbidden, would have no legal route to the next shadow at all
    var gauntlet = new AIHints { Center = c, Bounds = new ArenaBoundsSquare(20f), PlayerPosition = new WPos(0f, -14f) };
    gauntlet.AddForbiddenZone(new AOEShapeRect(4f, 20f), c, default, now.AddSeconds(4)); // a band across the middle
    var through = ArenaPathfinder.Solve(gauntlet, now, 6f, 1f, 0f);
    t.True("a band of danger does not make the far side unreachable", through.Found);
}

t.Section("A recording ends itself when the fight does");
{
    var s = TimeSpan.FromSeconds(1);
    // the shipped values: 2s grace after the fight is known over, 8s out of combat ends it by itself
    var d = new RecordingCompletionDetector(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(8));

    // out of combat before the pull must never end it -- a recording started while walking to the boss
    for (var i = 0; i < 60; ++i)
        d.NoteCombat(false, s);
    t.True("idling before the pull does not end anything", !d.Update(s));

    // pull
    for (var i = 0; i < 5; ++i)
        d.NoteCombat(true, s);
    t.True("nor does being in combat", !d.Update(s));

    // a wipe, a rez, a run back: combat drops but comes back before the timeout
    for (var i = 0; i < 5; ++i)
        d.NoteCombat(false, s);
    t.True("a five second lull is not the end of the fight", !d.Update(s));
    d.NoteCombat(true, s);
    t.True("and re-engaging clears it", !d.Update(s));

    // properly over: nothing to detect a death on, the player just walks away
    var ended = false;
    for (var i = 0; i < 25 && !ended; ++i)
    {
        d.NoteCombat(false, s);
        ended = d.Update(s);
    }

    t.True("sustained out of combat ends the recording", ended);
    t.True("and it ends exactly once", !d.Update(s));

    // signalling more than once is harmless: polling the boss's HP every frame means the signal repeats
    // for as long as it stays dead, and that must not keep pushing the grace period back
    var poll = new RecordingCompletionDetector(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(8));
    poll.NoteCombat(true, s);
    var stopped = false;
    for (var i = 0; i < 4 && !stopped; ++i)
    {
        poll.SignalCompletion();          // as a per-frame poll would
        stopped = poll.Update(TimeSpan.FromSeconds(1));
    }

    t.True("a repeated completion signal still stops within the grace period", stopped);

    // a real completion signal still wins immediately -- the idle rule never delays a known ending
    var d2 = new RecordingCompletionDetector(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(8));
    d2.NoteCombat(true, s);
    d2.SignalCompletion();
    t.True("the grace period still applies", !d2.Update(TimeSpan.FromSeconds(1)));
    t.True("then it stops", d2.Update(TimeSpan.FromSeconds(2)));

    // and a detector built without an idle timeout behaves exactly as before
    var legacy = new RecordingCompletionDetector(TimeSpan.FromSeconds(2));
    legacy.NoteCombat(true, s);
    for (var i = 0; i < 600; ++i)
        legacy.NoteCombat(false, s);
    t.True("no idle timeout means it records until told otherwise", !legacy.Update(s));
}

t.Section("Gaze compression: Eye to Eye at enrage");
{
    var now = DateTime.Now;

    // Real geometry, from minerva-20260819-200518-Evil-seer.log: four Accursed Orbs parked at the corners
    // of the arena, each casting SinisterSight from where it stands. The fight adds no mechanics as it
    // runs on -- it shortens the gaps between the same casts until they overlap -- so "how many at once"
    // is the entire difficulty curve, and four is where it ends up.
    var orbs = new[] { new WPos(495.9f, -15.9f), new WPos(509.9f, -50f), new WPos(509.9f, -10f), new WPos(495.9f, -44.1f) };
    var stood = new WPos(511.7f, -31f); // where the player actually was, from the same recording

    static AIHints Looking(WPos player, IEnumerable<WPos> eyes, DateTime at)
    {
        var h = new AIHints { Center = player, Bounds = new ArenaBoundsCircle(30f), PlayerPosition = player };
        foreach (var e in eyes)
            h.ForbiddenDirections.Add((Angle.FromDirection(e - player), 45f.Degrees(), at)); // don't look at it
        return h;
    }

    var opening = Looking(stood, orbs.Take(2), now);
    opening.TryFindBestFacing(now.AddSeconds(1), 0f.Degrees(), out _, out var openHits);
    t.Eq("two overlapping gazes leave a clean facing", openHits, 0);

    // The interesting result, and not the one worth assuming: with all four looking at once this is STILL
    // solvable. Every orb sat west of where the player stood, so their bearings span well under 270
    // degrees and the whole eastern arc stays open. Where you stand decides whether a gaze fight is a
    // facing problem at all.
    var allFour = Looking(stood, orbs, now);
    t.True("four at once is still escapable from the east edge",
        allFour.TryFindSafeFacing(now.AddSeconds(1), 0f.Degrees(), out _));

    // Surrounded is the case that has no answer: four eyes at even bearings each forbid 90 degrees, and
    // 4x90 is the circle. Constructed rather than taken from the log, because the log does not contain it.
    var centre = new WPos(0f, 0f);
    var ring = new[] { new WPos(0f, 20f), new WPos(20f, 0f), new WPos(0f, -20f), new WPos(-20f, 0f) };
    var boxed = Looking(centre, ring, now);
    t.True("evenly spaced eyes leave no safe facing", !boxed.TryFindSafeFacing(now.AddSeconds(1), 0f.Degrees(), out _));

    // ...and that is exactly when refusing to turn is the worst answer available
    t.True("but there is still a best facing", boxed.TryFindBestFacing(now.AddSeconds(1), 0f.Degrees(), out _, out var hits));
    t.Eq("hit by one gaze, not by all four", hits, 1);

    var sweep = 99;
    for (var d = 0; d < 360; ++d)
    {
        boxed.TryFindBestFacing(now.AddSeconds(1), ((float)d).Degrees(), out _, out var h);
        sweep = Math.Min(sweep, h);
    }

    t.Eq("and no heading anywhere does better", hits, sweep);

    // eight eyes: every heading is inside two arcs, and the answer is still two rather than nothing
    var dense = Looking(centre, Enumerable.Range(0, 8).Select(i => centre + ((i * 45f).Degrees().ToDirection() * 20f)), now);
    dense.TryFindBestFacing(now.AddSeconds(1), 0f.Degrees(), out _, out var denseHits);
    t.True("denser gazes degrade rather than fail", denseHits is > 0 and <= 3);

    // A facing looking into one gaze turns CLEAR of its edge -- not one degree past it, which is what the
    // old 45-degree answer amounted to and what petrified the user on nearly every Eye to Eye cycle
    // (2026-09-06) -- and still not across the arena.
    var single = Looking(stood, orbs.Take(1), now);
    var into = Angle.FromDirection(orbs[0] - stood);
    single.TryFindBestFacing(now.AddSeconds(1), into, out var moved, out var oneHits);
    t.Eq("a single gaze is always escapable", oneHits, 0);
    var movedBy = MathF.Abs((moved - into).Normalized().Deg);
    t.True($"by a turn that clears the arc with margin (got {movedBy:0})", movedBy >= 45f + 20f);
    t.True($"and not by spinning right around (got {movedBy:0})", movedBy < 110f);

    // gazes that have not started yet must not constrain the current turn
    var later = Looking(centre, ring, now.AddSeconds(30));
    t.True("gazes beyond the horizon are ignored", later.TryFindSafeFacing(now.AddSeconds(1), 0f.Degrees(), out _));
}

t.Section("CastType maps to the right shape");
{
    // Reported from a generated Regnant Chimera draft: two donuts came out as AOEShapeRect(30, 0). A
    // zero-width rectangle contains nothing, so the mechanic was drawn as literally empty. Cause was this
    // table -- 8 and 10 were swapped, and a donut in the rect bucket takes its width from XAxisModifier,
    // which a donut does not have. The table is copied, not derived, so it gets pinned entry by entry.
    static Minerva.Generation.ShapeHint R(byte castType, float range = 30f, float xmod = 8f, string? omen = null)
        => Minerva.Generation.CastTypeShapes.Resolve(castType, range, xmod, omen);

    t.Eq("1 is single-target", R(1).Kind, Minerva.Generation.ShapeKind.SingleTarget);
    t.Eq("2 is a circle", R(2).Kind, Minerva.Generation.ShapeKind.Circle);
    t.Eq("5 is a circle", R(5).Kind, Minerva.Generation.ShapeKind.Circle);
    t.True("5 is measured from the caster's edge, 2 from its centre", R(5).FromCasterEdge && !R(2).FromCasterEdge);
    t.Eq("7 is a circle, not a rect", R(7).Kind, Minerva.Generation.ShapeKind.Circle);
    t.Eq("4 is a rect", R(4).Kind, Minerva.Generation.ShapeKind.Rect);
    t.Eq("12 is a rect", R(12).Kind, Minerva.Generation.ShapeKind.Rect);
    t.Eq("11 is a cross", R(11).Kind, Minerva.Generation.ShapeKind.Cross);

    // the two that were wrong
    t.Eq("8 is a CHARGE, not a donut", R(8).Kind, Minerva.Generation.ShapeKind.Charge);
    t.Eq("10 is a DONUT, not a rect", R(10).Kind, Minerva.Generation.ShapeKind.Donut);

    // and the consequence that made it invisible rather than merely wrong
    var donut = R(10, range: 30f, xmod: 0f);
    t.Near("a donut keeps its outer radius", donut.Radius, 30f);
    t.True("and gets a non-zero inner radius to review", donut.InnerRadius > 0f && donut.InnerRadius < donut.Radius);
    t.True("a donut is flagged for review -- no sheet carries the inner radius", donut.NeedsReview);
    var emitted = donut.ToShapeExpression() ?? "";
    t.True("it emits a donut", emitted.StartsWith("new AOEShapeDonut(", StringComparison.Ordinal));
    t.True("and never a zero-width rect", !emitted.Contains("AOEShapeRect"));

    // a charge has no shape to emit at all: its length is the travel distance, known only at cast time
    var charge = R(8, range: 0f, xmod: 8f);
    t.Near("a charge keeps its half-width", charge.HalfWidth, 4f);
    t.True("but offers no shape expression", charge.ToShapeExpression() == null);
    t.True("and no shape", charge.ToShape() == null);
    t.True("and is flagged", charge.NeedsReview);

    // cones read their angle from the omen path, and say so when they cannot
    var named = R(3, range: 40f, omen: "gl_fan120_1bf");
    t.Eq("a cone is a cone", named.Kind, Minerva.Generation.ShapeKind.Cone);
    t.Near("and takes half the omen's angle", named.HalfAngleDeg, 60f);
    t.True("a named angle needs no review", !named.NeedsReview);
    var guessed = R(13, range: 40f, omen: null);
    t.Near("no omen falls back to 45", guessed.HalfAngleDeg, Minerva.Generation.CastTypeShapes.DefaultConeHalfAngleDeg);
    t.True("and admits it is a guess", guessed.NeedsReview);

    // 6 is "custom shapes" in BMR -- a circle is the best guess but must not pass silently
    t.True("6 is a guess, not a fact", R(6).NeedsReview);

    t.Eq("an unknown cast type stays unknown", R(99).Kind, Minerva.Generation.ShapeKind.Unknown);
}

t.Section("Auto-record only fires on the fight you are in");
{
    // Reported from the Occult Crescent base camp: auto-record started on a critical encounter happening
    // across the zone. The encounter director lists every event in the zone, so "a CE is in Battle" was
    // never evidence that this player was in one -- and that path started a recording on its own.
    static Actor Make(ulong id, ActorType type, float x, float z, uint maxHP, bool ally, bool inCombat = true, bool targetable = true)
    {
        var a = new Actor(id, 0x1000u + (uint)id, -1, $"a{id}", 0u, type, new Vector4(x, 0f, z, 0f), 1f,
            new ActorHPMP { CurHP = maxHP, MaxHP = maxHP }, targetable, ally);
        a.InCombat = inCombat;
        return a;
    }

    var me = Make(1, ActorType.Player, 0f, 0f, 50_000u, ally: true);
    var farBoss = Make(2, ActorType.Enemy, 400f, 0f, 5_000_000u, ally: false);
    var nearBoss = Make(3, ActorType.Enemy, 20f, 10f, 5_000_000u, ally: false);
    var trash = Make(4, ActorType.Enemy, 5f, 0f, 120_000u, ally: false);

    t.True("a boss across the zone is not our fight", EncounterTrigger.NearbyEngagedBoss(me, [farBoss]) == null);
    t.True("a boss beside us is", EncounterTrigger.NearbyEngagedBoss(me, [nearBoss]) != null);
    t.True("and it is the one we get back", ReferenceEquals(EncounterTrigger.NearbyEngagedBoss(me, [farBoss, nearBoss]), nearBoss));

    // the other two conditions still have to hold
    t.True("nearby trash is not a boss", EncounterTrigger.NearbyEngagedBoss(me, [trash]) == null);
    var outOfCombat = Make(5, ActorType.Player, 0f, 0f, 50_000u, ally: true, inCombat: false);
    t.True("a boss we have not engaged is not our fight", EncounterTrigger.NearbyEngagedBoss(outOfCombat, [nearBoss]) == null);
    var idleBoss = Make(6, ActorType.Enemy, 20f, 10f, 5_000_000u, ally: false, inCombat: false);
    t.True("a boss idling next to us is not either", EncounterTrigger.NearbyEngagedBoss(me, [idleBoss]) == null);
    var untargetable = Make(7, ActorType.Enemy, 20f, 10f, 5_000_000u, ally: false, targetable: false);
    t.True("an untargetable boss does not start it", EncounterTrigger.NearbyEngagedBoss(me, [untargetable]) == null);

    // The Lost City of Amdapor, 2026-10-11, synced: 7,300 HP players, a boss at five times that, trash at half. The
    // HP rule alone never saw a low-level dungeon boss; the game's own flag for the enemy does.
    var synced = Make(8, ActorType.Player, 0f, 0f, 7_300u, ally: true);
    var gourmand = Make(9, ActorType.Enemy, 8f, 0f, 36_000u, ally: false);
    var sandBat = Make(10, ActorType.Enemy, 4f, 0f, 3_439u, ally: false);
    t.True("a synced dungeon boss is too small for the HP rule", EncounterTrigger.NearbyEngagedBoss(synced, [gourmand, sandBat]) == null);
    t.True("but the game calls it a boss, and that starts it", ReferenceEquals(EncounterTrigger.NearbyEngagedBoss(synced, [sandBat, gourmand], oid => oid == gourmand.OID), gourmand));
    t.True("trash the game does not flag still does not", EncounterTrigger.NearbyEngagedBoss(synced, [sandBat], oid => oid == gourmand.OID) == null);
    var idleGourmand = Make(11, ActorType.Enemy, 8f, 0f, 36_000u, ally: false, inCombat: false);
    t.True("nor a flagged boss nobody is fighting", EncounterTrigger.NearbyEngagedBoss(synced, [idleGourmand], _ => true) == null);

    // the boundary, so the constant cannot drift unnoticed
    var atEdge = Make(8, ActorType.Enemy, EncounterTrigger.MaxDistance - 1f, 0f, 5_000_000u, ally: false);
    var pastEdge = Make(9, ActorType.Enemy, EncounterTrigger.MaxDistance + 1f, 0f, 5_000_000u, ally: false);
    t.True("just inside the range counts", EncounterTrigger.NearbyEngagedBoss(me, [atEdge]) != null);
    t.True("just outside it does not", EncounterTrigger.NearbyEngagedBoss(me, [pastEdge]) == null);

    t.True("no player, no recording", EncounterTrigger.NearbyEngagedBoss(null, [nearBoss]) == null);
}

t.Section("Analytic shape distances agree with their own outline");
{
    // Every primitive now reports a real signed distance instead of the +/-1 boolean fallback. A wrong one
    // is worse than none: it silently mis-scores every cell the dodge considers, and nothing crashes. So
    // check each against a source that cannot share its mistake -- brute-force distance to the shape's own
    // Contour(), signed by its own Check(). The two derivations have nothing in common but the geometry.
    // (A sector distance hand-derived once before was out by 10.5 yalms; only this comparison caught it.)
    static float ToContour(WPos p, IReadOnlyList<WPos> poly)
    {
        var best = float.MaxValue;
        for (var i = 0; i < poly.Count; ++i)
        {
            var a = poly[i];
            var b = poly[(i + 1) % poly.Count];
            var ab = b - a;
            var lenSq = ab.LengthSq();
            var s = lenSq > 1e-6f ? Math.Clamp((p - a).Dot(ab) / lenSq, 0f, 1f) : 0f;
            best = MathF.Min(best, (p - (a + (ab * s))).Length());
        }

        return best;
    }

    // tolerance has to admit the outline's own tessellation error: an arc drawn as N chords sits inside the
    // true arc by the sagitta, so the polygon reads slightly nearer than the analytic answer
    // loops override the shape's own Contour for shapes whose outline is not a single closed ring: a donut
    // is emitted as outer-then-inner in one list, and the bridge between them is a seam the real boundary
    // does not have. Measuring to that seam would fail the shape for the outline's shortcoming.
    void Agrees(string name, AOEShape shape, WPos origin, Angle rot, float span, float tol, IReadOnlyList<WPos>[]? loops = null)
    {
        var worst = 0f;
        var worstAt = default(WPos);
        var rings = loops ?? [shape.Contour(origin, rot)];
        var sd = shape.Distance(origin, rot);
        for (var x = -span; x <= span; x += span / 12f)
        {
            for (var z = -span; z <= span; z += span / 12f)
            {
                var p = origin + new WDir(x, z);
                var nearest = float.MaxValue;
                foreach (var ring in rings)
                    nearest = MathF.Min(nearest, ToContour(p, ring));
                var expect = nearest * (shape.Check(p, origin, rot) ? -1f : 1f);
                var got = sd.Distance(p);
                var err = MathF.Abs(expect - got);
                if (err > worst)
                {
                    worst = err;
                    worstAt = p;
                }
            }
        }

        t.True($"{name} matches its outline (worst {worst:f3}y at {worstAt.X:f1},{worstAt.Z:f1})", worst <= tol);
    }

    var o = new WPos(10f, -20f);          // deliberately off-origin: a shape that only works at (0,0) is a trap
    var rot = 37f.Degrees();              // and off-axis, to catch a dropped rotation

    Agrees("circle", new AOEShapeCircle(8f), o, rot, 16f, 0.08f);
    Agrees("donut", new AOEShapeDonut(4f, 10f), o, rot, 18f, 0.08f,
        [new AOEShapeCircle(10f).Contour(o, rot), new AOEShapeCircle(4f).Contour(o, rot)]);
    Agrees("capsule", new AOEShapeCapsule(3f, 12f), o, rot, 18f, 0.12f);
    Agrees("rect", new AOEShapeRect(12f, 4f, 3f), o, rot, 20f, 0.01f);
    Agrees("cone", new AOEShapeCone(10f, 45f.Degrees()), o, rot, 18f, 0.12f);
    Agrees("wide cone", new AOEShapeCone(10f, 150f.Degrees()), o, rot, 18f, 0.12f);
    Agrees("narrow cone", new AOEShapeCone(14f, 15f.Degrees()), o, rot, 20f, 0.12f);
    Agrees("donut sector", new AOEShapeDonutSector(5f, 12f, 60f.Degrees()), o, rot, 20f, 0.12f);
    Agrees("tri cone", new AOEShapeTriCone(10f, 30f.Degrees()), o, rot, 18f, 0.12f);
    Agrees("cone with a direction offset", new AOEShapeCone(9f, 40f.Degrees(), 90f.Degrees()), o, rot, 18f, 0.12f);
    // Lost on the Wind's roaming winds: a 4y tube sweeping 30 degrees either way round an orbit centre 16y
    // off. The counter-clockwise one is the regression: its end caps used to be drawn as fixed positive
    // half-turns, which fold back through the body, and the folded outline filled as a wedge on the radar.
    var orbit = o + new WDir(0f, 16f);
    Agrees("arc capsule, clockwise", new AOEShapeArcCapsule(4f, 30f.Degrees(), orbit), o, rot, 12f, 0.15f);
    Agrees("arc capsule, counter-clockwise", new AOEShapeArcCapsule(4f, -30f.Degrees(), orbit), o, rot, 12f, 0.15f);

    // the corner case that the old max()-only rectangle got wrong: 3 out one way and 4 the other is 5 away,
    // not 4. Understating it makes the dodge treat clear ground near a corner as marginal.
    var rectSD = new AOEShapeRect(10f, 5f).Distance(new WPos(0f, 0f), 0f.Degrees());
    // rotation 0 faces south (+Z), so the box spans z in [0,10] and x in [-5,5]
    t.Near("past a corner the distance is the diagonal", rectSD.Distance(new WPos(8f, 14f)), 5f, 0.01f);
    t.Near("straight off a face it is not", rectSD.Distance(new WPos(0f, 14f)), 4f, 0.01f);

    // and the cone's units error: an angle in radians is not a distance in yalms
    var coneSD = new AOEShapeCone(20f, 30f.Degrees()).Distance(new WPos(0f, 0f), 0f.Degrees());
    // dead behind the apex, 10 yalms out: nothing of the cone is nearer than the apex itself
    t.Near("behind the apex, the apex is the nearest point", coneSD.Distance(new WPos(0f, -10f)), 10f, 0.01f);
    t.True("which the old radians-vs-yalms form could never have said", coneSD.Distance(new WPos(0f, -10f)) > 3f);

    // the cross keeps the boolean-free path too, and outside the shape a union of exact parts is exact
    var cross = new AOEShapeCross(10f, 2f);
    var crossSD = cross.Distance(new WPos(0f, 0f), 0f.Degrees());
    t.True("inside an arm reads as inside", crossSD.Distance(new WPos(0f, 5f)) < 0f);
    t.True("the diagonal gap between arms is outside", crossSD.Distance(new WPos(6f, 6f)) > 0f);
    // the arms run out to 10, so from (6,6) the nearest boundary is the flank of an arm, not the inner
    // corner where they meet -- 4 yalms sideways to either
    t.Near("and measures to the nearer arm's flank", crossSD.Distance(new WPos(6f, 6f)), 4f, 0.01f);

    // nothing should still be falling back to the boolean
    foreach (var (name, shape) in new (string, AOEShape)[]
    {
        ("circle", new AOEShapeCircle(5f)), ("donut", new AOEShapeDonut(2f, 5f)),
        ("cone", new AOEShapeCone(5f, 30f.Degrees())), ("donut sector", new AOEShapeDonutSector(2f, 5f, 30f.Degrees())),
        ("rect", new AOEShapeRect(5f, 2f)), ("cross", new AOEShapeCross(5f, 1f)),
        ("tri cone", new AOEShapeTriCone(5f, 30f.Degrees())), ("capsule", new AOEShapeCapsule(2f, 5f)),
    })
    {
        t.True($"{name} no longer uses the boolean fallback", shape.Distance(new WPos(0f, 0f), default) is not SDShapeCheck);
    }
}

t.Section("Cast budget and lead time");
{
    var now = DateTime.Now;
    var me = new WPos(0f, 0f);

    // "Is this spot safe for eight seconds so I can hardcast a raise?" -- the question a healer has to
    // answer before committing, and one a present-tense safe/unsafe flag cannot.
    var clear = new AIHints { Center = me, Bounds = new ArenaBoundsCircle(20f), PlayerPosition = me };
    t.True("nothing pending means cast anything", clear.MaxCastTime(now) == float.MaxValue);

    // an AOE landing elsewhere is not our problem
    var elsewhere = new AIHints { Center = me, Bounds = new ArenaBoundsCircle(20f), PlayerPosition = me };
    elsewhere.AddForbiddenZone(new AOEShapeCircle(4f), new WPos(15f, 0f), default, now.AddSeconds(5));
    t.True("an AOE we are not standing in does not shorten the cast", elsewhere.MaxCastTime(now) == float.MaxValue);

    // one landing on us does, and the walk out is charged for: 10y circle, we are dead centre, so 10y of
    // escape at 6 y/s is 1.67s of the 6s we had
    var onUs = new AIHints { Center = me, Bounds = new ArenaBoundsCircle(20f), PlayerPosition = me };
    onUs.AddForbiddenZone(new AOEShapeCircle(10f), me, default, now.AddSeconds(6));
    t.Near("leaving costs time, so the budget is less than the countdown", onUs.MaxCastTime(now, 0f, 6f), 6f - (10f / 6f), 0.2f);

    // standing near the edge of the same zone is cheaper to leave, so more of the countdown survives
    var nearEdge = new AIHints { Center = me, Bounds = new ArenaBoundsCircle(20f), PlayerPosition = new WPos(0f, 9f) };
    nearEdge.AddForbiddenZone(new AOEShapeCircle(10f), me, default, now.AddSeconds(6));
    t.Near("a shallower stand keeps more of the budget", nearEdge.MaxCastTime(now, 0f, 6f), 6f - (1f / 6f), 0.2f);
    t.True("which is strictly better than standing dead centre", nearEdge.MaxCastTime(now, 0f, 6f) > onUs.MaxCastTime(now, 0f, 6f));

    // the soonest of several wins
    var two = new AIHints { Center = me, Bounds = new ArenaBoundsCircle(20f), PlayerPosition = me };
    two.AddForbiddenZone(new AOEShapeCircle(6f), me, default, now.AddSeconds(9));
    two.AddForbiddenZone(new AOEShapeCircle(6f), me, default, now.AddSeconds(3));
    t.True("the earliest one sets the budget", two.MaxCastTime(now, 0f, 6f) < 3f);

    // a stand-still punisher ends the cast whatever the ground is doing
    var pyretic = new AIHints { Center = me, Bounds = new ArenaBoundsCircle(20f), PlayerPosition = me };
    pyretic.AddSpecialMode(AIHints.SpecialMode.Pyretic, now.AddSeconds(-1));
    t.Near("no cast at all while acting is punished", pyretic.MaxCastTime(now), 0f);

    // ... and is seen coming, which is the whole point of lead time
    var soon = new AIHints { Center = me, Bounds = new ArenaBoundsCircle(20f), PlayerPosition = me };
    soon.AddSpecialMode(AIHints.SpecialMode.Pyretic, now.AddSeconds(4));
    t.Near("a punisher four seconds out caps the cast at four", soon.MaxCastTime(now), 4f, 0.2f);
    t.True("and is reported before it lands", soon.NextMustNotAct(now) != null);
    t.True("while the present-tense flag is still false", !soon.MustNotAct(now));

    // gaze lead time: a rotation needs to know whether its next ability resolves before the snapshot
    var gaze = new AIHints { Center = me, Bounds = new ArenaBoundsCircle(20f), PlayerPosition = me };
    t.True("no gaze pending reads as none", gaze.NextGazeResolve(now) == null);
    gaze.ForbiddenDirections.Add((default, 45f.Degrees(), now.AddSeconds(2.5)));
    t.True("a pending gaze has a resolve time", gaze.NextGazeResolve(now) != null);
    t.Near("and it is when facing gets snapshotted", (float)(gaze.NextGazeResolve(now)!.Value - now).TotalSeconds, 2.5f, 0.2f);
}

t.Section("Uptime is a band, not a point");
{
    var now = DateTime.Now;
    var boss = new WPos(0f, 0f);

    // Roles do not share a definition of uptime. Scoring everyone against melee reach is what walks a
    // caster into a boss's melee band to save a yard of travel on a dodge.
    t.True("a tank shares the melee band", RangeBand.DefaultFor(Role.Tank) == RangeBand.Melee);
    t.True("as does a melee dps", RangeBand.DefaultFor(Role.Melee) == RangeBand.Melee);
    t.True("a healer shares the backline's", RangeBand.DefaultFor(Role.Healer) == RangeBand.Ranged);
    t.True("as does a ranged", RangeBand.DefaultFor(Role.Ranged) == RangeBand.Ranged);
    // standing too far back costs damage; standing too close costs the pull. The second is worse.
    t.True("an unknown role is treated as ranged", RangeBand.DefaultFor(Role.None) == RangeBand.Ranged);

    // the band is measured from the hitbox edge, as the game measures ability range
    var fatBoss = new Actor(1ul, 0x1234u, -1, "boss", 0u, ActorType.Enemy, new Vector4(0f, 0f, 0f, 0f), hitboxRadius: 8f);
    t.Near("a big hitbox pushes the melee band out with it", UptimeGoal.For(fatBoss, Role.Melee).Range, 11f);
    t.Near("and the backline's too", UptimeGoal.For(fatBoss, Role.Ranged).Range, 23f);
    t.Near("its floor included", UptimeGoal.For(fatBoss, Role.Ranged).MinRange, 16f);
    t.True("and the ring it walks to", UptimeGoal.For(fatBoss, Role.Ranged).Aim == (19f, 21f));

    // A destination already being walked to is kept until reached -- unless it has stopped leading to uptime.
    // Cresceregina, 2026-09-26: the rim cell Korha was given 56y out, 30y from the boss, was walked back to after he
    // had reached the boss by hand. Recorded geometry: the boss's hitbox is 7 yalms, Korha is a tank.
    {
        var regina = new Actor(2ul, 0x4D63u, -1, "Cresceregina", 0u, ActorType.Enemy, new Vector4(140.7f, 0f, -708.1f, 0f), hitboxRadius: 7f);
        var tank = UptimeGoal.For(regina, Role.Tank);
        var rimCell = new WPos(160.1f, -684.5f);   // committed at 5.2s
        var byTheBoss = new WPos(147.6f, -704.3f); // where a fresh solve from 12y out sends him
        t.True("a spot in the band supersedes a committed rim cell 30y from the boss", tank.Supersedes(byTheBoss, rimCell));
        t.True("but not the other way round", !tank.Supersedes(rimCell, byTheBoss));
        t.True("and two neighbouring cells in the band do not trade places",
            !tank.Supersedes(byTheBoss, byTheBoss + new WDir(0.7f, 0.7f)) && !tank.Supersedes(byTheBoss + new WDir(0.7f, 0.7f), byTheBoss));
        t.True("nor do two partial steps toward a boss still far off",
            !tank.Supersedes(new WPos(159.5f, -685.2f), rimCell));   // 0.9y nearer
    }

    // Who has to start the fight: with only NPCs (or nobody) in the party, whoever reaches the idle boss pulls it.
    t.True("a boss nobody is fighting, and no other player to pull it: this character pulls", UptimeTargeting.Pulls(hasModule: true, targetInCombat: false, otherPlayers: 0));
    t.True("once the boss is in combat it goes back to its band", !UptimeTargeting.Pulls(hasModule: true, targetInCombat: true, otherPlayers: 0));
    t.True("a party with another player leaves the pull to them", !UptimeTargeting.Pulls(hasModule: true, targetInCombat: false, otherPlayers: 1));
    t.True("and trash with no module is not charged into", !UptimeTargeting.Pulls(hasModule: false, targetInCombat: false, otherPlayers: 0));

    // The walk to an object the fight needs clicked: to within reach of it, replacing uptime; never in a solo duty.
    {
        var vessel = new Actor(3ul, 0x1BAFu, -1, "Empty Vessel", 0u, ActorType.Enemy, new Vector4(246.4f, 0f, -73.6f, 0f), hitboxRadius: 0.5f);
        var go = UptimeTargeting.InteractGoal(vessel, soloDuty: false);
        t.True("an object to click is walked to", go is { } g && g.Target == vessel.Position && MathF.Abs(g.Range - 2.5f) < 0.001f);
        t.True("from ten yalms out the walk has ground to cover", go is { } g2 && g2.ExcessRange(new WPos(236.4f, -73.6f)) > 0f);
        t.True("and within reach it is done", go is { } g3 && g3.ExcessRange(new WPos(248.4f, -73.6f)) == 0f);
        t.True("not in a solo duty, which is played by hand", UptimeTargeting.InteractGoal(vessel, soloDuty: true) == null);
        t.True("nor with nothing named", UptimeTargeting.InteractGoal(null, soloDuty: false) == null);
    }

    // How far a boss in the open is walked to.
    t.True("a boss in the open is walked to from inside the plain leash only", UptimeTargeting.LeashFor(30f, followedOpenFieldBoss: false) == 30f);
    t.True("one the toon was already on is followed twice as far (Frostmane's 26y charge)", UptimeTargeting.LeashFor(30f, followedOpenFieldBoss: true) == 60f);

    // A floor too big to search every frame: the route search stops a dodge's reach from the player, and goes on to the
    // whole floor only when nothing nearer will do (Provenance Watcher, 2026-12-12: 27-40ms a frame while in danger).
    {
        var middle = new WPos(0f, 0f);
        AIHints Big(float zoneRadius, double firesIn)
        {
            var h = new AIHints { Center = middle, Bounds = new ArenaBoundsCircle(80f), PlayerPosition = middle };
            h.AddForbiddenZone(new AOEShapeCircle(zoneRadius), middle, default, now.AddSeconds(firesIn));
            return h;
        }

        var whole = new RouteGrid(Big(10f, 3d), now.AddSeconds(5d), middle, 1f, 1f, now, ArenaPathfinder.DefaultMoveSpeed);
        var near = new RouteGrid(Big(10f, 3d), now.AddSeconds(5d), middle, 1f, 1f, now, ArenaPathfinder.DefaultMoveSpeed, default, ArenaPathfinder.DodgeReach);
        near.TryCellOf(new WPos(25f, 0f), out var nx, out var nz);
        near.TryCellOf(new WPos(70f, 0f), out var fx, out var fz);
        t.True("inside its reach the near search prices ground as the whole one does", near.CostAt(nx, nz) == whole.CostAt(nx, nz) && !float.IsInfinity(near.CostAt(nx, nz)));
        t.True("past it nothing is reached, where the whole search reaches everything", float.IsInfinity(near.CostAt(fx, fz)) && !float.IsInfinity(whole.CostAt(fx, fz)));

        var small = ArenaPathfinder.Solve(Big(10f, 3d), now, horizonSeconds: 5f, safetyMargin: 1f);
        t.True($"a circle underfoot on an 80y floor is left by the nearest way ({(small.Target - middle).Length():0.0}y)", small.NeedToMove && small.Found && (small.Target - middle).Length() is > 10.9f and < 14f);

        var huge = ArenaPathfinder.Solve(Big(60f, 30d), now, horizonSeconds: 40f, safetyMargin: 1f);
        t.True($"one wider than the reach is still left: the whole floor is searched when nothing near is clear ({(huge.Target - middle).Length():0.0}y)", huge.NeedToMove && huge.Found && (huge.Target - middle).Length() > 60.9f);
    }

    // Who walks to uptime at all. Solo, a caster only dodges; a solo duty is dodge-only for everyone.
    t.True("a caster in a group walks its band", UptimeTargeting.Walks(Role.Ranged, soloDuty: false, groupMembers: 3));
    t.True("and so does one with a Trust or Duty Support party (The Porta Decumana, 2026-09-27)", UptimeTargeting.Walks(Role.Ranged, soloDuty: false, groupMembers: 3));
    t.True("a caster alone only dodges", !UptimeTargeting.Walks(Role.Ranged, soloDuty: false, groupMembers: 0));
    t.True("nor does a healer alone", !UptimeTargeting.Walks(Role.Healer, soloDuty: false, groupMembers: 0));
    t.True("nor anyone whose role is unknown", !UptimeTargeting.Walks(Role.None, soloDuty: false, groupMembers: 0));
    t.True("a melee alone still closes to reach", UptimeTargeting.Walks(Role.Melee, soloDuty: false, groupMembers: 0));
    t.True("and so does a tank", UptimeTargeting.Walks(Role.Tank, soloDuty: false, groupMembers: 0));
    t.True("in a solo duty a melee or tank walks to the boss (A Requiem for Heroes, 2026-09-30)", UptimeTargeting.Walks(Role.Melee, soloDuty: true, groupMembers: 0)
        && UptimeTargeting.Walks(Role.Tank, soloDuty: true, groupMembers: 0));
    t.True("a ranged one only dodges there, group or not", !UptimeTargeting.Walks(Role.Ranged, soloDuty: true, groupMembers: 3)
        && !UptimeTargeting.Walks(Role.Healer, soloDuty: true, groupMembers: 0));
    t.True("a role-play kit decides the role by its reach: Hien's is melee", UptimeTargeting.KitRole(Role.Ranged, 3f) == Role.Melee);
    t.True("Y'shtola's ranged", UptimeTargeting.KitRole(Role.Tank, 25f) == Role.Ranged);
    t.True("and with no kit the job's role stands", UptimeTargeting.KitRole(Role.Healer, 0f) == Role.Healer);
    // positionals: a mob attacking you turns to face you, so its rear is never reachable (The Will of the Moon,
    // 2026-09-30: a ninja circled Sadu for 28.7s)
    var sadu = new Actor(0x4000000A7, 0xA7u, 0, "Sadu", 0, ActorType.Enemy, new Vector4(0, 0, 0, 0));
    sadu.TargetID = 0x100000A8;
    t.True("the mob on you: no side is worth walking to", UptimeTargeting.PositionalWorthWalking(Positional.Rear, sadu, 0x100000A8) == Positional.Any);
    sadu.TargetID = 0x100000A9;
    t.True("someone else holding it: the rear stands", UptimeTargeting.PositionalWorthWalking(Positional.Rear, sadu, 0x100000A8) == Positional.Rear);
    t.True("and so does a flank", UptimeTargeting.PositionalWorthWalking(Positional.Flank, sadu, 0x100000A8) == Positional.Flank);

    // The range band: move only when outside [min, max], walk to preferred, stop within a yalm of it, and when too
    // close walk straight out. Everything below is measured from the hitbox edge.
    {
        t.True("the backline stops within a yalm of twelve", RangeBand.Ranged.Normalized().StopWindow == (11f, 13f));
        t.True("melee within a yalm of one and a half", RangeBand.Melee.Normalized().StopWindow == (0.5f, 2.5f));
        t.Eq("a preferred distance outside the band is brought inside it", new RangeBand(8f, 40f, 15f).Normalized().Preferred, 14f);
        t.Eq("and kept a yalm off the floor, so arriving never lands outside it", new RangeBand(8f, 8.2f, 15f).Normalized().Preferred, 9f);
        t.True("a minimum dragged up to the maximum still leaves a yalm to stand in",
            new RangeBand(15f, 12f, 15f).Normalized() is { Min: 14f, Max: 15f });

        var bossAt = new WPos(0f, 0f);
        var lord = new Actor(0x31, 0x100u, 0, "boss", 0u, ActorType.Enemy, new Vector4(0f, 0f, 0f, 0f), 1f);
        float Edge(WPos p) => (p - bossAt).Length() - lord.HitboxRadius;

        // A walk of half a yalm a frame, re-solved every frame, the way the plugin drives it. Returns where it ends.
        (WPos End, int Frames) Walk(WPos from, Role role, RangeBand band, bool casting = false, int frames = 400)
        {
            var walk = new BandWalk();
            var at = from;
            for (var i = 0; i < frames; ++i)
            {
                var goal = walk.Apply(UptimeGoal.For(lord, role, band: band), at, casting);
                var h = new AIHints { Center = bossAt, Bounds = new ArenaBoundsSquare(40f), PlayerPosition = at };
                var spot = ArenaPathfinder.Solve(h, now, goal: goal, moveSpeed: ArenaPathfinder.DefaultMoveSpeed);
                if (!spot.NeedToMove)
                    return (at, i);
                var step = spot.Target - at;
                at = step.Length() <= 0.5f ? spot.Target : at + (step.Normalized() * 0.5f);
            }
            return (at, frames);
        }

        var outOfRange = Walk(new WPos(0f, 25f), Role.Ranged, RangeBand.Ranged);
        t.True($"a caster out of range walks back to preferred, not to the edge it crosses (stopped at {Edge(outOfRange.End):0.0}y)",
            Edge(outOfRange.End) >= 11f && Edge(outOfRange.End) <= 13f);

        var close = Walk(new WPos(0f, 3f), Role.Ranged, RangeBand.Ranged);
        t.True($"a caster too close walks out to preferred (stopped at {Edge(close.End):0.0}y)", Edge(close.End) >= 11f && Edge(close.End) <= 13f);
        // straight out to within the solver's grid: the ring cell nearest the line can sit up to half a cell's diagonal
        // off it, and the grid is not aligned to whole yalms (it starts at the arena's centre minus its radius)
        t.True($"straight out from the boss's centre (x {close.End.X:0.00} off the line)", MathF.Abs(close.End.X) <= 0.71f && close.End.Z > 0f);

        t.Eq("a caster inside the band but off preferred is left alone", Walk(new WPos(0f, 15f), Role.Ranged, RangeBand.Ranged).Frames, 0);
        t.Eq("as is one on the very edge of it", Walk(new WPos(0f, 16f), Role.Ranged, RangeBand.Ranged).Frames, 0);

        var meleeIn = Walk(new WPos(0f, 7f), Role.Melee, RangeBand.Melee);
        t.True($"melee out of reach walk in to a yalm and a half (stopped at {Edge(meleeIn.End):0.0}y)", Edge(meleeIn.End) >= 0.5f && Edge(meleeIn.End) <= 2.5f);
        t.Eq("melee within three yalms are left alone", Walk(new WPos(0f, 3.8f), Role.Melee, RangeBand.Melee).Frames, 0);
        t.Eq("and so are melee standing on the boss", Walk(new WPos(0f, 0.3f), Role.Melee, RangeBand.Melee).Frames, 0);

        // Casting: a walk may not start for a small drift, only for a large one.
        var ranged = UptimeGoal.For(lord, Role.Ranged);
        var casting = new BandWalk();
        casting.Apply(ranged, new WPos(0f, 17f), casting: true);          // a yalm out
        t.True("a yalm out of band does not start a walk mid-cast", !casting.Walking && !casting.MayStartDuringCast);
        casting.Apply(ranged, new WPos(0f, 19f), casting: true);          // three out
        t.True("three yalms out does, and may steer through the cast", casting.Walking && casting.MayStartDuringCast);
        var started = new BandWalk();
        started.Apply(ranged, new WPos(0f, 17f), casting: false);
        started.Apply(ranged, new WPos(0f, 16.8f), casting: true);
        t.True("a walk already under way is not forgotten because a cast began", started.Walking && !started.MayStartDuringCast);
        started.Apply(ranged, new WPos(0f, 15f), casting: false);         // edge fourteen: inside the band, past the window
        t.True("and once the cast ends it carries on to preferred rather than stopping at the edge", started.Walking);
        started.Apply(ranged, new WPos(0f, 13f), casting: false);         // edge twelve
        t.True("stopping when it gets there", !started.Walking);

        // Mechanic dodges come first: the walk never ends inside a telegraph, and gives way to it.
        var fire = new AIHints { Center = bossAt, Bounds = new ArenaBoundsSquare(40f), PlayerPosition = new WPos(0f, 3f) };
        fire.AddForbiddenZone(new AOEShapeCircle(4f), new WPos(0f, 13f), default, now.AddSeconds(2d));
        var burning = new BandWalk();
        var outward = ArenaPathfinder.Solve(fire, now, goal: burning.Apply(ranged, new WPos(0f, 3f), casting: false), moveSpeed: ArenaPathfinder.DefaultMoveSpeed);
        t.True($"a walk out whose straight line ends in a telegraph goes somewhere else on the ring ({outward.Target.X:0.0},{outward.Target.Z:0.0})",
            (outward.Target - new WPos(0f, 13f)).Length() > 4f);
        var inside = new AIHints { Center = bossAt, Bounds = new ArenaBoundsSquare(40f), PlayerPosition = new WPos(0f, 25f) };
        inside.AddForbiddenZone(new AOEShapeCircle(5f), new WPos(0f, 25f), default, now.AddSeconds(1d));
        var dodge = ArenaPathfinder.Solve(inside, now, goal: new BandWalk().Apply(ranged, new WPos(0f, 25f), casting: false), moveSpeed: ArenaPathfinder.DefaultMoveSpeed);
        t.True("and standing in one, the dodge wins over the band", dodge.NeedToMove && !inside.InImminentDanger(dodge.Target, now.AddSeconds(3d), 0f));
        var resumed = new BandWalk();
        resumed.Apply(ranged, new WPos(0f, 25f), casting: false);
        resumed.Apply(ranged, new WPos(6f, 24f), casting: false);          // wherever the dodge put it
        t.True("with the walk still under way afterwards, to resume", resumed.Walking);
    }

    // Casters stay with the group. A minimum measured from the boss alone ran casters away from their own party: the
    // melee stack on the boss, the boss steps toward the group, the caster is under its minimum and walks out, and the
    // boss follows. The user, 2026-09-25: "ranged and casters need to stay with the group, not continue to run away
    // from the group to maintain min distance."
    {
        var ranged = RangeBand.Ranged;
        t.True("with the group on the boss, the minimum comes in to meet it", ranged.FollowGroup(2f).Normalized() is { Min: 2f, Max: 15f });
        t.True("and so does where a walk stops", ranged.FollowGroup(2f).Normalized().StopWindow == (2f, 4f));
        t.True("with the group out at range, a caster keeps to the group", ranged.FollowGroup(10f).Normalized() is { Min: 8f, Preferred: 10f });
        t.True("a group out of range is not followed out of it", ranged.FollowGroup(20f) == ranged);
        t.True("and with nobody else to go by, the band is as set", ranged.FollowGroup(null) == ranged);

        var centre = new WPos(0f, 0f);
        t.Eq("the group's distance is its median member's, from the hitbox edge",
            RangeBand.GroupDistance([new WPos(0f, 2f), new WPos(0f, 3f), new WPos(0f, 13f)], centre, 1f), 2f);
        t.Eq("so one member off at a spread marker does not drag it",
            RangeBand.GroupDistance([new WPos(0f, 2f), new WPos(0f, 2f), new WPos(0f, 40f)], centre, 1f), 1f);
        t.Eq("an even count takes the middle two", RangeBand.GroupDistance([new WPos(0f, 3f), new WPos(0f, 5f)], centre, 1f), 3f);
        t.Eq("someone inside the hitbox counts as on it", RangeBand.GroupDistance([new WPos(0f, 0.5f)], centre, 1f), 0f);
        t.True("and nobody else means no answer", RangeBand.GroupDistance([], centre, 1f) == null);

        // the whole thing, re-solved every frame the way the plugin drives it
        var groupLord = new Actor(0x41, 0x100u, 0, "boss", 0u, ActorType.Enemy, new Vector4(0f, 0f, 0f, 0f), 1f);
        WPos[] meleeStack = [new WPos(0.5f, 3f), new WPos(-0.5f, 3f), new WPos(0f, 3.5f)];   // edge two-ish, on the boss
        var groupBand = RangeBand.Ranged.FollowGroup(RangeBand.GroupDistance(meleeStack, centre, groupLord.HitboxRadius));
        float EdgeOf(WPos p) => (p - centre).Length() - groupLord.HitboxRadius;
        (WPos End, int Frames) WalkWithGroup(WPos from)
        {
            var walk = new BandWalk();
            var at = from;
            for (var i = 0; i < 400; ++i)
            {
                var goal = walk.Apply(UptimeGoal.For(groupLord, Role.Ranged, band: groupBand), at, casting: false);
                var h = new AIHints { Center = centre, Bounds = new ArenaBoundsSquare(40f), PlayerPosition = at };
                var spot = ArenaPathfinder.Solve(h, now, goal: goal, moveSpeed: ArenaPathfinder.DefaultMoveSpeed);
                if (!spot.NeedToMove)
                    return (at, i);
                var step = spot.Target - at;
                at = step.Length() <= 0.5f ? spot.Target : at + (step.Normalized() * 0.5f);
            }
            return (at, 400);
        }

        t.Eq("a caster standing with the melee stack stays there", WalkWithGroup(new WPos(0f, 5f)).Frames, 0);
        t.Eq("and does not back off when the boss steps into the group", WalkWithGroup(new WPos(0f, 3.2f)).Frames, 0);
        var drifted = WalkWithGroup(new WPos(0f, 22f));
        var withGroup = groupBand.Normalized().StopWindow;
        t.True($"a caster out of range walks back to the group, not to twelve yalms (stopped at {EdgeOf(drifted.End):0.00}y, window {withGroup.Low:0.00}-{withGroup.High:0.00})",
            EdgeOf(drifted.End) >= withGroup.Low - 0.01f && EdgeOf(drifted.End) <= withGroup.High + 0.01f && withGroup.High < 5f);
    }

    // The route grids of one solve share one measurement of which zones touch which cell (AIHints.ZoneTouches):
    // Elm Gigas, 2026-09-26, seven grids re-measuring 32 capsules were 34ms of a 36ms solve. The risk is a stale
    // answer, so: a zone added after a solve, and a same-sized zone list after Clear, are both measured afresh.
    {
        var h = new AIHints { Center = new WPos(0f, 0f), Bounds = new ArenaBoundsCircle(30f), PlayerPosition = new WPos(0f, 0f) };
        h.AddForbiddenZone(new AOEShapeCircle(6f), new WPos(0f, 0f), default, now.AddSeconds(3d));
        var first = ArenaPathfinder.Solve(h, now, horizonSeconds: 5f, safetyMargin: 1f);
        t.True("standing in a zone, the solve moves", first.NeedToMove && first.Found);

        // a second zone over the spot the first solve chose, added to the same hints
        h.AddForbiddenZone(new AOEShapeCircle(5f), first.Target, default, now.AddSeconds(3d));
        var added = ArenaPathfinder.Solve(h, now, horizonSeconds: 5f, safetyMargin: 1f);
        t.True($"a zone added after a solve is seen by the next one ({(added.Target - first.Target).Length():0.0}y from the covered spot)",
            added.Found && (added.Target - first.Target).Length() >= 5f);

        // after Clear, the same number of zones with a bigger reach
        h.Clear();
        h.PlayerPosition = new WPos(0f, 0f);
        h.AddForbiddenZone(new AOEShapeCircle(12f), new WPos(0f, 0f), default, now.AddSeconds(3d));
        h.AddForbiddenZone(new AOEShapeCircle(5f), new WPos(25f, 0f), default, now.AddSeconds(3d));
        var fresh = ArenaPathfinder.Solve(h, now, horizonSeconds: 5f, safetyMargin: 1f);
        t.True($"and after Clear, a new list of the same size is measured afresh ({fresh.Target.ToVec2().Length():0.0}y out of a 12y circle)",
            fresh.Found && fresh.Target.ToVec2().Length() >= 12f);

        // ... and after Clear with nothing left at all. The cached zone list was emptied but not the per-cell answers,
        // so zero zones "matched" zero and the old answers came back, pointing at zones that no longer existed. With
        // no zones the grid is built only for a character off the floor -- knocked out, or in a barrier margin -- so
        // it threw ArgumentOutOfRangeException every frame someone stood there (the roommate's box, 2026-09-27).
        var outside = new WPos(0f, 32f);
        h.Clear();
        h.PlayerPosition = outside;
        h.AddForbiddenZone(new AOEShapeCircle(6f), new WPos(0f, 22f), default, now.AddSeconds(3d));
        ArenaPathfinder.Solve(h, now, horizonSeconds: 5f, safetyMargin: 1f);
        h.Clear();
        h.PlayerPosition = outside;
        var quiet = default(SafeSpot);
        var threw = false;
        try
        {
            quiet = ArenaPathfinder.Solve(h, now, horizonSeconds: 5f, safetyMargin: 1f);
        }
        catch (ArgumentOutOfRangeException)
        {
            threw = true;
        }
        t.True("and after Clear with no zones left, a character off the floor is walked back in instead of throwing", !threw && quiet.Found);
    }

    // Never walk into a hit to escape a later one. Alabaster Blade, 2026-09-26: four Occult Aero lines boxed Korha
    // into a 10x10 pocket, firing in 0.7s; a tornado landed on the pocket, firing in 4.7s; and the dodge walked
    // thirteen yalms across a line to get clear of the tornado and was mid-line when it fired.
    {
        var h = new AIHints { Center = new WPos(0f, 0f), Bounds = new ArenaBoundsCircle(30f), PlayerPosition = new WPos(0f, 0f) };
        var linesFire = now.AddSeconds(0.6d);
        h.AddForbiddenZone(new AOEShapeRect(50f, 5f), new WPos(-25f, 10f), 90f.Degrees(), linesFire);    // z 5..15
        h.AddForbiddenZone(new AOEShapeRect(50f, 5f), new WPos(-25f, -10f), 90f.Degrees(), linesFire);   // z -15..-5
        h.AddForbiddenZone(new AOEShapeRect(50f, 5f), new WPos(-10f, -25f), 0f.Degrees(), linesFire);    // x -15..-5
        h.AddForbiddenZone(new AOEShapeRect(50f, 5f), new WPos(10f, -25f), 0f.Degrees(), linesFire);     // x 5..15
        h.AddForbiddenZone(new AOEShapeCircle(7f), new WPos(0f, 0f), default, now.AddSeconds(4.5d));    // the tornado, over the pocket
        var boxed = ArenaPathfinder.Solve(h, now, horizonSeconds: 5f, safetyMargin: 1f, moveSpeed: ArenaPathfinder.DefaultMoveSpeed, clearanceLead: 1f);
        t.True($"boxed in by lines about to fire, the dodge does not walk across one to escape a later hit (answer {boxed.Target.X:0.0},{boxed.Target.Z:0.0}, move={boxed.NeedToMove})",
            !boxed.NeedToMove || (MathF.Abs(boxed.Target.X) < 5f && MathF.Abs(boxed.Target.Z) < 5f));

        // once the lines have gone off, the tornado is dodged with seconds to spare
        h.Clear();
        h.PlayerPosition = new WPos(0f, 0f);
        h.AddForbiddenZone(new AOEShapeCircle(7f), new WPos(0f, 0f), default, now.AddSeconds(3.8d));
        var after = ArenaPathfinder.Solve(h, now, horizonSeconds: 5f, safetyMargin: 1f, moveSpeed: ArenaPathfinder.DefaultMoveSpeed, clearanceLead: 1f);
        t.True($"and once they have fired, it leaves the tornado ({after.Target.ToVec2().Length():0.0}y out of a 7y circle)",
            after.NeedToMove && after.Found && after.Target.ToVec2().Length() >= 7f);

        // leaving what you are standing in is still an escape, even when every way out crosses it
        h.Clear();
        h.PlayerPosition = new WPos(0f, 0f);
        h.AddForbiddenZone(new AOEShapeCircle(4f), new WPos(0f, 0f), default, now.AddSeconds(0.9d));
        var escape = ArenaPathfinder.Solve(h, now, horizonSeconds: 5f, safetyMargin: 1f, moveSpeed: ArenaPathfinder.DefaultMoveSpeed, clearanceLead: 1f);
        t.True($"and a circle about to go off underfoot is still escaped ({escape.Target.ToVec2().Length():0.0}y out)",
            escape.NeedToMove && escape.Found && escape.Target.ToVec2().Length() >= 4f);

        // ground already live is crossed at a price, not refused: a puddle ringing the character is stepped over to escape
        // a circle about to fire underfoot, rather than holding inside the circle
        h.Clear();
        h.PlayerPosition = new WPos(0f, 0f);
        h.AddForbiddenZone(new AOEShapeCircle(6f), new WPos(0f, 0f), default, now.AddSeconds(3d));
        h.AddForbiddenZone(new AOEShapeDonut(6f, 9f), new WPos(0f, 0f), default, now.AddSeconds(-1d));
        var over = ArenaPathfinder.Solve(h, now, horizonSeconds: 5f, safetyMargin: 1f, moveSpeed: ArenaPathfinder.DefaultMoveSpeed, clearanceLead: 1f);
        t.True($"and a live puddle is stepped over to escape a circle about to fire ({over.Target.ToVec2().Length():0.0}y out, move={over.NeedToMove})",
            over.NeedToMove && over.Found && over.Target.ToVec2().Length() >= 9f);
    }

    // A module can hold uptime for a mechanic (AIHints.UptimeHeld) -- only for the frame it says so.
    {
        var held = new AIHints { UptimeHeld = true };
        held.Clear();
        t.True("holding uptime is per frame: Clear lets go of it", !held.UptimeHeld);
    }

    // Stand near a point: every healer dead and a Phoenix Down that reaches fifteen yalms. The request becomes the
    // uptime goal -- a point, no hitbox, no band -- so the character walks into range of the corpse and stays there
    // instead of being pulled back to the boss. Appalling Behavior, 2026-09-25: the one toon able to Phoenix Down
    // was out of range, and the corpse lay there for three and a half minutes.
    {
        var corpse = new WPos(0f, 20f);
        var near = new UptimeGoal(corpse, default, 12f);
        (WPos End, int Frames) WalkTo(WPos from, Action<AIHints>? danger = null)
        {
            var at = from;
            for (var i = 0; i < 400; ++i)
            {
                var h = new AIHints { Center = new WPos(0f, 0f), Bounds = new ArenaBoundsCircle(30f), PlayerPosition = at };
                danger?.Invoke(h);
                var spot = ArenaPathfinder.Solve(h, now, goal: near, moveSpeed: ArenaPathfinder.DefaultMoveSpeed);
                if (!spot.NeedToMove)
                    return (at, i);
                var step = spot.Steer - at;
                at = step.Length() <= 0.5f ? spot.Steer : at + (step.Normalized() * 0.5f);
            }
            return (at, 400);
        }

        var walked = WalkTo(new WPos(0f, -8f));
        t.True($"a toon 28y from the corpse walks into Phoenix Down range and stops there ({(walked.End - corpse).Length():0.0}y)",
            walked.Frames > 0 && (walked.End - corpse).Length() <= 12.01f && (walked.End - corpse).Length() >= 10f);
        t.Eq("one already in range stays where it is", WalkTo(new WPos(3f, 12f)).Frames, 0);

        // danger still wins: with a puddle about to go off across the way, the walk waits for it rather than cutting
        // through -- the same rule as any walk back to uptime, and it resumes the frame the ground clears
        var burning = WalkTo(new WPos(0f, -8f), h => h.AddForbiddenZone(new AOEShapeCircle(8f), new WPos(0f, 9f), default, now.AddSeconds(3d)));
        t.True("and a telegraph across the way is waited out, not walked through", burning.Frames == 0 && burning.End == new WPos(0f, -8f));
    }

    // inside the band every cell is equally good for uptime, so the dodge spends its budget on safety. This goal is
    // built by hand and so has no floor; the one UptimeGoal.For gives a backline job does (see the caster tests).
    var caster = new UptimeGoal(boss, default, 15f);
    t.Near("with no floor, dead on the boss is inside a caster's band", caster.ExcessRange(boss), 0f);
    t.Near("so is 14 yalms out", caster.ExcessRange(new WPos(0f, 14f)), 0f);
    t.Near("the band edge is still inside it", caster.ExcessRange(new WPos(0f, 15f)), 0f);
    t.Near("and 20 yalms is five outside", caster.ExcessRange(new WPos(0f, 20f)), 5f);

    // the point of the change: a caster dodging a small AOE must not be dragged to the boss to do it
    var hints = new AIHints { Center = boss, Bounds = new ArenaBoundsCircle(30f), PlayerPosition = new WPos(0f, 12f) };
    hints.AddForbiddenZone(new AOEShapeCircle(3f), new WPos(0f, 12f), default, now.AddSeconds(2));
    var dodged = ArenaPathfinder.Solve(hints, now, 5f, 1f, 0f, caster);
    t.True("a caster dodges somewhere", dodged.Found);
    var moved = (dodged.Target - new WPos(0f, 12f)).Length();
    t.True("and does not cross the arena to do it", moved < 8f);
    t.Near("staying within its own band", caster.ExcessRange(dodged.Target), 0f, 0.01f);
    t.True("without being pulled into the boss's lap", (dodged.Target - boss).Length() > 6f);

    // melee still closes: outside the band, the pull is real
    var melee = new UptimeGoal(boss, default, 2.6f);
    var far = new AIHints { Center = boss, Bounds = new ArenaBoundsCircle(30f), PlayerPosition = new WPos(0f, 20f) };
    var back = ArenaPathfinder.Solve(far, now, 5f, 1f, 0f, melee);
    t.True("a melee out of range walks back in", back.NeedToMove);
    t.True("all the way to melee range", (back.Target - boss).Length() <= 2.6f + 1.5f);

    // and a caster at the same distance is already where it wants to be
    var casterFar = ArenaPathfinder.Solve(
        new AIHints { Center = boss, Bounds = new ArenaBoundsCircle(30f), PlayerPosition = new WPos(0f, 12f) },
        now, 5f, 1f, 0f, caster);
    t.True("a caster at 12 yalms has nothing to walk back for", !casterFar.NeedToMove);
}

t.Section("Arena footprint (no-module fallback bounds)");
{
    // The reported failure: with no boss module the dodge gets a fixed box centred on the player -- BMR a
    // 60x60 square, Minerva a 30y circle. Standing at a platform edge, half that box hangs over the drop,
    // so the far side of an edge-hugging AOE looks like clear ground and the character is steered off.
    var fp = new ArenaFootprint();
    t.True("nothing observed yet means no estimate", !fp.TryEstimate(out _, out _));

    // one actor parked in a corner is not an arena
    for (var i = 0; i < ArenaFootprint.MinSamples; ++i)
        fp.Observe(new WPos(100f, 100f));
    t.True("samples all in one spot stay untrusted", !fp.TryEstimate(out _, out _));

    // a real fight: a 20y-radius platform centred at (100, 100), people spread across it
    var arena = new ArenaFootprint();
    for (var i = 0; i < 36; ++i)
    {
        var a = (i * 10f).Degrees();
        arena.Observe(new WPos(100f, 100f) + (a.ToDirection() * 18f));
    }

    t.True("a fight's worth of samples is an estimate", arena.TryEstimate(out var center, out var bounds));
    t.Near("centred on the arena, not on anyone in it", center.X, 100f, 0.5f);
    t.Near("and on its Z too", center.Z, 100f, 0.5f);
    // 18y of spread each way plus the 2y margin -- Radius is the circumradius, so check the extent itself
    t.Near("extent tracks the observed spread plus a small margin", ((ArenaBoundsRect)bounds).HalfWidth, 20f, 0.5f);

    // The whole point. Standing at the east edge, a dodge 12y further east is over the drop. The estimate
    // knows where the platform ends because nobody has ever stood out there; the player-centred fallback
    // has no idea and calls it clear ground.
    var atEdge = new WPos(118f, 100f);
    var overTheDrop = new WPos(130f, 100f);
    t.True("standing at the edge is still inside the estimate", bounds.Contains(center, atEdge));
    t.True("a dodge past the edge is not", !bounds.Contains(center, overTheDrop));

    var blind = new ArenaBoundsCircle(30f);
    t.True("the player-centred fallback would have walked you off it", blind.Contains(atEdge, overTheDrop));

    // a different storey is not this arena
    var storeys = new ArenaFootprint();
    for (var i = 0; i < 36; ++i)
        storeys.Observe(new WPos(100f + (i * 3f), 100f), dy: 40f);
    t.True("samples on another floor are ignored", !storeys.TryEstimate(out _, out _));
    t.Eq("and never counted", storeys.Samples, 0);

    // zone change forgets the last arena
    arena.EnterZone(1);
    arena.EnterZone(2);
    t.True("a new zone starts from nothing", !arena.TryEstimate(out _, out _));
}

t.Section("Line-of-sight safe zones");
{
    // Treno's mechanic in miniature: a boss at the centre, boulders around it, each casting a shadow you can
    // hide in. Check() has always known about all of them; the drawing only ever showed the first.
    var origin = new WPos(84f, 370f);
    Shape[] shadows =
    [
        new DonutSegmentHA(origin, 6f, 30f, 0f.Degrees(), 20f.Degrees()),
        new DonutSegmentHA(origin, 6f, 30f, 90f.Degrees(), 20f.Degrees()),
        new DonutSegmentHA(origin, 6f, 30f, 180f.Degrees(), 20f.Degrees()),
    ];
    var safe = new AOEShapeCustom(origin, shadows, invertForbiddenZone: true);
    t.Eq("every blocker's shadow is drawable", safe.Contours(origin, default).Count, 3);

    // inverted: the safe zone is the shadows, so standing in one must NOT be flagged, and open ground must be
    t.True("standing in a shadow is safe", !safe.Check(origin + new WDir(0f, 12f), origin, default));
    t.True("standing in the open is not", safe.Check(origin + new WDir(12f, 12f), origin, default));

    // the field must have a gradient, or the dodge knows it is unsafe without knowing which way to walk
    var field = safe.Distance(origin, default);
    var inShadow = origin + new WDir(0f, 12f);              // inside the 90-degree shadow
    var justOutside = origin + new WDir(5f, 11f);           // open ground, near that shadow's edge
    var farAway = origin + new WDir(12f, -12f);             // open ground, far from every shadow
    // negative is forbidden (ShapeDistance.Contains), so on an inverted zone the shadows read positive
    t.True("safe ground reads as safe", field.Distance(inShadow) > 0f);
    t.True("open ground reads as forbidden", field.Distance(justOutside) <= 0f);
    t.True("the field deepens away from cover", field.Distance(farAway) < field.Distance(justOutside));

    // an annular sector is concave: a fan from vertex 0 would cover the hollow, ear clipping must not
    var sector = new DonutSegmentHA(origin, 6f, 30f, 0f.Degrees(), 20f.Degrees()).ContourWorld();
    var tris = EarClip.Triangulate(sector);
    t.Eq("triangulating a sector yields n-2 triangles", tris.Count, sector.Count - 2);
    var area = 0f;
    foreach (var (a, b, c) in tris)
        area += MathF.Abs(((sector[b].X - sector[a].X) * (sector[c].Z - sector[a].Z)) - ((sector[b].Z - sector[a].Z) * (sector[c].X - sector[a].X))) * 0.5f;
    // true area of a 40-degree slice of a 6..30 ring, which a fan across the hollow would badly overshoot
    t.Near("triangles cover the ring slice, not the hole", area, MathF.PI * (30f * 30f - 6f * 6f) * (40f / 360f), 12f);
}

t.Section("Custom shapes + arenas");
{
    // Shape containment: a rotated-agnostic square, a regular polygon, and a cross
    var square = new Square(new WPos(0, 0), 10f);
    t.True("square contains an interior point", square.Contains(new WPos(5, -5)));
    t.True("square excludes an exterior point", !square.Contains(new WPos(11, 0)));
    var hexagon = new Polygon(new WPos(0, 0), 10f, 6);
    t.True("polygon contains its centre", hexagon.Contains(new WPos(0, 0)));
    t.True("polygon excludes a far point", !hexagon.Contains(new WPos(20, 20)));
    var cross = new Cross(new WPos(0, 0), 10f, 2f);
    t.True("cross contains a point on its arm", cross.Contains(new WPos(0, 8)));
    t.True("cross excludes a diagonal gap", !cross.Contains(new WPos(8, 8)));

    // ArenaBoundsCustom: a 20y square field with a 5y circular pit in the middle
    var bounds = new ArenaBoundsCustom([new Square(new WPos(100, 100), 20f)], [new Circle(new WPos(100, 100), 5f)]);
    t.True("inside the field, outside the pit -> contained", bounds.Contains(new WPos(100, 100), new WPos(112, 100)));
    t.True("inside the central pit -> not contained", !bounds.Contains(new WPos(100, 100), new WPos(100, 100)));
    t.True("outside the field -> not contained", !bounds.Contains(new WPos(100, 100), new WPos(125, 100)));

    // AOEShapeCustom: union of two circles minus a smaller one, plus the inverted variant
    var custom = new AOEShapeCustom([new Circle(new WPos(0, 0), 6f), new Circle(new WPos(20, 0), 6f)], [new Circle(new WPos(0, 0), 2f)]);
    t.True("custom AOE hits inside the second circle", custom.Check(new WPos(20, 0), default, default));
    t.True("custom AOE misses between the circles", !custom.Check(new WPos(10, 0), default, default));
    t.True("custom AOE difference carves out the centre", !custom.Check(new WPos(0, 0), default, default));
    var inverted = new AOEShapeCustom([new Circle(new WPos(0, 0), 6f)], invertForbiddenZone: true);
    t.True("inverted custom AOE is safe inside, dangerous outside", inverted.Check(new WPos(50, 50), default, default) && !inverted.Check(new WPos(0, 0), default, default));

    // more operand shapes: ellipse, donut segment, capsule
    var ellipse = new Ellipse(new WPos(0, 0), 10f, 4f, 24);
    t.True("ellipse contains a point along its long axis", ellipse.Contains(new WPos(9, 0)));
    t.True("ellipse excludes a point along its short axis past the radius", !ellipse.Contains(new WPos(0, 5)));
    var seg = new DonutSegmentHA(new WPos(0, 0), 5f, 10f, 0f.Degrees(), 45f.Degrees()); // sector facing +Z (south)
    t.True("donut segment contains a ring point in-sector", seg.Contains(new WPos(0, 7)));
    t.True("donut segment excludes a point inside the inner hole", !seg.Contains(new WPos(0, 3)));
    t.True("donut segment excludes a point out of the sector", !seg.Contains(new WPos(0, -7)));
    var capsule = new Capsule(new WPos(0, 0), 10f, 2f, 16); // core segment ±10 along +Z, radius 2
    t.True("capsule contains a point near its core", capsule.Contains(new WPos(1, 5)));
    t.True("capsule excludes a point beyond its rounded end", !capsule.Contains(new WPos(0, 13)));
}

// ---------------------------------------------------------------------------
// 9c-quater. GameSync data spine: party slots + class/role (drives Raid.* + role logic)
// ---------------------------------------------------------------------------
t.Section("Party + class/role sync");
{
    var ws = new WorldState(10_000_000, "test");
    ws.Execute(new WorldState.OpFrameStart(Frame(ws, 0, 0f), TimeSpan.Zero));
    const ulong tank = 0x10000001, healer = 0x10000002;
    ws.Execute(new ActorState.OpCreate(tank, 1, 0, "T", 0, ActorType.Player, new Vector4(100, 0, 100, 0), 0.5f, default, true, true, 0));
    ws.Execute(new ActorState.OpCreate(healer, 2, 1, "H", 0, ActorType.Player, new Vector4(103, 0, 100, 0), 0.5f, default, true, true, 0));
    ws.Execute(new ActorState.OpClassChange(tank, Class.WAR));
    ws.Execute(new ActorState.OpClassChange(healer, Class.WHM));
    t.Eq("class change derives Tank role", (int)ws.Actors.Find(tank)!.Role, (int)Role.Tank);
    t.Eq("class change derives Healer role", (int)ws.Actors.Find(healer)!.Role, (int)Role.Healer);

    ws.Execute(new PartyState.OpModify(0, new PartyState.Member(0xAA, tank)));
    ws.Execute(new PartyState.OpModify(1, new PartyState.Member(0xBB, healer)));
    t.Eq("party WithSlot lists both live members", ws.Party.WithSlot().Length, 2);
    t.Eq("party FindSlot resolves by instance id", ws.Party.FindSlot(healer), 1);
    // the slot a module is asked about is the character's own, not 0: the game's party list is in the server's order
    t.Eq("party ViewerSlot is the character's own slot", ws.Party.ViewerSlot(healer), 1);
    t.Eq("party ViewerSlot falls back to 0 for a character in no slot", ws.Party.ViewerSlot(0x10000099), 0);
    ws.Party.PlayerInstanceID = tank;
    t.Eq("party Player() resolves the POV", (long)ws.Party.Player()!.InstanceID, (long)tank);

    // model-state + action-timeline ops raise their events (which ModuleBase fans out to component hooks)
    byte gotModel = 0;
    ushort gotTimeline = 0;
    ws.Actors.ModelStateChanged.Subscribe((a, s) => gotModel = s);
    ws.Actors.ActionTimelineEvent.Subscribe((a, id) => gotTimeline = id);
    ws.Execute(new ActorState.OpModelState(tank, 7));
    ws.Execute(new ActorState.OpModelState(tank, 7, 1, 2));
    t.True("model state carries both animation bytes", ws.Actors.Find(tank)!.ModelState is { ModelState: 7, AnimState1: 1, AnimState2: 2 });
    ws.Execute(new ActorState.OpModelState(tank, 7));
    ws.Execute(new ActorState.OpActionTimeline(tank, 0x123));
    t.Eq("model-state op fires its event", gotModel, (byte)7);
    t.Eq("action-timeline op fires its event", gotTimeline, (ushort)0x123);

    // event-object / renderflags / event-state ops fire their events and persist where applicable
    byte gotEventState = 0;
    ushort gotEState = 0;
    uint gotEAnim = 0;
    var gotRender = 0;
    ws.Actors.EventStateChanged.Subscribe((a, v) => gotEventState = v);
    ws.Actors.EStateChanged.Subscribe((a, s) => gotEState = s);
    ws.Actors.EAnimChanged.Subscribe((a, s) => gotEAnim = s);
    ws.Actors.RenderflagsChanged.Subscribe((a, f) => gotRender = f);
    ws.Execute(new ActorState.OpEventState(tank, 5));
    ws.Execute(new ActorState.OpActorEState(tank, 0x11));
    ws.Execute(new ActorState.OpActorEAnim(tank, 0x00220011));
    ws.Execute(new ActorState.OpRenderflags(tank, 0x40));
    t.Eq("event-state op fires + persists on the actor", (int)ws.Actors.Find(tank)!.EventState, 5);
    t.Eq("event-state event carries the value", (int)gotEventState, 5);
    t.Eq("event-object state event fires", (int)gotEState, 0x11);
    t.Eq("event-object animation event fires", (long)gotEAnim, 0x00220011L);
    t.Eq("renderflags op fires + persists on the actor", ws.Actors.Find(tank)!.Renderflags, 0x40);
    t.Eq("renderflags event carries the value", gotRender, 0x40);
}

// ---------------------------------------------------------------------------
// 9d. Replay validation: does the module cover the fight? (drawn / hinted / uncovered)
// ---------------------------------------------------------------------------
t.Section("Replay validation");
{
    var reg = ModuleRegistry.Build(typeof(RegisteredTestModule).Assembly);
    const ulong boss = 0x400000801;
    var t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    var ops = new List<(long, WorldState.Operation)>();
    void Add(WorldState.Operation op) => ops.Add((t0.Ticks, op));

    const ulong helper = 0x400000802;
    Add(new WorldState.OpFrameStart(new FrameState(t0, 0UL, 0u, 0f, 0f, 1f), TimeSpan.Zero));
    Add(new WorldState.OpZoneChange(1234, 999)); // registered test module is CFC 999
    Add(new ActorState.OpCreate(boss, 0xABCD, 0, "Boss", 0, ActorType.Enemy, new Vector4(0, 0, 0, 0), 5f, default, true, false, 0));
    Add(new ActorState.OpCreate(helper, 0x233C, 1, "", 0, ActorType.Helper, new Vector4(0, 0, 0, 0), 0.5f, default, true, false, 0));
    Add(new ActorState.OpCastInfo(boss, new ActorCastInfo { Action = ActionID.MakeSpell(100u), TargetID = boss, TotalTime = 5f })); // TestCircleAOE watches 100 -> drawn
    Add(new ActorState.OpCastInfo(boss, null));
    Add(new ActorState.OpCastInfo(boss, new ActorCastInfo { Action = ActionID.MakeSpell(101u), TargetID = boss, TotalTime = 5f })); // boss self-cast, unhandled -> visual
    Add(new ActorState.OpCastInfo(boss, null));
    Add(new ActorState.OpCastInfo(helper, new ActorCastInfo { Action = ActionID.MakeSpell(102u), TargetID = helper, TotalTime = 3f })); // helper-cast, unhandled -> likely missed mechanic
    Add(new ActorState.OpCastInfo(helper, null));
    Add(new ActorState.OpCreate(0x1EBD5C, 0x1EBD5C, 2, "Wall", 0, ActorType.EventObj, new Vector4(0, 0, 0, 0), 0.5f, default, true, false, 0)); // arena marker

    var timeline = new ReplayTimeline { QPF = 10_000_000, GameVersion = "test", Ops = ops };
    var result = ReplayValidator.Validate(timeline, reg);

    t.Eq("validation activated the module", result.ModuleName, "RegisteredTestModule");
    t.Eq("validation counted the enemy actions", result.EnemyActions, 3);
    t.True("a cast a component draws -> drawn", result.Drawn.Contains(100u));
    t.True("boss self-cast, unhandled -> uncovered visual", result.UncoveredVisuals.Contains(101u));
    t.True("helper cast, unhandled -> uncovered mechanic (likely missed)", result.UncoveredMechanics.Contains(102u));
    t.True("environment object spawned -> arena-change warning", result.ArenaNote != null && result.ArenaNote.Contains("⚠"));
    Console.WriteLine("\n--- validation ---\n" + result.Render());


// ---------------------------------------------------------------------------
// 9e. Recording retention: what a purge may and may not delete
// ---------------------------------------------------------------------------
t.Section("Recording retention");
{
    var now = new DateTime(2026, 9, 18, 12, 0, 0, DateTimeKind.Utc);
    ReplayRetention.Entry Rec(string name, int daysOld, int mb)
        => new(name, mb * ReplayRetention.BytesPerMB, now.AddDays(-daysOld));
    var folder = new List<ReplayRetention.Entry>
    {
        Rec("oldest.log", 40, 100),
        Rec("old.log", 30, 100),
        Rec("recent.log", 5, 100),
        Rec("newest.log", 0, 100),
    };

    t.Eq("no limits set deletes nothing", ReplayRetention.Plan(folder, 0, 0, now).Count, 0);

    var byAge = ReplayRetention.Plan(folder, 14, 0, now);
    t.Eq("by age, only what is older than the limit goes", byAge.Count, 2);
    t.True("oldest first", byAge[0].Path == "oldest.log" && byAge[1].Path == "old.log");
    t.True("and it says why", byAge[0].Reason.Contains("14 days"));

    // 400 MB in the folder, capped at 250: the two oldest go and the rest stays
    var bySize = ReplayRetention.Plan(folder, 0, 250, now);
    t.Eq("by size, oldest go until it fits", bySize.Count, 2);
    t.True("the cap is the reason", bySize[0].Reason.Contains("250 MB"));

    // the guards
    t.True("the newest recording is never deleted",
        ReplayRetention.Plan(folder, 1, 1, now).All(d => d.Path != "newest.log"));
    var everythingIsOld = new List<ReplayRetention.Entry> { Rec("only.log", 400, 900) };
    t.Eq("a folder with one recording keeps it", ReplayRetention.Plan(everythingIsOld, 1, 1, now).Count, 0);
    t.True("the recording being written is never deleted",
        ReplayRetention.Plan(folder, 1, 1, now, inUse: "recent.log").All(d => d.Path != "recent.log"));

    // a file is never listed twice, however many rules would take it
    var both = ReplayRetention.Plan(folder, 14, 150, now);
    t.Eq("no recording is deleted twice", both.Select(d => d.Path).Distinct().Count(), both.Count);
    t.Eq("size describes the folder", ReplayRetention.Describe(2, 3 * ReplayRetention.BytesPerMB), "2 recordings, 3 MB");

    // The rule that matches how the pile really goes stale: a recording made before the recorder captured what it
    // captures today cannot answer what a new one can, whatever its age.
    ReplayRetention.Entry Stamped(string name, int daysOld, int mb, int revision)
        => new(name, mb * ReplayRetention.BytesPerMB, now.AddDays(-daysOld), revision);
    var mixed = new List<ReplayRetention.Entry>
    {
        Stamped("ancient.log", 9, 10, 0),   // written before the stamp existed
        Stamped("old-rev.log", 8, 10, 1),
        Stamped("current.log", 7, 10, 2),
        Stamped("newest.log", 0, 10, 2),
    };
    var stale = ReplayRetention.Plan(mixed, 0, 0, now, currentRevision: 2);
    t.Eq("only what predates the current recorder goes", stale.Count, 2);
    t.True("oldest first, and it says which revision wrote it",
        stale[0].Path == "ancient.log" && stale[0].Reason.Contains("before the recorder was stamped") && stale[1].Reason.Contains("revision 1"));
    t.True("a recording from the current recorder is kept", stale.All(d => d.Path != "current.log"));
    t.Eq("and the count is offered before anything is deleted", ReplayRetention.CountObsolete(mixed, 2), 2);
    t.Eq("with every recording obsolete, the newest still survives",
        ReplayRetention.Plan(mixed, 0, 0, now, currentRevision: 9).Count, 3);
    t.Eq("revision off changes nothing", ReplayRetention.Plan(mixed, 0, 0, now).Count, 0);

    // the header carries it, and a log written before the stamp reads as revision 0
    t.Eq("the recorder stamps its revision", ReplayParser.RevisionOf($"MINERVA-REPLAY 2 10000000 ver 1005B68F {ReplayRecorder.Revision}"), ReplayRecorder.Revision);
    t.Eq("an unstamped header reads as nothing", ReplayParser.RevisionOf("MINERVA-REPLAY 2 10000000 ver 1005B68F"), 0);
    t.Eq("a header with no POV either reads as nothing", ReplayParser.RevisionOf("MINERVA-REPLAY 1 10000000 ver"), 0);
    t.Eq("and something that is not a replay is not one", ReplayParser.RevisionOf("hello"), 0);
}

    // A raidwide cannot hit the dead, and "everyone" meant every party member seen. Ultima the High Seraph,
    // 2026-09-15: Ultimate Illusion ticked 38 times on 16 players at once with one party member dead, and every
    // tick was reported as a module gap.
    {
        const ulong pov = 0x10000AA1, mate = 0x10000AA2, corpse = 0x10000AA3;
        var raid = new List<(long, WorldState.Operation)>();
        void Raid(WorldState.Operation op) => raid.Add((t0.Ticks, op));
        Raid(new WorldState.OpFrameStart(new FrameState(t0, 0UL, 0u, 0f, 0f, 1f), TimeSpan.Zero));
        Raid(new WorldState.OpZoneChange(1234, 999));
        Raid(new ActorState.OpCreate(boss, 0xABCD, 0, "Boss", 0, ActorType.Enemy, new Vector4(0, 0, 0, 0), 5f, default, true, false, 0));
        var slot = 0;
        foreach (var id in new[] { pov, mate, corpse })
        {
            Raid(new ActorState.OpCreate(id, 0x2000, slot + 3, "P" + slot, 0, ActorType.Player, new Vector4(0, 0, 0, 0), 0.5f, new ActorHPMP(9000, 9000, 0, 0, 0), true, true, 0));
            Raid(new PartyState.OpModify(slot, new PartyState.Member((ulong)(0xC0FFEE + slot), id)));
            ++slot;
        }
        Raid(new ActorState.OpDead(corpse, true));
        var damage = new ulong[ActorCastEvent.Target.MaxEffects];
        damage[0] = (ulong)ActionEffectType.Damage | (5000UL << 48);
        var wide = new ActorCastEvent(ActionID.MakeSpell(103u), boss, default, default, 7u);
        wide.Targets.Add(new ActorCastEvent.Target(pov, damage));
        wide.Targets.Add(new ActorCastEvent.Target(mate, damage));
        Raid(new ActorState.OpCastEvent(boss, wide));

        // An allied NPC healing you is not a hit. The Bozja Incident, 2026-09-15: the Scions' Succor and Helios
        // accounted for 20 of Varis yae Galvus's 44 "hits".
        var friend = 0x40000C99UL;
        Raid(new ActorState.OpCreate(friend, 0x2D7A, 9, "Alphinaud", 0, ActorType.Enemy, new Vector4(0, 0, 0, 0), 0.5f, default, true, true, 0));
        var heal = new ActorCastEvent(ActionID.MakeSpell(104u), pov, default, default, 8u);
        heal.Targets.Add(new ActorCastEvent.Target(pov, damage));
        Raid(new ActorState.OpCastEvent(friend, heal));

        var raidResult = ReplayValidator.Validate(new ReplayTimeline { QPF = 10_000_000, GameVersion = "test", Ops = raid, PlayerInstanceID = pov }, reg);
        t.Eq("an allied NPC's spell on you is not a hit", raidResult.Hits.Count, 1);
        t.True("a raidwide that spared only the dead is still a raidwide (" + (raidResult.Hits.Count > 0 ? raidResult.Hits[0].Why : "") + ")",
            raidResult.Hits.Count > 0 && raidResult.Hits[0].Why.Contains("raidwide"));
    }
}

// ---------------------------------------------------------------------------
// 10. Recording lifecycle: only positive completion can stop a recording
// ---------------------------------------------------------------------------
t.Section("Recording auto-stop");
{
    var detector = new RecordingCompletionDetector(TimeSpan.FromSeconds(2));
    detector.Reset();

    t.True("waiting before the pull never stops", !detector.Update(TimeSpan.FromMinutes(10)));
    t.True("wipe or combat loss cannot stop without success", !detector.Update(TimeSpan.FromMinutes(10)));
    t.True("no completion is pending before a success signal", !detector.CompletionPending);

    detector.SignalCompletion();
    t.True("success signal starts the completion delay", detector.CompletionPending);
    t.True("first post-success second keeps recording", !detector.Update(TimeSpan.FromSeconds(1)));
    t.True("completion stops after the grace period", detector.Update(TimeSpan.FromSeconds(1)));
    t.True("completion fires only once", !detector.Update(TimeSpan.FromMinutes(10)));

    detector.SignalCompletion();
    detector.Reset();
    t.True("manual stop/reset clears a pending completion", !detector.CompletionPending && !detector.Update(TimeSpan.FromMinutes(10)));
}

// ---------------------------------------------------------------------------
// 11. Phase machine: transitions advance phases, swapping components on enter/exit
// ---------------------------------------------------------------------------
t.Section("Phase machine");
{
    var ws = new WorldState(10_000_000, "test");
    ws.Execute(new WorldState.OpFrameStart(Frame(ws, 0), TimeSpan.Zero));
    const ulong boss = 0x400000201;
    ws.Execute(new ActorState.OpCreate(boss, 0x1234, 0, "Boss", 0, ActorType.Enemy, new Vector4(0, 0, 0, 0), 5f, new ActorHPMP(1000, 1000, 0, 0, 0), true, false, 0));
    var module = new PhaseTestModule(ws, ws.Actors.Find(boss)!) { Arena = new NullArena() };
    module.BuildStates();

    // enters phase 0 on build: P1's component is on, P2's is not
    t.Eq("starts in phase 0", module.CurrentPhase, 0);
    t.NotNull("phase 0 component active on enter", module.FindComponent<PhaseAComp>());
    t.True("phase 1 component not yet active", module.FindComponent<PhaseBComp>() == null);

    // trigger absent -> Update holds the phase
    module.Update();
    t.Eq("no transition without the trigger", module.CurrentPhase, 0);

    // the phase-2 boss form appears (targetable) -> next Update advances and swaps components
    const ulong boss2 = 0x400000202;
    ws.Execute(new ActorState.OpCreate(boss2, 0xBEEF, 1, "Boss2", 0, ActorType.Enemy, new Vector4(0, 0, 0, 0), 8f, default, true, false, 0));
    module.Update();
    t.Eq("advanced to phase 1", module.CurrentPhase, 1);
    t.NotNull("phase 1 component active after transition", module.FindComponent<PhaseBComp>());
    t.True("phase 0 component deactivated on exit", module.FindComponent<PhaseAComp>() == null);

    // map-effect observation (what TransitionOnMapEffect polls): records seen (index,state) pairs
    ws.Execute(new WorldState.OpMapEffect(7, 2));
    t.True("module records a seen map effect", module.SawMapEffect(7, 2));
    t.True("an unseen map effect is not reported", !module.SawMapEffect(7, 9));

    module.Dispose();
}

// ---------------------------------------------------------------------------
// 13. Offline validation round trip: recorder -> parser -> validator
//     This is the path `minerva-validate` (and /mine -> Replay -> Validate) runs on, with no game.
// ---------------------------------------------------------------------------
t.Section("Offline validation round trip");
{
    var ws = new WorldState(10_000_000, "test");
    var sw = new StringWriter();
    using (var rec = new ReplayRecorder(ws, sw))
    {
        var t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        void Tick(double sec) => ws.Execute(new WorldState.OpFrameStart(new FrameState { Timestamp = t0.AddSeconds(sec) }, TimeSpan.FromSeconds(1)));

        Tick(0);
        ws.Execute(new WorldState.OpZoneChange((ushort)9001, (ushort)9001));
        ws.Execute(new ActorState.OpCreate(0x100, 0xBEEFu, 0, "Probe", 0, ActorType.Enemy, new Vector4(100, 0, 100, 0), 2f, default, true, false, 0));
        ws.Execute(new ActorState.OpCreate(0x200, 0u, 0, "You", 0, ActorType.Player, new Vector4(100, 0, 108, 0), 0.5f, default, true, true, 0));
        // Duty Support: an NPC party member running its own rotation. Its casts are not mechanics.
        ws.Execute(new ActorState.OpCreate(0x300, 0x41EBu, 0, "Alphinaud's Avatar", 0, ActorType.Buddy, new Vector4(100, 0, 106, 0), 0.5f, default, true, false, 0x200));
        ws.Execute(new ActorState.OpCombat(0x100, true));

        void CastFrom(ulong who, double at, uint aid)
        {
            Tick(at);
            ws.Execute(new ActorState.OpCastInfo(who, new ActorCastInfo
            { Action = ActionID.MakeSpell(aid), TargetID = 0x200, TotalTime = 3f, Location = new Vector3(100, 0, 100) }));
            Tick(at + 3);
            ws.Execute(new ActorState.OpCastEvent(who, new ActorCastEvent(ActionID.MakeSpell(aid), 0x200, default, new Vector3(100, 0, 100), 1)));
            ws.Execute(new ActorState.OpCastInfo(who, null));
        }

        void Cast(double at, uint aid) => CastFrom(0x100, at, aid);

        Cast(2, 4242u);  // covered by ProbeCovered
        Cast(8, 7777u);  // nothing watches this
        CastFrom(0x300, 14, 3333u); // the NPC healer casting: must not read as an unhandled mechanic
        Tick(20);
    }

    // a ground-targeted cast's landing spot must survive record -> parse. Without it a replay can only fall
    // back to the caster's position, so a puddle placed by a helper parked at the arena centre replays at the
    // centre instead of where it hit — and every location-derived signal (exaflare spread, concentric rings,
    // the arena estimate) reads zero movement.
    {
        var locWs = new WorldState(10_000_000, "test");
        var locOut = new StringWriter();
        using (var rec3 = new ReplayRecorder(locWs, locOut))
        {
            locWs.Execute(new WorldState.OpFrameStart(new FrameState { Timestamp = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) }, TimeSpan.FromSeconds(1)));
            locWs.Execute(new ActorState.OpCreate(0x1, 0xABCu, 0, "C", 0, ActorType.Enemy, new Vector4(0, 0, 0, 0), 1f, default, true, false, 0));
            locWs.Execute(new ActorState.OpCastInfo(0x1, new ActorCastInfo
            {
                Action = ActionID.MakeSpell(4242u),
                TargetID = 0,
                TotalTime = 5f,
                Location = new Vector3(12.5f, -3f, -47.25f),
            }));
        }

        var locTimeline = ReplayParser.ParseTimeline(new StringReader(locOut.ToString()));
        var locCast = locTimeline.Ops.Select(o => o.Op).OfType<ActorState.OpCastInfo>().FirstOrDefault(o => o.Value != null);
        t.True("ground cast survived the round trip", locCast?.Value != null);
        t.Near("cast landing X preserved", locCast?.Value?.LocXZ.X ?? 0f, 12.5f);
        t.Near("cast landing Z preserved", locCast?.Value?.LocXZ.Z ?? 0f, -47.25f);

        // a pre-location recording ends after TotalTime; it must still parse rather than throw
        var legacy = ReplayParser.ParseTimeline(new StringReader(
            "MINERVA-REPLAY 1 10000000 test" + Environment.NewLine + "0 CST+ 1 1092 0 0.000 0.000 5.000" + Environment.NewLine));
        var legacyCast = legacy.Ops.Select(o => o.Op).OfType<ActorState.OpCastInfo>().FirstOrDefault();
        t.True("a pre-location recording still parses", legacyCast?.Value != null);
        var legacyLoc = legacyCast?.Value?.LocXZ ?? new WPos(1f, 1f); // ?. would lift WPos to WPos? and compare against null
        t.True("legacy cast has no landing spot", legacyLoc == default);
    }

    // the game's interruptible flag must survive record -> parse, so a recording can confirm or refute a module that
    // calls a cast interruptible. Both values, so a parser that always read true would fail too.
    {
        var intWs = new WorldState(10_000_000, "test");
        var intOut = new StringWriter();
        using (var rec4 = new ReplayRecorder(intWs, intOut))
        {
            intWs.Execute(new WorldState.OpFrameStart(new FrameState { Timestamp = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) }, TimeSpan.FromSeconds(1)));
            intWs.Execute(new ActorState.OpCreate(0x1, 0xABCu, 0, "Kickable", 0, ActorType.Enemy, new Vector4(0, 0, 0, 0), 1f, default, true, false, 0));
            intWs.Execute(new ActorState.OpCreate(0x2, 0xABDu, 0, "Unkickable", 0, ActorType.Enemy, new Vector4(5, 0, 0, 0), 1f, default, true, false, 0));
            intWs.Execute(new ActorState.OpCastInfo(0x1, new ActorCastInfo { Action = ActionID.MakeSpell(46871u), TotalTime = 4f, Interruptible = true }));
            intWs.Execute(new ActorState.OpCastInfo(0x2, new ActorCastInfo { Action = ActionID.MakeSpell(46928u), TotalTime = 4f, Interruptible = false }));
        }

        var intCasts = ReplayParser.ParseTimeline(new StringReader(intOut.ToString())).Ops.Select(o => o.Op)
            .OfType<ActorState.OpCastInfo>().Where(o => o.Value != null).ToList();
        t.True("an interruptible cast reads back interruptible", intCasts.FirstOrDefault(o => o.InstanceID == 0x1)?.Value?.Interruptible == true);
        t.True("an uninterruptible cast reads back uninterruptible", intCasts.FirstOrDefault(o => o.InstanceID == 0x2)?.Value?.Interruptible == false);

        // a recording from before the flag ends after the location; it must parse, and as not interruptible
        var preFlag = ReplayParser.ParseTimeline(new StringReader(
            "MINERVA-REPLAY 4 10000000 test" + Environment.NewLine + "0 CST+ 1 B717 0 0.000 0.000 4.000 (0.000,0.000,0.000,0.000)" + Environment.NewLine));
        var preFlagCast = preFlag.Ops.Select(o => o.Op).OfType<ActorState.OpCastInfo>().FirstOrDefault();
        t.True("a recording from before the interruptible flag still parses", preFlagCast?.Value != null);
        t.True("and reads its cast as not interruptible", preFlagCast?.Value?.Interruptible == false);
    }

    // cast events carry the per-target effect list the game sends; it must survive record -> parse.
    // Older recordings have no target section at all, so the parser must still accept those.
    {
        var evWs = new WorldState(10_000_000, "test");
        var evOut = new StringWriter();
        using (var rec2 = new ReplayRecorder(evWs, evOut))
        {
            evWs.Execute(new WorldState.OpFrameStart(new FrameState { Timestamp = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) }, TimeSpan.FromSeconds(1)));
            evWs.Execute(new ActorState.OpCreate(0x1, 0xABCu, 0, "C", 0, ActorType.Enemy, new Vector4(0, 0, 0, 0), 1f, default, true, false, 0));
            var ev = new ActorCastEvent(ActionID.MakeSpell(1234u), 0x2, default, new Vector3(128f, 0f, -476.3f), 7u, new Vector3(129.8f, 0f, -474.5f));
            ev.Targets.Add(new ActorCastEvent.Target(0x2, [1ul, 0, 0, 0, 0, 0, 0, 0]));
            ev.Targets.Add(new ActorCastEvent.Target(0x3, [0xDEADul, 0xBEEFul, 0, 0, 0, 0, 0, 0]));
            evWs.Execute(new ActorState.OpCastEvent(0x1, ev));
        }

        var evTimeline = ReplayParser.ParseTimeline(new StringReader(evOut.ToString()));
        var parsed = evTimeline.Ops.Select(o => o.Op).OfType<ActorState.OpCastEvent>().FirstOrDefault();
        t.True("cast event survived the round trip", parsed != null);
        t.Eq("both targets round-tripped", parsed!.Value.Targets.Count, 2);
        t.Eq("target id preserved", parsed.Value.Targets[1].ID, 0x3ul);
        t.Eq("effect slot preserved", parsed.Value.Targets[1].Effects[1], 0xBEEFul);
        // format 4: where it was aimed, apart from where the caster stood (a Fierce Beating pulse lands 2.5y on)
        t.True("the aim point round-trips", parsed.Value.TargetXZ.AlmostEqual(new WPos(128f, -476.3f), 0.01f));
        t.True("and stays apart from the caster's position", parsed.Value.SourcePos.X == 129.8f);

        // a pre-targets recording (no count/target tokens) still parses, with an empty target list
        var legacy = evOut.ToString().Split('\n')
            .Select(l => l.Contains("CST!") ? string.Join(' ', l.Split(' ').Take(7)) : l);
        var legacyTimeline = ReplayParser.ParseTimeline(new StringReader(string.Join("\n", legacy)));
        var legacyEv = legacyTimeline.Ops.Select(o => o.Op).OfType<ActorState.OpCastEvent>().FirstOrDefault();
        t.True("pre-targets recording still parses", legacyEv != null);
        t.Eq("legacy event has no targets", legacyEv!.Value.Targets.Count, 0);
    }

    var timeline = ReplayParser.ParseTimeline(new StringReader(sw.ToString()));
    t.True("recording parsed back into a timeline", timeline.Ops.Count > 0);

    var registry = ModuleRegistry.Build(typeof(ValidateProbeModule).Assembly);
    t.True("probe module registered", registry.ForCFC(9001u).Count == 1);

    var result = ReplayValidator.Validate(timeline, registry);
    t.Eq("validator picked the right module", result.ModuleName, "ValidateProbeModule");
    // Duty Support NPCs run full job rotations. Counting their casts as enemy actions put 21 of them into
    // one Treno report's uncovered list, against 2 real ones -- and this report is the module loop's
    // pass/fail signal, so noise in it is not cosmetic.
    t.Eq("validator saw both enemy casts and neither ally cast", result.EnemyActions, 2);
    t.True("a Duty Support cast is not an uncovered mechanic",
        !result.UncoveredMechanics.Contains(3333u) && !result.UncoveredVisuals.Contains(3333u));
    t.True("the covered cast is reported as drawn", result.Drawn.Contains(4242u));
    t.True("the unwatched cast is reported as uncovered",
        result.UncoveredMechanics.Contains(7777u) || result.UncoveredVisuals.Contains(7777u));
    t.True("render produces a report", result.Render().Length > 0);
}

// ---------------------------------------------------------------------------
// Party roles from an external roster
// ---------------------------------------------------------------------------
t.Section("Party roles");
{
    const string full = """
    [
      {"name":"A","contentId":1,"role":"MT"},
      {"name":"B","contentId":2,"role":"OT"},
      {"name":"C","contentId":3,"role":"H1"},
      {"name":"D","contentId":4,"role":"H2"},
      {"name":"E","contentId":5,"role":"M1"},
      {"name":"F","contentId":6,"role":"M2"},
      {"name":"G","contentId":7,"role":"R1"},
      {"name":"H","contentId":8,"role":"R2"}
    ]
    """;

    var roles = PartyRoleRoster.Parse(full);
    t.Eq("full party assigns all eight", roles.Count, 8);
    t.Eq("MT keyed on content id", roles[1], PartyRolesConfig.Assignment.MT);
    t.Eq("R2 keyed on content id", roles[8], PartyRolesConfig.Assignment.R2);

    // A member the producer could not place sends "", which is not a role.
    var partial = PartyRoleRoster.Parse("""[{"contentId":1,"role":"MT"},{"contentId":2,"role":""}]""");
    t.Eq("unplaceable member is skipped", partial.Count, 1);
    t.Eq("the placed one still resolves", partial[1], PartyRolesConfig.Assignment.MT);

    // Two members claiming one slot means the sides disagree; sending both to one tower is worse
    // than sending nobody, so the slot is dropped entirely.
    var clash = PartyRoleRoster.Parse("""[{"contentId":1,"role":"H1"},{"contentId":2,"role":"H1"},{"contentId":3,"role":"MT"}]""");
    t.True("a duplicated slot is dropped from both", !clash.ContainsKey(1) && !clash.ContainsKey(2));
    t.Eq("unaffected slots survive the clash", clash[3], PartyRolesConfig.Assignment.MT);

    // Junk must never take the party down: an absent Daedalus is the normal case.
    t.Eq("empty array parses to nothing", PartyRoleRoster.Parse("[]").Count, 0);
    t.Eq("non-array parses to nothing", PartyRoleRoster.Parse("{}").Count, 0);
    t.Eq("missing contentId is skipped", PartyRoleRoster.Parse("""[{"role":"MT"}]""").Count, 0);
    t.Eq("zero contentId is skipped", PartyRoleRoster.Parse("""[{"contentId":0,"role":"MT"}]""").Count, 0);
    t.Eq("unknown role word is skipped", PartyRoleRoster.Parse("""[{"contentId":1,"role":"Tank"}]""").Count, 0);

    // Older Daedalus builds predate the field entirely.
    t.Eq("entry without a role is skipped",
        PartyRoleRoster.Parse("""[{"contentId":1,"name":"A"}]""").Count, 0);
}


// ---------------------------------------------------------------------------
// Encounter config: group assignments and persistence
//
// These decide which half of the party a raid module sends where, so a wrong answer is not a cosmetic
// bug -- it walks four people into the mechanic. The validation rules are the part worth pinning: each
// flavour must reject an arrangement it cannot resolve rather than resolve it half way.
// ---------------------------------------------------------------------------
t.Section("Encounter config");
{
    // Unique: all eight spots taken exactly once
    var uniq = GroupAssignmentUnique.DefaultRoles();
    t.True("unique default is valid", uniq.Validate());
    uniq[A.R2] = uniq[A.R1]; // duplicate a spot, leaving one unfilled
    t.True("unique rejects a duplicated spot", !uniq.Validate());

    // Light parties: each role pair split one per party
    var lp = GroupAssignmentLightParties.DefaultLightParties();
    t.True("light parties default is valid", lp.Validate());
    t.Eq("light parties put MT in group 0", lp[A.MT], 0);
    t.Eq("light parties put OT in group 1", lp[A.OT], 1);
    lp[A.OT] = 0; // both tanks in one party
    t.True("light parties reject both tanks in one group", !lp.Validate());

    // DD/support pairs: every group gets exactly one support and one DD
    var pairs = GroupAssignmentDDSupportPairs.DefaultMeleeTogether();
    t.True("dd/support pairs default is valid", pairs.Validate());
    pairs[A.M2] = pairs[A.M1]; // two DD in one pair, none in another
    t.True("dd/support pairs reject two DD in one group", !pairs.Validate());

    // Resolving needs a fully-assigned party; a partial one yields nothing rather than half a plan
    var ws = new WorldState(10_000_000, "test");
    ws.Execute(new WorldState.OpFrameStart(Frame(ws, 0, 0f), TimeSpan.Zero));
    var roles = new PartyRolesConfig();
    var order = new[] { A.MT, A.OT, A.H1, A.H2, A.M1, A.M2, A.R1, A.R2 };
    for (var i = 0; i < 8; ++i)
    {
        ulong inst = 0x20000001u + (uint)i;
        ulong cid = 0xB0u + (uint)i;
        ws.Execute(new ActorState.OpCreate(inst, 1, 0, $"P{i}", 0, ActorType.Player, new Vector4(100, 0, 100, 0), 0.5f, default, true, true, 0));
        ws.Execute(new PartyState.OpModify(i, new PartyState.Member(cid, inst)));
        roles.Assignments[cid] = order[i];
    }
    var slots = roles.SlotsPerAssignment(ws.Party);
    t.Eq("SlotsPerAssignment covers all eight roles", slots.Length, 8);
    t.Eq("MT resolves to slot 0", slots[(int)A.MT], 0);
    t.Eq("R2 resolves to slot 7", slots[(int)A.R2], 7);

    var g1 = GroupAssignmentLightParties.DefaultLightParties().BuildGroupMask(0, ws.Party, roles);
    t.Eq("light party 1 has four members", g1.NumSetBits(), 4);
    t.True("light party 1 contains the MT slot", g1[0]);
    t.True("light party 1 excludes the OT slot", !g1[1]);

    roles.Assignments.Remove(0xB3u); // one member unassigned
    t.Eq("SlotsPerAssignment gives up on a partial party", roles.SlotsPerAssignment(ws.Party).Length, 0);
    t.Eq("an unresolvable group mask is empty",
        GroupAssignmentLightParties.DefaultLightParties().BuildGroupMask(0, ws.Party, roles).Raw, 0ul);

    // Round-trip: saved values must land back on the *same* node instance a module already holds
    var root = new ConfigRoot();
    var node = root.Get<PartyRolesConfig>();
    node.Assignments[0xFEED] = A.H2;
    var json = root.SaveToString();

    var reloaded = new ConfigRoot();
    var held = reloaded.Get<PartyRolesConfig>(); // as a module would, before the file is read
    reloaded.LoadFrom(json);
    t.Eq("loaded config lands on the instance modules already hold", (int)held[0xFEED], (int)A.H2);
    t.True("load leaves the node identity intact", ReferenceEquals(held, reloaded.Get<PartyRolesConfig>()));

    var survivor = new ConfigRoot();
    survivor.LoadFrom("{ not json at all ");
    t.NotNull("malformed config keeps defaults instead of throwing", survivor.Get<PartyRolesConfig>());
    survivor.LoadFrom("{\"Minerva.NoSuchConfigNode\": {\"X\": 1}}");
    t.NotNull("unknown config node is skipped", survivor.Get<PartyRolesConfig>());
}


// ---------------------------------------------------------------------------
// Positioning primitives added for the Ultimates
//
// These decide where the auto-dodge sends you, so the sign convention is the whole game: negative means
// forbidden. An inverted shape that got its sign backwards forbids exactly the safe spot.
// ---------------------------------------------------------------------------
t.Section("Ultimate positioning primitives");
{
    var c = new WPos(100f, 100f);

    // Half-plane: forbids the side the normal points at
    var half = new SDHalfPlane(c, new WDir(0f, 1f));
    t.True("half-plane forbids the normal side", half.Distance(c + new WDir(0f, 5f)) < 0f);
    t.True("half-plane allows the far side", half.Distance(c - new WDir(0f, 5f)) > 0f);
    t.Near("half-plane is zero on the line", half.Distance(c + new WDir(7f, 0f)), 0f);

    // Inverted union: you must stand in one of the listed shapes
    var union = new SDInvertedUnion([new SDCircle(c + new WDir(10f, 0f), 2f), new SDCircle(c - new WDir(10f, 0f), 2f)]);
    t.True("inverted union allows the first circle", union.Distance(c + new WDir(10f, 0f)) > 0f);
    t.True("inverted union allows the second circle", union.Distance(c - new WDir(10f, 0f)) > 0f);
    t.True("inverted union forbids the gap between them", union.Distance(c) < 0f);

    // Precise position: everything forbidden but one grid cell...
    var precise = new SDPrecisePosition(c, new WDir(0f, 1f), 0.5f, c + new WDir(9f, 0f), 0.1f);
    t.True("precise position allows the destination cell", precise.Distance(c) > 0f);
    t.True("precise position forbids a yalm away", precise.Distance(c + new WDir(1f, 0f)) < 0f);

    // ...unless you are already there, in which case it forbids nothing and stops tugging
    var satisfied = new SDPrecisePosition(c, new WDir(0f, 1f), 0.5f, c + new WDir(0.05f, 0f), 0.1f);
    t.True("precise position stands down once you are within tolerance", satisfied.Distance(c + new WDir(30f, 0f)) > 0f);

    // Inverted capsule: stay inside the swept corridor
    var corridor = new SDInvertedCapsule(c, new WDir(1f, 0f), 10f, 2f);
    t.True("inverted capsule allows a point along the corridor", corridor.Distance(c + new WDir(5f, 0f)) > 0f);
    t.True("inverted capsule forbids a point beside it", corridor.Distance(c + new WDir(5f, 5f)) < 0f);

    // Angle helpers: sign says which edge is nearer, so a module knows which way to turn
    var (min, max) = (30f.Degrees(), 60f.Degrees());
    t.Near("angle inside the range has zero distance", 45f.Degrees().DistanceToRange(min, max).Deg, 0f);
    t.True("angle below the range reports a positive distance", 10f.Degrees().DistanceToRange(min, max).Deg > 0f);
    t.True("angle above the range reports a negative distance", 80f.Degrees().DistanceToRange(min, max).Deg < 0f);
    t.Near("ClosestInRange snaps up to the near edge", 10f.Degrees().ClosestInRange(min, max).Deg, 30f);
    t.Near("ClosestInRange leaves an angle already inside alone", 45f.Degrees().ClosestInRange(min, max).Deg, 45f);

    // Ray/circle intersection, used for arena-edge and melee-ring spot picking. It returns the distance to
    // where the ray LEAVES the circle (the far root), not where it enters -- that is what a bounds cast
    // wants: "how far can I travel this way before I am clear".
    var hit = Intersect.RayCircle(c - new WDir(10f, 0f), new WDir(1f, 0f), c, 3f);
    t.Near("ray/circle returns the exit distance, not the entry", hit, 13f, 0.05f);
    t.True("ray pointing away misses", Intersect.RayCircle(c - new WDir(10f, 0f), new WDir(-1f, 0f), c, 3f) == float.MaxValue);

    // Enmity ordering is a guess, and the guess has to put the tank first
    t.Eq("BitMask folds with a shift", (new BitMask(0b1010_0000) >> 4).Raw, 0b1010ul);
    t.True("BitMask.Any is false when empty", !default(BitMask).Any());

    // Waymarks: unplaced reads as null rather than the origin
    var wm = new WaymarkState();
    t.True("unplaced waymark is null, not (0,0)", wm[Waymark.A] == null);
    t.True("no waymarks placed", !wm.AnyWaymarks);
    wm[Waymark.A] = new Vector3(1f, 2f, 3f);
    t.Near("placed waymark reads back", wm[Waymark.A]!.Value.Z, 3f);
    t.True("AnyWaymarks once one is placed", wm.AnyWaymarks);
    t.Eq("waymark round-trips through CompareToInitial", wm.CompareToInitial().Count, 1);
}


// ---------------------------------------------------------------------------
// Counter-rotating rings (Occult Crescent necromancer)
//
// Two concentric bands of ground AOE with a few openings, turning in opposite directions. They stop, and
// anything not in an opening dies outright. The property under test is that the component answers about
// the moment it RESOLVES, not the moment you are looking at it: an opening drawn where it is now walks you
// into a wall, and on an instant kill that is fatal advice.
// ---------------------------------------------------------------------------
t.Section("Counter-rotating rings");
{
    var ws = new WorldState(10_000_000, "test");
    ws.Execute(new WorldState.OpFrameStart(Frame(ws, 0, 0f), TimeSpan.Zero));
    var center = new WPos(100f, 100f);

    var comp = new CounterRotatingRings(new TestRingModule(ws, center));
    comp.Center = center;
    comp.ReferenceTime = ws.CurrentTime;
    comp.Resolve = ws.CurrentTime.AddSeconds(10d);

    // Inner band: one opening due north now, turning +9 deg/s -> +90 deg over the ten seconds to resolve.
    // Outer band: one opening due north now, turning the other way -> -90 deg.
    comp.Bands.Add(new(0f, 10f, [0f.Degrees()], 20f.Degrees(), 9f.Degrees()));
    comp.Bands.Add(new(10f, 20f, [0f.Degrees()], 20f.Degrees(), (-9f).Degrees()));
    comp.Update();

    t.Eq("one opening per band", comp.SafeSpots.Count, 2);
    t.Near("inner opening has turned +90 deg by resolve", comp.SafeSpots[0].Dir.Deg, 90f, 0.5f);
    t.Near("outer opening has turned -90 deg by resolve", comp.SafeSpots[1].Dir.Deg, -90f, 0.5f);

    // A single opening per band leaves a single (wrapping) wall arc per band
    t.Eq("one danger arc per band", comp.ActiveAOEs(0, null!).Length, 2);

    var aoes = comp.ActiveAOEs(0, null!).ToArray();
    bool Forbidden(WPos p)
    {
        foreach (var a in aoes)
            if (a.Shape.Check(p, a.Origin, a.Rotation))
                return true;
        return false;
    }

    // Where the inner opening STARTED (due north, 5y out) is a wall by the time it stops -- this is the
    // whole point of the component.
    t.True("the spot that looks safe now is lethal at resolve", Forbidden(center + new WDir(0f, 5f)));

    // Where it will BE is safe.
    t.True("the projected inner opening is safe", !Forbidden(center + (90f.Degrees().ToDirection() * 5f)));

    // ...and the outer band's opening has gone the other way, so the same bearing is lethal further out.
    t.True("counter-rotation puts the outer wall at the inner opening's bearing", Forbidden(center + (90f.Degrees().ToDirection() * 15f)));
    t.True("the projected outer opening is safe", !Forbidden(center + ((-90f).Degrees().ToDirection() * 15f)));

    // Outside every band is untouched: the rings do not claim ground they do not cover
    t.True("beyond the outer radius is not forbidden", !Forbidden(center + new WDir(0f, 30f)));

    // Nothing is claimed before the module says when it lands
    var idle = new CounterRotatingRings(new TestRingModule(ws, center));
    idle.Bands.Add(new(0f, 10f, [0f.Degrees()], 20f.Degrees(), 9f.Degrees()));
    idle.Update();
    t.Eq("no resolve time means nothing is drawn", idle.ActiveAOEs(0, null!).Length, 0);

    // A band whose openings overlap into a full circle forbids nothing rather than forbidding everything
    var open = new CounterRotatingRings(new TestRingModule(ws, center));
    open.Center = center;
    open.ReferenceTime = ws.CurrentTime;
    open.Resolve = ws.CurrentTime.AddSeconds(1d);
    open.Bands.Add(new(0f, 10f, [0f.Degrees(), 180f.Degrees()], 90f.Degrees(), default));
    open.Update();
    t.Eq("fully-open band forbids nothing", open.ActiveAOEs(0, null!).Length, 0);

    // ---- the centre is always lethal, and that is a trap for UPTIME, not for dodging ----
    //
    // The boss stands in the middle, so melee range is inside the kill circle. BossmodReborn's stick-to-
    // target range walks people in. Minerva must not: the core is published with no activation time, which
    // makes it forbidden *now* rather than when the rings stop, and the uptime pass skips forbidden cells.
    {
        var lethal = new CounterRotatingRings(new TestRingModule(ws, center));
        lethal.Center = center;
        lethal.ReferenceTime = ws.CurrentTime;
        lethal.Resolve = ws.CurrentTime.AddSeconds(10d);
        lethal.LethalCore = 6f;
        lethal.Bands.Add(new(6f, 20f, [0f.Degrees()], 20f.Degrees(), default));
        lethal.Update();

        var core = lethal.ActiveAOEs(0, null!).ToArray()[0];
        t.True("the lethal core is published with no activation, i.e. dangerous now", core.Activation == default);
        t.True("the centre itself is forbidden", core.Shape.Check(center, core.Origin, core.Rotation));

        // Feed it to the real solver, with a melee uptime goal on a boss standing dead centre.
        var hints = new AIHints { Center = center, Bounds = new ArenaBoundsCircle(25f) };
        hints.PlayerPosition = center + (90f.Degrees().ToDirection() * 12f);   // safe: in the opening
        foreach (var a in lethal.ActiveAOEs(0, null!))
            hints.AddForbiddenZone(a.ShapeDistance!, a.Activation);

        var boss = new Actor(2, 2, 0, "boss", 0, ActorType.Enemy, new Vector4(center.X, 0f, center.Z, 0f));
        var goal = UptimeGoal.For(boss, Role.Melee);
        t.True("melee range around a centred boss lies inside the kill circle", goal.Range < lethal.LethalCore);

        var solved = ArenaPathfinder.Solve(hints, ws.CurrentTime, goal: goal);
        var destination = solved.NeedToMove ? solved.Target : hints.PlayerPosition;
        t.True("uptime never walks into the lethal core", (destination - center).Length() > lethal.LethalCore);
        // It may now step off ground the rings are going to sweep (the leave-early rule, 2026-09-06), but
        // it must never do so by closing on the boss: melee range here is entirely inside the kill circle.
        t.True("uptime never closes on a boss standing in a lethal core",
            (destination - center).Length() >= (hints.PlayerPosition - center).Length() - 0.01f);
    }

    // ---- Pallmagia's Roulette, with the real numbers off a recording ----
    //
    // CE204 Appalling Behavior. The boss sits 0.03y from the arena centre at every Roulette, its hitbox is
    // 3.504, and the melee band reaches 3 past it -- so a melee uptime goal covers 0-6.5y from centre while the
    // kill circle is 5y. Three quarters of melee range is instant death. BossmodReborn declares that circle
    // dangerous only 18.3s ahead, which is why its AI holds position in it.
    {
        const float hitbox = 3.504f, killCircle = 5f;
        var arena = new WPos(807f, -562f);
        var boss = new Actor(3, 0x4D8F, 0, "Pallmagia", 0, ActorType.Enemy, new Vector4(arena.X, 61f, arena.Z + 0.03f, 0f), hitbox);
        var goal = UptimeGoal.For(boss, Role.Melee);

        t.Near("melee uptime range on Pallmagia", goal.Range, hitbox + RangeBand.Melee.Max, 0.01f);
        t.True("most of melee range lies inside the kill circle", goal.Range > killCircle);
        t.True("but a survivable sliver of melee range does exist", goal.Range - killCircle > 0.5f);

        var hints = new AIHints { Center = arena, Bounds = new ArenaBoundsCircle(20f) };
        hints.PlayerPosition = arena + new WDir(0f, 2f);        // parked on the boss, inside the core

        // The core as the module now publishes it: no activation, i.e. dangerous for the whole window.
        var core = new AOEShapeCircle(killCircle);
        hints.AddForbiddenZone(core.Distance(arena, default), default);

        var solved = ArenaPathfinder.Solve(hints, ws.CurrentTime, goal: goal);
        t.True("a player parked in the kill circle is told to move", solved.NeedToMove);
        t.True("and the spot they are sent to is outside it", (solved.Target - arena).Length() > killCircle);
        t.True("while still holding melee range", (solved.Target - boss.Position).Length() <= goal.Range + 0.75f);

        // The same zone declared 18.3s out, as BossmodReborn does it: a 3s lookahead sees nothing to avoid.
        var bmrStyle = new AIHints { Center = arena, Bounds = new ArenaBoundsCircle(20f) };
        bmrStyle.PlayerPosition = arena + new WDir(0f, 2f);
        bmrStyle.AddForbiddenZone(core.Distance(arena, default), ws.CurrentTime.AddSeconds(18.3d));
        t.True("an 18.3s activation reads as safe to a 3s lookahead -- the bug this guards against",
            !bmrStyle.InImminentDanger(bmrStyle.PlayerPosition, ws.CurrentTime.AddSeconds(3d)));
    }

    // ---- Roulette's gaps really are the complement of its wedges ----
    //
    // The module derives the safe arcs from the danger wedges instead of listing them separately, so the two
    // cannot drift apart. This checks the derivation against the shapes themselves: a point in a drawn gap
    // must miss both wedges, and a point just outside it must be caught.
    {
        foreach (var (innerR, outerR, halfAngleDeg, offsetDeg) in
                 new[] { (12f, 20f, 67.5f, 22.5f), (5f, 12f, 60f, -60f) })
        {
            var shape = new AOEShapeDonutSector(innerR, outerR, halfAngleDeg.Degrees(), offsetDeg.Degrees());
            var rot = 33f.Degrees();                       // arbitrary ring facing
            var midRadius = (innerR + outerR) * 0.5f;
            var arena = new WPos(807f, -562f);

            var gapHalf = 90f.Degrees() - shape.HalfAngle;
            var gapCenter = rot + shape.DirectionOffset + 90f.Degrees();

            bool Hit(Angle bearing)
            {
                var p = arena + (bearing.ToDirection() * midRadius);
                return shape.Check(p, arena, rot) || shape.Check(p, arena, rot + 180f.Degrees());
            }

            var label = $"{halfAngleDeg * 2f:F0}-deg wedges";
            t.True($"{label}: the gap centre is safe", !Hit(gapCenter));
            t.True($"{label}: the opposite gap centre is safe", !Hit(gapCenter + 180f.Degrees()));
            t.True($"{label}: just inside the gap edge is still safe", !Hit(gapCenter + (gapHalf - 1f.Degrees())));
            t.True($"{label}: just past the gap edge is a wall", Hit(gapCenter + (gapHalf + 1f.Degrees())));
            t.Near($"{label}: gap width", gapHalf.Deg * 2f, 180f - (halfAngleDeg * 2f), 0.1f);
        }
    }

    // ---- EAnim state byte order ----
    //
    // The game sends an event-object animation as two 16-bit halves. BossmodReborn combines them
    // (p1 << 16) | p2, and every ported module's state constant is written against that; Minerva's sync had
    // them the other way round, so 48 modules compared against values that could never occur. Nothing
    // errors when the halves are swapped -- the mechanic just never draws.
    //
    // These are the real values off a Pallmagia recording: the Roulette rings report p1=0x0004 with
    // p2=0x0010 (counter-clockwise) or 0x0020 (clockwise), and CE204 tests for 0x00040010 / 0x00040020.
    {
        const uint recordedCCW = 0x00100004u, recordedCW = 0x00200004u;   // as a v1 log stored them
        uint Repair(uint s) => ((s & 0xFFFFu) << 16) | (s >> 16);

        t.Eq("a v1 CCW state repairs to the constant CE204 tests for", Repair(recordedCCW), 0x00040010u);
        t.Eq("a v1 CW state repairs to the constant CE204 tests for", Repair(recordedCW), 0x00040020u);
        t.Eq("repairing is its own inverse", Repair(Repair(recordedCW)), recordedCW);

        // and the current packing produces those constants directly from the two halves
        const ushort p1 = 0x0004, p2 = 0x0020;
        t.Eq("current sync packing matches BMR's ordering", ((uint)p1 << 16) | p2, 0x00040020u);
    }

    // Measured turn rate, as a module would take it from a spinning actor between two frames
    t.Near("angular velocity from two samples", CounterRotatingRings.MeasureAngularVelocity(0f.Degrees(), 30f.Degrees(), 2d).Deg, 15f, 0.1f);
    t.Near("measuring across the seam takes the short way", CounterRotatingRings.MeasureAngularVelocity(170f.Degrees(), (-170f).Degrees(), 1d).Deg, 20f, 0.1f);
}


// ---------------------------------------------------------------------------
// The dodge should give up as little range as safety allows
//
// Reported from play: dodging an AOE walked the character away from the boss and left them there. The cost
// is travel^2 + excess^2 * UptimeWeight, and at the old 0.6 a yard outside melee was worth less than a yard
// of walking, so the nearest safe cell won essentially always -- the uptime term only ever broke ties.
//
// That was over-cautious for a reason that does not hold: cells the character cannot reach before the AOE
// lands are already discarded by the time budget before anything is scored. Among cells that are both safe
// and reachable, travel is tidiness, not safety.
// ---------------------------------------------------------------------------
t.Section("Dodge keeps uptime");
{
    var c = new WPos(100f, 100f);
    var boss = new Actor(9, 9, 0, "boss", 0, ActorType.Enemy, new Vector4(c.X, 0f, c.Z, 0f), 3.5f);
    var goal = UptimeGoal.For(boss, Role.Melee);

    SafeSpot Dodge(WPos player, WPos dangerAt, float dangerRadius, float arena = 30f)
    {
        var h = new AIHints { Center = c, Bounds = new ArenaBoundsCircle(arena) };
        h.PlayerPosition = player;
        var shape = new AOEShapeCircle(dangerRadius);
        h.AddForbiddenZone(shape.Distance(dangerAt, default), default);
        return ArenaPathfinder.Solve(h, DateTime.Now, goal: goal);
    }

    // Out of melee already, with the direct approach blocked: it must not drift further out. Before the
    // weight was raised this went from 10.0y to 11.0y, walking 1.4y -- away from the boss.
    var start = new WPos(100f, 110f);
    var away = Dodge(start, new WPos(100f, 106f), 5f);
    var before = (start - boss.Position).Length();
    var after = (away.Target - boss.Position).Length();
    t.True("dodging does not push the character further from the boss", after < before);
    t.True("and it closes a meaningful part of the gap", before - after > 2f);

    // Already in melee: stepping out of a small AOE should stay in melee, not relocate.
    var near = new WPos(100f, 104f);
    var stepped = Dodge(near, near, 3f);
    t.True("a dodge from inside melee stays in melee", (stepped.Target - boss.Position).Length() <= goal.Range);
    t.True("and does not walk further than it must", (stepped.Target - near).Length() < 6f);

    // Far out: uptime is worth a real walk back, which is what a melee wants.
    var far = new WPos(100f, 125f);
    var returned = Dodge(far, far, 3f);
    t.True("from well out of range the dodge heads back toward the boss",
        (returned.Target - boss.Position).Length() < (far - boss.Position).Length() - 5f);

    // Safety still leads: it will not take an unsafe cell however much uptime it would buy.
    var hints = new AIHints { Center = c, Bounds = new ArenaBoundsCircle(30f) };
    hints.PlayerPosition = new WPos(100f, 115f);
    var core = new AOEShapeCircle(8f);                       // swallows the whole melee band
    hints.AddForbiddenZone(core.Distance(c, default), default);
    var solved = ArenaPathfinder.Solve(hints, DateTime.Now, goal: goal);
    var dest = solved.NeedToMove ? solved.Target : hints.PlayerPosition;
    t.True("uptime never buys an unsafe cell", (dest - c).Length() > 8f);
}


// ---------------------------------------------------------------------------
// Hint lines do not repeat
//
// Each component warns independently, so four overlapping AOEs produced four identical "GTFO from AOE!"
// lines above the arena. Seen in play; the same instruction four times crowds out everything else.
// ---------------------------------------------------------------------------
t.Section("Hints");
{
    var hints = new ModuleComponent.TextHints();
    hints.Add("GTFO from AOE!");
    hints.Add("GTFO from AOE!");
    hints.Add("GTFO from AOE!");
    t.Eq("an identical line is added once", hints.Count, 1);

    hints.Add("Stack!");
    t.Eq("a different line still gets through", hints.Count, 2);

    hints.Add("GTFO from AOE!", risk: false);
    t.Eq("the same text at a different risk does not duplicate it", hints.Count, 2);
    t.True("and the first, more urgent one is what survives", hints[0].risk);
}

// ---------------------------------------------------------------------------
// Module logic survives with no renderer
//
// Arena is the radar's drawing surface: the renderer assigns it during UiBuilder.Draw, and it is null
// on every game tick before that -- which, now the radar is detached and usually closed, is most of
// them. Everything below runs on the tick, so none of it may route through Arena.
//
// This is not hypothetical. A live NullReferenceException came out of a module assigning Arena.Bounds
// from OnMapEffect; the same fault was then found in 45 more places reaching InBounds through the
// renderer, in AddHints, CheckPull and the dodge path. Both now go through the module, and the
// geometry is identical either way -- the renderer only ever held a per-frame copy of it.
// ---------------------------------------------------------------------------
t.Section("No renderer attached");
{
    var ws = new WorldState(10_000_000, "test");
    ws.Execute(new WorldState.OpFrameStart(Frame(ws, 0), TimeSpan.Zero));
    const ulong boss = 0x4000000AA;
    ws.Execute(new ActorState.OpCreate(boss, 0x1234, 0, "Boss", 0, ActorType.Enemy, new Vector4(100, 0, 100, 0), 5f, default, true, false, 0));

    // deliberately NOT setting Arena -- this is the state every module is in during the sync tick
    var module = new TestModule(ws, ws.Actors.Find(boss)!);
    module.BuildStates();
    t.True("no renderer is attached", module.Arena == null);

    t.True("a point inside the arena reads as in bounds", module.InBounds(new WPos(100f, 100f)));
    t.True("and one outside does not", !module.InBounds(new WPos(100f, 200f)));
    t.True("a ray to the edge measures the square's half-width", Math.Abs(module.IntersectRayBounds(module.Center, new WDir(0f, 1f)) - 20f) < 0.01f);
    t.True("clamping pulls an outside point back in", module.InBounds(module.ClampToBounds(new WPos(100f, 200f))));
    t.True("and leaves an inside point alone", module.ClampToBounds(new WPos(100f, 105f)) == new WPos(100f, 105f));

    // the crash itself: a mid-fight arena swap arriving on a tick the radar is not drawing
    var before = module.Bounds;
    module.Bounds = new ArenaBoundsCircle(15f);
    t.True("an arena change lands on the module, not the renderer", !ReferenceEquals(module.Bounds, before));
    t.True("and the new bounds are what the dodge engine will read", module.InBounds(new WPos(100f, 110f)) && !module.InBounds(new WPos(100f, 120f)));

    // hints and AI hints both run on the tick
    var player = new Actor(0x1, 1, 0, "P", 0, ActorType.Player, new Vector4(100, 0, 100, 0));
    var hints = new ModuleComponent.TextHints();
    module.AddHints(0, player, hints);
    var ai = new AIHints();
    module.BuildAIHints(0, player, ai);
    t.True("AI hints inherit the module's live geometry", ReferenceEquals(ai.Bounds, module.Bounds) && ai.Center == module.Center);

    module.Dispose();
}

// ---------------------------------------------------------------------------
// Clearance lead
//
// Being clear exactly AS a mechanic resolves is not being safe. Measured in Double Trouble: the one
// charge that connected was left 0.39s before it landed, and the tightest survivor was 0.53s -- the
// boundary sat under half a second, inside server latency. The lead solves against a clock shifted
// forward, so a zone counts as imminent sooner and the budget to escape it shrinks by the same amount.
// ---------------------------------------------------------------------------
t.Section("Clearance lead");
{
    var c = new WPos(100f, 100f);
    static AIHints Zone(WPos c, DateTime at)
    {
        var h = new AIHints { Center = c, Bounds = new ArenaBoundsCircle(20f), PlayerPosition = c };
        h.AddForbiddenZone(new AOEShapeCircle(8f), c, default, at);
        return h;
    }

    var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    // a hit 4s out, with a 3s horizon: not yet imminent without a lead...
    t.True("without a lead, a 4s-away AOE is not yet urgent",
        !ArenaPathfinder.Solve(Zone(c, now.AddSeconds(4)), now, horizonSeconds: 3f).NeedToMove);
    // ...and urgent with a 2s lead, because the solve runs 2s into the future
    t.True("a 2s lead makes the same AOE urgent now",
        ArenaPathfinder.Solve(Zone(c, now.AddSeconds(4)), now, horizonSeconds: 3f, clearanceLead: 2f).NeedToMove);

    // the lead also tightens the travel budget: same zone, but no time left to cross it
    var tight = ArenaPathfinder.Solve(Zone(c, now.AddSeconds(2)), now, horizonSeconds: 5f, clearanceLead: 1.9f);
    t.True("with almost no budget left the solve still commits to moving", tight.NeedToMove);

    // a lead of zero is exactly the old behaviour
    var plain = ArenaPathfinder.Solve(Zone(c, now.AddSeconds(2)), now, horizonSeconds: 5f);
    var zero = ArenaPathfinder.Solve(Zone(c, now.AddSeconds(2)), now, horizonSeconds: 5f, clearanceLead: 0f);
    t.True("lead 0 changes nothing", plain.NeedToMove == zero.NeedToMove && plain.Target == zero.Target);

    // and it never sends anyone into the zone it is avoiding
    var led = ArenaPathfinder.Solve(Zone(c, now.AddSeconds(3)), now, horizonSeconds: 5f, clearanceLead: 1.5f);
    t.True("the spot it picks is outside the AOE", !led.Found || (led.Target - c).Length() > 8f);
}

// ---------------------------------------------------------------------------
// The route, not just the destination
//
// A navmesh follower walks the points it is handed and does no pathfinding of its own. Handing it only
// the destination makes it take the straight chord -- through whatever the dodge was bending around.
// Seen in Dark Artistry: the player was clear at 8.79y from an 8y circle and was walked inward to 7.26y
// at full run speed, still inside when it resolved.
//
// The setup boxes the player in: standing in danger, ringed by more of it, with one gap. Escaping means
// going through the gap, so the straight line to safety is guaranteed to be unsafe.
// ---------------------------------------------------------------------------
t.Section("Dodge route");
{
    var c = new WPos(100f, 100f);
    var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    var hints = new AIHints { Center = c, Bounds = new ArenaBoundsCircle(30f), PlayerPosition = c };

    hints.AddForbiddenZone(new AOEShapeCircle(6.5f), c, default, now);          // the ground underfoot
    for (var deg = 0; deg < 360; deg += 20)                                     // a ring with one gap
    {
        if (deg is >= 60 and <= 100)
            continue;
        var a = deg * MathF.PI / 180f;
        hints.AddForbiddenZone(new AOEShapeCircle(4f), c + new WDir(MathF.Sin(a) * 9f, MathF.Cos(a) * 9f), default, now);
    }

    var spot = ArenaPathfinder.Solve(hints, now, horizonSeconds: 5f, safetyMargin: 0f, cellSize: 0.5f);
    t.True("boxed in, it decides to move", spot.NeedToMove && spot.Found);
    t.True("a route was produced", spot.Route is { Count: > 0 });

    if (spot.Route is { Count: > 0 } route)
    {
        static bool CrossesDanger(AIHints h, WPos a, WPos b)
        {
            var d = b - a;
            var steps = Math.Max(1, (int)MathF.Ceiling(d.Length() / 0.25f));
            for (var s = 0; s <= steps; ++s)
            {
                var pt = a + (d * ((float)s / steps));
                foreach (var z in h.ForbiddenZones)
                    if (z.Contains(pt))
                        return true;
            }
            return false;
        }

        // every leg except the first (which starts on the dangerous ground underfoot) must stay clear
        var clear = true;
        for (var i = 1; i < route.Count; ++i)
            if (CrossesDanger(hints, route[i - 1], route[i]))
                clear = false;
        t.True("no later leg of the route passes back through danger", clear);
        t.True("the route ends at the chosen destination", route[^1].AlmostEqual(spot.Target, 1f));
        // without this the rest proves nothing: the destination has to be somewhere the old
        // single-point handoff would have walked straight through danger to reach
        t.True("and the straight line to it would NOT have been safe", CrossesDanger(hints, c, spot.Target));
    }
}

// ---------------------------------------------------------------------------
// Pending effects
//
// The server announces a resolved action before the client applies it. In that window a healer can
// already know a raidwide has landed and for how much — which is the whole value, since acting on it
// after the HP bar moves is acting late.
//
// Pruned by expiry rather than by confirmation: some effects never confirm at all (overkill damage, a
// heal into a full bar, a reapplied buff), so a list waiting for confirmation would leak instead of
// settling.
// ---------------------------------------------------------------------------
t.Section("Pending effects");
{
    var ws = new WorldState(10_000_000, "test");
    ws.Execute(new WorldState.OpFrameStart(Frame(ws, 0), TimeSpan.Zero));
    const ulong boss = 0x40000BB1, player = 0x10000BB1;
    ws.Execute(new ActorState.OpCreate(boss, 0x1234, 0, "Boss", 0, ActorType.Enemy, new Vector4(0, 0, 0, 0), 5f, default, true, false, 0));
    ws.Execute(new ActorState.OpCreate(player, 0, 1, "P", 0, ActorType.Player, new Vector4(0, 0, 10, 0), 0.5f, default, true, true, 0));
    ws.Execute(new ActorState.OpHPMP(player, new ActorHPMP(100000, 100000, 0, 10000, 10000)));

    // one damage effect of 40000 aimed at the player: type 3 in byte 0, value in the top ushort
    var dmg = (ulong)ActionEffectType.Damage | ((ulong)40000 << 48);
    var ev = new ActorCastEvent(ActionID.MakeSpell(1000u), player, default, default, 42u);
    ev.Targets.Add(new ActorCastEvent.Target(player, [dmg, 0, 0, 0, 0, 0, 0, 0]));
    ws.Execute(new ActorState.OpCastEvent(boss, ev));

    var pc = ws.Actors.Find(player)!;
    t.Eq("the announced damage is pending", pc.PendingHPDifference, -40000);
    t.Eq("HP after it lands is known now", pc.PendingHPRaw, 60000);
    t.True("the HP bar has NOT moved yet", pc.HPMP.CurHP == 100000);
    t.True("and it does not read as lethal", !pc.PendingDead);

    // a second hit that would kill
    var lethal = (ulong)ActionEffectType.Damage | ((ulong)65000 << 48);
    var ev2 = new ActorCastEvent(ActionID.MakeSpell(1001u), player, default, default, 43u);
    ev2.Targets.Add(new ActorCastEvent.Target(player, [lethal, 0, 0, 0, 0, 0, 0, 0]));
    ws.Execute(new ActorState.OpCastEvent(boss, ev2));
    t.True("two hits stack into a lethal total", pc.PendingDead);

    // a status application
    var status = (ulong)ActionEffectType.ApplyStatusEffectTarget | ((ulong)1234 << 48);
    var ev3 = new ActorCastEvent(ActionID.MakeSpell(1002u), player, default, default, 44u);
    ev3.Targets.Add(new ActorCastEvent.Target(player, [status, 0, 0, 0, 0, 0, 0, 0]));
    ws.Execute(new ActorState.OpCastEvent(boss, ev3));
    t.True("a status application is pending too", pc.PendingStatuses.Count == 1 && pc.PendingStatuses[0].StatusId == 1234u);

    // nothing confirms; everything expires rather than leaking
    ws.Execute(new WorldState.OpFrameStart(Frame(ws, 1, 4f), TimeSpan.Zero));
    t.Eq("unconfirmed damage expires", pc.PendingHPDifference, 0);
    t.Eq("unconfirmed statuses expire", pc.PendingStatuses.Count, 0);
    t.True("and HP reads as the real value again", pc.PendingHPRaw == 100000);
}


// ---- Timeline: NextTransitionWithFlag ----
//
// Built from the module author's DECLARED durations, from the state the machine is in. BossmodReborn does the same,
// so a ported component gets the answer it was written against -- including DateTime.MaxValue for "I cannot say",
// which is part of the contract rather than a stub: a fight that has gone off-script must not invent a time.
{
    var tlWs = new WorldState(1000UL, "test");
    const ulong tlBossId = 0x1000UL;
    tlWs.Execute(new WorldState.OpFrameStart(Frame(tlWs, 0), TimeSpan.Zero));
    tlWs.Execute(new ActorState.OpCreate(tlBossId, 0x9000u, 1, "boss", 0, ActorType.Enemy,
        new Vector4(100, 0, 100, 0), 5f, new ActorHPMP(1000, 1000, 0, 0, 0), true, false, 0));
    var tlBoss = tlWs.Actors.Find(tlBossId)!;
    var tlM = new TimelineModule(tlWs, tlBoss);
    tlM.BuildStates();   // states are built explicitly, not by Update
    tlM.Update();

    t.True("before the pull a timeline has not started", tlM.StateMachine.ActiveState == null && tlM.StateMachine.ActivePhaseIndex == -1);
    t.True("and gives no answer, rather than a guess",
        tlM.StateMachine.NextTransitionWithFlag(StateMachine.StateHint.Raidwide) == DateTime.MaxValue);

    tlWs.Execute(new ActorState.OpCombat(tlBossId, true));
    tlM.Update();
    t.True("the pull starts it, waiting on the opener's cast", tlM.StateMachine.ActiveState is { Name: "" } && tlM.StateMachine.ActivePhaseIndex == 0);

    var tl0 = tlWs.CurrentTime;
    tlWs.Execute(new ActorState.OpCastInfo(tlBossId, new ActorCastInfo { Action = ActionID.MakeSpell(7001u), TotalTime = 5f }));
    tlM.Update();
    t.True("the opener's cast moves it onto the opener", tlM.StateMachine.ActiveState?.Name == "opener");

    // opener 5 + buster's wait 3 and cast 4 + wide's wait 2 and cast 6 = 20s from the transition
    var tlWide = tlM.StateMachine.NextTransitionWithFlag(StateMachine.StateHint.Raidwide);
    t.Near("raidwide is the sum of declared durations up to and including it",
        (float)(tlWide - tl0).TotalSeconds, 20f, 0.2f);

    // the tankbuster is nearer: the walk must stop at the FIRST match, not the last
    var tlBuster = tlM.StateMachine.NextTransitionWithFlag(StateMachine.StateHint.Tankbuster);
    t.Near("tankbuster is the nearer flag", (float)(tlBuster - tl0).TotalSeconds, 12f, 0.2f);
    t.True("and it lands before the raidwide", tlBuster < tlWide);

    t.True("a flag nothing carries is unknown, not zero",
        tlM.StateMachine.NextTransitionWithFlag(StateMachine.StateHint.Knockback) == DateTime.MaxValue);

    tlWs.Execute(new ActorState.OpCastInfo(tlBossId, null));
    tlM.Update();
    tlWs.Execute(new ActorState.OpCastInfo(tlBossId, new ActorCastInfo { Action = ActionID.MakeSpell(7002u), TotalTime = 4f }));
    tlM.Update();
    t.True("the next cast moves it again", tlM.StateMachine.ActiveState?.Name == "buster");
    t.True("and the raidwide is nearer than it was",
        tlM.StateMachine.NextTransitionWithFlag(StateMachine.StateHint.Raidwide) < tlWide);
}

// ---- A push along a facing must land inside the floor and clear of the AOEs ----
// Abductor, 2026-10-19: Buffet pushes 24 yalms along the wind's facing, and its landing guard projected the push away
// from the wind instead.
{
    var kbCenter = new WPos(0f, 0f);
    var north = new WDir(0f, 24f);
    var tornado = new AOEInstance(new AOEShapeCircle(4f), new WPos(10f, 16f));
    var sd = new SDKnockbackInCircleFixedDirectionMixedAOEs(kbCenter, north, 18f, [tornado], 1);
    t.True("standing 20 behind the centre lands 4 past it: allowed", sd.Distance(new WPos(0f, -20f)) > 0f);
    t.True("standing at the centre lands at 24, past 18: forbidden", sd.Distance(new WPos(0f, 0f)) <= 0f);
    t.True("landing in the tornado is forbidden too", sd.Distance(new WPos(10f, -8f)) <= 0f);
}

// ---- A yes/no knockback guard holds no margin: read as a distance, the default margin of 1 forbade the whole floor ----
// Durga's Thermobaric Charge: a 40y push away from where it drops, guarded at 39y on a 40-by-40 floor. Safe ground
// answers 1, and 1 is within a margin of 1.0 (Saar's, the roommate's, the default), so every point read as touching
// (2026-11-03; Korha's 0.9 hid it).
{
    var ygNow = new DateTime(2026, 11, 3, 22, 0, 0);
    var ygCenter = new WPos(120f, 0f);
    var ygOrigin = new WPos(136.7f, 16.7f);            // dropped in the south-east corner
    var ygAcross = new WPos(134.3f, 14.3f);            // a step off it toward the middle: pushed across the floor
    var ygWall = new WPos(137.7f, 17.7f);              // the wall side of it: pushed into the corner
    var ygGuard = new SDKnockbackInAABBRectAwayFromOrigin(ygCenter, ygOrigin, 39f, 20f, 20f);
    t.True("pushed across, the 39y push stays on the floor", ygGuard.Distance(ygAcross) > 0f);
    t.True("pushed into the corner, it does not", ygGuard.Distance(ygWall) <= 0f);

    var ygHints = new AIHints();
    ygHints.AddForbiddenZone(ygGuard, ygNow.AddSeconds(2));
    t.False("at the default margin of 1, the spot that pushes across is not danger",
        ygHints.DangerAt(ygAcross, ygNow.AddSeconds(5), ygNow, 1f).Risky);
    t.True("and the wall side still is", ygHints.DangerAt(ygWall, ygNow.AddSeconds(5), ygNow, 1f).Risky);

    // the 0/1 family (Knockback/), which says 1 for safe ground as well
    var ygSquare = new SDKnockbackInAABBSquareAwayFromOrigin(ygCenter, ygOrigin, 39f, 20f);
    var ygSquareHints = new AIHints();
    ygSquareHints.AddForbiddenZone(ygSquare, ygNow.AddSeconds(2));
    t.False("a 0/1 guard's safe ground is not danger at margin 1 either",
        ygSquareHints.DangerAt(ygAcross, ygNow.AddSeconds(5), ygNow, 1f).Risky);
    t.True("and its fatal ground is", ygSquareHints.DangerAt(ygWall, ygNow.AddSeconds(5), ygNow, 1f).Risky);
}

// ---- A zone's bounding circle holds the whole shape, and nothing outside it is nearer than the circle ----
// Elm Gigas, 2026-10-19: the solver measured 36 zones against every cell of its grid, most of them small capsules a
// long way off. The circle lets it skip those, which is only sound if both of these hold for every shape that names one.
{
    var bndOrigin = new WPos(3f, -2f);
    (string Name, ShapeDistance Shape)[] bndShapes =
    [
        ("circle", new SDCircle(bndOrigin, 6f)),
        ("capsule", new SDCapsule(bndOrigin, 30f.Degrees(), 12f, 4.2f)),
        ("capsule of no length", new SDCapsule(bndOrigin, 0f.Degrees(), 0f, 4.2f)),
        ("short arc capsule", new SDArcCapsule(new WPos(20f, 0f), new WPos(0f, 0f), 0.6f.Radians(), 4.2f)),
        ("arc capsule the other way", new SDArcCapsule(new WPos(0f, 25f), new WPos(0f, 0f), (-1.1f).Radians(), 4.2f)),
        ("arc capsule past half a turn", new SDArcCapsule(new WPos(15f, 5f), new WPos(0f, 0f), 4.5f.Radians(), 3f)),
        ("arc capsule past a full turn", new SDArcCapsule(new WPos(10f, 0f), new WPos(0f, 0f), 7f.Radians(), 2f)),
        ("rect", new SDRect(bndOrigin, 70f.Degrees(), 30f, 0f, 3f)),
        ("rect reaching back", new SDRect(bndOrigin, (-140f).Degrees(), 12f, 8f, 5f)),
        ("cone", new SDCone(bndOrigin, 40f, 120f.Degrees(), 60f.Degrees())),
        ("donut sector", new SDDonutSector(bndOrigin, 8f, 20f, 45f.Degrees(), 30f.Degrees())),
        ("donut", new SDDonut(bndOrigin, 6f, 15f)),
        ("cross", new SDCross(bndOrigin, 15f.Degrees(), 30f, 4f)),
        ("union", new SDUnion([new SDCircle(new WPos(-10f, 0f), 3f), new SDRect(new WPos(8f, 8f), 0f.Degrees(), 6f, 0f, 2f)])),
        ("intersection", new SDIntersection([new SDCircle(bndOrigin, 10f), new SDInvertedCircle(bndOrigin, 4f)])),
    ];
    foreach (var (bndName, bndShape) in bndShapes)
    {
        if (bndShape.Bounds() is not { } bound)
        {
            t.True($"{bndName}: names a bounding circle", false);
            continue;
        }
        var inside = 0;
        var escapesCircle = 0;
        var nearerThanCircle = 0;
        for (var bx = -60f; bx <= 60f; bx += 0.5f)
        {
            for (var bz = -60f; bz <= 60f; bz += 0.5f)
            {
                var p = new WPos(bx, bz);
                var d = bndShape.Distance(p);
                var toCircle = (p - bound.Center).Length() - bound.Radius;
                if (d <= 0f)
                {
                    ++inside;
                    if (toCircle > 1e-3f)
                        ++escapesCircle;
                }
                if (toCircle > 0f && d < toCircle - 1e-3f)
                    ++nearerThanCircle;
            }
        }
        t.True($"{bndName}: everything it forbids is inside its circle ({escapesCircle} of {inside} points outside)", inside > 0 && escapesCircle == 0);
        t.True($"{bndName}: nothing outside the circle measures nearer than the circle ({nearerThanCircle} points)", nearerThanCircle == 0);
    }
    t.True("an inverted shape names no circle", new SDInvertedCircle(bndOrigin, 6f).Bounds() == null);
    t.True("nor a union with one in it", new SDUnion([new SDCircle(bndOrigin, 3f), new SDInvertedCircle(bndOrigin, 6f)]).Bounds() == null);
    t.True("nor a triangle, whose distance runs short past a corner",
        new SDTri(bndOrigin, new RelTriangle(new WDir(0f, 0f), new WDir(5f, 0f), new WDir(0f, 5f))).Bounds() == null);
}

// ---- The solver answers the same whether or not the zones name their circles ----
// The circles, the touch tables kept per margin and the grids shared within a solve are all meant to change only the
// cost. A floor full of rolling capsules, lines and a cone, solved with the shapes as they are and again with every one
// hiding its circle, must come out the same at the margin and at none.
{
    var bndNow = new DateTime(2026, 10, 19, 18, 23, 0, DateTimeKind.Utc);
    AIHints Scene(bool hideBounds, WPos player)
    {
        var h = new AIHints { Center = new WPos(0f, 0f), Bounds = new ArenaBoundsCircle(29.5f), PlayerPosition = player };
        void Add(ShapeDistance sd, double seconds) => h.AddForbiddenZone(hideBounds ? new HiddenBounds(sd) : sd, bndNow.AddSeconds(seconds));
        for (var i = 0; i < 8; ++i)
        {
            var at = new WPos(18f * MathF.Sin(i * 0.785f), 18f * MathF.Cos(i * 0.785f));
            Add(new SDArcCapsule(at, new WPos(0f, 0f), 0.3f.Radians(), 4.2f), 0d);
            foreach (var ahead in new[] { 1.5, 2.3, 3.1 })
                Add(new SDArcCapsule(at, new WPos(0f, 0f), (0.23f * (float)ahead).Radians(), 4.2f), ahead);
        }
        Add(new SDRect(new WPos(28f, -10f), (-56f).Degrees(), 70f, 0f, 3f), 0.7d);
        Add(new SDRect(new WPos(28f, 12f), (-140f).Degrees(), 70f, 0f, 3f), 1.7d);
        Add(new SDCone(new WPos(0f, 0f), 40f, 120f.Degrees(), 60f.Degrees()), 3.4d);
        Add(new SDCross(new WPos(-6f, 4f), 0f.Degrees(), 60f, 4f), 4.6d);
        return h;
    }
    var differ = 0;
    var cases = 0;
    foreach (var bndMargin in new[] { 1f, 0f })
    {
        for (var px = -24f; px <= 24f; px += 8f)
        {
            for (var pz = -24f; pz <= 24f; pz += 8f)
            {
                var start = new WPos(px, pz);
                if (start.ToVec2().Length() > 27f)
                    continue;
                var a = ArenaPathfinder.Solve(Scene(false, start), bndNow, horizonSeconds: 5f, safetyMargin: bndMargin, clearanceLead: 1f);
                var b = ArenaPathfinder.Solve(Scene(true, start), bndNow, horizonSeconds: 5f, safetyMargin: bndMargin, clearanceLead: 1f);
                ++cases;
                if (a.NeedToMove != b.NeedToMove || a.Found != b.Found || a.Target != b.Target || a.Waypoint != b.Waypoint || (a.Route?.Count ?? -1) != (b.Route?.Count ?? -1))
                    ++differ;
            }
        }
    }
    t.True($"the same answers with the circles as without, at margin 1 and 0 ({differ} of {cases} starts differ)", cases > 40 && differ == 0);

    // A grid kept for one solve is not the next one's: the dodge adds an obstacle over a floorless target and solves
    // again (AIManager's floor probe), and that second solve must route round it.
    var probe = Scene(false, new WPos(0f, 18f));
    var before = ArenaPathfinder.Solve(probe, bndNow, horizonSeconds: 5f, safetyMargin: 1f, clearanceLead: 1f);
    probe.TemporaryObstacles.Add(new SDCircle(before.Target, 2f));
    var after = ArenaPathfinder.Solve(probe, bndNow, horizonSeconds: 5f, safetyMargin: 1f, clearanceLead: 1f);
    t.True($"an obstacle added between solves moves the answer off it ({(after.Target - before.Target).Length():0.0}y away)",
        before.Found && after.Found && (after.Target - before.Target).Length() >= 2f);
}

// ---- The frame cost line ----
{
    var cost = new FrameCost();
    t.True("nothing timed, nothing to say", cost.Summarise() == null);
    for (var i = 0; i < 100; ++i)
    {
        cost.Add(FrameCost.Stage.Sync, 0.2);
        cost.Add(FrameCost.Stage.Dodge, i == 70 ? 25.0 : 1.0);
        cost.EndTick(1d / 30d);
        cost.AddDraw(0.5);
    }
    cost.Add(FrameCost.Stage.Dodge, 99.0);
    cost.DiscardTick();
    var costLine = cost.Summarise() ?? "";
    t.True($"the line counts the fight's frames and names the slowest and its stage: {costLine}",
        costLine.Contains("100 frames") && costLine.Contains("max 25.2ms") && costLine.Contains("dodge 25.0") && costLine.Contains("0:02"));
    t.True("and starts afresh for the next fight", cost.Summarise() == null && cost.Frames == 0);
}

// ---- Frame drops, and what they were made of ----
// A frame's length is known one tick late, so a drop is charged with the update and drawing of the tick before.
{
    var cost = new FrameCost();
    var dropsSeen = new List<FramePerf>();
    var windowsSeen = new List<FramePerf>();
    for (var i = 0; i < 300; ++i)
    {
        // tick 100 runs a 90ms dodge: the frame measured at tick 101 is 120ms long. Tick 200 is cheap, and the frame
        // measured at 201 is 150ms with a 110ms collection in it. Tick 250 is cheap and its frame is 200ms of nobody's.
        cost.Add(FrameCost.Stage.Sync, 0.5);
        cost.Add(FrameCost.Stage.Dodge, i == 100 ? 90.0 : 1.0);
        var frame = i == 101 ? 0.120 : i == 201 ? 0.150 : i == 251 ? 0.200 : 0.030;
        cost.EndTick(frame, gcPauseMs: i == 201 ? 110d : 0d, gen2: i == 201 ? 1 : 0, allocKb: 12d);
        if (cost.LastDrop is { } d)
            dropsSeen.Add(d);
        if (cost.LastWindow is { } w)
            windowsSeen.Add(w);
        cost.AddDraw(0.4);
    }

    t.True($"three long frames among 30ms ones are three drops ({dropsSeen.Count})", dropsSeen.Count == 3);
    t.True("the first is charged with the slow dodge of the tick before, against a 30ms baseline",
        dropsSeen.Count == 3 && dropsSeen[0] is { Drop: true, FrameMs: 120f, BaselineMs: 30f, DodgeMs: 90f, SyncMs: 0.5f, GcPauseMs: 0f } && MathF.Abs(dropsSeen[0].DrawMs - 0.4f) < 1e-4f);
    t.True("the second carries the collection and the update's allocation", dropsSeen.Count == 3 && dropsSeen[1] is { GcPauseMs: 110f, Gen2: 1, DodgeMs: 1f, AllocKb: 12f });
    // the first five seconds hold the 90ms dodge and the 120ms frame: about 164 frames, 1.5ms of dodge and 30.5ms a frame
    t.True($"five-second windows average what their frames held ({windowsSeen.Count})",
        windowsSeen.Count == 1 && windowsSeen[0] is { Drop: false } w0 && w0.Frames is > 150 and < 170 && w0.DodgeMs is > 1.4f and < 1.7f && w0.FrameMs is > 30f and < 31f);
    var dropLine = cost.Summarise() ?? "";
    t.True($"the line counts the drops and whose they were: {dropLine}",
        dropLine.Contains("drops (twice the running median and 25ms over it): 3,") && dropLine.Contains("mostly Minerva's in 1, mostly the collector's in 1, neither in 1")
        && dropLine.Contains("Worst 200ms"));

    var steady = new FrameCost();
    for (var i = 0; i < 200; ++i)
    {
        steady.Add(FrameCost.Stage.Sync, 0.5);
        steady.EndTick(i % 2 == 0 ? 0.085 : 0.095);
    }
    t.True("a steady 11 fps has no drops", (steady.Summarise() ?? "").Contains("No frame drops."));

    var perfOut = new System.IO.StringWriter();
    var perfWorld = new WorldState(10_000_000, "test");
    using (var rec = new ReplayRecorder(perfWorld, perfOut))
        perfWorld.Execute(new OpFramePerf(new FramePerf(true, 1, 120f, 30f, 0.5f, 0f, 90f, 0.02f, 0.4f, 0f, 0, 0, 0, 12f)));
    var perfLine = perfOut.ToString().Split('\n').FirstOrDefault(l => l.Contains(" PERF ")) ?? "";
    t.True($"a drop is one PERF line in the recording: {perfLine.Trim()}", perfLine.Trim().EndsWith("PERF 1 1 120.0 30.0 0.50 0.00 90.00 0.02 0.40 0.0 0 0 0 12"));
    using var perfReader = new System.IO.StringReader(perfOut.ToString());
    t.True("and a recording with PERF lines still parses", ReplayParser.ParseTimeline(perfReader) != null);
}

// ---- A walk that starts beside a zone is not leaving it ----
// Elm Gigas, 2026-10-19, Saar: 0.5y outside an Ancient Aero line, inside the safety margin, the last-resort door was 8.2y
// across the line, which fired in a second. Counted as leaving the line, the walk passed; it is crossing it.
{
    var walkNow = new DateTime(2026, 10, 19, 21, 15, 10, DateTimeKind.Utc);
    var beside = new AIHints { Center = new WPos(0f, 0f), Bounds = new ArenaBoundsCircle(30f) };
    beside.AddForbiddenZone(new SDRect(new WPos(-30f, 0f), 90f.Degrees(), 60f, 0f, 3f), walkNow.AddSeconds(1d));
    var start = new WPos(0f, 3.5f);
    var across = new WPos(0f, -5f);
    t.True("counted by the margin, standing beside the line reads as leaving it", beside.WalkIsClear(start, across, walkNow, 1f, 6f));
    t.True("counted by what the start is inside, the walk across it is not clear", !beside.WalkIsClear(start, across, walkNow, 1f, 6f, leavingMargin: 0f));
    t.True("and one that starts inside it is still leaving it", beside.WalkIsClear(new WPos(0f, 2.5f), new WPos(0f, 9f), walkNow, 1f, 6f, leavingMargin: 0f));
}

// ---- Exaflare: the steps behind the next one are danger too ----
// Moko the Restless, 2026-10-18: Spearman's Orders lines step 3.5y every 0.6s. With only the next step forbidden the
// dodge stepped forward along the lane and was caught by the step after.
{
    var exWs = new WorldState(1000UL, "test");
    exWs.Execute(new WorldState.OpFrameStart(Frame(exWs, 0), TimeSpan.Zero));
    exWs.Execute(new ActorState.OpCreate(0x1300UL, 0x9300u, 1, "boss", 0, ActorType.Enemy, new Vector4(0, 0, 0, 0), 1f, new ActorHPMP(1000, 1000, 0, 0, 0), true, false, 0));
    exWs.Execute(new ActorState.OpCreate(0x1301UL, 0u, 0, "me", 0, ActorType.Player, new Vector4(0, 0, 7, 0), 0.5f, new ActorHPMP(1000, 1000, 0, 0, 0), true, true, 0));
    var exM = new TestModule(exWs, exWs.Actors.Find(0x1300UL)!) { Arena = new NullArena() };
    var spears = new Minerva.Components.Exaflare(exM, new AOEShapeRect(3f, 2f, 0.474f));
    spears.Lines.Add(new(new WPos(0f, 0f), new WDir(0f, 3.474f), exWs.FutureTime(0.6), 0.6, 12, 4));
    var exH = new AIHints { Center = new WPos(0f, 0f), Bounds = new ArenaBoundsCircle(30f) };
    spears.AddAIHints(0, exWs.Actors.Find(0x1301UL)!, default, exH);
    t.Eq("every step shown reaches the dodge, not only the next", exH.ForbiddenZones.Count, 4);
    var twoAhead = new WPos(0f, 7.5f);
    t.True("two steps along the lane is danger, at that step's own time",
        exH.ForbiddenZones.Exists(z => z.ShapeDistance.Distance(twoAhead) <= 0f && Math.Abs((z.Activation - exWs.FutureTime(1.8)).TotalSeconds) < 0.01));
    t.True("and beside the lane is not", !exH.ForbiddenZones.Exists(z => z.ShapeDistance.Distance(new WPos(3f, 7.5f)) <= 0f));
    exM.Dispose();
}

// ---- State machine: states switch components on and off, phases clear them ----
//
// Another Mount Rokkon against Splatoon's presets, 2026-10-17: everything a state activated used to be on for the
// whole phase and nothing was switched off, so components that remember (Gorai's cross, Moko's Oni's Claw, Unnatural
// Wail's targets) drew stale danger all fight. Now the states run as BossmodReborn runs them.
{
    var smWs = new WorldState(1000UL, "test");
    const ulong smBossId = 0x1100UL;
    smWs.Execute(new WorldState.OpFrameStart(Frame(smWs, 0), TimeSpan.Zero));
    smWs.Execute(new ActorState.OpCreate(smBossId, 0x9100u, 1, "boss", 0, ActorType.Enemy,
        new Vector4(0, 0, 0, 0), 5f, new ActorHPMP(1000, 1000, 0, 0, 0), true, false, 0));
    var sm = new StateTestModule(smWs, smWs.Actors.Find(smBossId)!) { Arena = new NullArena() };
    sm.BuildStates();
    sm.Update();
    t.True("before the pull nothing a state switches on is on", sm.FindComponent<StateCompA>() == null && sm.FindComponent<StateKeep>() == null);
    t.Eq("and the module's own update has not run", sm.ModuleUpdates, 0);

    smWs.Execute(new ActorState.OpCombat(smBossId, true));
    sm.Update();
    t.True("the pull enters the first state, and what it switches on is on", sm.FindComponent<StateCompA>() != null && sm.FindComponent<StateKeep>() != null);
    t.True("the module's own update runs once the fight is on", sm.ModuleUpdates > 0);

    smWs.Execute(new ActorState.OpCastInfo(smBossId, new ActorCastInfo { Action = ActionID.MakeSpell(8001u), TotalTime = 3f }));
    sm.Update();
    t.True("its cast moves the walk on, and the component stays for the cast", sm.StateMachine.ActiveState?.Name == "a" && sm.FindComponent<StateCompA>() != null);
    smWs.Execute(new ActorState.OpCastInfo(smBossId, null));
    sm.Update();
    t.True("the cast ending switches it off", sm.FindComponent<StateCompA>() == null);
    var first = sm.FindComponent<StateCompB>();
    t.True("and the next state switches its own on", sm.StateMachine.ActiveState?.Name == "b" && first != null);

    smWs.Execute(new ActorState.OpCastEvent(smBossId, new ActorCastEvent(ActionID.MakeSpell(8002u), 0, default, default, 1)));
    sm.Update();
    var fresh = sm.FindComponent<StateCompB>();
    t.True("a reset hands the next round a fresh component, not one that remembers", fresh != null && !ReferenceEquals(fresh, first) && fresh!.Hits == 0);
    t.Eq("and the walk has gone on to the timeout", sm.StateMachine.ActiveState?.Name, "wait");

    StateTestModuleStates.NextPhase = true;
    sm.Update();
    t.Eq("a phase change moves to the next phase", sm.StateMachine.ActivePhaseIndex, 1);
    t.True("and clears the last phase's components", sm.FindComponent<StateCompB>() == null);
    t.True("except one that keeps across phases", sm.FindComponent<StateKeep>() != null);
    t.True("a phase that ends on its boss's death is not the module's own end", !sm.HasOwnEnd);
    StateTestModuleStates.NextPhase = false;
    sm.Dispose();
}

// a branch: whichever cast the boss starts picks the chain
{
    var fkWs = new WorldState(1000UL, "test");
    const ulong fkBossId = 0x1200UL;
    fkWs.Execute(new WorldState.OpFrameStart(Frame(fkWs, 0), TimeSpan.Zero));
    fkWs.Execute(new ActorState.OpCreate(fkBossId, 0x9200u, 1, "boss", 0, ActorType.Enemy,
        new Vector4(0, 0, 0, 0), 5f, new ActorHPMP(1000, 1000, 0, 0, 0), true, false, 0));
    var fk = new ForkTestModule(fkWs, fkWs.Actors.Find(fkBossId)!) { Arena = new NullArena() };
    fk.BuildStates();
    fkWs.Execute(new ActorState.OpCombat(fkBossId, true));
    fk.Update();
    fkWs.Execute(new ActorState.OpCastInfo(fkBossId, new ActorCastInfo { Action = ActionID.MakeSpell(9002u), TotalTime = 4f }));
    fk.Update();
    t.Eq("a fork follows the cast that started", fk.StateMachine.ActiveState?.Name, "right");
    t.True("and only that branch's component is on", fk.FindComponent<StateCompB>() != null && fk.FindComponent<StateCompA>() == null);
    fk.Dispose();
}

// ---------------------------------------------------------------------------
// Arena clipping: the radar cuts AOE fills off at the field edge by geometry (cone contour, intersected
// with the field polygon, triangulated). This is the exact sequence ImGuiArena.FillClipped runs, minus
// the draw calls -- so what is asserted here is what the radar paints.
// ---------------------------------------------------------------------------
t.Section("Arena clipping");
{
    var center = new WPos(100, 100);
    var clipper = new PolygonClipper();

    static WDir[] Offsets(IReadOnlyList<WPos> loop, WPos center)
    {
        var r = new WDir[loop.Count];
        for (var i = 0; i < loop.Count; ++i)
            r[i] = loop[i] - center;
        return r;
    }

    static float Area(RelTriangle[] tris)
    {
        var sum = 0f;
        foreach (var tri in tris)
            sum += MathF.Abs(((tri.B.X - tri.A.X) * (tri.C.Z - tri.A.Z)) - ((tri.B.Z - tri.A.Z) * (tri.C.X - tri.A.X))) * 0.5f;
        return sum;
    }

    static float Reach(RelTriangle[] tris)
    {
        var max = 0f;
        foreach (var tri in tris)
            max = MathF.Max(max, MathF.Max(tri.A.Length(), MathF.Max(tri.B.Length(), tri.C.Length())));
        return max;
    }

    // A Rotten Affair's Glory: a 50y, 90-degree cone on a 25y FATE ring
    var field = new PolygonClipper.Operand(clipper.Simplify(new PolygonClipper.Operand(Offsets(new ArenaBoundsCircle(25f).Contour(center), center))));
    var cone = new PolygonClipper.Operand();
    foreach (var loop in new AOEShapeCone(50f, 45f.Degrees()).Contours(center, default))
        cone.AddContour(Offsets(loop, center));
    var clippedCone = clipper.Intersect(cone, field);
    var coneTris = clippedCone.Triangulate();
    t.Eq("cone clipped to one piece", clippedCone.Parts.Count, 1);
    t.True("cone clip produced triangles", coneTris.Length > 0);
    t.True("nothing reaches past the ring", Reach(coneTris) <= 25.05f);
    t.Near("clipped cone is a quarter of the ring", Area(coneTris), MathF.PI * 25f * 25f / 4f, 12f);

    // Lost on the Wind's Tendon Ripper: a 60y plus, 8 wide, on a 24y ring -- the first concave shape to go
    // through the clip-and-triangulate path. A wedge-shaped fill on the radar means the triangulator bridged
    // the notches, so beyond area and reach every triangle's centre must itself lie inside the cross.
    static float GridArea(Func<WPos, bool> inside, WPos center, float half)
    {
        const float step = 0.25f;
        var n = 0;
        for (var x = -half; x <= half; x += step)
            for (var z = -half; z <= half; z += step)
                if (inside(center + new WDir(x, z)))
                    n++;
        return n * step * step;
    }
    var ringField = new PolygonClipper.Operand(clipper.Simplify(new PolygonClipper.Operand(Offsets(new ArenaBoundsCircle(24f).Contour(center), center))));
    foreach (var (origin, rot, label) in new[] { (center, default(Angle), "centred"), (center + new WDir(-8f, 4f), -135f.Degrees(), "off-centre, rotated") })
    {
        var cross = new AOEShapeCross(60f, 4f);
        var subject = new PolygonClipper.Operand();
        foreach (var loop in cross.Contours(origin, rot))
            subject.AddContour(Offsets(loop, center));
        var clippedCross = clipper.Intersect(subject, ringField);
        var crossTris = clippedCross.Triangulate();
        t.True($"cross ({label}) clip produced triangles", crossTris.Length > 0);
        t.True($"cross ({label}) stays inside the ring", Reach(crossTris) <= 24.05f);
        var expected = GridArea(q => cross.Check(q, origin, rot) && q.InCircle(center, 24f), center, 24f);
        t.Near($"cross ({label}) fill area matches the shape", Area(crossTris), expected, expected * 0.03f);
        var outside = 0;
        foreach (var tri in crossTris)
        {
            var c = center + (tri.A + tri.B + tri.C) * (1f / 3f);
            if (!cross.Check(c, origin, rot))
                outside++;
        }
        t.Eq($"cross ({label}): no triangle lies outside the cross", outside, 0);
    }

    // a 10-25y donut on a 20y ring: the donut contour is one loop with a seam, and the hole must survive
    var donut = new PolygonClipper.Operand();
    foreach (var loop in new AOEShapeDonut(10f, 25f).Contours(center, default))
        donut.AddContour(Offsets(loop, center));
    var ring = new PolygonClipper.Operand(clipper.Simplify(new PolygonClipper.Operand(Offsets(new ArenaBoundsCircle(20f).Contour(center), center))));
    var clippedDonut = clipper.Intersect(donut, ring);
    var donutTris = clippedDonut.Triangulate();
    t.True("donut clip produced triangles", donutTris.Length > 0);
    t.True("donut clip stays inside the ring", Reach(donutTris) <= 20.05f);
    t.Near("donut hole survives the clip", Area(donutTris), MathF.PI * ((20f * 20f) - (10f * 10f)), 30f);
}

// A quest battle script plays a solo duty: walk, click, fight, in order, each step ended by what happens in the world.
// The 97 BossmodReborn scripts were ported 2026-10-01 so a duty Odysseus hands to Minerva gets finished.
t.Section("Quest battle scripts walk, click and fight in order");
{
    var ws = new WorldState(10_000_000, "test");
    ws.Execute(new WorldState.OpFrameStart(Frame(ws, 0), TimeSpan.Zero));
    const ulong me = 0x10000A01, mob = 0x40000A02, lever = 0x40000A03;
    ws.Execute(new ActorState.OpCreate(me, 0u, 0, "Hero", 0, ActorType.Player, new Vector4(0, 0, 0, 0), 0.5f, new ActorHPMP(50000, 50000, 0, 10000, 10000), true, false, 0));
    ws.Execute(new PartyState.OpModify(0, new PartyState.Member(0xC0FFEE, me)));
    var pc = ws.Actors.Find(me)!;

    Minerva.QuestBattle.QuestBattle.Navigation = null; // offline: the script's own points, straight lines
    var qb = new TestQuest(ws);
    qb.Update();
    var h = new AIHints();
    void Frame1(float x = float.NaN, float z = float.NaN)
    {
        if (!float.IsNaN(x))
            ws.Execute(new ActorState.OpMove(me, new Vector4(x, 0, z, 0)));
        qb.Update();
        h.Clear();
        h.PlayerPosition = pc.Position;
        h.SeedPotentialTargets(ws.Actors);
        qb.CalculateAIHints(0, pc, h);
    }

    Frame1();
    t.True("the script says it is playing the duty", h.QuestDriven);
    t.True("and walks the first objective's points in order",
        h.QuestTravel is { Count: 2 } p && p[0] == new Vector3(10, 0, 0) && p[1] == new Vector3(10, 0, 10));
    Frame1(9.5f, 0.2f);
    t.True("a point reached drops off the walk", h.QuestTravel is { Count: 1 } p2 && p2[0] == new Vector3(10, 0, 10));
    Frame1(10f, 9.7f);
    t.True("arriving ends the walk", h.QuestTravel == null);
    Frame1();
    t.Eq("and completes a CompleteAtDestination objective on the next frame", qb.CurrentObjectiveIndex, 1);
    t.True("whose next walk starts at once", h.QuestTravel is { Count: 1 } p3 && p3[0] == new Vector3(20, 0, 10));

    // a mob in the fight stops a Pause objective's walk; out of combat the walk resumes from where we stand
    ws.Execute(new ActorState.OpCreate(mob, 0x77u, 1, "Mob", 0, ActorType.Enemy, new Vector4(15, 0, 10, 0), 1f, new ActorHPMP(1000, 1000, 0, 0, 0), true, false, 0));
    ws.Execute(new ActorState.OpCombat(mob, true));
    Frame1();
    t.True("something to fight within reach pauses the walk", h.QuestTravel == null);
    t.True("the objective's priority raised the mob", h.PotentialTargets.Any(e => e.Actor.InstanceID == mob && e.Priority == 2));
    ws.Execute(new ActorState.OpDead(mob, true));
    Frame1();
    t.Eq("its death completes CompleteOnKilled", qb.CurrentObjectiveIndex, 2);

    // a click: the walk first, then the interact target is named
    ws.Execute(new ActorState.OpCreate(lever, 0x1EA000u, 2, "Lever", 0, ActorType.EventObj, new Vector4(30, 0, 10, 0), 0.5f, default, true, false, 0));
    ws.Execute(new ActorState.OpCombat(mob, false));
    ws.Execute(new ActorState.OpDestroy(mob));
    Frame1();
    t.True("an interact objective names what to click", h.InteractWithTarget?.InstanceID == lever);
    t.True("and walks toward it meanwhile", h.QuestTravel is { Count: > 0 });
    ws.Execute(new ActorState.OpEventState(lever, 7));
    Frame1();
    t.Eq("the clicked object's state 7 completes it", qb.CurrentObjectiveIndex, 3);
    t.True("with every objective done the script asks for nothing", h.QuestTravel == null && h.InteractWithTarget == null);
    qb.Dispose();
}

t.Section("Quest battle walks follow the navmesh's path");
{
    var ws = new WorldState(10_000_000, "test");
    ws.Execute(new WorldState.OpFrameStart(Frame(ws, 0), TimeSpan.Zero));
    const ulong me = 0x10000A11;
    ws.Execute(new ActorState.OpCreate(me, 0u, 0, "Hero", 0, ActorType.Player, new Vector4(0, 0, 0, 0), 0.5f, new ActorHPMP(50000, 50000, 0, 10000, 10000), true, false, 0));
    ws.Execute(new PartyState.OpModify(0, new PartyState.Member(0xC0FFEE, me)));
    var nav = new FakeQuestNavigation();
    Minerva.QuestBattle.QuestBattle.Navigation = nav;
    var qb = new TestQuest(ws);
    for (var i = 0; i < 50 && qb.RemainingPath.Count == 0; ++i)
    {
        qb.Update();
        Thread.Sleep(10);
    }
    t.True("each leg is asked of the mesh", nav.Asked >= 2);
    t.True("its corners become the walk, ending at the script's point",
        qb.RemainingPath.Count == 4 && qb.RemainingPath[0] == new Vector3(5, 1, 0) && qb.RemainingPath[^1] == new Vector3(10, 0, 10));
    Minerva.QuestBattle.QuestBattle.Navigation = null;
    qb.Dispose();
}

t.Section("What a quest script asks for reaches the rotation plugin");
{
    var q = new ActionQueue();
    q.Push(ActionID.MakeSpell(SCH.AID.Physick), null, ActionQueue.Priority.High);
    q.Push(ActionID.MakeSpell(Roleplay.AID.StoneIVSeventhDawn), null, ActionQueue.Priority.High);
    t.True("outside a script only role-play actions are published", Minerva.QuestBattle.RoleplayRequests.From(q).Select(a => a.ActionId).SequenceEqual(new[] { (uint)Roleplay.AID.StoneIVSeventhDawn }));
    t.Eq("a script's Physick on the wounded is a request", Minerva.QuestBattle.RoleplayRequests.From(q, questDriven: true).Length, 2);
    var duty = new ClientState.DutyAction[ClientState.NumDutyActions];
    duty[0] = new ClientState.DutyAction(ActionID.MakeSpell(SCH.AID.Physick), 1, 1);
    t.Eq("a kit's duty action is a request", Minerva.QuestBattle.RoleplayRequests.From(q, kitDutyActions: duty).Length, 2);
}

// Slings and Arrows, Saar 2026-10-05: Quimperain went from 98% to dead in 34 seconds while Saar, on Astrologian, cast
// Malefic; the duty fails when he dies. Daedalus heals the party, and solo that is the player alone.
t.Section("A healer in a scripted solo duty heals the allied NPCs");
{
    var ws = new WorldState(10_000_000, "test");
    ws.Execute(new WorldState.OpFrameStart(Frame(ws, 0), TimeSpan.Zero));
    const ulong me = 0x10000F01, quimperain = 0x40000F02, leveva = 0x40000F03, captain = 0x40000F04, far = 0x40000F05;
    ws.Execute(new ActorState.OpCreate(me, 0u, 0, "Saar", 0, ActorType.Player, new Vector4(0, 0, 0, 0), 0.5f, new ActorHPMP(2063, 2063, 0, 0, 0), true, true, 0));
    ws.Execute(new PartyState.OpModify(0, new PartyState.Member(0xC0FFEE, me)));
    ws.Execute(new ActorState.OpClassChange(me, Class.AST));
    ws.Execute(new ActorState.OpCreate(quimperain, 0x129Eu, 1, "Quimperain", 0, ActorType.Enemy, new Vector4(5, 0, 5, 0), 0.5f, new ActorHPMP(1197, 3282, 0, 0, 0), true, true, 0));
    ws.Execute(new ActorState.OpCreate(leveva, 0x129Fu, 2, "Leveva", 0, ActorType.Enemy, new Vector4(-5, 0, 5, 0), 0.5f, new ActorHPMP(2000, 5283, 0, 0, 0), true, true, 0));
    ws.Execute(new ActorState.OpCreate(captain, 0x12A1u, 3, "Pirate Captain", 0, ActorType.Enemy, new Vector4(10, 0, 10, 0), 0.5f, new ActorHPMP(1000, 8005, 0, 0, 0), true, false, 0));
    ws.Execute(new ActorState.OpCreate(far, 0x129Eu, 4, "Far", 0, ActorType.Enemy, new Vector4(50, 0, 0, 0), 0.5f, new ActorHPMP(100, 3282, 0, 0, 0), true, true, 0));
    var player = ws.Actors.Find(me)!;

    var hints = new AIHints();
    var healed = Minerva.QuestBattle.AllyHeals.Request(ws, player, hints);
    t.True("the lowest ally in reach gets Benefic II", healed?.InstanceID == quimperain
        && hints.ActionsToExecute.Entries.Count == 1 && hints.ActionsToExecute.Entries[0].action == ActionID.MakeSpell(AST.AID.BeneficII));
    t.True("never the enemy, however low", hints.ActionsToExecute.Entries.All(e => e.target?.InstanceID != captain));

    ws.Execute(new ActorState.OpHPMP(quimperain, new ActorHPMP(2400, 3282, 0, 0, 0)));
    ws.Execute(new ActorState.OpHPMP(leveva, new ActorHPMP(4000, 5283, 0, 0, 0)));
    t.True("allies above 60%: nothing asked", Minerva.QuestBattle.AllyHeals.Request(ws, player, new AIHints()) == null);

    ws.Execute(new ActorState.OpHPMP(quimperain, new ActorHPMP(1197, 3282, 0, 0, 0)));
    ws.Execute(new ActorState.OpClassChange(me, Class.SAM));
    t.True("a Samurai has no heal to ask for", Minerva.QuestBattle.AllyHeals.Request(ws, player, new AIHints()) == null);

    ws.Execute(new ActorState.OpClassChange(me, Class.WHM));
    ws.Execute(new ActorState.OpStatus(me, 0, new ActorStatus((uint)Roleplay.SID.RolePlaying, 0, DateTime.MaxValue, me)));
    t.True("playing a kit, the kit heals", Minerva.QuestBattle.AllyHeals.Request(ws, player, new AIHints()) == null);
    t.Eq("the basic heals", (Minerva.QuestBattle.AllyHeals.BasicHeal(Class.CNJ), Minerva.QuestBattle.AllyHeals.BasicHeal(Class.SCH), Minerva.QuestBattle.AllyHeals.BasicHeal(Class.SGE)), (120u, 190u, 24284u));
}


t.Section("Solo duty scripts: who walks, who pulls");
{
    t.True("a ranged role under a script closes in and never backs off",
        UptimeTargeting.ApproachOnly(new RangeBand(8f, 15f, 20f), Role.Ranged, true) == new RangeBand(0f, 15f, 20f));
    t.True("melee keeps its band", UptimeTargeting.ApproachOnly(new RangeBand(0f, 2f, 3f), Role.Melee, true) == new RangeBand(0f, 2f, 3f));
    t.True("without a script nothing changes", UptimeTargeting.ApproachOnly(new RangeBand(8f, 15f, 20f), Role.Ranged, false) == new RangeBand(8f, 15f, 20f));
    t.True("a script's duty is pulled with no boss module", UptimeTargeting.Pulls(true, false, 0));
    t.True("a script's target already fighting a mob is pulled while we are not fighting", UptimeTargeting.Pulls(true, true, 0, scriptedAndIdle: true));
    t.False("but not once we are", UptimeTargeting.Pulls(true, true, 0, scriptedAndIdle: false));
}


// A solo duty played once by hand becomes a script draft: the user, 2026-10-01, wants "something that would write it
// out into a script file", with the targets they picked and the allies they healed.
t.Section("A hand-played solo duty becomes a quest script draft");
{
    var ws = new WorldState(10_000_000, "test");
    var cap = Minerva.Generation.QuestScriptCapture.Attach(ws);
    var i = 0u;
    void Tick(float x, float z)
    {
        ws.Execute(new WorldState.OpFrameStart(Frame(ws, ++i, dtSeconds: 1f), TimeSpan.FromSeconds(1)));
        ws.Execute(new ActorState.OpMove(0x10000B01, new Vector4(x, 0, z, 0)));
    }
    ws.Execute(new WorldState.OpFrameStart(Frame(ws, 0), TimeSpan.Zero));
    ws.Execute(new WorldState.OpZoneChange(zone: 100, cfcID: 777));
    ws.Execute(new ActorState.OpCreate(0x10000B01, 0u, 0, "Hero", 0, ActorType.Player, new Vector4(0, 0, 0, 0), 0.5f, new ActorHPMP(50000, 50000, 0, 10000, 10000), true, false, 0));
    ws.Execute(new PartyState.OpModify(0, new PartyState.Member(0xC0FFEE, 0x10000B01)));
    ws.Execute(new ActorState.OpCreate(0x40000B02, 0x1EA111u, 1, "Crate", 0, ActorType.EventObj, new Vector4(20, 0, 0, 0), 0.5f, default, true, false, 0));
    ws.Execute(new ActorState.OpCreate(0x40000B03, 0x5F8u, 2, "Wounded", 0, ActorType.Enemy, new Vector4(25, 0, 5, 0), 0.5f, new ActorHPMP(4000, 10000, 0, 0, 0), true, true, 0));
    ws.Execute(new ActorState.OpCreate(0x40000B04, 0x88u, 3, "Wolf", 0, ActorType.Enemy, new Vector4(40, 0, 20, 0), 1f, new ActorHPMP(1000, 1000, 0, 0, 0), true, false, 0));
    for (var x = 0f; x <= 18f; x += 2f)
        Tick(x, 0f);
    ws.Execute(new ActorState.OpTarget(0x10000B01, 0x40000B02));
    Tick(19f, 0f);
    ws.Execute(new ActorState.OpEventState(0x40000B02, 7));
    Tick(19f, 0f);
    ws.Execute(new ActorState.OpCastEvent(0x10000B01, new ActorCastEvent(ActionID.MakeSpell(SCH.AID.Physick), 0x40000B03, default, default, 1)));
    for (var z = 0f; z <= 18f; z += 2f)
        Tick(20f + z, z);
    ws.Execute(new ActorState.OpCombat(0x10000B01, true));
    ws.Execute(new ActorState.OpCombat(0x40000B04, true));
    Tick(38f, 18f);
    ws.Execute(new ActorState.OpDead(0x40000B04, true));
    ws.Execute(new ActorState.OpCombat(0x10000B01, false));
    Tick(38f, 18f);
    cap.Finish();

    t.Eq("the duty is the one entered", cap.CFC, 777u);
    t.True("the click is read from target, stand-by and the object's change",
        cap.Interactions.Count == 1 && cap.Interactions[0].Target.OID == 0x1EA111u && cap.Interactions[0].End == Minerva.Generation.QuestScriptCapture.InteractEnd.State7);
    t.True("the fight keeps what died", cap.Fights.Count == 1 && cap.Fights[0].Kills.Count == 1 && cap.Fights[0].Kills[0].Enemy.OID == 0x88u);
    t.True("the heal on the wounded ally is kept with its HP", cap.Heals.Count == 1 && cap.Heals[0].Target.OID == 0x5F8u && Math.Abs(cap.Heals[0].HPRatio - 0.4f) < 0.01f);
    var src = Minerva.Generation.QuestScriptGenerator.Generate(cap, "TestDuty", "Test Duty", new Minerva.Generation.NullNameResolver(), "test.log");
    t.True("the draft clicks the crate and waits for its state 7", src.Contains(".WithInteract(0x1EA111u)") && src.Contains(".CompleteOnState7(0x1EA111u)"));
    t.True("then fights the wolf", src.Contains("hints.PrioritizeTargetsByOID(0x88u, 1)") && src.Contains("act.OID == 0 && !act.InCombat"));
    t.True("and keeps the wounded healed below where the player healed them", src.Contains("ActionID.MakeSpell(190u), ally5F8") && src.Contains("HPRatio < 0.45f"));
    t.True("the walk is simplified to its corners", Minerva.Generation.QuestScriptGenerator.Simplify([new(0, 0, 0), new(5, 0, 0.1f), new(10, 0, 0), new(10, 0, 10)], 2f).Count == 3);
}


// Elm Gigas, Korha 2026-10-11: a step outside an Ancient Aero line due in half a second, with another on top of him due
// in two and a half, the way out of the second ran across the first, and he was in the middle of it when it fired.
// Standing beside a telegraph is not standing in it: the cell holds every zone within the margin, and "leaving" a zone
// was allowed to mean walking its whole width.
t.Section("Beside a line about to fire, the way out does not cross it");
{
    var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    var line = new AOEShapeRect(70f, 3f);
    WPos firstFrom = new(-401.5f, 727.7f), secondFrom = new(-417.7f, 711.4f);
    Angle firstRot = (-166.585f).Degrees(), secondRot = 172.584f.Degrees();
    AIHints Lines(WPos player)
    {
        var hints = new AIHints { Center = new WPos(-390f, 700f), Bounds = new ArenaBoundsCircle(27.5f), PlayerPosition = player };
        hints.AddForbiddenZone(line, firstFrom, firstRot, now.AddSeconds(0.5));
        hints.AddForbiddenZone(line, secondFrom, secondRot, now.AddSeconds(2.5));
        return hints;
    }

    // where he stood: 0.4y outside the first line's edge, inside the second
    var beside = new WPos(-414.2f, 688.7f);
    t.True("the spot is beside the first line and in the second", !line.Check(beside, firstFrom, firstRot) && line.Check(beside, secondFrom, secondRot));
    var spot = ArenaPathfinder.Solve(Lines(beside), now, horizonSeconds: 5f, safetyMargin: 1f, moveSpeed: 6f, clearanceLead: 1f);
    var crosses = false;
    if (spot.NeedToMove)
        for (var i = 1; i <= 20; ++i)
            crosses |= line.Check(beside + ((spot.Target - beside) * (i / 20f)), firstFrom, firstRot);
    t.True("the answer does not walk through the line about to fire", spot.Found && !crosses);

    // actually standing in it is different: crossing it is the way out, as before
    var within = new WPos(-411.5f, 688.7f);
    var leave = ArenaPathfinder.Solve(Lines(within), now, horizonSeconds: 5f, safetyMargin: 1f, moveSpeed: 6f, clearanceLead: 1f);
    t.True("standing in the line, the dodge still leaves it", leave.NeedToMove && leave.Found && !line.Check(leave.Target, firstFrom, firstRot));
}


// Elm Gigas, Saar 2026-10-11: sent to a cell in a 0.8y gap, the follower stopped half a yalm short of it, 0.1y inside a
// cross arm, and he stood there for 3.8s with the dodge asking for a move the follower would not make.
t.Section("A walk is finished, not stopped half a yalm short");
{
    var target = new WPos(-401.5f, 684.5f);
    t.True("far off, the steer is at the spot itself", FinalApproach.Aim(new WPos(-409.9f, 686f), target) == target);
    var stopped = new WPos(-402f, 684.6f);   // where he stopped
    var aim = FinalApproach.Aim(stopped, target);
    t.True("half a yalm short, it is aimed on through the spot, past where the follower stops",
        (aim - stopped).Length() > FinalApproach.FollowerStops + 0.25f && (aim - stopped).Normalized().Dot((target - stopped).Normalized()) > 0.999f);
    t.True("on the spot, the steer is the spot, and the follower stops", FinalApproach.Aim(new WPos(-401.6f, 684.5f), target) == target);
}


// Accept No Imitators, Korha and Saar 2026-10-11: four wind spheres and a Cyclone Crossing leave wedges about 1.3y across.
// The cell Korha was sent to had 0.10y of room and a point half a yalm from it 0.66y; he stopped 0.3y short of the cell,
// 0.14y inside a sphere, and took three Made Magic in a row.
t.Section("In a gap thinner than the grid, the dodge stands in the middle of it");
{
    var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    var center = new WPos(500f, -310f);
    AIHints Metamorph(WPos player, ulong seed = 0, float spread = 0f)
    {
        var hints = new AIHints { Center = center, Bounds = new ArenaBoundsCircle(25f), PlayerPosition = player, LandingSeed = seed, LandingSpread = spread };
        foreach (var sphere in new WPos[] { new(494.5f, -304.5f), new(505.5f, -304.5f), new(494.5f, -315.5f), new(505.5f, -315.5f) })
            hints.AddForbiddenZone(new AOEShapeCircle(17.5f), sphere, default, now.AddSeconds(5));
        hints.AddForbiddenZone(new AOEShapeCross(60f, 8f), center, (-167.003f).Degrees(), now.AddSeconds(6));
        return hints;
    }
    float RoomAt(WPos p) => Metamorph(p).ClearanceAt(p, now.AddSeconds(30), 4f);

    var stood = new WPos(496.96f, -287.32f);   // where Korha stood
    t.True("the grid cell he was sent to has a tenth of a yalm around it", RoomAt(new WPos(497f, -287f)) is > 0f and < 0.2f);
    var spot = ArenaPathfinder.Solve(Metamorph(stood), now, horizonSeconds: 5f, safetyMargin: 1f, moveSpeed: 6f, clearanceLead: 1f);
    t.True("the dodge now aims at a point with half a yalm or more", spot.NeedToMove && spot.Found && RoomAt(spot.Target) >= 0.5f);
    t.True("within a yalm of that cell, and on the floor", (spot.Target - new WPos(497f, -287f)).Length() <= 1.5f && (spot.Target - center).Length() < 25f);

    var spots = Enumerable.Range(0, 8).Select(i => ArenaPathfinder.Solve(Metamorph(stood, 0x2001ul + (ulong)i, 3f), now, horizonSeconds: 5f, safetyMargin: 1f, moveSpeed: 6f, clearanceLead: 1f).Target).ToList();
    t.True("and landing spread buys no variety with clearance there: every character keeps the room", spots.All(s => RoomAt(s) >= RoomAt(spot.Target) - 0.05f && (s - spot.Target).Length() <= 0.5f));
}


// The user, 2026-10-11: "can we add a landing variance for dodging? so we all dont just huddle and move to same spot as
// our other bots". Characters standing together all took the cheapest safe cell, which is the same cell.
t.Section("Characters that dodge together land apart");
{
    var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    var center = new WPos(100f, 100f);
    SafeSpot Dodge(ulong seed, float spread, double secondsOut)
    {
        // eight characters on one spot, a 8y circle on them
        var hints = new AIHints { Center = center, Bounds = new ArenaBoundsSquare(20f), PlayerPosition = center, LandingSeed = seed, LandingSpread = spread };
        hints.AddForbiddenZone(new AOEShapeCircle(8f), center, default, now.AddSeconds(secondsOut));
        return ArenaPathfinder.Solve(hints, now, horizonSeconds: 5f);
    }
    float Walk(SafeSpot spot) => (spot.Target - center).Length();

    var plain = Dodge(0x1001, 0f, 5d);
    t.True("with no spread everyone takes the same spot", plain.Found && Enumerable.Range(0, 8).All(i => Dodge(0x1001ul + (ulong)i, 0f, 5d).Target == plain.Target));

    var landed = Enumerable.Range(0, 8).Select(i => Dodge(0x1001ul + (ulong)i, 3f, 5d)).ToList();
    t.True("with 3y of spread they land in different places", landed.Select(l => l.Target).Distinct().Count() >= 6);
    t.True("every one of them clear of the circle", landed.All(l => l.Found && Walk(l) > 8f));
    t.True("and none walks more than the spread further", landed.All(l => Walk(l) <= Walk(plain) + 3f + 0.75f));
    t.True("a character's own spot does not change from frame to frame", Dodge(0x1003, 3f, 5d).Target == landed[2].Target);

    // tight: 1.6s to walk 8y and more at 6y/s leaves about a yalm to spare, and half of that is all the spread gets
    var tightPlain = Dodge(0x1001, 0f, 1.6d);
    var tight = Enumerable.Range(0, 8).Select(i => Dodge(0x1001ul + (ulong)i, 3f, 1.6d)).ToList();
    t.True("a tight dodge still takes about the nearest spot", tightPlain.Found && tight.All(l => l.Found && Walk(l) > 8f && Walk(l) <= Walk(tightPlain) + 0.75f));

    var cell = new WPos(104.3f, 97.8f);
    t.True("a cell's worth is fixed, within the spread, and differs by character",
        LandingSpread.Worth(7, cell, 3f) == LandingSpread.Worth(7, new WPos(104.9f, 97.1f), 3f)
        && Enumerable.Range(0, 64).All(i => LandingSpread.Worth((ulong)i, cell, 3f) is >= 0f and < 3f)
        && Enumerable.Range(0, 64).Select(i => LandingSpread.Worth((ulong)i, cell, 3f)).Distinct().Count() > 48
        && LandingSpread.Worth(7, cell, 0f) == 0f);
    var short_ = new AIHints { LandingSeed = 7, LandingSpread = 3f };
    t.True("worth at most half the walk, and half the time to spare", LandingSpread.Discount(short_, cell, 1f, float.MaxValue) <= 0.5f
        && LandingSpread.Discount(short_, cell, 10f, 0.4f) <= 0.2f);
}


// The Oracle of Light, newtoon1 and newtoon2, 2026-10-04: the script planned its route and stood still, because the walk
// asked "more than the hold to go before a gaze?" and the countdown is NaN when no gaze is coming.
t.Section("No gaze coming holds no walk");
{
    t.False("no gaze anywhere: walk", GazeHold.Holds(float.NaN));
    t.True("a gaze about to land: stand", GazeHold.Holds(0.3f));
    t.False("a gaze still seconds off: walk", GazeHold.Holds(3f));
}


// The Oracle of Light, newtoon2, 2026-10-04: the script clicked the Bindings without targeting them, so the recording
// shows no target change, only her cast bar on the object; the draft came out with no click at all.
t.Section("A cast bar on an object is a click in the draft");
{
    var ws = new WorldState(10_000_000, "test");
    var cap = Minerva.Generation.QuestScriptCapture.Attach(ws);
    var i = 0u;
    void Tick() => ws.Execute(new WorldState.OpFrameStart(Frame(ws, ++i, dtSeconds: 1f), TimeSpan.FromSeconds(1)));
    ws.Execute(new WorldState.OpFrameStart(Frame(ws, 0), TimeSpan.Zero));
    ws.Execute(new WorldState.OpZoneChange(zone: 861, cfcID: 662));
    ws.Execute(new ActorState.OpCreate(0x10000B11, 0u, 0, "Hero", 0, ActorType.Player, new Vector4(-45, 161, -372, 0), 0.5f, new ActorHPMP(50000, 50000, 0, 10000, 10000), true, false, 0));
    ws.Execute(new PartyState.OpModify(0, new PartyState.Member(0xC0FFEE, 0x10000B11)));
    ws.Execute(new ActorState.OpCreate(0x40000B12, 0x1EADB9u, 1, "Bindings", 0, ActorType.EventObj, new Vector4(-48, 161, -371, 0), 0.5f, default, true, false, 0));
    Tick();
    ws.Execute(new ActorState.OpCastInfo(0x10000B11, new ActorCastInfo { Action = new ActionID(ActionType.None, 0x1Au), TargetID = 0x40000B12, TotalTime = 2f }));
    Tick();
    // the first cast was cut short and started again: still one click
    ws.Execute(new ActorState.OpCastInfo(0x10000B11, null));
    ws.Execute(new ActorState.OpCastInfo(0x10000B11, new ActorCastInfo { Action = new ActionID(ActionType.None, 0x1Au), TargetID = 0x40000B12, TotalTime = 2f }));
    Tick();
    ws.Execute(new ActorState.OpCastInfo(0x10000B11, null));
    ws.Execute(new ActorState.OpDestroy(0x40000B12));
    Tick();
    cap.Finish();

    t.True("one click on the Bindings, ended by their removal",
        cap.Interactions.Count == 1 && cap.Interactions[0].Target.OID == 0x1EADB9u && cap.Interactions[0].End == Minerva.Generation.QuestScriptCapture.InteractEnd.Destroyed);
    var src = Minerva.Generation.QuestScriptGenerator.Generate(cap, "Oracle", "The Oracle of Light", new Minerva.Generation.NullNameResolver(), "test.log");
    t.True("the draft clicks them and waits for them to go", src.Contains(".WithInteract(0x1EADB9u)") && src.Contains(".CompleteOnDestroyed(0x1EADB9u)"));
}


// The Oracle of Light, newtoon2 2026-10-04: clear of every Burn, Unbridled Wrath threw her 11.8y to the wall and into one
// that went off a second later. The arrow showed where she would land; nothing told the dodge.
t.Section("A knockback forbids ground that lands you in a zone going off just after");
{
    var ws = new WorldState(10_000_000, "test");
    ws.Execute(new WorldState.OpFrameStart(Frame(ws, 0), TimeSpan.Zero));
    const ulong boss = 0x400000E01, pc = 0x10000E02, early = 0x400000E03, late = 0x400000E04, burn = 0x400000E05;
    ws.Execute(new ActorState.OpCreate(boss, 0xE01u, 0, "Ran'jit", 0, ActorType.Enemy, new Vector4(0, 0, 0, 0), 2f, new ActorHPMP(1000, 1000, 0, 0, 0), true, false, 0));
    ws.Execute(new ActorState.OpCreate(pc, 0u, 1, "Grakur", 0, ActorType.Player, new Vector4(0, 0, -10, 0), 0.5f, new ActorHPMP(1000, 1000, 0, 0, 0), true, true, 0));
    foreach (var h in new[] { early, late, burn })
        ws.Execute(new ActorState.OpCreate(h, 0x233Cu, 2, "", 0, ActorType.Helper, new Vector4(0, 0, 14, 0), 0.5f, default, true, false, 0));
    ws.Execute(new PartyState.OpModify(0, new PartyState.Member(0xC0FFEE, pc)));
    var module = new ArenaPullModule(ws, ws.Actors.Find(boss)!) { Arena = new NullArena() };
    module.ActivateComponent<ProbeBurn>();
    module.ActivateComponent<ProbeWrath>();
    var wrath = module.FindComponent<ProbeWrath>()!;
    var player = ws.Actors.Find(pc)!;
    AIHints Hints()
    {
        var h = new AIHints();
        wrath.AddAIHints(0, player, default, h);
        return h;
    }

    // a 20y shove north from the boss in the middle of a 20y circle, stopped by the wall
    ws.Execute(new ActorState.OpCastInfo(boss, new ActorCastInfo { Action = ActionID.MakeSpell(103u), TotalTime = 5f, Rotation = 0f.Degrees() }));
    // two Burns by the north wall: one going off with the shove, one four seconds after it
    ws.Execute(new ActorState.OpCastInfo(early, new ActorCastInfo { Action = ActionID.MakeSpell(102u), TotalTime = 5f, Location = new Vector3(0, 0, 14) }));
    ws.Execute(new ActorState.OpCastInfo(late, new ActorCastInfo { Action = ActionID.MakeSpell(102u), TotalTime = 9f, Location = new Vector3(0, 0, 14) }));
    t.Eq("a Burn with the shove hit where you stood, and one 4s later can be walked out of", Hints().ForbiddenZones.Count, 0);

    // and the one a second after it
    ws.Execute(new ActorState.OpCastInfo(burn, new ActorCastInfo { Action = ActionID.MakeSpell(102u), TotalTime = 6f, Location = new Vector3(0, 0, 14) }));
    var hints = Hints();
    t.Eq("a Burn a second after the shove: one zone", hints.ForbiddenZones.Count, 1);
    var zone = hints.ForbiddenZones[0];
    t.True("timed at the shove", zone.Activation == wrath.Casters[0].Activation);
    t.True("10y south of the boss lands you in it", zone.Contains(new WPos(0, -10)));
    t.True("5y north, the wall stops you in it", zone.Contains(new WPos(0, 5)));
    t.False("12y east lands clear of it", zone.Contains(new WPos(12, -10)));
    t.True("the shove stops at the wall", Math.Abs(wrath.Displace(wrath.Casters[0], new WPos(0, 5)).Z - 20f) < 0.01f);

    wrath.PlayerImmunes[0].RoleBuffExpire = DateTime.MaxValue;
    t.Eq("Arm's Length up: nothing to land anywhere", Hints().ForbiddenZones.Count, 0);
    module.Dispose();
}


// Ariadne has one follower and no owner. Holminster Switch, 2026-10-02: Theseus sent a walk to the next pack, Minerva's
// uptime steer replaced it every tick, and the tank stood on the first pack for 22 seconds.
t.Section("A duty runner's route owns the feet; only danger takes them back");
{
    t.True("our steer is ours while the follower steers", FollowerOwnership.Owns(Mover.NavSteer, true, true, 0, 0));
    t.False("a runner's path that replaced our steer is not", FollowerOwnership.Owns(Mover.NavSteer, true, false, 2, 0));
    t.True("our path is ours while it only shrinks", FollowerOwnership.Owns(Mover.NavPath, true, false, 3, 5));
    t.False("a path with more waypoints than we handed over is someone else's", FollowerOwnership.Owns(Mover.NavTravel, true, false, 9, 5));
    t.False("nothing issued, nothing owned", FollowerOwnership.Owns(Mover.None, false, false, 2, 0));
    t.True("vnavmesh cannot say, so what we issued stays ours", FollowerOwnership.Owns(Mover.NavPath, true, null, null, 4));
    t.True("Theseus walking with Minerva idle is a runner's route", FollowerOwnership.Foreign(true, FollowerOwnership.Owns(Mover.None, false, false, 2, 0)));
    t.True("and so is one that replaced Minerva's steer", FollowerOwnership.Foreign(true, FollowerOwnership.Owns(Mover.NavSteer, true, false, 2, 0)));
    t.False("Minerva's own steer is not", FollowerOwnership.Foreign(true, FollowerOwnership.Owns(Mover.NavSteer, true, true, 0, 0)));
    t.False("nothing running, nothing to yield to", FollowerOwnership.Foreign(false, false));

    // Saar, Eureka Pyros 2026-12-07 (Flauros, Wild Charge): two corners handed over to walk west out of the lane, and
    // Charon's two-waypoint walk to the party leader replaced them. Two is no more than two, so it counted as ours.
    var saar = new Vector3(431.4f, 724.7f, 433.3f);
    List<Vector3> west = [new(431.9f, 724.7f, 436.5f), new(432.4f, 724.7f, 439.5f)];
    List<Vector3> toLeader = [new(432.7f, 725.0f, 432.5f), new(437.9f, 725.1f, 436.1f)];
    var ownLeft = FollowerOwnership.Remaining(saar, west, 2);
    var theirs = FollowerOwnership.Remaining(saar, toLeader, 2);
    t.True("the path handed over is ours while the follower's length left is its length", FollowerOwnership.Owns(Mover.NavPath, true, false, 2, 2, ownLeft, ownLeft));
    t.False("a path of the same size that runs somewhere else is not", FollowerOwnership.Owns(Mover.NavPath, true, false, 2, 2, theirs, ownLeft));
    t.True("and it is a runner's route", FollowerOwnership.Foreign(true, FollowerOwnership.Owns(Mover.NavPath, true, false, 2, 2, theirs, ownLeft)));
    t.False("nor is a shorter one", FollowerOwnership.Owns(Mover.NavTravel, true, false, 1, 2, 9f, FollowerOwnership.Remaining(saar, west, 1)));
    t.True("with a corner passed, the length left is from the next one", MathF.Abs(FollowerOwnership.Remaining(west[0], west, 1)!.Value - (west[1] - west[0]).Length()) < 0.001f);
    t.True("an idle follower says nothing about length: the count decides", FollowerOwnership.Owns(Mover.NavPath, true, false, 0, 2, -1f, null));
    t.True("a follower that cannot say how far is left keeps the count's answer", FollowerOwnership.Owns(Mover.NavPath, true, false, 2, 2, null, ownLeft));
    t.True("no length for a follower holding nothing", FollowerOwnership.Remaining(saar, west, 0) == null);
    t.True("or more than was handed over", FollowerOwnership.Remaining(saar, west, 3) == null);
    t.True("a steer has no path to measure", FollowerOwnership.Owns(Mover.NavSteer, true, true, 0, 0, 4f, null));
}


// A rotating sequence shows every step from its opening cast, so the step casts add nothing new on screen; the
// validator called them uncovered (Philia's Cat o' Nine Tails, 2026-10-02, though Minerva drew and dodged every one).
t.Section("The validator counts a step of a sequence already on screen as drawn");
{
    var t0 = new DateTime(2026, 10, 2, 21, 40, 0, DateTimeKind.Utc);
    const ulong boss = 0x40000D01, helper = 0x40000D02, pov = 0x10000D03, adds = 0x40000D04;
    var ops = new List<(long, WorldState.Operation)>();
    var frame = 0u;
    void At(double sec, WorldState.Operation op) => ops.Add((t0.AddSeconds(sec).Ticks, op));
    void Tick(double sec) => At(sec, new WorldState.OpFrameStart(new FrameState(t0.AddSeconds(sec), (ulong)(sec * 1e7), ++frame, 0.1f, 0.1f, 1f), TimeSpan.FromSeconds(0.1)));
    Tick(0);
    At(0, new WorldState.OpZoneChange(1234, 9003));
    At(0, new ActorState.OpCreate(boss, 0xBEF2u, 0, "Boss", 0, ActorType.Enemy, new Vector4(0, 0, 0, 0), 5f, default, true, false, 0));
    At(0, new ActorState.OpCreate(helper, 0x233Cu, 1, "", 0, ActorType.Helper, new Vector4(0, 0, 0, 0), 0.5f, default, false, false, 0));
    At(0, new ActorState.OpCreate(adds, 0x77u, 2, "Add", 0, ActorType.Enemy, new Vector4(10, 0, 0, 0), 1f, default, true, false, 0));
    At(0, new ActorState.OpCreate(pov, 0x2000u, 3, "Me", 0, ActorType.Player, new Vector4(0, 0, 15, 0), 0.5f, new ActorHPMP(9000, 9000, 0, 0, 0), true, true, 0));
    At(0, new PartyState.OpModify(0, new PartyState.Member(0xC0FFEE, pov)));
    // the opener puts three steps on screen, due at 3, 5 and 7s
    At(0, new ActorState.OpCastInfo(boss, new ActorCastInfo { Action = ActionID.MakeSpell(5000u), TargetID = boss, TotalTime = 1f }));
    Tick(0.5);
    // the first step's own cast lands at 3s, from the helper standing on the boss
    Tick(1);
    At(1, new ActorState.OpCastInfo(helper, new ActorCastInfo { Action = ActionID.MakeSpell(5001u), TargetID = helper, TotalTime = 2f }));
    // an add's single-target spell at the player, landing at 3s too: it must not borrow the step's shape
    At(1, new ActorState.OpCastInfo(adds, new ActorCastInfo { Action = ActionID.MakeSpell(5002u), TargetID = pov, TotalTime = 2f }));
    Tick(2);
    Tick(3);

    var seqResult = ReplayValidator.Validate(new ReplayTimeline { QPF = 10_000_000, GameVersion = "test", Ops = ops, PlayerInstanceID = pov },
        ModuleRegistry.Build(typeof(SequenceProbeModule).Assembly));
    t.Eq("the sequence's module ran", seqResult.ModuleName, "SequenceProbeModule");
    t.True("the opener drew it", seqResult.Drawn.Contains(5000u));
    t.True("a step's own cast counts as drawn", seqResult.Drawn.Contains(5001u) && !seqResult.UncoveredMechanics.Contains(5001u));
    t.True("a spell aimed at a player does not borrow it", !seqResult.Drawn.Contains(5002u));
}


// Pallmagia's Occult Missile, 2026-10-03: Xia at the edge of the 18y arena, four 6y missiles boxing her in, 3.7s out.
// The clear ground was 11.5y away across one of them; under her box's lead no route was clean, the dodge said "no
// safe spot" and she stood for all 3.7s. Rosa took the same two missiles. Standing still is the one certain hit.
t.Section("Boxed in with no clean route, the dodge still heads for clear ground; Sprint when walking cannot make it");
{
    var now = new DateTime(2026, 10, 3, 20, 59, 0, DateTimeKind.Utc);
    var center = new WPos(807f, -562f);
    var xia = new WPos(798.3f, -577.2f);
    var h = new AIHints { Center = center, Bounds = new ArenaBoundsCircle(18f), PlayerPosition = xia };
    foreach (var (x, z) in new[] { (800.7f, -577.1f), (795.6f, -568.2f), (798.4f, -577.6f), (805.4f, -573.9f) })
        h.AddForbiddenZone(new AOEShapeCircle(6f), new WPos(x, z), default, now.AddSeconds(3.6));
    var spot = ArenaPathfinder.Solve(h, now, horizonSeconds: 5f, safetyMargin: 1.5f, moveSpeed: 6f, clearanceLead: 3f);
    t.True("it moves rather than standing in the missiles", spot.NeedToMove && spot.Found && (spot.Target - xia).Length() > 1f);
    t.True("to ground clear of every missile and inside the arena",
        !h.InImminentDanger(spot.Target, now.AddSeconds(10), 0f) && h.Bounds.Contains(center, spot.Target));
    var escape = DodgeSprint.EscapeDistance(xia, spot);
    t.False($"that walk ({escape:0.0}y in 3.6s) fits without Sprint", DodgeSprint.Wanted(escape, 3.6f, 6f));
    t.True("Rosa's 18.4y out of Arresting Gaze with 2.9s left asks for Sprint", DodgeSprint.Wanted(18.4f, 2.9f, 6f));
    t.False("nor one whose ground fires well beyond the horizon", DodgeSprint.Wanted(30f, 9f, 6f));
}

// Eale's Arresting Gaze, 2026-10-03: Rosa stood on the cone's axis 24y in front of Eale, in line with the tank.
t.Section("Backline toons keep out of the boss's front");
{
    t.Eq("a caster stands flank or rear", UptimeTargeting.SideFor(Role.Ranged, Positional.Any, boss: true), Positional.Flank | Positional.Rear);
    t.Eq("so does a healer", UptimeTargeting.SideFor(Role.Healer, Positional.Any, boss: true), Positional.Flank | Positional.Rear);
    t.Eq("but not on trash, where the flank is often a wall", UptimeTargeting.SideFor(Role.Ranged, Positional.Any, boss: false), Positional.Any);
    t.Eq("melee keep the box's side", UptimeTargeting.SideFor(Role.Melee, Positional.Rear, boss: false), Positional.Rear);
    t.Eq("tanks keep theirs", UptimeTargeting.SideFor(Role.Tank, Positional.Any, boss: true), Positional.Any);
    var boss = new Actor(0x4000F001, 0x1u, 1, "Eale", 0, ActorType.Enemy, new Vector4(0f, 0f, 0f, 0f), 3f);
    var goal = UptimeGoal.For(boss, Role.Ranged, UptimeTargeting.SideFor(Role.Ranged, Positional.Any, boss: true));
    t.False("in front of the boss is not good enough", goal.Satisfied(new WPos(0f, 24f)));
    t.True("on its flank is", goal.Satisfied(new WPos(20f, 10f)));
}


// Tiny Terror, 2026-10-03: Xia stood 0.6y past the 18y floor (the Occult Crescent barrier margin) on a cell touching the
// floor only diagonally, and nothing was reachable: "no safe spot" for 30 seconds while two AOEs landed on her.
t.Section("Just past the edge of the floor, the way back in is always open");
{
    var now = new DateTime(2026, 10, 3, 21, 11, 0, DateTimeKind.Utc);
    var center = new WPos(152f, 716f);
    var xia = new WPos(141.2f, 700.8f);
    var h = new AIHints { Center = center, Bounds = new ArenaBoundsCircle(18f), PlayerPosition = xia };
    var spot = ArenaPathfinder.Solve(h, now, horizonSeconds: 5f, safetyMargin: 1f, moveSpeed: 6f, clearanceLead: 1f);
    t.True("Xia's spot steps back onto the floor", spot.NeedToMove && spot.Found && h.Bounds.Contains(center, spot.Target) && (spot.Target - xia).Length() < 3f);

    // every point in the 2y band past the edge, round and square, at a quarter-yalm spacing
    var stranded = 0;
    var tried = 0;
    foreach (ArenaBounds bounds in new ArenaBounds[] { new ArenaBoundsCircle(18f), new ArenaBoundsSquare(18f) })
    {
        for (var a = 0; a < 360; a += 3)
        {
            for (var extra = 0.1f; extra < 2f; extra += 0.25f)
            {
                var dir = new Angle(a * Angle.DegToRad).ToDirection();
                var edge = 0f;
                while (bounds.Contains(center, center + (dir * (edge + 0.05f))))
                    edge += 0.05f;
                var p = center + (dir * (edge + extra));
                if (bounds.Contains(center, p))
                    continue;
                ++tried;
                var g = new RouteGrid(new AIHints { Center = center, Bounds = bounds, PlayerPosition = p }, now.AddSeconds(5), p, 1f, 1f, now, 6f);
                var any = false;
                for (var z = 0; z < g.Height && !any; ++z)
                    for (var x = 0; x < g.Width && !any; ++x)
                        any = !g.Outside(x, z) && !float.IsInfinity(g.CostAt(x, z));
                if (!any)
                    ++stranded;
            }
        }
    }
    t.Eq($"no point just past the edge is stranded ({tried} tried)", stranded, 0);
}

// Page 16 (Forbidden Folios), 2026-10-03: Blot in columns of 15y circles two seconds apart. Xia waited out the first
// column 2.7y past its edge, inside the second, and after it fired was hit 0.3y short of getting out.
t.Section("Waiting out a wave inside the next, wait at the door you will run through");
{
    var now = new DateTime(2026, 10, 3, 22, 48, 13, DateTimeKind.Utc);
    var center = new WPos(659f, 659f);
    var xia = new WPos(680f, 651.5f);
    var h = new AIHints { Center = center, Bounds = new ArenaBoundsCircle(22.5f), PlayerPosition = xia };
    foreach (var z in new[] { 644f, 659f, 674f })
    {
        h.AddForbiddenZone(new AOEShapeCircle(15f), new WPos(659f, z), default, now.AddSeconds(2.0));
        h.AddForbiddenZone(new AOEShapeCircle(15f), new WPos(674f, z), default, now.AddSeconds(4.1));
    }
    var spot = ArenaPathfinder.Solve(h, now, horizonSeconds: 5f, safetyMargin: 1f, moveSpeed: 6f, clearanceLead: 1f);
    // the way out after the first column: west across it, to where the second column's circles end
    float Escape(WPos from)
    {
        for (var x = from.X; x > 630f; x -= 0.1f)
            if (!h.ForbiddenZones.Any(z => z.Activation > now.AddSeconds(2.0) && z.Contains(new WPos(x, from.Z))))
                return from.X - x;
        return float.MaxValue;
    }
    t.True($"it walks to the first column's edge ({spot.Target.X:0.0},{spot.Target.Z:0.0})", spot.NeedToMove && spot.Found && spot.Target.X < 675f);
    t.True("clear of the first column when it fires", !h.ForbiddenZones.Any(z => z.Activation <= now.AddSeconds(2.0) && z.Contains(spot.Target)));
    t.True($"and the run after it is shorter: {Escape(spot.Target):0.0}y against {Escape(xia):0.0}y", Escape(spot.Target) + 4f < Escape(xia));
}

// Soaking Wet, 2026-10-04: 54 seconds at one spot while Minerva walked her for uptime and the navmesh said it was walking;
// steering zeroed her cast budget and she cast nothing.
t.Section("A walk that does not move the character stands down");
{
    var t0 = new DateTime(2026, 10, 4, 19, 20, 11, DateTimeKind.Utc);
    var here = new WPos(-9.084f, 298.547f);
    var w = new StuckWalk();
    w.Observe(true, here, t0);
    t.True("a second without progress is not yet stuck", !w.Observe(true, here, t0.AddSeconds(1.0)) && !w.StandingDown(t0.AddSeconds(1.0)));
    t.True("a second and a half is", w.Observe(true, here, t0.AddSeconds(1.6)) && w.StandingDown(t0.AddSeconds(1.6)));
    t.True("and it stands down for four seconds", w.StandingDown(t0.AddSeconds(5.5)) && !w.StandingDown(t0.AddSeconds(5.7)));

    var m = new StuckWalk();
    m.Observe(true, here, t0);
    var walked = false;
    for (var i = 1; i <= 20; ++i)
        walked |= m.Observe(true, here + new WDir(0.6f * i, 0f), t0.AddSeconds(0.1 * i));
    t.True("a walk that moves is never stuck", !walked && !m.StandingDown(t0.AddSeconds(2)));
    var idle = new StuckWalk();
    t.True("standing still with no walk issued is not stuck", !idle.Observe(false, here, t0) && !idle.Observe(false, here, t0.AddSeconds(5)));

    var resumed = new StuckWalk();
    resumed.Observe(true, here, t0);
    resumed.Observe(true, here, t0.AddSeconds(1.6));
    resumed.Resume();
    t.True("a stand-down called off for another way there is over", !resumed.StandingDown(t0.AddSeconds(1.7)));
    t.True("and that way is timed afresh", !resumed.Observe(true, here, t0.AddSeconds(2.5)) && resumed.Observe(true, here, t0.AddSeconds(3.2)));
}

// Korha, Pilgrim's Traverse floor 91, 2026-11-24: ran 13.6y from Endless Nightmare (an 18y circle at about (-349.8,237.0)),
// stopped at (-367.2,239.5) against the room's wall with the dodge steering at (-368.8,239.0), and stood 1.6s. Hit at 17.6y.
t.Section("A dodge that stops at a wall blocks that heading and finds another way");
{
    var t0 = new DateTime(2026, 11, 24, 21, 23, 20, DateTimeKind.Utc);
    var wall = new WPos(-367.2f, 239.5f);
    var target = new WPos(-368.764f, 238.964f);
    var s = new StuckDodge();
    var fired = false;
    // the run to the wall: 30 frames a second, 6y/s
    for (var i = 0; i < 60; ++i)
        fired |= s.Observe(true, wall + new WDir(0.2f * (60 - i), 0f), target, t0.AddSeconds(i / 30d));
    t.True("a dodge that is moving blocks nothing", !fired && s.Count == 0);
    var firedAt = -1d;
    for (var i = 0; i < 30 && firedAt < 0; ++i)
        if (s.Observe(true, wall, target, t0.AddSeconds(2d + i / 30d)))
            firedAt = i / 30d;
    t.True($"half a second at the wall blocks the heading ({firedAt:0.00}s)", firedAt is > 0.45 and < 0.6 && s.Count == 1);

    var hints = new AIHints { Center = wall, Bounds = new ArenaBoundsCircle(40f) };
    var now = t0.AddSeconds(2.6);
    hints.AddForbiddenZone(new SDCircle(new WPos(-349.8f, 237.0f), 18f), now.AddSeconds(2.0));
    hints.PlayerPosition = wall;
    var before = ArenaPathfinder.Solve(hints, now, horizonSeconds: 5f, safetyMargin: 1f, clearanceLead: 1f);
    s.Apply(hints, now);
    var after = ArenaPathfinder.Solve(hints, now, horizonSeconds: 5f, safetyMargin: 1f, clearanceLead: 1f);
    var toOld = (target - wall).Normalized();
    t.True($"the solve then leaves by another way ({before.Target.X:0.0},{before.Target.Z:0.0}) -> ({after.Target.X:0.0},{after.Target.Z:0.0})",
        before.Found && after.Found && !new SDRect(wall + toOld * StuckDodge.GapYalms, toOld, StuckDodge.SlabDepth, 0f, StuckDodge.SlabHalfWidth).Contains(after.Target)
        && (after.Target - new WPos(-349.8f, 237.0f)).Length() >= 18f);
    t.True("the character is never inside its own block", !hints.InObstacle(wall));

    for (var i = 0; i < 60; ++i)
        s.Observe(true, wall, target, t0.AddSeconds(2.6 + i / 30d));
    t.True("standing on at the same wall keeps one block, not a ring of them", s.Count == 1);
    var later = new AIHints { Center = wall, Bounds = new ArenaBoundsCircle(40f) };
    s.Observe(false, wall, target, t0.AddSeconds(5));
    s.Apply(later, t0.AddSeconds(9));
    t.True("and the block is gone four seconds after the last time it was met", later.TemporaryObstacles.Count == 0 && s.Count == 0);

    var held = new StuckDodge();
    var heldFired = false;
    for (var i = 0; i < 90; ++i)
        heldFired |= held.Observe(true, wall, target, t0.AddSeconds(i / 30d));
    t.True("a character that never moved on this dodge is held by something else: no block", !heldFired && held.Count == 0);

    // Grakur beside Ovni, 2026-12-20: left against a rock by an uptime walk, then steered into it by the dodge.
    var pressed = new StuckDodge();
    var stalledAt = -1;
    for (var i = 0; i < 90 && stalledAt < 0; ++i)
    {
        pressed.Observe(true, wall, target, t0.AddSeconds(i / 30d));
        if (pressed.Stalled)
            stalledAt = i;
    }
    t.True($"but it is reported as stalled after half a second (frame {stalledAt})", stalledAt is >= 15 and <= 17 && pressed.Count == 0);
    pressed.Observe(true, wall, target, t0.AddSeconds((stalledAt + 1) / 30d));
    t.True("for that one frame", !pressed.Stalled);
    var walking = new StuckDodge();
    var everStalled = false;
    for (var i = 0; i < 60; ++i)
    {
        walking.Observe(true, wall + new WDir(0.2f * (60 - i), 0f), target, t0.AddSeconds(i / 30d));
        everStalled |= walking.Stalled;
    }
    t.True("a dodge that is moving is never stalled", !everStalled);

    var near = new StuckDodge();
    var nearFired = false;
    for (var i = 0; i < 30; ++i)
        nearFired |= near.Observe(true, wall + new WDir(0.2f * (30 - i), 0f), wall + new WDir(-0.6f, 0f), t0.AddSeconds(i / 30d));
    for (var i = 0; i < 30; ++i)
        nearFired |= near.Observe(true, wall, wall + new WDir(-0.6f, 0f), t0.AddSeconds(1d + i / 30d));
    t.True("the last half-yalm is the follower's, not a wall", !nearFired && !near.Stalled);

    var hitch = new StuckDodge();
    for (var i = 0; i < 30; ++i)
        hitch.Observe(true, wall + new WDir(0.2f * (30 - i), 0f), target, t0.AddSeconds(i / 30d));
    t.True("one long frame is not a wall", !hitch.Observe(true, wall, target, t0.AddSeconds(1.0)) && !hitch.Observe(true, wall, target, t0.AddSeconds(2.2)));
}

// Korha, Eureka Anemos 2026-11-17: uptime walks to (25.9,-407.1) and (23.8,-412.3) from the south side of rock
// z3fa_t1_rck01 ran straight into its south face. The route is the one Mnemosyne's findpath gives for the first walk.
t.Section("A walk that is not a dodge goes round a wall the way the navmesh does");
{
    var t0 = new DateTime(2026, 11, 17, 19, 31, 0, DateTimeKind.Utc);
    var korha = new Vector3(20.6f, 30.3f, -415.7f);
    var dest = new WPos(25.9f, -407.1f);
    List<Vector3> east = [new(20.6f, 31f, -415.9f), new(21.1f, 31f, -417f), new(22.9f, 31f, -416.7f), new(26.1f, 31f, -414.2f),
        new(26.7f, 31f, -413.4f), new(27f, 31f, -411.1f), new(25.9f, 31f, -407.1f)];
    var asked = 0;
    var answer = new TaskCompletionSource<List<Vector3>>();
    Vector3 askedTo = default;
    Task<List<Vector3>>? Ask(Vector3 from, Vector3 to) { ++asked; askedTo = to; return answer.Task; }

    var w = new MeshWalk();
    t.True("while the mesh is thinking, the walk steers the chord", w.Route(korha, dest, t0, Ask) == null && !w.Walking && asked == 1);
    t.True("asked at the character's height, for the mesh to put on its floor", askedTo == new Vector3(25.9f, 30.3f, -407.1f));
    t.True("and is asked once, not every frame", w.Route(korha, dest, t0.AddSeconds(0.1), Ask) == null && asked == 1);
    answer.SetResult(east);
    var route = w.Route(korha, dest, t0.AddSeconds(0.2), Ask);
    t.True($"then walks the mesh's way east round the rock ({route?.Count} points)", route is { Count: 7 } && route[3] == east[3] && w.Walking);
    t.True("with its heights", route![^1].Y == 31f);

    var past = new Vector3(26.4f, 31f, -413.8f); // between the 4th and 5th waypoint
    var ahead = w.Route(past, dest, t0.AddSeconds(2), Ask);
    t.True($"the corners passed are dropped ({ahead?.Count} left)", ahead is { Count: 3 } && ahead[0] == east[4]);
    t.True("round the corner, the rest is the chord and the steer takes it", w.Route(new Vector3(27f, 31f, -410.8f), dest, t0.AddSeconds(2.5), Ask) == null);
    t.True("nothing was asked again along the way", asked == 1);

    w.Route(korha, dest + new WDir(1f, 0f), t0.AddSeconds(3), Ask);
    t.True("a destination that moves a yalm keeps its route", asked == 1);
    answer = new TaskCompletionSource<List<Vector3>>();
    var moved = w.Route(korha, dest + new WDir(4f, 0f), t0.AddSeconds(3.1), Ask);
    t.True("one that moves four is asked again, and the old route is walked meanwhile", asked == 2 && moved is { Count: 7 });
    t.True("a character a long way off the route is not walked back to it", w.Route(new Vector3(10f, 31f, -430f), dest + new WDir(4f, 0f), t0.AddSeconds(3.2), Ask) == null);

    // a mesh that goes straight, a short walk, and a walk that stuck
    var s = new MeshWalk();
    var straightAsks = 0;
    Task<List<Vector3>>? Straight(Vector3 from, Vector3 to) { ++straightAsks; return Task.FromResult(new List<Vector3> { from, (from + to) / 2, to }); }
    s.Route(korha, dest, t0, Straight);
    t.True("a mesh route along the chord leaves the walk to the steer", s.Route(korha, dest, t0.AddSeconds(0.1), Straight) == null);
    var near = new WPos(21.6f, -414.7f);
    var n = new MeshWalk();
    n.Route(korha, near, t0, Straight);
    t.True("so does a walk under two yalms", n.Route(korha, near, t0.AddSeconds(0.1), Straight) == null);
    t.True("a walk that stuck asks again at once", n.Replan() && n.Route(korha, near, t0.AddSeconds(0.2), Straight) is { Count: 2 } && n.Walking);
    t.True("but only once for the same destination: a second stick stands down", !n.Replan());
    n.Route(korha, near + new WDir(5f, 0f), t0.AddSeconds(2), Straight);
    t.True("a new destination is a new walk", n.Replan());

    var none = new MeshWalk();
    var noneAsks = 0;
    Task<List<Vector3>>? NoMesh(Vector3 from, Vector3 to) { ++noneAsks; return null; }
    t.True("with no mesh to ask, the chord", none.Route(korha, dest, t0, NoMesh) == null && none.Route(korha, dest, t0.AddSeconds(0.5), NoMesh) == null && noneAsks == 1);
    none.Route(korha, dest, t0.AddSeconds(1.1), NoMesh);
    t.True("and it is asked again a second later, in case the mesh was still loading", noneAsks == 2);

    // safety: the mesh knows walls, not AOEs or the arena; known ground is the one floor stand-in it overrules
    var h = new AIHints { Center = new WPos(20f, -411f), Bounds = new ArenaBoundsCircle(30f) };
    var stood = new KnownGround();
    stood.Observe(new WPos(korha.X, korha.Z));
    h.WalkableGround = stood;
    var from2 = new WPos(korha.X, korha.Z);
    t.True("ground nobody has stood on does not stop a mesh route", MeshWalk.Clear(h, from2, east, t0, 0.5f, 6f) && h.WalkableGround == stood);
    h.AddForbiddenZone(new SDCircle(new WPos(26.5f, -413.8f), 2f), t0.AddSeconds(1));
    t.True("an AOE on the corner when the walk gets there does", !MeshWalk.Clear(h, from2, east, t0, 0.5f, 6f));
    var far = new AIHints { Center = new WPos(20f, -425f), Bounds = new ArenaBoundsCircle(12f) };
    t.True("and so does leaving the arena", !MeshWalk.Clear(far, from2, east, t0, 0.5f, 6f));
}

// Pilgrim's Traverse 91-94, 2026-11-26: toons ran from an 18y circle into dead ends. A made-up room: the toon 10y east
// of the caster, a wall to the east (the way round is long), an alcove to the north that ends inside the circle, open
// floor to the south.
t.Section("A dodge with no boss module asks the navmesh for the way out");
{
    var t0 = new DateTime(2026, 11, 26, 18, 0, 0, DateTimeKind.Utc);
    var toon = new Vector3(10f, 5f, 0f);
    var at = new WPos(10f, 0f);
    AIHints Room()
    {
        var h = new AIHints { Center = at, Bounds = new ArenaBoundsCircle(30f) };
        h.AddForbiddenZone(new AOEShapeCircle(18f), new WPos(0f, 0f), default, t0.AddSeconds(5));
        return h;
    }
    var asks = 0;
    Task<List<Vector3>>? Walls(Vector3 from, Vector3 to)
    {
        ++asks;
        if (to.Z > 6f)
            return Task.FromResult(new List<Vector3> { from, new(12f, 5f, 8f) }); // the alcove: the mesh stops short
        if (to.X > 14f && MathF.Abs(to.Z) < 6f)
            return Task.FromResult(new List<Vector3> { from, new(13f, 5f, from.Z), new(13f, 5f, -9f), new(to.X, 5f, -9f), to }); // round the wall
        return Task.FromResult(new List<Vector3> { from, to });
    }
    Task<List<Vector3>>? Open(Vector3 from, Vector3 to) { ++asks; return Task.FromResult(new List<Vector3> { from, to }); }
    var deadline = t0.AddSeconds(10);
    var east = new WPos(19.5f, 0f); // the solve's nearest safe spot: straight through the wall

    var e = new MeshEscape();
    var h1 = Room();
    var stood = new KnownGround();
    stood.Observe(at);
    h1.WalkableGround = stood;
    var route = e.Route(h1, toon, east, t0, deadline, 0.5f, 6f, Walls);
    t.True($"the way out is south, not through the wall or up the alcove ({route?[^1]})", route is { Count: 1 } && route[^1].Z < -10f && route[^1].X > 15f && e.Walking);
    t.True("it ends out of the circle's reach", route != null && (new WPos(route[^1].X, route[^1].Z) - new WPos(0f, 0f)).Length() > 18.5f);
    t.True($"the solve's spot and one spot each way were asked for ({asks})", asks == 13 && e.Asked == 1);
    t.True("ground nobody has stood on did not rule the spots out, and is put back", h1.WalkableGround == stood);
    t.True($"it says so once ({e.Verdict})", e.Verdict != null && e.Verdict.Contains("27.5y walk for 9.5y"));
    var mid = (toon + route![^1]) / 2;
    var next = e.Route(h1, mid, east, t0.AddSeconds(1), deadline, 0.5f, 6f, Walls);
    t.True("and keeps to it without asking again", next is { Count: 1 } && next[0] == route[^1] && asks == 13 && e.Verdict == null);
    e.Route(h1, new Vector3(4f, 5f, -4f), east, t0.AddSeconds(1.5), deadline, 0.5f, 6f, Walls);
    t.True("knocked off it, it asks again from where it stands", e.Asked == 2);

    var none = new MeshEscape();
    var found = none.Route(Room(), toon, null, t0, deadline, 0.5f, 6f, Walls);
    t.True("where the solve found no spot at all the mesh still has one", found is { Count: 1 } && found[^1].Z < -10f);

    var open = new MeshEscape();
    t.True("in an open room the solve's spot is the mesh's too, and the solve steers", open.Route(Room(), toon, east, t0, deadline, 0.5f, 6f, Open) == null && !open.Walking);
    asks = 0;
    open.Route(Room(), toon, east, t0.AddSeconds(0.1), deadline, 0.5f, 6f, Open);
    t.True("that is settled once for the dodge", asks == 0);
    open.Reset();
    open.Route(Room(), toon, east, t0.AddSeconds(3), deadline, 0.5f, 6f, Open);
    t.True("the next dodge asks afresh", asks == 13);

    // Grakur beside Ovni, 2026-12-20: a rock's corner makes an 11y walk of the 9.5y line to the solve's spot -- short
    // enough to count as direct, so the solve steered, straight into the rock.
    Task<List<Vector3>>? Rock(Vector3 from, Vector3 to)
        => Task.FromResult(to.X > 14f && MathF.Abs(to.Z) < 6f ? new List<Vector3> { from, new(14.75f, 5f, -3f), to } : new List<Vector3> { from, to });
    var rock = new MeshEscape();
    t.True("a corner that adds little leaves the steer with the solve", rock.Route(Room(), toon, east, t0, deadline, 0.5f, 6f, Rock) == null && !rock.Walking);
    rock.Replan(solveStalled: true);
    var round = rock.Route(Room(), toon, east, t0.AddSeconds(0.6), deadline, 0.5f, 6f, Rock);
    t.True($"until that steer does not move the character: then the mesh's route is walked ({rock.Verdict})",
        round != null && rock.Walking && rock.Asked == 2 && rock.Verdict != null && rock.Verdict.Contains("walking the navmesh's way out"));
    t.True("and kept for the rest of the dodge", rock.Route(Room(), toon, east, t0.AddSeconds(0.7), deadline, 0.5f, 6f, Rock) != null && rock.Asked == 2);
    rock.Reset();
    t.True("the next dodge trusts the solve again", rock.Route(Room(), toon, east, t0.AddSeconds(5), deadline, 0.5f, 6f, Rock) == null);

    var slow = new MeshEscape();
    var pending = new List<TaskCompletionSource<List<Vector3>>>();
    Task<List<Vector3>>? Later(Vector3 from, Vector3 to) { var c = new TaskCompletionSource<List<Vector3>>(); pending.Add(c); return c.Task; }
    t.True("while the mesh is thinking the solve steers", slow.Route(Room(), toon, east, t0, deadline, 0.5f, 6f, Later) == null && pending.Count == 13);
    pending[6].SetResult([toon, new(16.5f, 5f, -11.3f)]);
    t.True("one answer is not waited on alone", slow.Route(Room(), toon, east, t0.AddSeconds(0.1), deadline, 0.5f, 6f, Later) == null);
    t.True("but after a quarter second the answers that came are used", slow.Route(Room(), toon, east, t0.AddSeconds(0.3), deadline, 0.5f, 6f, Later) is { Count: 1 });

    var dead = new MeshEscape();
    Task<List<Vector3>>? Nowhere(Vector3 from, Vector3 to) => Task.FromResult(new List<Vector3> { from, new(12f, 5f, 8f) });
    t.True("a mesh with no way out leaves the steer to the solve and says so", dead.Route(Room(), toon, east, t0, deadline, 0.5f, 6f, Nowhere) == null && dead.Verdict != null);
    var off = new MeshEscape();
    t.True("with no mesh to ask, the solve", off.Route(Room(), toon, east, t0, deadline, 0.5f, 6f, (_, _) => null) == null && off.Verdict == null);

    var upstairs = new MeshEscape();
    Task<List<Vector3>>? Up(Vector3 from, Vector3 to) => Task.FromResult(new List<Vector3> { from, new(to.X, to.Z < -10f ? 20f : 5f, to.Z) });
    var level = upstairs.Route(Room(), toon, null, t0, deadline, 0.5f, 6f, Up);
    t.True("a route that ends on another floor is not a way out", level != null && level[^1].Y == 5f && level[^1].Z >= -10f);
}

// Saar, Occult Crescent 2026-11-19 (Demi-Medusa): a walk to a flank spot, then on to the rear spot 3.6y away -- inside
// ReplanYalms, so the flank walk's route was kept. Its end, the flank spot, lay behind once the walk was past it, read as a
// bend, and walked the character back to it: back and forth on the spot for 17 seconds, out of melee for the second half.
t.Section("A kept mesh route ends at the walk's new destination, not the old one");
{
    var t0 = new DateTime(2026, 11, 20, 2, 5, 0, DateTimeKind.Utc);
    var start = new Vector3(-664.0f, 87f, -54.3f);
    var flank = new WPos(-668.005f, -61f);
    var rear = new WPos(-666.005f, -64f);
    var asks = 0;
    Task<List<Vector3>>? Mesh(Vector3 from, Vector3 to) { ++asks; return Task.FromResult(new List<Vector3> { from + new Vector3(0.1f, 0f, 0f), to }); }
    var w = new MeshWalk();
    w.Route(start, flank, t0, Mesh);
    w.Route(new Vector3(-666f, 87f, -57.6f), flank, t0.AddSeconds(0.5), Mesh);
    var dir = (rear - flank).Normalized();
    var justPast = flank + (dir * 0.4f);
    var past = flank + (dir * 1.1f);
    t.True("on the flank spot, the walk on to the rear is the steer's", w.Route(new Vector3(justPast.X, 87f, justPast.Z), rear, t0.AddSeconds(1.2), Mesh) == null);
    var back = w.Route(new Vector3(past.X, 87f, past.Z), rear, t0.AddSeconds(1.25), Mesh);
    t.True($"a yalm past it, still the steer's, not a walk back to the flank spot ({(back is { } b ? $"{b[0].X:0.0},{b[0].Z:0.0}" : "none")})", back == null);
    t.True("the destination moved inside ReplanYalms, so nothing was asked again", asks == 1);

    // a kept route that does bend keeps its corners, and ends where the walk now goes
    var c = new MeshWalk();
    var corner = new Vector3(-660f, 87f, -60f);
    Task<List<Vector3>>? Round(Vector3 from, Vector3 to) => Task.FromResult(new List<Vector3> { from, corner, to });
    c.Route(start, flank, t0, Round);
    var moved = flank + new WDir(1f, 1f);
    var bent = c.Route(start, moved, t0.AddSeconds(0.1), Round);
    t.True("a kept route round a corner still goes round it", bent is { Count: 2 } && bent[0] == corner);
    t.True("and ends at the moved destination, at the route's height", bent![^1].X == moved.X && bent[^1].Z == moved.Z && bent[^1].Y == 87f);
}

// 2026-10-04: Minerva asked for Sprint dozens of times and Daedalus pressed it twice. The ask was a threshold the walk
// crosses back over, so it stood for one frame, and a caster mid-cast let that frame pass.
t.Section("An ask for Sprint stands while the dodge is under way");
{
    var t0 = new DateTime(2026, 10, 4, 18, 45, 24, DateTimeKind.Utc);
    var until = default(DateTime);
    t.True("asked on the frame the walk is too long", DodgeSprint.Holds(true, true, t0, ref until));
    t.True("and still asked a step later, when it no longer is", DodgeSprint.Holds(false, true, t0.AddSeconds(0.1), ref until));
    t.True("for the rest of the two seconds", DodgeSprint.Holds(false, true, t0.AddSeconds(1.9), ref until));
    t.True("but not past them", !DodgeSprint.Holds(false, true, t0.AddSeconds(2.1), ref until));
    DodgeSprint.Holds(true, true, t0.AddSeconds(3), ref until);
    t.True("and let go of as soon as the dodge is over", !DodgeSprint.Holds(false, false, t0.AddSeconds(3.1), ref until)
        && !DodgeSprint.Holds(false, true, t0.AddSeconds(3.2), ref until));
}

// Holminster, Philia, newtoon2, 2026-10-04: a new line of Fierce Beating started 3.6y from the character, its first circle
// 0.6s out. Clear ground lay 7.8y north-east through that circle; 0.4y west was out of it.
t.Section("When the clear ground lies through what is about to fire, step out of that first");
{
    var now = new DateTime(2026, 10, 4, 16, 25, 28, DateTimeKind.Utc);
    var pov = new WPos(124.6f, -453.6f);
    var h = new AIHints { Center = new WPos(134f, -465f), Bounds = new ArenaBoundsCircle(19.5f), PlayerPosition = pov };
    // the new line, marching north-west over the character, a pulse every 0.95s
    var first = new WPos(128.1f, -453.7f);
    for (var i = 0; i < 4; ++i)
        h.AddForbiddenZone(new AOEShapeCircle(4f), first + new WDir(-1.8f * i, 1.8f * i), default, now.AddSeconds(0.6 + 0.95 * i));
    // the line beside it, to the south-west
    for (var i = 0; i < 3; ++i)
        h.AddForbiddenZone(new AOEShapeCircle(4f), new WPos(122.7f - 1.8f * i, -459.1f + 1.8f * i), default, now.AddSeconds(0.9 * i));
    var spot = ArenaPathfinder.Solve(h, now, horizonSeconds: 5f, safetyMargin: 1f, moveSpeed: 6f, clearanceLead: 1f);
    t.True($"it steps out of the circle about to fire ({spot.Target.X:0.0},{spot.Target.Z:0.0}, {(spot.Target - pov).Length():0.0}y)",
        spot.NeedToMove && (spot.Target - first).Length() > 4f && (spot.Target - pov).Length() <= 6f * 0.6f);
}

// Elm Gigas, 2026-10-04: rolling puddles publish a step of ground every second or so. A hold before the next step passed
// the escape check because that step was elsewhere, and Saar stood in two Inspirited Cyclones landing 0.1s after it.
t.Section("A hold is judged by the first wave that lands on it, not the next to land anywhere");
{
    var now = new DateTime(2026, 10, 4, 13, 13, 42, DateTimeKind.Utc);
    var center = new WPos(-390f, 700f);
    var saar = new WPos(-388.6f, 697.1f);
    var h = new AIHints { Center = center, Bounds = new ArenaBoundsCircle(27.5f), PlayerPosition = saar };
    h.AddForbiddenZone(new AOEShapeCircle(4.2f), new WPos(-370f, 690f), default, now.AddSeconds(1.5));
    h.AddForbiddenZone(new AOEShapeCircle(4.2f), new WPos(-372f, 694f), default, now.AddSeconds(2.3));
    h.AddForbiddenZone(new AOEShapeCircle(12f), new WPos(-394.6f, 691f), default, now.AddSeconds(2.42));
    h.AddForbiddenZone(new AOEShapeCircle(12f), new WPos(-381.2f, 695.2f), default, now.AddSeconds(2.42));
    // and the sweeps after: nothing in reach is clear of everything, so the stages decide
    h.AddForbiddenZone(new AOEShapeDonut(7f, 60f), saar, default, now.AddSeconds(3.5));
    var spot = ArenaPathfinder.Solve(h, now, horizonSeconds: 5f, safetyMargin: 1f, moveSpeed: 6f, clearanceLead: 1f);
    t.True($"it leaves the two circles ({spot.Target.X:0.0},{spot.Target.Z:0.0})", spot.NeedToMove && spot.Found
        && !h.ForbiddenZones.Any(z => z.Activation == now.AddSeconds(2.42) && z.Contains(spot.Target)));
}

// Page 16 (Forbidden Folios), 2026-10-03: towers for three to five. Each client went to the first tower in its own cast
// order with room; one tower ended with five, another with two, and Big Burst gave all fourteen players a stack.
t.Section("Open-world towers: fill the short one, and stay in the one you are in");
{
    (int Goal, bool Held) Pick(WPos[] towerAt, WPos[] players, int pov, double secondsLeft = 7.8)
    {
        var ws = new WorldState(10_000_000, "test");
        ws.Execute(new WorldState.OpFrameStart(Frame(ws, 0), TimeSpan.Zero));
        ws.Execute(new ActorState.OpCreate(0x4000000D1, 0xD1u, 0, "Arbatel", 0, ActorType.Enemy, new Vector4(100, 0, 100, 0), 3f, default, true, false, 0));
        for (var i = 0; i < players.Length; ++i)
            ws.Execute(new ActorState.OpCreate(0x10000D00ul + (ulong)i, 0u, 0, $"P{i}", 0, ActorType.Player, new Vector4(players[i].X, 0, players[i].Z, 0), 0.5f, default, true, false, 0));
        var module = new TestModule(ws, ws.Actors.Find(0x4000000D1)!);
        var towers = new CastTowersOpenWorld(module, 0u, 3f, 3, 5);
        foreach (var at in towerAt)
            towers.Towers.Add(new GenericTowersOpenWorld.Tower(at, 3f, 3, 5, activation: ws.CurrentTime.AddSeconds(secondsLeft)));
        var hints = new AIHints();
        towers.AddAIHints(0, ws.Actors.Find(0x10000D00ul + (ulong)pov)!, PartyRolesConfig.Assignment.Unassigned, hints);
        var goal = -1;
        for (var i = 0; i < towerAt.Length; ++i)
            if (hints.ForbiddenZones.Count > 0 && !hints.ForbiddenZones[0].Contains(towerAt[i]))
                goal = i;
        module.Dispose();
        return (goal, hints.UptimeHeld);
    }

    // listed first with three, the short one second, a near one with three third
    WPos[] at = [new(100f, 115f), new(115f, 85f), new(95f, 100f)];
    WPos[] three0 = [new(100f, 115f), new(101f, 115f), new(100f, 116f)];
    WPos[] three2 = [new(93f, 101f), new(94f, 102f), new(95f, 102f)];
    t.Eq("from outside, the tower short of its three, not the first listed or the nearest",
        Pick(at, [new(108f, 95f), .. three0, new(115f, 85f), .. three2], 0).Goal, 1);
    t.Eq("of two short towers, the nearer", Pick(at, [new(103f, 108f), new(100f, 115f), new(115f, 85f)], 0).Goal, 0);
    var stays = Pick(at, [new(97f, 99f), new(115f, 85f), .. three0, new(93f, 101f), new(94f, 102f)], 0);
    t.True("standing in a tower that needs it, it stays, and walks for nothing else", stays.Goal == 2 && stays.Held);
    t.Eq("in a tower with a body to spare, the soaker nearest the short one goes",
        Pick(at, [new(97f, 99f), new(115f, 85f), .. three0, .. three2], 0).Goal, 1);
    t.Eq("but not when another in it is nearer the short one",
        Pick(at, [new(97f, 99f), new(115f, 85f), .. three0, .. three2, new(97.5f, 98.5f)], 0).Goal, 2);
    t.Eq("and not when it cannot get there before it lands",
        Pick(at, [new(97f, 99f), new(115f, 85f), .. three0, .. three2], 0, secondsLeft: 2).Goal, 2);
}

// Metamorph, 2026-10-03: four 17.5y Wind Spheres and Cyclone Crossing left clear ground only past 23.2y of a 25y floor,
// and the dodge keeps 2y off the barrier. All four toons stood at 22.5y and took the cross, twice.
t.Section("When nothing inside the barrier margin is clear, half of it is used");
{
    var now = new DateTime(2026, 10, 3, 22, 34, 0, DateTimeKind.Utc);
    var center = new WPos(500f, -310f);
    var saar = new WPos(516f, -326f);
    AIHints Hints(bool spare)
    {
        var h = new AIHints { Center = center, Bounds = new ArenaBoundsCircle(23f), PlayerPosition = saar, SpareBounds = spare ? new ArenaBoundsCircle(24f) : null };
        foreach (var d in new[] { new WDir(0f, 7.8f), new WDir(7.8f, 0f), new WDir(0f, -7.8f), new WDir(-7.8f, 0f) })
            h.AddForbiddenZone(new AOEShapeCircle(17.5f), center + d, default, now);
        h.AddForbiddenZone(new AOEShapeCross(60f, 8f), center, new Angle(122f * Angle.DegToRad), now.AddSeconds(5));
        return h;
    }
    var kept = ArenaPathfinder.Solve(Hints(false), now, horizonSeconds: 5f, safetyMargin: 1f, moveSpeed: 6f, clearanceLead: 1f);
    t.True("inside the margin there is nowhere to go", kept.NeedToMove && !kept.Found);
    var h = Hints(true);
    var spot = ArenaPathfinder.Solve(h, now, horizonSeconds: 5f, safetyMargin: 1f, moveSpeed: 6f, clearanceLead: 1f);
    var r = (spot.Target - center).Length();
    t.True($"with half of it, a spot past 23y and within 24y ({r:0.0}y, {(spot.Target - saar).Length():0.0}y away)", spot.Found && r > 23f && r <= 24f);
    t.True("clear of the cross and every sphere", !h.ForbiddenZones.Any(z => z.Contains(spot.Target)));
    t.True("and the floor the dodge keeps to is put back", h.Bounds is ArenaBoundsCircle { Radius: 23f });
}

// Quarried Away, 2026-10-03: Korha and Saar were outside the 27y join circle when the screen faded and were put outside
// the wall. A critical engagement is the fight of those who stood on its floor, not of those who can pass its pull test.
t.Section("A critical engagement is only the fight of someone who stood on its floor");
{
    var ws = new WorldState(10_000_000, "test");
    ws.Execute(new WorldState.OpFrameStart(Frame(ws, 0), TimeSpan.Zero));
    ws.Execute(new ActorState.OpCreate(0x4000000C1, 0xCE0u, 0, "Alabaster Blade", 0, ActorType.Enemy, new Vector4(0, 0, 0, 0), 4f, default, true, false, 0));
    ws.Execute(new ActorState.OpCreate(0x100000C2, 0u, 1, "Saar", 0, ActorType.Player, new Vector4(0, 0, 27.6f, 0), 0.5f, default, true, false, 0));
    ws.Execute(new PartyState.OpModify(0, new PartyState.Member(0, 0x100000C2)));
    ws.Party.PlayerInstanceID = 0x100000C2;
    var pc = ws.Actors.Find(0x100000C2)!;

    var ce = new WalledProbeModule(ws, ws.Actors.Find(0x4000000C1)!) { Arena = new NullArena() };
    ce.BuildStates();
    t.True("a critical engagement is walled; an ordinary fight is not", ce.Walled && !new ArenaPullModule(ws, ws.Actors.Find(0x4000000C1)!).Walled);
    ce.Update();
    t.True("before it starts, someone outside is not shut out of it", !ce.InCharge(pc.Position) && !ce.ShutOut(pc.Position));
    ws.Execute(new ActorState.OpCombat(0x4000000C1, true));
    ce.Update();
    t.True("its 30y pull test passes from against the wall", ce.Pulled);
    t.True("but from outside the floor it is not the player's fight", !ce.InCharge(pc.Position));
    t.True("they are shut out of it", ce.ShutOut(pc.Position));

    ws.Execute(new ActorState.OpMove(0x100000C2, new Vector4(0, 0, 10, 0)));
    ce.Update();
    t.True("on the floor it is theirs", ce.InCharge(pc.Position) && !ce.ShutOut(pc.Position));
    ws.Execute(new ActorState.OpMove(0x100000C2, new Vector4(0, 0, 22, 0)));
    ce.Update();
    t.True("and stays theirs pushed off the edge", ce.InCharge(pc.Position) && !ce.ShutOut(pc.Position));
    ce.Dispose();
}

// Lesath, 2026-12-08: pulled by others with the toons 1186y away, its module took them over and the dodge walked them
// toward its 30y circle; two died on the way.
t.Section("A boss out in the open is nobody's fight until it is pulled, and then only of someone on its floor");
{
    var ws = new WorldState(10_000_000, "test");
    ws.Execute(new WorldState.OpFrameStart(Frame(ws, 0), TimeSpan.Zero));
    ws.Execute(new ActorState.OpCreate(0x4000000D1, 0x2483u, 0, "Lesath", 0, ActorType.Enemy, new Vector4(0, 0, 0, 0), 3.6f, default, true, false, 0));
    ws.Execute(new ActorState.OpCreate(0x100000D2, 0u, 1, "Korha", 0, ActorType.Player, new Vector4(0, 0, 60f, 0), 0.5f, default, true, false, 0));
    ws.Execute(new PartyState.OpModify(0, new PartyState.Member(0, 0x100000D2)));
    ws.Party.PlayerInstanceID = 0x100000D2;
    var pc = ws.Actors.Find(0x100000D2)!;
    var boss = ws.Actors.Find(0x4000000D1)!;

    var room = new RoomBossProbeModule(ws, boss) { Arena = new NullArena() };
    var open = new OpenFieldProbeModule(ws, boss) { Arena = new NullArena() };
    t.True("a hunt mark, an Eureka NM and a FATE's boss are out in the open; a duty's boss is not",
        open.OpenField && new LesathGroupProbeModule(ws, boss).OpenField && new FateGroupProbeModule(ws, boss).OpenField
        && !room.OpenField && !new WalledProbeModule(ws, boss).OpenField);

    // before the pull
    ws.Execute(new ActorState.OpMove(0x100000D2, new Vector4(0, 0, 10, 0)));
    room.Update();
    open.Update();
    t.True("standing next to an idle boss in a room, its module runs the AI", room.InCharge(pc.Position));
    t.True("standing next to one out in the open, it does not: the fight is not on", !open.Pulled && !open.InCharge(pc.Position));

    // pulled by somebody else, with the toon 60y off
    ws.Execute(new ActorState.OpMove(0x100000D2, new Vector4(0, 0, 60f, 0)));
    ws.Execute(new ActorState.OpCombat(0x4000000D1, true));
    room.Update();
    open.Update();
    t.True("pulled, a room's fight is everybody's", room.Pulled && room.InCharge(pc.Position));
    t.True("pulled by somebody else, the open one is not the fight of a toon 60y off", open.Pulled && !open.InCharge(pc.Position));
    t.True("nor is that toon shut out of anything: there is no wall", !open.ShutOut(pc.Position));

    ws.Execute(new ActorState.OpMove(0x100000D2, new Vector4(0, 0, 20, 0)));
    open.Update();
    t.True("walked within 30y of the pulled boss, it is theirs", open.InCharge(pc.Position));
    ws.Execute(new ActorState.OpMove(0x100000D2, new Vector4(0, 0, 45, 0)));
    open.Update();
    t.True("and stays theirs thrown off the floor", open.InCharge(pc.Position));
    room.Dispose();
    open.Dispose();

    // a toon already standing by when somebody pulls is in it from the pull
    var by = new OpenFieldProbeModule(ws, boss) { Arena = new NullArena() };
    ws.Execute(new ActorState.OpMove(0x100000D2, new Vector4(0, 0, 15, 0)));
    by.Update();
    t.True("standing within its floor at the pull, it is theirs at once", by.Pulled && by.InCharge(pc.Position));
    by.Dispose();
}

t.Section("In a field the cast-bar guess goes on drawing the casts a boss module does not know");
{
    var ws = new WorldState(qpf: 10_000_000, gameVersion: "test");
    ws.Execute(new WorldState.OpFrameStart(Frame(ws, 0), TimeSpan.Zero));
    const ulong nm = 0x400000E01, stray = 0x400000E03;
    ws.Execute(new ActorState.OpCreate(nm, 0xE0E1u, 0, "Monster", 0, ActorType.Enemy, new Vector4(0, 0, 0, 0), 2.55f, new ActorHPMP(1000, 1000, 0, 0, 0), true, false, 0));
    ws.Execute(new ActorState.OpCreate(stray, 0x250Bu, 0, "Field mob", 0, ActorType.Enemy, new Vector4(200, 0, 0, 0), 1f, new ActorHPMP(1000, 1000, 0, 0, 0), true, false, 0));
    var guess = new Minerva.Automation.AutoHints(ws, new StubShapeResolver());
    // the monster casts the one action its module names; the field mob casts something else
    ws.Execute(new ActorState.OpCastInfo(nm, new ActorCastInfo { Action = ActionID.MakeSpell(10569u), TotalTime = 3f, Rotation = default }));
    ws.Execute(new ActorState.OpCastInfo(stray, new ActorCastInfo { Action = ActionID.MakeSpell(102u), TotalTime = 3f, Rotation = default }));
    var boss = ws.Actors.Find(nm)!;

    var field = new GuessProbe.GuessProbeModule(ws, boss) { Arena = new NullArena() };
    var plain = new OpenFieldProbeModule(ws, boss) { Arena = new NullArena() };
    t.True("a module that asks leaves a cast its AID enum does not name to the guess", field.LeavesToGuess(102u));
    t.True("and keeps the ones it names", !field.LeavesToGuess(10569u));
    t.True("a module that does not ask leaves nothing to it", !plain.LeavesToGuess(102u));

    var h = new AIHints { Center = new WPos(100f, 0f), Bounds = new ArenaBoundsCircle(150f) };
    guess.AddForbiddenZones(h, a => !field.LeavesToGuess(a));
    t.True("so the guess draws the field mob's cast and not the monster's", !h.IsPositionSafe(new WPos(200f, 2f)) && h.IsPositionSafe(new WPos(0f, 2f)));
    ws.Execute(new ActorState.OpCastInfo(nm, null));
    ws.Execute(new ActorState.OpCastInfo(nm, new ActorCastInfo { Action = ActionID.MakeSpell(102u), TotalTime = 3f, Rotation = default }));
    var unseen = new AIHints { Center = new WPos(100f, 0f), Bounds = new ArenaBoundsCircle(150f) };
    guess.AddForbiddenZones(unseen, a => !field.LeavesToGuess(a));
    t.True("and a cast of the monster's own that its module never saw", !unseen.IsPositionSafe(new WPos(0f, 2f)));
    field.Dispose();
    plain.Dispose();
}

t.Section("Hunt marks and world FATEs load outside any duty");
{
    var reg = ModuleRegistry.Build(typeof(RegisteredTestModule).Assembly);
    t.True("outside any duty the registry answers with the open world's modules: a hunt mark",
        reg.ForDuty(0u).Any(i => i.ModuleType == typeof(OpenFieldProbeModule)));
    t.True("and a world FATE's boss, filed under its FATE", reg.ForDuty(0u).Any(i => i.ModuleType == typeof(FateGroupProbeModule)));
    t.True("but no duty's boss, nor an Eureka NM (Eureka is a duty)",
        !reg.ForDuty(0u).Any(i => i.ModuleType == typeof(RegisteredTestModule) || i.ModuleType == typeof(LesathGroupProbeModule)));
    t.True("in a duty the hunt mark is not offered", !reg.ForDuty(9094u).Any(i => i.ModuleType == typeof(OpenFieldProbeModule)));

    t.True("a duty's module ends when the duty is left", ModuleLifetime.LeftDuty(598u, 795u, 0u, 147u) && !ModuleLifetime.LeftDuty(598u, 795u, 598u, 795u));
    t.True("one loaded in the world does not end for having no duty", !ModuleLifetime.LeftDuty(0u, 957u, 0u, 957u));
    t.True("it ends on changing zone, or on entering a duty", ModuleLifetime.LeftDuty(0u, 957u, 0u, 958u) && ModuleLifetime.LeftDuty(0u, 957u, 598u, 795u));
}

// Saar, Quarried Away 152s: shut out, the dodge picked a spot inside the arena and she slid along the wall for it. From
// outside, the wall stood at 27.6y from the centre: the 27y join circle and her half-yalm.
t.Section("Shut out of a critical engagement, its floor is a wall");
{
    var now = new DateTime(2026, 10, 3, 21, 35, 13, DateTimeKind.Utc);
    var ws = new WorldState(10_000_000, "test");
    ws.Execute(new WorldState.OpFrameStart(Frame(ws, 0), TimeSpan.Zero));
    var center = new WPos(-519f, -641f);
    ws.Execute(new ActorState.OpCreate(0x4000000C3, 0xCE1u, 0, "Alabaster Blade", 0, ActorType.Enemy, new Vector4(center.X, 0, center.Z, 0), 4f, default, true, false, 0));
    var quarried = new QuarriedProbeModule(ws, ws.Actors.Find(0x4000000C3)!);
    var saar = center + new WDir(0f, 27.7f);
    AIHints Hints()
    {
        var h = new AIHints { Center = saar, Bounds = new ArenaBoundsCircle(30f), PlayerPosition = saar };
        h.AddForbiddenZone(new AOEShapeCircle(6f), saar, default, now.AddSeconds(4));
        h.AddForbiddenZone(new AOEShapeRect(20f, 30f), center + new WDir(0f, 26f), Angle.FromDirection(new WDir(0f, 1f)), now.AddSeconds(4));
        return h;
    }
    var open = ArenaPathfinder.Solve(Hints(), now, horizonSeconds: 5f, safetyMargin: 1f, moveSpeed: 6f, clearanceLead: 1f);
    t.True("with nothing in the way the nearest clear ground is on the floor", open.Found && quarried.InBounds(open.Target));

    var walled = Hints();
    walled.TemporaryObstacles.Add(CriticalEncounterGround.KeepOut(quarried));
    var spot = ArenaPathfinder.Solve(walled, now, horizonSeconds: 5f, safetyMargin: 1f, moveSpeed: 6f, clearanceLead: 1f);
    t.True($"with the wall, it stays where a character can stand outside it ({(spot.Target - center).Length():0.0}y out)", spot.Found && (spot.Target - center).Length() > 27.5f);
    t.True("the wall is the join circle and a half-yalm, and Saar against it is outside it", !walled.InObstacle(saar) && walled.InObstacle(center + new WDir(0f, 27.4f)));

    // an encounter whose circle is not known: its floor and two yalms
    ws.Execute(new ActorState.OpCreate(0x4000000C4, 0xCE0u, 0, "Probe", 0, ActorType.Enemy, new Vector4(0, 0, 0, 0), 4f, default, true, false, 0));
    var unknown = CriticalEncounterGround.KeepOut(new WalledProbeModule(ws, ws.Actors.Find(0x4000000C4)!));
    t.True("otherwise the wall is the floor grown by its thickness", unknown.Contains(new WPos(0f, 21.9f)) && !unknown.Contains(new WPos(0f, 22.1f)));
    quarried.Dispose();
}

// Quarried Away, before the fade: a dodge or a chase carried Korha and Saar 5y out, to just past the 27y join circle.
t.Section("Waiting to join a critical engagement, the dodge stays in its circle");
{
    var now = new DateTime(2026, 10, 3, 21, 32, 38, DateTimeKind.Utc);
    var center = new WPos(-519f, -641f);
    var korha = center + new WDir(0f, 22f);
    AIHints Hints()
    {
        var h = new AIHints { Center = korha, Bounds = new ArenaBoundsCircle(30f), PlayerPosition = korha };
        h.AddForbiddenZone(new AOEShapeCircle(12f), center + new WDir(0f, 14f), default, now.AddSeconds(4));
        return h;
    }
    var free = ArenaPathfinder.Solve(Hints(), now, horizonSeconds: 5f, safetyMargin: 1f, moveSpeed: 6f, clearanceLead: 1f);
    t.True($"left alone, the shortest way out leaves the circle ({(free.Target - center).Length():0.0}y)", free.Found && (free.Target - center).Length() > 24f);

    var join = CriticalEncounterGround.JoinCircle(51u, default);
    t.True("Quarried Away's join circle is known: 27y round its centre", join is { } j && j.Center == center && j.Radius == 27f);
    var keepIn = CriticalEncounterGround.KeepIn(center, 27f, korha);
    t.NotNull("standing well inside, the circle holds", keepIn);
    var held = Hints();
    held.TemporaryObstacles.Add(keepIn!);
    var spot = ArenaPathfinder.Solve(held, now, horizonSeconds: 5f, safetyMargin: 1f, moveSpeed: 6f, clearanceLead: 1f);
    t.True($"held, it dodges within 3y of the edge ({(spot.Target - center).Length():0.0}y)", spot.Found && (spot.Target - center).Length() <= 27f - CriticalEncounterGround.JoinMargin);
    t.True("someone already near the edge is not pulled back in", CriticalEncounterGround.KeepIn(center, 27f, center + new WDir(0f, 25f)) == null);

    t.True("an encounter not in the table gets the smallest circle round its map marker", CriticalEncounterGround.JoinCircle(33u, new WPos(1f, 2f)) is { Radius: CriticalEncounterGround.SmallestJoinRadius } m && m.Center == new WPos(1f, 2f));
    t.True("and none without a marker", CriticalEncounterGround.JoinCircle(33u, default) == null);
}

t.Section("The backline's bands: one per role, boss fights only");
{
    var healer = RangeBand.Healer;
    var caster = RangeBand.Caster;
    var ranged = RangeBand.PhysRanged;

    // the user, 2026-10-06: healers close (party in heal range), casters further out (line of sight on a dashing boss),
    // physical ranged barely moved -- and a yalm of floor for all, so nobody hugs the hitbox
    t.True("healers keep 1 / 8 / 12", healer == new RangeBand(1f, 8f, 12f));
    t.True("casters keep 5 / 12 / 18", caster == new RangeBand(5f, 12f, 18f));
    t.True("physical ranged keep 1 / 12 / 20", ranged == new RangeBand(1f, 12f, 20f));
    t.True("each is already consistent", healer.Normalized() == healer && caster.Normalized() == caster && ranged.Normalized() == ranged);

    t.True("a healer in a boss fight keeps the healer band", BacklineBand.For(ClassCategory.Healer, true, healer, caster, ranged) == healer);
    t.True("a caster keeps the caster band", BacklineBand.For(ClassCategory.Caster, true, healer, caster, ranged) == caster);
    t.True("a bard keeps the ranged band", BacklineBand.For(ClassCategory.PhysRanged, true, healer, caster, ranged) == ranged);
    t.True("a limited job (blue mage) plays as a caster", BacklineBand.For(ClassCategory.Limited, true, healer, caster, ranged) == caster);

    // on trash: dodge only, walk in only from out of reach -- no running into walls and corridors
    foreach (var c in new[] { ClassCategory.Healer, ClassCategory.Caster, ClassCategory.PhysRanged })
        t.True($"{c} on trash keeps no band, only reach", BacklineBand.For(c, false, healer, caster, ranged) == RangeBand.TrashReach);
    t.Near("trash never backs anyone off a mob", RangeBand.TrashReach.Min, 0f);
    t.True("and walks in only from beyond 23y", RangeBand.TrashReach.Max == 23f);
}

t.Section("A dashing boss: walk once it lands, not on every leg");
{
    var settle = new TargetSettle();
    var now = new DateTime(2026, 10, 6, 12, 0, 0);
    var boss = 0x40000001ul;

    t.True("a new target counts as settled", settle.Settled(boss, new WPos(0f, 0f), now));
    t.True("a stationary boss stays settled", settle.Settled(boss, new WPos(0.2f, 0f), now.AddSeconds(0.5)));
    t.True("a dash unsettles it", !settle.Settled(boss, new WPos(10f, 0f), now.AddSeconds(0.6)));
    t.True("still moving: still unsettled", !settle.Settled(boss, new WPos(18f, 0f), now.AddSeconds(0.9)));
    t.True("landed, but under a second ago: still waiting", !settle.Settled(boss, new WPos(18.2f, 0f), now.AddSeconds(1.5)));
    t.True("a second after landing: settled", settle.Settled(boss, new WPos(18.1f, 0f), now.AddSeconds(2.0)));
    t.True("a different target starts settled", settle.Settled(0x40000002ul, new WPos(40f, 0f), now.AddSeconds(2.1)));
}

t.Section("Radar zone meshes: the fast paths fill what Clipper2 does");
{
    // ZoneMeshes cuts zones to the field with Sutherland-Hodgman on convex fields and triangulates each shape its own
    // way; the radar used to send everything through Clipper2. Every fast path is held against that, by area, over
    // every field kind, shape and placement here.
    var c = new WPos(100f, 100f);
    (string Name, ArenaBounds Bounds, bool Convex)[] fields =
    [
        ("circle field", new ArenaBoundsCircle(20f), true),
        ("square field", new ArenaBoundsSquare(20f), true),
        ("square field turned 30 degrees", new ArenaBoundsSquare(20f, 30f.Degrees()), true),
        ("rect field", new ArenaBoundsRect(15f, 25f), true),
        ("32-gon custom field (Occult Crescent style)", new ArenaBoundsCustom([new Polygon(c, 22f, 32)]), true),
        ("L-shaped polygon field (concave: Clipper2 path)", new ArenaBoundsPolygon(new WDir(-20, -20), new WDir(0, -20), new WDir(0, 0), new WDir(20, 0), new WDir(20, 20), new WDir(-20, 20)), false),
        ("donut field (a hole: Clipper2 path)", new ArenaBoundsDonut(6f, 20f), false),
    ];
    (string Name, AOEShape Shape)[] shapes =
    [
        ("circle", new AOEShapeCircle(6f)),
        ("big circle", new AOEShapeCircle(30f)),
        ("donut", new AOEShapeDonut(4f, 12f)),
        ("wide donut", new AOEShapeDonut(15f, 40f)),
        ("cone", new AOEShapeCone(40f, 30f.Degrees())),
        ("wide cone (concave)", new AOEShapeCone(25f, 150f.Degrees())),
        ("tri-cone", new AOEShapeTriCone(20f, 45f.Degrees())),
        ("donut sector", new AOEShapeDonutSector(8f, 20f, 45f.Degrees())),
        ("rect", new AOEShapeRect(30f, 4f, 5f)),
        ("rect with an offset", new AOEShapeRect(50f, 3f, 0f, 45f.Degrees())),
        ("cross", new AOEShapeCross(25f, 3f)),
        ("capsule", new AOEShapeCapsule(3f, 10f)),
        ("arc capsule, one way", new AOEShapeArcCapsule(3f, 90f.Degrees(), c)),
        ("arc capsule, the other way", new AOEShapeArcCapsule(4f, -120f.Degrees(), c)),
    ];
    WDir[] placements = [new(0f, 0f), new(3f, -2f), new(12f, 5f), new(-17f, 9f), new(0f, -19.5f), new(30f, 30f)];
    float[] rotations = [0f, 37f, 145f, -90f];

    var total = 0;
    var cut = 0;
    foreach (var (fname, bounds, convex) in fields)
    {
        var meshes = new ZoneMeshes();
        meshes.BeginFrame(1, c, bounds, clip: true);
        var misses = 0;
        var strays = 0;
        string? first = null;
        foreach (var (sname, shape) in shapes)
            foreach (var at in placements)
                foreach (var deg in rotations)
                {
                    // an arc capsule starts on its orbit: place it there, at the placement's distance from the centre
                    var origin = shape is AOEShapeArcCapsule ? c + new WDir(MathF.Max(at.Length(), 5f), 0f).Rotate(deg.Degrees()) : c + at;
                    var fast = meshes.Build(shape, origin, deg.Degrees());
                    var reference = meshes.BuildWithClipper(shape, origin, deg.Degrees());
                    var a = fast.Area();
                    var r = reference.Area();
                    ++total;
                    if (fast.Outlines.Any(o => !o.Closed))
                        ++cut;
                    if (MathF.Abs(a - r) > MathF.Max(0.005f * r, 0.02f))
                    {
                        ++misses;
                        first ??= $"{sname} at +({at.X},{at.Z}) turned {deg}: {a:0.00} against {r:0.00}";
                    }
                    // on a convex field nothing drawn may leave it (a hair inward, for points on the edge itself)
                    if (convex && fast.Vertices.Any(v => !bounds.Contains(c, c + (v * 0.999f))))
                    {
                        ++strays;
                        first ??= $"{sname} at +({at.X},{at.Z}) turned {deg}: a vertex outside the field";
                    }
                }
        t.True($"{fname}: every zone fills the area Clipper2 does{(first != null ? " -- first: " + first : "")}", misses == 0);
        t.True($"{fname}: and none of it lies outside the field", strays == 0);
    }
    t.True($"{total} zone placements checked", total == fields.Length * shapes.Length * placements.Length * rotations.Length);
    t.True("some were cut by the convex clip (open outline runs), so the fast clip was exercised", cut > 100);
}

t.Section("Radar zone meshes: outlines, clipping off, the frame cache");
{
    var c = new WPos(0f, 0f);
    var field = new ArenaBoundsCircle(20f);
    var meshes = new ZoneMeshes();
    meshes.BeginFrame(1, c, field, clip: true);

    var donut = meshes.Build(new AOEShapeDonut(4f, 10f), c, default);
    t.True("a donut outlines as two closed circles, not one loop with a seam", donut.Outlines.Length == 2 && donut.Outlines.All(o => o.Closed));
    t.Near("a donut's strip fills the ring", donut.Area(), MathF.PI * (100f - 16f), 1.5f);

    var crossing = meshes.Build(new AOEShapeCapsule(3f, 10f), new WPos(15f, 0f), 90f.Degrees());
    t.True("a capsule crossing a circular field is cut there (open outline runs)", crossing.Outlines.Length > 0 && crossing.Outlines.All(o => !o.Closed));
    t.True("and keeps no vertex outside it", crossing.Vertices.All(v => v.Length() <= 20.001f));

    var unclipped = new ZoneMeshes();
    unclipped.BeginFrame(1, c, field, clip: false);
    var whole = unclipped.Build(new AOEShapeCapsule(3f, 10f), new WPos(15f, 0f), 90f.Degrees());
    t.True("with clipping off the same capsule runs past the edge", whole.Vertices.Any(v => v.Length() > 20.5f));
    t.True("and fills more than the clipped one", whole.Area() > crossing.Area() + 5f);

    var tri = meshes.GetTriangle(new WPos(0f, 0f), new WPos(40f, 0f), new WPos(0f, 40f));
    t.True("a filled triangle is cut to the field too", tri.Vertices.All(v => v.Length() <= 20.001f) && tri.Area() < 0.5f * 40f * 40f);

    // the cache: kept by value, while used, until the field changes
    var cache = new ZoneMeshes();
    cache.BeginFrame(10, c, field, clip: true);
    var first = cache.Get(new AOEShapeCircle(6f), new WPos(5f, 5f), default);
    t.True("a new circle object of the same radius at the same spot reuses the mesh (Arena.ZoneCircle makes one per call)",
        ReferenceEquals(first, cache.Get(new AOEShapeCircle(6f), new WPos(5f, 5f), default)));
    t.True("a different radius does not", !ReferenceEquals(first, cache.Get(new AOEShapeCircle(7f), new WPos(5f, 5f), default)));
    t.True("nor a different spot", !ReferenceEquals(first, cache.Get(new AOEShapeCircle(6f), new WPos(5f, 6f), default)));
    t.True("nor a different rotation, for a shape that has one", !ReferenceEquals(
        cache.Get(new AOEShapeRect(10f, 2f), new WPos(5f, 5f), 10f.Degrees()), cache.Get(new AOEShapeRect(10f, 2f), new WPos(5f, 5f), 11f.Degrees())));
    var kept = cache.CachedCount;
    var custom = new AOEShapeCustom([new Circle(new WPos(3f, 3f), 4f)]);
    cache.Get(custom, default, default);
    t.Eq("a custom shape is never kept (it can be rewritten in place)", cache.CachedCount, kept);

    cache.BeginFrame(10, c, field, clip: true);
    t.Eq("beginning the same frame again (a hit-test pass) drops nothing", cache.CachedCount, kept);
    cache.BeginFrame(11, c, field, clip: true);
    cache.Get(new AOEShapeCircle(6f), new WPos(5f, 5f), default);
    cache.BeginFrame(12, c, field, clip: true);
    t.Eq("a frame later, only the mesh used in between is still kept", cache.CachedCount, 1);
    t.True("and it is the same mesh", ReferenceEquals(first, cache.Get(new AOEShapeCircle(6f), new WPos(5f, 5f), default)));
    cache.BeginFrame(13, c, new ArenaBoundsCircle(20f), clip: true);
    t.Eq("a new bounds object drops everything", cache.CachedCount, 0);
    cache.Get(new AOEShapeCircle(6f), new WPos(5f, 5f), default);
    cache.BeginFrame(14, new WPos(1f, 0f), field, clip: true);
    t.Eq("so does a new centre", cache.CachedCount, 0);
}

t.Section("A kept route must stay on the floor from where a knockback left you");
{
    // Lauda, 2026-11-04 16:44: the route into the lower east nub was planned from the north end, where the straight line
    // is clean; Unseen Force pushed Korha 40y to the south end, the line was kept, and from there it crossed the fire in
    // the notch between the east nubs (Burns).
    var floor = new ArenaBoundsCustom([
        new Rectangle(new(520f, -420f), 10f, 20f),
        new Rectangle(new(520f, -397.5f), 2.5f, 2.5f), new Rectangle(new(520f, -442.5f), 2.5f, 2.5f),
        new Rectangle(new(508f, -412.5f), 2.5f, 2.5f), new Rectangle(new(508f, -422.5f), 2.5f, 2.5f),
        new Rectangle(new(532f, -417.5f), 2.5f, 2.5f), new Rectangle(new(532f, -427.5f), 2.5f, 2.5f),
    ]);
    var kh = new AIHints { Center = floor.Center, Bounds = floor };
    var nub = new WPos(531.875f, -426.125f);
    t.True("from the north end, the line into the lower east nub stays on the floor", ArenaPathfinder.RouteStaysOnFloor(kh, new WPos(519.96f, -440.61f), [nub]));
    t.True("from the south end, where the push left her, it crosses the notch", !ArenaPathfinder.RouteStaysOnFloor(kh, new WPos(520.02f, -400.6f), [nub]));
    t.True("the same walk by a corner at the rectangle's edge stays on", ArenaPathfinder.RouteStaysOnFloor(kh, new WPos(520.02f, -400.6f), [new WPos(529.5f, -425.5f), nub]));
    t.True("a character already off the floor is not held to it", ArenaPathfinder.RouteStaysOnFloor(kh, new WPos(531f, -423f), [nub]));
}

t.Section("Lauda's fire edge: a yalm in from it, and no walk or route corner crosses it");
{
    var floor = new ArenaBoundsCustom([
        new Rectangle(new(520f, -420f), 10f, 20f),
        new Rectangle(new(520f, -397.5f), 2.5f, 2.5f), new Rectangle(new(520f, -442.5f), 2.5f, 2.5f),
        new Rectangle(new(508f, -412.5f), 2.5f, 2.5f), new Rectangle(new(508f, -422.5f), 2.5f, 2.5f),
        new Rectangle(new(532f, -417.5f), 2.5f, 2.5f), new Rectangle(new(532f, -427.5f), 2.5f, 2.5f),
    ]);
    var c = floor.Center;
    var inset = floor.Inset(1f);
    t.True("a floor of rectangles is inset, not handed back unchanged", !ReferenceEquals(inset, floor));
    t.True("the inset keeps the middle and both ends the pushes start from", inset.Contains(c, new WPos(520f, -420f))
        && inset.Contains(c, new WPos(520f, -442.5f)) && inset.Contains(c, new WPos(520f, -397.5f)));
    t.True("and the side nubs, still joined to the rectangle", inset.Contains(c, new WPos(508f, -412.5f)) && inset.Contains(c, new WPos(510.5f, -412.5f)));
    t.True("a yalm in from a nub's outer edge", inset.Contains(c, new WPos(506.8f, -412.5f)) && !inset.Contains(c, new WPos(506.2f, -412.5f)));
    t.True("and from the rectangle's edge between two nubs", inset.Contains(c, new WPos(528.6f, -422.5f)) && !inset.Contains(c, new WPos(529.4f, -422.5f)));
    t.True("and off the corner of the notch between the west nubs", !inset.Contains(c, new WPos(510.5f, -420.5f)));

    // 07:40, 216.86: from the south-west nub, the walk back into melee went straight at a spot past the notch.
    var from = new WPos(507f, -412f);
    var uh = new AIHints { Center = c, Bounds = floor, PlayerPosition = from };
    var back = ArenaPathfinder.Solve(uh, new DateTime(2026, 11, 5), goal: new UptimeGoal(new WPos(512f, -427f), default, 3f));
    t.True("the walk back to the boss goes somewhere", back.NeedToMove && back.Found);
    t.True("where the straight line there crosses the notch", !ArenaPathfinder.RouteStaysOnFloor(uh, from, [back.Target]));
    t.True("so it is routed round, on the floor", back.Route is { Count: > 1 } r && ArenaPathfinder.RouteStaysOnFloor(uh, from, r));

    // 10:35, 249.23: from the north-west nub to the south-west one, a leg passed 0.06y from the notch's corner.
    var nw = new WPos(508.53f, -421.25f);
    var rh = new AIHints { Center = c, Bounds = floor, PlayerPosition = nw };
    var route = new RouteGrid(rh, new DateTime(2026, 11, 5), nw, 1f, 0f).Route(nw, new WPos(507.875f, -413.875f));
    t.True("a route between the west nubs keeps every leg on the floor", ArenaPathfinder.RouteStaysOnFloor(rh, nw, route));
}

t.Section("Radar border and mask follow a custom floor's every piece");
{
    // Lauda the Spellcleaver's floor: a 20x40 rectangle with six 5y nubs. The radar outlined only the rectangle (a
    // custom arena's Contour is its largest piece), and its mask pushed each edge out from the centre, which on this
    // floor covers part of a nub (2026-11-04).
    var lauda = new ArenaBoundsCustom([
        new Rectangle(new(520f, -420f), 10f, 20f),
        new Rectangle(new(520f, -397.5f), 2.5f, 2.5f), new Rectangle(new(520f, -442.5f), 2.5f, 2.5f),
        new Rectangle(new(508f, -412.5f), 2.5f, 2.5f), new Rectangle(new(508f, -422.5f), 2.5f, 2.5f),
        new Rectangle(new(532f, -417.5f), 2.5f, 2.5f), new Rectangle(new(532f, -427.5f), 2.5f, 2.5f),
    ]);
    var meshes = new ZoneMeshes();
    meshes.BeginFrame(1, lauda.Center, lauda, clip: true);
    var rings = meshes.FieldOutlines();
    t.Eq("the floor outlines as one ring", rings.Length, 1);
    var area = 0f;
    var ring = rings[0].Points;
    for (var i = 0; i < ring.Length; ++i)
        area += ring[i].Cross(ring[(i + 1) % ring.Length]) * 0.5f;
    // the end nubs stand clear of the rectangle; the side ones overlap it by half a yalm
    t.Near("and that ring holds the rectangle and all six nubs", MathF.Abs(area), 800f + (2f * 25f) + (4f * 4.5f * 5f), 0.5f);
    t.True("it reaches the west nubs, past the rectangle's edge", ring.Any(v => v.X < -14f));

    var mask = meshes.OutsideField(60f);
    var mesh = mask.Vertices;
    t.Near("the mask is the square less the floor", mask.Area(), (240f * 240f) - 940f, 2f);
    bool Covered(WDir p)
    {
        for (var i = 0; i + 2 < mask.Indices.Length; i += 3)
        {
            var a = mesh[mask.Indices[i]];
            var b = mesh[mask.Indices[i + 1]];
            var c = mesh[mask.Indices[i + 2]];
            var d1 = (b - a).Cross(p - a);
            var d2 = (c - b).Cross(p - b);
            var d3 = (a - c).Cross(p - c);
            if ((d1 >= 0f && d2 >= 0f && d3 >= 0f) || (d1 <= 0f && d2 <= 0f && d3 <= 0f))
                return true;
        }
        return false;
    }
    var centre = lauda.Center;
    t.True("a point inside the west nub is left showing", !Covered(new WPos(506f, -414.5f) - centre));
    t.True("the notch between the west nubs is masked", Covered(new WPos(507f, -417.5f) - centre));
    t.True("asking for a shorter reach keeps the mesh", ReferenceEquals(mask, meshes.OutsideField(50f)));
}

// Pilgrim's Traverse 81-90, 2026-11-24: an Invoked Baal in the next room cast Incinerating Lahar, 16s over 46 yalms. Three
// toons 24-40y off died; the fourth, 34y off behind a wall, was not hit. The cast is its circle less what a wall hides
// from the caster, so the dodge takes the nearer of cover and out of reach.
t.Section("A cast a wall stops: ground hidden from the caster is clear of it");
{
    var now = new DateTime(2026, 11, 24, 21, 0, 0, DateTimeKind.Utc);
    // a wall along x = 10 from z = -5 to z = 5, and a caster at the origin
    static bool Wall(Vector3 from, Vector3 to)
    {
        if ((from.X - 10f) * (to.X - 10f) >= 0f)
            return false;
        var z = from.Z + (to.Z - from.Z) * ((10f - from.X) / (to.X - from.X));
        return z is > -5f and < 5f;
    }
    var asked = 0;
    var shadow = new SightShadow((from, to) => { ++asked; return Wall(from, to); }, default);
    t.True("a wall check that sees past a yalm is trusted", shadow.Trusted);
    t.True("behind the wall is hidden", shadow.Hides(new WPos(20f, 0f), 0f));
    t.True("beside it is not", !shadow.Hides(new WPos(20f, 20f), 0f) && !shadow.Hides(new WPos(5f, 0f), 0f));
    // the shadow's edge at x = 20 is z = 10: a yalm inside it does not count, two do
    t.True("nor is the last yalm of the shadow", !shadow.Hides(new WPos(20f, 9f), 0f) && shadow.Hides(new WPos(20f, 8f), 0f));
    var before = asked;
    shadow.Hides(new WPos(20f, 0f), 0f);
    t.Eq("each yalm of floor is asked once", asked, before);
    t.True("a check that answers wall to everything is not trusted", !new SightShadow((_, _) => true, default).Trusted);

    var lahar = new SDCircleInSight(default, 46f, shadow, 0f);
    t.True("in reach and in sight is inside", lahar.Distance(new WPos(5f, 0f)) < 0f && lahar.Distance(new WPos(20f, 20f)) < 0f);
    t.True("in reach behind the wall is clear by any margin", lahar.Distance(new WPos(20f, 0f)) > 10f);
    t.True("out of reach is clear by how far", MathF.Abs(lahar.Distance(new WPos(0f, 50f)) - 4f) < 0.01f);

    // the dodge: a toon in sight 20y out, the cast 4s away, cover 5y to one side and the rim 26y off
    var hints = new AIHints { Center = new WPos(20f, 12f), Bounds = new ArenaBoundsCircle(30f), PlayerPosition = new WPos(20f, 12f) };
    hints.AddForbiddenZone(lahar, now.AddSeconds(4d));
    var spot = ArenaPathfinder.Solve(hints, now, horizonSeconds: 5f, safetyMargin: 1f, moveSpeed: ArenaPathfinder.DefaultMoveSpeed, clearanceLead: 1f);
    t.True($"the dodge walks behind the wall ({spot.Target.X:0.0},{spot.Target.Z:0.0})", spot.NeedToMove && spot.Found && shadow.Hides(spot.Target, 0f));
    t.True("a few yalms, not the 26 to the rim", (spot.Target - hints.PlayerPosition).Length() < 8f);

    // the zone helper: with no wall check the plain circle from the caster's edge, with one the hidden ground is clear
    var ws = new WorldState(qpf: 10_000_000, gameVersion: "test");
    ws.Execute(new WorldState.OpFrameStart(Frame(ws, 0), TimeSpan.Zero));
    const ulong baal = 0x400000003, shark = 0x400000004, toon = 0x100000002, other = 0x100000003;
    ws.Execute(new ActorState.OpCreate(baal, 0x492E, 0, "Invoked Baal", 0, ActorType.Enemy, new Vector4(0, 0, 0, 0), 3.5f, new ActorHPMP(1000, 1000, 0, 0, 0), true, false, 0));
    ws.Execute(new ActorState.OpCreate(shark, 0x1, 1, "Heavenly Shark", 0, ActorType.Enemy, new Vector4(0, 0, 0, 0), 2f, new ActorHPMP(1000, 1000, 0, 0, 0), true, false, 0));
    ws.Execute(new ActorState.OpCreate(toon, 0, 2, "Toon", 0, ActorType.Player, new Vector4(20, 0, 0, 0), 0.5f, new ActorHPMP(1000, 1000, 0, 0, 0), true, false, 0));
    ws.Execute(new ActorState.OpCreate(other, 0, 3, "Other", 0, ActorType.Player, new Vector4(5, 0, 0, 0), 0.5f, new ActorHPMP(1000, 1000, 0, 0, 0), true, false, 0));
    using var sight = new SightCasts(ws, new Dictionary<uint, SightCasts.Entry> { [43133u] = new(46f), [11981u] = new(25f, OnTarget: true) });
    AIHints For(ulong id)
    {
        var h = new AIHints { Center = default, Bounds = new ArenaBoundsCircle(60f) };
        sight.AddForbiddenZones(ws.Actors.Find(id)!, h);
        return h;
    }
    try
    {
        Sight.Blocked = null;
        ws.Execute(new ActorState.OpCastInfo(baal, new ActorCastInfo { Action = ActionID.MakeSpell(43133u), TargetID = baal, TotalTime = 15.7f }));
        var plain = For(toon);
        t.True("with no walls to ask, the whole circle from the caster's edge", !plain.IsPositionSafe(new WPos(20f, 0f)) && !plain.IsPositionSafe(new WPos(49f, 0f)) && plain.IsPositionSafe(new WPos(50f, 0f)));
        t.True("and the helper answers for the cast", sight.Replaces(43133u) && !sight.Replaces(1u));
        ws.Execute(new ActorState.OpCastInfo(baal, null));
        t.Eq("the cast ending ends it", For(toon).ForbiddenZones.Count, 0);

        Sight.Blocked = Wall;
        ws.Execute(new ActorState.OpCastInfo(baal, new ActorCastInfo { Action = ActionID.MakeSpell(43133u), TargetID = baal, TotalTime = 15.7f }));
        var walled = For(toon);
        t.True("with walls, behind one is clear and in sight is not", walled.IsPositionSafe(new WPos(20f, 0f)) && !walled.IsPositionSafe(new WPos(20f, 20f)) && !walled.IsPositionSafe(new WPos(5f, 0f)));
        ws.Execute(new ActorState.OpCastInfo(baal, null));

        // a hit on one player: only that player has anything to leave, and its reach runs to the player's own edge
        ws.Execute(new ActorState.OpCastInfo(shark, new ActorCastInfo { Action = ActionID.MakeSpell(11981u), TargetID = toon, TotalTime = 3.5f }));
        var aimed = For(toon);
        t.True("a cast at one player is that player's to leave or hide from", aimed.IsPositionSafe(new WPos(20f, 0f)) && !aimed.IsPositionSafe(new WPos(0f, 27f)) && aimed.IsPositionSafe(new WPos(0f, 28f)));
        t.Eq("and nobody else's", For(other).ForbiddenZones.Count, 0);
    }
    finally
    {
        Sight.Blocked = null;
    }
}

return t.Report();

// Build a FrameState whose timestamp advances by dtSeconds from the world's current time.
// Forgiven Treachery's floor as the module builds it: a ring, two round platforms and two bridges drawn to the walls,
// with the hitbox flag.
static ArenaBoundsCustom TreacheryFloor()
    => new([new DonutV(new WPos(-300f, -300f), 13.5f, 19f, 128), new Polygon(new(-283.51849f, -300f), 7.5f, 64), new Polygon(new(-316.48102f, -300f), 7.5f, 64),
        new Rectangle(new(-300f, -281.5f), 5f, 9.5f), new Rectangle(new(-300f, -318.5f), 5f, 9.5f)], AdjustForHitboxInwards: true);

static FrameState Frame(WorldState ws, uint index, float dtSeconds = 0f)
{
    var baseTime = ws.CurrentTime == default ? new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) : ws.CurrentTime;
    var ts = baseTime.AddSeconds(dtSeconds);
    return new FrameState(ts, qpc: index * 10_000_000UL, index, dtSeconds, dtSeconds, 1f);
}

// --- test doubles for the module-framework section ---

// headless Arena: draw calls are no-ops (we only exercise geometry + hints here)

sealed class NullArena : Arena
{
    public override void ZoneShape(AOEShape shape, WPos origin, Angle rotation, uint color) { }
    public override void OutlineShape(AOEShape shape, WPos origin, Angle rotation, uint color, float thickness = 1f) { }
    public override void AddCircle(WPos center, float radius, uint color, float thickness = 1f) { }
    public override void AddCircleFilled(WPos center, float radius, uint color) { }
    public override void AddLine(WPos a, WPos b, uint color, float thickness = 1f) { }
    public override void ActorMarker(WPos pos, Angle rotation, float radius, uint color) { }
    public override void DrawBoundary() { }
}

sealed class TestCircleAOE(ModuleBase module) : Minerva.Components.SimpleAOEs(module, 100u, new AOEShapeCircle(5f));

// Ran'jit's Burn and Unbridled Wrath, for the landing test
sealed class ProbeBurn(ModuleBase module) : Minerva.Components.SimpleAOEs(module, 102u, 8f);

sealed class ProbeWrath(ModuleBase module) : Minerva.Components.SimpleKnockbacks(module, 103u, 20f, kind: Minerva.Components.GenericKnockback.Kind.DirForward, stopAtWall: true);

// keeps its zone after the cast, until something else takes it off (CE205's centre puddle)
sealed class KeptCircleAOE(ModuleBase module) : Minerva.Components.SimpleAOEs(module, 101u, new AOEShapeCircle(5f))
{
    protected override bool KeepAfterCast => true;

    public override void OnCastFinished(Actor caster, ActorCastInfo cast) { }
}


sealed class TimelineModule(WorldState ws, Actor primary)
    : ModuleBase(ws, primary, new WPos(100f, 100f), new ArenaBoundsSquare(20f));

// a two-phase fight: a cast, a component condition with a reset, a timeout; then a phase that ends on the boss's death
sealed class StateTestModule(WorldState ws, Actor primary)
    : ModuleBase(ws, primary, new WPos(0f, 0f), new ArenaBoundsSquare(20f))
{
    public int ModuleUpdates;
    protected override void UpdateModule() => ++this.ModuleUpdates;
}

sealed class StateTestModuleStates : StateMachineBuilder
{
    public static bool NextPhase;
    public StateTestModuleStates(ModuleBase module) : base(module)
    {
        this.SimplePhase(0, id =>
        {
            this.CastStart(id, 8001u, 0f).ActivateOnEnter<StateCompA>().ActivateOnEnter<StateKeep>();
            this.CastEnd(id + 1, 3f, "a").DeactivateOnExit<StateCompA>();
            this.ComponentCondition<StateCompB>(id + 0x10, 5f, c => c.Hits > 0, "b").ActivateOnEnter<StateCompB>().ResetComp<StateCompB>();
            this.Timeout(id + 0x20, 100f, "wait");
        }, "P1").Raw.Update = () => NextPhase;
        this.DeathPhase(1, id => this.Timeout(id, 100f, "end"));
    }
}

sealed class ForkTestModule(WorldState ws, Actor primary)
    : ModuleBase(ws, primary, new WPos(0f, 0f), new ArenaBoundsSquare(20f));

sealed class ForkTestModuleStates : StateMachineBuilder
{
    public ForkTestModuleStates(ModuleBase module) : base(module)
        => this.DeathPhase(0, id => this.CastStartFork(id, new()
        {
            [9001u] = (1, b => this.CastEnd(b, 4f, "left").ActivateOnEnter<StateCompA>()),
            [9002u] = (2, b => this.CastEnd(b, 4f, "right").ActivateOnEnter<StateCompB>()),
        }, 0f));
}

sealed class StateCompA(ModuleBase module) : ModuleComponent(module);
sealed class StateKeep(ModuleBase module) : ModuleComponent(module)
{
    public override bool KeepOnPhaseChange { get; set; } = true;
}
sealed class StateCompB(ModuleBase module) : ModuleComponent(module)
{
    public int Hits;
    public override void OnEventCast(Actor caster, ActorCastEvent spell)
    {
        if (spell.Action.ID == 8002u)
            ++this.Hits;
    }
}

// A linear stretch with a tankbuster and a raidwide behind it -- the shape NextTransitionWithFlag reasons about.
sealed class TimelineModuleStates : StateMachineBuilder
{
    public TimelineModuleStates(ModuleBase module) : base(module)
    {
        this.TrivialPhase();
        this.Cast(0x100u, 7001u, 0f, 5f, "opener");        // duration 5, trigger 7001
        this.Cast(0x200u, 7002u, 3f, 4f, "buster")
            .SetHint(StateMachine.StateHint.Tankbuster);   // duration 7
        this.Cast(0x300u, 7003u, 2f, 6f, "wide")
            .SetHint(StateMachine.StateHint.Raidwide);     // duration 8
    }
}


// a kit module: the staff outranks Magnai, and the rotation heals before it attacks
sealed class KitModule(WorldState ws, Actor primary) : ModuleBase(ws, primary, new WPos(0f, 0f), new ArenaBoundsCircle(30f));

sealed class KitModuleStates : StateMachineBuilder
{
    public KitModuleStates(ModuleBase module) : base(module)
        => this.TrivialPhase().ActivateOnEnter<KitPriorities>().ActivateOnEnter<KitAI>();
}

sealed class KitPriorities(ModuleBase module) : ModuleComponent(module)
{
    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        foreach (var e in hints.PotentialTargets)
            e.Priority = e.Actor.OID == 0xE2u ? 2 : e.Actor.OID == 0xE1u ? 1 : 0;
        hints.ActionsToExecute.Push(ActionDefinitions.Armslength, actor, 3000f);
    }
}

sealed class KitRotation : Minerva.QuestBattle.UnmanagedRotation
{
    public static int Built;
    public KitRotation(ModuleBase module, WorldState ws) : base(ws, 25f) => ++Built;
    protected override void Exec(Actor? primaryTarget)
    {
        UseAction(Roleplay.AID.CureIISeventhDawn, Player);
        UseAction(Roleplay.AID.StoneIVSeventhDawn, primaryTarget);
    }
}

sealed class KitAI(ModuleBase module) : Minerva.QuestBattle.RotationModule<KitRotation>(module);

// pulls only with the player inside its 20y arena, as many ported CheckPull overrides say
sealed class ArenaPullModule(WorldState ws, Actor primary) : ModuleBase(ws, primary, new WPos(0f, 0f), new ArenaBoundsCircle(20f))
{
    protected override bool CheckPull() => base.CheckPull() && Raid.Player()!.Position.InCircle(Center, 20f);
}

// a critical engagement in miniature: a 20y floor whose pull test reaches 30y, like four Occult Crescent ports
[ModuleInfo(Group = ModuleGroup.CriticalEngagement, CFCID = 9093u, PrimaryActorOID = 0xCE0u, NameID = 1u)]
public sealed class WalledProbeModule(WorldState ws, Actor primary) : ModuleBase(ws, primary, new WPos(0f, 0f), new ArenaBoundsCircle(20f))
{
    protected override bool CheckPull() => base.CheckPull() && Raid.Player()!.Position.InCircle(Center, 30f);
}

// bosses out in the open as BossmodReborn ports them -- a hunt mark, an Eureka NM, a world FATE's -- and the same
// 30y circle round a boss in a duty's room
[ModuleInfo(Group = ModuleGroup.Hunt, CFCID = 0u, PrimaryActorOID = 0xF1E1Du, NameID = 2u)]
public sealed class OpenFieldProbeModule(WorldState ws, Actor primary) : SimpleBossModule(ws, primary);

[ModuleInfo(Group = ModuleGroup.EurekaNM, CFCID = 9094u, PrimaryActorOID = 0xF1E1Eu, NameID = 3u)]
public sealed class LesathGroupProbeModule(WorldState ws, Actor primary) : SimpleBossModule(ws, primary);

[ModuleInfo(Group = ModuleGroup.Fate, CFCID = 9095u, PrimaryActorOID = 0xF1E1Fu, NameID = 4u)]
public sealed class FateGroupProbeModule(WorldState ws, Actor primary) : SimpleBossModule(ws, primary);

sealed class RoomBossProbeModule(WorldState ws, Actor primary) : SimpleBossModule(ws, primary);

// Quarried Away's id and floor, for the wall a known join circle draws
[ModuleInfo(Group = ModuleGroup.CriticalEngagement, CFCID = 9093u, PrimaryActorOID = 0xCE1u, NameID = 51u)]
public sealed class QuarriedProbeModule(WorldState ws, Actor primary) : ModuleBase(ws, primary, new WPos(-519f, -641f), new ArenaBoundsCircle(24.5f));

sealed class QuarriedProbeModuleStates : StateMachineBuilder
{
    public QuarriedProbeModuleStates(ModuleBase module) : base(module) => this.TrivialPhase();
}

sealed class WalledProbeModuleStates : StateMachineBuilder
{
    public WalledProbeModuleStates(ModuleBase module) : base(module) => this.TrivialPhase();
}

sealed class ThrowingPullModule(WorldState ws, Actor primary) : ModuleBase(ws, primary, new WPos(0f, 0f), new ArenaBoundsCircle(20f))
{
    protected override bool CheckPull() => throw new InvalidOperationException("ported pull test bug");
}

sealed class TestModule(WorldState ws, Actor primary)
    : ModuleBase(ws, primary, new WPos(100f, 100f), new ArenaBoundsSquare(20f));

// a module on a floor of the test's choosing
sealed class FloorModule(WorldState ws, Actor primary, WPos center, ArenaBounds bounds) : ModuleBase(ws, primary, center, bounds);

// Iambe's rule in miniature: ending within the boss's circle is unsafe
sealed class OdeMarch(ModuleBase module) : Minerva.Components.GenericForcedMarch(module)
{
    public const float Reach = 11.5f;
    public override bool DestinationUnsafe(int slot, Actor actor, WPos pos)
        => base.DestinationUnsafe(slot, actor, pos) || (pos - Module.PrimaryActor.Position).Length() < Reach;
}

sealed class FateProbeModule(WorldState ws, Actor primary) : OpenWorldFate(ws, primary);

// a module walled by a killing barrier, as an Occult Crescent critical engagement is
sealed class WalledModule(WorldState ws, Actor primary) : ModuleBase(ws, primary, new WPos(238f, 352f), new ArenaBoundsSquare(20f))
{
    protected override float BarrierMargin => ModuleBase.OccultCrescentBarrierMargin;
}

// every destination unsafe: nothing to aim for
sealed class CageMarch(ModuleBase module) : Minerva.Components.GenericForcedMarch(module)
{
    public override bool DestinationUnsafe(int slot, Actor actor, WPos pos) => true;
}

// exposes StayMove's protected SetState so the test can drive a requirement directly
// a registrable module for the offline-validation round trip (CFC 9001, boss OID 0xBEEF)
[ModuleInfo(CFCID = 9001u, PrimaryActorOID = 0xBEEFu, NameID = 1u)]
public sealed class ValidateProbeModule(WorldState ws, Actor primary)
    : ModuleBase(ws, primary, new WPos(100f, 100f), new ArenaBoundsSquare(20f));

sealed class ValidateProbeModuleStates : StateMachineBuilder
{
    public ValidateProbeModuleStates(ModuleBase module) : base(module)
        => this.TrivialPhase().ActivateOnEnter<ProbeCovered>();
}

// a quest solo-duty module, keyed the way the MSQ ports are: the quest id in CFCID
[ModuleInfo(Group = ModuleGroup.Quest, CFCID = 70001u, PrimaryActorOID = 0xBEEFu, NameID = 1u)]
public sealed class QuestProbeModule(WorldState ws, Actor primary)
    : ModuleBase(ws, primary, new WPos(0f, 0f), new ArenaBoundsCircle(20f));

// a port that put the quest id in CFCID and never said Group = Quest
[ModuleInfo(CFCID = 70002u, PrimaryActorOID = 0xBEF0u, NameID = 1u)]
public sealed class QuestIdProbeModule(WorldState ws, Actor primary)
    : ModuleBase(ws, primary, new WPos(0f, 0f), new ArenaBoundsCircle(20f));

sealed class QuestProbeModuleStates : StateMachineBuilder
{
    public QuestProbeModuleStates(ModuleBase module) : base(module) => this.TrivialPhase();
}

sealed class ProbeCovered(ModuleBase module) : Minerva.Components.SimpleAOEs(module, 4242u, new AOEShapeCircle(6f));

sealed class StayMoveProbe(ModuleBase module) : Minerva.Components.StayMove(module)
{
    public void Set(int slot, Requirement req, DateTime activation) => this.SetState(slot, new PlayerState(req, activation));
}

// paired states builder discovered by ModuleBase.BuildStates() via the "<Module>States" convention
// ranks the add above the boss from the module itself, as 262 ported modules do
sealed class AddsFirstModule(WorldState ws, Actor primary) : ModuleBase(ws, primary, new WPos(0f, 0f), new ArenaBoundsCircle(30f))
{
    protected override void CalculateModuleAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        foreach (var e in hints.PotentialTargets)
            e.Priority = e.Actor.OID == 0xB2u ? 2 : 0;
    }
}

sealed class ThrowingHintsModule(WorldState ws, Actor primary) : ModuleBase(ws, primary, new WPos(0f, 0f), new ArenaBoundsCircle(30f))
{
    public static int Calls;
    protected override void CalculateModuleAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        ++Calls;
        throw new InvalidOperationException("ported module bug");
    }
}

// ends when its flag is set, as a ported module's Raw.Update ends it
sealed class EndsOnFlagModule(WorldState ws, Actor primary) : ModuleBase(ws, primary, new WPos(0f, 0f), new ArenaBoundsCircle(20f));

sealed class EndsOnFlagModuleStates : StateMachineBuilder
{
    public static bool Over;
    public EndsOnFlagModuleStates(ModuleBase module) : base(module)
        => this.TrivialPhase().Raw.Update = () => Over;
}

sealed class TestRankedAdd(ModuleBase module) : Minerva.Components.Adds(module, 0x5001u, 2, forbidDots: true);
sealed class TestRankedMulti(ModuleBase module) : Minerva.Components.AddsMulti(module, [0x5002u], 1);
sealed class TestPointlessAdd(ModuleBase module) : Minerva.Components.AddsPointless(module, 0x5003u);

sealed class TestModuleStates : StateMachineBuilder
{
    public TestModuleStates(ModuleBase module) : base(module)
        => this.TrivialPhase().ActivateOnEnter<TestCircleAOE>();
}

// a [ModuleInfo]-tagged module so the registry-discovery section has something to find
[ModuleInfo(CFCID = 999u, PrimaryActorOID = 0xABCDu, NameID = 1u, PrimaryActorDeathEndsEncounter = true)]
sealed class RegisteredTestModule(WorldState ws, Actor primary)
    : ModuleBase(ws, primary, new WPos(0f, 0f), new ArenaBoundsCircle(20f));

// --- test doubles for the phase-machine section: two phases, one component each ---
sealed class PhaseAComp(ModuleBase module) : Minerva.Components.SimpleAOEs(module, 900u, new AOEShapeCircle(3f));
sealed class PhaseBComp(ModuleBase module) : Minerva.Components.SimpleAOEs(module, 901u, new AOEShapeCircle(3f));

sealed class PhaseTestModule(WorldState ws, Actor primary)
    : ModuleBase(ws, primary, new WPos(0f, 0f), new ArenaBoundsSquare(20f));

sealed class PhaseTestModuleStates : StateMachineBuilder
{
    public PhaseTestModuleStates(ModuleBase module) : base(module)
    {
        this.Phase("P1")
            .ActivateOnEnter<PhaseAComp>()
            .TransitionOnTargetable(0xBEEFu);
        this.Phase("P2")
            .ActivateOnEnter<PhaseBComp>();
    }
}

sealed class RegisteredTestModuleStates : StateMachineBuilder
{
    public RegisteredTestModuleStates(ModuleBase module) : base(module)
        => this.TrivialPhase().ActivateOnEnter<TestCircleAOE>();
}

// stub resolvers for the extractor test
sealed class TestGaze(ModuleBase module, WPos eye, bool inverted) : Minerva.Components.GenericGaze(module)
{
    private readonly Eye[] eyes = [new(eye, default, default, 10000f, inverted)];
    public override ReadOnlySpan<Eye> ActiveEyes(int slot, Actor actor) => this.eyes;
}

sealed class TestLineOfSight(ModuleBase module, uint aid, Actor[] blockers) : Minerva.Components.CastLineOfSightAOE(module, aid, 30f)
{
    private readonly Actor[] blockers = blockers;
    public override ReadOnlySpan<Actor> BlockerActors() => this.blockers;
}

/// <summary>Minimal concrete line-of-sight component, so the base class's obstacle rule can be tested
/// without standing up a whole boss module.</summary>
sealed class LoSProbe(uint aid, bool blockersImpassable, bool safeInsideHitbox)
    : Minerva.Components.GenericLineOfSightAOE(null!, aid, 30f, blockersImpassable, false, safeInsideHitbox);

sealed class StubShapeResolver : Minerva.Generation.IShapeResolver
{
    public Minerva.Generation.ShapeHint Resolve(uint aid) => aid switch
    {
        100u => new(Minerva.Generation.ShapeKind.Circle, Radius: 40f),               // big self circle -> raidwide
        101u => new(Minerva.Generation.ShapeKind.Cone, Radius: 60f, HalfAngleDeg: 15f),
        102u => new(Minerva.Generation.ShapeKind.Circle, Radius: 6f),
        42214u => new(Minerva.Generation.ShapeKind.Cone, Radius: 30f, HalfAngleDeg: 90f),  // Right-sided Shockwave: the sheet gives no side
        10569u => new(Minerva.Generation.ShapeKind.Circle, Radius: 6f, FromCasterEdge: true), // Neck Splinter: CastType 5, 6 + R
        104u => new(Minerva.Generation.ShapeKind.Circle, Radius: 5f),                 // spread radius
        106u => new(Minerva.Generation.ShapeKind.Circle, Radius: 4f),                 // icon-spread radius
        107u => new(Minerva.Generation.ShapeKind.Circle, Radius: 10f),
        108u => new(Minerva.Generation.ShapeKind.Circle, Radius: 5f),                 // exaflare explosion
        109u => new(Minerva.Generation.ShapeKind.Rect, Radius: 50f, HalfWidth: 3f),   // line stack rectangle
        310u => new(Minerva.Generation.ShapeKind.Circle, Radius: 5f),                 // concentric bullseye rings
        311u => new(Minerva.Generation.ShapeKind.Circle, Radius: 8f),
        312u => new(Minerva.Generation.ShapeKind.Circle, Radius: 11f),
        120u => new(Minerva.Generation.ShapeKind.Circle, Radius: 6f),                 // tether-telegraphed AOE
        _ => Minerva.Generation.ShapeHint.Unknown,                                    // 103/105/300/301/302 -> by correlation
    };
}

sealed class StubNameResolver : Minerva.Generation.INameResolver
{
    public string? ActionName(uint aid) => aid switch
    {
        100u => "Punutiy Press",
        101u => "Hydrowave",
        102u => "Bury",
        103u => "Ice Talon",
        104u => "Calamitous Cry",
        105u => "Strangling Coil",
        106u => "Blighted Bolt",
        107u => "Tulidisaster",
        108u => "Ceruleum Vent",
        109u => "Wing Blade",
        300u => "Ball Lightning",
        301u => "Petrifaction",
        302u => "Shockwave",
        310u => "Stone Ring",
        311u => "Rock Blast",
        312u => "Boulder Rain",
        120u => "Chain Lightning",
        _ => null,
    };

    public string? ObjectName(uint oid) => null; // replay names used
}


// Minimal module for exercising components that only need a centre and a world.
sealed class TestRingModule(WorldState ws, WPos center)
    : ModuleBase(ws, new Actor(1, 1, 0, "ring", 0, ActorType.Enemy, new Vector4(center.X, 0f, center.Z, 0f)), center, new ArenaBoundsCircle(25f));

// Minimal assertion harness: prints PASS/FAIL per check, returns exit code from Report().
sealed class Harness
{
    private int passed;
    private int failed;

    public void Section(string name) => Console.WriteLine($"\n== {name} ==");

    public void True(string label, bool cond) => Record(label, cond);
    public void False(string label, bool cond) => Record(label, !cond);
    public void Eq<T>(string label, T actual, T expected) => Record($"{label} (= {expected})", EqualityComparer<T>.Default.Equals(actual, expected), $"got {actual}");
    public void NotNull(string label, object? v) => Record(label, v != null, "was null");
    public void Near(string label, float actual, float expected, float eps = 0.01f) => Record($"{label} (~ {expected})", MathF.Abs(actual - expected) <= eps, $"got {actual}");

    private void Record(string label, bool ok, string? detail = null)
    {
        if (ok) { passed++; Console.WriteLine($"  [PASS] {label}"); }
        else { failed++; Console.WriteLine($"  [FAIL] {label}{(detail != null ? $" -- {detail}" : "")}"); }
    }

    public int Report()
    {
        Console.WriteLine($"\n{(failed == 0 ? "ALL PASSED" : "FAILURES")}: {passed} passed, {failed} failed.");
        return failed == 0 ? 0 : 1;
    }
}

// A three-step quest battle: walk two points, kill a mob on the way, click a lever.
sealed class TestQuest(WorldState ws) : Minerva.QuestBattle.QuestBattle(ws)
{
    public override List<Minerva.QuestBattle.QuestObjective> DefineObjectives(WorldState ws) => [
        new Minerva.QuestBattle.QuestObjective(ws)
            .WithConnection(new Vector3(10, 0, 0))
            .WithConnection(new Vector3(10, 0, 10))
            .CompleteAtDestination(),
        new Minerva.QuestBattle.QuestObjective(ws)
            .WithConnection(new Vector3(20, 0, 10))
            .Hints((player, hints) => hints.PrioritizeTargetsByOID(0x77u, 2))
            .CompleteOnKilled(0x77u),
        Minerva.QuestBattle.QuestObjective.StandardInteract(ws, 0x1EA000u, new Vector3(29, 0, 10)),
    ];
}

// The same shape with its bounding circle withheld, so the solver measures it everywhere.
sealed class HiddenBounds(ShapeDistance inner) : ShapeDistance
{
    public override float Distance(WPos p) => inner.Distance(p);
}

// What a component is told, and when.
sealed class WorldProbe(ModuleBase module) : ModuleComponent(module)
{
    public readonly List<ulong> Created = [];
    public readonly List<uint> Casts = [];
    public readonly List<ulong> Untargetable = [];
    public override void OnActorCreated(Actor actor) => this.Created.Add(actor.InstanceID);
    public override void OnCastStarted(Actor caster, ActorCastInfo cast) => this.Casts.Add(cast.Action.ID);
    public override void OnActorUntargetable(Actor actor) => this.Untargetable.Add(actor.InstanceID);
}

sealed class TestInterruptible(ModuleBase module) : Minerva.Components.CastInterruptHint(module, 48485u, canBeStunned: true);
sealed class TestRaidwide(ModuleBase module) : Minerva.Components.RaidwideCast(module, 49272u);
sealed class TestPetBait(ModuleBase module) : Minerva.Components.GenericBaitAway(module)
{
    protected override bool AvoidOwnPet => true;
}
sealed class TestPetCleave(ModuleBase module) : Minerva.Components.Cleave(module, 49714u, new AOEShapeCone(9f, 55f.Degrees()))
{
    protected override bool AvoidOwnPet => true;
}
sealed class TestYieldingCleave(ModuleBase module) : Minerva.Components.Cleave(module, 49714u, new AOEShapeCone(9f, 55f.Degrees()))
{
    protected override bool AvoidOwnPet => true;

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        if (!this.TimedMechanicPending(hints))
            base.AddAIHints(slot, actor, assignment, hints);
    }
}
sealed class TestRaidwideDelay(ModuleBase module) : Minerva.Components.RaidwideCastDelay(module, 48900u, 48901u, 2d);
sealed class TestKnockbackGroup(ModuleBase module) : Minerva.Components.SimpleKnockbackGroups(module, [48199u, 48202u], 20f);
sealed class TestTankbusterBait(ModuleBase module) : Minerva.Components.BaitAwayIcon(module, new AOEShapeRect(65f, 4f), 412u, 48204u, 9.1d, tankbuster: true);
sealed class TestPlainBait(ModuleBase module) : Minerva.Components.BaitAwayIcon(module, new AOEShapeRect(65f, 4f), 412u, 48205u, 9.1d);

sealed class ModelStateProbe(ModuleBase module) : ModuleComponent(module)
{
    public (int Model, int Anim1, int Anim2) Last = (-1, -1, -1);
    public override void OnActorModelStateChange(Actor actor, byte modelState, byte animState1, byte animState2) => this.Last = (modelState, animState1, animState2);
}

// A mesh that bends every leg through one corner at height 1.
sealed class FakeQuestNavigation : Minerva.QuestBattle.IQuestNavigation
{
    public int Asked;
    public bool IsReady => true;
    public Task<List<Vector3>>? Pathfind(Vector3 from, Vector3 to)
    {
        Interlocked.Increment(ref this.Asked);
        return Task.FromResult(new List<Vector3> { new((from.X + to.X) / 2, 1, (from.Z + to.Z) / 2), to });
    }
}

// three steps of a rotating cone, all on screen from the opening cast (CFC 9003, boss OID 0xBEF2)
[ModuleInfo(CFCID = 9003u, PrimaryActorOID = 0xBEF2u, NameID = 1u)]
public sealed class SequenceProbeModule(WorldState ws, Actor primary)
    : ModuleBase(ws, primary, new WPos(0f, 0f), new ArenaBoundsCircle(25f));

sealed class SequenceProbeModuleStates : StateMachineBuilder
{
    public SequenceProbeModuleStates(ModuleBase module) : base(module) => this.TrivialPhase().ActivateOnEnter<SequenceProbe>();
}

sealed class SequenceProbe(ModuleBase module) : Minerva.Components.GenericAOEs(module)
{
    private readonly List<AOEInstance> steps = [];

    public override ReadOnlySpan<AOEInstance> ActiveAOEs(int slot, Actor actor) => System.Runtime.InteropServices.CollectionsMarshal.AsSpan(this.steps);

    public override void OnCastStarted(Actor caster, ActorCastInfo spell)
    {
        if (spell.Action.ID != 5000u)
            return;
        for (var i = 0; i < 3; ++i)
            this.steps.Add(new(new AOEShapeCone(25f, 60f.Degrees()), caster.Position, (i * 45f).Degrees(), this.World.FutureTime(3d + 2d * i)));
    }
}

// a field boss whose module leaves to the cast-bar guess every cast the AID enum beside it does not name
namespace GuessProbe
{
    public enum AID : uint
    {
        Known = 10569
    }

    public sealed class GuessProbeModule(WorldState ws, Actor primary) : SimpleBossModule(ws, primary)
    {
        protected override bool GuessCoversOthers => true;
    }
}

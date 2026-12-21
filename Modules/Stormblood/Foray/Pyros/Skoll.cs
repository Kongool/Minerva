// Eureka Pyros, Skoll (NM, R6.75). Written from one pull; BossmodReborn has no Pyros fights.
// Heavensward Howl and the two Storms are drawn by PyrosField; they are named here so the guess does not draw them too.
// Hoarhound Halo: Skoll turns right round as it lands and which way the cone goes is not known, so it is drawn
// both ways at 90 degrees (the sheet has no angle).
// Ancient Glacier is the sheet's circle of 6, never seen to land.
using Minerva;

namespace Minerva.Stormblood.Foray.Pyros.Skoll;

public enum OID : uint
{
    Boss = 0x2488, // R6.75
    Helper = 0x25A5 // R0.5
}

public enum AID : uint
{
    AutoAttack = 14036, // Boss->player, no cast, single-target
    HeavenswardHowl = 14043, // Boss->self, 3.7s cast, range 8+R 120-degree cone
    TheStormWithin = 14044, // Boss->self, 2.7s cast, single-target; the hit is TheStormWithinHit
    TheStormWithout = 14045, // Boss->self, 2.7s cast, single-target; the hit is TheStormWithoutHit
    EclipticBite = 14046, // Boss->player, 2.7s cast, single-target
    EndlessFrost = 14047, // Boss->self, 3.7s cast, raidwide
    HoarhoundHalo = 14048, // Boss->self, 2.7s cast, range 20+R cone; Skoll turns right round as it lands
    AncientGlacierVisual = 14049, // Boss->self, 2.7s cast, single-target
    ArcaneHowl = 14051, // Boss->self, 2.7s cast, single-target
    TheStormWithinHit = 14053, // Helper->self, no cast, range 10+R circle
    TheStormWithoutHit = 14054, // Helper->self, no cast, ring
    AncientGlacier = 14055 // Helper->location, 2.5s cast, range 6 circle
}

sealed class EndlessFrost(ModuleBase module) : Components.RaidwideCast(module, (uint)AID.EndlessFrost);
sealed class HoarhoundHalo(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.HoarhoundHalo, new AOEShapeCone(26.75f, 45f.Degrees()));
sealed class HoarhoundHaloBehind(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.HoarhoundHalo, new AOEShapeCone(26.75f, 45f.Degrees(), 180f.Degrees()));
sealed class AncientGlacier(ModuleBase module) : Components.SimpleAOEs(module, (uint)AID.AncientGlacier, 6f);

sealed class SkollStates : StateMachineBuilder
{
    public SkollStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<EndlessFrost>()
            .ActivateOnEnter<HoarhoundHalo>()
            .ActivateOnEnter<HoarhoundHaloBehind>()
            .ActivateOnEnter<AncientGlacier>();
    }
}

[ModuleInfo(Group = ModuleGroup.EurekaNM, CFCID = 598u, NameID = 7739u, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "Minerva")]
public sealed class Skoll(WorldState ws, Actor primary) : EurekaNM(ws, primary);

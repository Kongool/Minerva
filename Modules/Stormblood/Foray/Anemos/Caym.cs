// Eureka Anemos, Caym (NM, R3.4). Written from one pull of 61s, 2026-11-16 21:25; BossmodReborn has no Anemos fights.
//  - Double Hex Eye: a gaze (16 hit for no damage; the name is the cast-bar guess's own rule for one).
//  - Not drawn: Knowing Gleam, a circle of 6 dropped where a player stands with no cast bar (three in 61s, 3,374 at most).
using Minerva;

namespace Minerva.Stormblood.Foray.Anemos.Caym;

public enum OID : uint
{
    Boss = 0x2021 // R3.4
}

public enum AID : uint
{
    AutoAttack = 10849, // Boss->player, no cast, single-target
    QuickRelease = 10850, // Boss->player, no cast, single-target
    Unknown = 10851, // Boss->player, no cast, single-target
    DoubleHexEye = 10852, // Boss->self, 4.7s cast, gaze
    KnowingGleam = 10853, // Boss->location, no cast, range 6 circle
    SanguineSlash = 10854 // Boss->player, no cast, single-target
}

sealed class DoubleHexEye(ModuleBase module) : Components.CastGaze(module, (uint)AID.DoubleHexEye);

sealed class CaymStates : StateMachineBuilder
{
    public CaymStates(ModuleBase module) : base(module)
    {
        TrivialPhase()
            .ActivateOnEnter<DoubleHexEye>();
    }
}

[ModuleInfo(Group = ModuleGroup.EurekaNM, CFCID = 283u, NameID = 7167u, PrimaryActorDeathEndsEncounter = true, Maturity = ModuleMaturity.WIP, Contributors = "Minerva")]
public sealed class Caym(WorldState ws, Actor primary) : EurekaNM(ws, primary);

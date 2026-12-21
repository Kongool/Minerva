using System;
using System.Collections.Generic;
using Dalamud.Configuration;

namespace Minerva;

/// <summary>
/// Which navmesh plugin auto-move drives. Both take over the game's movement input: with both loaded, one holds the
/// character still while Minerva steers through the other.
/// </summary>
public enum NavmeshChoice
{
    /// <summary>Ariadne when it is loaded, else vnavmesh.</summary>
    Auto,

    /// <summary>Only Ariadne, even with vnavmesh loaded.</summary>
    Ariadne,

    /// <summary>Only vnavmesh, even with Ariadne loaded.</summary>
    Vnavmesh,
}

/// <summary>What a party marker's colour means.</summary>
public enum PartyColoring
{
    Uniform,

    /// <summary>Tank / healer / melee / ranged, in the game's own hues.</summary>
    Role,

    /// <summary>Light party 1 or 2 — for mechanics that split the party in half.</summary>
    Group,
}

/// <summary>Which way is "up" on the radar.</summary>
public enum RadarHeading
{
    /// <summary>North is always up.</summary>
    Static,

    /// <summary>Rotate so the camera's forward direction is up, matching the view on screen.</summary>
    CameraAlign,
}

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    public bool RadarEnabled { get; set; } = true;

    /// <summary>Open the radar window when a known boss module activates.</summary>
    public bool AutoShowRadar { get; set; } = true;

    /// <summary>Close the radar window when the active module tears down. Off by default, for post-pull review.</summary>
    public bool AutoHideRadar { get; set; }

    /// <summary>Mask AOE fills that extend past the arena boundary so danger zones are confined to the field.</summary>
    public bool ClipToArena { get; set; } = true;

    /// <summary>How opaque the radar's background is, 0 (see through to the game) to 1 (solid).</summary>
    public float RadarOpacity { get; set; } = 1f;

    public bool ShowPartyMembers { get; set; } = true;

    /// <summary>Tabs on the screen edge for the radar and the main window: point at one to pop its window out, click to keep it.</summary>
    public bool EdgeDockEnabled { get; set; } = true;

    /// <summary>Superseded by <see cref="MainDockEdge"/>; kept so a saved true is carried over at load (<see cref="MigrateEdgeDock"/>).</summary>
    public bool EdgeDockRightSide { get; set; }

    /// <summary>Superseded by <see cref="RadarDockEdge"/>; carried over the same way.</summary>
    public bool RadarDockRightSide { get; set; }

    /// <summary>Which screen edge the Minerva (main window) tab is pinned to. Dragging the tab changes it.</summary>
    public Minerva.Ui.DockEdge MainDockEdge { get; set; } = Minerva.Ui.DockEdge.Left;

    /// <summary>Where along its edge the Minerva tab sits: its centre as a fraction of the edge (0.5 = the middle).</summary>
    public float MainDockAlong { get; set; } = 0.5f;

    /// <summary>Which screen edge the Radar tab is pinned to. Dragging the tab changes it.</summary>
    public Minerva.Ui.DockEdge RadarDockEdge { get; set; } = Minerva.Ui.DockEdge.Left;

    /// <summary>Where along its edge the Radar tab sits: its centre as a fraction of the edge (0.5 = the middle).</summary>
    public float RadarDockAlong { get; set; } = 0.5f;

    /// <summary>Carries the old right-edge switches over to the tabs' edges. True if it changed anything.</summary>
    public bool MigrateEdgeDock()
    {
        var changed = false;
        if (this.EdgeDockRightSide)
        {
            this.MainDockEdge = Minerva.Ui.DockEdge.Right;
            this.EdgeDockRightSide = false;
            changed = true;
        }

        if (this.RadarDockRightSide)
        {
            this.RadarDockEdge = Minerva.Ui.DockEdge.Right;
            this.RadarDockRightSide = false;
            changed = true;
        }

        return changed;
    }

    /// <summary>Both tabs back to the middle of the left edge.</summary>
    public void ResetEdgeDockPlacement()
    {
        this.MainDockEdge = Minerva.Ui.DockEdge.Left;
        this.RadarDockEdge = Minerva.Ui.DockEdge.Left;
        this.MainDockAlong = 0.5f;
        this.RadarDockAlong = 0.5f;
    }

    public PartyColoring PartyColorBy { get; set; } = PartyColoring.Role;

    public RadarHeading RadarHeading { get; set; } = RadarHeading.Static;

    /// <summary>Show the auto-dodge target/arrow on the radar (guidance; you still move yourself).</summary>
    public bool AutoDodgeGuidance { get; set; } = true;

    /// <summary>
    /// Start recording whenever a boss shows up (one with a module, or an unscripted one large enough to be a boss)
    /// and let the completion detector stop it.
    /// </summary>
    public bool AutoRecordEncounters { get; set; }

    /// <summary>
    /// Guess dodges for content with no boss module from enemy cast bars and the game's action data. It can miss a
    /// mechanic the sheet does not describe.
    /// </summary>
    public bool AutoHintsForTrash { get; set; }

    /// <summary>Actually steer the character to the dodge target. Off by default; needs a movement controller.</summary>
    public bool AutoDodgeEnabled { get; set; }

    /// <summary>
    /// Play a solo duty from its quest battle script (ported from BossmodReborn). Needs auto-move. On by default:
    /// Odysseus hands solo duties to Minerva expecting them finished.
    /// </summary>
    public bool PlaySoloDuties { get; set; } = true;

    /// <summary>
    /// Show Minerva's two entries on the server info bar. Off hides them rather than releasing the slots, so their
    /// order in Dalamud's own settings survives.
    /// </summary>
    public bool ShowDtrBar { get; set; } = true;

    /// <summary>
    /// Yards of clearance the dodge keeps from an AOE edge, to cover hitbox radius, reaction time and latency.
    /// Clamped to [0, 10].
    /// </summary>
    public float AutoDodgeSafetyMargin { get; set; } = 1f;

    /// <summary>
    /// Seconds early the dodge aims to be clear of an AOE: the solve runs as though it were this far into the future.
    /// The measured boundary between hit and clean sat under half a second. Costs uptime. Clamped to [0, 5].
    /// </summary>
    public float AutoDodgeClearanceLead { get; set; } = 1f;

    /// <summary>
    /// How far a dodge may land from the nearest safe spot, in yalms, so characters standing together do not all walk
    /// to the same cell (<see cref="LandingSpread"/>). Only spots the dodge already accepts. Clamped to [0, 5]; 0 is off.
    /// </summary>
    public float DodgeLandingSpread { get; set; } = 2f;

    /// <summary>
    /// Which side of the target to stand on when the dodge has a free choice. Only a tiebreak, never against safety.
    /// </summary>
    public Positional DesiredPositional { get; set; } = Positional.Any;

    /// <summary>
    /// How far inside the requested arc to stand, in degrees off its nearest border, so a switch between flank and
    /// rear is a short turn. 0 is BossmodReborn's behaviour.
    /// </summary>
    public float PositionalArcMarginDeg { get; set; } = 15f;

    /// <summary>
    /// Turn the character away from gazes automatically. Separate from auto-move: a gaze is answered by a facing,
    /// not a position.
    /// </summary>
    public bool AutoFaceGazes { get; set; }

    /// <summary>Route auto-move through a loaded navmesh plugin's follower instead of the raw walk override.</summary>
    public bool UseNavmesh { get; set; } = true;

    public NavmeshChoice Navmesh { get; set; } = NavmeshChoice.Auto;

    /// <summary>Leave other players and pets out of recordings; your own character and party are kept.</summary>
    public bool RecordExcludeOtherPlayers { get; set; } = true;

    /// <summary>
    /// The healers' range band in a boss fight, in yalms from the target's hitbox edge: they move for range only when
    /// outside [Min, Max], then walk to Preferred. Out of a boss fight the backline keeps no band.
    /// </summary>
    public float HealerBandMin { get; set; } = 1f;

    /// <inheritdoc cref="HealerBandMin"/>
    public float HealerBandPreferred { get; set; } = 8f;

    /// <inheritdoc cref="HealerBandMin"/>
    public float HealerBandMax { get; set; } = 12f;

    /// <summary>The casters' range band in a boss fight (<see cref="HealerBandMin"/>).</summary>
    public float CasterBandMin { get; set; } = 5f;

    /// <inheritdoc cref="CasterBandMin"/>
    public float CasterBandPreferred { get; set; } = 12f;

    /// <inheritdoc cref="CasterBandMin"/>
    public float CasterBandMax { get; set; } = 18f;

    /// <summary>The physical ranged's band in a boss fight (<see cref="HealerBandMin"/>).</summary>
    public float PhysRangedBandMin { get; set; } = 1f;

    /// <inheritdoc cref="PhysRangedBandMin"/>
    public float PhysRangedBandPreferred { get; set; } = 12f;

    /// <inheritdoc cref="PhysRangedBandMin"/>
    public float PhysRangedBandMax { get; set; } = 20f;

    /// <summary>The melee band, for tanks and melee, in yalms from the hitbox edge. No floor: melee stand on the boss.</summary>
    public float MeleeBandPreferred { get; set; } = 1.5f;

    /// <inheritdoc cref="MeleeBandPreferred"/>
    public float MeleeBandMax { get; set; } = 3f;

    /// <summary>The walk back to uptime goes to your own target before the module's boss, for rotation plugins that
    /// retarget onto adds. Priority and forced targets still come first; a forbidden target is never followed.</summary>
    public bool UptimeFollowsOwnTarget { get; set; } = true;

    /// <summary>The main window was last left in its compact state, so the next open returns to it.</summary>
    public bool MiniWindowActive { get; set; }

    /// <summary>Delete recordings older than this many days, at load and after each recording ends. Zero keeps them forever.</summary>
    public int ReplayKeepDays { get; set; }

    /// <summary>Keep the recordings folder under this many megabytes, deleting the oldest first. Zero: no cap.</summary>
    public int ReplayMaxTotalMB { get; set; }

    /// <summary>Delete recordings made before the recorder's current <see cref="ReplayRecorder.Revision"/>.</summary>
    public bool ReplayPurgeObsolete { get; set; }

    /// <summary>Saved dodge presets. The built-in Default is not stored here — it is always available.</summary>
    public List<DodgePreset> Presets { get; set; } = [];

    /// <summary>Which preset the live settings came from; see <see cref="DodgePresets"/>.</summary>
    public string ActivePreset { get; set; } = DodgePresets.DefaultName;

    public void Save() => Service.PluginInterface.SavePluginConfig(this);
}

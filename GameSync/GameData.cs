using System;
using System.Collections.Generic;
using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.System.Framework;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;

namespace Minerva.GameSync;

/// <summary>
/// Bridge to values Dalamud's managed services do not surface, read via FFXIVClientStructs. Persistent per-frame
/// state only; transient events go through packet hooks in <see cref="WorldStateGameSync"/>.
/// </summary>
internal static unsafe class GameData
{
    /// <summary>Deep dungeons (ContentType 21) have walls but no ledges: the floor probe catches nothing there and
    /// can hold the dodge still in a cone (Nerve Gas).</summary>
    public static bool IsDeepDungeon(ushort cfcId)
    {
        if (cfcId == 0)
            return false;
        if (deepDungeonByCfc.TryGetValue(cfcId, out var known))
            return known;
        var sheet = Service.DataManager.GetExcelSheet<Lumina.Excel.Sheets.ContentFinderCondition>();
        var deep = sheet != null && sheet.TryGetRow(cfcId, out var row) && row.ContentType.RowId == 21;
        deepDungeonByCfc[cfcId] = deep;
        return deep;
    }

    private static readonly Dictionary<ushort, bool> deepDungeonByCfc = [];

    /// <summary>
    /// A solo duty: the ContentFinderCondition links a quest battle (link type 5), or the game files it under
    /// "Quest Battles" (ContentType 7), which link type 5 alone misses (Messenger of the Winds, CFC 646).
    /// </summary>
    public static bool IsSoloDuty(ushort cfcId)
    {
        if (cfcId == 0)
            return false;
        if (soloDutyByCfc.TryGetValue(cfcId, out var known))
            return known;
        var sheet = Service.DataManager.GetExcelSheet<Lumina.Excel.Sheets.ContentFinderCondition>();
        var solo = sheet != null && sheet.TryGetRow(cfcId, out var row) && (row.ContentLinkType == 5 || row.ContentType.RowId == 7);
        soloDutyByCfc[cfcId] = solo;
        return solo;
    }

    private static readonly Dictionary<ushort, bool> soloDutyByCfc = [];

    /// <summary>Seconds until <paramref name="action"/> is off cooldown (ClientState.RecastQuery).</summary>
    public static float RecastRemaining(ActionID action)
    {
        var am = ActionManager.Instance();
        if (am == null || action.ID == 0)
            return 0f;
        var type = (FFXIVClientStructs.FFXIV.Client.Game.ActionType)action.Type;
        return MathF.Max(0f, am->GetRecastTime(type, action.ID) - am->GetRecastTimeElapsed(type, action.ID));
    }

    /// <summary>
    /// A cutscene, a zone change, or an event the character is busy with. A quest battle's walk waits these out: the
    /// game ignores movement in most of them, and walking cancels the interaction in the rest.
    /// </summary>
    public static bool Occupied()
    {
        var c = Service.Condition;
        return c[Dalamud.Game.ClientState.Conditions.ConditionFlag.OccupiedInCutSceneEvent]
            || c[Dalamud.Game.ClientState.Conditions.ConditionFlag.WatchingCutscene]
            || c[Dalamud.Game.ClientState.Conditions.ConditionFlag.WatchingCutscene78]
            || c[Dalamud.Game.ClientState.Conditions.ConditionFlag.BetweenAreas]
            || c[Dalamud.Game.ClientState.Conditions.ConditionFlag.BetweenAreas51]
            || c[Dalamud.Game.ClientState.Conditions.ConditionFlag.OccupiedInEvent]
            || c[Dalamud.Game.ClientState.Conditions.ConditionFlag.OccupiedInQuestEvent];
    }

    private static readonly Dictionary<uint, bool> bossByBase = [];

    /// <summary>
    /// Does the game's own sheet call this enemy a boss? BNpcBase.Rank is 2 or 6 for nearly every dungeon, trial and
    /// deep dungeon boss; 0 is trash and props, 3 is trash the game merely marks. Bosses ranked otherwise (1 in the
    /// Occult Crescent) are left to the HP rule (<see cref="EncounterTrigger"/>).
    /// </summary>
    public static bool IsFlaggedBoss(uint baseId)
    {
        if (baseId == 0)
            return false;
        if (bossByBase.TryGetValue(baseId, out var known))
            return known;
        var sheet = Service.DataManager.GetExcelSheet<Lumina.Excel.Sheets.BNpcBase>();
        var boss = sheet != null && sheet.TryGetRow(baseId, out var row) && row.Rank is 2 or 6;
        bossByBase[baseId] = boss;
        return boss;
    }

    /// <summary>Content Finder Condition id of the current duty (0 in the open world).</summary>
    public static ushort CurrentContentFinderConditionId()
    {
        var gm = GameMain.Instance();
        return gm != null ? gm->CurrentContentFinderConditionId : (ushort)0;
    }

    /// <summary>
    /// Quest id to ContentFinderCondition id of the solo duty that quest runs: a link type 5 row's Content is a
    /// QuestBattle, which names the quest. Empty if the sheets cannot be read.
    /// </summary>
    public static Dictionary<uint, uint> QuestBattleDuties()
    {
        var map = new Dictionary<uint, uint>();
        try
        {
            var cfcs = Service.DataManager.GetExcelSheet<Lumina.Excel.Sheets.ContentFinderCondition>();
            var battles = Service.DataManager.GetExcelSheet<Lumina.Excel.Sheets.QuestBattle>();
            if (cfcs == null || battles == null)
                return map;
            foreach (var cfc in cfcs)
            {
                if (cfc.ContentLinkType != 5)
                    continue;
                var qb = battles.GetRowOrDefault(cfc.Content.RowId);
                if (qb is { } battle && battle.Quest.RowId != 0)
                    map.TryAdd(battle.Quest.RowId, cfc.RowId);
            }
        }
        catch (Exception ex)
        {
            Service.Log.Warning(ex, "Minerva: could not read quest battle duties from game data; quest modules will not activate.");
        }
        return map;
    }

    /// <summary>
    /// Switch auto-attack off: while it is on, the character re-faces its target every frame. The rotation's next
    /// action turns it back on.
    /// </summary>
    public static void StopAutoAttack()
    {
        var ui = UIState.Instance();
        if (ui == null)
            return;
        ref var aa = ref ui->WeaponState.AutoAttackState;
        if (aa.IsAutoAttacking)
            aa.Set(false);
    }

    /// <summary>Interrupt the character's own cast: movement written below the input layer does not cancel one.</summary>
    public static void CancelCast()
    {
        var ui = UIState.Instance();
        if (ui != null)
            ui->Hotbar.CancelCast();
    }

    /// <summary>Shield as a percentage (0-100+) of max HP; 0 if none.</summary>
    public static byte ShieldPercent(nint characterAddress)
        => characterAddress != 0 ? ((Character*)characterAddress)->ShieldValue : (byte)0;

    /// <summary>The object's event state (used by some mechanics to gate on a boss's phase/prop state).</summary>
    public static byte EventState(nint objectAddress)
        => objectAddress != 0 ? ((GameObject*)objectAddress)->EventState : (byte)0;

    /// <summary>The object's render flags (0 = fully visible; non-zero hides/desaturates — used to detect (in)active props).</summary>
    public static int RenderFlags(nint objectAddress)
        => objectAddress != 0 ? (int)((GameObject*)objectAddress)->RenderFlags : 0;

    /// <summary>
    /// Whether the game's own target classification calls this object an enemy. More reliable than the
    /// <c>Hostile</c> status flag, which reads false out of combat. An untargetable helper is not an enemy here, so
    /// callers special-case <see cref="ActorType.Helper"/>.
    /// </summary>
    public static bool IsClassifiedEnemy(nint objectAddress)
        => objectAddress != 0 && ActionManager.ClassifyTarget((Character*)objectAddress) == ActionManager.TargetCategory.Enemy;

    /// <summary>
    /// The character's model state and both animation-state bytes, read from its timeline. The model-state packet
    /// does not carry the animation bytes, and ported modules key on them (Tiamat's Clone's walking heads).
    /// </summary>
    public static ActorModelState ModelState(nint characterAddress)
    {
        if (characterAddress == 0)
            return default;
        var chr = (Character*)characterAddress;
        return new ActorModelState(chr->Timeline.ModelState, chr->Timeline.AnimationState[0], chr->Timeline.AnimationState[1]);
    }

    /// <summary>
    /// True if the actor has a live cast-info block. Dalamud's cast getters dereference it without a null check and
    /// throw for any BattleChara not casting, so callers gate on this.
    /// </summary>
    public static bool HasCastInfo(nint characterAddress)
        => characterAddress != 0 && ((BattleChara*)characterAddress)->GetCastInfo() != null;

    /// <summary>
    /// True if the actor has a live status manager. Dalamud's <c>StatusList</c> throws on <c>.Length</c> when it is
    /// null, as it is for some special BattleChara objects.
    /// </summary>
    public static bool HasStatusManager(nint characterAddress)
        => characterAddress != 0 && ((BattleChara*)characterAddress)->GetStatusManager() != null;

    /// <summary>Ground-target location of an in-progress area-targeted cast. False if the actor is not casting.</summary>
    public static bool TryCastLocation(nint characterAddress, out Vector3 location)
    {
        location = default;
        if (characterAddress == 0)
            return false;
        var ci = ((BattleChara*)characterAddress)->GetCastInfo();
        if (ci == null)
            return false;
        location = ci->TargetLocation;
        return true;
    }

    /// <summary>
    /// An actor's Occult Crescent Knowledge Level and elemental affinity. False outside Occult Crescent, where the
    /// game does not attach the block.
    /// </summary>
    public static bool TryForayInfo(nint characterAddress, out byte level, out byte element)
    {
        level = 0;
        element = 0;
        if (characterAddress == 0)
            return false;
        var info = ((BattleChara*)characterAddress)->GetForayInfo();
        if (info == null)
            return false;
        level = info->Level;
        element = info->Element;
        return true;
    }

    /// <summary>
    /// The direction an in-progress cast is aimed, fixed when the cast begins. Not the caster's facing, which goes on
    /// changing and may never have matched (Necrophobia's Dark Current lines). False when the actor is not casting.
    /// </summary>
    public static bool TryCastRotation(nint characterAddress, out float rotation)
    {
        rotation = default;
        if (characterAddress == 0)
            return false;
        var chr = (BattleChara*)characterAddress;
        if (chr->GetCastInfo() == null)
            return false;
        rotation = chr->CastRotation;
        return true;
    }

    /// <summary>
    /// Local player's world position and facing (radians, 0 = south). False before the player object exists. Read
    /// fresh rather than from WorldState because the movement hook can fire off-frame.
    /// </summary>
    public static bool TryLocalPlayerPose(out Vector3 position, out float rotation)
    {
        position = default;
        rotation = 0f;
        var mgr = GameObjectManager.Instance();
        var player = mgr != null ? mgr->Objects.IndexSorted[0].Value : null;
        if (player == null)
            return false;
        position = player->Position;
        rotation = player->Rotation;
        return true;
    }


    /// <summary>
    /// Turn the character to face <paramref name="directionRad"/> through the game's own auto-face routine. A
    /// rotation written directly is interpolated back by the game.
    /// </summary>
    public static bool TryFace(float directionRad)
    {
        var mgr = GameObjectManager.Instance();
        var obj = mgr != null ? mgr->Objects.IndexSorted[0].Value : null;
        if (obj == null)
            return false;

        var am = FFXIVClientStructs.FFXIV.Client.Game.ActionManager.Instance();
        if (am == null)
            return false;

        var (sin, cos) = MathF.SinCos(directionRad);
        var pos = obj->Position;
        var target = new Vector3(pos.X + sin, pos.Y, pos.Z + cos);

        // With "Automatically face target when using an action" switched off the routine does nothing (Eye to Eye):
        // turn the option on for the one call and put it back, as BossmodReborn does.
        var fwk = Framework.Instance();
        var option = fwk != null ? fwk->SystemConfig.GetConfigOption((uint)ConfigOption.AutoFaceTargetOnAction) : null;
        var wasOn = option != null ? option->Value.UInt : 0u;
        if (option != null)
            option->Value.UInt = 1u;
        am->AutoFaceTargetPosition(&target);
        if (option != null)
            option->Value.UInt = wasOn;
        // The routine only sets the facing; the game keeps interpolating toward its own desired rotation and turns
        // the character back next frame, unless the desire is rewritten.
        var pm = (PlayerMove*)obj;
        pm->Move.Interpolation.DesiredRotation = directionRad;
        return true;
    }

    /// <summary>The Occult Crescent critical encounter being fought, or null. The name is the dynamic event's, not the boss's.</summary>
    public static string? ActiveCriticalEncounter()
    {
        var director = PublicContentOccultCrescent.GetInstance();
        if (director == null)
            return null;

        foreach (var ev in director->DynamicEventContainer.Events)
        {
            // Register is the join window and Warmup is the seal; only Battle means it is actually running
            if (ev.State != DynamicEventState.Battle)
                continue;
            var name = ev.Name.ToString();
            if (!string.IsNullOrWhiteSpace(name))
                return name;
        }

        return null;
    }

    /// <summary>A critical encounter still open to join (Register, or Warmup until the screen fades), with its map marker.</summary>
    public readonly record struct OpenEncounter(uint Id, string Name, WPos MarkerCenter, float MarkerRadius);

    /// <summary>Fill <paramref name="into"/> with the Occult Crescent critical encounters open to join right now.</summary>
    public static void CriticalEncountersOpenToJoin(List<OpenEncounter> into)
    {
        into.Clear();
        var director = PublicContentOccultCrescent.GetInstance();
        if (director == null)
            return;

        foreach (var ev in director->DynamicEventContainer.Events)
        {
            if (ev.State is not (DynamicEventState.Register or DynamicEventState.Warmup))
                continue;
            var marker = ev.MapMarker;
            into.Add(new OpenEncounter(ev.DynamicEventId, ev.Name.ToString(), new WPos(marker.Position.X, marker.Position.Z), marker.Radius));
        }
    }

    /// <summary>
    /// Active camera's azimuth in radians, from its view matrix, for steering under the "legacy" movement scheme.
    /// False when there is no camera.
    /// </summary>
    public static bool TryCameraAzimuth(out float azimuth)
    {
        azimuth = 0f;
        var cam = CameraManager.Instance()->GetActiveCamera();
        var render = cam != null ? cam->SceneCamera.RenderCamera : null;
        if (render == null)
            return false;
        var view = render->ViewMatrix;
        azimuth = MathF.Atan2(view.M13, view.M33);
        return true;
    }

    /// <summary>How far above a candidate spot the floor probe starts: enough not to start inside a step or a ramp.</summary>
    private const float ProbeRise = 3f;

    /// <summary>How far below that a floor still counts. Past this it is a drop, not a step down.</summary>
    private const float ProbeDrop = 8f;

    /// <summary>
    /// Is there ground under this spot? A downward raycast against the zone's collision. True when collision cannot
    /// be reached, so a failure does not freeze the dodge.
    /// </summary>
    public static bool HasFloorAt(float x, float z, float y)
    {
        var origin = new Vector3(x, y + ProbeRise, z);
        var down = new Vector3(0f, -1f, 0f);
        var module = Framework.Instance() != null ? Framework.Instance()->BGCollisionModule : null;
        if (module == null)
            return true;
        return BGCollisionModule.RaycastMaterialFilter(origin, down, out _, ProbeRise + ProbeDrop);
    }

    /// <summary>How far above the feet a line of sight is drawn, at both ends: BossmodReborn's height for the same question.</summary>
    private const float SightHeight = 2f;

    /// <summary>
    /// Is there a wall between these two places? One ray through the zone's collision, two yalms above the floor at
    /// each end, so a step or a low prop does not count. False when collision cannot be reached.
    /// </summary>
    public static bool SightBlocked(Vector3 from, Vector3 to)
    {
        var module = Framework.Instance() != null ? Framework.Instance()->BGCollisionModule : null;
        if (module == null)
            return false;
        from.Y += SightHeight;
        to.Y += SightHeight;
        var offset = to - from;
        var distance = offset.Length();
        return distance > 1e-3f && BGCollisionModule.RaycastMaterialFilter(from, offset / distance, out _, distance);
    }

    /// <summary>The actor's current mount, or false when it is not a character / not mounted.</summary>
    public static unsafe bool TryMountId(nint addr, out uint mountId)
    {
        mountId = 0u;
        if (addr == nint.Zero)
            return false;
        var chr = (Character*)addr;
        mountId = chr->Mount.MountId;
        return mountId != 0u;
    }

    /// <summary>
    /// Is the whole walk from <paramref name="from"/> to <paramref name="to"/> over ground? Sampled every few yalms:
    /// a gap on the way would be walked into.
    /// </summary>
    public static bool PathHasFloor(Vector3 from, Vector3 to, float step = 4f)
    {
        var dx = to.X - from.X;
        var dz = to.Z - from.Z;
        var dist = MathF.Sqrt((dx * dx) + (dz * dz));
        var steps = Math.Clamp((int)MathF.Ceiling(dist / MathF.Max(step, 1f)), 1, 8);
        for (var i = 1; i <= steps; ++i)
        {
            var t = (float)i / steps;
            if (!HasFloorAt(from.X + (dx * t), from.Z + (dz * t), from.Y))
                return false;
        }

        return true;
    }
}

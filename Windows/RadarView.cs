using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Minerva.Automation;
using Minerva.GameSync;
using Minerva.Modules;
using Minerva.Radar;

namespace Minerva.Windows;

/// <summary>
/// The arena view (field, party, dodge marker) with the fight's readout drawn over it.
/// <see cref="ArenaOverlayWindow"/> supplies the window and the toolbar.
/// </summary>
public sealed class RadarView(ModuleManager manager, AIManager ai, Configuration config)
{
    private readonly ModuleManager manager = manager;
    private readonly AIManager ai = ai;
    private readonly Configuration config = config;
    private readonly ImGuiArena arena = new();

    /// <summary>The theme's window background at a given opacity, for the field fill and the overspill mask.</summary>
    public static Vector4 BackgroundVec(float opacity)
    {
        var bg = ImGui.ColorConvertU32ToFloat4(ImGui.GetColorU32(ImGuiCol.WindowBg));
        bg.W = Math.Clamp(opacity, 0f, 1f);
        return bg;
    }

    public static uint BackgroundColor(float opacity) => ImGui.ColorConvertFloat4ToU32(BackgroundVec(opacity));

    public bool HasEncounter => this.manager.ActiveModule != null;

    /// <param name="reserveBottom">Height to leave under the field for the caller's own row.</param>
    public void Draw(float reserveBottom = 0f)
    {
        var module = this.manager.ActiveModule;
        if (module == null)
        {
            ImGui.TextUnformatted("No active encounter.");
            ImGui.TextDisabled($"{this.manager.RegisteredCount} module(s) registered. Waiting for a known boss.");
            return;
        }

        var pc = this.manager.LocalPlayer();
        var pcSlot = pc != null ? module.Raid.ViewerSlot(pc.InstanceID) : 0;

        var canvasTopLeft = ImGui.GetCursorScreenPos();
        var avail = ImGui.GetContentRegionAvail();
        var side = MathF.Min(avail.X, avail.Y - reserveBottom);
        if (side < 32f)
            return;
        var canvasSize = new Vector2(side, side);
        ImGui.InvisibleButton("##canvas", canvasSize); // reserve the region

        this.arena.Center = module.Center;
        this.arena.Bounds = module.Bounds;
        this.arena.ClipZones = this.config.ClipToArena;
        // Camera-align: a world direction θ is at the top when Rotation = θ - π, and the camera's forward is
        // azimuth + π, so Rotation is the azimuth.
        this.arena.Rotation = this.config.RadarHeading == RadarHeading.CameraAlign && GameData.TryCameraAzimuth(out var azimuth)
            ? azimuth
            : 0f;
        this.arena.Begin(canvasTopLeft, canvasSize);

        module.Arena = this.arena;

        module.DrawArena(pcSlot, pc ?? module.PrimaryActor);

        // mask everything past the boundary, then draw the border again over the mask
        if (this.config.ClipToArena)
        {
            this.arena.ClipOutsideArena(BackgroundColor(this.config.RadarOpacity));
            this.arena.DrawBoundary();
        }

        this.arena.DrawCompass();

        if (this.config.ShowPartyMembers)
            this.DrawParty(module, pc);

        var noSafeSpot = false;
        if (pc != null)
        {
            this.arena.ActorMarker(pc.Position, pc.Rotation, pc.HitboxRadius, Colors.PC);
            noSafeSpot = this.DrawDodge(pc);
        }

        this.arena.End();

        this.DrawHud(module, pc, pcSlot, canvasTopLeft, canvasSize, noSafeSpot);
    }

    /// <summary>The readout, over the field rather than above it: a line of text on the arena costs no height.</summary>
    private void DrawHud(ModuleBase module, Actor? pc, int pcSlot, Vector2 topLeft, Vector2 size, bool noSafeSpot)
    {
        var dl = ImGui.GetWindowDrawList();
        var pad = new Vector2(8f, 6f);
        var line = ImGui.GetTextLineHeightWithSpacing();

        // top-left: who, and where in the fight
        var name = this.manager.ActiveModuleInfo is { } info ? ModulesTab.BossName(info) : module.GetType().Name;
        UiKit.Shadowed(dl, topLeft + pad, UiKit.U32(AegisTheme.Travertine), name.ToUpperInvariant());

        var sm = module.StateMachine;
        var where = sm.ActivePhaseIndex >= 0 ? $"Phase {sm.ActivePhaseIndex + 1}" : "Pre-pull";
        if (sm.ActiveState is { } state)
            where += $" · {state.Name}";
        UiKit.Shadowed(dl, topLeft + pad + new Vector2(0f, line), UiKit.U32(AegisTheme.TravertineDim), where);

        // top-right: the countdown to the end of the current state, from the module's declared durations. An hour or
        // more is TrivialPhase's placeholder, not a timer.
        if (sm.ActiveState is { Duration: > 0f and < 3600f } current)
        {
            var remaining = current.Duration - (module.World.CurrentTime - sm.LastTransition).TotalSeconds;
            if (remaining >= 0d)
            {
                var text = remaining.ToString("0.0", CultureInfo.InvariantCulture);
                ImGui.SetWindowFontScale(1.8f);
                var width = ImGui.CalcTextSize(text).X;
                var color = remaining < 2d ? UiKit.Red : AegisTheme.BronzeBright;
                UiKit.Shadowed(dl, new Vector2(topLeft.X + size.X - pad.X - width, topLeft.Y + pad.Y - 2f), UiKit.U32(color), text);
                ImGui.SetWindowFontScale(1f);
            }
        }

        // bottom-left: the hints, then the auto-move readout
        var lines = new List<(string Text, Vector4 Color)>();
        var global = new ModuleComponent.GlobalHints();
        module.AddGlobalHints(pc, global);
        foreach (var h in global)
            lines.Add((h, UiKit.Yellow));

        if (pc != null)
        {
            var hints = new ModuleComponent.TextHints();
            module.AddHints(pcSlot, pc, hints);
            foreach (var (text, risk) in hints)
                lines.Add((text, risk ? UiKit.Red : UiKit.Grey));
        }

        if (noSafeSpot)
            lines.Add(("No safe spot!", UiKit.Red));

        // why steering may not be happening
        if (this.config.AutoDodgeEnabled && this.ai.Movement is MovementController mc)
        {
            var backend = mc.NavmeshBackend ?? "direct";
            if (mc.Steering)
                lines.Add(($"Auto-move: steering to safe spot ({backend})", UiKit.Green));
            else if (!mc.UsingNavmesh && !mc.HookInstalled)
                lines.Add(("Auto-move: no navmesh and movement hook NOT installed (signature outdated) — check /xllog", UiKit.Red));
            else if (this.ai.HasSolution && this.ai.Current.NeedToMove && !this.ai.Current.Found)
                lines.Add(("Auto-move: in danger but no safe spot found", UiKit.Amber));
            else
                lines.Add(($"Auto-move: idle ({backend}, no imminent danger)", AegisTheme.TravertineDim));
        }

        var y = topLeft.Y + size.Y - pad.Y - (line * lines.Count);
        foreach (var (text, color) in lines)
        {
            UiKit.Shadowed(dl, new Vector2(topLeft.X + pad.X, y), UiKit.U32(color), text);
            y += line;
        }
    }

    /// <summary>The rest of the party, drawn before the local player so that marker stays on top in a stack.</summary>
    private void DrawParty(ModuleBase module, Actor? self)
    {
        var party = module.Raid;
        for (var slot = 0; slot < PartyState.MaxSlots; ++slot)
        {
            var member = party[slot];
            if (member == null || member.IsDeadOrDestroyed || member == self)
                continue;

            var color = this.config.PartyColorBy switch
            {
                PartyColoring.Role => Colors.ForRole(member.Role),
                // Light parties are the game's own split: the first four slots and the last four.
                PartyColoring.Group => Colors.ForGroup(slot < PartyState.MaxSlots / 2 ? 0 : 1),
                _ => Colors.Player,
            };
            this.arena.ActorMarker(member.Position, member.Rotation, MathF.Max(member.HitboxRadius, 0.5f), color);
        }
    }

    // Marks the safe spot. Returns true when the player must move and there is nowhere to go.
    private bool DrawDodge(Actor pc)
    {
        if (!this.config.AutoDodgeGuidance || !this.ai.HasSolution)
            return false;
        var s = this.ai.Current;
        if (!s.NeedToMove)
            return false;

        if (!s.Found)
            return true;

        this.arena.AddLine(pc.Position, s.Target, Colors.Safe, 3f);
        this.arena.AddCircleFilled(s.Target, 0.8f, Colors.Safe);
        this.arena.AddCircle(s.Target, 0.8f, Colors.PC, 2f);
        return false;
    }
}

using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using Minerva.Automation;
using Minerva.Modules;

namespace Minerva.Windows;

/// <summary>
/// The arena on its own, with a strip of the toggles flipped mid-fight under it. The title bar stays: without it
/// the window could not be moved or resized.
/// </summary>
public sealed class ArenaOverlayWindow : Window, IDisposable
{
    private readonly Plugin plugin;
    private readonly AIManager ai;
    private readonly RadarView view;
    private readonly Configuration config;

    public ArenaOverlayWindow(Plugin plugin, ModuleManager manager, AIManager ai, Configuration config)
        : base("Minerva###MinervaArena")
    {
        this.plugin = plugin;
        this.ai = ai;
        this.config = config;
        this.view = new RadarView(manager, ai, config);
        this.SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(330, 340),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };
        this.Size = new Vector2(400, 460);
        this.SizeCondition = ImGuiCond.FirstUseEver;
    }

    private (int Colors, int Vars) theme;

    /// <summary>The window fill is pushed after the theme so the configured opacity wins; the title bar keeps the theme's colour.</summary>
    public override void PreDraw()
    {
        this.theme = AegisTheme.Push();
        ImGui.PushStyleColor(ImGuiCol.WindowBg, RadarView.BackgroundVec(this.config.RadarOpacity));
    }

    public override void PostDraw()
    {
        ImGui.PopStyleColor();
        AegisTheme.Pop(this.theme);
    }

    /// <summary>Close when the encounter ends: only the view knows when it has nothing left to draw.</summary>
    public override void Update()
    {
        if (this.IsOpen && this.config.AutoHideRadar && !this.view.HasEncounter)
            this.IsOpen = false;
    }

    public override void Draw()
    {
        var toolbar = ImGui.GetFrameHeight() + ImGui.GetStyle().ItemSpacing.Y + 2f;
        this.view.Draw(toolbar);
        this.DrawToolbar();
    }

    /// <summary>Every on/off you would flip during a pull, as one strip. Settings you tune live in the main window.</summary>
    private void DrawToolbar()
    {
        var cfg = this.config;
        var changed = false;
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(7f, 2f));

        if (UiKit.Toggle("AI", cfg.AutoDodgeEnabled)) { cfg.AutoDodgeEnabled = !cfg.AutoDodgeEnabled; changed = true; }
        UiKit.Tip("Auto-move to the safe spot");
        ImGui.SameLine(0f, 4f);
        if (UiKit.Toggle("Guide", cfg.AutoDodgeGuidance)) { cfg.AutoDodgeGuidance = !cfg.AutoDodgeGuidance; changed = true; }
        UiKit.Tip("Draw the safe spot");
        ImGui.SameLine(0f, 4f);
        if (UiKit.Toggle("Trash", cfg.AutoHintsForTrash)) { cfg.AutoHintsForTrash = !cfg.AutoHintsForTrash; changed = true; }
        UiKit.Tip("Also dodge unscripted content — trash, open world");
        ImGui.SameLine(0f, 4f);
        if (UiKit.Toggle("Face", cfg.AutoFaceGazes)) { cfg.AutoFaceGazes = !cfg.AutoFaceGazes; changed = true; }
        UiKit.Tip("Auto-face away from gazes");
        ImGui.SameLine(0f, 4f);
        if (UiKit.Toggle("Clip", cfg.ClipToArena)) { cfg.ClipToArena = !cfg.ClipToArena; changed = true; }
        UiKit.Tip("Confine AOEs to the arena");

        var recording = this.plugin.IsRecording;
        ImGui.SameLine(0f, 4f);
        if (UiKit.Toggle(recording ? "● REC" : "REC", recording, UiKit.Alpha(UiKit.Red, 0.18f), UiKit.Alpha(UiKit.Red, 0.7f)))
            this.plugin.ToggleRecording(showRecord: false);
        UiKit.Tip(recording ? "Stop & analyze" : "Start recording");

        var backend = this.ai.Movement is MovementController mc ? mc.NavmeshBackend ?? "direct" : "direct";
        ImGui.SameLine();
        ImGui.SetCursorPosX(MathF.Max(ImGui.GetCursorPosX(), ImGui.GetWindowContentRegionMax().X - UiKit.PillWidth(backend)));
        UiKit.Pill(backend, AegisTheme.Rule, AegisTheme.TravertineDim);

        ImGui.PopStyleVar();
        if (changed)
            cfg.Save();
    }

    public void Dispose()
    {
    }
}

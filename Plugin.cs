using System;
using System.Diagnostics;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Minerva.Automation;
using Minerva.GameSync;
using Minerva.Modules;
using Minerva.Replay;
using Minerva.Windows;

namespace Minerva;

public sealed class Plugin : IDalamudPlugin
{
    private const string CommandName = "/minerva";
    private const string CommandAlias = "/mine";

    public Configuration Config { get; }
    public WorldState World { get; }

    private readonly WorldStateGameSync sync;
    private readonly ModuleManager modules;
    private readonly MovementController movement;
    private readonly AIManager ai;
    private readonly ReplayService replay;
    private readonly MinervaIpc ipc;
    private readonly Automation.DaedalusRosterIPC roster;
    private ModuleBase? lastModule; // tracks the active-module transition for auto-show/hide of the radar
    private readonly WindowSystem windowSystem = new("Minerva");
    private readonly MainWindow mainWindow;
    private readonly MiniWindow miniWindow;
    private readonly WorldStateDebugWindow debugWindow;

    /// <summary>Named dodge-behaviour presets; also the slot another plugin can claim.</summary>
    public DodgePresets Presets { get; }
    private readonly DebugRadarWindow sandboxWindow;
    private readonly ArenaOverlayWindow arenaWindow;
    private readonly EncounterSettingsWindow encounterSettingsWindow;
    private readonly EncounterConfigStore encounterConfig;
    private readonly DtrStatus dtr;
    private readonly DockLayoutShare dockLayout;
    private readonly EdgeDockWindow dock;

    public Plugin(IDalamudPluginInterface pluginInterface)
    {
        pluginInterface.Create<Service>();

        this.Config = Service.PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();

        this.World = new WorldState((ulong)Stopwatch.Frequency, "unknown");
        this.sync = new WorldStateGameSync(this.World);
        this.modules = new ModuleManager(this.World);
        this.movement = new MovementController(this.Config);
        // Not a field initializer: those run before Create<Service>(), when Service.PluginInterface is still null.
        this.roster = new Automation.DaedalusRosterIPC();
        // one pathfinder for quest battle walks and for the AI's walks round walls (MeshWalk)
        var mesh = new QuestNavigation(() => this.Config.Navmesh);
        this.ai = new AIManager(this.World, this.modules, this.Config, this.movement, new Minerva.Generation.LuminaShapeResolver(), mesh);
        this.ai.Roster = this.roster;
        this.replay = new ReplayService(this.World, this.modules, this.Config);
        this.Presets = new DodgePresets(this.Config);
        this.ipc = new MinervaIpc(Service.PluginInterface, this.ai, this.modules, this.Presets);

        // Config nodes live in this assembly; the root must know them before any module is constructed.
        ConfigRoot.Instance.Discover(typeof(Plugin).Assembly);
        this.encounterConfig = new EncounterConfigStore(ConfigRoot.Instance, Service.PluginInterface.ConfigDirectory.FullName);

        this.mainWindow = new MainWindow(this, this.modules, this.ai, this.replay);
        this.miniWindow = new MiniWindow(this, this.modules, this.ai, this.replay);
        this.debugWindow = new WorldStateDebugWindow(this.World);
        this.sandboxWindow = new DebugRadarWindow();
        this.arenaWindow = new ArenaOverlayWindow(this, this.modules, this.ai, this.Config);
        this.encounterSettingsWindow = new EncounterSettingsWindow(ConfigRoot.Instance);
        this.windowSystem.AddWindow(this.mainWindow);
        this.windowSystem.AddWindow(this.miniWindow);
        this.windowSystem.AddWindow(this.debugWindow);
        this.windowSystem.AddWindow(this.sandboxWindow);
        this.windowSystem.AddWindow(this.arenaWindow);
        this.windowSystem.AddWindow(this.encounterSettingsWindow);

        // The layout is shared with Daedalus's and Charon's tabs; on the same spot the order is Daedalus 10, Charon 20,
        // Minerva 30.
        if (this.Config.MigrateEdgeDock())
            this.Config.Save();
        this.dockLayout = new DockLayoutShare(Service.PluginInterface, "Minerva", order: 30);
        this.dock = new EdgeDockWindow(
        [
            new EdgeDockWindow.Tab("radar", "Radar", () => this.Config.RadarEnabled, () => this.arenaWindow.Draw(), new System.Numerics.Vector2(400f, 460f),
                () =>
                {
                    var theme = AegisTheme.Push();
                    Dalamud.Bindings.ImGui.ImGui.PushStyleColor(Dalamud.Bindings.ImGui.ImGuiCol.WindowBg, RadarView.BackgroundVec(this.Config.RadarOpacity));
                    return new ThemeScope(theme, 1);
                }),
            new EdgeDockWindow.Tab("main", "Minerva", () => true, () => this.mainWindow.Draw(), new System.Numerics.Vector2(700f, 520f),
                () => new ThemeScope(AegisTheme.Push())),
        ],
        id => id == "radar" ? (this.Config.RadarDockEdge, this.Config.RadarDockAlong) : (this.Config.MainDockEdge, this.Config.MainDockAlong),
        (id, edge, along) =>
        {
            if (id == "radar")
                (this.Config.RadarDockEdge, this.Config.RadarDockAlong) = (edge, along);
            else
                (this.Config.MainDockEdge, this.Config.MainDockAlong) = (edge, along);
            this.Config.Save();
        },
        this.dockLayout);
        this.windowSystem.AddWindow(this.dock);

        Service.CommandManager.AddHandler(CommandName, new CommandInfo(this.OnCommand)
        {
            HelpMessage = "Minerva settings. Also: radar, modules, record, strats, debug, sandbox, face <dir>.",
        });
        Service.CommandManager.AddHandler(CommandAlias, new CommandInfo(this.OnCommand)
        {
            HelpMessage = "Shortcut for /minerva.",
        });

        this.dtr = new DtrStatus(this.modules, this.replay, this.Config, this.OpenMain);

        Service.Framework.Update += this.OnUpdate;
        Service.PluginInterface.UiBuilder.Draw += this.DrawUi;
        Service.PluginInterface.UiBuilder.OpenMainUi += this.OpenMain;
        Service.PluginInterface.UiBuilder.OpenConfigUi += this.OpenMain;

        ModuleBase.ErrorSink = static msg => Service.Log.Warning($"[ModuleError] {msg}");

        // quest battle scripts: the mesh to walk a solo duty with, a log, and the game's condition flags they wait on
        Minerva.QuestBattle.QuestBattle.Navigation = mesh;
        Minerva.QuestBattle.QuestBattle.LogSink = static msg => Service.Log.Information($"Minerva: {msg}");
        Service.Condition.ConditionChange += this.OnConditionChange;
        ClientState.RecastQuery = GameData.RecastRemaining;
        Sight.Blocked = GameData.SightBlocked;
        Sight.Log = static msg => Service.Log.Information(msg);

        Service.Log.Information("Minerva loaded.");
    }

    private void DrawUi()
    {
        // the edge tabs are up whenever they are switched on and one applies; the windows they stand for need not be
        this.dock.IsOpen = this.Config.EdgeDockEnabled && Service.ClientState.IsLoggedIn && this.dock.AnyTab();
        var started = Stopwatch.GetTimestamp();
        this.windowSystem.Draw();
        if (this.modules.ActiveModule != null)
            this.frameCost.AddDraw(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }

    // What each tick costs while a fight is up, logged when it ends (see FrameCost).
    private readonly FrameCost frameCost = new();
    private TimeSpan lastGcPause;
    private int lastGen0;
    private int lastGen1;
    private int lastGen2;

    private void OnUpdate(IFramework framework)
    {
        try
        {
            var started = Stopwatch.GetTimestamp();
            // The collector's figures since the last tick began: the span the frame just measured covers.
            var gcPause = GC.GetTotalPauseDuration();
            var (gen0, gen1, gen2) = (GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2));
            var gcPauseMs = (gcPause - this.lastGcPause).TotalMilliseconds;
            var (d0, d1, d2) = (gen0 - this.lastGen0, gen1 - this.lastGen1, gen2 - this.lastGen2);
            (this.lastGcPause, this.lastGen0, this.lastGen1, this.lastGen2) = (gcPause, gen0, gen1, gen2);
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            this.sync.Update(framework.UpdateDelta);
            this.CheckHooks(framework.UpdateDelta);
            started = this.Timed(FrameCost.Stage.Sync, started);
            this.modules.Update();
            started = this.Timed(FrameCost.Stage.Modules, started);
            this.ai.Update();
            started = this.Timed(FrameCost.Stage.Dodge, started);
            this.ipc.Update();
            this.roster.Update(DateTime.Now);
            var recordingResult = this.replay.UpdateRecording(framework.UpdateDelta);
            if (recordingResult != null)
            {
                // Chat only: opening the window would put it over the game in the middle of a pull.
                Service.ChatGui.Print("[Minerva] " + recordingResult);
            }
            this.replay.UpdatePlayback(framework.UpdateDelta);
            this.SyncRadarVisibility();
            this.dtr.Update();
            this.encounterConfig.Flush();
            this.Timed(FrameCost.Stage.Rest, started);
            if (this.modules.ActiveModule != null)
            {
                this.frameCost.EndTick(framework.UpdateDelta.TotalSeconds, gcPauseMs, d0, d1, d2, (GC.GetAllocatedBytesForCurrentThread() - allocated) / 1024d);
                // into the op stream, so a recording carries them (PERF lines)
                if (this.frameCost.LastDrop is { } drop)
                    this.World.Execute(new OpFramePerf(drop));
                if (this.frameCost.LastWindow is { } window)
                    this.World.Execute(new OpFramePerf(window));
            }
            else
            {
                this.frameCost.DiscardTick();
                if (this.frameCost.Summarise() is { } cost)
                    Service.Log.Information(cost);
            }
        }
        catch (Exception ex)
        {
            Service.Log.Error(ex, "Minerva sync tick failed.");
        }
    }

    // Game-hook health per fight (WorldStateGameSync.HookReport): counted from the start of combat, said when it ends.
    private double combatSeconds;
    private bool combatHadModule;
    private bool hooksWarned;

    /// <summary>
    /// Say when a fight went by without the game hooks firing: nothing errors, but every zone that clears when its
    /// attack lands stays up.
    /// </summary>
    private void CheckHooks(TimeSpan dt)
    {
        if (this.World.Party.Player() is { InCombat: true })
        {
            if (this.combatSeconds == 0d)
                this.sync.ResetHookCounts();
            this.combatSeconds += dt.TotalSeconds;
            this.combatHadModule |= this.modules.ActiveModule != null;
            return;
        }

        if (this.combatSeconds == 0d)
            return;
        var fought = this.combatSeconds;
        var hadModule = this.combatHadModule;
        this.combatSeconds = 0d;
        this.combatHadModule = false;
        if (fought < 10d)
            return;

        var (summary, broken) = this.sync.HookReport();
        if (!broken)
        {
            if (hadModule)
                Service.Log.Information($"Minerva: game hooks over {fought:0}s of combat: {summary}.");
            return;
        }

        Service.Log.Warning($"Minerva: game hooks NOT firing over {fought:0}s of combat: {summary}. Zones that clear when their attack lands will stay up.");
        if (!this.hooksWarned)
        {
            this.hooksWarned = true;
            Service.ChatGui.Print($"[Minerva] Game hooks are not firing on this client ({summary}). Zones that clear when their attack lands will stay up. "
                + "Search dalamud.log for 'Minerva: game hooks'.");
        }
    }

    private long Timed(FrameCost.Stage stage, long started)
    {
        var now = Stopwatch.GetTimestamp();
        this.frameCost.Add(stage, Stopwatch.GetElapsedTime(started, now).TotalMilliseconds);
        return now;
    }

    /// <summary>
    /// Open the radar when a boss module activates and close it when it ends. Acts only on the change of module, so
    /// a manual toggle during the fight is left alone.
    /// </summary>
    private void SyncRadarVisibility()
    {
        var current = this.modules.ActiveModule;
        if (ReferenceEquals(current, this.lastModule))
            return;

        // With the edge tabs on, the radar's tab pops out instead of the window, and goes back when the module ends
        // whatever "Close after the fight" says.
        var docked = this.Config.EdgeDockEnabled && this.Config.RadarEnabled;
        if (current != null)
        {
            if (this.Config.AutoShowRadar)
            {
                if (docked)
                    this.dock.Hold("radar");
                else
                    this.arenaWindow.IsOpen = true;
            }
        }
        else
        {
            this.dock.Release("radar");
            if (this.Config.AutoHideRadar)
                this.arenaWindow.IsOpen = false;
        }

        this.lastModule = current;
    }

    private void OnCommand(string command, string args)
    {
        switch (args.Trim().ToLowerInvariant())
        {
            case "radar": this.ToggleRadar(); break;
            case "settings" or "menu" or "console" or "tabs": this.OpenPage("Settings"); break;
            case "modules" or "bosses": this.OpenPage("Modules"); break;
            // "record" shows the recorder; it does not start a capture.
            case "record" or "recordings" or "replay": this.OpenPage("Record"); break;
            case "record now": this.ToggleRecording(); break;
            case "strats" or "strategies": this.ToggleEncounterSettings(); break;
            case "debug": this.ToggleDebug(); break;
            case "sandbox": this.ToggleSandbox(); break;
            case var s when s.StartsWith("face ", StringComparison.Ordinal): this.FaceHeading(s[5..]); break;
            default: this.ToggleMenu(); break;
        }
    }

    public void ToggleRadar() => this.arenaWindow.Toggle();

    public void ShowRadar() => this.arenaWindow.IsOpen = true;

    public void ToggleDebug() => this.debugWindow.Toggle();

    /// <summary>What a bare /mine toggles: the main window, in whichever size it was left in.</summary>
    public void ToggleMenu()
    {
        if (this.Config.MiniWindowActive)
            this.miniWindow.Toggle();
        else
            this.mainWindow.Toggle();
    }

    public void SwitchToMiniWindow()
    {
        this.mainWindow.IsOpen = false;
        this.miniWindow.IsOpen = true;
        this.RememberWindowSize(true);
    }

    public void SwitchToFullWindow()
    {
        this.miniWindow.IsOpen = false;
        this.mainWindow.IsOpen = true;
        this.RememberWindowSize(false);
    }

    private void RememberWindowSize(bool mini)
    {
        if (this.Config.MiniWindowActive == mini)
            return;
        this.Config.MiniWindowActive = mini;
        this.Config.Save();
    }

    public void ToggleEncounterSettings() => this.encounterSettingsWindow.Toggle();

    /// <summary>Turn to a cardinal point or a compass bearing (0 = north, clockwise): <c>/mine face nw</c>, <c>/mine face 210</c>.</summary>
    private void FaceHeading(string arg)
    {
        arg = arg.Trim();
        float? compass = arg.ToLowerInvariant() switch
        {
            "n" or "north" => 0f,
            "ne" or "northeast" => 45f,
            "e" or "east" => 90f,
            "se" or "southeast" => 135f,
            "s" or "south" => 180f,
            "sw" or "southwest" => 225f,
            "w" or "west" => 270f,
            "nw" or "northwest" => 315f,
            _ => float.TryParse(arg, System.Globalization.CultureInfo.InvariantCulture, out var deg) ? deg : null,
        };

        if (compass == null)
        {
            Service.ChatGui.Print("Minerva: face what? Try a cardinal (n, ne, e...) or a bearing in degrees.");
            return;
        }

        // compass 0=north clockwise -> game 0=south counter-clockwise
        var game = (180f - compass.Value) * (MathF.PI / 180f);
        if (Minerva.GameSync.GameData.TryFace(game))
            Service.ChatGui.Print($"Minerva: facing {compass.Value:0.#}°.");
        else
            Service.ChatGui.Print("Minerva: could not turn — no player object.");
    }
    public void ToggleSandbox() => this.sandboxWindow.Toggle();

    public bool IsRecording => this.replay.IsRecording;

    /// <summary>Start or stop recording and say so in chat. The radar's REC button passes false, so no window opens
    /// over the arena mid-fight.</summary>
    public void ToggleRecording(bool showRecord = true)
    {
        Service.ChatGui.Print("[Minerva] " + this.replay.Toggle());
        if (showRecord)
            this.OpenPage("Record");
    }

    /// <summary>Where the server-bar click and Dalamud's open-config and open-main entries land.</summary>
    private void OpenMain()
    {
        if (this.Config.MiniWindowActive)
            this.miniWindow.IsOpen = true;
        else
            this.OpenPage("Settings");
    }

    /// <summary>Show a page of the full window; the compact one stays closed until it is asked for again.</summary>
    private void OpenPage(string page)
    {
        this.miniWindow.IsOpen = false;
        this.mainWindow.Open(page);
        this.RememberWindowSize(false);
    }

    /// <summary>Forward a condition flag a quest battle script waits on (a jump landing, a zone change), by name.</summary>
    private void OnConditionChange(Dalamud.Game.ClientState.Conditions.ConditionFlag flag, bool value)
    {
        if (this.modules.ActiveZoneModule is Minerva.QuestBattle.QuestBattle qb
            && Enum.TryParse<Minerva.QuestBattle.ConditionFlag>(flag.ToString(), out var named))
        {
            try
            {
                qb.OnConditionChange(named, value);
            }
            catch (Exception ex)
            {
                Service.Log.Error(ex, $"Minerva: {qb.GetType().Name} threw on condition {flag}.");
            }
        }
    }

    public void Dispose()
    {
        Service.Condition.ConditionChange -= this.OnConditionChange;
        Minerva.QuestBattle.QuestBattle.Navigation = null;
        Minerva.QuestBattle.QuestBattle.LogSink = null;
        ClientState.RecastQuery = null;
        Sight.Blocked = null;
        Sight.Log = null;
        Service.Framework.Update -= this.OnUpdate;
        Service.PluginInterface.UiBuilder.Draw -= this.DrawUi;
        Service.PluginInterface.UiBuilder.OpenMainUi -= this.OpenMain;
        Service.PluginInterface.UiBuilder.OpenConfigUi -= this.OpenMain;
        this.windowSystem.RemoveAllWindows();
        this.mainWindow.Dispose();
        this.debugWindow.Dispose();
        this.sandboxWindow.Dispose();
        this.arenaWindow.Dispose();
        this.encounterConfig.Dispose();
        this.dockLayout.Dispose();
        this.dtr.Dispose();
        this.ipc.Dispose();
        this.replay.Dispose();
        this.movement.Dispose();
        this.modules.Dispose();
        this.sync.Dispose();
        Service.CommandManager.RemoveHandler(CommandName);
        Service.CommandManager.RemoveHandler(CommandAlias);
    }
}

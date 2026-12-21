using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using Dalamud.Game.DutyState;
using Minerva.GameSync;
using Minerva;
using Minerva.Generation;
using Minerva.Modules;

namespace Minerva.Replay;

/// <summary>
/// Records the live <see cref="WorldState"/> to a timestamped log in the plugin config directory, and analyses a
/// saved log into a fact sheet.
/// </summary>
public sealed class ReplayService : IDisposable
{
    private static readonly TimeSpan EncounterEndGracePeriod = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Out of combat this long ends the recording: long enough for a wipe and raise, and it covers the endings a
    /// death misses (a despawn, a reset, giving up).
    /// </summary>
    private static readonly TimeSpan OutOfCombatEndsRecording = TimeSpan.FromSeconds(8);

    private readonly WorldState world;
    private readonly ModuleManager modules;
    private readonly Configuration config;
    private readonly string directory;
    private readonly RecordingCompletionDetector recordingCompletion = new(EncounterEndGracePeriod, OutOfCombatEndsRecording);
    private readonly EventSubscription actorDeathSubscription;

    private ReplayRecorder? recorder;
    private StreamWriter? writer;
    private string? currentPath;

    // With no module loaded, the boss is taken to be the biggest in-combat enemy.
    private ulong recordingBossId;
    private uint recordingBossMaxHP;
    private float recordingBossLastHP;
    private bool recordingBossSeen;
    private Actor? recordingPrimary;      // the module's boss, kept so its death still shows after the module deactivates
    private bool recordingPrimaryEnds;
    private ModuleBase? recordingModule;  // the module itself, for one with an end of its own
    private string? recordingEncounterName;
    private ushort recordingZone;         // the zone it started in: leaving it ends the fight
    private ModuleBase? endedModule;      // the module whose recording last ended on its own, not started again idle

    // The solo duty this recording is in, and the one auto-record last started in, so a recording stopped by hand
    // inside the duty is not started again.
    private ushort recordingSoloDuty;
    private ushort autoRecordedSoloDuty;

    private ModuleRegistry? registry;

    public Configuration Config => this.config;
    public bool IsRecording => this.recorder != null;
    public string? LastFactSheet { get; private set; }
    public string? LastPath { get; private set; }
    public GenerationInput? LastInput { get; private set; }
    public string? LastGeneratedPath { get; private set; }

    public ReplayPlayer? Player { get; private set; }

    public string? PlaybackPath { get; private set; }

    // built once: it is a reflection scan
    private ModuleRegistry Registry => this.registry ??= ModuleRegistry.Build(Assembly.GetExecutingAssembly(), typeof(ModuleRegistry).Assembly);

    public ReplayService(WorldState world, ModuleManager modules, Configuration config)
    {
        this.world = world;
        this.modules = modules;
        this.config = config;
        this.directory = Path.Combine(Service.PluginInterface.ConfigDirectory.FullName, "replays");
        Directory.CreateDirectory(this.directory);
        this.actorDeathSubscription = world.Actors.IsDeadChanged.Subscribe(this.OnActorDeath);
        Service.DutyState.DutyCompleted += this.OnDutyCompleted;
        this.LoadMostRecent(); // so the last recording survives a plugin reload
        this.Purge();          // whatever the limits say, once per load
    }

    // filenames are timestamped, so the last sorts newest
    private void LoadMostRecent()
    {
        try
        {
            var logs = Directory.GetFiles(this.directory, "minerva-*.log");
            if (logs.Length == 0)
                return;
            Array.Sort(logs);
            this.LoadPlayback(logs[^1]);
        }
        catch (Exception ex)
        {
            Service.Log.Warning(ex, "Minerva: could not load the most recent recording.");
        }
    }

    public string Toggle()
    {
        if (this.IsRecording)
        {
            var opCount = this.Stop();
            return $"Stopped. {opCount} ops -> {Path.GetFileName(this.LastPath)}. Fact sheet ready.";
        }
        this.Start();
        return $"Recording to {Path.GetFileName(this.currentPath)}.";
    }

    public void Start()
    {
        if (this.IsRecording)
            return;
        this.currentPath = Path.Combine(this.directory, $"minerva-{DateTime.Now:yyyyMMdd-HHmmss}.log");
        this.writer = new StreamWriter(this.currentPath);
        var localId = Service.ObjectTable[0]?.GameObjectId ?? 0;
        this.recorder = new ReplayRecorder(this.world, this.writer, this.config.RecordExcludeOtherPlayers, localId);
        this.recordingCompletion.Reset();
        this.recordingBossId = 0;
        this.recordingBossMaxHP = 0;
        this.recordingBossLastHP = 0f;
        this.recordingBossSeen = false;
        this.recordingPrimary = null;
        this.recordingPrimaryEnds = false;
        this.recordingModule = null;
        this.recordingEncounterName = null;
        this.recordingSoloDuty = 0;
        this.recordingZone = this.world.CurrentZone;
    }

    private static string Sanitize(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');
        return name.Trim();
    }

    public int Stop()
    {
        if (!this.IsRecording)
            return 0;
        var opCount = this.recorder!.OpCount;
        this.recorder.Dispose();
        this.writer!.Dispose();
        this.recorder = null;
        this.writer = null;
        this.recordingCompletion.Reset();
        this.LastPath = this.currentPath;
        Service.Log.Information($"Minerva: recorded {opCount} ops to {this.currentPath}.");

        // Every auto-recording has an encounter name; one started by hand waits for the analysis to name its boss.
        var path = this.currentPath!;
        var encounter = this.recordingEncounterName;
        if (!string.IsNullOrWhiteSpace(encounter))
            path = this.currentPath = this.LastPath = this.RenameWithBoss(path, encounter);

        // The fact sheet and the playback load each parse the whole log, a long frame on the game's thread: both run
        // off it, and Collect picks the result up.
        var recorded = path;
        this.finishing = System.Threading.Tasks.Task.Run(() => this.Finish(recorded, nameFromAnalysis: string.IsNullOrWhiteSpace(encounter)));
        return opCount;
    }

    // the recording just stopped, being analysed off the game's thread (see Stop)
    private System.Threading.Tasks.Task<Finished>? finishing;

    private sealed record Finished(string RecordedPath, string Path, string Sheet, GenerationInput? Input, ReplayTimeline? Timeline);

    // Off the game's thread: nothing here may touch this service's state but the file just written.
    private Finished Finish(string path, bool nameFromAnalysis)
    {
        var recorded = path;
        string sheet;
        GenerationInput? input = null;
        try
        {
            (sheet, input) = AnalyzeFile(path);
            Service.Log.Information("Minerva fact sheet:\n" + sheet);
        }
        catch (Exception ex)
        {
            Service.Log.Error(ex, "Minerva: failed to analyze recording.");
            sheet = "Analysis failed: " + ex.Message;
        }

        if (nameFromAnalysis && !string.IsNullOrWhiteSpace(input?.BossName))
            path = this.RenameWithBoss(path, input.BossName);

        ReplayTimeline? timeline = null;
        try
        {
            using var reader = new StreamReader(path);
            timeline = ReplayParser.ParseTimeline(reader);
        }
        catch (Exception ex)
        {
            Service.Log.Error(ex, "Minerva: failed to load recording for playback.");
        }

        return new(recorded, path, sheet, input, timeline);
    }

    /// <summary>On the game's thread: take the finished analysis. The retention sweep comes after the rename and the
    /// load, so the recording is kept as the newest.</summary>
    private void Collect()
    {
        if (this.finishing is not { IsCompleted: true } done)
            return;
        this.finishing = null;
        if (!done.IsCompletedSuccessfully)
        {
            Service.Log.Error(done.Exception, "Minerva: finishing the recording failed.");
            return;
        }

        var f = done.Result;
        this.LastFactSheet = f.Sheet;
        this.LastInput = f.Input;
        if (this.LastPath == f.RecordedPath)
            this.LastPath = f.Path;
        if (f.Timeline != null)
        {
            this.Player?.Dispose();
            this.Player = new ReplayPlayer(f.Timeline, this.Registry, this.config);
            this.PlaybackPath = f.Path;
        }

        this.Purge();
    }

    /// <summary>The log renamed to carry the boss's name after the timestamp, so sorting holds; the same path when it cannot be.</summary>
    private string RenameWithBoss(string path, string boss)
    {
        try
        {
            var renamed = Path.Combine(this.directory, $"{Path.GetFileNameWithoutExtension(path)}-{Sanitize(boss)}.log");
            if (!string.Equals(renamed, path, StringComparison.OrdinalIgnoreCase) && !File.Exists(renamed))
            {
                File.Move(path, renamed);
                return renamed;
            }
        }
        catch (Exception ex)
        {
            Service.Log.Warning(ex, "Minerva: could not rename recording with the boss name.");
        }

        return path;
    }

    /// <summary>Stop only after a positive completion signal.</summary>
    public string? UpdateRecording(TimeSpan realDt)
    {
        // A solo duty is recorded from entry until you leave: the encounter rules below would cut it into a file per
        // pack and lose everything between.
        var cfc = this.world.CurrentCFCID;
        var soloDuty = GameData.IsSoloDuty(cfc);
        if (!soloDuty)
            this.autoRecordedSoloDuty = 0;

        if (this.IsRecording && soloDuty)
        {
            this.recordingSoloDuty = cfc;
            return null;
        }

        if (this.IsRecording && this.recordingSoloDuty != 0)
        {
            var ops = this.Stop();
            return $"Left the solo duty. Recording stopped: {ops} ops -> {Path.GetFileName(this.LastPath)}. Fact sheet ready.";
        }

        if (!this.IsRecording && soloDuty)
        {
            if (!this.config.AutoRecordEncounters || this.autoRecordedSoloDuty == cfc)
                return null;
            this.autoRecordedSoloDuty = cfc;
            this.Start();
            this.recordingSoloDuty = cfc;
            return $"Auto-recording this solo duty, until you leave it, to {Path.GetFileName(this.currentPath)}.";
        }

        if (!this.IsRecording)
        {
            // An unscripted boss starts one too: a fight with no module is the one that needs a recording.
            if (this.config.AutoRecordEncounters)
            {
                var module = this.modules.ActiveModule;
                if (module != null)
                {
                    // The module stays active until the corpse despawns: do not start again on the dead boss.
                    if (module.PrimaryActor.IsDead || module.PrimaryActor.HPMP.CurHP == 0)
                        return null;

                    // Nor on a fight whose recording has just ended on going quiet, until the player is back in it.
                    if (ReferenceEquals(module, this.endedModule) && this.modules.LocalPlayer() is not { InCombat: true })
                        return null;

                    // A module loads as soon as its boss exists, often a pack early: start when the fight does or the
                    // player is in its arena; for an open-field boss only once the player is in it.
                    var mine = this.modules.LocalPlayer() is { } pc && module.InCharge(pc.Position);
                    if (module.OpenField ? !mine : !module.Pulled && !module.PrimaryActor.InCombat && !mine)
                        return null;

                    this.Start();
                    // The analysis would name the biggest enemy that casts, which is 'Page 16' in Forbidden Folios.
                    if (!string.IsNullOrWhiteSpace(module.PrimaryActor.Name))
                        this.recordingEncounterName = module.PrimaryActor.Name;
                    return $"Auto-recording {module.GetType().Name} to {Path.GetFileName(this.currentPath)}.";
                }

                if (this.UnknownBoss() is { } boss)
                {
                    this.Start();

                    // Not the critical encounter's name: the director reports every event in the zone, so it cannot
                    // say whether this player is in that one.
                    this.recordingEncounterName = boss.Name;
                    return $"Auto-recording unscripted boss '{boss.Name}' to {Path.GetFileName(this.currentPath)}.";
                }
            }

            return null;
        }

        // Leaving the zone ends it; the idle stop does not end a recording that never saw combat.
        if (this.world.CurrentZone != this.recordingZone)
        {
            var ops = this.Stop();
            return $"Left the zone. Recording stopped: {ops} ops -> {Path.GetFileName(this.LastPath)}. Fact sheet ready.";
        }

        this.DetectModuleBossDeath();
        this.DetectNoModuleBossDeath();
        this.recordingCompletion.NoteCombat(this.modules.LocalPlayer() is { InCombat: true }, realDt);
        if (!this.recordingCompletion.Update(realDt))
            return null;

        this.endedModule = this.modules.ActiveModule;
        var opCount = this.Stop();
        return $"Encounter ended. Recording stopped automatically: {opCount} ops -> {Path.GetFileName(this.LastPath)}. Fact sheet ready.";
    }

    /// <summary>A big enemy, near the player, that the player is fighting (<see cref="EncounterTrigger"/>).</summary>
    private Actor? UnknownBoss()
        // inside a duty the game's own boss flag counts as well: there is no ambient elite to mistake for the fight
        => EncounterTrigger.NearbyEngagedBoss(this.modules.LocalPlayer(), this.world.Actors, this.world.CurrentCFCID != 0 ? GameData.IsFlaggedBoss : null);

    private void OnActorDeath(Actor actor)
    {
        var active = this.modules.ActiveModule;
        if (this.IsRecording && actor.IsDead && active != null && ReferenceEquals(actor, active.PrimaryActor)
            && this.modules.ActiveModuleInfo?.Attr.PrimaryActorDeathEndsEncounter == true && !active.HasOwnEnd)
            this.recordingCompletion.SignalCompletion();
    }

    /// <summary>
    /// End the recording when the module's boss dies, asked every frame: the death event <see cref="OnActorDeath"/>
    /// listens for is one frame wide and is missed when the module deactivates in the same tick.
    /// </summary>
    private void DetectModuleBossDeath()
    {
        // A module with an end of its own is over when that comes, not when its first actor dies (the Younger
        // Tablitaur dies with the Elder still up).
        if (this.modules.ActiveModule is { PrimaryActor: { } primary } active)
        {
            this.recordingPrimary = primary;
            this.recordingModule = active;
            this.recordingPrimaryEnds = this.modules.ActiveModuleInfo?.Attr.PrimaryActorDeathEndsEncounter == true && !active.HasOwnEnd;
        }

        if (this.recordingModule is { HasOwnEnd: true, Finished: true })
            this.recordingCompletion.SignalCompletion();

        if (this.recordingPrimaryEnds && this.recordingPrimary is { } boss && (boss.IsDead || boss.HPMP.CurHP == 0))
            this.recordingCompletion.SignalCompletion();
    }

    /// <summary>
    /// With no module loaded the boss is taken to be the biggest in-combat enemy (in combat, to keep ambient
    /// open-field NMs out), moving to an equal or larger one for a boss that appears after the pull. It is dead at
    /// 0 HP or on despawning near death; a despawn at mid HP is a phase change.
    /// </summary>
    private void DetectNoModuleBossDeath()
    {
        if (this.modules.ActiveModule != null)
            return;

        Actor? biggest = null;
        foreach (var a in this.world.Actors)
        {
            if (a.IsAlly || !a.InCombat || a.IsDeadOrDestroyed || a.HPMP.MaxHP == 0 || a.HPMP.CurHP == 0)
                continue;
            if (biggest == null || a.HPMP.MaxHP > biggest.HPMP.MaxHP)
                biggest = a;
        }

        if (biggest != null && biggest.HPMP.MaxHP >= this.recordingBossMaxHP)
        {
            this.recordingBossId = biggest.InstanceID;
            this.recordingBossMaxHP = biggest.HPMP.MaxHP;
            this.recordingBossSeen = true;
        }

        if (!this.recordingBossSeen)
            return;

        var tracked = this.world.Actors.Find(this.recordingBossId);
        bool bossDead;
        if (tracked == null)
            bossDead = this.recordingBossLastHP <= 0.05f; // vanished while healthy = phase change, not a kill
        else
        {
            this.recordingBossLastHP = tracked.HPRatio;
            bossDead = tracked.IsDead || tracked.HPMP.CurHP == 0;
        }

        var nothingBiggerAlive = biggest == null || biggest.HPMP.MaxHP < this.recordingBossMaxHP;
        if (bossDead && nothingBiggerAlive)
            this.recordingCompletion.SignalCompletion();
    }

    private void OnDutyCompleted(IDutyStateEventArgs args)
    {
        if (this.IsRecording)
            this.recordingCompletion.SignalCompletion();
    }

    public string LoadPlayback(string path)
    {
        using var reader = new StreamReader(path);
        var timeline = ReplayParser.ParseTimeline(reader);
        this.Player?.Dispose();
        this.Player = new ReplayPlayer(timeline, this.Registry, this.config);
        this.PlaybackPath = path;
        return $"Loaded {timeline.Ops.Count} ops ({this.Player.DurationSeconds:f0}s) for playback.";
    }

    /// <summary>Obsolete counts the recordings that predate the current recorder.</summary>
    public (int Count, long Bytes, int Obsolete) DiskSummary()
    {
        var entries = this.OnDisk();
        var bytes = 0L;
        foreach (var e in entries)
            bytes += e.Bytes;
        return (entries.Count, bytes, ReplayRetention.CountObsolete(entries, ReplayRecorder.Revision));
    }

    /// <summary>
    /// Delete what <see cref="ReplayRetention"/> says to, and report it. Only <paramref name="byHand"/> (the Record
    /// page's button) deletes obsolete recordings: a revision change makes every recording obsolete at once.
    /// </summary>
    public string Purge(bool byHand = false)
    {
        var doomed = ReplayRetention.Plan(
            this.OnDisk(),
            this.config.ReplayKeepDays,
            this.config.ReplayMaxTotalMB,
            DateTime.UtcNow,
            this.currentPath,
            byHand && this.config.ReplayPurgeObsolete ? ReplayRecorder.Revision : 0);
        if (doomed.Count == 0)
            return "Nothing to delete.";

        var gone = 0;
        var freed = 0L;
        foreach (var d in doomed)
        {
            try
            {
                File.Delete(d.Path);
                ++gone;
                freed += d.Bytes;
                Service.Log.Information($"Minerva: deleted recording {Path.GetFileName(d.Path)} ({d.Reason}).");
            }
            catch (Exception ex)
            {
                Service.Log.Warning(ex, $"Minerva: could not delete {d.Path}.");
            }
        }

        // the playback tab may have been pointing at one of them
        if (this.PlaybackPath != null && !File.Exists(this.PlaybackPath))
        {
            this.Player = null;
            this.PlaybackPath = null;
        }

        return $"Deleted {gone} recording{(gone == 1 ? "" : "s")}, freeing {freed / (double)ReplayRetention.BytesPerMB:0.#} MB.";
    }

    private List<ReplayRetention.Entry> OnDisk()
    {
        var entries = new List<ReplayRetention.Entry>();
        try
        {
            foreach (var path in Directory.GetFiles(this.directory, "minerva-*.log"))
            {
                var info = new FileInfo(path);
                entries.Add(new ReplayRetention.Entry(path, info.Length, info.LastWriteTimeUtc, this.KnownRevisionOf(path, info)));
            }
        }
        catch (Exception ex)
        {
            Service.Log.Warning(ex, "Minerva: could not read the recordings folder.");
        }

        return entries;
    }

    // Reading a revision opens the file and the Record page asks every frame: read once per file, again only if it changed.
    private readonly Dictionary<string, (long Bytes, DateTime Modified, int Revision)> revisions = [];

    private int KnownRevisionOf(string path, FileInfo info)
    {
        lock (this.revisions)
        {
            if (this.revisions.TryGetValue(path, out var known) && known.Bytes == info.Length && known.Modified == info.LastWriteTimeUtc)
                return known.Revision;
        }
        var revision = RevisionOf(path);
        lock (this.revisions)
            this.revisions[path] = (info.Length, info.LastWriteTimeUtc, revision);
        return revision;
    }

    /// <summary>The recorder revision that wrote a log, from its first line alone -- the file may be hundreds of MB.</summary>
    private static int RevisionOf(string path)
    {
        try
        {
            using var reader = new StreamReader(path);
            return ReplayParser.RevisionOf(reader.ReadLine() ?? string.Empty);
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>Saved recordings, newest first.</summary>
    public IReadOnlyList<string> ListRecordings()
    {
        try
        {
            var logs = Directory.GetFiles(this.directory, "minerva-*.log");
            Array.Sort(logs);
            Array.Reverse(logs);
            return logs;
        }
        catch
        {
            return [];
        }
    }

    /// <summary>Replay the loaded log through the matching module and report how well it covers the fight.</summary>
    public string ValidateModule()
    {
        if (this.PlaybackPath == null)
            return "No replay loaded to validate.";
        using var reader = new StreamReader(this.PlaybackPath);
        var timeline = ReplayParser.ParseTimeline(reader);
        return ReplayValidator.Validate(timeline, this.Registry).Render(new LuminaNameResolver());
    }

    /// <summary>Set the loaded player to draw each cast's shape from game data: the draft's AOEs, roughly, with nothing compiled.</summary>
    public string BuildPreview()
    {
        if (this.Player == null || this.PlaybackPath == null)
            return "No replay loaded to preview.";
        this.LastFactSheet = this.Analyze(this.PlaybackPath); // refresh LastInput for the loaded log
        var input = this.LastInput;
        if (input == null)
            return "Could not analyze the recording.";

        var resolver = new LuminaShapeResolver();
        var shapes = new Dictionary<uint, PreviewCast>();
        foreach (var act in input.Actions)
        {
            var hint = resolver.Resolve(act.AID);

            // spread / stack / bait land on the marked player (a circle that follows them)
            if (act.Target == TargetKind.Player)
            {
                if (act.PlayerMechanic is PlayerMechanic.Spread or PlayerMechanic.Stack or PlayerMechanic.Bait)
                {
                    var r = hint.Kind == ShapeKind.Circle && hint.Radius > 0f ? hint.Radius : 6f;
                    shapes[act.AID] = new PreviewCast(new AOEShapeCircle(r), PreviewKind.OnTarget);
                }
                continue; // tankbusters have no zone
            }

            var shape = hint.ToShape();
            if (shape == null)
                continue;
            // a big self circle is a raidwide the module only hints — don't fill the arena with it
            if (hint.Kind == ShapeKind.Circle && act.Target == TargetKind.Self && hint.Radius >= 35f)
                continue;

            // a tether-preceded cast erupts on the tethered target, not the caster
            var kind = act.PrecedingTether != 0 ? PreviewKind.Tether : PreviewKind.Simple;
            shapes[act.AID] = new PreviewCast(shape, kind, act.PrecedingTether);
        }

        var c = input.Arena.Center;
        var half = input.Arena.HalfExtent;
        ArenaBounds bounds = half <= 0.1f
            ? new ArenaBoundsSquare(20f)
            : input.Arena.LooksSquare ? new ArenaBoundsSquare(MathF.Ceiling(half)) : new ArenaBoundsCircle(MathF.Ceiling(half));

        this.Player.SetPreview(shapes, new WPos(c.X, c.Z), bounds);
        return $"Preview built: {shapes.Count} draft AOE shapes. Play to watch the would-be module.";
    }

    public string RegenerateFromPlayback()
    {
        if (this.PlaybackPath == null)
            return "No replay loaded to analyze.";
        this.LastFactSheet = this.Analyze(this.PlaybackPath); // refreshes LastInput
        return this.GenerateModule();
    }

    /// <summary>A saved log's fact sheet; also sets <see cref="LastInput"/> for generation.</summary>
    public string Analyze(string path)
    {
        var (sheet, input) = AnalyzeFile(path);
        this.LastInput = input;
        return sheet;
    }

    private static (string Sheet, GenerationInput? Input) AnalyzeFile(string path)
    {
        using var reader = new StreamReader(path);
        ReplayAnalysis? analysis = null;
        ReplayParser.Replay(reader, ws => analysis = ReplayAnalysis.Attach(ws));
        return (analysis?.Render() ?? "(no data)", analysis?.BuildGenerationInput());
    }

    /// <summary>Generate a module draft from the last analyzed recording.</summary>
    public string GenerateModule()
    {
        if (this.LastInput == null)
            return "No analyzed recording yet — record and stop a fight first.";

        var generator = new ModuleGenerator(new LuminaShapeResolver(), new LuminaNameResolver());
        var result = generator.Generate(this.LastInput);

        var path = Path.Combine(this.directory, this.LastInput.DraftFileName());
        File.WriteAllText(path, result.Code);
        this.LastGeneratedPath = path;
        Service.Log.Information($"Minerva: generated module -> {path}\n{result.Report}");
        return result.Report + $"\nWritten to {path}";
    }

    public void OpenFolder()
    {
        try
        {
            Process.Start(new ProcessStartInfo(this.directory) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Service.Log.Error(ex, "Minerva: could not open the recordings folder.");
        }
    }

    public void RevealFile(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Service.Log.Error(ex, "Minerva: could not reveal file.");
        }
    }

    public void UpdatePlayback(TimeSpan realDt)
    {
        this.Collect();
        this.Player?.Update(realDt);
    }

    public void Dispose()
    {
        Service.DutyState.DutyCompleted -= this.OnDutyCompleted;
        this.actorDeathSubscription.Dispose();
        this.recorder?.Dispose();
        this.writer?.Dispose();
        this.Player?.Dispose();
    }
}

using System.Linq;
using System.Reflection;

namespace Minerva;

/// <summary>
/// Every <see cref="ModuleBase"/> subclass tagged with <see cref="ModuleInfoAttribute"/>, found by reflection and
/// indexed by duty.
/// </summary>
public sealed class ModuleRegistry
{
    public sealed class Info(Type moduleType, ModuleInfoAttribute attr, uint primaryOID)
    {
        public readonly Type ModuleType = moduleType;
        public readonly ModuleInfoAttribute Attr = attr;
        public readonly uint PrimaryActorOID = primaryOID;

        public ModuleBase Create(WorldState ws, Actor primary)
        {
            var m = (ModuleBase)Activator.CreateInstance(this.ModuleType, ws, primary)!;
            m.BuildStates();
            return m;
        }
    }

    // CFC id -> modules registered for that duty
    private readonly Dictionary<uint, List<Info>> byCFC = [];
    public IReadOnlyDictionary<uint, List<Info>> ByCFC => this.byCFC;
    public int Count { get; private set; }

    // quest modules still keyed on their quest id: nothing said which duty that quest runs in
    private readonly List<Info> unplacedQuests = [];

    // modules of bosses met outside any duty: hunt marks and world FATEs
    private readonly List<Info> openWorld = [];

    /// <summary>Build a registry from the given assemblies (defaults to the one defining modules).</summary>
    public static ModuleRegistry Build(params Assembly[] assemblies) => Build(null, assemblies);

    /// <summary>
    /// <paramref name="questDutyCFC"/> maps a quest id to the duty it runs in. A <see cref="ModuleGroup.Quest"/> module
    /// is authored with the quest id, and without the mapping it never activates.
    /// </summary>
    public static ModuleRegistry Build(Func<uint, uint>? questDutyCFC, params Assembly[] assemblies)
    {
        if (assemblies.Length == 0)
            assemblies = [typeof(ModuleRegistry).Assembly];

        var reg = new ModuleRegistry();
        foreach (var asm in assemblies)
            foreach (var type in LoadableTypes(asm))
            {
                if (type.IsAbstract || !type.IsSubclassOf(typeof(ModuleBase)))
                    continue;
                var attr = type.GetCustomAttribute<ModuleInfoAttribute>();
                if (attr == null)
                    continue;

                var primaryOID = attr.PrimaryActorOID != 0 ? attr.PrimaryActorOID : InferBossOID(type);
                var info = new Info(type, attr, primaryOID);
                var key = attr.CFCID;
                // A CFCID past 65535 is a quest id whatever the group says: duty ids are 16-bit (The Resonant's Fordola).
                var quest = attr.Group == ModuleGroup.Quest || attr.CFCID > ushort.MaxValue;
                if (quest && questDutyCFC != null)
                {
                    // the quest id lives in GroupID, or in CFCID where older ports put it
                    var questID = attr.GroupID != 0 ? attr.GroupID : attr.CFCID;
                    var duty = questDutyCFC(questID);
                    if (duty != 0)
                        key = duty;
                }
                // unplaced: nothing said which duty the quest runs in, and the attribute names none of its own
                if (quest && key == attr.CFCID && (attr.GroupID == 0 || attr.CFCID == 0 || attr.CFCID == attr.GroupID))
                    reg.unplacedQuests.Add(info);
                if (!reg.byCFC.TryGetValue(key, out var list))
                    reg.byCFC[key] = list = [];
                list.Add(info);
                if (key == 0 || attr.Group is ModuleGroup.Hunt or ModuleGroup.Fate)
                    reg.openWorld.Add(info);
                reg.Count++;
            }
        return reg;
    }

    /// <summary>
    /// Types that loaded. Outside the game the plugin's Dalamud-dependent types fail and <c>GetTypes()</c> throws; boss
    /// modules still load, so the registry can be built headlessly.
    /// </summary>
    // internal: ZoneModuleRegistry scans the same assemblies.
    internal static IEnumerable<Type> LoadableTypes(Assembly asm)
    {
        try
        {
            return asm.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            return ex.Types.Where(t => t != null)!;
        }
    }

    /// <summary>Modules registered for a duty, or empty.</summary>
    public IReadOnlyList<Info> ForCFC(uint cfcID) => this.byCFC.TryGetValue(cfcID, out var list) ? list : [];

    /// <summary>
    /// The modules to try in a duty. With none registered, every quest module the game data could not tie to a duty,
    /// matched on its boss alone (Messenger of the Winds, CFC 646, has no QuestBattle row). Outside any duty
    /// (<paramref name="cfcID"/> 0), hunt marks and world FATEs.
    /// </summary>
    public IReadOnlyList<Info> ForDuty(uint cfcID)
        => cfcID == 0 ? this.openWorld : this.byCFC.TryGetValue(cfcID, out var list) ? list : this.unplacedQuests;

    /// <summary>
    /// Modules with no <c>&lt;ModuleClass&gt;States</c> class: their state machine never binds, so they activate with no
    /// components. It happens when a port's module class and file names disagree.
    /// </summary>
    public List<string> UnboundStates()
    {
        var missing = new List<string>();
        foreach (var (_, list) in this.byCFC)
            foreach (var info in list)
            {
                var t = info.ModuleType;
                if (t.Assembly.GetType(t.FullName + "States") == null)
                    missing.Add(t.Name);
            }

        missing.Sort();
        return missing;
    }

    /// <summary>
    /// Bosses claimed by more than one module. The registry picks whichever it reaches first, so the other is never
    /// seen: the same fight added twice under different names.
    /// </summary>
    public List<(uint CFCID, uint BossOID, List<string> Modules)> Collisions()
    {
        var seen = new Dictionary<(uint, uint), List<string>>();
        foreach (var (cfc, list) in this.byCFC)
            foreach (var info in list)
            {
                var key = (cfc, info.PrimaryActorOID);
                if (!seen.TryGetValue(key, out var names))
                    seen[key] = names = [];
                names.Add(info.ModuleType.Name);
            }

        var result = new List<(uint, uint, List<string>)>();
        foreach (var ((cfc, oid), names) in seen)
            if (names.Count > 1)
                result.Add((cfc, oid, names));
        return result;
    }

    /// <summary>
    /// Choose the module when several of a duty's bosses are present, as in Occult Crescent. A targeted boss beats one
    /// in combat, which beats an idle one; the nearer wins among equals. An idle boss still counts, so the radar is
    /// up before the pull.
    /// </summary>
    public static (Info Info, Actor Boss)? PickActivation(IReadOnlyList<Info> candidates, IEnumerable<Actor> actors, WPos player, ulong playerTarget = 0)
    {
        (Info, Actor)? best = null;
        var bestScore = (Targeted: false, Engaged: false, DistSq: float.MaxValue);

        foreach (var actor in actors)
        {
            for (var i = 0; i < candidates.Count; ++i)
            {
                var info = candidates[i];
                if (actor.OID != info.PrimaryActorOID || actor.IsDestroyed)
                    continue;

                // don't immediately re-activate on the corpse we just finished
                if (info.Attr.PrimaryActorDeathEndsEncounter && actor.IsDead)
                    continue;

                var score = (Targeted: playerTarget != 0 && actor.InstanceID == playerTarget,
                    Engaged: actor.InCombat, DistSq: (actor.Position - player).LengthSq());
                if (best == null || Better(score, bestScore))
                {
                    best = (info, actor);
                    bestScore = score;
                }
            }
        }

        return best;

        static bool Better((bool Targeted, bool Engaged, float DistSq) a, (bool Targeted, bool Engaged, float DistSq) b)
            => a.Targeted != b.Targeted ? a.Targeted
             : a.Engaged != b.Engaged ? a.Engaged
             : a.DistSq < b.DistSq;
    }

    /// <summary>
    /// The OID a module claims when <see cref="ModuleInfoAttribute.PrimaryActorOID"/> is unset: the member named
    /// <c>Boss</c>, else one the module's type name ends with, else the first declared. <c>Enum.GetNames</c> orders by
    /// value, so the last reads the fields.
    /// </summary>
    private static uint InferBossOID(Type moduleType)
    {
        var oidType = moduleType.Assembly.GetType(moduleType.Namespace + ".OID");
        if (oidType == null || !oidType.IsEnum)
            return 0;

        if (Enum.TryParse(oidType, "Boss", out var boss))
            return Convert.ToUInt32(boss);

        var fields = oidType.GetFields(BindingFlags.Public | BindingFlags.Static);
        foreach (var f in fields)
            if (moduleType.Name.EndsWith(f.Name, StringComparison.OrdinalIgnoreCase))
                return Convert.ToUInt32(f.GetRawConstantValue());

        foreach (var f in fields)
        {
            var v = Convert.ToUInt32(f.GetRawConstantValue());
            if (v != 0)
                return v;
        }
        return 0;
    }
}

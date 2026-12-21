using System.Reflection;

namespace Minerva;

/// <summary>
/// Every <see cref="ZoneModule"/> in an assembly, indexed by content-finder condition: one per zone, chosen by CFC
/// alone.
/// </summary>
public sealed class ZoneModuleRegistry
{
    public sealed record class Info(Type ModuleType, ZoneModuleInfoAttribute Attr);

    private readonly Dictionary<uint, Info> byCFC = [];

    public int Count => this.byCFC.Count;

    /// <summary>CFCs that had more than one zone module claim them; the first registered won.</summary>
    public List<string> Collisions { get; } = [];

    public static ZoneModuleRegistry Build(params Assembly[] assemblies)
    {
        if (assemblies.Length == 0)
            assemblies = [typeof(ZoneModuleRegistry).Assembly];

        var reg = new ZoneModuleRegistry();
        foreach (var asm in assemblies)
            foreach (var type in ModuleRegistry.LoadableTypes(asm))
            {
                if (type.IsAbstract || !type.IsSubclassOf(typeof(ZoneModule)))
                    continue;
                var attr = type.GetCustomAttribute<ZoneModuleInfoAttribute>();
                if (attr == null || attr.CFCID == 0)
                    continue;

                if (reg.byCFC.TryGetValue(attr.CFCID, out var existing))
                {
                    // Recorded, not thrown: one duplicate should not lose the whole registry.
                    reg.Collisions.Add($"CFC {attr.CFCID}: {type.FullName} collides with {existing.ModuleType.FullName}");
                    continue;
                }
                reg.byCFC[attr.CFCID] = new Info(type, attr);
            }
        return reg;
    }

    /// <summary>The module for this zone, or null.</summary>
    public ZoneModule? Create(WorldState ws, uint cfcID, ModuleMaturity minMaturity = ModuleMaturity.WIP)
    {
        if (cfcID == 0 || !this.byCFC.TryGetValue(cfcID, out var info) || info.Attr.Minerva < minMaturity)
            return null;
        return (ZoneModule?)Activator.CreateInstance(info.ModuleType, ws);
    }

    /// <summary>Metadata for a zone, without building the module.</summary>
    public Info? For(uint cfcID) => cfcID != 0 && this.byCFC.TryGetValue(cfcID, out var info) ? info : null;
}

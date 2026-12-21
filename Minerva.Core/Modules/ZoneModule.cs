namespace Minerva;

/// <summary>
/// BossmodReborn's <c>BossModuleInfo</c>, reduced to its maturity scale. Its five values are mapped to Minerva's two
/// in <see cref="ZoneModuleInfoAttribute"/>.
/// </summary>
public static class BossModuleInfo
{
    public enum Maturity
    {
        Dummy,
        WIP,
        Contributed,
        Verified,
        AISupport,
    }
}

/// <summary>
/// What a zone module carries to be found, keyed on the content-finder condition. <paramref name="territoryID"/>
/// is BossmodReborn's and not used to select a module.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class ZoneModuleInfoAttribute(BossModuleInfo.Maturity maturity, uint cfcId, uint territoryID = 0) : Attribute
{
    public BossModuleInfo.Maturity Maturity => maturity;
    public uint CFCID => cfcId;
    public uint TerritoryID => territoryID;

    /// <summary>The same maturity on Minerva's two-value scale: anything below Contributed is WIP.</summary>
    public ModuleMaturity Minerva => maturity >= BossModuleInfo.Maturity.Contributed ? ModuleMaturity.Verified : ModuleMaturity.WIP;
}

/// <summary>
/// A module for a whole zone, up for as long as the player is in it: field effects, deep dungeon traps. Core does no
/// drawing; the window hooks are here because ported modules, which live in the plugin project, override them.
/// </summary>
public abstract class ZoneModule(WorldState ws) : IDisposable
{
    public readonly WorldState World = ws;

    public void Dispose()
    {
        this.Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
    }

    public virtual void Update() { }

    /// <summary>Advice lines for the whole zone, shown when no encounter is speaking.</summary>
    public virtual List<string> CalculateGlobalHints() => [];

    /// <summary>Contribute danger zones for the dodge. Called after the boss module, so a zone hazard adds to an encounter.</summary>
    public virtual void CalculateAIHints(int playerSlot, Actor player, AIHints hints) { }

    /// <summary>
    /// Does this module draw this cast itself, so the cast-bar guess must leave it alone? For trash whose real shape the
    /// game's sheet gets wrong (<see cref="Automation.CastCorrections"/>).
    /// </summary>
    public virtual bool ReplacesGuess(uint action) => false;

    /// <summary>Does this module have hints worth showing while no boss module is active?</summary>
    public virtual bool WantDrawHints() => false;

    // Carried for ported modules; the plugin layer decides whether to honour them.
    public virtual bool WantDrawExtra() => false;
    public virtual void DrawExtra() { }
    public virtual string WindowName() => "";
    public virtual void OnWindowClose() { }
}

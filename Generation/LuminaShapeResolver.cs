using Lumina.Excel;
using Minerva.Generation;
using LuminaAction = Lumina.Excel.Sheets.Action;
using LuminaOmen = Lumina.Excel.Sheets.Omen;

namespace Minerva.Generation;

/// <summary>
/// Reads an action's shape out of the game's Action sheet via Lumina. A cone's angle is not on that sheet: the
/// Omen row's VFX path encodes it by name (<c>gl_fan120_1bf</c> is a 120-degree cone), so the path is passed along.
/// </summary>
public sealed class LuminaShapeResolver : IShapeResolver, INameResolver
{
    private readonly ExcelSheet<LuminaAction>? sheet;
    private readonly ExcelSheet<LuminaOmen>? omens;

    public LuminaShapeResolver()
    {
        this.sheet = Service.DataManager.GetExcelSheet<LuminaAction>();
        this.omens = Service.DataManager.GetExcelSheet<LuminaOmen>();
    }

    public ShapeHint Resolve(uint aid)
    {
        if (this.sheet == null || !this.sheet.TryGetRow(aid, out var a))
            return ShapeHint.Unknown;

        var omenID = a.Omen.RowId;
        var omenPath = omenID != 0 && this.omens != null && this.omens.TryGetRow(omenID, out var omen)
            ? omen.Path.ExtractText()
            : null;

        return CastTypeShapes.Resolve(a.CastType, a.EffectRange, a.XAxisModifier, omenPath);
    }

    /// <summary>The action's own name, which tells an unscripted cast apart from a gaze.</summary>
    public string? ActionName(uint actionId)
        => this.sheet != null && this.sheet.TryGetRow(actionId, out var a) ? a.Name.ExtractText() : null;

    /// <summary>Not read in the plugin: object names come from the actor table.</summary>
    public string? ObjectName(uint oid) => null;
}

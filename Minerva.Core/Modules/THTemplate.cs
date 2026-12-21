namespace Minerva;

/// <summary>The room every treasure map dungeon shares: a 19 yalm circle at (100, 100). Ported from BossmodReborn.</summary>
public abstract class THTemplate(WorldState ws, Actor primary)
    : ModuleBase(ws, primary, ArenaCenter, new ArenaBoundsPolygon(BuildContour()))
{
    public static readonly WPos ArenaCenter = new(100f, 100f);

    private const float Radius = 19f;
    private const int Edges = 48;

    private static WDir[] BuildContour()
    {
        var pts = new WDir[Edges];
        for (var i = 0; i < Edges; ++i)
        {
            var a = i * 2f * MathF.PI / Edges;
            pts[i] = new WDir(MathF.Sin(a) * Radius, MathF.Cos(a) * Radius);
        }

        return pts;
    }
}

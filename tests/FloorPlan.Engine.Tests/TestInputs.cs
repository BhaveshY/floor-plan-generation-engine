using FloorPlan.Engine.Input;

namespace FloorPlan.Engine.Tests;

/// <summary>Builders for engine inputs in metres.</summary>
public static class TestInputs
{
    public static PointDto P(double x, double y) => new() { X = x, Y = y };

    public static PolygonDto Poly(params (double X, double Y)[] points) => new() { Points = points.Select(p => P(p.X, p.Y)).ToList() };

    public static PolygonDto Rect(double x0, double y0, double x1, double y1) => Poly((x0, y0), (x1, y0), (x1, y1), (x0, y1));

    public static EngineInput Floor(PolygonDto outer, IEnumerable<PolygonDto>? cores = null, IEnumerable<(double X, double Y)>? entries = null, int variants = 3, int seed = 1) => new()
    {
        Project = new ProjectDto { Id = "test", Name = "Test", Units = "m", Seed = seed },
        Floorplate = new FloorplateDto { Outer = outer },
        FixedElements = (cores ?? Array.Empty<PolygonDto>()).Select((c, i) => new FixedElementDto { Id = $"core-{i + 1}", Type = "core", Polygon = c, BlocksGeneration = true }).ToList(),
        Access = new AccessDto { EntryPoints = (entries ?? Array.Empty<(double, double)>()).Select(e => P(e.X, e.Y)).ToList() },
        GenerationSettings = new GenerationSettingsDto { VariantCount = variants },
    };

    public static EngineInput Dwelling(double width, double depth, int bedrooms, int bathrooms = 1, int variants = 2) => new()
    {
        Project = new ProjectDto { Id = "dwelling", Units = "m", Seed = 1 },
        Floorplate = new FloorplateDto { Outer = Rect(0, 0, width, depth) },
        Access = new AccessDto { EntryPoints = new() { P(width / 2, 0) } },
        Program = new ProgramDto { Dwelling = new DwellingProgramDto { Bedrooms = bedrooms, Bathrooms = bathrooms } },
        GenerationSettings = new GenerationSettingsDto { VariantCount = variants, LayoutMode = "single_dwelling" },
    };

    /// <summary>A random rectilinear plate (rectangle, L, U or T) with 0–2 cores and an entrance.</summary>
    public static EngineInput RandomFloor(int seed)
    {
        Random r = new(seed);
        double Snap(double v) => Math.Round(v * 2) / 2;
        double w = Snap(18 + (r.NextDouble() * 42)), d = Snap(12 + (r.NextDouble() * 18));
        int shape = r.Next(4);
        PolygonDto outer;
        switch (shape)
        {
            case 1:
            {
                double cw = Snap(w * (0.35 + (r.NextDouble() * 0.3))), ch = Snap(10 + (r.NextDouble() * 12));
                outer = Poly((0, 0), (w, 0), (w, d), (cw, d), (cw, d + ch), (0, d + ch));
                break;
            }

            case 2:
            {
                double arm = Snap(9 + (r.NextDouble() * 6)), h = Snap(8 + (r.NextDouble() * 10));
                arm = Math.Min(arm, (w / 2) - 3);
                outer = Poly((0, 0), (w, 0), (w, d + h), (w - arm, d + h), (w - arm, d), (arm, d), (arm, d + h), (0, d + h));
                break;
            }

            case 3:
            {
                double stem = Snap(9 + (r.NextDouble() * 6)), h = Snap(8 + (r.NextDouble() * 10));
                double x0 = Snap((w - stem) / 2);
                outer = Poly((0, 0), (w, 0), (w, d), (x0 + stem, d), (x0 + stem, d + h), (x0, d + h), (x0, d), (0, d));
                break;
            }

            default:
                outer = Rect(0, 0, w, d);
                break;
        }

        List<PolygonDto> cores = new();
        int coreCount = r.Next(3);
        for (int i = 0; i < coreCount; i++)
        {
            double cw = r.Next(2) == 0 ? 6 : 5, ch = r.Next(2) == 0 ? 6 : 8;
            double cx = Snap(2 + (r.NextDouble() * Math.Max(1, w - cw - 4)));
            double cy = Snap(2 + (r.NextDouble() * Math.Max(1, d - ch - 4)));
            PolygonDto core = Rect(cx, cy, cx + cw, cy + ch);
            if (!cores.Any(c => Overlap(c, core, 3)))
            {
                cores.Add(core);
            }
        }

        double ex = Snap(r.NextDouble() * w);
        return Floor(outer, cores, new[] { (ex, 0.0) }, variants: 3, seed: seed);
    }

    private static bool Overlap(PolygonDto a, PolygonDto b, double gap)
    {
        double ax0 = a.Points!.Min(p => p.X), ax1 = a.Points!.Max(p => p.X), ay0 = a.Points!.Min(p => p.Y), ay1 = a.Points!.Max(p => p.Y);
        double bx0 = b.Points!.Min(p => p.X), bx1 = b.Points!.Max(p => p.X), by0 = b.Points!.Min(p => p.Y), by1 = b.Points!.Max(p => p.Y);
        return ax0 - gap < bx1 && bx0 - gap < ax1 && ay0 - gap < by1 && by0 - gap < ay1;
    }
}

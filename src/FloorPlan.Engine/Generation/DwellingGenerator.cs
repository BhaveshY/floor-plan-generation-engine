using FloorPlan.Engine.Geometry;
using FloorPlan.Engine.Model;

namespace FloorPlan.Engine.Generation;

/// <summary>Generates one apartment filling the whole floor plate, entered from the entry point side.</summary>
internal static class DwellingGenerator
{
    public static List<Candidate> Generate(Brief brief, UnitLayoutEngine engine, List<Diagnostic> notes)
    {
        Site site = brief.Site;
        Region usable = site.Usable;
        Rect rect = usable.Rects.OrderByDescending(r => r.Area).ThenBy(r => r.MinY).ThenBy(r => r.MinX).First();
        if (usable.Rects.Count > 1)
        {
            notes.Add(Diagnostic.Warning("generation.dwelling_not_rectangular", "Single dwellings are laid out in the largest rectangle of the plate; the remaining area becomes storage."));
        }

        (long X, long Y)? entry = site.Entries.Count > 0 ? site.Entries[0] : null;
        Side access = entry is { } e ? NearestSide(rect, e) : Side.Bottom;
        DwellingProgram program = brief.Dwelling ?? new DwellingProgram(1, 1, 1, 1, 0, 0, 0, 0, 0, 0);
        UnitProgram unitProgram = UnitProgram.For(program);

        List<(UnitLayout Layout, bool Mirror)> ranked = new();
        foreach (bool mirror in new[] { false, true })
        {
            Frame frame = new(rect, access, mirror);
            ranked.AddRange(engine.Ranked(unitProgram, frame.Context(site, dwelling: true), brief.VariantCount).Select(l => (l, mirror)));
        }

        if (ranked.Count == 0)
        {
            notes.Add(Diagnostic.Error(
                "generation.dwelling_infeasible",
                $"A {PlanBuilder.UnitName(unitProgram.UnitType)} with {unitProgram.Bedrooms} bedroom(s) does not fit {rect.Width / 1000.0:0.0} x {rect.Height / 1000.0:0.0} m at the minimum room sizes. Enlarge the plate or reduce the program."));
            return new List<Candidate>();
        }

        List<Candidate> result = new();
        foreach ((UnitLayout layout, bool mirror) in ranked.OrderBy(r => r.Layout.Penalty).ThenBy(r => r.Mirror).Take(brief.VariantCount))
        {
            PlanBuilder builder = new(brief);
            Frame frame = new(rect, access, mirror);
            Unit unit = builder.AddUnit(unitProgram.UnitType, frame, layout);
            string entryRoom = $"{unit.Id}-{layout.EntryKey}";
            (double X, double Y)? prefer = entry is { } p ? (p.X, p.Y) : null;
            if (!builder.AddEntrance(unit, entryRoom, prefer))
            {
                builder.Note(Diagnostic.Warning("generation.entrance_unplaced", "The apartment entrance could not be placed on the facade.", unit.Id));
            }

            foreach (Rect leftover in usable.Subtract(rect).Rects)
            {
                builder.AddCommon(RoomType.Storage, leftover);
            }

            result.Add(new Candidate(builder, $"single dwelling · {layout.Template}{(mirror ? " · mirrored" : string.Empty)}"));
        }

        return result;
    }

    private static Side NearestSide(Rect r, (long X, long Y) p)
    {
        (Side Side, long Distance)[] options =
        {
            (Side.Bottom, Math.Abs(p.Y - r.MinY)),
            (Side.Top, Math.Abs(p.Y - r.MaxY)),
            (Side.Left, Math.Abs(p.X - r.MinX)),
            (Side.Right, Math.Abs(p.X - r.MaxX)),
        };
        return options.OrderBy(o => o.Distance).First().Side;
    }
}

/// <summary>A generated plan before validation, with a short description of how it was made.</summary>
internal sealed record Candidate(PlanBuilder Builder, string Strategy);

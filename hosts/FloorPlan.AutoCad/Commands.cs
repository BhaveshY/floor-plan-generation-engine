using System.Diagnostics;
using System.Globalization;
using System.IO;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using CoreApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

[assembly: CommandClass(typeof(FloorPlan.AutoCad.Commands))]

namespace FloorPlan.AutoCad;

/// <summary>
/// FPIMPORT draws a plan JSON (studio export, CLI output or engine output). FPGENERATE generates a plan for
/// a floor plate drawn in AutoCAD. FPSTUDIO opens the browser studio. Lengths follow INSUNITS (mm by default).
/// </summary>
public sealed class Commands
{
    [CommandMethod("FPIMPORT")]
    public void Import()
    {
        Document doc = CoreApp.DocumentManager.MdiActiveDocument;
        Editor ed = doc.Editor;
        PromptFileNameResult file = ed.GetFileNameForOpen(new PromptOpenFileOptions("\nPlan JSON file")
        {
            Filter = "Floor plan JSON (*.json)|*.json",
            DialogCaption = "Import floor plan",
        });
        if (file.Status != PromptStatus.OK)
        {
            return;
        }

        try
        {
            (Dictionary<string, object> variant, Dictionary<string, object>? site, string summary) = Pick(Json.Parse(File.ReadAllText(file.StringResult)));
            PromptPointOptions where = new("\nInsertion point for plan origin <0,0>") { AllowNone = true };
            PromptPointResult point = ed.GetPoint(where);
            if (point.Status is not (PromptStatus.OK or PromptStatus.None))
            {
                return;
            }

            Point2d origin = point.Status == PromptStatus.OK ? new Point2d(point.Value.X, point.Value.Y) : Point2d.Origin;
            using (doc.LockDocument())
            {
                int count = PlanDrawing.Draw(doc.Database, variant, site, origin);
                ed.WriteMessage($"\nFloor plan: {summary}. Drew {count} objects on FP-* layers.");
            }
        }
        catch (System.Exception ex) when (ex is IOException or FormatException or ArgumentException or InvalidOperationException)
        {
            ed.WriteMessage($"\nFPIMPORT: {ex.Message}");
        }
    }

    [CommandMethod("FPGENERATE")]
    public void Generate()
    {
        Document doc = CoreApp.DocumentManager.MdiActiveDocument;
        Editor ed = doc.Editor;
        Database db = doc.Database;
        double scale = PlanDrawing.UnitsPerMetre(db);

        PromptEntityOptions plateOptions = new("\nSelect the floor plate (closed polyline)");
        plateOptions.SetRejectMessage("\nOnly polylines.");
        plateOptions.AddAllowedClass(typeof(Polyline), true);
        PromptEntityResult plate = ed.GetEntity(plateOptions);
        if (plate.Status != PromptStatus.OK)
        {
            return;
        }

        PromptSelectionResult cores = ed.GetSelection(
            new PromptSelectionOptions { MessageForAdding = "\nSelect core polylines, Enter for none" },
            new SelectionFilter(new[] { new TypedValue((int)DxfCode.Start, "LWPOLYLINE") }));
        PromptPointResult entry = ed.GetPoint(new PromptPointOptions("\nMain entrance on the plate edge <none>") { AllowNone = true });
        if (entry.Status is not (PromptStatus.OK or PromptStatus.None))
        {
            return;
        }

        PromptResult brief = ed.GetString(new PromptStringOptions("\nBrief <apartment floor>") { AllowSpaces = true });
        if (brief.Status is not (PromptStatus.OK or PromptStatus.None))
        {
            return;
        }

        try
        {
            List<Point2d> platePoints;
            List<List<Point2d>> corePoints = new();
            using (Transaction tr = db.TransactionManager.StartOpenCloseTransaction())
            {
                platePoints = Corners((Polyline)tr.GetObject(plate.ObjectId, OpenMode.ForRead));
                if (cores.Status == PromptStatus.OK)
                {
                    foreach (ObjectId id in cores.Value.GetObjectIds().Where(id => id != plate.ObjectId))
                    {
                        corePoints.Add(Corners((Polyline)tr.GetObject(id, OpenMode.ForRead)));
                    }
                }
            }

            // The engine works in metres from the plate's lower-left corner.
            Point2d origin = new(platePoints.Min(p => p.X), platePoints.Min(p => p.Y));
            object Metres(Point2d p) => new Dictionary<string, object>
            {
                ["x"] = Math.Round((p.X - origin.X) / scale, 3),
                ["y"] = Math.Round((p.Y - origin.Y) / scale, 3),
            };
            List<object> Ring(List<Point2d> pts) => pts.Append(pts[0]).Select(Metres).ToList();

            EngineClient client = new();
            string text = string.IsNullOrWhiteSpace(brief.StringResult) ? "apartment floor" : brief.StringResult.Trim();
            ed.WriteMessage($"\nGenerating with {client.BaseUrl} ...");
            Dictionary<string, object> input = client.Post("/api/brief", new Dictionary<string, object> { ["text"] = text }).Obj("input")
                ?? throw new InvalidOperationException("The engine returned no input for the brief.");
            if (input.Obj("project") is { } project)
            {
                project["name"] = DrawingName(db) ?? "AutoCAD floor plate";
            }

            input["floorplate"] = new Dictionary<string, object> { ["outer"] = new Dictionary<string, object> { ["id"] = "plate", ["points"] = Ring(platePoints) }, ["holes"] = new List<object>() };
            input["fixedElements"] = corePoints.Select((pts, i) => (object)new Dictionary<string, object>
            {
                ["id"] = $"core-{i + 1:00}",
                ["type"] = "core",
                ["blocksGeneration"] = true,
                ["polygon"] = new Dictionary<string, object> { ["id"] = $"core-{i + 1:00}", ["points"] = Ring(pts) },
            }).ToList();
            input["access"] = new Dictionary<string, object>
            {
                ["entryPoints"] = entry.Status == PromptStatus.OK ? new List<object> { Metres(new Point2d(entry.Value.X, entry.Value.Y)) } : new List<object>(),
                ["verticalCoreAccess"] = new List<object>(),
                ["corridorStartPoints"] = new List<object>(),
                ["corridorEndPoints"] = new List<object>(),
                ["corridorCenterlines"] = new List<object>(),
            };
            input["facade"] = new Dictionary<string, object> { ["segments"] = new List<object>(), ["daylightCapableEdges"] = new List<object>(), ["nonDaylightEdges"] = new List<object>() };

            Dictionary<string, object> response = client.Post("/api/generate", new Dictionary<string, object> { ["input"] = input });
            Dictionary<string, object> output = response.Obj("output") ?? throw new InvalidOperationException("The engine returned no output.");
            (Dictionary<string, object> variant, Dictionary<string, object>? site, string summary) = Pick(output);

            using (doc.LockDocument())
            {
                int count = PlanDrawing.Draw(db, variant, site, origin);
                ed.WriteMessage($"\nFloor plan: {summary}. Drew {count} objects on FP-* layers.");
            }

            string path = SavePath(db);
            File.WriteAllText(path, Json.Write(new Dictionary<string, object>
            {
                ["kind"] = "eba-floor-plan",
                ["schemaVersion"] = output.Str("schemaVersion") ?? "3.0",
                ["site"] = site ?? new Dictionary<string, object>(),
                ["input"] = input,
                ["variant"] = variant,
            }));
            ed.WriteMessage($"\nSaved the plan to {path} (open it in the studio to edit, or FPIMPORT it again).");
        }
        catch (System.Exception ex) when (ex is IOException or FormatException or ArgumentException or InvalidOperationException or UnauthorizedAccessException)
        {
            ed.WriteMessage($"\nFPGENERATE: {ex.Message}");
        }
    }

    [CommandMethod("FPSTUDIO")]
    public void Studio()
    {
        string url = new EngineClient().BaseUrl;
        CoreApp.DocumentManager.MdiActiveDocument.Editor.WriteMessage($"\nOpening {url} (start it with scripts\\run-web.ps1 if the page does not load).");
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    /// <summary>Finds the variant in a plan document, an engine output or a /api/generate response.</summary>
    internal static (Dictionary<string, object> Variant, Dictionary<string, object>? Site, string Summary) Pick(Dictionary<string, object> doc)
    {
        if (doc.Obj("output") is { } wrapped)
        {
            doc = wrapped;
        }

        if (doc.Obj("variant") is { } single)
        {
            return (single, doc.Obj("site"), Describe(single, doc.Str("projectName")));
        }

        List<Dictionary<string, object>> variants = doc.Arr("variants").ToList();
        if (variants.Count == 0)
        {
            string reason = string.Join("; ", doc.Arr("diagnostics").Where(d => d.Str("severity") == "error").Select(d => d.Str("message")));
            throw new InvalidOperationException("The file holds no plan variant" + (reason.Length > 0 ? ": " + reason : "."));
        }

        string? best = doc.Str("bestVariantId");
        Dictionary<string, object> chosen = variants.FirstOrDefault(v => v.Str("variantId") == best) ?? variants[0];
        return (chosen, doc.Obj("site"), Describe(chosen, doc.Str("projectName")));
    }

    private static string Describe(Dictionary<string, object> variant, string? project)
    {
        Dictionary<string, object>? metrics = variant.Obj("metrics");
        return string.Format(
            CultureInfo.InvariantCulture,
            "{0}{1} {2}, score {3:0.000}, {4} units, {5:0.0} m² net",
            project is null ? "" : project + " ",
            variant.Str("variantId"),
            variant.Str("status"),
            variant.Num("score"),
            metrics.Num("unitCount"),
            metrics.Num("netArea"));
    }

    private static List<Point2d> Corners(Polyline polyline)
    {
        if (!polyline.Closed && polyline.GetPoint2dAt(0).GetDistanceTo(polyline.GetPoint2dAt(polyline.NumberOfVertices - 1)) > 1e-6)
        {
            throw new ArgumentException("The floor plate and cores must be closed polylines.");
        }

        List<Point2d> points = new();
        for (int i = 0; i < polyline.NumberOfVertices; i++)
        {
            if (Math.Abs(polyline.GetBulgeAt(i)) > 1e-9)
            {
                throw new ArgumentException("Arcs are not supported; use straight polyline segments.");
            }

            Point2d p = polyline.GetPoint2dAt(i);
            if (points.Count == 0 || points[points.Count - 1].GetDistanceTo(p) > 1e-6)
            {
                points.Add(p);
            }
        }

        if (points.Count > 1 && points[0].GetDistanceTo(points[points.Count - 1]) < 1e-6)
        {
            points.RemoveAt(points.Count - 1);
        }

        return points.Count >= 3 ? points : throw new ArgumentException("A closed polyline needs at least 3 corners.");
    }

    /// <summary>The saved drawing's name, or null for a new drawing (still named after its template).</summary>
    private static string? DrawingName(Database db) =>
        db.Filename is { Length: > 0 } dwg && dwg.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase) && File.Exists(dwg)
            ? Path.GetFileNameWithoutExtension(dwg)
            : null;

    /// <summary>Next to the saved drawing, otherwise in the temp folder.</summary>
    private static string SavePath(Database db)
    {
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        string folder = DrawingName(db) is null ? Path.GetTempPath() : Path.GetDirectoryName(db.Filename)!;
        return Path.Combine(folder, $"{DrawingName(db) ?? "floor-plan"}-plan-{stamp}.json");
    }
}

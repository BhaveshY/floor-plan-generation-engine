using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using FloorPlanGeneration.Geometry;
using FloorPlanGeneration.Schema;

namespace FloorPlanGeneration.Exchange;

// IFC2X3 Coordination View vocabulary. Every object is built in metres in its
// own local placement. A door/window is a filling, separate from the void
// that actually subtracts material from its wall.
internal sealed class IfcWriter(TextWriter step, string projectId)
{
    private string _scope = "";
    private double _clearHeight;
    private ILookup<string, ModelOpening> _openings = null!;
    private readonly List<string> _products = new List<string>();
    private readonly Dictionary<(string, double), string> _layers = new Dictionary<(string, double), string>();
    private int _next;
    private string? _frameStyle, _glazingStyle, _doorStyle;
    private string _owner = "", _context = "", _level = "", _z = "", _x = "", _y = "";

    public static string Write(BuildingModel model)
    {
        using StringWriter text = new StringWriter(CultureInfo.InvariantCulture);
        IfcWriter writer = new IfcWriter(text, model.ProjectId) { _scope = "floor" };
        string site = writer.Begin(model.ProjectName, out string siteAt);
        string buildingAt = writer.Place(siteAt, 0, 0, 0);
        string building = writer.Add($"IFCBUILDING({writer.Root("building", "Building")},$,{buildingAt},$,$,.ELEMENT.,$,$,$)");
        writer.Aggregate("building", site, building);
        writer.Aggregate("level", building, writer.Floor(model, buildingAt, "Level 01", 0, model.StoreyHeight, model.Routes.Count != 0));
        writer.End();
        return text.ToString();
    }

    // Stream repeated storeys directly to disk. Every instance has its own
    // stable namespace even when hundreds of floors share the same drawing.
    internal void WriteSite(string name, IEnumerable<BuildingStack> buildings)
    {
        string site = Begin(name, out string siteAt);
        List<string> blocks = new List<string>();
        foreach (IGrouping<string, BuildingStack> family in buildings.GroupBy(b => b.WingOf ?? b.Id))
        {
            _scope = family.Key;
            BuildingStack root = family.Single(b => b.Id == family.Key);
            double angle = (root.AngleDegrees ?? root.Rotation) * Math.PI / 180;
            string Placement(string parent, double x, double y, double z, double degrees)
            {
                double radians = degrees * Math.PI / 180;
                string origin = Add($"IFCCARTESIANPOINT(({N(x)},{N(y)},{N(z)}))");
                string direction = Add($"IFCDIRECTION(({N(Math.Cos(radians))},{N(Math.Sin(radians))},0.))");
                string axis = Add($"IFCAXIS2PLACEMENT3D({origin},{_z},{direction})");
                return Add($"IFCLOCALPLACEMENT({parent},{axis})");
            }
            string at = Placement(siteAt, root.X, root.Y, root.BaseElevation, root.AngleDegrees ?? root.Rotation);
            string building = Add($"IFCBUILDING({Root("building", root.Id)},$,{at},$,$,.ELEMENT.,$,$,$)");
            blocks.Add(building);
            List<string> levels = new List<string>();
            foreach (BuildingStack block in family)
            {
                double x = block.X - root.X, y = block.Y - root.Y;
                double turn = (block.AngleDegrees ?? block.Rotation) - (root.AngleDegrees ?? root.Rotation);
                double z = 0;
                for (int i = 0; i < block.Floors.Count; i++)
                {
                    string number = (i + 1).ToString("00", CultureInfo.InvariantCulture);
                    _scope = block.Id + "/" + number;
                    BuildingModel model = block.Floors[i];
                    double h = block.Heights?[i] ?? block.FloorHeight;
                    double above = block.Floors[Math.Min(i + 1, block.Floors.Count - 1)].Slab.Depth;
                    double elevation = block.BaseElevation - root.BaseElevation + z;
                    string? placed = block == root ? null : Placement(at, x * Math.Cos(angle) + y * Math.Sin(angle),
                        y * Math.Cos(angle) - x * Math.Sin(angle), elevation, turn);
                    levels.Add(Floor(model, at, block.Id + " / " + number, elevation, h - above, true, placed));
                    z += h;
                }
            }
            _scope = family.Key;
            Aggregate("levels", building, string.Join(",", levels));
        }
        _scope = "";
        Aggregate("buildings", site, string.Join(",", blocks));
        End();
    }

    private void End() => step.Write("ENDSEC;\nEND-ISO-10303-21;\n");

    private string Begin(string name, out string siteAt)
    {
        step.Write("ISO-10303-21;\nHEADER;\nFILE_DESCRIPTION(('ViewDefinition [CoordinationView_V2.0]'),'2;1');\n");
        step.Write($"FILE_NAME('floor-plan.ifc','1970-01-01T00:00:00',('EBA'),('EBA'),'{EngineMetadata.ProductName}','EBA','');\n");
        step.Write("FILE_SCHEMA(('IFC2X3'));\nENDSEC;\nDATA;\n");
        string org = Add("IFCORGANIZATION($,'EBA',$,$,$)");
        string person = Add("IFCPERSON($,'Designer',$,$,$,$,$,$)");
        string user = Add($"IFCPERSONANDORGANIZATION({person},{org},$)");
        string app = Add($"IFCAPPLICATION({org},'{EngineMetadata.ProductVersion}','{EngineMetadata.ProductName}','PlanStudio')");
        _owner = Add($"IFCOWNERHISTORY({user},{app},$,.ADDED.,$,$,$,0)");
        _z = Add("IFCDIRECTION((0.,0.,1.))");
        _x = Add("IFCDIRECTION((1.,0.,0.))");
        _y = Add("IFCDIRECTION((0.,1.,0.))");
        string wcs = Axis(0, 0, 0);
        string north = Add("IFCDIRECTION((0.,1.))");
        _context = Add($"IFCGEOMETRICREPRESENTATIONCONTEXT($,'Model',3,1.E-6,{wcs},{north})");
        string m = Add("IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.)");
        string m2 = Add("IFCSIUNIT(*,.AREAUNIT.,$,.SQUARE_METRE.)");
        string m3 = Add("IFCSIUNIT(*,.VOLUMEUNIT.,$,.CUBIC_METRE.)");
        string rad = Add("IFCSIUNIT(*,.PLANEANGLEUNIT.,$,.RADIAN.)");
        string units = Add($"IFCUNITASSIGNMENT(({m},{m2},{m3},{rad}))");
        string project = Add($"IFCPROJECT({Root("project", name)},$,$,$,({_context}),{units})");
        siteAt = Place("$", 0, 0, 0);
        string site = Add($"IFCSITE({Root("site", "Site")},$,{siteAt},$,$,.ELEMENT.,$,$,$,$,$)");
        Aggregate("site", project, site);
        return site;
    }

    private string Floor(BuildingModel model, string buildingAt, string name, double elevation, double clearHeight, bool includeZones, string? placement = null)
    {
        _level = placement ?? Place(buildingAt, 0, 0, elevation);
        _clearHeight = clearHeight;
        _products.Clear();
        _openings = model.Openings.ToLookup(o => o.HostWall);
        string level = Add($"IFCBUILDINGSTOREY({Root("level", name)},$,{_level},$,$,.ELEMENT.,{N(elevation)})");
        string slabAt = Place(_level, 0, 0, -model.Slab.Depth);
        string slab = Shape(Profile(model.Slab.Outer, model.Slab.Holes), model.Slab.Depth);
        _products.Add(Add($"IFCSLAB({Root("slab", "Floor slab")},$,{slabAt},{slab},'slab-01',.FLOOR.)"));
        foreach (ModelWall wall in model.Walls) AddWall(wall);
        AddReferences(model);
        string elements = string.Join(",", _products);
        Add($"IFCRELCONTAINEDINSPATIALSTRUCTURE({Root("contain")},({elements}),{level})");

        List<string> rooms = new List<string>();
        IEnumerable<PlanSpace> spaces = model.Spaces;
        if (includeZones) spaces = spaces.Concat(model.Zones.Where(z => WalkNetwork.Vertical(z) || WalkNetwork.Common(z) ||
            z.Kind is "shaft" or "column" or "service"));
        foreach (PlanSpace room in spaces)
        {
            string at = Place(_level, 0, 0, 0);
            string body = Shape(Profile(room.Boundary), clearHeight);
            string exposure = room.Kind is "balcony" or "gallery" ? ".EXTERNAL." : ".INTERNAL.";
            string label = Q(room.Label ?? room.Kind);
            string space = Add($"IFCSPACE({Root("space/" + room.Id, room.Id)},{Q(room.Kind)},{at},{body},{label},.ELEMENT.,{exposure},0.)");
            rooms.Add(space);
            string area = Add($"IFCPROPERTYSINGLEVALUE('NominalArea',$,IFCAREAMEASURE({N(room.Area)}),$)");
            if (room.UnitId == null) continue;
            string unit = Add($"IFCPROPERTYSINGLEVALUE('UnitId',$,IFCLABEL({Q(room.UnitId)}),$)");
            string props = Add($"IFCPROPERTYSET({Root("data/" + room.Id, "EBA_PlanSpace")},({area},{unit}))");
            Add($"IFCRELDEFINESBYPROPERTIES({Root("assign/" + room.Id)},({space}),{props})");
        }
        if (rooms.Count > 0) Aggregate("rooms", level, string.Join(",", rooms));
        return level;
    }

    // Keep guide lines on their own layers. A real IfcGrid needs both axis families.
    // Represent a single family as an annotation instead of inventing a cross-axis.
    private void AddReferences(BuildingModel model)
    {
        string Shape2D(string name, string layer, IEnumerable<string> curves)
        {
            string set = Add($"IFCGEOMETRICCURVESET(({string.Join(",", curves)}))");
            string rep = Add($"IFCSHAPEREPRESENTATION({_context},{Q(name)},'GeometricCurveSet',({set}))");
            Add($"IFCPRESENTATIONLAYERASSIGNMENT({Q(layer)},$,({rep}),$)");
            return Add($"IFCPRODUCTDEFINITIONSHAPE($,$,({rep}))");
        }

        void Guide(string key, string kind, IEnumerable<string> lines)
        {
            string shape = Shape2D("Annotation", kind, lines);
            string place = Place(_level, 0, 0, 0);
            _products.Add(Add($"IFCANNOTATION({Root("guide/" + key, kind)},{Q(kind)},{place},{shape})"));
        }

        if (model.Grid.Count > 0)
        {
            List<string> u = new(), v = new();
            foreach (Axis2 grid in model.Grid)
                (grid.A.X == grid.B.X ? u : v).Add(Polyline(new[] { grid.A, grid.B }));
            if (u.Count == 0 || v.Count == 0) Guide("grid", "PS-GRID", u.Concat(v));
            else
            {
                string Axes(string prefix, List<string> family) => string.Join(",", family.Select((line, i) =>
                    Add($"IFCGRIDAXIS({Q(prefix + (i + 1).ToString(CultureInfo.InvariantCulture))},{line},.T.)")));
                string shape = Shape2D("GridAxes", "A-GRID", u.Concat(v));
                string place = Place(_level, 0, 0, 0);
                _products.Add(Add($"IFCGRID({Root("grid", "Axes")},$,{place},{shape},({Axes("X", u)}),({Axes("Y", v)}),$)"));
            }
        }
        for (int i = 0; i < model.Routes.Count; i++)
        {
            DrawingRoute route = model.Routes[i];
            string key = "route/" + i.ToString(CultureInfo.InvariantCulture);
            Guide(key, route.Layer(i), new[] { Polyline(route.Axis) });
            if (route.Outline != null) Guide(key + "/edge", route.Layer(i) + "-EDGE", new[] { Polyline(Geo.Outline(Geo.Poly(route.Outline))) });
        }
    }

    private void AddWall(ModelWall wall)
    {
        Axis2 frame = wall.Frame();
        double length = frame.Length;
        string at;
        if (frame.X == 1 || frame.Y == 1) at = Place(_level, wall.Start.X, wall.Start.Y, 0, frame.Y == 1);
        else
        {
            string start = Add($"IFCCARTESIANPOINT(({N(wall.Start.X)},{N(wall.Start.Y)},0.))");
            string direction = Add($"IFCDIRECTION(({N(frame.X)},{N(frame.Y)},0.))");
            string location = Add($"IFCAXIS2PLACEMENT3D({start},{_z},{direction})");
            at = Add($"IFCLOCALPLACEMENT({_level},{location})");
        }
        string path = Polyline(new[] { new Point2(0, 0), new Point2(length, 0) });
        string axis = Add($"IFCSHAPEREPRESENTATION({_context},'Axis','Curve2D',({path}))");
        string profile = wall.Bevel ? Profile(wall.Profile(local: true)) : Rectangle(length + wall.StartExtension + wall.EndExtension, wall.Thickness);
        string shape = Body(Extrude(profile, wall.Kind == "balcony_guard" ? wall.Height : _clearHeight, wall.Bevel ? 0 : -wall.StartExtension, 0), axis);
        string id = Add($"IFCWALLSTANDARDCASE({Root("wall/" + wall.Id, wall.Kind)},$,{at},{shape},{Q(wall.Id)})");
        _products.Add(id);
        if (!_layers.TryGetValue((wall.Kind, wall.Thickness), out string? set))
        {
            string material = Add($"IFCMATERIAL({Q(wall.Kind)})");
            string layer = Add($"IFCMATERIALLAYER({material},{N(wall.Thickness)},$)");
            set = Add($"IFCMATERIALLAYERSET(({layer}),{Q(wall.Kind)})");
            _layers.Add((wall.Kind, wall.Thickness), set);
        }
        string use = Add($"IFCMATERIALLAYERSETUSAGE({set},.AXIS2.,.POSITIVE.,{N(-wall.Thickness / 2)})");
        Add($"IFCRELASSOCIATESMATERIAL({Root("material/" + wall.Id)},({id}),{use})");
        foreach (ModelOpening cut in _openings[wall.Id])
        {
            double from = frame.Along(cut.Location) - cut.Width * 0.5;
            string local = Place(at, from, 0, cut.Sill);
            string body = Shape(Rectangle(cut.Width, wall.Thickness + 0.04), cut.Height);
            string opening = Add($"IFCOPENINGELEMENT({Root("void/" + cut.Id, cut.Kind)},'Opening',{local},{body},{Q(cut.Id)})");
            Add($"IFCRELVOIDSELEMENT({Root("voids/" + cut.Id)}, {id},{opening})");
            if (cut.Kind == "passage") continue;

            string type = cut.Kind == "window" ? "IFCWINDOW" : "IFCDOOR";
            string fillAt = Place(local, 0, 0, 0);
            string panel = Filling(cut, wall.Thickness);
            string attributes = $"{Root("fill/" + cut.Id, cut.Id)},$,{fillAt},{panel},{Q(cut.Id)},{N(cut.Height)},{N(cut.Width)}";
            string fill = Add($"{type}({attributes})");
            Add($"IFCRELFILLSELEMENT({Root("fills/" + cut.Id)},{opening},{fill})");
            _products.Add(fill);
        }
    }

    // Emit frame members and separate glass panes as geometry of ONE
    // IfcWindow. The pane solids remain thin even if a reader ignores styles.
    private string Filling(ModelOpening cut, double thickness)
    {
        List<string> solids = new List<string>();
        double frameDepth = Math.Min(thickness, 0.095);
        bool window = cut.Kind == "window";
        _frameStyle ??= Style("Frame", 0.39, 0.4, 0.4, 0);
        void Part(double x, double z, double width, double height, double depth, string style)
        {
            string item = Extrude(Rectangle(width, depth), height, x, z);
            Add($"IFCSTYLEDITEM({item},({style}),$)");
            solids.Add(item);
        }

        double rail = window ? 0.055 : 0.035;
        double jamb = Math.Min(cut.Width * 0.125, window ? 0.052 : 0.035);
        double bottom = window ? rail : 0;
        double clear = cut.Height - rail - bottom;
        Part(0, cut.Height - rail, cut.Width, rail, frameDepth, _frameStyle);
        if (window) Part(0, 0, cut.Width, rail, frameDepth, _frameStyle);
        Part(0, bottom, jamb, clear, frameDepth, _frameStyle);
        Part(cut.Width - jamb, bottom, jamb, clear, frameDepth, _frameStyle);
        if (window)
        {
            _glazingStyle ??= Style("Glazing", 0.66, 0.78, 0.81, 0.68);
            double cursor = jamb;
            for (int i = 1; i <= cut.PaneCount; i++)
            {
                bool last = i == cut.PaneCount;
                double stop = last ? cut.Width - jamb : cut.Width * i / cut.PaneCount - jamb / 2;
                Part(cursor, bottom, stop - cursor, clear, Math.Min(thickness, 0.02), _glazingStyle);
                if (!last) Part(stop, bottom, jamb, clear, frameDepth, _frameStyle);
                cursor = stop + jamb;
            }
        }
        else
        {
            _doorStyle ??= Style("Door leaf", 0.76, 0.63, 0.49, 0);
            Part(jamb, 0, cut.Width - 2 * jamb, clear, Math.Min(thickness, 0.04), _doorStyle);
        }
        return Body(string.Join(",", solids));
    }

    private string Style(string name, double red, double green, double blue, double transparency)
    {
        string color = Add($"IFCCOLOURRGB($,{N(red)},{N(green)},{N(blue)})");
        string paint = Add($"IFCSURFACESTYLERENDERING({color},{N(transparency)},$,$,$,$,$,$,.NOTDEFINED.)");
        string style = Add($"IFCSURFACESTYLE({Q(name)},.BOTH.,({paint}))");
        return Add($"IFCPRESENTATIONSTYLEASSIGNMENT(({style}))");
    }

    private void Aggregate(string key, string parent, string children) =>
        Add($"IFCRELAGGREGATES({Root("aggregate/" + key)},{parent},({children}))");

    private string Rectangle(double width, double depth)
    {
        string center = Add($"IFCCARTESIANPOINT(({N(width * 0.5)},0.))");
        string at = Add($"IFCAXIS2PLACEMENT2D({center},$)");
        return Add($"IFCRECTANGLEPROFILEDEF(.AREA.,$,{at},{N(width)},{N(depth)})");
    }

    private string Profile(List<Point2> ring, List<List<Point2>>? holes = null)
    {
        string curve = Polyline(ring);
        if (holes == null || holes.Count == 0) return Add($"IFCARBITRARYCLOSEDPROFILEDEF(.AREA.,$,{curve})");
        return Add($"IFCARBITRARYPROFILEDEFWITHVOIDS(.AREA.,$,{curve},({string.Join(",", holes.Select(Polyline))}))");
    }

    private string Polyline(IEnumerable<Point2> ring)
    {
        List<string> points = ring.Select(p => Add($"IFCCARTESIANPOINT(({N(p.X)},{N(p.Y)}))")).ToList();
        return Add($"IFCPOLYLINE(({string.Join(",", points)}))");
    }

    private string Extrude(string profile, double height, double x, double z) =>
        Add($"IFCEXTRUDEDAREASOLID({profile},{Axis(x, 0, z)},{_z},{N(height)})");

    private string Shape(string profile, double height) => Body(Extrude(profile, height, 0, 0));

    private string Body(string items, string? axis = null)
    {
        string body = Add($"IFCSHAPEREPRESENTATION({_context},'Body','SweptSolid',({items}))");
        string representations = axis == null ? body : axis + "," + body;
        return Add($"IFCPRODUCTDEFINITIONSHAPE($,$,({representations}))");
    }

    private string Place(string parent, double x, double y, double z, bool vertical = false) =>
        Add($"IFCLOCALPLACEMENT({parent},{Axis(x, y, z, vertical)})");

    private string Axis(double x, double y, double z, bool vertical = false)
    {
        string origin = Add($"IFCCARTESIANPOINT(({N(x)},{N(y)},{N(z)}))");
        return Add($"IFCAXIS2PLACEMENT3D({origin},{_z},{(vertical ? _y : _x)})");
    }

    private string Root(string key, string? name = null)
    {
        // IFC compressed GUID: encode 128 bits in 22 base-64 digits, with
        // four high padding bits. Stable across re-export of the same element.
        const string alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz_$";
        string identity = JsonSerializerKey(projectId, _scope, key);
        byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes(identity));
        Span<char> guid = stackalloc char[22];
        int bits = 4, buffer = 0, index = 0;
        for (int i = 0; i < 16; i++)
        {
            buffer = (buffer << 8) | bytes[i];
            bits += 8;
            while (bits >= 6)
            {
                bits -= 6;
                guid[index++] = alphabet[(buffer >> bits) & 63];
            }
        }
        return $"'{new string(guid)}',{_owner},{(name == null ? "$" : Q(name))},$";
    }

    private static string JsonSerializerKey(params string[] parts) => System.Text.Json.JsonSerializer.Serialize(parts);

    private string Add(string entity)
    {
        string key = "#" + (++_next).ToString(CultureInfo.InvariantCulture);
        step.Write(key);
        step.Write('=');
        step.Write(entity);
        step.Write(";\n");
        return key;
    }

    private static string N(double value) => value.ToString("0.0########", CultureInfo.InvariantCulture);

    // STEP string literals, including Unicode, quotes and control characters.
    private static string Q(string? value)
    {
        StringBuilder text = new StringBuilder("'");
        bool unicode = false;
        foreach (char ch in value ?? "")
        {
            bool escape = ch < 32 || ch > 126 || ch == '\\';
            if (unicode != escape) text.Append(escape ? "\\X2\\" : "\\X0\\");
            unicode = escape;
            if (escape) text.Append(((int)ch).ToString("X4", CultureInfo.InvariantCulture));
            else if (ch == '\'') text.Append("''");
            else text.Append(ch);
        }
        if (unicode) text.Append("\\X0\\");
        return text.Append('\'').ToString();
    }
}

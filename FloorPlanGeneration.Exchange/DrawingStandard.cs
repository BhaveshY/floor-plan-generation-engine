using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;
using FloorPlanGeneration.Geometry;

namespace FloorPlanGeneration.Exchange;

internal sealed class DrawingStandard
{
    public int Scale { get; set; } = 100;
    public string Dimensions { get; set; } = "m";
    public string RoomStamp { get; set; } = "axis";
    public string DoorSymbol { get; set; } = "arc";
    public bool Furniture { get; set; } = true;
    public double DetailMm { get; set; } = .18;
    public double CutMm { get; set; } = .5;
    public double LabelMm { get; set; } = 2.2;
    public double MinimumTextMm { get; set; } = 1.5;
    public Dictionary<string, string> RoomNames { get; set; } = new();

    internal void Validate()
    {
        if (Scale is < 20 or > 500 || Dimensions is not ("mm" or "cm" or "m") || RoomStamp is not ("axis" or "usable" or "clear") ||
            DoorSymbol is not ("arc" or "leaf" or "dashed") || DetailMm is < .05 or > 1 || CutMm is < .05 or > 2 || DetailMm > CutMm ||
            LabelMm is < 1 or > 6 || MinimumTextMm is < .5 or > 6 || RoomNames == null ||
            RoomNames.Any(p => string.IsNullOrWhiteSpace(p.Value) || p.Value.Length > 36 || p.Value.Any(char.IsControl)))
            throw new ExchangeException("Check the drawing scale, label and pen widths in mm, room stamp, dimension units and door symbol.");
    }

    internal double Pen(double paperMm) => paperMm * Scale / 1000;
    internal string Dimension(double length) => Dimensions switch
    {
        "mm" => (length * 1000).ToString("0", CultureInfo.InvariantCulture),
        "cm" => (length * 100).ToString("0.#", CultureInfo.InvariantCulture),
        _ => length.ToString("0.00", CultureInfo.InvariantCulture)
    };
    internal string Stamp(PlanSpace space, RoomMeasure? measured, bool ascii)
    {
        static string M(double n) => n.ToString("0.00", CultureInfo.InvariantCulture);
        if (RoomStamp == "clear" && measured != null)
            return M(measured.ShortM) + (ascii ? " x " : " × ") + M(measured.LongM) + " m";
        double area = RoomStamp == "usable" && measured != null ? measured.UsableM2 : space.Area;
        return M(area) + (ascii ? " sq m" : " m²");
    }
}

internal sealed record SheetReport(int Scale, double WidthMm, double HeightMm, double MinimumTextMm, int SmallLabels, List<string> Inspect)
{
    internal static (string Svg, SheetReport Report) Print(string drawing, DrawingStandard style)
    {
        XElement sheet = XElement.Parse(drawing, LoadOptions.PreserveWhitespace);
        static double Num(string value) => double.Parse(value, CultureInfo.InvariantCulture);
        double[] view = sheet.Attribute("viewBox")!.Value.Split(' ').Select(Num).ToArray();
        double Mm(double metres) => Math.Round(metres * 1000 / style.Scale, 3);
        double w = Mm(view[2]), h = Mm(view[3]);
        sheet.SetAttributeValue("width", w.ToString(CultureInfo.InvariantCulture) + "mm");
        sheet.SetAttributeValue("height", h.ToString(CultureInfo.InvariantCulture) + "mm");
        List<string> inspect = new();
        foreach (XElement text in sheet.Descendants().Where(e => e.Name.LocalName == "text"))
        {
            double font = Num(text.Attribute("font-size")!.Value);
            foreach (XElement group in text.Ancestors())
            {
                string? scale = group.Attribute("transform")?.Value;
                if (scale?.Contains("scale(", StringComparison.Ordinal) == true)
                    font *= Num(scale.Split("scale(")[1].Split(')')[0]);
            }
            if (Mm(font) < style.MinimumTextMm)
                inspect.Add(text.Ancestors().FirstOrDefault(e => e.Attribute("data-stamp") != null)?.Attribute("data-stamp")?.Value ?? text.Value);
        }
        SheetReport report = new(style.Scale, w, h, style.MinimumTextMm, inspect.Count, inspect.Distinct().Take(50).ToList());
        return (sheet.ToString(SaveOptions.DisableFormatting).Replace("\r\n", "\n"), report);
    }
}

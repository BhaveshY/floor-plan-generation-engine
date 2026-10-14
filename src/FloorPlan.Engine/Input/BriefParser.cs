using System.Globalization;
using System.Text.RegularExpressions;

namespace FloorPlan.Engine.Input;

/// <summary>What a written brief asks for. Unset values fall back to the template or defaults.</summary>
public sealed class BriefIntent
{
    public List<string> Understood { get; } = new();

    public bool Dwelling { get; set; }

    public int Bedrooms { get; set; } = 1;

    public int? Bathrooms { get; set; }

    public int? Kitchens { get; set; }

    public int? Studies { get; set; }

    public int? Livings { get; set; }

    public int? Dining { get; set; }

    public int? Stores { get; set; }

    public int? Utilities { get; set; }

    public int? Poojas { get; set; }

    public int? Balconies { get; set; }

    public Dictionary<string, double> Mix { get; } = new();

    public double? Width { get; set; }

    public double? Depth { get; set; }

    public double? Corridor { get; set; }

    public double? MinUnitArea { get; set; }

    public int? Variants { get; set; }

    public string? Strictness { get; set; }

    public string Template { get; set; } = "rectangular-core";

    public bool? DaylightBedrooms { get; set; }

    public bool? DaylightLiving { get; set; }

    public int Seed { get; set; } = 1;
}

/// <summary>
/// Deterministic reader for short written briefs ("2 BHK apartment with a study", "40 x 22 m plate,
/// mostly one-beds, 1.8 m corridor"). No model call: the same brief always yields the same input.
/// </summary>
public static class BriefParser
{
    private static readonly Dictionary<string, int> Words = new()
    {
        ["a"] = 1, ["an"] = 1, ["one"] = 1, ["single"] = 1, ["two"] = 2, ["double"] = 2, ["three"] = 3, ["four"] = 4, ["five"] = 5,
    };

    public static BriefIntent Parse(string? text)
    {
        string t = Normalize(text);
        BriefIntent intent = new() { Seed = Seed(t) };

        // Unit types of a building mix: "studios and two-beds", "mostly 1-bed units", "60% one-beds".
        Dictionary<string, string> patterns = new()
        {
            ["studio"] = @"(?:studios?|(?:1|one)\s*rks?)",
            ["one_bed"] = @"(?:1|one|single)[\s-]*(?:bed(?:room)?|bhk|br)s?",
            ["two_bed"] = @"(?:2|two|double)[\s-]*(?:bed(?:room)?|bhk|br)s?",
            ["three_bed"] = @"(?:3|three)[\s-]*(?:bed(?:room)?|bhk|br)s?",
        };
        List<string> types = patterns.Where(p => Regex.IsMatch(t, $@"\b{p.Value}\b")).Select(p => p.Key).ToList();
        if (types.Count > 0)
        {
            Dictionary<string, double> percent = new();
            string? emphasised = null;
            foreach ((string type, string pattern) in patterns)
            {
                Match share = Regex.Match(t, $@"(\d{{1,3}})\s*(?:%|percent|per\s*cent)\s*(?:of\s+)?(?:\w+\s+)?{pattern}\b");
                if (share.Success)
                {
                    percent[type] = Math.Clamp(D(share.Groups[1].Value), 0, 100) / 100.0;
                }

                if (emphasised is null && Regex.IsMatch(t, $@"\b(?:mostly|mainly|majority(?:\s+of)?|predominantly|largely|primarily)\s+(?:\w+\s+)?{pattern}\b"))
                {
                    emphasised = type;
                }
            }

            if (percent.Count > 0)
            {
                // Stated shares win; the rest is shared by the other types the brief names.
                double rest = Math.Max(0, 1 - percent.Values.Sum());
                List<string> others = types.Where(x => !percent.ContainsKey(x)).ToList();
                foreach ((string type, double share) in percent)
                {
                    intent.Mix[type] = share;
                }

                foreach (string type in others)
                {
                    intent.Mix[type] = rest / others.Count;
                }

                intent.Understood.Add(string.Join(" + ", intent.Mix.Where(m => m.Value > 0).Select(m => $"{m.Value * 100:0}% {Label(m.Key)}")));
            }
            else if (emphasised is not null)
            {
                // "Mostly X": X takes 60 %, the other named types (or the usual studio / 2-bed) the rest.
                List<string> others = types.Where(x => x != emphasised).ToList();
                if (others.Count == 0)
                {
                    others = new[] { "studio", "one_bed", "two_bed" }.Where(x => x != emphasised).ToList();
                }

                intent.Mix[emphasised] = 0.6;
                foreach (string type in others)
                {
                    intent.Mix[type] = 0.4 / others.Count;
                }

                intent.Understood.Add($"mostly {Label(emphasised)} units");
            }
            else
            {
                foreach (string type in types)
                {
                    intent.Mix[type] = 1.0 / types.Count;
                }

                intent.Understood.Add(string.Join(" + ", types.Select(Label)) + " units");
            }
        }

        // A brief about ONE home ("a 2 bhk flat", "1 RK", "2 BHK with 2 bathrooms") is a single dwelling;
        // plural or building words keep the multi-unit pipeline.
        bool roomKitchen = Regex.IsMatch(t, @"\b(?:\d+|one)\s*rk\b") || Regex.IsMatch(t, @"\broom\s*(?:\+|and|&)?\s*kitchen\b");
        bool plural = Regex.IsMatch(t, @"\b(?:apartments|flats|homes|houses|units|residences|dwellings|studios)\b");
        bool building = Regex.IsMatch(t, @"\b(?:building|block|tower|plate|complex|development|housing|corridor|core|mix|floors?)\b");
        bool singular = Regex.IsMatch(t, @"\b(?:an?|one|single|my|this)\s+(?:\d+\s*)?(?:bhk|rk|bed(?:room)?s?)?\s*(?:apartment|flat|home|house|unit|dwelling)\b");
        bool bedCount = Regex.IsMatch(t, @"\b(?:\d+|one|two|three|four|single|double)\s*(?:bhk|bed(?:room)?s?|br)\b");
        bool interior = Regex.IsMatch(t, @"\b(?:bath(?:room)?s?|toilets?|washrooms?|wcs?|kitchens?|kitchenettes?|pooja|puja|prayer\s*room|mandir|stud(?:y|ies)|living|lounges?|drawing|dinings?|stores?|utility|laundry|balcon(?:y|ies)|terraces?)\b");
        if (roomKitchen || ((singular || (bedCount && interior)) && !plural && !building))
        {
            intent.Dwelling = true;
            intent.Mix.Clear();
            intent.Understood.RemoveAll(u => u.EndsWith(" units", StringComparison.Ordinal) || u.Contains("% ", StringComparison.Ordinal));
            int bedrooms = roomKitchen || Regex.IsMatch(t, @"\bstudio\b") ? 0 : 1;
            Match count = Regex.Match(t, @"\b(\d+|one|two|three|four|single|double)\s*(?:bhk|bed(?:room)?s?|br)\b");
            if (count.Success)
            {
                bedrooms = Math.Clamp(Number(count.Groups[1].Value) ?? bedrooms, 0, 5);
            }

            intent.Bedrooms = bedrooms;
            intent.Understood.Add(bedrooms == 0 ? "single dwelling · 1 room + kitchen" : $"single dwelling · {bedrooms} bedroom{(bedrooms > 1 ? "s" : string.Empty)}");

            int? Count(string words)
            {
                Match m = Regex.Match(t, $@"\b(\d+|a|an|one|single|two|double|three|four)\s+(?:{words})\b");
                if (m.Success && Number(m.Groups[1].Value) is int n)
                {
                    return Math.Clamp(n, 1, 4);
                }

                return Regex.IsMatch(t, $@"\b(?:{words})\b") ? 1 : null;
            }

            void Extra(int? value, Action<int> set, string singularLabel, string pluralLabel)
            {
                if (value is int n)
                {
                    set(n);
                    intent.Understood.Add(n > 1 ? $"{n} {pluralLabel}" : singularLabel);
                }
            }

            Extra(Count(@"bath(?:room)?s?|toilets?|washrooms?|wcs?"), n => intent.Bathrooms = n, "1 bathroom", "bathrooms");
            Extra(Count(@"kitchens?|kitchenettes?"), n => intent.Kitchens = n, "kitchen", "kitchens");
            Extra(Count(@"stud(?:y|ies)|home\s*offices?"), n => intent.Studies = n, "study", "studies");
            bool livingDining = Regex.IsMatch(t, @"\bliving[\s/-]*dining\b");
            if (!livingDining)
            {
                Extra(Count(@"living\s*(?:rooms?|areas?)|lounges?|drawing\s*rooms?"), n => intent.Livings = n, "living room", "living rooms");
                Extra(Count(@"dining\s*(?:rooms?|halls?|areas?)|separate\s+dinings?"), n => intent.Dining = n, "separate dining", "dining rooms");
            }

            Extra(Count(@"store\s*rooms?|storerooms?|storage|stores?"), n => intent.Stores = n, "store room", "store rooms");
            Extra(Count(@"utility(?:\s*rooms?)?|laundr(?:y|ies)"), n => intent.Utilities = n, "utility", "utility rooms");
            Extra(Count(@"pooja(?:\s*rooms?)?|puja(?:\s*rooms?)?|prayer\s*rooms?|mandirs?"), n => intent.Poojas = n, "pooja room", "pooja rooms");
            Extra(Count(@"balcon(?:y|ies)|terraces?|verandahs?|verandas?"), n => intent.Balconies = n, "balcony", "balconies");
        }

        // Plate size: "40 x 22", "40 m wide", "900 sqm".
        Match wh = Regex.Match(t, @"(\d{1,3}(?:\.\d+)?)\s*(?:m|metres?|meters?)?\s*(?:x|by|×)\s*(\d{1,3}(?:\.\d+)?)");
        if (wh.Success && D(wh.Groups[1].Value) >= 3 && D(wh.Groups[2].Value) >= 3)
        {
            intent.Width = D(wh.Groups[1].Value);
            intent.Depth = D(wh.Groups[2].Value);
            intent.Understood.Add($"{F(intent.Width.Value)} × {F(intent.Depth.Value)} m plate");
        }
        else
        {
            Match wide = Regex.Match(t, @"(\d{2,3}(?:\.\d+)?)\s*(?:m|metres?|meters?)?\s*(?:wide|width|frontage)");
            if (wide.Success)
            {
                intent.Width = D(wide.Groups[1].Value);
                intent.Understood.Add($"{F(intent.Width.Value)} m wide");
            }

            Match deep = Regex.Match(t, @"(\d{2,3}(?:\.\d+)?)\s*(?:m|metres?|meters?)?\s*(?:deep|depth)");
            if (deep.Success)
            {
                intent.Depth = D(deep.Groups[1].Value);
                intent.Understood.Add($"{F(intent.Depth.Value)} m deep");
            }

            Match area = Regex.Match(t, @"(\d{3,5})\s*(?:sqm|sq\.?\s?m|m2|m²|square\s?(?:metres?|meters?))");
            if (area.Success && intent.Width is null && !intent.Dwelling)
            {
                double value = D(area.Groups[1].Value);
                intent.Depth ??= 22;
                intent.Width = Math.Round(value / intent.Depth.Value);
                intent.Understood.Add($"~{F(value)} m² plate");
            }
        }

        // Daylight.
        if (Regex.IsMatch(t, @"(?:interior|internal|windowless|no daylight)[^.]{0,18}(?:bed|bedroom)"))
        {
            intent.DaylightBedrooms = false;
            intent.Understood.Add("interior bedrooms ok");
        }
        else if (Regex.IsMatch(t, @"(?:daylight|sunlit|sunny|bright|natural light|naturally lit)[^.]{0,24}(?:bed|bedroom)") || Regex.IsMatch(t, @"(?:bed|bedroom)[^.]{0,24}(?:daylight|sunlight|natural light|window)"))
        {
            intent.DaylightBedrooms = true;
            intent.Understood.Add("daylight bedrooms");
        }

        if (Regex.IsMatch(t, @"(?:daylight|sunlit|bright|natural light|open)[^.]{0,24}(?:living|lounge)") || Regex.IsMatch(t, @"(?:living|lounge)[^.]{0,24}(?:daylight|sunlight|natural light|bright)"))
        {
            intent.DaylightLiving = true;
            intent.Understood.Add("daylight living");
        }

        // Corridor width.
        Match corridor = Regex.Match(t, @"(\d(?:\.\d+)?)\s*(?:m|metres?|meters?)?\s*(?:wide\s*)?corridor");
        if (corridor.Success)
        {
            intent.Corridor = Math.Clamp(D(corridor.Groups[1].Value), 1.2, 2.6);
            intent.Understood.Add($"{F(intent.Corridor.Value)} m corridors");
        }
        else if (Regex.IsMatch(t, @"(?:wide|generous|broad)[^.]{0,14}corridor|corridor[^.]{0,14}(?:wide|generous)"))
        {
            intent.Corridor = 2.0;
            intent.Understood.Add("wide corridors");
        }
        else if (Regex.IsMatch(t, @"(?:narrow|tight|slim|lean)[^.]{0,14}corridor"))
        {
            intent.Corridor = 1.4;
            intent.Understood.Add("tight corridors");
        }

        // Unit size.
        Match unitArea = Regex.Match(t, @"units?[^.]{0,18}?(?:at least\s*)?(\d{2,3})\s*(?:sqm|sq\.?\s?m|m2|m²)");
        if (unitArea.Success)
        {
            intent.MinUnitArea = Math.Clamp(D(unitArea.Groups[1].Value), 16, 50);
            intent.Understood.Add($"units ≥ {F(intent.MinUnitArea.Value)} m²");
        }

        Match variants = Regex.Match(t, @"(\d{1,2})\s*(?:variant|option|layout|scheme|alternative)s?");
        if (variants.Success)
        {
            intent.Variants = Math.Clamp(int.Parse(variants.Groups[1].Value, CultureInfo.InvariantCulture), 1, 20);
            intent.Understood.Add($"{intent.Variants} variants");
        }

        if (Regex.IsMatch(t, @"\b(?:strict|rigorous|code[\s-]?compliant|conservative|regulation|compliant)\b"))
        {
            intent.Strictness = "strict";
            intent.Understood.Add("strict rules");
        }
        else if (Regex.IsMatch(t, @"\b(?:relaxed|loose|exploratory|experimental|flexible)\b"))
        {
            intent.Strictness = "relaxed";
            intent.Understood.Add("relaxed rules");
        }

        if (Regex.IsMatch(t, @"\bl[\s-]?shaped?\b"))
        {
            intent.Template = "l-shaped-core";
            intent.Understood.Add("L-shaped plate");
        }
        else if (Regex.IsMatch(t, @"\b(?:irregular|angled|organic|articulated|stepped)\b"))
        {
            intent.Template = "moderately-irregular-core";
            intent.Understood.Add("irregular plate");
        }

        // "another", "different", "again": walk the seed so each ask explores a new scheme.
        if (Regex.IsMatch(t, @"\b(?:another|different|again|new|next|alternative|shuffle|surprise|variation|fresh)\b"))
        {
            intent.Seed += 7919;
        }

        return intent;
    }

    /// <summary>Lower-cases and de-glues a brief ("2bhkflat" → "2 bhk flat", "40x22" → "40 x 22").</summary>
    public static string Normalize(string? text)
    {
        string t = " " + (text ?? string.Empty).ToLowerInvariant() + " ";
        t = Regex.Replace(t, @"[,;:!?]", " ");
        t = Regex.Replace(t, @"(\d)([a-z])", "$1 $2");
        t = Regex.Replace(t, @"([a-z])(\d)", "$1 $2");
        t = Regex.Replace(t, @"\b(bhk|bedroom|bed|br|rk)(apartments?|flats?|homes?|houses?|residences?|units?|plans?)\b", "$1 $2");
        t = Regex.Replace(t, @"\b(\d+|one|two|three|four|five|single|double)\s+bk\b", "$1 bhk");
        t = Regex.Replace(t, @"\bfloorplans?\b", "floor plan");
        return Regex.Replace(t, @"\s+", " ");
    }

    /// <summary>Stable FNV-1a seed so the same brief always reproduces its layout.</summary>
    public static int Seed(string text)
    {
        uint hash = 0x811c9dc5;
        foreach (char c in text)
        {
            hash ^= c;
            hash *= 0x01000193;
        }

        return (int)(hash % 1_000_000) + 1;
    }

    private static int? Number(string word) =>
        Words.TryGetValue(word, out int n) ? n : int.TryParse(word, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : null;

    private static double D(string s) => double.Parse(s, CultureInfo.InvariantCulture);

    private static string F(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    private static string Label(string type) => type switch
    {
        "studio" => "Studio",
        "one_bed" => "1-Bed",
        "two_bed" => "2-Bed",
        _ => "3-Bed",
    };
}

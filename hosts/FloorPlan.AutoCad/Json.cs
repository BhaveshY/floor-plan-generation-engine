using System.Collections;
using System.Globalization;
using System.Web.Script.Serialization;

namespace FloorPlan.AutoCad;

/// <summary>Loose JSON access over <see cref="JavaScriptSerializer"/>: objects are dictionaries, arrays are lists.</summary>
internal static class Json
{
    private static readonly JavaScriptSerializer Serializer = new() { MaxJsonLength = int.MaxValue, RecursionLimit = 256 };

    public static Dictionary<string, object> Parse(string json) =>
        Serializer.DeserializeObject(json) as Dictionary<string, object>
        ?? throw new FormatException("The JSON document is not an object.");

    public static string Write(object value) => Serializer.Serialize(value);

    public static Dictionary<string, object>? Obj(this Dictionary<string, object>? o, string key) =>
        o is not null && o.TryGetValue(key, out object? v) ? v as Dictionary<string, object> : null;

    public static IEnumerable<Dictionary<string, object>> Arr(this Dictionary<string, object>? o, string key) =>
        o is not null && o.TryGetValue(key, out object? v) && v is IEnumerable items and not string
            ? items.OfType<Dictionary<string, object>>()
            : Enumerable.Empty<Dictionary<string, object>>();

    public static IEnumerable<string> Strings(this Dictionary<string, object>? o, string key) =>
        o is not null && o.TryGetValue(key, out object? v) && v is IEnumerable items and not string
            ? items.OfType<object>().Select(x => Convert.ToString(x, CultureInfo.InvariantCulture) ?? "")
            : Enumerable.Empty<string>();

    public static string? Str(this Dictionary<string, object>? o, string key) =>
        o is not null && o.TryGetValue(key, out object? v) && v is not null ? Convert.ToString(v, CultureInfo.InvariantCulture) : null;

    public static double Num(this Dictionary<string, object>? o, string key, double fallback = 0) =>
        o is not null && o.TryGetValue(key, out object? v) && v is not null and not string and not Dictionary<string, object>
            ? Convert.ToDouble(v, CultureInfo.InvariantCulture)
            : fallback;
}

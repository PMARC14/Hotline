using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Hotline.Core.Diagnostics;
using Hotline.Core.Text.Localization;

namespace Hotline.Core.Settings;

/// <summary>What went wrong while reading one file, as short sentences (at most <see cref="Max"/> are kept).</summary>
public sealed class ReadProblems
{
    public const int Max = 50;
    private readonly List<string> _all = [];
    public IReadOnlyList<string> All => _all;
    public void Add(string problem) { if (_all.Count < Max) _all.Add(problem); }
}

/// <summary>
/// Reads settings.json and connection files one field at a time: a field of the wrong kind, an unknown enum word or a
/// number that doesn't fit keeps its default and costs one warning; nothing else in the file is affected. Text from the
/// file only ever appears in a warning as cleaned, shortened plain text.
/// </summary>
internal static class LenientReader
{
    private const int MaxValueText = 40;

    // The same reading rules as the typed serializer (enum words in any case, no numbers for enums).
    private static readonly JsonDocumentOptions DocumentOptions = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <summary>The file's limits that Normalize would otherwise clamp silently: a value outside them is reported.</summary>
    private static readonly Dictionary<string, SettingRange> Ranges = new(SettingsRanges.All)
    {
        ["ConnectionProfile.MaxTokens"] = new(1, 1_000_000, null),
        ["ConnectionProfile.ContextWindow"] = new(1_000, 100_000_000, null),
        ["ConnectionProfile.Temperature"] = new(0, 2, null),
    };

    private static readonly Dictionary<Type, PropertyInfo[]> PropertyCache = [];

    /// <summary>Parses the text as a JSON object; otherwise says why not (and the file is then left alone).</summary>
    public static bool TryParse(string text, string label, out JsonDocument? document, out string? problem)
    {
        document = null;
        try
        {
            var doc = JsonDocument.Parse(text, DocumentOptions);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                doc.Dispose();
                problem = L.F(Strings.Settings_ProblemNotObject, label);
                return false;
            }
            document = doc;
            problem = null;
            return true;
        }
        catch (JsonException ex) // includes nesting deeper than the parser allows
        {
            problem = L.F(Strings.Settings_ProblemUnreadable, label, Short(ex.Message, 100));
            return false;
        }
    }

    /// <summary>Fills <paramref name="target"/> from a JSON object. Unknown keys are ignored; sections are filled recursively.</summary>
    public static void Populate(JsonElement obj, object target, string label, string path, ReadProblems problems)
    {
        var type = target.GetType();
        var keys = new Dictionary<string, (JsonElement Value, int Count)>(StringComparer.OrdinalIgnoreCase);
        foreach (var member in obj.EnumerateObject())
            keys[member.Name] = (member.Value, keys.TryGetValue(member.Name, out var seen) ? seen.Count + 1 : 1); // the last one wins

        foreach (var prop in Properties(type))
        {
            var name = prop.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? JsonNamingPolicy.CamelCase.ConvertName(prop.Name);
            if (!keys.TryGetValue(name, out var found)) continue;
            var where = $"{label} › {(path.Length == 0 ? name : $"{path}.{name}")}";
            var childPath = path.Length == 0 ? name : $"{path}.{name}";
            if (found.Count > 1) problems.Add(L.F(Strings.Settings_ProblemDuplicate, where));
            var value = found.Value;
            if (value.ValueKind == JsonValueKind.Null) continue; // null and absent both mean the embedded default

            if (target is ToolsSettings && prop.Name == nameof(ToolsSettings.Approvals))
            {
                if (value.ValueKind != JsonValueKind.Object) { problems.Add(WrongType(where, value)); continue; }
                var rules = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var entry in value.EnumerateObject())
                    if (entry.Value.ValueKind == JsonValueKind.String) rules[entry.Name] = entry.Value.GetString()!;
                    else problems.Add(WrongType($"{where}.{entry.Name}", entry.Value));
                prop.SetValue(target, rules);
                continue;
            }

            if (IsSection(prop.PropertyType))
            {
                if (value.ValueKind != JsonValueKind.Object) { problems.Add(WrongType(where, value)); continue; }
                var section = prop.GetValue(target) ?? Activator.CreateInstance(prop.PropertyType)!;
                Populate(value, section, label, childPath, problems);
                prop.SetValue(target, section);
                continue;
            }

            if (prop.PropertyType == typeof(List<Backends.ContinueTarget>)) // one broken target costs only itself
            {
                if (value.ValueKind == JsonValueKind.Null) prop.SetValue(target, null);
                else if (value.ValueKind != JsonValueKind.Array) problems.Add(WrongType(where, value));
                else prop.SetValue(target, ReadTargets(value, where, problems));
                continue;
            }

            try
            {
                var read = value.Deserialize(prop.PropertyType, SettingsStore.Options);
                if (read is List<string> list) list.RemoveAll(x => x is null);
                if (read is not null && Ranges.TryGetValue($"{type.Name}.{prop.Name}", out var range) && Number(read) is { } number
                    && !(number >= range.Min && number <= range.Max || range.ZeroToo && number == 0))
                    problems.Add(L.F(Strings.Settings_ProblemRange, where, Describe(value), range.Min, range.Max)); // kept; Normalize pulls it in
                prop.SetValue(target, read);
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException or FormatException or OverflowException)
            {
                if (target is ConnectionProfile profile && prop.Name == nameof(ConnectionProfile.Endpoint))
                    profile.EndpointHasWrongType = true;
                problems.Add(Describe(where, $"{type.Name}.{prop.Name}", prop.PropertyType, value));
            }
        }
    }

    /// <summary>
    /// One connection file (or old inline entry). Null when it can't be used: an unknown or non-text "type" would otherwise
    /// fall back to the first type, which starts a CLI.
    /// </summary>
    public static ConnectionProfile? ReadProfile(JsonElement obj, string label, ReadProblems problems)
    {
        if (!obj.EnumerateObject().Any(m => m.Name.Equals("type", StringComparison.OrdinalIgnoreCase)))
        {
            problems.Add(L.F(Strings.Settings_ProblemConnectionType, label, "type"));
            return null;
        }
        foreach (var member in obj.EnumerateObject().Where(m => m.Name.Equals("type", StringComparison.OrdinalIgnoreCase)))
        {
            var known = member.Value.ValueKind == JsonValueKind.String
                        && Enum.GetNames<BackendType>().Any(n => n.Equals(member.Value.GetString(), StringComparison.OrdinalIgnoreCase));
            if (known) continue;
            problems.Add(L.F(Strings.Settings_ProblemConnectionType, label, Describe(member.Value)));
            return null;
        }
        var profile = new ConnectionProfile();
        Populate(obj, profile, label, "", problems);
        return profile;
    }

    /// <summary>A "Continue this chat in" list: targets that aren't an object with a known kind and a name are skipped, each with a warning.</summary>
    private static List<Backends.ContinueTarget> ReadTargets(JsonElement array, string where, ReadProblems problems)
    {
        var list = new List<Backends.ContinueTarget>();
        var index = 0;
        foreach (var item in array.EnumerateArray())
        {
            var at = $"{where}[{index++}]";
            try
            {
                var read = item.ValueKind == JsonValueKind.Object ? item.Deserialize<Backends.ContinueTarget>(SettingsStore.Options) : null;
                var kind = item.ValueKind == JsonValueKind.Object && item.TryGetProperty("kind", out var k) && k.ValueKind == JsonValueKind.String;
                if (read is null || !kind || string.IsNullOrWhiteSpace(read.Name)) problems.Add(WrongType(at, item));
                else list.Add(read);
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
            {
                problems.Add(WrongType(at, item));
            }
        }
        return list;
    }

    // ---- helpers --------------------------------------------------------------------------------

    private static PropertyInfo[] Properties(Type type)
    {
        lock (PropertyCache)
        {
            if (!PropertyCache.TryGetValue(type, out var props))
                PropertyCache[type] = props = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                    .Where(p => p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0
                        && p.GetCustomAttribute<JsonIgnoreAttribute>()?.Condition != JsonIgnoreCondition.Always).ToArray();
            return props;
        }
    }

    private static bool IsSection(Type t) => t.IsClass && t != typeof(string) && !typeof(IEnumerable).IsAssignableFrom(t);

    private static double? Number(object value) => value switch
    {
        int i => i,
        double d => d,
        _ => null,
    };

    private static string Describe(string where, string key, Type type, JsonElement value)
    {
        var enumType = Nullable.GetUnderlyingType(type) ?? type;
        if (enumType.IsEnum && value.ValueKind == JsonValueKind.String)
            return L.F(Strings.Settings_ProblemUnknown, where, Describe(value),
                string.Join(", ", Enum.GetNames(enumType).Select(n => JsonNamingPolicy.CamelCase.ConvertName(n))));
        if (value.ValueKind == JsonValueKind.Number && (enumType == typeof(int) || enumType == typeof(double)))
        {
            var (min, max) = Ranges.TryGetValue(key, out var range) ? (range.Min, range.Max)
                : enumType == typeof(int) ? ((double)int.MinValue, (double)int.MaxValue) : (-double.MaxValue, double.MaxValue);
            return L.F(Strings.Settings_ProblemRange, where, Describe(value), min, max);
        }
        return WrongType(where, value);
    }

    private static string WrongType(string where, JsonElement value) => L.F(Strings.Settings_ProblemWrongType, where, Describe(value));

    /// <summary>The value as plain text for a warning: cleaned (never a forged line, no secrets), then shortened.</summary>
    public static string Describe(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Object => "{…}",
        JsonValueKind.Array => "[…]",
        JsonValueKind.String => $"\"{Short(value.GetString(), MaxValueText)}\"",
        JsonValueKind.Null => "null",
        _ => Short(value.GetRawText(), MaxValueText),
    };

    public static string Quote(string? text) => $"\"{Short(text, MaxValueText)}\"";

    private static string Short(string? text, int max)
    {
        var clean = LogText.Clean(text).Replace("\n    ", " ").Replace('\n', ' ');
        return clean.Length > max ? clean[..(max - 1)] + "…" : clean;
    }
}

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Pinna2HRTF.Windows;

internal static class SettingsCatalog
{
    static JsonObject? rules, defaults;

    internal static async Task InitializeAsync(Func<string, Task<JsonElement>> request)
    {
        var defaultReply = await request("defaults");
        var ruleReply = await request("rules");
        var config = JsonNode.Parse(defaultReply.GetProperty("config").GetRawText())!.AsObject();
        var schema = JsonNode.Parse(ruleReply.GetRawText())!.AsObject();
        if (config["preprocessing"] is not JsonObject || config["numcalc"] is not JsonObject || schema["fields"] is not JsonArray { Count: > 0 })
            throw new InvalidDataException("The CLI did not return its settings defaults and validation rules.");
        defaults = config;
        rules = schema;
    }

    static JsonObject Rules => rules ?? new JsonObject();
    static JsonObject Defaults => defaults ?? new JsonObject();

    static IEnumerable<JsonObject> Fields => (Rules["fields"] as JsonArray ?? new JsonArray()).OfType<JsonObject>();
    static IEnumerable<JsonObject> Switches => (Rules["switches"] as JsonArray ?? new JsonArray()).OfType<JsonObject>();
    static JsonObject? Field(string id) => Fields.FirstOrDefault(rule => (string?)rule["id"] == id);

    internal static IEnumerable<(string Id, string Config)> RuleKeys =>
        Fields.Concat(Switches).Select(rule => ((string)rule["id"]!, (string)rule["config"]!));

    internal static string Text(string key)
    {
        var parts = key.Split('.', 2);
        var value = Defaults[parts[0]]?[parts[1]];
        return value == null ? "" : value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : value.ToJsonString();
    }

    internal static bool Flag(string key)
    {
        var parts = key.Split('.', 2);
        return Defaults[parts[0]]?[parts[1]]?.GetValueKind() == JsonValueKind.True;
    }

    internal static double Decimal(string key) =>
        double.TryParse(Text(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : 0;
    internal static int Whole(string key) =>
        int.TryParse(Text(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : 0;

    internal static bool AffectsStage(string id, string stage) => (Field(id)?["stages"] as JsonArray)?.Any(value => (string?)value == stage) == true;

    internal static bool IsNumeric(string id) => (string?)Field(id)?["kind"] is "integer" or "decimal";
    internal static bool IsInteger(string id) => (string?)Field(id)?["kind"] == "integer";

    static double? Number(string text, string kind)
    {
        text = text.Trim();
        if (kind == "integer") return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var whole) ? whole : null;
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;
    }

    static string? Message(JsonObject rule, string text)
    {
        var kind = (string)rule["kind"]!;
        var parse = (string?)Rules["parse_messages"]?[kind];
        if (string.IsNullOrWhiteSpace(text)) return rule["optional"]?.GetValue<bool>() == true ? null : parse ?? (string?)rule["message"];
        if (kind == "text")
            return rule["choices"] is JsonArray choices && !choices.Any(choice => (string?)choice == text.Trim()) ? (string?)rule["message"] : null;
        if (Number(text, kind) is not double value) return parse;
        var message = (string?)rule["message"];
        if (rule["minimum"] is JsonNode minimum && value < minimum.GetValue<double>()) return message;
        if (rule["exclusive_minimum"] is JsonNode exclusive && value <= exclusive.GetValue<double>()) return message;
        if (rule["maximum"] is JsonNode maximum && value > maximum.GetValue<double>()) return message;
        if (rule["exclusive_maximum"] is JsonNode upper && value >= upper.GetValue<double>()) return message;
        if (rule["multiple_of"] is JsonNode step && value % step.GetValue<double>() != 0) return message;
        return null;
    }

    internal static string? ConfigMessage(string config, string text) =>
        Fields.FirstOrDefault(rule => (string?)rule["config"] == config) is JsonObject rule ? Message(rule, text) : null;
}

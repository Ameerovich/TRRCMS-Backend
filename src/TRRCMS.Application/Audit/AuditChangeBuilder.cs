using System.Text.Json;
using TRRCMS.Application.Audit.Dtos;

namespace TRRCMS.Application.Audit;

/// <summary>
/// Parses an audit entry's <c>OldValues</c> / <c>NewValues</c> JSON snapshots into
/// a structured <see cref="AuditChangeDto"/> list. Frontend consumes this instead
/// of re-parsing the JSON strings client-side.
///
/// The stored <c>ChangedFields</c> text is deliberately not consulted: many entries hold a
/// description there ("Property unit update") or list fields that were sent but not changed,
/// so the snapshots are the only reliable source.
/// </summary>
public static class AuditChangeBuilder
{
    public static List<AuditChangeDto> Build(string? oldValuesJson, string? newValuesJson)
    {
        var oldDoc = TryParse(oldValuesJson);
        var newDoc = TryParse(newValuesJson);

        var oldMap = ToObjectMap(oldDoc);
        var newMap = ToObjectMap(newDoc);
        var isUpdate = oldDoc is not null && newDoc is not null;

        var result = new List<AuditChangeDto>();
        foreach (var field in oldMap.Keys.Union(newMap.Keys))
        {
            oldMap.TryGetValue(field, out var oldEl);
            newMap.TryGetValue(field, out var newEl);

            if (JsonEquals(oldEl, newEl) || HasNoValue(oldEl) && HasNoValue(newEl))
                continue;

            // On an update, a field recorded on one side only (a full "before" with a partial
            // "after", or a summary count) is unknown, not changed. Never report it as cleared.
            if (isUpdate && (IsMissing(oldEl) || IsMissing(newEl)))
                continue;

            result.Add(new AuditChangeDto
            {
                Field = field,
                OldValue = ToValue(oldEl),
                NewValue = ToValue(newEl),
                Type = InferType(IsMissing(newEl) || newEl.ValueKind == JsonValueKind.Null ? oldEl : newEl)
            });
        }

        return result;
    }

    private static bool IsMissing(JsonElement el) => el.ValueKind == JsonValueKind.Undefined;

    private static bool HasNoValue(JsonElement el) => IsMissing(el) || el.ValueKind == JsonValueKind.Null;

    private static JsonDocument? TryParse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonDocument.Parse(json); }
        catch { return null; }
    }

    private static Dictionary<string, JsonElement> ToObjectMap(JsonDocument? doc)
    {
        var map = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (doc is null) return map;
        if (doc.RootElement.ValueKind != JsonValueKind.Object) return map;
        foreach (var prop in doc.RootElement.EnumerateObject())
            map[prop.Name] = prop.Value;
        return map;
    }

    private static object? ToValue(JsonElement el)
    {
        return el.ValueKind switch
        {
            JsonValueKind.Undefined => null,
            JsonValueKind.Null => null,
            JsonValueKind.String => el.GetString(),
            JsonValueKind.Number => el.TryGetInt64(out var l) ? (object)l : el.GetDecimal(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Object => el.GetRawText(),
            JsonValueKind.Array => el.GetRawText(),
            _ => el.GetRawText()
        };
    }

    private static string InferType(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.String => LooksLikeDate(el.GetString()) ? "date" : "string",
        JsonValueKind.Number => "number",
        JsonValueKind.True or JsonValueKind.False => "boolean",
        JsonValueKind.Object => "object",
        JsonValueKind.Array => "array",
        JsonValueKind.Null => "null",
        _ => "string"
    };

    private static bool LooksLikeDate(string? s) =>
        !string.IsNullOrEmpty(s)
        && s.Length >= 10
        && DateTime.TryParse(s, out _);

    private static bool JsonEquals(JsonElement a, JsonElement b)
    {
        if (a.ValueKind != b.ValueKind) return false;
        return a.ValueKind switch
        {
            JsonValueKind.Undefined or JsonValueKind.Null => true,
            JsonValueKind.String => a.GetString() == b.GetString(),
            JsonValueKind.Number => a.GetRawText() == b.GetRawText(),
            JsonValueKind.True or JsonValueKind.False => true,
            _ => a.GetRawText() == b.GetRawText()
        };
    }
}

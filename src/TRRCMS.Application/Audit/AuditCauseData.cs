using System.Text.Json;

namespace TRRCMS.Application.Audit;

/// <summary>
/// Shape of <c>AuditLog.AdditionalData</c> for changes produced by a system operation
/// (<see cref="Domain.Enums.AuditCause"/>) rather than by a manual edit.
/// </summary>
public sealed record AuditCauseData(string? Cause, string? ImportPackageNumber)
{
    public static readonly AuditCauseData None = new(null, null);

    public string ToJson() => JsonSerializer.Serialize(this);

    public static AuditCauseData Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return None;
        try { return JsonSerializer.Deserialize<AuditCauseData>(json) ?? None; }
        catch (JsonException) { return None; }
    }
}

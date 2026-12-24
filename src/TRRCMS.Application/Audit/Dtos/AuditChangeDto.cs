namespace TRRCMS.Application.Audit.Dtos;

/// <summary>
/// Structured representation of a single field change inside an audit entry.
/// Derived from the <c>OldValues</c>/<c>NewValues</c> JSON snapshots. Arabic field names are the frontend's responsibility;
/// readable values are supplied here because only the backend can resolve them.
/// </summary>
public class AuditChangeDto
{
    /// <summary>Backend field identifier (camelCase).</summary>
    public string Field { get; set; } = string.Empty;

    /// <summary>Previous value as a JSON token (string, number, bool, object, array, or null).</summary>
    public object? OldValue { get; set; }

    /// <summary>New value as a JSON token.</summary>
    public object? NewValue { get; set; }

    /// <summary>
    /// Readable form of <see cref="OldValue"/> when the raw value is a code or a reference:
    /// the Arabic vocabulary label ("مالك" for "Owner"), or the person's name, unit identifier,
    /// claim number… for a record id. Null when the raw value is already readable.
    /// </summary>
    public string? OldDisplay { get; set; }

    /// <summary>Readable form of <see cref="NewValue"/>. See <see cref="OldDisplay"/>.</summary>
    public string? NewDisplay { get; set; }

    /// <summary>
    /// Coarse type hint inferred from the JSON token: "string", "number", "boolean",
    /// "date", "object", "array", or "null". Lets the frontend pick a renderer
    /// without re-sniffing the value.
    /// </summary>
    public string Type { get; set; } = "string";
}

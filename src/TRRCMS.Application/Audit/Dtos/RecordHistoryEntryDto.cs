namespace TRRCMS.Application.Audit.Dtos;

/// <summary>
/// One change in the history of a building, property unit, person or claim:
/// what happened, the old and new values, when, and who did it.
/// </summary>
public class RecordHistoryEntryDto
{
    public Guid Id { get; set; }

    /// <summary>When it happened (UTC).</summary>
    public DateTime Timestamp { get; set; }

    public int ActionType { get; set; }
    public string ActionTypeName { get; set; } = string.Empty;
    public string ActionTypeNameAr { get; set; } = string.Empty;

    /// <summary>English sentence. Build the Arabic text from the structured fields instead.</summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>Null for changes made by the system itself.</summary>
    public Guid? UserId { get; set; }
    public string Username { get; set; } = string.Empty;
    public string UserFullName { get; set; } = string.Empty;
    public string UserRole { get; set; } = string.Empty;

    /// <summary>The record that changed: the requested one, or one of its documents or relations.</summary>
    public string EntityType { get; set; } = string.Empty;
    public Guid? EntityId { get; set; }
    public string? EntityIdentifier { get; set; }

    /// <summary>True when the change is on a document or relation, not on the requested record itself.</summary>
    public bool IsRelatedRecord { get; set; }

    /// <summary>
    /// "PackageImport", "BulkImport" or "DuplicateMerge" when a system operation made the change;
    /// null for a manual edit.
    /// </summary>
    public string? Cause { get; set; }

    /// <summary>Number of the tablet package the change came from, when <see cref="Cause"/> is "PackageImport".</summary>
    public string? ImportPackageNumber { get; set; }

    public string? SourceApplication { get; set; }

    /// <summary>Entries written by the same user action share this id.</summary>
    public Guid? CorrelationId { get; set; }

    /// <summary>
    /// Field-level changes. A creation lists every filled field with no old value;
    /// a deletion lists the last known values with no new value.
    /// </summary>
    public List<AuditChangeDto> Changes { get; set; } = new();

    /// <summary>
    /// The merge or keep-separate decision behind this entry, with the reviewer's reason and notes.
    /// Null for entries that do not come from a duplicate review.
    /// </summary>
    public ConflictDecisionDto? ConflictDecision { get; set; }
}

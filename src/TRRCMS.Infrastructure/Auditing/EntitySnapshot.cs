using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using NetTopologySuite.Geometries;
using TRRCMS.Domain.Common;
using TRRCMS.Domain.Entities;
using TRRCMS.Domain.Enums;

namespace TRRCMS.Infrastructure.Auditing;

/// <summary>
/// Field-level before/after values of one pending entity change, read from the change tracker.
/// </summary>
internal sealed class EntitySnapshot
{
    /// <summary>Bookkeeping fields: the audit entry already says who, when and that it was deleted.</summary>
    private static readonly HashSet<string> IgnoredFields = new(StringComparer.Ordinal)
    {
        nameof(BaseEntity.Id),
        nameof(BaseEntity.RowVersion),
        nameof(BaseAuditableEntity.CreatedAtUtc),
        nameof(BaseAuditableEntity.CreatedBy),
        nameof(BaseAuditableEntity.LastModifiedAtUtc),
        nameof(BaseAuditableEntity.LastModifiedBy),
        nameof(BaseAuditableEntity.IsDeleted),
        nameof(BaseAuditableEntity.DeletedAtUtc),
        nameof(BaseAuditableEntity.DeletedBy),
        nameof(EvidenceRelation.LinkedAtUtc),
        nameof(EvidenceRelation.LinkedBy)
    };

    public AuditActionType Action { get; }
    public string? OldValues { get; }
    public string? NewValues { get; }
    public string? ChangedFields { get; }

    private EntitySnapshot(AuditActionType action, Dictionary<string, object?>? oldValues, Dictionary<string, object?>? newValues)
    {
        Action = action;
        OldValues = oldValues is null ? null : JsonSerializer.Serialize(oldValues);
        NewValues = newValues is null ? null : JsonSerializer.Serialize(newValues);
        // "Not tracked" (null) for whole-record entries, as documented on AuditLogDetailDto.
        ChangedFields = action == AuditActionType.Update ? string.Join(", ", newValues!.Keys) : null;
    }

    /// <summary>The record as it stands, described as newly created.</summary>
    public static EntitySnapshot Creation(EntityEntry<BaseAuditableEntity> entry) =>
        new(AuditActionType.Create, null, All(entry, current: true));

    /// <summary>Null when nothing a user would recognise as a change is being saved.</summary>
    public static EntitySnapshot? From(EntityEntry<BaseAuditableEntity> entry)
    {
        if (entry.State == EntityState.Added)
            return Creation(entry);

        if (entry.State == EntityState.Deleted)
            return new EntitySnapshot(AuditActionType.Delete, All(entry, current: false), null);

        // Records are soft-deleted, so a deletion reaches the database as an update.
        var deleted = entry.Property(e => e.IsDeleted);
        if (deleted.CurrentValue && !deleted.OriginalValue)
            return new EntitySnapshot(AuditActionType.Delete, All(entry, current: false), null);
        if (!deleted.CurrentValue && deleted.OriginalValue)
            return new EntitySnapshot(AuditActionType.DataRestored, null, All(entry, current: true));

        // Repositories call DbSet.Update(), which flags every column (and every loaded related
        // record) as modified. Comparing the values is the only reliable way to find real changes.
        var oldValues = new Dictionary<string, object?>();
        var newValues = new Dictionary<string, object?>();
        foreach (var property in AuditedProperties(entry))
        {
            var before = Normalize(property.OriginalValue);
            var after = Normalize(property.CurrentValue);
            if (Equals(before, after))
                continue;
            oldValues[property.Metadata.Name] = before;
            newValues[property.Metadata.Name] = after;
        }

        return newValues.Count == 0 ? null : new EntitySnapshot(AuditActionType.Update, oldValues, newValues);
    }

    private static Dictionary<string, object?> All(EntityEntry entry, bool current) =>
        AuditedProperties(entry)
            .Select(p => (p.Metadata.Name, Value: Normalize(current ? p.CurrentValue : p.OriginalValue)))
            .Where(p => p.Value is not null)
            .ToDictionary(p => p.Name, p => p.Value);

    private static IEnumerable<PropertyEntry> AuditedProperties(EntityEntry entry) =>
        entry.Properties.Where(p => !p.Metadata.IsShadowProperty() && !IgnoredFields.Contains(p.Metadata.Name));

    /// <summary>
    /// Enum values are stored by name, the convention of the existing entries; a code added by an
    /// administrator has no name and is stored as its number. Null and blank text are the same to a user.
    /// </summary>
    private static object? Normalize(object? value) => value switch
    {
        Enum e => e.ToString(),
        Geometry g => g.AsText(),
        string s when string.IsNullOrWhiteSpace(s) => null,
        _ => value
    };
}

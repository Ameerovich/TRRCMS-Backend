using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using TRRCMS.Domain.Common;
using TRRCMS.Domain.Entities;
using TRRCMS.Domain.Enums;

namespace TRRCMS.Infrastructure.Auditing;

/// <summary>
/// Records every change to buildings, property units, persons, claims and the records that belong
/// to them, whatever code path makes it (API edit, survey, package import, merge, cascade delete).
///
/// The entries are saved together with the data, in the same transaction: a change is never stored
/// without its entry, and a rolled-back change leaves no entry.
/// </summary>
public sealed class AuditCaptureInterceptor : SaveChangesInterceptor
{
    /// <summary>Audited record types, with the identifier users know each record by.</summary>
    private static readonly Dictionary<Type, (string Label, Func<object, string?> Identifier)> Audited = new()
    {
        [typeof(Building)] = ("building", e => ((Building)e).BuildingId),
        [typeof(BuildingDocument)] = ("building document", e => ((BuildingDocument)e).OriginalFileName),
        [typeof(PropertyUnit)] = ("property unit", e => ((PropertyUnit)e).UnitIdentifier),
        [typeof(Household)] = ("household", _ => null),
        [typeof(Person)] = ("person", e => ((Person)e).GetFullNameArabic()),
        [typeof(IdentificationDocument)] = ("identification document", e => ((IdentificationDocument)e).OriginalFileName),
        [typeof(PersonPropertyRelation)] = ("person-property relation", _ => null),
        [typeof(Claim)] = ("claim", e => ((Claim)e).ClaimNumber),
        [typeof(Evidence)] = ("document", e => ((Evidence)e).OriginalFileName),
        [typeof(EvidenceRelation)] = ("document link", _ => null)
    };

    private readonly AuditRequestContext _audit;
    private readonly List<AuditLog> _pending = new();

    /// <summary>Creation entries written by this request, by record id.</summary>
    private readonly Dictionary<Guid, AuditLog> _creations = new();

    public AuditCaptureInterceptor(AuditRequestContext audit)
    {
        _audit = audit;
    }

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Capture(eventData.Context!);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Capture(eventData.Context!);
        return ValueTask.FromResult(result);
    }

    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        Complete(eventData.Context!);
        return result;
    }

    public override ValueTask<int> SavedChangesAsync(
        SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        Complete(eventData.Context!);
        return ValueTask.FromResult(result);
    }

    public override void SaveChangesFailed(DbContextErrorEventData eventData) => Discard(eventData.Context!);

    public override Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        Discard(eventData.Context!);
        return Task.CompletedTask;
    }

    public override void SaveChangesCanceled(DbContextEventData eventData) => Discard(eventData.Context!);

    public override Task SaveChangesCanceledAsync(DbContextEventData eventData, CancellationToken cancellationToken = default)
    {
        Discard(eventData.Context!);
        return Task.CompletedTask;
    }

    private void Capture(DbContext context)
    {
        var changes = context.ChangeTracker.Entries<BaseAuditableEntity>()
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .Where(e => Audited.ContainsKey(e.Metadata.ClrType))
            .Select(e => (Entry: e, Snapshot: EntitySnapshot.From(e)))
            .Where(c => c.Snapshot is not null)
            .ToList();
        if (changes.Count == 0)
            return;

        // Handlers that log before saving have their entry waiting in this same save.
        var handlerEntries = context.ChangeTracker.Entries<AuditLog>()
            .Where(e => e.State == EntityState.Added && e.Entity.EntityId.HasValue)
            .GroupBy(e => (e.Entity.EntityType, e.Entity.EntityId!.Value))
            .ToDictionary(g => g.Key, g => g.Last().Entity);

        foreach (var (entry, snapshot) in changes)
        {
            var entityType = entry.Metadata.ClrType.Name;
            if (handlerEntries.TryGetValue((entityType, entry.Entity.Id), out var handlerEntry))
            {
                AttachChanges(handlerEntry, snapshot!, handlerEntry.OldValues, handlerEntry.NewValues);
                continue;
            }

            // Creating a record often takes several saves (a person is added, then placed in a
            // household). To the user that is one action, so the creation entry is completed.
            if (snapshot!.Action == AuditActionType.Update && _creations.TryGetValue(entry.Entity.Id, out var creation))
            {
                creation.SetChanges(null, EntitySnapshot.Creation(entry).NewValues, null);
                context.Update(creation);
                _pending.Add(creation);
                continue;
            }

            var log = CreateEntry(entry, snapshot, entityType);
            context.Add(log);
            _pending.Add(log);
        }
    }

    private AuditLog CreateEntry(EntityEntry<BaseAuditableEntity> entry, EntitySnapshot snapshot, string entityType)
    {
        var (label, identify) = Audited[entry.Metadata.ClrType];
        var identifier = identify(entry.Entity);
        var verb = snapshot.Action switch
        {
            AuditActionType.Create => "Created",
            AuditActionType.Delete => "Deleted",
            AuditActionType.DataRestored => "Restored",
            _ => "Updated"
        };

        var log = _audit.CreateEntry(
            snapshot.Action,
            string.IsNullOrWhiteSpace(identifier) ? $"{verb} {label}" : $"{verb} {label} {identifier}",
            entityType,
            entry.Entity.Id,
            identifier);
        log.SetChanges(snapshot.OldValues, snapshot.NewValues, snapshot.ChangedFields);
        return log;
    }

    private static void AttachChanges(AuditLog log, EntitySnapshot snapshot, string? handlerOld, string? handlerNew)
    {
        log.SetChanges(snapshot.OldValues, snapshot.NewValues, snapshot.ChangedFields);
        AuditSnapshotMerger.AddHandlerChanges(log, handlerOld, handlerNew);
    }

    private void Complete(DbContext context)
    {
        if (_pending.Count == 0)
            return;

        foreach (var log in _pending.Where(l => l.ActionType == AuditActionType.Create && l.EntityId.HasValue))
            _creations[log.EntityId!.Value] = log;

        // An import writes thousands of entries that nobody will describe; tracking them
        // would slow down every later save of the import.
        if (_audit.IsBulkOperation)
            Detach(context);
        else
            _audit.AddCaptured(_pending);

        _pending.Clear();
    }

    /// <summary>The data was not saved: drop the entries so a retry captures the change afresh.</summary>
    private void Discard(DbContext context)
    {
        Detach(context);
        _pending.Clear();
    }

    private void Detach(DbContext context)
    {
        foreach (var log in _pending)
            context.Entry(log).State = EntityState.Detached;
    }
}

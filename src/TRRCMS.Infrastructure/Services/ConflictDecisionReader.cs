using Microsoft.EntityFrameworkCore;
using TRRCMS.Application.Audit;
using TRRCMS.Application.Audit.Dtos;
using TRRCMS.Application.Common.Interfaces;
using TRRCMS.Domain.Entities;
using TRRCMS.Domain.Enums;
using TRRCMS.Infrastructure.Persistence;

namespace TRRCMS.Infrastructure.Services;

/// <inheritdoc />
public class ConflictDecisionReader : IConflictDecisionReader
{
    private static readonly AuditActionType[] DecisionActions = { AuditActionType.Merge, AuditActionType.ConflictResolved };

    private readonly ApplicationDbContext _context;

    public ConflictDecisionReader(ApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<Dictionary<Guid, ConflictDecisionDto>> GetForEntriesAsync(
        IReadOnlyCollection<AuditLog> entries, CancellationToken cancellationToken = default)
    {
        var conflictByEntry = entries
            .Where(e => IsDecision(e))
            .ToDictionary(e => e.Id, e => e.EntityId!.Value);

        // The changes a merge made carry the correlation id of the request that decided it
        var mergeChanges = entries
            .Where(e => e.CorrelationId.HasValue && AuditCauseData.Parse(e.AdditionalData).Cause == nameof(AuditCause.DuplicateMerge))
            .ToList();
        if (mergeChanges.Count > 0)
        {
            var correlationIds = mergeChanges.Select(e => e.CorrelationId).Distinct().ToList();
            var decisions = await _context.AuditLogs.AsNoTracking()
                .Where(a => correlationIds.Contains(a.CorrelationId)
                    && a.EntityType == nameof(ConflictResolution)
                    && a.EntityId != null
                    && DecisionActions.Contains(a.ActionType))
                .Select(a => new { CorrelationId = a.CorrelationId!.Value, ConflictId = a.EntityId!.Value })
                .ToListAsync(cancellationToken);
            var conflictByCorrelation = decisions
                .GroupBy(d => d.CorrelationId)
                .ToDictionary(g => g.Key, g => g.First().ConflictId);

            foreach (var entry in mergeChanges)
            {
                if (conflictByCorrelation.TryGetValue(entry.CorrelationId!.Value, out var conflictId))
                    conflictByEntry[entry.Id] = conflictId;
            }
        }

        if (conflictByEntry.Count == 0)
            return new Dictionary<Guid, ConflictDecisionDto>();

        var conflictIds = conflictByEntry.Values.Distinct().ToList();
        var conflicts = await _context.ConflictResolutions
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(c => conflictIds.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, ToDto, cancellationToken);

        return conflictByEntry
            .Where(e => conflicts.ContainsKey(e.Value))
            .ToDictionary(e => e.Key, e => conflicts[e.Value]);
    }

    private static bool IsDecision(AuditLog entry) =>
        entry.EntityType == nameof(ConflictResolution)
        && entry.EntityId.HasValue
        && DecisionActions.Contains(entry.ActionType);

    private static ConflictDecisionDto ToDto(ConflictResolution conflict) => new()
    {
        ConflictId = conflict.Id,
        ConflictNumber = conflict.ConflictNumber,
        Action = (int?)conflict.ResolutionAction,
        ActionName = conflict.ResolutionAction?.ToString(),
        ActionNameAr = conflict.ResolutionAction switch
        {
            ConflictResolutionAction.Merge => "دمج",
            ConflictResolutionAction.KeepBoth => "الاحتفاظ بكليهما",
            ConflictResolutionAction.KeepFirst => "الاحتفاظ بالأول",
            ConflictResolutionAction.KeepSecond => "الاحتفاظ بالثاني",
            ConflictResolutionAction.Ignored => "تم التجاهل",
            _ => null
        },
        Reason = conflict.ResolutionReason,
        Notes = conflict.ResolutionNotes,
        FirstEntityIdentifier = conflict.FirstEntityIdentifier,
        SecondEntityIdentifier = conflict.SecondEntityIdentifier
    };
}

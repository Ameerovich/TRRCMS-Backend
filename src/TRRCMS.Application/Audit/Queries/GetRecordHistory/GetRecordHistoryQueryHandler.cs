using MediatR;
using TRRCMS.Application.Audit.Dtos;
using TRRCMS.Application.Common.Exceptions;
using TRRCMS.Application.Common.Interfaces;
using TRRCMS.Application.Common.Models;
using TRRCMS.Domain.Entities;
using TRRCMS.Domain.Enums;

namespace TRRCMS.Application.Audit.Queries.GetRecordHistory;

public class GetRecordHistoryQueryHandler : IRequestHandler<GetRecordHistoryQuery, PagedResult<RecordHistoryEntryDto>>
{
    private const int MaxPageSize = 100;

    /// <summary>Server storage details and duplicate-handling flags; they mean nothing on a history screen.</summary>
    private static readonly HashSet<string> TechnicalFields = new(StringComparer.Ordinal)
    {
        nameof(Domain.Entities.Evidence.FilePath),
        nameof(Domain.Entities.Evidence.FileHash),
        nameof(PropertyUnit.UnitIdentifierAdjustedByKeepSeparate),
        nameof(Domain.Entities.Person.NationalIdClearedByKeepSeparate)
    };

    private readonly IRecordHistoryReader _historyReader;
    private readonly ICurrentUserService _currentUserService;
    private readonly IAuditValueDisplayService _valueDisplay;
    private readonly IConflictDecisionReader _conflictDecisions;

    public GetRecordHistoryQueryHandler(
        IRecordHistoryReader historyReader,
        ICurrentUserService currentUserService,
        IAuditValueDisplayService valueDisplay,
        IConflictDecisionReader conflictDecisions)
    {
        _historyReader = historyReader;
        _currentUserService = currentUserService;
        _valueDisplay = valueDisplay;
        _conflictDecisions = conflictDecisions;
    }

    public async Task<PagedResult<RecordHistoryEntryDto>> Handle(
        GetRecordHistoryQuery request, CancellationToken cancellationToken)
    {
        if (request.FromDate > request.ToDate)
            throw new ValidationException("fromDate must be earlier than or equal to toDate.");

        var query = request with
        {
            FromDate = AsUtc(request.FromDate),
            ToDate = AsUtc(request.ToDate),
            PageNumber = Math.Max(request.PageNumber, 1),
            PageSize = Math.Clamp(request.PageSize, 1, MaxPageSize)
        };

        var ownWorkOnly = await GetOwnWorkRestrictionAsync(query, cancellationToken);

        var (logs, totalCount) = await _historyReader.ReadAsync(query, ownWorkOnly, cancellationToken);

        var decisions = await _conflictDecisions.GetForEntriesAsync(logs, cancellationToken);
        var entries = logs.Select(log => ToDto(log, query)).ToList();
        foreach (var entry in entries)
            entry.ConflictDecision = decisions.GetValueOrDefault(entry.Id);

        await _valueDisplay.FillAsync(
            entries.SelectMany(e => e.Changes.Select(c => ((string?)e.EntityType, c))), cancellationToken);

        return new PagedResult<RecordHistoryEntryDto>(entries, totalCount, query.PageNumber, query.PageSize);
    }

    /// <summary>
    /// History follows the access to the record itself. A user limited to their own work (Desk Officer)
    /// sees every building and unit, but only the persons, claims and documents of their own surveys.
    /// Returns that user's id, or null for a user who sees everything.
    /// </summary>
    private async Task<Guid?> GetOwnWorkRestrictionAsync(GetRecordHistoryQuery query, CancellationToken cancellationToken)
    {
        var user = await _currentUserService.GetCurrentUserAsync(cancellationToken)
            ?? throw new UnauthorizedAccessException("User not authenticated");

        if (!await _historyReader.ExistsAsync(query.RecordType, query.RecordId, cancellationToken))
            throw new NotFoundException($"{query.RecordType} with ID {query.RecordId} not found");

        var viewAll = query.RecordType == AuditedRecordType.Claim ? Permission.Claims_ViewAll : Permission.Surveys_ViewAll;
        if (user.HasPermission(viewAll))
            return null;

        if (query.RecordType is AuditedRecordType.Person or AuditedRecordType.Claim
            && !await _historyReader.IsFromOwnWorkAsync(query.RecordType, query.RecordId, user.Id, cancellationToken))
        {
            throw new UnauthorizedAccessException("You can only view the history of records from your own surveys");
        }

        return user.Id;
    }

    private static RecordHistoryEntryDto ToDto(AuditLog log, GetRecordHistoryQuery query)
    {
        var cause = AuditCauseData.Parse(log.AdditionalData);

        return new RecordHistoryEntryDto
        {
            Id = log.Id,
            Timestamp = log.Timestamp,
            ActionType = (int)log.ActionType,
            ActionTypeName = log.ActionType.ToString(),
            ActionTypeNameAr = AuditActionLabel.Arabic(log.ActionType),
            Description = log.ActionDescription,
            UserId = log.UserId == Guid.Empty ? null : log.UserId,
            Username = log.Username,
            UserFullName = log.UserFullName,
            UserRole = log.UserRole,
            EntityType = log.EntityType ?? string.Empty,
            EntityId = log.EntityId,
            EntityIdentifier = log.EntityIdentifier,
            IsRelatedRecord = log.EntityId != query.RecordId,
            Cause = cause.Cause,
            ImportPackageNumber = cause.ImportPackageNumber,
            SourceApplication = log.SourceApplication,
            CorrelationId = log.CorrelationId,
            Changes = AuditChangeBuilder.Build(log.OldValues, log.NewValues)
                .Where(c => !TechnicalFields.Contains(c.Field))
                .ToList()
        };
    }

    /// <summary>Dates without an offset are UTC, like every date in the API; PostgreSQL rejects any other kind.</summary>
    private static DateTime? AsUtc(DateTime? value) => value?.Kind switch
    {
        null => null,
        DateTimeKind.Local => value.Value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value.Value, DateTimeKind.Utc)
    };
}

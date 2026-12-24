using MediatR;
using TRRCMS.Application.Audit.Dtos;
using TRRCMS.Application.Common.Models;

namespace TRRCMS.Application.Audit.Queries.GetRecordHistory;

/// <summary>Records that have their own history screen. Names match <c>AuditLog.EntityType</c>.</summary>
public enum AuditedRecordType
{
    Building,
    PropertyUnit,
    Person,
    Claim
}

/// <summary>
/// Change history of a building, property unit, person or claim, newest first.
/// </summary>
public record GetRecordHistoryQuery : IRequest<PagedResult<RecordHistoryEntryDto>>
{
    public AuditedRecordType RecordType { get; init; }
    public Guid RecordId { get; init; }

    /// <summary>Also return the changes of the documents and relations that belong to the record.</summary>
    public bool IncludeRelated { get; init; } = true;

    public DateTime? FromDate { get; init; }
    public DateTime? ToDate { get; init; }
    public int PageNumber { get; init; } = 1;
    public int PageSize { get; init; } = 50;
}

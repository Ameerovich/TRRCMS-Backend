using TRRCMS.Application.Audit.Queries.GetRecordHistory;
using TRRCMS.Domain.Entities;

namespace TRRCMS.Application.Common.Interfaces;

/// <summary>
/// Reads the audit entries of one record together with those of the records that belong to it.
/// Deleted records keep their history.
/// </summary>
public interface IRecordHistoryReader
{
    Task<bool> ExistsAsync(AuditedRecordType recordType, Guid recordId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether a person or claim comes from the user's own work: created by them, or part of one of their surveys.
    /// </summary>
    Task<bool> IsFromOwnWorkAsync(
        AuditedRecordType recordType, Guid recordId, Guid userId, CancellationToken cancellationToken = default);

    /// <param name="onlyFromSurveysOf">
    /// When set, relations and their documents are limited to the ones entered in this user's surveys.
    /// </param>
    Task<(List<AuditLog> Items, int TotalCount)> ReadAsync(
        GetRecordHistoryQuery query, Guid? onlyFromSurveysOf, CancellationToken cancellationToken = default);
}

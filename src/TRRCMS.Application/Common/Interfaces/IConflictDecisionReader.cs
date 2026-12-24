using TRRCMS.Application.Audit.Dtos;
using TRRCMS.Domain.Entities;

namespace TRRCMS.Application.Common.Interfaces;

/// <summary>
/// Finds the duplicate-review decision behind audit entries.
/// </summary>
public interface IConflictDecisionReader
{
    /// <summary>
    /// Decisions keyed by audit entry id. Covers the entry of the decision itself (merge or
    /// keep-separate) and the record changes a merge made. Other entries are absent.
    /// </summary>
    Task<Dictionary<Guid, ConflictDecisionDto>> GetForEntriesAsync(
        IReadOnlyCollection<AuditLog> entries, CancellationToken cancellationToken = default);
}

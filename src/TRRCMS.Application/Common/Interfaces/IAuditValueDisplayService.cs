using TRRCMS.Application.Audit.Dtos;

namespace TRRCMS.Application.Common.Interfaces;

/// <summary>
/// Turns the codes and record ids found in audit changes into text a user can read.
/// </summary>
public interface IAuditValueDisplayService
{
    /// <summary>
    /// Fill <see cref="AuditChangeDto.OldDisplay"/> and <see cref="AuditChangeDto.NewDisplay"/> in place.
    /// </summary>
    Task FillAsync(
        IEnumerable<(string? EntityType, AuditChangeDto Change)> changes,
        CancellationToken cancellationToken = default);
}

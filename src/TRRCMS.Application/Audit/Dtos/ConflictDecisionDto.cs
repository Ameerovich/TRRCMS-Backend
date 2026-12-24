namespace TRRCMS.Application.Audit.Dtos;

/// <summary>
/// The reviewer's decision on a pair of possible duplicates, and why it was taken.
/// Attached to the audit entries that decision produced.
/// </summary>
public class ConflictDecisionDto
{
    public Guid ConflictId { get; set; }
    public string ConflictNumber { get; set; } = string.Empty;

    /// <summary><c>ConflictResolutionAction</c> code: 2 = keep both, 3 = merge.</summary>
    public int? Action { get; set; }
    public string? ActionName { get; set; }
    public string? ActionNameAr { get; set; }

    public string? Reason { get; set; }
    public string? Notes { get; set; }

    public string? FirstEntityIdentifier { get; set; }
    public string? SecondEntityIdentifier { get; set; }
}

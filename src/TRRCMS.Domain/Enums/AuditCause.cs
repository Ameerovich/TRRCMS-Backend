namespace TRRCMS.Domain.Enums;

/// <summary>
/// System operation that produced an audited change. Absent for changes a user made by hand.
/// </summary>
public enum AuditCause
{
    /// <summary>Commit of a .uhc package collected on a tablet.</summary>
    PackageImport = 1,

    /// <summary>Administrator bulk load of reference buildings.</summary>
    BulkImport = 2,

    /// <summary>Resolution of a duplicate conflict by merging two records.</summary>
    DuplicateMerge = 3
}

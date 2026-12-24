using TRRCMS.Domain.Common;
using TRRCMS.Domain.Enums;

namespace TRRCMS.Domain.Entities;

/// <summary>
/// Audit Log entity - comprehensive audit trail for all system actions.
/// Tracks all changes with 10+ year retention requirement.
/// </summary>
public class AuditLog : BaseEntity
{
    /// <summary>
    /// Audit log entry number (sequential). Assigned by the database
    /// (sequence <c>audit_log_number_seq</c>) when the entry is inserted.
    /// </summary>
    public long AuditLogNumber { get; private set; }

    /// <summary>
    /// Timestamp when action occurred (UTC)
    /// </summary>
    public DateTime Timestamp { get; private set; }
    /// <summary>
    /// Type of action performed (Create, Update, Delete, Login, etc.)
    /// </summary>
    public AuditActionType ActionType { get; private set; }

    /// <summary>
    /// Human-readable description of the action
    /// </summary>
    public string ActionDescription { get; private set; }

    /// <summary>
    /// Result of the action (Success, Failed, Partial)
    /// </summary>
    public string ActionResult { get; private set; }
    /// <summary>
    /// User who performed the action
    /// </summary>
    public Guid UserId { get; private set; }

    /// <summary>
    /// Username at the time of action
    /// </summary>
    public string Username { get; private set; }

    /// <summary>
    /// User's role at the time of action
    /// </summary>
    public string UserRole { get; private set; }

    /// <summary>
    /// Full name of user (for historical record)
    /// </summary>
    public string UserFullName { get; private set; }
    /// <summary>
    /// Type of entity affected (e.g., "Claim", "Building", "Person")
    /// </summary>
    public string? EntityType { get; private set; }

    /// <summary>
    /// ID of the entity affected
    /// </summary>
    public Guid? EntityId { get; private set; }

    /// <summary>
    /// Human-readable identifier of entity (e.g., Claim Number, Building ID)
    /// </summary>
    public string? EntityIdentifier { get; private set; }
    /// <summary>
    /// Previous state/value (before change) stored as JSON
    /// For Update actions
    /// </summary>
    public string? OldValues { get; private set; }

    /// <summary>
    /// New state/value (after change) stored as JSON
    /// For Create and Update actions
    /// </summary>
    public string? NewValues { get; private set; }

    /// <summary>
    /// Specific fields that were changed (comma-separated)
    /// </summary>
    public string? ChangedFields { get; private set; }
    /// <summary>
    /// IP address from which action was performed
    /// </summary>
    public string? IpAddress { get; private set; }

    /// <summary>
    /// User agent (browser/app information)
    /// </summary>
    public string? UserAgent { get; private set; }

    /// <summary>
    /// Source application (Mobile, Desktop, API)
    /// </summary>
    public string? SourceApplication { get; private set; }

    /// <summary>
    /// Device ID (for mobile/tablet actions)
    /// </summary>
    public string? DeviceId { get; private set; }

    /// <summary>
    /// Session ID
    /// </summary>
    public string? SessionId { get; private set; }
    /// <summary>
    /// Additional contextual information stored as JSON
    /// E.g., import package details, export parameters, etc.
    /// </summary>
    public string? AdditionalData { get; private set; }

    /// <summary>
    /// Error message if action failed
    /// </summary>
    public string? ErrorMessage { get; private set; }

    /// <summary>
    /// Stack trace if action failed (for debugging)
    /// </summary>
    public string? StackTrace { get; private set; }
    /// <summary>
    /// Correlation ID to group related actions
    /// E.g., all changes in a single import operation
    /// </summary>
    public Guid? CorrelationId { get; private set; }

    /// <summary>
    /// Parent audit log ID (for nested/related actions)
    /// </summary>
    public Guid? ParentAuditLogId { get; private set; }
    /// <summary>
    /// Indicates if this is a security-sensitive action
    /// </summary>
    public bool IsSecuritySensitive { get; private set; }

    /// <summary>
    /// Indicates if this action requires legal retention
    /// </summary>
    public bool RequiresLegalRetention { get; private set; }

    /// <summary>
    /// Retention end date (for legal hold requirements)
    /// Minimum 10 years from claim closure
    /// </summary>
    public DateTime? RetentionEndDate { get; private set; }
    /// <summary>
    /// Parent audit log (if applicable)
    /// </summary>
    public virtual AuditLog? ParentAuditLog { get; private set; }

    // Note: User would be from User entity
    // public virtual User User { get; private set; } = null!;
    /// <summary>
    /// EF Core constructor
    /// </summary>
    private AuditLog() : base()
    {
        ActionDescription = string.Empty;
        ActionResult = "Success";
        Username = string.Empty;
        UserRole = string.Empty;
        UserFullName = string.Empty;
        Timestamp = DateTime.UtcNow;
    }

    /// <summary>
    /// Create new audit log entry. Display texts are cut to their column length:
    /// a long file name must never cost us the audit entry.
    /// </summary>
    public static AuditLog Create(
        AuditActionType actionType,
        string actionDescription,
        Guid userId,
        string username,
        string userRole,
        string userFullName,
        string? entityType,
        Guid? entityId,
        string? entityIdentifier,
        string? oldValues,
        string? newValues,
        string? changedFields,
        string actionResult = "Success")
    {
        var auditLog = new AuditLog
        {
            Timestamp = DateTime.UtcNow,
            ActionType = actionType,
            ActionDescription = Truncate(actionDescription, 1000)!,
            ActionResult = actionResult,
            UserId = userId,
            Username = Truncate(username, 50)!,
            UserRole = Truncate(userRole, 50)!,
            UserFullName = Truncate(userFullName, 200)!,
            EntityType = entityType,
            EntityId = entityId,
            EntityIdentifier = Truncate(entityIdentifier, 100),
            OldValues = oldValues,
            NewValues = newValues,
            ChangedFields = Truncate(changedFields, 1000),
            IsSecuritySensitive = IsSecuritySensitiveAction(actionType),
            RequiresLegalRetention = RequiresLegalRetentionCheck(actionType, entityType)
        };

        // Set retention end date (10 years for legal retention)
        if (auditLog.RequiresLegalRetention)
        {
            auditLog.RetentionEndDate = DateTime.UtcNow.AddYears(10);
        }

        return auditLog;
    }
    /// <summary>
    /// Give an automatically captured entry the business meaning its command handler knows
    /// (e.g. "Finalized", the reason for the change) without writing a second entry.
    /// </summary>
    public void Describe(
        AuditActionType actionType,
        string actionDescription,
        string? entityIdentifier)
    {
        ActionType = actionType;
        ActionDescription = Truncate(actionDescription, 1000)!;
        if (!string.IsNullOrWhiteSpace(entityIdentifier))
            EntityIdentifier = Truncate(entityIdentifier, 100);

        IsSecuritySensitive = IsSecuritySensitiveAction(actionType);
        RequiresLegalRetention = RequiresLegalRetentionCheck(actionType, EntityType);
        if (RequiresLegalRetention)
            RetentionEndDate ??= Timestamp.AddYears(10);
    }

    /// <summary>
    /// Set the field-level before/after values of the change.
    /// </summary>
    public void SetChanges(string? oldValues, string? newValues, string? changedFields)
    {
        OldValues = oldValues;
        NewValues = newValues;
        ChangedFields = Truncate(changedFields, 1000);
    }

    /// <summary>
    /// Set request context information
    /// </summary>
    public void SetRequestContext(
        string? ipAddress,
        string? userAgent,
        string? sourceApplication,
        string? deviceId,
        string? sessionId)
    {
        IpAddress = Truncate(ipAddress, 50);
        UserAgent = Truncate(userAgent, 500);
        SourceApplication = Truncate(sourceApplication, 50);
        DeviceId = Truncate(deviceId, 100);
        SessionId = Truncate(sessionId, 100);
    }

    /// <summary>
    /// Set correlation ID for grouping related actions
    /// </summary>
    public void SetCorrelation(Guid correlationId, Guid? parentAuditLogId = null)
    {
        CorrelationId = correlationId;
        ParentAuditLogId = parentAuditLogId;
    }

    /// <summary>
    /// Add additional context data
    /// </summary>
    public void SetAdditionalData(string additionalDataJson)
    {
        AdditionalData = additionalDataJson;
    }

    /// <summary>
    /// Record error information for failed actions
    /// </summary>
    public void RecordError(string errorMessage, string? stackTrace = null)
    {
        ActionResult = "Failed";
        ErrorMessage = Truncate(errorMessage, 2000);
        StackTrace = stackTrace;
    }

    /// <summary>
    /// Extend retention period (for legal hold)
    /// </summary>
    public void ExtendRetention(DateTime newRetentionEndDate)
    {
        if (newRetentionEndDate > (RetentionEndDate ?? DateTime.MinValue))
        {
            RetentionEndDate = newRetentionEndDate;
        }
    }
    /// <summary>
    /// Check if action type is security-sensitive
    /// </summary>
    private static bool IsSecuritySensitiveAction(AuditActionType actionType)
    {
        return actionType switch
        {
            AuditActionType.Login => true,
            AuditActionType.Logout => true,
            AuditActionType.LoginFailed => true,
            AuditActionType.PasswordChange => true,
            AuditActionType.PasswordReset => true,
            AuditActionType.PasswordResetRequested => true,
            AuditActionType.PermissionGranted => true,
            AuditActionType.PermissionRevoked => true,
            AuditActionType.AccessDenied => true,
            AuditActionType.UserCreated => true,
            AuditActionType.UserDeactivated => true,
            AuditActionType.RoleAssigned => true,
            AuditActionType.ConfigurationChange => true,
            _ => false
        };
    }

    /// <summary>
    /// Check if action requires legal retention
    /// </summary>
    private static bool RequiresLegalRetentionCheck(AuditActionType actionType, string? entityType)
    {
        // Claims and certificates require 10+ year retention
        if (entityType == "Claim" || entityType == "Certificate")
            return true;

        // Certain action types always require legal retention
        return actionType switch
        {
            AuditActionType.Approve => true,
            AuditActionType.Reject => true,
            AuditActionType.CertificateIssued => true,
            AuditActionType.CertificateVoided => true,
            AuditActionType.Merge => true,
            _ => false
        };
    }

    private static string? Truncate(string? value, int maxLength) =>
        value is null || value.Length <= maxLength ? value : value[..maxLength];
}

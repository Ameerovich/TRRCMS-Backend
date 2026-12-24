using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using TRRCMS.Application.Audit;
using TRRCMS.Domain.Entities;
using TRRCMS.Domain.Enums;

namespace TRRCMS.Infrastructure.Auditing;

/// <summary>
/// Who is acting, from where, and why — for the current request scope.
/// Also remembers the entries captured so far, so a command handler's own log call can
/// describe the captured entry instead of adding a duplicate.
///
/// Reads the JWT claims directly (not ICurrentUserService) because the DbContext depends
/// on this class and ICurrentUserService depends on the DbContext.
/// </summary>
public sealed class AuditRequestContext
{
    private const string System = "System";

    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly List<AuditLog> _captured = new();

    public AuditRequestContext(IHttpContextAccessor httpContextAccessor)
    {
        _httpContextAccessor = httpContextAccessor;
    }

    /// <summary>Groups every entry written by the same request.</summary>
    public Guid CorrelationId { get; set; } = Guid.NewGuid();

    private AuditCause? Cause { get; set; }
    private string? ImportPackageNumber { get; set; }

    /// <summary>Entries of a bulk operation are never described one by one, so they need not stay tracked.</summary>
    public bool IsBulkOperation => Cause is AuditCause.PackageImport or AuditCause.BulkImport;

    /// <summary>
    /// Mark the changes made by this request as the result of a system operation rather than
    /// a manual edit (package import, duplicate merge…).
    /// </summary>
    public void SetCause(AuditCause cause, string? importPackageNumber = null)
    {
        Cause = cause;
        ImportPackageNumber = importPackageNumber;
    }

    private HttpContext? Http => _httpContextAccessor.HttpContext;

    private string? Claim(string type) => Http?.User.FindFirst(type)?.Value;

    /// <summary>Create an entry for the acting user, stamped with the request information.</summary>
    public AuditLog CreateEntry(
        AuditActionType actionType,
        string description,
        string? entityType,
        Guid? entityId,
        string? entityIdentifier)
    {
        var isUser = Guid.TryParse(Claim(ClaimTypes.NameIdentifier) ?? Claim("sub"), out var userId);
        var username = isUser ? Claim(ClaimTypes.Name) ?? string.Empty : System;

        var entry = AuditLog.Create(
            actionType: actionType,
            actionDescription: description + CauseSuffix(),
            userId: isUser ? userId : Guid.Empty,
            username: username,
            userRole: isUser ? Claim(ClaimTypes.Role) ?? string.Empty : System,
            userFullName: isUser ? Claim("full_name_arabic") ?? username : System,
            entityType: entityType,
            entityId: entityId,
            entityIdentifier: entityIdentifier,
            oldValues: null,
            newValues: null,
            changedFields: null);

        Stamp(entry);

        if (Cause.HasValue)
            entry.SetAdditionalData(new AuditCauseData(Cause.Value.ToString(), ImportPackageNumber).ToJson());

        return entry;
    }

    /// <summary>Attach the request information (address, application, device, correlation) to an entry.</summary>
    public void Stamp(AuditLog entry)
    {
        entry.SetRequestContext(
            ipAddress: Http?.Connection.RemoteIpAddress?.ToString() ?? System,
            userAgent: null,
            sourceApplication: Http is null ? System : NullIfBlank(Http.Request.Headers["X-Source-Application"]),
            deviceId: Claim("device_id"),
            sessionId: null);
        entry.SetCorrelation(CorrelationId);
    }

    public void AddCaptured(IEnumerable<AuditLog> entries) => _captured.AddRange(entries.Except(_captured));

    /// <summary>
    /// Take the captured entry a handler's log call refers to. An entry can be taken once.
    /// Prefers the same kind of action, then the most recent change to the record. An update
    /// never takes a creation entry: the record of who created it must survive.
    /// </summary>
    public AuditLog? TakeCaptured(AuditActionType actionType, string? entityType, Guid? entityId)
    {
        var candidates = _captured
            .Where(a => a.EntityType == entityType && a.EntityId == entityId)
            .Where(a => !(actionType == AuditActionType.Update && a.ActionType == AuditActionType.Create))
            .ToList();
        var match = candidates.LastOrDefault(a => a.ActionType == actionType) ?? candidates.LastOrDefault();
        if (match is not null)
            _captured.Remove(match);
        return match;
    }

    private string CauseSuffix() => Cause switch
    {
        AuditCause.PackageImport => $" (import of package {ImportPackageNumber})",
        AuditCause.BulkImport => " (bulk import)",
        AuditCause.DuplicateMerge => " (merge of duplicate records)",
        _ => string.Empty
    };

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}

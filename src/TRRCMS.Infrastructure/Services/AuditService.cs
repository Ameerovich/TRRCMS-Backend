using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TRRCMS.Application.Audit.Dtos;
using TRRCMS.Application.Common.Interfaces;
using TRRCMS.Domain.Entities;
using TRRCMS.Domain.Enums;
using TRRCMS.Infrastructure.Auditing;
using TRRCMS.Infrastructure.Persistence;

namespace TRRCMS.Infrastructure.Services;

/// <summary>
/// Implementation of audit logging service
/// Provides comprehensive tracking of all system actions
/// </summary>
public class AuditService : IAuditService
{
    private readonly ApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly AuditRequestContext _auditContext;
    private readonly ILogger<AuditService> _logger;

    public AuditService(
        ApplicationDbContext context,
        ICurrentUserService currentUserService,
        AuditRequestContext auditContext,
        ILogger<AuditService> logger)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _currentUserService = currentUserService ?? throw new ArgumentNullException(nameof(currentUserService));
        _auditContext = auditContext ?? throw new ArgumentNullException(nameof(auditContext));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc/>
    public async Task LogActionAsync(
        AuditActionType actionType,
        string actionDescription,
        string? entityType = null,
        Guid? entityId = null,
        string? entityIdentifier = null,
        string? oldValues = null,
        string? newValues = null,
        string? changedFields = null,
        CancellationToken cancellationToken = default)
    {
        AuditLog? auditLog = null;
        try
        {
            // The change itself was already recorded when it was saved: describe that entry.
            var captured = _auditContext.TakeCaptured(actionType, entityType, entityId);
            if (captured is not null && _context.Entry(captured).State == EntityState.Unchanged)
            {
                auditLog = captured;
                auditLog.Describe(actionType, actionDescription, entityIdentifier);
                AuditSnapshotMerger.AddHandlerChanges(auditLog, oldValues, newValues);
            }
            else
            {
                auditLog = await CreateEntryAsync(
                    actionType, actionDescription, entityType, entityId, entityIdentifier, "Success", cancellationToken);
                auditLog.SetChanges(oldValues, newValues, changedFields);
                _context.AuditLogs.Add(auditLog);
            }

            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            // Audit logging must never break the main operation, but a lost entry must be visible.
            _logger.LogError(ex, "Failed to write audit entry {ActionType} for {EntityType} {EntityId}",
                actionType, entityType, entityId);
            Forget(auditLog);
        }
    }

    /// <inheritdoc/>
    public async Task LogFailedActionAsync(
        AuditActionType actionType,
        string actionDescription,
        string errorMessage,
        string? stackTrace = null,
        string? entityType = null,
        Guid? entityId = null,
        CancellationToken cancellationToken = default)
    {
        AuditLog? auditLog = null;
        try
        {
            auditLog = await CreateEntryAsync(
                actionType, actionDescription, entityType, entityId, null, "Failed", cancellationToken);
            auditLog.RecordError(errorMessage, stackTrace);

            _context.AuditLogs.Add(auditLog);
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to write failed-action audit entry {ActionType} for {EntityType} {EntityId}",
                actionType, entityType, entityId);
            Forget(auditLog);
        }
    }

    private async Task<AuditLog> CreateEntryAsync(
        AuditActionType actionType,
        string actionDescription,
        string? entityType,
        Guid? entityId,
        string? entityIdentifier,
        string actionResult,
        CancellationToken cancellationToken)
    {
        var user = await _currentUserService.GetCurrentUserAsync(cancellationToken);

        var auditLog = AuditLog.Create(
            actionType: actionType,
            actionDescription: actionDescription,
            userId: user?.Id ?? Guid.Empty,
            username: user?.Username ?? "System",
            userRole: user?.Role.ToString() ?? "System",
            userFullName: user is null ? "System" : user.FullNameArabic ?? user.Username,
            entityType: entityType,
            entityId: entityId,
            entityIdentifier: entityIdentifier,
            oldValues: null,
            newValues: null,
            changedFields: null,
            actionResult: actionResult);

        _auditContext.Stamp(auditLog);
        return auditLog;
    }

    /// <summary>Stop tracking an entry that could not be saved, or every later save would retry it and fail.</summary>
    private void Forget(AuditLog? auditLog)
    {
        if (auditLog is not null)
            _context.Entry(auditLog).State = EntityState.Detached;
    }

    /// <inheritdoc/>
    public async Task LogSecurityActionAsync(
        AuditActionType actionType,
        string actionDescription,
        bool isSecuritySensitive = true,
        CancellationToken cancellationToken = default)
    {
        // Security actions use the same logging but are flagged as sensitive
        await LogActionAsync(
            actionType: actionType,
            actionDescription: actionDescription,
            entityType: null,
            entityId: null,
            entityIdentifier: null,
            oldValues: null,
            newValues: null,
            changedFields: null,
            cancellationToken: cancellationToken
        );
    }

    /// <inheritdoc/>
    public async Task<List<AuditLog>> GetEntityHistoryAsync(
        string entityType,
        Guid entityId,
        CancellationToken cancellationToken = default)
    {
        return await _context.AuditLogs
            .Where(a => a.EntityType == entityType && a.EntityId == entityId)
            .OrderByDescending(a => a.Timestamp)
            .ToListAsync(cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<List<AuditLog>> GetUserRecentActivityAsync(
        Guid userId,
        int count = 50,
        CancellationToken cancellationToken = default)
    {
        return await _context.AuditLogs
            .Where(a => a.UserId == userId)
            .OrderByDescending(a => a.Timestamp)
            .Take(count)
            .ToListAsync(cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<List<AuditLog>> GetAuditLogsAsync(
        DateTime? fromDate = null,
        DateTime? toDate = null,
        Guid? userId = null,
        string? entityType = null,
        AuditActionType? actionType = null,
        int pageNumber = 1,
        int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        var query = _context.AuditLogs.AsQueryable();

        if (fromDate.HasValue)
            query = query.Where(a => a.Timestamp >= fromDate.Value);

        if (toDate.HasValue)
            query = query.Where(a => a.Timestamp <= toDate.Value);

        if (userId.HasValue)
            query = query.Where(a => a.UserId == userId.Value);

        if (!string.IsNullOrWhiteSpace(entityType))
            query = query.Where(a => a.EntityType == entityType);

        if (actionType.HasValue)
            query = query.Where(a => a.ActionType == actionType.Value);

        return await query
            .OrderByDescending(a => a.Timestamp)
            .Skip((pageNumber - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<(List<AuditLog> Items, int TotalCount)> QueryAuditLogsAsync(
        DateTime? fromDate,
        DateTime? toDate,
        Guid? userId,
        string? usernameContains,
        string? entityType,
        IReadOnlyCollection<AuditActionType>? actionTypes,
        string? actionResult,
        bool? isSecuritySensitive,
        int pageNumber,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        var query = _context.AuditLogs.AsNoTracking().AsQueryable();

        if (fromDate.HasValue)
            query = query.Where(a => a.Timestamp >= fromDate.Value);

        if (toDate.HasValue)
            query = query.Where(a => a.Timestamp <= toDate.Value);

        if (userId.HasValue)
            query = query.Where(a => a.UserId == userId.Value);

        if (!string.IsNullOrWhiteSpace(usernameContains))
        {
            var needle = usernameContains.Trim().ToLower();
            query = query.Where(a =>
                a.Username.ToLower().Contains(needle) ||
                a.UserFullName.ToLower().Contains(needle));
        }

        if (!string.IsNullOrWhiteSpace(entityType))
            query = query.Where(a => a.EntityType == entityType);

        if (actionTypes != null && actionTypes.Count > 0)
        {
            var typeList = actionTypes.ToList();
            query = query.Where(a => typeList.Contains(a.ActionType));
        }

        if (!string.IsNullOrWhiteSpace(actionResult))
            query = query.Where(a => a.ActionResult == actionResult);

        if (isSecuritySensitive.HasValue)
            query = query.Where(a => a.IsSecuritySensitive == isSecuritySensitive.Value);

        var totalCount = await query.CountAsync(cancellationToken);

        var items = await query
            .OrderByDescending(a => a.Timestamp)
            .ThenByDescending(a => a.AuditLogNumber)
            .Skip((pageNumber - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        return (items, totalCount);
    }

    /// <inheritdoc/>
    public async Task<AuditStatsDto> GetAuditStatsAsync(
        DateTime? fromDate,
        DateTime? toDate,
        int topUsersLimit,
        CancellationToken cancellationToken = default)
    {
        var windowEnd = toDate ?? DateTime.UtcNow;
        var windowStart = fromDate ?? windowEnd.AddDays(-7);
        var topLimit = Math.Clamp(topUsersLimit, 1, 50);

        var baseQuery = _context.AuditLogs
            .AsNoTracking()
            .Where(a => a.Timestamp >= windowStart && a.Timestamp <= windowEnd);

        var totalActions = await baseQuery.CountAsync(cancellationToken);

        var byActionResult = await baseQuery
            .GroupBy(a => a.ActionResult)
            .Select(g => new { Key = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);

        var byActionType = await baseQuery
            .GroupBy(a => a.ActionType)
            .Select(g => new { Key = (int)g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);

        var byEntityType = await baseQuery
            .Where(a => a.EntityType != null)
            .GroupBy(a => a.EntityType!)
            .Select(g => new { Key = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);

        var uniqueUsers = await baseQuery
            .Where(a => a.UserId != Guid.Empty)
            .Select(a => a.UserId)
            .Distinct()
            .CountAsync(cancellationToken);

        var securitySensitive = await baseQuery
            .CountAsync(a => a.IsSecuritySensitive, cancellationToken);

        var topUsers = await baseQuery
            .Where(a => a.UserId != Guid.Empty)
            .GroupBy(a => new { a.UserId, a.Username, a.UserFullName })
            .Select(g => new AuditTopUserDto
            {
                UserId = g.Key.UserId,
                Username = g.Key.Username,
                UserFullName = g.Key.UserFullName,
                ActionCount = g.Count()
            })
            .OrderByDescending(u => u.ActionCount)
            .Take(topLimit)
            .ToListAsync(cancellationToken);

        return new AuditStatsDto
        {
            WindowStart = windowStart,
            WindowEnd = windowEnd,
            TotalActions = totalActions,
            ByActionResult = byActionResult.ToDictionary(x => x.Key ?? string.Empty, x => x.Count),
            ByActionType = byActionType.ToDictionary(x => x.Key.ToString(), x => x.Count),
            ByEntityType = byEntityType.ToDictionary(x => x.Key, x => x.Count),
            UniqueUsers = uniqueUsers,
            SecuritySensitive = securitySensitive,
            TopUsers = topUsers
        };
    }

    /// <inheritdoc/>
    public void SetCorrelationId(Guid correlationId) => _auditContext.CorrelationId = correlationId;

    /// <inheritdoc/>
    public void ClearCorrelationId() => _auditContext.CorrelationId = Guid.NewGuid();
}

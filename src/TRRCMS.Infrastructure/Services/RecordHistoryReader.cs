using Microsoft.EntityFrameworkCore;
using TRRCMS.Application.Audit.Queries.GetRecordHistory;
using TRRCMS.Application.Common.Interfaces;
using TRRCMS.Domain.Common;
using TRRCMS.Domain.Entities;
using TRRCMS.Infrastructure.Persistence;

namespace TRRCMS.Infrastructure.Services;

/// <inheritdoc />
public class RecordHistoryReader : IRecordHistoryReader
{
    private readonly ApplicationDbContext _context;

    public RecordHistoryReader(ApplicationDbContext context)
    {
        _context = context;
    }

    /// <summary>History includes deleted records, which the global query filter hides.</summary>
    private IQueryable<T> All<T>() where T : BaseAuditableEntity =>
        _context.Set<T>().IgnoreQueryFilters().AsNoTracking();

    public Task<bool> ExistsAsync(AuditedRecordType recordType, Guid recordId, CancellationToken cancellationToken = default) =>
        recordType switch
        {
            AuditedRecordType.Building => All<Building>().AnyAsync(b => b.Id == recordId, cancellationToken),
            AuditedRecordType.PropertyUnit => All<PropertyUnit>().AnyAsync(u => u.Id == recordId, cancellationToken),
            AuditedRecordType.Person => All<Person>().AnyAsync(p => p.Id == recordId, cancellationToken),
            AuditedRecordType.Claim => All<Claim>().AnyAsync(c => c.Id == recordId, cancellationToken),
            _ => throw new ArgumentOutOfRangeException(nameof(recordType), recordType, null)
        };

    public async Task<bool> IsFromOwnWorkAsync(
        AuditedRecordType recordType, Guid recordId, Guid userId, CancellationToken cancellationToken = default)
    {
        var ownSurveys = OwnSurveys(userId);

        if (recordType == AuditedRecordType.Claim)
        {
            return await All<Claim>().AnyAsync(c => c.Id == recordId
                && (c.CreatedBy == userId
                    || c.SubmittedByUserId == userId
                    || ownSurveys.Any(s => s.Id == c.OriginatingSurveyId || s.ClaimId == c.Id)),
                cancellationToken);
        }

        return await All<Person>().AnyAsync(p => p.Id == recordId
            && (p.CreatedBy == userId
                || ownSurveys.Any(s => s.ContactPersonId == p.Id)
                || All<PersonPropertyRelation>().Any(r => r.PersonId == p.Id && ownSurveys.Any(s => s.Id == r.SurveyId))),
            cancellationToken);
    }

    public async Task<(List<AuditLog> Items, int TotalCount)> ReadAsync(
        GetRecordHistoryQuery query, Guid? onlyFromSurveysOf, CancellationToken cancellationToken = default)
    {
        var related = query.IncludeRelated
            ? await GetRelatedRecordsAsync(query.RecordType, query.RecordId, onlyFromSurveysOf, cancellationToken)
            : new List<RelatedRecord>();

        // Record ids are unique across tables, so the two lists need no pairing; filtering by type
        // as well lets PostgreSQL use the (EntityType, EntityId) index.
        var types = related.Select(r => r.EntityType).Append(query.RecordType.ToString()).Distinct().ToList();
        var ids = related.Select(r => r.Id).Append(query.RecordId).Distinct().ToList();

        var entries = _context.AuditLogs.AsNoTracking()
            .Where(a => types.Contains(a.EntityType!) && ids.Contains(a.EntityId!.Value));

        if (query.FromDate.HasValue)
            entries = entries.Where(a => a.Timestamp >= query.FromDate.Value);
        if (query.ToDate.HasValue)
            entries = entries.Where(a => a.Timestamp <= query.ToDate.Value);

        var totalCount = await entries.CountAsync(cancellationToken);
        var items = await entries
            .OrderByDescending(a => a.Timestamp)
            .ThenByDescending(a => a.AuditLogNumber)
            .Skip((query.PageNumber - 1) * query.PageSize)
            .Take(query.PageSize)
            .ToListAsync(cancellationToken);

        return (items, totalCount);
    }

    private sealed record RelatedRecord(string EntityType, Guid Id);

    private async Task<List<RelatedRecord>> GetRelatedRecordsAsync(
        AuditedRecordType recordType, Guid recordId, Guid? onlyFromSurveysOf, CancellationToken cancellationToken)
    {
        var related = new List<RelatedRecord>();

        async Task AddAsync<T>(IQueryable<T> records) where T : BaseAuditableEntity
        {
            var ids = await records.Select(r => r.Id).ToListAsync(cancellationToken);
            related.AddRange(ids.Select(id => new RelatedRecord(typeof(T).Name, id)));
        }

        var relations = All<PersonPropertyRelation>();
        if (onlyFromSurveysOf.HasValue)
        {
            var ownSurveys = OwnSurveys(onlyFromSurveysOf.Value);
            relations = relations.Where(r => r.CreatedBy == onlyFromSurveysOf || ownSurveys.Any(s => s.Id == r.SurveyId));
        }

        switch (recordType)
        {
            case AuditedRecordType.Building:
                await AddAsync(All<BuildingDocument>().Where(d => d.BuildingId == recordId));
                return related;

            case AuditedRecordType.PropertyUnit:
                await AddAsync(All<Household>().Where(h => h.PropertyUnitId == recordId));
                relations = relations.Where(r => r.PropertyUnitId == recordId);
                break;

            case AuditedRecordType.Person:
                await AddAsync(All<IdentificationDocument>().Where(d => d.PersonId == recordId));
                relations = relations.Where(r => r.PersonId == recordId);
                break;

            case AuditedRecordType.Claim:
                await AddAsync(All<Evidence>().Where(e => e.ClaimId == recordId));
                relations = relations.Where(r => All<Claim>().Any(c => c.Id == recordId
                    && c.PrimaryClaimantId == r.PersonId && c.PropertyUnitId == r.PropertyUnitId));
                break;
        }

        var links = All<EvidenceRelation>().Where(l => relations.Any(r => r.Id == l.PersonPropertyRelationId));
        await AddAsync(relations);
        await AddAsync(links);
        await AddAsync(All<Evidence>().Where(e => links.Any(l => l.EvidenceId == e.Id)));

        return related;
    }

    private IQueryable<Survey> OwnSurveys(Guid userId) => All<Survey>().Where(s => s.FieldCollectorId == userId);
}

using TRRCMS.Domain.Entities;

namespace TRRCMS.Application.Common.Interfaces;

/// <summary>
/// Repository interface for PersonPropertyRelation entity operations
/// </summary>
public interface IPersonPropertyRelationRepository
{
    Task<PersonPropertyRelation?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
    Task<PersonPropertyRelation?> GetByIdWithEvidencesAsync(Guid id, CancellationToken cancellationToken = default);
    Task<IEnumerable<PersonPropertyRelation>> GetAllAsync(CancellationToken cancellationToken = default);
    Task<IEnumerable<PersonPropertyRelation>> GetByPersonIdAsync(Guid personId, CancellationToken cancellationToken = default);
    Task<IEnumerable<PersonPropertyRelation>> GetByPropertyUnitIdAsync(Guid propertyUnitId, CancellationToken cancellationToken = default);
    Task<IEnumerable<PersonPropertyRelation>> GetByPropertyUnitIdWithEvidencesAsync(Guid propertyUnitId, CancellationToken cancellationToken = default);
    Task<IEnumerable<PersonPropertyRelation>> GetBySurveyIdWithEvidencesAsync(Guid surveyId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Relations recorded by a survey on a unit, with their evidence. Leaves out those of other
    /// surveys on the same unit.
    /// </summary>
    Task<List<PersonPropertyRelation>> GetForSurveyAsync(Guid surveyId, Guid propertyUnitId, CancellationToken cancellationToken = default);

    Task<IEnumerable<PersonPropertyRelation>> GetActiveRelationsByPersonIdAsync(Guid personId, CancellationToken cancellationToken = default);
    /// <summary>
    /// Of the given persons, those with at least one active relation (i.e. rights claimants),
    /// optionally restricted to one property unit.
    /// </summary>
    Task<HashSet<Guid>> GetPersonIdsWithActiveRelationsAsync(
        IEnumerable<Guid> personIds, Guid? propertyUnitId = null, CancellationToken cancellationToken = default);
    /// <summary>
    /// Every non-deleted relation of a person on a unit (a person may hold several, e.g. owner and occupant). Tracked.
    /// </summary>
    Task<List<PersonPropertyRelation>> GetAllByPersonAndPropertyUnitAsync(
        Guid personId, Guid propertyUnitId, CancellationToken cancellationToken = default);
    Task<bool> ExistsAsync(Guid id, CancellationToken cancellationToken = default);
    Task<PersonPropertyRelation> AddAsync(PersonPropertyRelation relation, CancellationToken cancellationToken = default);
    Task UpdateAsync(PersonPropertyRelation relation, CancellationToken cancellationToken = default);
    Task DeleteAsync(PersonPropertyRelation relation, CancellationToken cancellationToken = default);
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);


    /// <summary>
    /// Get total count of person-property relations (excluding soft-deleted).
    /// </summary>
    Task<int> GetTotalCountAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Get count of relations grouped by relation type.
    /// </summary>
    Task<Dictionary<Domain.Enums.RelationType, int>> GetRelationTypeCountsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Get count of relations that have at least one evidence attached.
    /// </summary>
    Task<int> GetCountWithEvidenceAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Batch load relations by person-property pairs (avoids N+1 queries).
    /// </summary>
    Task<Dictionary<(Guid PersonId, Guid PropertyUnitId), List<PersonPropertyRelation>>> GetByPersonPropertyPairsBatchAsync(
        IEnumerable<(Guid PersonId, Guid PropertyUnitId)> pairs, CancellationToken cancellationToken = default);
}

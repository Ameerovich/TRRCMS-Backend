using TRRCMS.Domain.Entities.Staging;
using TRRCMS.Domain.Enums;

namespace TRRCMS.Infrastructure.Services;

/// <summary>
/// Decides which survey of a package its households, relations and claims belong to. New tablet
/// versions say so in <c>survey_id</c>; for older ones it is worked out from the unit and the persons.
/// All ids are the package's own.
/// </summary>
public sealed class PackageSurveyLinker
{
    private readonly HashSet<Guid> _surveyIds;
    private readonly ILookup<Guid, StagingSurvey> _surveysByUnit;
    private readonly ILookup<Guid, StagingClaim> _claimsByUnit;

    public PackageSurveyLinker(IReadOnlyCollection<StagingSurvey> surveys, IEnumerable<StagingClaim> claims)
    {
        _surveyIds = surveys.Select(s => s.OriginalEntityId).ToHashSet();
        _surveysByUnit = surveys
            .Where(s => s.OriginalPropertyUnitId.HasValue)
            .ToLookup(s => s.OriginalPropertyUnitId!.Value);
        _claimsByUnit = claims.ToLookup(c => c.OriginalPropertyUnitId);
    }

    /// <param name="statedSurveyId">
    /// Survey named by the package. Ignored when it is not a survey of the package: app 1.0.19 puts
    /// the relation id in claims.originating_survey_id.
    /// </param>
    /// <param name="propertyUnitId">Unit the record is about.</param>
    /// <param name="personIds">Persons of the record: the claimant, or the household members.</param>
    public Guid? FindSurvey(Guid? statedSurveyId, Guid propertyUnitId, IReadOnlyCollection<Guid> personIds)
    {
        if (IsSurvey(statedSurveyId))
            return statedSurveyId;

        var surveys = _surveysByUnit[propertyUnitId].ToList();
        if (surveys.Count <= 1)
            return surveys.FirstOrDefault()?.OriginalEntityId;

        var claimSurveyId = _claimsByUnit[propertyUnitId]
            .Where(c => c.OriginalPrimaryClaimantId is { } claimant && personIds.Contains(claimant))
            .Select(c => c.OriginalOriginatingSurveyId)
            .FirstOrDefault(IsSurvey);
        if (claimSurveyId.HasValue)
            return claimSurveyId;

        // An obstructed or cancelled visit normally collected nobody
        return surveys
            .OrderByDescending(s => s.OriginalContactPersonId is { } contact && personIds.Contains(contact))
            .ThenBy(s => s.Status is SurveyStatus.Obstructed or SurveyStatus.Cancelled)
            .ThenByDescending(s => s.SurveyDate)
            .First().OriginalEntityId;
    }

    private bool IsSurvey(Guid? id) => id.HasValue && _surveyIds.Contains(id.Value);
}

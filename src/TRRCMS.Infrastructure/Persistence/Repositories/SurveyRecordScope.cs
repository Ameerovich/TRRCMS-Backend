using Microsoft.EntityFrameworkCore;
using TRRCMS.Domain.Entities;
using TRRCMS.Domain.Enums;

namespace TRRCMS.Infrastructure.Persistence.Repositories;

/// <summary>
/// Which households and relations belong to a survey. A unit can be surveyed several times and each
/// survey shows only its own records. Records not tied to any survey (created outside a survey) are
/// shown by one survey only: the unit's first one that was not obstructed or cancelled.
/// </summary>
internal static class SurveyRecordScope
{
    public static async Task<IQueryable<PersonPropertyRelation>> RelationsOfSurveyAsync(
        this ApplicationDbContext context, Guid surveyId, Guid propertyUnitId, CancellationToken cancellationToken)
    {
        var showsUntied = await ShowsUntiedRecordsAsync(context, surveyId, propertyUnitId, cancellationToken);
        return context.PersonPropertyRelations.Where(r => r.PropertyUnitId == propertyUnitId
            && (r.SurveyId == surveyId || (showsUntied && r.SurveyId == null)));
    }

    public static async Task<IQueryable<Household>> HouseholdsOfSurveyAsync(
        this ApplicationDbContext context, Guid surveyId, Guid propertyUnitId, CancellationToken cancellationToken)
    {
        var showsUntied = await ShowsUntiedRecordsAsync(context, surveyId, propertyUnitId, cancellationToken);
        return context.Households.Where(h => h.PropertyUnitId == propertyUnitId
            && (h.SurveyId == surveyId || (showsUntied && h.SurveyId == null)));
    }

    private static async Task<bool> ShowsUntiedRecordsAsync(
        ApplicationDbContext context, Guid surveyId, Guid propertyUnitId, CancellationToken cancellationToken) =>
        await context.Surveys
            .Where(s => s.PropertyUnitId == propertyUnitId)
            .OrderBy(s => s.Status == SurveyStatus.Obstructed || s.Status == SurveyStatus.Cancelled)
            .ThenBy(s => s.CreatedAtUtc)
            .ThenBy(s => s.Id)
            .Select(s => s.Id)
            .FirstOrDefaultAsync(cancellationToken) == surveyId;
}

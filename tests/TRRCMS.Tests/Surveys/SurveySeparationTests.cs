using TRRCMS.Domain.Entities;
using TRRCMS.Domain.Entities.Staging;
using TRRCMS.Domain.Enums;
using TRRCMS.Infrastructure.Persistence.Repositories;
using TRRCMS.Infrastructure.Services;
using TRRCMS.Infrastructure.Services.Merge;
using TRRCMS.Tests.Audit;
using Xunit;

namespace TRRCMS.Tests.Surveys;

/// <summary>Two surveys of the same unit: a completed one with a claimant, and an obstructed one.</summary>
public class SurveySeparationTests : IClassFixture<TestDatabase>
{
    private sealed record World(Guid UnitId, Guid CompletedId, Guid ObstructedId, Person Claimant);

    private static string Unique() => Guid.NewGuid().ToString("N")[..12];

    private static Person NewPerson() =>
        Person.CreateWithFullInfo("الأحمد", "سامر", "خالد", null, null, null, null, null, null, null, null, AuditScope.UserId);

    private static async Task<World> CreateWorldAsync(AuditScope scope, bool tieToSurvey = true, bool twoSurveys = true)
    {
        var db = scope.Db;
        var collector = User.Create(Unique(), "جامع", "h", "s", UserRole.FieldCollector, true, false, null, null, Guid.Empty);
        var building = Building.Create("78", "78", "78", "788", Random.Shared.Next(100, 999).ToString(),
            Random.Shared.Next(10000, 99999).ToString(), "حلب", "", "", "", "", BuildingType.Residential, BuildingStatus.Unknown, AuditScope.UserId);
        var unit = PropertyUnit.Create(building.Id, "001", PropertyUnitType.Apartment, 1, AuditScope.UserId);
        var claimant = NewPerson();
        db.AddRange(collector, building, unit, claimant);
        await db.SaveChangesAsync();

        Survey NewSurvey() => Survey.Create(building.Id, collector.Id, SurveyType.Field, DateTime.UtcNow, unit.Id, AuditScope.UserId, "ALG-" + Unique());
        var completed = NewSurvey();
        var obstructed = NewSurvey();
        obstructed.MarkAsObstructed(AuditScope.UserId);
        db.Add(completed);
        if (twoSurveys) db.Add(obstructed);
        await db.SaveChangesAsync();

        Guid? surveyId = tieToSurvey ? completed.Id : null;
        var relation = PersonPropertyRelation.Create(claimant.Id, unit.Id, RelationType.Owner, null, true, AuditScope.UserId, surveyId);
        var household = Household.Create(unit.Id, 1, null, null, null, null, null, null, null, null, null, AuditScope.UserId, surveyId: surveyId);
        var evidence = Evidence.Create(EvidenceType.Other, "سند", "deed.pdf", "/deed", 1, "application/pdf", null, AuditScope.UserId);
        db.AddRange(relation, household, evidence, EvidenceRelation.Create(evidence.Id, relation.Id, AuditScope.UserId));
        await db.SaveChangesAsync();
        return new World(unit.Id, completed.Id, obstructed.Id, claimant);
    }

    private static async Task<(int Relations, int Households, int Evidence)> CountAsync(AuditScope scope, Guid surveyId, Guid unitId) => (
        (await new PersonPropertyRelationRepository(scope.Db, scope.CurrentUser).GetForSurveyAsync(surveyId, unitId)).Count,
        (await new HouseholdRepository(scope.Db).GetForSurveyAsync(surveyId, unitId)).Count,
        (await new EvidenceRepository(scope.Db, scope.CurrentUser).GetBySurveyContextAsync(surveyId, unitId)).Count);

    [DatabaseFact]
    public async Task Obstructed_survey_shows_nothing_of_the_other_survey()
    {
        await using var scope = new AuditScope();
        var w = await CreateWorldAsync(scope);

        Assert.Equal((1, 1, 1), await CountAsync(scope, w.CompletedId, w.UnitId));
        Assert.Equal((0, 0, 0), await CountAsync(scope, w.ObstructedId, w.UnitId));
    }

    [DatabaseFact]
    public async Task Records_without_a_survey_are_shown_by_one_survey_only()
    {
        await using var scope = new AuditScope();
        var single = await CreateWorldAsync(scope, tieToSurvey: false, twoSurveys: false);
        Assert.Equal((1, 1, 1), await CountAsync(scope, single.CompletedId, single.UnitId));

        var several = await CreateWorldAsync(scope, tieToSurvey: false);
        Assert.Equal((1, 1, 1), await CountAsync(scope, several.CompletedId, several.UnitId));
        Assert.Equal((0, 0, 0), await CountAsync(scope, several.ObstructedId, several.UnitId));
    }

    [DatabaseFact]
    public async Task Merging_persons_leaves_each_survey_its_claimant_and_shows_the_reason()
    {
        await using var scope = new AuditScope();
        var w = await CreateWorldAsync(scope);
        var duplicate = NewPerson();
        var conflict = ConflictResolution.Create("PersonDuplicate", "Person", w.Claimant.Id, duplicate.Id, "أ", "ب",
            95, "High", "d", null, null, true, null, AuditScope.UserId);
        scope.Db.AddRange(duplicate, conflict);
        await scope.Db.SaveChangesAsync();
        var secondHousehold = Household.Create(w.UnitId, 1, null, null, null, null, null, null, null, null, null, AuditScope.UserId, surveyId: w.ObstructedId);
        scope.Db.Add(secondHousehold);
        await scope.Db.SaveChangesAsync();
        duplicate.AssignToHousehold(secondHousehold.Id, AuditScope.UserId);
        var moved = PersonPropertyRelation.Create(duplicate.Id, w.UnitId, RelationType.Occupant, null, false, AuditScope.UserId, w.ObstructedId);
        scope.Db.Add(moved);
        await scope.Db.SaveChangesAsync();

        await using var request = new AuditScope();
        var db = request.Db;
        var merge = new PersonMergeService(
            new PersonRepository(db), new PersonPropertyRelationRepository(db, request.CurrentUser), new ClaimRepository(db),
            new HouseholdRepository(db), new IdentificationDocumentRepository(db), new EvidenceRelationRepository(db),
            new SurveyRepository(db), new StagingRepository<StagingPerson>(db), request.Context);
        var result = await merge.MergeAsync(w.Claimant.Id, duplicate.Id, null);
        Assert.True(result.Success, result.ErrorMessage);
        var tracked = (await db.ConflictResolutions.FindAsync(conflict.Id))!;
        tracked.Resolve(ConflictResolutionAction.Merge, "نفس الشخص", "تم التحقق", w.Claimant.Id, duplicate.Id, null, AuditScope.UserId, AuditScope.UserId);
        await db.SaveChangesAsync();
        await request.Service.LogActionAsync(AuditActionType.Merge, "merged", "ConflictResolution", conflict.Id, conflict.ConflictNumber);

        Assert.Equal(1, (await CountAsync(scope, w.CompletedId, w.UnitId)).Relations);
        Assert.Equal(1, (await CountAsync(scope, w.ObstructedId, w.UnitId)).Relations);

        // The merged person's household still shows them, through the surviving record
        Assert.Equal(w.Claimant.Id, Assert.Single(await new PersonRepository(db).GetRecordedInHouseholdAsync(secondHousehold.Id)).Id);
        Assert.True(await new PersonRepository(db).IsUsedOutsideSurveyAsync(w.Claimant.Id, w.CompletedId));

        // The reason appears on the decision and on the record the merge moved, not on unrelated entries
        var entries = (await AuditScope.EntriesOf(conflict.Id)).Where(e => e.ActionType == AuditActionType.Merge)
            .Concat(await AuditScope.EntriesOf(moved.Id)).ToList();
        var decisions = await new ConflictDecisionReader(db).GetForEntriesAsync(entries);
        var created = entries.Single(e => e.ActionType == AuditActionType.Create);
        Assert.DoesNotContain(created.Id, decisions.Keys);
        Assert.Equal(entries.Count - 1, decisions.Count);
        Assert.All(decisions.Values, d => Assert.Equal(("نفس الشخص", "تم التحقق", "Merge"), (d.Reason, d.Notes, d.ActionName)));
    }
}

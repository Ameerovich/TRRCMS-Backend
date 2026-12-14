using TRRCMS.Application.Audit;
using TRRCMS.Domain.Entities;
using TRRCMS.Domain.Entities.Staging;
using TRRCMS.Domain.Enums;
using TRRCMS.Infrastructure.Persistence.Repositories;
using TRRCMS.Infrastructure.Services.Merge;
using Xunit;

namespace TRRCMS.Tests.Audit;

public class PersonMergeAuditTests : IClassFixture<TestDatabase>
{
    [DatabaseFact]
    public async Task Merging_duplicates_is_recorded_on_both_persons_and_on_what_moved()
    {
        await using var scope = new AuditScope();
        var db = scope.Db;
        var user = AuditScope.UserId;

        Person NewPerson(string mobile) =>
            Person.CreateWithFullInfo("الأحمد", "سامر", "خالد", null, null, null, null, null, null, mobile, null, user);
        var building = Building.Create("01", "01", "01", "001", "002", Random.Shared.Next(10000, 99999).ToString(),
            "حلب", "", "", "", "", BuildingType.Residential, BuildingStatus.Unknown, user);
        var unit = PropertyUnit.Create(building.Id, "001", PropertyUnitType.Apartment, 1, user);
        var kept = NewPerson("0991111111");
        var duplicate = NewPerson("0992222222");
        db.AddRange(building, unit, kept, duplicate);
        await db.SaveChangesAsync();
        var relation = PersonPropertyRelation.Create(duplicate.Id, unit.Id, RelationType.Owner, null, false, user);
        db.Add(relation);
        await db.SaveChangesAsync();

        await using var mergeScope = new AuditScope();
        var mergeDb = mergeScope.Db;
        var merge = new PersonMergeService(
            new PersonRepository(mergeDb), new PersonPropertyRelationRepository(mergeDb, mergeScope.CurrentUser), new ClaimRepository(mergeDb),
            new HouseholdRepository(mergeDb), new IdentificationDocumentRepository(mergeDb),
            new EvidenceRelationRepository(mergeDb), new SurveyRepository(mergeDb),
            new StagingRepository<StagingPerson>(mergeDb), mergeScope.Context);
        var result = await merge.MergeAsync(kept.Id, duplicate.Id, null);
        Assert.True(result.Success, result.ErrorMessage);
        await mergeDb.SaveChangesAsync();

        var deletion = (await AuditScope.EntriesOf(duplicate.Id)).Last();
        Assert.Equal(AuditActionType.Delete, deletion.ActionType);
        Assert.Equal("DuplicateMerge", AuditCauseData.Parse(deletion.AdditionalData).Cause);

        var move = (await AuditScope.EntriesOf(relation.Id)).Last();
        var change = AuditChangeBuilder.Build(move.OldValues, move.NewValues).Single(c => c.Field == "PersonId");
        Assert.Equal((duplicate.Id.ToString(), kept.Id.ToString()), ((string)change.OldValue!, (string)change.NewValue!));
        Assert.Equal(deletion.CorrelationId, move.CorrelationId);
    }
}

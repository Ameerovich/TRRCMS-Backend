using Microsoft.EntityFrameworkCore;
using TRRCMS.Application.Audit.Dtos;
using TRRCMS.Application.Audit.Queries.GetRecordHistory;
using TRRCMS.Application.Common.Exceptions;
using TRRCMS.Domain.Entities;
using TRRCMS.Domain.Enums;
using TRRCMS.Infrastructure.Services;
using Xunit;

namespace TRRCMS.Tests.Audit;

/// <summary>Who sees what on the history screens, and what each history is made of.</summary>
public class RecordHistoryTests : IClassFixture<TestDatabase>
{
    private static string Unique() => Guid.NewGuid().ToString("N")[..12];

    private sealed record World(
        Guid ClerkId, Guid OtherClerkId, Guid ManagerId, Guid BuildingId, Guid UnitId,
        Guid PersonId, Guid RelationId, Guid EvidenceId, Guid IdDocumentId, Guid ClaimId, Guid OtherPersonRelationId);

    /// <summary>One unit with a claimant entered by the clerk and another occupant entered by a colleague.</summary>
    private static async Task<World> CreateWorld()
    {
        await using var scope = new AuditScope(signedIn: false);
        var db = scope.Db;

        User NewUser(UserRole role, params Permission[] permissions)
        {
            var user = User.Create(Unique(), "مستخدم", "h", "s", role, false, true, null, null, Guid.Empty);
            db.Users.Add(user);
            db.UserPermissions.AddRange(permissions.Select(p => UserPermission.Create(user.Id, p, Guid.Empty, "test")));
            return user;
        }

        var clerk = NewUser(UserRole.OfficeClerk, Permission.Surveys_ViewOwn, Permission.Claims_ViewAssigned);
        var colleague = NewUser(UserRole.OfficeClerk, Permission.Surveys_ViewOwn, Permission.Claims_ViewAssigned);
        var manager = NewUser(UserRole.DataManager, Permission.Surveys_ViewAll, Permission.Claims_ViewAll);

        var building = Building.Create("01", "01", "01", "001", "001", Random.Shared.Next(10000, 99999).ToString(),
            "حلب", "", "", "", "", BuildingType.Residential, BuildingStatus.Unknown, Guid.Empty);
        db.Buildings.Add(building);
        var unit = PropertyUnit.Create(building.Id, "001", PropertyUnitType.Apartment, 1, Guid.Empty);
        db.PropertyUnits.Add(unit);

        Survey NewSurvey(User owner)
        {
            var survey = Survey.CreateOfficeSurvey(building.Id, owner.Id, DateTime.UtcNow, unit.Id, null, null, null, owner.Id);
            db.Entry(survey).Property(s => s.ReferenceCode).CurrentValue = Unique();
            db.Surveys.Add(survey);
            return survey;
        }

        Person NewPerson(string name)
        {
            var person = Person.CreateWithFullInfo("الأحمد", name, null, null, null, null, null, null, null, null, null, Guid.Empty);
            db.Persons.Add(person);
            return person;
        }

        var survey = NewSurvey(clerk);
        var otherSurvey = NewSurvey(colleague);
        var claimant = NewPerson("سامر");
        var occupant = NewPerson("ليلى");
        await db.SaveChangesAsync();

        var relation = PersonPropertyRelation.Create(claimant.Id, unit.Id, RelationType.Owner, null, true, clerk.Id, survey.Id);
        var otherRelation = PersonPropertyRelation.Create(occupant.Id, unit.Id, RelationType.Occupant, null, false, colleague.Id, otherSurvey.Id);
        db.PersonPropertyRelations.AddRange(relation, otherRelation);
        var evidence = Evidence.Create(EvidenceType.Other, "سند", "deed.pdf", "/store/deed", 10, "application/pdf", "hash", clerk.Id);
        db.Evidences.Add(evidence);
        var document = IdentificationDocument.Create(null, "هوية", "id.jpg", "/store/id", 10, "image/jpeg", null, claimant.Id, clerk.Id);
        db.IdentificationDocuments.Add(document);
        var claim = Claim.Create("CL-" + Unique(), unit.Id, claimant.Id, ClaimType.OwnershipClaim, ClaimSource.OfficeSubmission, clerk.Id, survey.Id);
        db.Claims.Add(claim);
        await db.SaveChangesAsync();
        db.EvidenceRelations.Add(EvidenceRelation.Create(evidence.Id, relation.Id, clerk.Id));
        await db.SaveChangesAsync();

        return new World(clerk.Id, colleague.Id, manager.Id, building.Id, unit.Id,
            claimant.Id, relation.Id, evidence.Id, document.Id, claim.Id, otherRelation.Id);
    }

    private static async Task<List<RecordHistoryEntryDto>> History(Guid userId, AuditedRecordType type, Guid id, bool related = true)
    {
        await using var scope = new AuditScope(userId: userId);
        var handler = new GetRecordHistoryQueryHandler(
            new RecordHistoryReader(scope.Db), scope.CurrentUser, new AuditValueDisplayService(scope.Db), new ConflictDecisionReader(scope.Db));
        var page = await handler.Handle(
            new GetRecordHistoryQuery { RecordType = type, RecordId = id, IncludeRelated = related }, default);
        Assert.Equal(page.TotalCount, page.Items.Count);
        return page.Items.ToList();
    }

    [DatabaseFact]
    public async Task Person_history_includes_documents_and_relations_with_readable_values()
    {
        var w = await CreateWorld();

        var entries = await History(w.ManagerId, AuditedRecordType.Person, w.PersonId);

        Assert.Equal(
            new[] { "Evidence", "EvidenceRelation", "IdentificationDocument", "Person", "PersonPropertyRelation" },
            entries.Select(e => e.EntityType).Order());
        Assert.False(entries.Single(e => e.EntityType == "Person").IsRelatedRecord);
        Assert.True(entries.Single(e => e.EntityType == "Evidence").IsRelatedRecord);

        var relation = entries.Single(e => e.EntityType == "PersonPropertyRelation").Changes;
        Assert.Contains("سامر", relation.Single(c => c.Field == "PersonId").NewDisplay);
        Assert.Equal("001", relation.Single(c => c.Field == "PropertyUnitId").NewDisplay);
        Assert.Equal("مالك", relation.Single(c => c.Field == "RelationType").NewDisplay);
    }

    [DatabaseFact]
    public async Task Storage_paths_are_not_exposed()
    {
        var w = await CreateWorld();

        var entries = await History(w.ManagerId, AuditedRecordType.Person, w.PersonId);

        Assert.DoesNotContain(entries.SelectMany(e => e.Changes), c => c.Field is "FilePath" or "FileHash");
    }

    [DatabaseFact]
    public async Task Claim_history_includes_its_relation_and_documents()
    {
        var w = await CreateWorld();

        var ids = (await History(w.ManagerId, AuditedRecordType.Claim, w.ClaimId)).Select(e => e.EntityId).ToList();

        Assert.Contains(w.ClaimId, ids);
        Assert.Contains(w.RelationId, ids);
        Assert.Contains(w.EvidenceId, ids);
        Assert.DoesNotContain(w.OtherPersonRelationId, ids);
    }

    [DatabaseFact]
    public async Task Without_related_records_only_the_record_itself_is_returned()
    {
        var w = await CreateWorld();

        var entries = await History(w.ManagerId, AuditedRecordType.Person, w.PersonId, related: false);

        Assert.Equal(w.PersonId, Assert.Single(entries).EntityId);
    }

    [DatabaseFact]
    public async Task Desk_officer_sees_persons_and_claims_of_own_surveys_only()
    {
        var w = await CreateWorld();

        Assert.NotEmpty(await History(w.ClerkId, AuditedRecordType.Person, w.PersonId));
        Assert.NotEmpty(await History(w.ClerkId, AuditedRecordType.Claim, w.ClaimId));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => History(w.OtherClerkId, AuditedRecordType.Person, w.PersonId));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => History(w.OtherClerkId, AuditedRecordType.Claim, w.ClaimId));
    }

    [DatabaseFact]
    public async Task Desk_officer_sees_a_unit_without_the_relations_of_other_surveys()
    {
        var w = await CreateWorld();

        var clerk = (await History(w.ClerkId, AuditedRecordType.PropertyUnit, w.UnitId)).Select(e => e.EntityId).ToList();
        var manager = (await History(w.ManagerId, AuditedRecordType.PropertyUnit, w.UnitId)).Select(e => e.EntityId).ToList();

        Assert.Contains(w.UnitId, clerk);
        Assert.Contains(w.RelationId, clerk);
        Assert.DoesNotContain(w.OtherPersonRelationId, clerk);
        Assert.Contains(w.OtherPersonRelationId, manager);
    }

    [DatabaseFact]
    public async Task A_deleted_record_keeps_its_history_and_an_unknown_one_is_not_found()
    {
        var w = await CreateWorld();
        await using (var scope = new AuditScope())
        {
            (await scope.Db.PropertyUnits.SingleAsync(u => u.Id == w.UnitId)).MarkAsDeleted(Guid.Empty);
            await scope.Db.SaveChangesAsync();
        }

        var latest = (await History(w.ManagerId, AuditedRecordType.PropertyUnit, w.UnitId)).First();

        Assert.Equal("Delete", latest.ActionTypeName);
        await Assert.ThrowsAsync<NotFoundException>(() => History(w.ManagerId, AuditedRecordType.PropertyUnit, Guid.NewGuid()));
    }
}

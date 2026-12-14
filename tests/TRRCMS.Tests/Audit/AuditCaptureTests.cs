using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TRRCMS.Application.Audit;
using TRRCMS.Domain.Entities;
using TRRCMS.Domain.Enums;
using Xunit;

namespace TRRCMS.Tests.Audit;

public class AuditCaptureTests : IClassFixture<TestDatabase>
{
    private static readonly Guid User = AuditScope.UserId;

    private static Person NewPerson() =>
        Person.CreateWithFullInfo("الأحمد", "سامر", "خالد", "مريم", null, null, Gender.Male, null, null, "0991111111", null, User);

    private static async Task<Guid> SavedPerson()
    {
        await using var scope = new AuditScope();
        var person = NewPerson();
        scope.Db.Persons.Add(person);
        await scope.Db.SaveChangesAsync();
        return person.Id;
    }

    [DatabaseFact]
    public async Task Creating_a_record_logs_its_values_and_who_did_it()
    {
        var id = await SavedPerson();

        var entry = Assert.Single(await AuditScope.EntriesOf(id));
        Assert.Equal(AuditActionType.Create, entry.ActionType);
        Assert.Equal("Person", entry.EntityType);
        Assert.Equal(User, entry.UserId);
        Assert.Equal("clerk", entry.Username);
        Assert.Equal("موظف المكتب", entry.UserFullName);
        Assert.Equal("OfficeClerk", entry.UserRole);
        Assert.Equal("PC-7", entry.DeviceId);
        Assert.True(entry.AuditLogNumber > 0);

        var changes = AuditChangeBuilder.Build(entry.OldValues, entry.NewValues);
        Assert.Contains(changes, c => c.Field == "MobileNumber" && c.OldValue == null && (string)c.NewValue! == "0991111111");
        Assert.Contains(changes, c => c.Field == "Gender" && (string)c.NewValue! == "Male");
        Assert.DoesNotContain(changes, c => c.Field is "CreatedBy" or "IsDeleted" or "RowVersion" or "Id");
    }

    [DatabaseFact]
    public async Task Updating_logs_only_the_changed_field_even_though_the_repository_marks_all_as_modified()
    {
        var id = await SavedPerson();

        await using (var scope = new AuditScope())
        {
            var person = await scope.Db.Persons.SingleAsync(p => p.Id == id);
            person.UpdateContactInfo(person.Email, "0992222222", person.PhoneNumber, User);
            scope.Db.Persons.Update(person);
            await scope.Db.SaveChangesAsync();
        }

        var entry = (await AuditScope.EntriesOf(id)).Last();
        var change = Assert.Single(AuditChangeBuilder.Build(entry.OldValues, entry.NewValues));
        Assert.Equal(AuditActionType.Update, entry.ActionType);
        Assert.Equal("MobileNumber", entry.ChangedFields);
        Assert.Equal(("0991111111", "0992222222"), ((string)change.OldValue!, (string)change.NewValue!));
    }

    [DatabaseFact]
    public async Task Saving_without_a_real_change_logs_nothing()
    {
        var id = await SavedPerson();

        await using (var scope = new AuditScope())
        {
            var person = await scope.Db.Persons.SingleAsync(p => p.Id == id);
            person.UpdateContactInfo("", person.MobileNumber, person.PhoneNumber, User); // null → "" is not a change
            scope.Db.Persons.Update(person);
            await scope.Db.SaveChangesAsync();
        }

        Assert.Single(await AuditScope.EntriesOf(id));
    }

    [DatabaseFact]
    public async Task Deleting_keeps_the_last_known_values()
    {
        var id = await SavedPerson();

        await using (var scope = new AuditScope())
        {
            var person = await scope.Db.Persons.SingleAsync(p => p.Id == id);
            person.MarkAsDeleted(User);
            await scope.Db.SaveChangesAsync();
        }

        var entry = (await AuditScope.EntriesOf(id)).Last();
        Assert.Equal(AuditActionType.Delete, entry.ActionType);
        Assert.Null(entry.NewValues);
        Assert.Equal("سامر", JsonDocument.Parse(entry.OldValues!).RootElement.GetProperty("FirstNameArabic").GetString());
    }

    [DatabaseFact]
    public async Task A_rolled_back_change_leaves_no_entry()
    {
        var person = NewPerson();
        await using (var scope = new AuditScope())
        {
            await using var transaction = await scope.Db.Database.BeginTransactionAsync();
            scope.Db.Persons.Add(person);
            await scope.Db.SaveChangesAsync();
            await transaction.RollbackAsync();
        }

        Assert.Empty(await AuditScope.EntriesOf(person.Id));
    }

    [DatabaseFact]
    public async Task A_failed_save_does_not_block_or_pollute_the_next_one()
    {
        await using var scope = new AuditScope();
        var orphan = PropertyUnit.Create(Guid.NewGuid(), "001", PropertyUnitType.Apartment, 1, User);
        scope.Db.PropertyUnits.Add(orphan);
        await Assert.ThrowsAsync<DbUpdateException>(() => scope.Db.SaveChangesAsync());
        scope.Db.Entry(orphan).State = EntityState.Detached;

        var person = NewPerson();
        scope.Db.Persons.Add(person);
        await scope.Db.SaveChangesAsync();

        Assert.Empty(await AuditScope.EntriesOf(orphan.Id));
        Assert.Single(await AuditScope.EntriesOf(person.Id));
    }

    [DatabaseFact]
    public async Task A_handler_log_call_describes_the_captured_entry_instead_of_duplicating_it()
    {
        var id = await SavedPerson();

        await using (var scope = new AuditScope())
        {
            var person = await scope.Db.Persons.SingleAsync(p => p.Id == id);
            person.UpdateContactInfo(null, "0993333333", null, User);
            await scope.Db.SaveChangesAsync();
            await scope.Service.LogActionAsync(
                AuditActionType.Update, "Updated person in survey SRV-1", "Person", id, "سامر",
                oldValues: """{"MobileNumber":"0991111111","RelationType":"Owner"}""",
                newValues: """{"MobileNumber":"0993333333","RelationType":"Heir"}""",
                changedFields: "a description, not field names");
        }

        var entries = await AuditScope.EntriesOf(id);
        Assert.Equal(2, entries.Count);
        Assert.Equal("Updated person in survey SRV-1", entries[1].ActionDescription);
        Assert.Equal(
            new[] { "MobileNumber", "RelationType" },
            AuditChangeBuilder.Build(entries[1].OldValues, entries[1].NewValues).Select(c => c.Field).Order());
    }

    [DatabaseFact]
    public async Task A_handler_that_logs_before_saving_also_gets_a_single_entry_with_the_real_values()
    {
        await using var scope = new AuditScope();
        var person = NewPerson();
        scope.Db.Persons.Add(person);
        await scope.Service.LogActionAsync(
            AuditActionType.Create, "Created by survey", "Person", person.Id, newValues: """{"Only":"summary"}""");

        var entry = Assert.Single(await AuditScope.EntriesOf(person.Id));
        Assert.Equal("Created by survey", entry.ActionDescription);
        Assert.Contains("MobileNumber", entry.NewValues);
    }

    [DatabaseFact]
    public async Task A_long_file_name_does_not_lose_the_entry()
    {
        await using var scope = new AuditScope();
        var evidence = Evidence.Create(EvidenceType.Other, "d", new string('f', 200) + ".pdf", "/x", 1, "application/pdf", null, User);
        scope.Db.Evidences.Add(evidence);
        await scope.Db.SaveChangesAsync();

        Assert.Equal(100, Assert.Single(await AuditScope.EntriesOf(evidence.Id)).EntityIdentifier!.Length);
    }

    [DatabaseFact]
    public async Task Imported_records_carry_the_package_number()
    {
        await using var scope = new AuditScope();
        scope.Context.SetCause(AuditCause.PackageImport, "PKG-2026-0042");
        var person = NewPerson();
        scope.Db.Persons.Add(person);
        await scope.Db.SaveChangesAsync();

        var entry = Assert.Single(await AuditScope.EntriesOf(person.Id));
        Assert.Equal(new AuditCauseData("PackageImport", "PKG-2026-0042"), AuditCauseData.Parse(entry.AdditionalData));
        Assert.DoesNotContain(scope.Db.ChangeTracker.Entries<AuditLog>(), _ => true);
    }

    [DatabaseFact]
    public async Task Later_saves_of_the_same_request_complete_the_creation_entry()
    {
        foreach (var import in new[] { false, true })
        {
            await using var scope = new AuditScope();
            if (import)
                scope.Context.SetCause(AuditCause.PackageImport, "PKG-1");
            var person = NewPerson();
            scope.Db.Persons.Add(person);
            await scope.Db.SaveChangesAsync();
            person.UpdateContactInfo("late@example.org", person.MobileNumber, null, User);
            scope.Db.Persons.Update(person);
            await scope.Db.SaveChangesAsync();

            var entry = Assert.Single(await AuditScope.EntriesOf(person.Id));
            Assert.Equal(AuditActionType.Create, entry.ActionType);
            Assert.Null(entry.OldValues);
            Assert.Contains("late@example.org", entry.NewValues);
        }
    }

    [DatabaseFact]
    public async Task An_update_log_call_does_not_replace_the_creation_entry()
    {
        await using var scope = new AuditScope();
        var person = NewPerson();
        scope.Db.Persons.Add(person);
        await scope.Db.SaveChangesAsync();
        await scope.Service.LogActionAsync(AuditActionType.Update, "Linked", "Person", person.Id);

        Assert.Equal(
            new[] { AuditActionType.Create, AuditActionType.Update },
            (await AuditScope.EntriesOf(person.Id)).Select(e => e.ActionType));
    }

    [DatabaseFact]
    public async Task Work_without_a_signed_in_user_is_attributed_to_the_system()
    {
        await using var scope = new AuditScope(signedIn: false);
        var person = NewPerson();
        scope.Db.Persons.Add(person);
        await scope.Db.SaveChangesAsync();

        Assert.Equal("System", Assert.Single(await AuditScope.EntriesOf(person.Id)).Username);
    }

    [DatabaseFact]
    public async Task Concurrent_saves_get_distinct_numbers()
    {
        var ids = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => SavedPerson()));

        var numbers = new List<long>();
        foreach (var id in ids)
            numbers.Add(Assert.Single(await AuditScope.EntriesOf(id)).AuditLogNumber);
        Assert.Equal(20, numbers.Distinct().Count());
    }
}

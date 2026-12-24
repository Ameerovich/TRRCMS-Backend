using TRRCMS.Application.Audit;
using Xunit;

namespace TRRCMS.Tests.Audit;

public class AuditChangeBuilderTests
{
    [Fact]
    public void Update_returns_only_the_fields_whose_value_changed()
    {
        var changes = AuditChangeBuilder.Build(
            """{"Status":"Vacant","FloorNumber":1,"Description":"same"}""",
            """{"Status":"Occupied","FloorNumber":2,"Description":"same"}""");

        Assert.Equal(new[] { "Status", "FloorNumber" }, changes.Select(c => c.Field));
        Assert.Equal("Vacant", changes[0].OldValue);
        Assert.Equal("Occupied", changes[0].NewValue);
        Assert.Equal(1L, changes[1].OldValue);
        Assert.Equal(2L, changes[1].NewValue);
    }

    [Fact]
    public void Create_lists_every_value_without_an_old_one()
    {
        var change = Assert.Single(AuditChangeBuilder.Build(null, """{"OriginalFileName":"deed.pdf","Notes":null}"""));

        Assert.Null(change.OldValue);
        Assert.Equal("deed.pdf", change.NewValue);
    }

    [Fact]
    public void Delete_lists_the_last_known_values_without_a_new_one()
    {
        var change = Assert.Single(AuditChangeBuilder.Build("""{"OriginalFileName":"deed.pdf"}""", null));

        Assert.Equal("deed.pdf", change.OldValue);
        Assert.Null(change.NewValue);
    }

    [Fact]
    public void Clearing_a_value_is_a_change_and_keeps_the_type_of_the_old_value()
    {
        var change = Assert.Single(AuditChangeBuilder.Build("""{"FloorNumber":3}""", """{"FloorNumber":null}"""));

        Assert.Equal(3L, change.OldValue);
        Assert.Null(change.NewValue);
        Assert.Equal("number", change.Type);
    }

    [Fact]
    public void Update_never_reports_a_field_that_was_recorded_on_one_side_only()
    {
        var changes = AuditChangeBuilder.Build(
            """{"OwnershipShare":50,"PersonId":"x","Notes":"kept"}""",
            """{"OwnershipShare":100,"NewEvidenceCount":2}""");

        Assert.Equal("OwnershipShare", Assert.Single(changes).Field);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", "not json")]
    public void Missing_or_unreadable_snapshots_give_no_changes(string? oldValues, string? newValues)
    {
        Assert.Empty(AuditChangeBuilder.Build(oldValues, newValues));
    }
}

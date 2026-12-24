using TRRCMS.Domain.Common;

namespace TRRCMS.Domain.Entities;

/// <summary>
/// A person who was recorded in a household and then moved to the household of another survey.
/// A person has one current household, so this keeps the earlier survey showing who it recorded.
/// </summary>
public class HouseholdFormerMember : BaseEntity
{
    public Guid HouseholdId { get; private set; }

    public Guid PersonId { get; private set; }

    private HouseholdFormerMember()
    {
    }

    public static HouseholdFormerMember Create(Guid householdId, Guid personId) => new()
    {
        HouseholdId = householdId,
        PersonId = personId
    };

    /// <summary>The person was merged into another record.</summary>
    public void RePointTo(Guid personId) => PersonId = personId;
}

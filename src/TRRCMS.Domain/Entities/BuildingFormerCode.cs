using TRRCMS.Domain.Common;

namespace TRRCMS.Domain.Entities;

/// <summary>
/// A 17-digit code a building had before it was renumbered or moved to another area. Lets the
/// import recognise a building from a tablet that still carries the old code.
/// </summary>
public class BuildingFormerCode : BaseEntity
{
    public Guid BuildingId { get; private set; }

    /// <summary>The 17-digit code the building no longer uses.</summary>
    public string Code { get; private set; } = string.Empty;

    public DateTime ReplacedAtUtc { get; private set; }

    public Guid ReplacedBy { get; private set; }

    private BuildingFormerCode()
    {
    }

    public static BuildingFormerCode Create(Guid buildingId, string code, Guid replacedByUserId) => new()
    {
        BuildingId = buildingId,
        Code = code,
        ReplacedAtUtc = DateTime.UtcNow,
        ReplacedBy = replacedByUserId
    };
}

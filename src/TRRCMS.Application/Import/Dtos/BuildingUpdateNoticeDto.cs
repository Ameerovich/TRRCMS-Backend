namespace TRRCMS.Application.Import.Dtos;

/// <summary>
/// Tells the reviewer, before the commit, that a building in the package was changed in the system
/// after the tablet downloaded it. The package will be linked to that building; no new one is created.
/// Informative only: it does not block the commit.
/// </summary>
public class BuildingUpdateNoticeDto
{
    /// <summary>Building id inside the package.</summary>
    public Guid PackageBuildingId { get; set; }

    /// <summary>Permanent id of the building the package will be linked to.</summary>
    public Guid BuildingId { get; set; }

    /// <summary>How it was recognised: ServerId, Assignment, EarlierImport, CurrentCode or FormerCode.</summary>
    public string MatchedBy { get; set; } = string.Empty;

    public string PackageBuildingCode { get; set; } = string.Empty;
    public string CurrentBuildingCode { get; set; } = string.Empty;

    public bool CodeChanged { get; set; }
    public bool LocationChanged { get; set; }

    /// <summary>
    /// True when the building keeps all its data and the values in the package are ignored.
    /// False when type, status, unit counts and notes are still updated from the package.
    /// </summary>
    public bool SystemDataKept { get; set; }

    /// <summary>
    /// Current code of another building that used the package's code before. Set only when the code
    /// was reused, in which case the reviewer must check that the package belongs to this building.
    /// </summary>
    public string? CodePreviouslyUsedBy { get; set; }

    /// <summary>What the package says against what the system has.</summary>
    public List<BuildingFieldDifferenceDto> Differences { get; set; } = new();

    public string MessageAr { get; set; } = string.Empty;
    public string MessageEn { get; set; } = string.Empty;
}

public class BuildingFieldDifferenceDto
{
    /// <summary>
    /// buildingCode, location, buildingType, buildingStatus, numberOfPropertyUnits,
    /// numberOfApartments, numberOfShops or notes.
    /// </summary>
    public string Field { get; set; } = string.Empty;

    /// <summary>Vocabulary fields hold the numeric code; location is "latitude,longitude".</summary>
    public string? PackageValue { get; set; }
    public string? CurrentValue { get; set; }
}

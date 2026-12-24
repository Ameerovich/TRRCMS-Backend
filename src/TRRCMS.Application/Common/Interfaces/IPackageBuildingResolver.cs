using TRRCMS.Application.Import.Dtos;
using TRRCMS.Domain.Entities;
using TRRCMS.Domain.Entities.Staging;

namespace TRRCMS.Application.Common.Interfaces;

/// <summary>
/// Finds the system building a package building refers to, even after its code was edited.
/// Validation, duplicate detection and commit must all use it so that they agree.
/// </summary>
public interface IPackageBuildingResolver
{
    /// <summary>Null when the package brings a building the system does not know.</summary>
    Task<PackageBuildingMatch?> ResolveAsync(StagingBuilding staging, CancellationToken cancellationToken = default);

    /// <summary>Notices for the package's buildings that are not committed yet.</summary>
    Task<List<BuildingUpdateNoticeDto>> GetNoticesAsync(Guid importPackageId, CancellationToken cancellationToken = default);
}

public enum PackageBuildingMatchKind
{
    /// <summary>The package carries the building's permanent id.</summary>
    ServerId,

    /// <summary>The package carries the id of the assignment the building was downloaded with.</summary>
    Assignment,

    /// <summary>The same tablet building was committed from an earlier package.</summary>
    EarlierImport,

    CurrentCode,

    /// <summary>The building had this code before it was renumbered.</summary>
    FormerCode
}

/// <param name="PreviousCodeHolder">
/// Set when the match rests on the code alone and another building used that code before.
/// </param>
/// <param name="PackageCodeIsFormer">
/// The package uses a code the building had before, so it was made from an outdated copy.
/// </param>
public sealed record PackageBuildingMatch(
    Building Building, PackageBuildingMatchKind MatchedBy, Building? PreviousCodeHolder = null,
    bool PackageCodeIsFormer = false);

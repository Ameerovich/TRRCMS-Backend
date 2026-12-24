using TRRCMS.Domain.Common;
using TRRCMS.Domain.Enums;

namespace TRRCMS.Domain.Entities.Staging;

/// <summary>
/// Staging entity for Building records from .uhc packages.
/// Mirrors the <see cref="Building"/> production entity in an isolated staging area.
/// Records are validated before commit to production.
/// 
/// Key differences from production Building:
/// - Uses WKT string (<see cref="BuildingGeometryWkt"/>) instead of PostGIS Geometry
///   (converted to native geometry on commit).
/// - No navigation properties (staging records are self-contained).
/// - Inherits <see cref="BaseStagingEntity"/> instead of <see cref="BaseAuditableEntity"/>.
/// </summary>
public class StagingBuilding : BaseStagingEntity
{
    /// <summary>
    /// Composite building identifier (رمز البناء).
    /// Format: GGDDSSCCNCNNBBBBB (17 digits).
    /// Optional in staging — computed from 6 admin codes during commit.
    /// Used for duplicate detection against production Buildings when present.
    /// </summary>
    public string? BuildingId { get; private set; }
    /// <summary>Governorate code (محافظة) — 2 digits.</summary>
    public string GovernorateCode { get; private set; }

    /// <summary>District code (مدينة) — 2 digits.</summary>
    public string DistrictCode { get; private set; }

    /// <summary>Sub-district code (بلدة) — 2 digits.</summary>
    public string SubDistrictCode { get; private set; }

    /// <summary>Community code (قرية) — 3 digits.</summary>
    public string CommunityCode { get; private set; }

    /// <summary>Neighborhood code (حي) — 3 digits.</summary>
    public string NeighborhoodCode { get; private set; }

    /// <summary>Building number within neighborhood — 5 digits.</summary>
    public string BuildingNumber { get; private set; }
    /// <summary>Governorate name in Arabic (from lookup — optional in staging).</summary>
    public string? GovernorateName { get; private set; }

    /// <summary>District name in Arabic (from lookup — optional in staging).</summary>
    public string? DistrictName { get; private set; }

    /// <summary>Sub-district name in Arabic (from lookup — optional in staging).</summary>
    public string? SubDistrictName { get; private set; }

    /// <summary>Community name in Arabic (from lookup — optional in staging).</summary>
    public string? CommunityName { get; private set; }

    /// <summary>Neighborhood name in Arabic (from lookup — optional in staging).</summary>
    public string? NeighborhoodName { get; private set; }
    /// <summary>Building type classification (نوع البناء).</summary>
    public BuildingType BuildingType { get; private set; }

    /// <summary>Building status — physical condition (حالة البناء).</summary>
    public BuildingStatus Status { get; private set; }
    /// <summary>Total number of property units (عدد الوحدات).</summary>
    public int NumberOfPropertyUnits { get; private set; }

    /// <summary>Number of residential apartments (عدد المقاسم).</summary>
    public int NumberOfApartments { get; private set; }

    /// <summary>Number of commercial shops (عدد المحلات).</summary>
    public int NumberOfShops { get; private set; }
    /// <summary>
    /// WKT representation of building geometry.
    /// Stored as string in staging; converted to PostGIS Geometry on commit.
    /// </summary>
    public string? BuildingGeometryWkt { get; private set; }

    /// <summary>GPS latitude coordinate (center point).</summary>
    public decimal? Latitude { get; private set; }

    /// <summary>GPS longitude coordinate (center point).</summary>
    public decimal? Longitude { get; private set; }
    /// <summary>Additional notes (الوصف العام).</summary>
    public string? Notes { get; private set; }

    /// <summary>
    /// Permanent id of the building in this system, as downloaded by the tablet
    /// (optional server_building_id column, schema 1.10).
    /// </summary>
    public Guid? ServerBuildingId { get; private set; }

    /// <summary>
    /// Assignment the tablet downloaded the building with (optional assignment_id column, schema 1.10).
    /// </summary>
    public Guid? AssignmentId { get; private set; }

    /// <summary>17-digit code composed from the package's administrative codes and building number.</summary>
    public string GetBuildingCode() =>
        $"{GovernorateCode}{DistrictCode}{SubDistrictCode}{CommunityCode}{NeighborhoodCode}{BuildingNumber}";
    /// <summary>EF Core constructor.</summary>
    private StagingBuilding() : base()
    {
        GovernorateCode = string.Empty;
        DistrictCode = string.Empty;
        SubDistrictCode = string.Empty;
        CommunityCode = string.Empty;
        NeighborhoodCode = string.Empty;
        BuildingNumber = string.Empty;
    }
    /// <summary>
    /// Create a new StagingBuilding record from .uhc package data.
    /// Required parameters match CreateBuildingCommand fields.
    /// </summary>
    public static StagingBuilding Create(
        Guid importPackageId,
        Guid originalEntityId,
        string governorateCode,
        string districtCode,
        string subDistrictCode,
        string communityCode,
        string neighborhoodCode,
        string buildingNumber,
        BuildingType buildingType,
        BuildingStatus status,
        int numberOfPropertyUnits,
        int numberOfApartments,
        int numberOfShops,
        // --- optional: from command ---
        decimal? latitude = null,
        decimal? longitude = null,
        string? buildingGeometryWkt = null,
        string? notes = null,
        // --- optional: auto-generated / lookup / future expansion ---
        string? buildingId = null,
        string? governorateName = null,
        string? districtName = null,
        string? subDistrictName = null,
        string? communityName = null,
        string? neighborhoodName = null,
        Guid? serverBuildingId = null,
        Guid? assignmentId = null)
    {
        var entity = new StagingBuilding
        {
            GovernorateCode = governorateCode,
            DistrictCode = districtCode,
            SubDistrictCode = subDistrictCode,
            CommunityCode = communityCode,
            NeighborhoodCode = neighborhoodCode,
            BuildingNumber = buildingNumber,
            BuildingType = buildingType,
            Status = status,
            NumberOfPropertyUnits = numberOfPropertyUnits,
            NumberOfApartments = numberOfApartments,
            NumberOfShops = numberOfShops,
            Latitude = latitude,
            Longitude = longitude,
            BuildingGeometryWkt = buildingGeometryWkt,
            Notes = notes,
            BuildingId = buildingId,
            GovernorateName = governorateName,
            DistrictName = districtName,
            SubDistrictName = subDistrictName,
            CommunityName = communityName,
            NeighborhoodName = neighborhoodName,
            ServerBuildingId = serverBuildingId,
            AssignmentId = assignmentId
        };

        entity.InitializeStagingMetadata(importPackageId, originalEntityId);
        return entity;
    }
}

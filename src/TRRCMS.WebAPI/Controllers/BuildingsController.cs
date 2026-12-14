using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TRRCMS.Application.Audit.Dtos;
using TRRCMS.Application.Audit.Queries.GetRecordHistory;
using TRRCMS.Application.Common.Models;
using TRRCMS.WebAPI.Middleware;
using TRRCMS.Application.Buildings.Commands.CreateBuilding;
using TRRCMS.Application.Buildings.Commands.DeleteBuilding;
using TRRCMS.Application.Buildings.Commands.ImportBuildings;
using TRRCMS.Application.Buildings.Commands.RegisterBuilding;
using TRRCMS.Application.Common.Interfaces;
using TRRCMS.Application.Buildings.Commands.UpdateBuilding;
using TRRCMS.Application.Buildings.Commands.UpdateBuildingGeometry;
using TRRCMS.Application.Buildings.Commands.ToggleBuildingLock;
using TRRCMS.Application.Buildings.Dtos;
using TRRCMS.Application.Buildings.Queries.GetAllBuildings;
using TRRCMS.Application.Buildings.Queries.GetBuilding;
using TRRCMS.Application.Buildings.Queries.GetBuildingsForMap;
using TRRCMS.Application.Buildings.Queries.GetBuildingsInPolygon;
using TRRCMS.Application.Buildings.Queries.SearchBuildings;

namespace TRRCMS.WebAPI.Controllers;

/// <summary>
/// Buildings management API controller
/// </summary>
/// <remarks>
/// Provides endpoints for building CRUD and search operations.
/// إدارة المباني
/// 
/// **Building Code Format (رمز البناء):**
/// - Stored: GGDDSSCCNCNNBBBBB (17 digits, no dashes)
/// - Displayed: GG-DD-SS-CCC-NNN-BBBBB (with dashes via `buildingIdFormatted`)
/// 
/// **Code Segments:**
/// | Segment | Digits | Arabic | Example |
/// |---------|--------|--------|---------|
/// | GG | 2 | محافظة (Governorate) | 01 |
/// | DD | 2 | مدينة (District) | 01 |
/// | SS | 2 | بلدة (SubDistrict) | 01 |
/// | CCC | 3 | قرية (Community) | 001 |
/// | NNN | 3 | حي (Neighborhood) | 001 |
/// | BBBBB | 5 | رقم البناء (Building) | 00001 |
/// 
/// **BuildingType Values (نوع البناء):**
/// | Value | Name | Arabic |
/// |-------|------|--------|
/// | 1 | Residential | سكني |
/// | 2 | Commercial | تجاري |
/// | 3 | MixedUse | مختلط |
/// | 4 | Industrial | صناعي |
/// 
/// **BuildingStatus Values (حالة البناء):**
/// | Value | Name | Arabic |
/// |-------|------|--------|
/// | 1 | Existing | قائم |
/// | 2 | UnderConstruction | قيد الإنشاء |
/// | 3 | Damaged | متضرر |
/// | 4 | Destroyed | مدمر |
/// | 5 | Demolished | مهدوم |
/// | 99 | Unknown | غير معروف |
/// 
/// **Permissions:**
/// - Buildings_View (4000) - CanViewAllBuildings
/// - Buildings_Create (4001) - CanCreateBuildings
/// - Buildings_Update (4002) - CanEditBuildings
/// - Buildings_Delete (4003) - CanDeleteBuildings
/// - Buildings_Lock (4005) - CanLockBuildings (Admin, DataManager)
/// 
/// **Building Geometry (PostGIS):**
/// 
/// Buildings support polygon geometry stored via PostGIS (SRID 4326 / WGS84).
/// All endpoints that return building data include `buildingGeometryWkt` in responses.
/// 
/// | Field | Type | Description |
/// |-------|------|-------------|
/// | `latitude` | decimal? | GPS latitude (center or polygon centroid) |
/// | `longitude` | decimal? | GPS longitude (center or polygon centroid) |
/// | `buildingGeometryWkt` | string? | WKT geometry (POLYGON or POINT) |
/// 
/// **WKT coordinate order:** longitude latitude (X Y) — e.g. `POLYGON((37.134 36.202, ...))` 
/// 
/// **Frontend rendering:**
/// - Parse `buildingGeometryWkt` to detect type: starts with `POLYGON` → render footprint, starts with `POINT` → render marker
/// - If `buildingGeometryWkt` is `null`, fall back to `latitude`/`longitude` as a marker
/// - If all three are `null`, the building has no spatial data
/// </remarks>
[ApiController]
[Route("api/v1/[controller]")]
[Authorize]
[Produces("application/json")]
public class BuildingsController : ControllerBase
{
    private readonly IMediator _mediator;

    public BuildingsController(IMediator mediator)
    {
        _mediator = mediator;
    }

    // ==================== CREATE ====================

    /// <summary>
    /// Create a new building 
    /// </summary>
    /// <remarks>
    /// Creates a new building record with administrative codes and details.
    /// إنشاء مبنى جديد
    /// 
    /// **Required Permission**: Buildings_Create (4001) - CanCreateBuildings policy
    /// 
    /// **Building Code Auto-Generation:**
    /// The system automatically generates a 17-digit building code from the administrative codes:
    /// `{governorateCode}{districtCode}{subDistrictCode}{communityCode}{neighborhoodCode}{buildingNumber}`
    /// 
    /// **Example Request:**
    /// ```json
    /// {
    ///   "governorateCode": "01",
    ///   "districtCode": "01",
    ///   "subDistrictCode": "01",
    ///   "communityCode": "003",
    ///   "neighborhoodCode": "002",
    ///   "buildingNumber": "00001",
    ///   "buildingType": 1,
    ///   "buildingStatus": 1,
    ///   "numberOfPropertyUnits": 10,
    ///   "numberOfApartments": 8,
    ///   "numberOfShops": 2,
    ///   "latitude": 36.2021,
    ///   "longitude": 37.1343,
    ///   "buildingGeometryWkt": "POLYGON((37.1340 36.2018, 37.1346 36.2018, 37.1346 36.2024, 37.1340 36.2024, 37.1340 36.2018))",
    ///   "locationDescription": "بجانب المسجد الكبير",
    ///   "notes": "بناء سكني مؤلف من 5 طوابق"
    /// }
    /// ```
    /// 
    /// **Geometry Input Options:**
    /// - **Polygon only**: Provide `buildingGeometryWkt` — `latitude`/`longitude` will be computed from the centroid
    /// - **Point only**: Provide `latitude`/`longitude` — a POINT geometry will be auto-created
    /// - **Both**: Provide all three — polygon is stored as-is, lat/lng as provided
    /// - **Neither**: Building is created without spatial data (can be added later via `PUT /{id}/geometry`)
    /// 
    /// **Example Response:**
    /// ```json
    /// {
    ///   "id": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
    ///   "buildingId": "01010100300200001",
    ///   "buildingIdFormatted": "01-01-01-003-002-00001",
    ///   "buildingType": 1,
    ///   "status": 1,
    ///   "latitude": 36.2021,
    ///   "longitude": 37.1343,
    ///   "buildingGeometryWkt": "POLYGON((37.1340 36.2018, 37.1346 36.2018, 37.1346 36.2024, 37.1340 36.2024, 37.1340 36.2018))",
    ///   "createdAtUtc": "2026-01-31T10:00:00Z"
    /// }
    /// ```
    ///
    /// **Geometry in Response:**
    /// - If `buildingGeometryWkt` was provided as POLYGON, `latitude`/`longitude` are the centroid
    /// - If only `latitude`/`longitude` were provided, `buildingGeometryWkt` returns a POINT geometry
    /// - WKT coordinate order: **longitude latitude** (X Y), SRID 4326 (WGS84)
    /// </remarks>
    /// <param name="command">Building creation details</param>
    /// <returns>Created building details</returns>
    /// <response code="201">Building created successfully</response>
    /// <response code="400">Invalid request or building code already exists</response>
    /// <response code="401">Not authenticated</response>
    /// <response code="403">Missing required permission - requires Buildings_Create (4001)</response>
    /// <response code="409">Building with same code already exists</response>
    [HttpPost]
    [Authorize(Policy = "CanCreateBuildings")]
    [ProducesResponseType(typeof(BuildingDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<BuildingDto>> CreateBuilding([FromBody] CreateBuildingCommand command)
    {
        var result = await _mediator.Send(command);
        return CreatedAtAction(nameof(GetBuilding), new { id = result.Id }, result);
    }

    // ==================== REGISTER (QGIS) ====================

    /// <summary>
    /// Register a new building from QGIS plugin (minimal data)
    /// </summary>
    /// <remarks>
    /// Creates a building shell with administrative codes + polygon geometry only.
    /// Used by QGIS plugin. Full building details are provided later via field survey import (.uhc).
    ///
    /// **Defaults:** BuildingType=Residential, Status=Unknown, all unit counts=0.
    /// Centroid latitude/longitude are auto-computed from the polygon geometry.
    ///
    /// تسجيل مبنى جديد من QGIS (بيانات أساسية فقط)
    ///
    /// **Required Permission**: Buildings_Create (4001) - CanCreateBuildings policy
    /// </remarks>
    /// <param name="command">Building registration data (admin codes + WKT polygon)</param>
    /// <returns>Created building details</returns>
    /// <response code="201">Building registered successfully</response>
    /// <response code="400">Invalid data (validation errors)</response>
    /// <response code="401">Not authenticated</response>
    /// <response code="403">Missing required permission</response>
    /// <response code="409">Building with this code already exists</response>
    [HttpPost("register")]
    [Authorize(Policy = "CanCreateBuildings")]
    [ProducesResponseType(typeof(BuildingDto), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<BuildingDto>> RegisterBuilding([FromBody] RegisterBuildingCommand command)
    {
        var result = await _mediator.Send(command);
        return CreatedAtAction(nameof(GetBuilding), new { id = result.Id }, result);
    }

    // ==================== GET BY ID ====================

    /// <summary>
    /// Get building by ID
    /// </summary>
    /// <remarks>
    /// Returns complete building details including all codes, attributes, and location data.
    /// عرض تفاصيل المبنى
    /// 
    /// **Required Permission**: Buildings_View (4000) - CanViewAllBuildings policy
    /// 
    /// **Example Response:**
    /// ```json
    /// {
    ///   "id": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
    ///   "buildingId": "01010100300200001",
    ///   "buildingIdFormatted": "01-01-01-003-002-00001",
    ///   "governorateCode": "01",
    ///   "governorateName": "حلب",
    ///   "districtCode": "01",
    ///   "districtName": "مدينة حلب",
    ///   "subDistrictCode": "01",
    ///   "subDistrictName": "حلب",
    ///   "communityCode": "003",
    ///   "communityName": "الجميلية",
    ///   "neighborhoodCode": "002",
    ///   "neighborhoodName": "العزيزية",
    ///   "buildingNumber": "00001",
    ///   "buildingType": 1,
    ///   "status": 1,
    ///   "numberOfPropertyUnits": 10,
    ///   "numberOfApartments": 8,
    ///   "numberOfShops": 2,
    ///   "buildingDocumentIds": [
    ///     "a1b2c3d4-e5f6-7890-abcd-ef1234567890"
    ///   ],
    ///   "latitude": 36.2021,
    ///   "longitude": 37.1343,
    ///   "buildingGeometryWkt": "POLYGON((37.1340 36.2018, 37.1346 36.2018, 37.1346 36.2024, 37.1340 36.2024, 37.1340 36.2018))",
    ///   "createdAtUtc": "2026-01-31T10:00:00Z"
    /// }
    /// ```
    /// </remarks>
    /// <param name="id">Building GUID</param>
    /// <returns>Building details</returns>
    /// <response code="200">Building found</response>
    /// <response code="401">Not authenticated</response>
    /// <response code="403">Missing required permission - requires Buildings_View (4000)</response>
    /// <response code="404">Building not found</response>
    [HttpGet("{id}")]
    [Authorize(Policy = "CanViewAllBuildings")]
    [ProducesResponseType(typeof(BuildingDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<BuildingDto>> GetBuilding(Guid id)
    {
        var query = new GetBuildingQuery { Id = id };
        var building = await _mediator.Send(query);

        if (building == null)
            return NotFound(new { error = $"Building with ID {id} not found." });

        return Ok(building);
    }

    // ==================== GET ALL ====================

    /// <summary>
    /// Get all buildings
    /// </summary>
    /// <remarks>
    /// Returns list of all buildings. For large datasets, use search endpoint with pagination.
    /// عرض جميع المباني
    /// 
    /// **Required Permission**: Buildings_View (4000) - CanViewAllBuildings policy
    /// 
    /// **Note**: For production use with large datasets, use `POST /search` with pagination.
    /// </remarks>
    /// <returns>List of all buildings</returns>
    /// <response code="200">Buildings retrieved successfully</response>
    /// <response code="401">Not authenticated</response>
    /// <response code="403">Missing required permission - requires Buildings_View (4000)</response>
    [HttpGet]
    [Authorize(Policy = "CanViewAllBuildings")]
    [ProducesResponseType(typeof(PagedResult<BuildingDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<PagedResult<BuildingDto>>> GetAllBuildings([FromQuery] GetAllBuildingsQuery query)
    {
        var result = await _mediator.Send(query);
        return Ok(result);
    }

    // ==================== SEARCH ====================

    /// <summary>
    /// Search buildings with filters and pagination
    /// </summary>
    /// <remarks>
    /// Search buildings with advanced filters and pagination support.
    /// البحث عن المباني
    /// 
    /// **Required Permission**: Buildings_View (4000) - CanViewAllBuildings policy
    /// 
    /// **Filter Options:**
    /// 
    /// | Filter | Type | Description |
    /// |--------|------|-------------|
    /// | governorateCode | string | Filter by governorate (محافظة) |
    /// | districtCode | string | Filter by district (مدينة) |
    /// | subDistrictCode | string | Filter by sub-district (بلدة) |
    /// | communityCode | string | Filter by community (قرية) |
    /// | neighborhoodCode | string | Filter by neighborhood (حي) |
    /// | buildingId | string | **Partial match** on building code (رمز البناء) - supports with/without dashes |
    /// | buildingNumber | string | Exact match on building number |
    /// | buildingType | int | 1=Residential, 2=Commercial, 3=MixedUse, 4=Industrial |
    /// | status | int | Building status |
    /// 
    /// **BuildingId Partial Match Examples:**
    /// - `"01-01"` → Finds all buildings starting with governorate 01, district 01
    /// - `"01010101"` → Finds buildings in specific area (works without dashes)
    /// - `"00001"` → Finds buildings with "00001" anywhere in the code
    /// 
    /// **Pagination:**
    /// - page: Page number (default: 1)
    /// - pageSize: Items per page (default: 20, max: 100)
    /// 
    /// **Sorting:**
    /// - sortBy: "buildingId", "createdDate", "status", "buildingType"
    /// - sortDescending: true/false (default: false)
    /// 
    /// **Example Request - Search by partial building code:**
    /// ```json
    /// {
    ///   "buildingId": "01-01-01",
    ///   "page": 1,
    ///   "pageSize": 20
    /// }
    /// ```
    /// 
    /// **Example Request - Filter by area and type:**
    /// ```json
    /// {
    ///   "governorateCode": "01",
    ///   "districtCode": "01",
    ///   "buildingType": 1,
    ///   "page": 1,
    ///   "pageSize": 20,
    ///   "sortBy": "createdDate",
    ///   "sortDescending": true
    /// }
    /// ```
    /// 
    /// **Example Response:**
    /// ```json
    /// {
    ///   "buildings": [
    ///     {
    ///       "id": "guid-here",
    ///       "buildingId": "01010100300200001",
    ///       "buildingIdFormatted": "01-01-01-003-002-00001",
    ///       "buildingType": 1,
    ///       "status": 1,
    ///       "latitude": 36.2021,
    ///       "longitude": 37.1343,
    ///       "buildingGeometryWkt": "POLYGON((37.1340 36.2018, 37.1346 36.2018, 37.1346 36.2024, 37.1340 36.2024, 37.1340 36.2018))"
    ///     }
    ///   ],
    ///   "totalCount": 150,
    ///   "page": 1,
    ///   "pageSize": 20,
    ///   "totalPages": 8,
    ///   "hasPreviousPage": false,
    ///   "hasNextPage": true
    /// }
    /// ```
    /// </remarks>
    /// <param name="query">Search criteria with filters and pagination</param>
    /// <returns>Paginated list of buildings</returns>
    /// <response code="200">Buildings retrieved successfully</response>
    /// <response code="401">Not authenticated</response>
    /// <response code="403">Missing required permission - requires Buildings_View (4000)</response>
    [HttpPost("search")]
    [Authorize(Policy = "CanViewAllBuildings")]
    [ProducesResponseType(typeof(SearchBuildingsResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<SearchBuildingsResponse>> SearchBuildings(
        [FromBody] SearchBuildingsQuery query)
    {
        var result = await _mediator.Send(query);
        return Ok(result);
    }

    // ==================== UPDATE ====================

    /// <summary>
    /// Update building details
    /// </summary>
    /// <remarks>
    /// Updates building attributes. Administrative codes cannot be changed after creation.
    /// تحديث بيانات المبنى
    /// 
    /// **Required Permission**: Buildings_Update (4002) - CanEditBuildings policy
    /// 
    /// **Updatable Fields:**
    /// - buildingType
    /// - buildingStatus
    /// - damageLevel
    /// - numberOfPropertyUnits
    /// - numberOfApartments
    /// - numberOfShops
    /// - numberOfFloors
    /// - yearOfConstruction
    /// - locationDescription
    /// - notes
    /// 
    /// **Cannot Change:**
    /// - Administrative codes (governorate, district, etc.)
    /// - buildingId (auto-generated from codes)
    /// 
    /// **Example Request:**
    /// ```json
    /// {
    ///   "buildingType": 3,
    ///   "buildingStatus": 1,
    ///   "numberOfPropertyUnits": 12,
    ///   "notes": "تم تحديث البيانات"
    /// }
    /// ```
    /// </remarks>
    /// <param name="id">Building ID</param>
    /// <param name="command">Update details</param>
    /// <returns>Updated building</returns>
    /// <response code="200">Building updated successfully</response>
    /// <response code="400">Invalid request or validation failed</response>
    /// <response code="401">Not authenticated</response>
    /// <response code="403">Missing required permission - requires Buildings_Update (4002)</response>
    /// <response code="404">Building not found</response>
    [HttpPut("{id}")]
    [Authorize(Policy = "CanEditBuildings")]
    [ProducesResponseType(typeof(BuildingDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<BuildingDto>> UpdateBuilding(
        Guid id,
        [FromBody] UpdateBuildingCommand command)
    {
        command.BuildingId = id;
        var building = await _mediator.Send(command);
        return Ok(building);
    }

    // ==================== UPDATE GEOMETRY ====================

    /// <summary>
    /// Update building geometry and coordinates
    /// </summary>
    /// <remarks>
    /// Updates GPS coordinates and/or polygon geometry for the building.
    /// تحديث إحداثيات المبنى
    /// 
    /// **Required Permission**: Buildings_Update (4002) - CanEditBuildings policy
    /// 
    /// **Fields:**
    /// - latitude: GPS latitude (-90 to 90)
    /// - longitude: GPS longitude (-180 to 180)
    /// - buildingGeometryWkt: Polygon in WKT format (optional)
    /// 
    /// **WKT Format Example:**
    /// ```
    /// POLYGON((37.1340 36.2020, 37.1345 36.2020, 37.1345 36.2025, 37.1340 36.2025, 37.1340 36.2020))
    /// ```
    /// 
    /// **Example Request - Point only:**
    /// ```json
    /// {
    ///   "latitude": 36.2021,
    ///   "longitude": 37.1343
    /// }
    /// ```
    /// 
    /// **Example Request - Polygon (building footprint):**
    /// ```json
    /// {
    ///   "latitude": 36.2021,
    ///   "longitude": 37.1343,
    ///   "buildingGeometryWkt": "POLYGON((37.1340 36.2018, 37.1346 36.2018, 37.1346 36.2024, 37.1340 36.2024, 37.1340 36.2018))"
    /// }
    /// ```
    /// 
    /// **Example Response:**
    /// ```json
    /// {
    ///   "id": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
    ///   "buildingId": "01010100300200001",
    ///   "buildingIdFormatted": "01-01-01-003-002-00001",
    ///   "latitude": 36.2021,
    ///   "longitude": 37.1343,
    ///   "buildingGeometryWkt": "POLYGON((37.1340 36.2018, 37.1346 36.2018, 37.1346 36.2024, 37.1340 36.2024, 37.1340 36.2018))",
    ///   "buildingType": 1,
    ///   "status": 1
    /// }
    /// ```
    /// </remarks>
    /// <param name="id">Building ID</param>
    /// <param name="command">Geometry update details</param>
    /// <returns>Updated building</returns>
    /// <response code="200">Geometry updated successfully</response>
    /// <response code="400">Invalid coordinates or geometry</response>
    /// <response code="401">Not authenticated</response>
    /// <response code="403">Missing required permission - requires Buildings_Update (4002)</response>
    /// <response code="404">Building not found</response>
    [HttpPut("{id}/geometry")]
    [Authorize(Policy = "CanEditBuildings")]
    [ProducesResponseType(typeof(BuildingDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<BuildingDto>> UpdateBuildingGeometry(
        Guid id,
        [FromBody] UpdateBuildingGeometryCommand command)
    {
        command.BuildingId = id;
        var building = await _mediator.Send(command);
        return Ok(building);
    }

    // ==================== DELETE (SOFT DELETE) ====================

    /// <summary>
    /// Delete building (soft delete)
    /// </summary>
    /// <remarks>
    /// Soft deletes a building - marks as deleted but retains data for audit.
    /// حذف المبنى (حذف ناعم)
    /// 
    /// **Required Permission**: Buildings_Delete (4003) - CanDeleteBuildings policy
    /// 
    /// **What happens:**
    /// - Sets `IsDeleted = true` on all affected entities
    /// - Records `DeletedAtUtc` timestamp and `DeletedBy` user ID
    /// - Entities no longer appear in queries (soft delete)
    /// - Data retained for audit and potential recovery
    ///
    /// **Cascade Delete Behavior**:
    /// This operation will soft delete:
    /// - The Building itself
    /// - All PropertyUnits in the building
    /// - All Households in those units
    /// - All Persons in those households
    /// - All PersonPropertyRelations for those persons
    /// - All Evidences linked to relations and persons
    ///
    /// **Survey Status Validation**:
    /// Delete operations are only allowed when the related survey is in **Draft** status.
    /// If the survey is Completed, Finalized, or Exported, deletion will be rejected.
    ///
    /// **Example Response**:
    /// ```json
    /// {
    ///   "primaryEntityId": "guid",
    ///   "primaryEntityType": "Building",
    ///   "affectedEntities": [
    ///     { "entityId": "guid", "entityType": "Building", "entityIdentifier": "01-01-01-003-002-00001" },
    ///     { "entityId": "guid", "entityType": "PropertyUnit", "entityIdentifier": "Unit-A-101" },
    ///     { "entityId": "guid", "entityType": "Household", "entityIdentifier": "Ahmed Family" },
    ///     { "entityId": "guid", "entityType": "Person", "entityIdentifier": "أحمد محمد علي" },
    ///     { "entityId": "guid", "entityType": "PersonPropertyRelation", "entityIdentifier": "Relation Owner" },
    ///     { "entityId": "guid", "entityType": "Evidence", "entityIdentifier": "contract.pdf" }
    ///   ],
    ///   "totalAffected": 15,
    ///   "deletedAtUtc": "2026-02-13T10:00:00Z",
    ///   "message": "Building deleted successfully along with 3 property unit(s), 2 household(s), 5 person(s), 4 relation(s), and 3 evidence(s)"
    /// }
    /// ```
    /// </remarks>
    /// <param name="id">Building ID to delete</param>
    /// <returns>Detailed information about all deleted entities</returns>
    /// <response code="200">Building and related data deleted successfully with detailed cascade information</response>
    /// <response code="400">Invalid request or survey status not Draft</response>
    /// <response code="401">Not authenticated</response>
    /// <response code="403">Missing required permission - requires Buildings_Delete (4003)</response>
    /// <response code="404">Building not found</response>
    [HttpDelete("{id}")]
    [Authorize(Policy = "CanDeleteBuildings")]
    [ProducesResponseType(typeof(TRRCMS.Application.Common.Models.DeleteResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<TRRCMS.Application.Common.Models.DeleteResultDto>> DeleteBuilding(Guid id)
    {
        var command = new DeleteBuildingCommand { BuildingId = id };
        var result = await _mediator.Send(command);
        return Ok(result);
    }

    // ==================== LOCK ENDPOINT ====================

    /// <summary>
    /// Lock or unlock a building
    /// قفل / فتح قفل المبنى
    /// </summary>
    /// <remarks>
    /// **Use Case**: Data Manager / Admin - Protect building data from import overwrites
    /// حماية بيانات المبنى من التحديث عبر الاستيراد
    ///
    /// **Purpose**: Locks or unlocks a building. When a building is locked, the import pipeline (.uhc commit)
    /// will **skip updating** this building's data from staging, while still mapping its ID so that dependent
    /// entities (PropertyUnits, Persons, Claims, Evidence) can still be committed normally.
    ///
    /// **Required Permission**: Buildings_Lock (4005) - CanLockBuildings policy (Admin, DataManager)
    ///
    /// **What it does**:
    /// - Sets `isLocked` to `true` (lock) or `false` (unlock) on the building
    /// - When locked: import pipeline commits skip `UpdateFromFieldSurvey()` for this building
    /// - When locked: building ID is still mapped so dependent entities resolve correctly
    /// - Logs the lock/unlock action in the audit trail
    ///
    /// **When to use**:
    /// - Building data has been manually verified/corrected and should not be overwritten by field data
    /// - Prevent field survey data from reverting office corrections
    /// - Temporarily freeze building attributes during review
    ///
    /// **Example request - Lock:**
    /// ```json
    /// {
    ///   "isLocked": true
    /// }
    /// ```
    ///
    /// **Example request - Unlock:**
    /// ```json
    /// {
    ///   "isLocked": false
    /// }
    /// ```
    ///
    /// **Note**: The `isLocked` and `isAssigned` flags are returned in all building-related responses
    /// (BuildingDto, BuildingMapDto, BuildingForAssignmentDto, assignment DTOs).
    /// </remarks>
    /// <param name="id">Building ID (GUID)</param>
    /// <param name="request">Lock state to set</param>
    /// <response code="204">Building lock state updated successfully</response>
    /// <response code="401">Not authenticated</response>
    /// <response code="403">Missing required permission - requires Buildings_Lock (4005)</response>
    /// <response code="404">Building not found</response>
    [HttpPut("{id}/lock")]
    [Authorize(Policy = "CanLockBuildings")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ToggleBuildingLock(Guid id, [FromBody] ToggleBuildingLockRequest request)
    {
        var command = new ToggleBuildingLockCommand(id, request.IsLocked);
        await _mediator.Send(command);
        return NoContent();
    }

    // ==================== MAP ENDPOINTS ====================

    /// <summary>
    /// Get buildings for map display
    /// </summary>
    /// <remarks>
    /// Returns lightweight building data optimized for map rendering.
    /// Use bounding box coordinates to limit results to visible area.
    /// عرض المباني على الخريطة
    /// 
    /// **Required Permission**: Buildings_View (4000) - CanViewAllBuildings policy
    /// 
    /// **Example Request:**
    /// ```json
    /// {
    ///   "northEastLat": 36.2100,
    ///   "northEastLng": 37.1500,
    ///   "southWestLat": 36.1900,
    ///   "southWestLng": 37.1200,
    ///   "buildingType": 1,
    ///   "maxResults": 500
    /// }
    /// ```
    ///
    /// **Example Response:**
    /// ```json
    /// [
    ///   {
    ///     "id": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
    ///     "buildingId": "01010100300200001",
    ///     "buildingIdFormatted": "01-01-01-003-002-00001",
    ///     "latitude": 36.2021,
    ///     "longitude": 37.1343,
    ///     "buildingGeometryWkt": "POLYGON((37.1340 36.2018, 37.1346 36.2018, 37.1346 36.2024, 37.1340 36.2024, 37.1340 36.2018))",
    ///     "status": "Existing",
    ///     "buildingType": "Residential",
    ///     "numberOfPropertyUnits": 8,
    ///     "numberOfApartments": 6,
    ///     "numberOfShops": 2
    ///   }
    /// ]
    /// ```
    /// 
    /// **Geometry Notes:**
    /// - `buildingGeometryWkt` is `null` for buildings without spatial data
    /// - POLYGON geometries can be rendered as building footprints on the map
    /// - POINT geometries should be rendered as markers
    /// - WKT coordinate order: **longitude latitude** (X Y)
    /// </remarks>
    /// <param name="query">Bounding box and filters</param>
    /// <returns>List of buildings with map data</returns>
    /// <response code="200">Buildings retrieved successfully</response>
    /// <response code="400">Invalid bounding box</response>
    /// <response code="401">Not authenticated</response>
    /// <response code="403">Missing required permission - requires Buildings_View (4000)</response>
    [HttpPost("map")]
    [Authorize(Policy = "CanViewAllBuildings")]
    [ProducesResponseType(typeof(List<BuildingMapDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<List<BuildingMapDto>>> GetBuildingsForMap(
        [FromBody] GetBuildingsForMapQuery query)
    {
        var buildings = await _mediator.Send(query);
        return Ok(buildings);
    }

    // ==================== POLYGON SEARCH (PostGIS) ====================

    /// <summary>
    /// Get buildings within a polygon area
    /// </summary>
    /// <remarks>
    /// Search for buildings that fall within a specified polygon using PostGIS ST_Within.
    /// البحث عن المباني داخل مضلع جغرافي
    /// 
    /// **Required Permission**: Buildings_View (4000) - CanViewAllBuildings policy
    /// 
    /// **Polygon Input Options:**
    /// 
    /// **Option 1: WKT Format (recommended for complex polygons)**
    /// ```json
    /// {
    ///   "polygonWkt": "POLYGON((37.13 36.20, 37.14 36.20, 37.14 36.21, 37.13 36.21, 37.13 36.20))"
    /// }
    /// ```
    /// 
    /// **Option 2: Coordinates Array (easier for frontend)**
    /// ```json
    /// {
    ///   "coordinates": [
    ///     [37.13, 36.20],
    ///     [37.14, 36.20],
    ///     [37.14, 36.21],
    ///     [37.13, 36.21]
    ///   ]
    /// }
    /// ```
    /// Note: Polygon will be auto-closed if first != last coordinate
    /// 
    /// **WKT Format Rules:**
    /// - Coordinates are in `longitude latitude` order (X Y)
    /// - First and last coordinate must be identical to close the polygon
    /// - Use SRID 4326 (WGS84 - GPS coordinates)
    /// 
    /// **Optional Filters:**
    /// - buildingType: 1=Residential, 2=Commercial, 3=MixedUse, 4=Industrial
    /// - status: Building status filter
    /// - damageLevel: Damage assessment filter
    /// 
    /// **Pagination:**
    /// - page: Page number (default: 1)
    /// - pageSize: Items per page (default: 20, max: 100)
    /// 
    /// **Performance Options:**
    /// - includeFullDetails: false (default) = lightweight response for map markers
    /// - includeFullDetails: true = full building details (slower)
    /// 
    /// **Example Request - Draw selection on map:**
    /// ```json
    /// {
    ///   "coordinates": [
    ///     [37.1340, 36.2020],
    ///     [37.1380, 36.2020],
    ///     [37.1380, 36.2060],
    ///     [37.1340, 36.2060]
    ///   ],
    ///   "buildingType": 1,
    ///   "page": 1,
    ///   "pageSize": 100,
    ///   "includeFullDetails": false
    /// }
    /// ```
    /// 
    /// **Example Response:**
    /// ```json
    /// {
    ///   "buildings": [
    ///     {
    ///       "id": "guid-here",
    ///       "buildingId": "01010100300200001",
    ///       "buildingIdFormatted": "01-01-01-003-002-00001",
    ///       "latitude": 36.2021,
    ///       "longitude": 37.1343,
    ///       "buildingGeometryWkt": "POLYGON((37.1340 36.2018, 37.1346 36.2018, 37.1346 36.2024, 37.1340 36.2024, 37.1340 36.2018))",
    ///       "buildingType": 1,
    ///       "status": 1,
    ///       "numberOfPropertyUnits": 8,
    ///       "neighborhoodName": "العزيزية",
    ///       "communityName": "الجميلية"
    ///     }
    ///   ],
    ///   "totalCount": 25,
    ///   "page": 1,
    ///   "pageSize": 100,
    ///   "totalPages": 1,
    ///   "polygonAreaSquareMeters": 156000.5,
    ///   "polygonWkt": "POLYGON((37.134 36.202, ...))"
    /// }
    /// ```
    /// </remarks>
    /// <param name="query">Polygon definition and optional filters</param>
    /// <returns>Buildings within the polygon with pagination</returns>
    /// <response code="200">Buildings retrieved successfully</response>
    /// <response code="400">Invalid polygon or coordinates</response>
    /// <response code="401">Not authenticated</response>
    /// <response code="403">Missing required permission - requires Buildings_View (4000)</response>
    [HttpPost("polygon")]
    [Authorize(Policy = "CanViewAllBuildings")]
    [ProducesResponseType(typeof(GetBuildingsInPolygonResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<GetBuildingsInPolygonResponse>> GetBuildingsInPolygon(
        [FromBody] GetBuildingsInPolygonQuery query)
    {
        var result = await _mediator.Send(query);
        return Ok(result);
    }

    // ==================== IMPORT BULK (sample buildings dataset) ====================

    /// <summary>
    /// Bulk-import / hot-reload sample buildings from a JSON dataset
    /// </summary>
    /// <remarks>
    /// Accepts the same JSON shape as the embedded
    /// <c>Data/buildings_sample_v1.json</c> seeded by the
    /// <c>SeedSampleBuildingsFromGIS</c> migration. Upserts by 17-digit
    /// BuildingId (insert if missing, update geometry in place if present),
    /// skips rows whose admin hierarchy isn't seeded yet. **Idempotent.**
    ///
    /// Use this whenever a new GIS shapefile arrives and you want to update an
    /// already-deployed DB without redeploying. For a permanent rollout, also
    /// commit a new <c>buildings_sample_v{n}.json</c> and a follow-up migration
    /// so fresh DBs pick up the new dataset automatically.
    ///
    /// Generate the JSON from a shapefile via:
    /// <code>
    /// dotnet run --project tools/SeedBuildingsFromShapefile -- \
    ///   --shapefile path/to/buidings.shp \
    ///   --output-json buildings.json
    /// </code>
    ///
    /// **Required Role**: <c>Admin</c> (matches the existing
    /// <c>POST /api/v1/Neighborhoods/import-bulk</c> policy).
    /// </remarks>
    /// <param name="command">Wrapper carrying the JSON payload.</param>
    /// <returns>Counts of inserted / updated / unchanged / skipped rows.</returns>
    /// <response code="200">Import succeeded; counts returned.</response>
    /// <response code="400">Payload malformed or missing required fields.</response>
    /// <response code="401">Not authenticated.</response>
    /// <response code="403">User lacks the required role.</response>
    [HttpPost("import-bulk")]
    [Authorize(Roles = "Administrator")]
    [ProducesResponseType(typeof(BuildingsImportSummary), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<BuildingsImportSummary>> ImportBulk(
        [FromBody] ImportBuildingsCommand command,
        CancellationToken cancellationToken = default)
    {
        var summary = await _mediator.Send(command, cancellationToken);
        return Ok(summary);
    }

    // ==================== HISTORY ====================

    /// <summary>
    /// Change history of a building: what changed, old and new values, when, and who did it
    /// </summary>
    /// <remarks>
    /// Newest first. Available to anyone who can view the building.
    /// A deleted building keeps its history.
    /// </remarks>
    /// <param name="id">Building GUID</param>
    /// <param name="includeRelated">Also return changes of the documents and relations that belong to the building (default true)</param>
    /// <param name="fromDate">Earliest change (UTC). Optional.</param>
    /// <param name="toDate">Latest change (UTC). Optional.</param>
    /// <param name="pageNumber">Page number, starting at 1</param>
    /// <param name="pageSize">Entries per page (1–100, default 50)</param>
    /// <param name="cancellationToken">Cancellation token</param>
    [HttpGet("{id:guid}/history")]
    [Authorize(Policy = "CanViewAllBuildings")]
    [ProducesResponseType(typeof(PagedResult<RecordHistoryEntryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PagedResult<RecordHistoryEntryDto>>> GetHistory(
        Guid id,
        [FromQuery] bool includeRelated = true,
        [FromQuery] DateTime? fromDate = null,
        [FromQuery] DateTime? toDate = null,
        [FromQuery] int pageNumber = 1,
        [FromQuery] int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        return Ok(await _mediator.Send(new GetRecordHistoryQuery
        {
            RecordType = AuditedRecordType.Building,
            RecordId = id,
            IncludeRelated = includeRelated,
            FromDate = fromDate,
            ToDate = toDate,
            PageNumber = pageNumber,
            PageSize = pageSize
        }, cancellationToken));
    }
}

/// <summary>
/// Request body for the lock/unlock building endpoint
/// </summary>
public class ToggleBuildingLockRequest
{
    /// <summary>
    /// True to lock the building, false to unlock
    /// </summary>
    public bool IsLocked { get; set; }
}

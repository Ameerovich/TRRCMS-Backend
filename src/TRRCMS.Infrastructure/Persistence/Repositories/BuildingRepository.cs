using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using NetTopologySuite.IO;
using TRRCMS.Application.Buildings.Dtos;
using TRRCMS.Application.Common.Interfaces;
using TRRCMS.Domain.Entities;
using TRRCMS.Domain.Enums;

namespace TRRCMS.Infrastructure.Persistence.Repositories;

/// <summary>
/// Building repository implementation with PostGIS spatial query support
/// </summary>
public class BuildingRepository : IBuildingRepository
{
    private readonly ApplicationDbContext _context;
    private readonly GeometryFactory _geometryFactory;
    private readonly WKTReader _wktReader;

    // SPATIAL CONVERSION CONSTANTS
    // For SRID 4326 (WGS84), distances are in DEGREES, not meters!
    // 1 degree latitude ≈ 111,320 meters (constant)
    // 1 degree longitude ≈ 111,320 * cos(latitude) meters (varies)
    private const double MetersPerDegree = 111320.0;

    // Map grid queries up to about one zoom-15 screen use the spatial index
    private const decimal SmallBoxSquareDegrees = 0.002m;

    public BuildingRepository(ApplicationDbContext context)
    {
        _context = context;
        // SRID 4326 = WGS84 (GPS coordinate system)
        _geometryFactory = new GeometryFactory(new PrecisionModel(), 4326);
        _wktReader = new WKTReader(_geometryFactory);
    }

    public async Task<Building?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return await _context.Buildings
            .Include(b => b.BuildingDocuments)
            .FirstOrDefaultAsync(b => b.Id == id && !b.IsDeleted, cancellationToken);
    }

    public async Task<Building?> GetByBuildingIdAsync(string buildingId, CancellationToken cancellationToken = default)
    {
        return await _context.Buildings
            .FirstOrDefaultAsync(b => b.BuildingId == buildingId && !b.IsDeleted, cancellationToken);
    }

    public async Task AddFormerCodeAsync(BuildingFormerCode formerCode, CancellationToken cancellationToken = default)
    {
        await _context.BuildingFormerCodes.AddAsync(formerCode, cancellationToken);
    }

    public async Task<List<Building>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        return await _context.Buildings
            .Where(b => !b.IsDeleted)
            .OrderBy(b => b.BuildingId)
            .ToListAsync(cancellationToken);
    }

    public async Task<Building> AddAsync(Building building, CancellationToken cancellationToken = default)
    {
        await _context.Buildings.AddAsync(building, cancellationToken);
        return building;
    }

    public async Task UpdateAsync(Building building, CancellationToken cancellationToken = default)
    {
        _context.Buildings.Update(building);
        await Task.CompletedTask;
    }

    public async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        return await _context.SaveChangesAsync(cancellationToken);
    }

    public IQueryable<Building> GetQueryable()
    {
        return _context.Buildings
            .Where(b => !b.IsDeleted)
            .AsQueryable();
    }

    public async Task<bool> HasPropertyUnitsAsync(Guid buildingId, CancellationToken cancellationToken = default)
    {
        return await _context.PropertyUnits
            .AnyAsync(pu => pu.BuildingId == buildingId && !pu.IsDeleted, cancellationToken);
    }

    public async Task<bool> HasActiveSurveysAsync(Guid buildingId, CancellationToken cancellationToken = default)
    {
        // Active surveys = Draft (not yet Finalized)
        return await _context.Surveys
            .AnyAsync(s => s.BuildingId == buildingId
                       && !s.IsDeleted
                       && s.Status == SurveyStatus.Draft,
                       cancellationToken);
    }

    public async Task<(List<Building> Buildings, int TotalCount)> SearchBuildingsAsync(
        string? governorateCode = null,
        string? districtCode = null,
        string? subDistrictCode = null,
        string? communityCode = null,
        string? neighborhoodCode = null,
        string? buildingId = null,
        string? buildingNumber = null,
        decimal? latitude = null,
        decimal? longitude = null,
        int? radiusMeters = null,
        BuildingStatus? status = null,
        BuildingType? buildingType = null,
        int page = 1,
        int pageSize = 20,
        string? sortBy = null,
        bool sortDescending = false,
        CancellationToken cancellationToken = default)
    {
        var query = _context.Buildings
            .Where(b => !b.IsDeleted)
            .AsQueryable();

        // Apply administrative hierarchy filters
        if (!string.IsNullOrWhiteSpace(governorateCode))
            query = query.Where(b => b.GovernorateCode == governorateCode);

        if (!string.IsNullOrWhiteSpace(districtCode))
            query = query.Where(b => b.DistrictCode == districtCode);

        if (!string.IsNullOrWhiteSpace(subDistrictCode))
            query = query.Where(b => b.SubDistrictCode == subDistrictCode);

        if (!string.IsNullOrWhiteSpace(communityCode))
            query = query.Where(b => b.CommunityCode == communityCode);

        if (!string.IsNullOrWhiteSpace(neighborhoodCode))
            query = query.Where(b => b.NeighborhoodCode == neighborhoodCode);

        // PARTIAL MATCH: Apply buildingId filter with dash normalization
        // Supports both formatted (01-01-01-001-001-00001) and 
        // unformatted (01010100100100001) input
        if (!string.IsNullOrWhiteSpace(buildingId))
        {
            var normalizedBuildingId = buildingId.Replace("-", "");
            query = query.Where(b => b.BuildingId.Contains(normalizedBuildingId));
        }

        if (!string.IsNullOrWhiteSpace(buildingNumber))
            query = query.Where(b => b.BuildingNumber == buildingNumber);

        // FIX: Apply spatial filter with PROPER meter-to-degree conversion
        // SRID 4326 uses DEGREES, not meters!
        // Also handles buildings added BEFORE PostGIS was enabled
        // (they have BuildingGeometry = null but may have Latitude/Longitude)
        if (latitude.HasValue && longitude.HasValue && radiusMeters.HasValue)
        {
            // Convert meters to approximate degrees
            // 1 degree ≈ 111,320 meters at equator
            // This is approximate but good enough for small radii
            double radiusDegrees = radiusMeters.Value / MetersPerDegree;

            // Calculate bounding box for fallback search
            decimal minLat = latitude.Value - (decimal)radiusDegrees;
            decimal maxLat = latitude.Value + (decimal)radiusDegrees;
            decimal minLng = longitude.Value - (decimal)radiusDegrees;
            decimal maxLng = longitude.Value + (decimal)radiusDegrees;

            var point = _geometryFactory.CreatePoint(
                new Coordinate((double)longitude.Value, (double)latitude.Value));

            // Search buildings that have geometry OR have lat/lng coordinates
            query = query.Where(b =>
                // Option 1: Buildings with PostGIS geometry
                (b.BuildingGeometry != null && 
                 b.BuildingGeometry.IsWithinDistance(point, radiusDegrees))
                ||
                // Option 2: Buildings without geometry but with lat/lng (pre-PostGIS buildings)
                (b.BuildingGeometry == null && 
                 b.Latitude.HasValue && b.Longitude.HasValue &&
                 b.Latitude >= minLat && b.Latitude <= maxLat &&
                 b.Longitude >= minLng && b.Longitude <= maxLng)
            );
        }

        // Apply attribute filters
        if (status.HasValue)
            query = query.Where(b => b.Status == status.Value);

        if (buildingType.HasValue)
            query = query.Where(b => b.BuildingType == buildingType.Value);

        // Get total count
        var totalCount = await query.CountAsync(cancellationToken);

        // Apply sorting
        query = (sortBy?.ToLower()) switch
        {
            "buildingid" => sortDescending
                ? query.OrderByDescending(b => b.BuildingId)
                : query.OrderBy(b => b.BuildingId),
            "createddate" => sortDescending
                ? query.OrderByDescending(b => b.CreatedAtUtc)
                : query.OrderBy(b => b.CreatedAtUtc),
            "status" => sortDescending
                ? query.OrderByDescending(b => b.Status)
                : query.OrderBy(b => b.Status),
            "buildingtype" => sortDescending
                ? query.OrderByDescending(b => b.BuildingType)
                : query.OrderBy(b => b.BuildingType),
            _ => query.OrderBy(b => b.BuildingId)
        };

        // Apply pagination
        var buildings = await query
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        return (buildings, totalCount);
    }

    /// <summary>
    /// Get buildings within radius of a point (in METERS)
    /// Handles both PostGIS geometry and lat/lng fallback
    /// </summary>
    public async Task<List<Building>> GetBuildingsWithinRadiusAsync(
        decimal latitude,
        decimal longitude,
        int radiusMeters,
        CancellationToken cancellationToken = default)
    {
        // Convert meters to degrees
        double radiusDegrees = radiusMeters / MetersPerDegree;

        // Calculate bounding box for fallback
        decimal minLat = latitude - (decimal)radiusDegrees;
        decimal maxLat = latitude + (decimal)radiusDegrees;
        decimal minLng = longitude - (decimal)radiusDegrees;
        decimal maxLng = longitude + (decimal)radiusDegrees;

        var point = _geometryFactory.CreatePoint(
            new Coordinate((double)longitude, (double)latitude));

        return await _context.Buildings
            .Where(b => !b.IsDeleted &&
                (
                    // Buildings with geometry
                    (b.BuildingGeometry != null && 
                     b.BuildingGeometry.IsWithinDistance(point, radiusDegrees))
                    ||
                    // Buildings without geometry (fallback)
                    (b.BuildingGeometry == null && 
                     b.Latitude.HasValue && b.Longitude.HasValue &&
                     b.Latitude >= minLat && b.Latitude <= maxLat &&
                     b.Longitude >= minLng && b.Longitude <= maxLng)
                ))
            .OrderBy(b => b.BuildingGeometry != null 
                ? b.BuildingGeometry.Distance(point) 
                : double.MaxValue)
            .ToListAsync(cancellationToken);
    }

    public async Task<List<Building>> GetBuildingsInPolygonAsync(
        string polygonWkt,
        CancellationToken cancellationToken = default)
    {
        var polygon = _wktReader.Read(polygonWkt);
        polygon.SRID = 4326;

        return await _context.Buildings
            .Where(b => !b.IsDeleted &&
                        b.BuildingGeometry != null &&
                        b.BuildingGeometry.Within(polygon))
            .OrderBy(b => b.BuildingId)
            .ToListAsync(cancellationToken);
    }

    public async Task<(List<Building> Buildings, int TotalCount)> SearchBuildingsInPolygonAsync(
        string polygonWkt,
        BuildingType? buildingType = null,
        BuildingStatus? status = null,
        int page = 1,
        int pageSize = 100,
        CancellationToken cancellationToken = default)
    {
        var polygon = _wktReader.Read(polygonWkt);
        polygon.SRID = 4326;

        var query = _context.Buildings
            .Where(b => !b.IsDeleted)
            .Where(b => b.BuildingGeometry != null && b.BuildingGeometry.Within(polygon))
            .AsQueryable();

        if (buildingType.HasValue)
            query = query.Where(b => b.BuildingType == buildingType.Value);

        if (status.HasValue)
            query = query.Where(b => b.Status == status.Value);

        var totalCount = await query.CountAsync(cancellationToken);

        page = page < 1 ? 1 : page;
        pageSize = pageSize < 1 ? 100 : (pageSize > 1000 ? 1000 : pageSize);

        var buildings = await query
            .OrderBy(b => b.BuildingId)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        return (buildings, totalCount);
    }

    public async Task<List<BuildingMapDto>> GetMapBuildingsInBoundingBoxAsync(
        decimal minLatitude,
        decimal maxLatitude,
        decimal minLongitude,
        decimal maxLongitude,
        BuildingType? buildingType = null,
        BuildingStatus? status = null,
        int maxResults = 10000,
        bool includeGeometry = true,
        CancellationToken cancellationToken = default)
    {
        var query = BuildingsInBoundingBox(minLatitude, maxLatitude, minLongitude, maxLongitude);

        if (buildingType.HasValue)
            query = query.Where(b => b.BuildingType == buildingType.Value);

        if (status.HasValue)
            query = query.Where(b => b.Status == status.Value);

        var rows = await query
            .OrderBy(b => b.BuildingId)
            .Take(maxResults)
            .Select(b => new
            {
                b.Id,
                b.BuildingId,
                b.BuildingNumber,
                b.Latitude,
                b.Longitude,
                Geometry = includeGeometry ? b.BuildingGeometry : null,
                b.Status,
                b.BuildingType,
                b.NumberOfPropertyUnits,
                b.NumberOfApartments,
                b.NumberOfShops,
                b.IsAssigned,
                b.IsLocked,
                HasActiveAssignment = _context.BuildingAssignments
                    .Any(a => a.BuildingId == b.Id && a.IsActive && !a.IsDeleted)
            })
            .ToListAsync(cancellationToken);

        return rows.Select(r => new BuildingMapDto
        {
            Id = r.Id,
            BuildingId = r.BuildingId,
            BuildingNumber = r.BuildingNumber,
            Latitude = r.Latitude,
            Longitude = r.Longitude,
            BuildingGeometryWkt = r.Geometry?.AsText(),
            Status = r.Status.ToString(),
            BuildingType = r.BuildingType.ToString(),
            NumberOfPropertyUnits = r.NumberOfPropertyUnits,
            NumberOfApartments = r.NumberOfApartments,
            NumberOfShops = r.NumberOfShops,
            IsAssigned = r.IsAssigned,
            IsLocked = r.IsLocked,
            HasActiveAssignment = r.HasActiveAssignment
        }).ToList();
    }

    public async Task<List<BuildingMapGridCellDto>> GetMapGridInBoundingBoxAsync(
        decimal minLatitude,
        decimal maxLatitude,
        decimal minLongitude,
        decimal maxLongitude,
        double cellSizeDegrees,
        CancellationToken cancellationToken = default)
    {
        // A small box is answered by the spatial index. A city-wide box matches most rows,
        // where the stored coordinates are about 4x faster (0.6s vs 2.4s at 235k buildings).
        var isSmallBox = (maxLatitude - minLatitude) * (maxLongitude - minLongitude) < SmallBoxSquareDegrees;
        var buildings = isSmallBox
            ? BuildingsInBoundingBox(minLatitude, maxLatitude, minLongitude, maxLongitude)
                .Where(b => b.Latitude.HasValue && b.Longitude.HasValue)
            : _context.Buildings
                .AsNoTracking()
                .Where(b => !b.IsDeleted &&
                    b.Latitude >= minLatitude && b.Latitude <= maxLatitude &&
                    b.Longitude >= minLongitude && b.Longitude <= maxLongitude);

        return await buildings
            .Select(b => new
            {
                Latitude = (double)b.Latitude!.Value,
                Longitude = (double)b.Longitude!.Value,
                Assigned = _context.BuildingAssignments
                    .Any(a => a.BuildingId == b.Id && a.IsActive && !a.IsDeleted) ? 1 : 0
            })
            .GroupBy(b => new
            {
                Row = Math.Floor(b.Latitude / cellSizeDegrees),
                Column = Math.Floor(b.Longitude / cellSizeDegrees)
            })
            .Select(g => new BuildingMapGridCellDto
            {
                Latitude = g.Average(b => b.Latitude),
                Longitude = g.Average(b => b.Longitude),
                Count = g.Count(),
                AssignedCount = g.Sum(b => b.Assigned)
            })
            .ToListAsync(cancellationToken);
    }

    private IQueryable<Building> BuildingsInBoundingBox(
        decimal minLatitude,
        decimal maxLatitude,
        decimal minLongitude,
        decimal maxLongitude)
    {
        var envelope = new Envelope(
            (double)minLongitude, (double)maxLongitude,
            (double)minLatitude, (double)maxLatitude);

        var boundingBox = _geometryFactory.ToGeometry(envelope);
        boundingBox.SRID = 4326;

        // Search both buildings with geometry AND without
        return _context.Buildings
            .AsNoTracking()
            .Where(b => !b.IsDeleted &&
                (
                    // Buildings with geometry
                    (b.BuildingGeometry != null && b.BuildingGeometry.Intersects(boundingBox))
                    ||
                    // Buildings without geometry (fallback to lat/lng)
                    (b.BuildingGeometry == null && 
                     b.Latitude.HasValue && b.Longitude.HasValue &&
                     b.Latitude >= minLatitude && b.Latitude <= maxLatitude &&
                     b.Longitude >= minLongitude && b.Longitude <= maxLongitude)
                ));
    }

    public async Task<double?> GetDistanceBetweenBuildingsAsync(
        Guid buildingId1,
        Guid buildingId2,
        CancellationToken cancellationToken = default)
    {
        var building1 = await _context.Buildings
            .Where(b => b.Id == buildingId1 && !b.IsDeleted)
            .Select(b => b.BuildingGeometry)
            .FirstOrDefaultAsync(cancellationToken);

        var building2 = await _context.Buildings
            .Where(b => b.Id == buildingId2 && !b.IsDeleted)
            .Select(b => b.BuildingGeometry)
            .FirstOrDefaultAsync(cancellationToken);

        if (building1 == null || building2 == null)
            return null;

        var distanceDegrees = building1.Distance(building2);
        var avgLatitude = (building1.Centroid.Y + building2.Centroid.Y) / 2;
        var metersPerDegree = MetersPerDegree * Math.Cos(avgLatitude * Math.PI / 180);

        return distanceDegrees * metersPerDegree;
    }

    public async Task<List<Building>> GetBuildingsIntersectingAsync(
        string geometryWkt,
        Guid? excludeBuildingId = null,
        CancellationToken cancellationToken = default)
    {
        var geometry = _wktReader.Read(geometryWkt);
        geometry.SRID = 4326;

        var query = _context.Buildings
            .Where(b => !b.IsDeleted &&
                        b.BuildingGeometry != null &&
                        b.BuildingGeometry.Intersects(geometry));

        if (excludeBuildingId.HasValue)
            query = query.Where(b => b.Id != excludeBuildingId.Value);

        return await query
            .OrderBy(b => b.BuildingId)
            .ToListAsync(cancellationToken);
    }

    public async Task<List<Building>> GetNearestBuildingsAsync(
        decimal latitude,
        decimal longitude,
        int count = 10,
        CancellationToken cancellationToken = default)
    {
        var point = _geometryFactory.CreatePoint(
            new Coordinate((double)longitude, (double)latitude));

        return await _context.Buildings
            .Where(b => !b.IsDeleted && b.BuildingGeometry != null)
            .OrderBy(b => b.BuildingGeometry!.Distance(point))
            .Take(count)
            .ToListAsync(cancellationToken);
    }

    public async Task<Dictionary<BuildingStatus, int>> GetStatusCountsAsync(
        CancellationToken cancellationToken = default)
    {
        return await _context.Buildings
            .Where(b => !b.IsDeleted)
            .GroupBy(b => b.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Status, x => x.Count, cancellationToken);
    }

    public async Task<(int TotalBuildings, int TotalPropertyUnits)> GetBuildingAndUnitCountsAsync(
        CancellationToken cancellationToken = default)
    {
        var totalBuildings = await _context.Buildings
            .Where(b => !b.IsDeleted)
            .CountAsync(cancellationToken);

        var totalPropertyUnits = await _context.Buildings
            .Where(b => !b.IsDeleted)
            .SumAsync(b => b.NumberOfPropertyUnits, cancellationToken);

        return (totalBuildings, totalPropertyUnits);
    }

    public async Task<List<(int Year, int Month, int Count)>> GetMonthlyCreationCountsAsync(
        DateTime? from = null, DateTime? to = null,
        CancellationToken cancellationToken = default)
    {
        var query = _context.Buildings.Where(b => !b.IsDeleted);
        if (from.HasValue) query = query.Where(b => b.CreatedAtUtc >= from.Value);
        if (to.HasValue) query = query.Where(b => b.CreatedAtUtc <= to.Value);

        var results = await query
            .GroupBy(b => new { b.CreatedAtUtc.Year, b.CreatedAtUtc.Month })
            .Select(g => new { g.Key.Year, g.Key.Month, Count = g.Count() })
            .OrderBy(x => x.Year).ThenBy(x => x.Month)
            .ToListAsync(cancellationToken);

        return results.Select(r => (r.Year, r.Month, r.Count)).ToList();
    }

    public async Task<List<(string NeighborhoodCode, int BuildingCount, int PropertyUnitCount)>> GetCountsByNeighborhoodAsync(
        CancellationToken cancellationToken = default)
    {
        // Group by the full hierarchy code (GovernorateCode + DistrictCode + SubDistrictCode + CommunityCode + NeighborhoodCode)
        // to match Neighborhood.FullCode (12 digits), not just the 3-digit NeighborhoodCode
        var results = await _context.Buildings
            .Where(b => !b.IsDeleted)
            .GroupBy(b => b.GovernorateCode + b.DistrictCode + b.SubDistrictCode + b.CommunityCode + b.NeighborhoodCode)
            .Select(g => new
            {
                NeighborhoodCode = g.Key,
                BuildingCount = g.Count(),
                PropertyUnitCount = g.Sum(b => b.NumberOfPropertyUnits)
            })
            .OrderBy(x => x.NeighborhoodCode)
            .ToListAsync(cancellationToken);

        return results.Select(r => (r.NeighborhoodCode, r.BuildingCount, r.PropertyUnitCount)).ToList();
    }
}

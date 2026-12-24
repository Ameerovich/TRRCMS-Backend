using Microsoft.EntityFrameworkCore;
using TRRCMS.Application.Common.Interfaces;
using TRRCMS.Application.Import;
using TRRCMS.Application.Import.Dtos;
using TRRCMS.Domain.Entities;
using TRRCMS.Domain.Entities.Staging;
using TRRCMS.Infrastructure.Persistence;

namespace TRRCMS.Infrastructure.Services;

/// <inheritdoc />
public class PackageBuildingResolver : IPackageBuildingResolver
{
    private readonly ApplicationDbContext _context;

    public PackageBuildingResolver(ApplicationDbContext context)
    {
        _context = context;
    }

    // Ids come before codes: a code can be edited, or given to another building
    public async Task<PackageBuildingMatch?> ResolveAsync(
        StagingBuilding staging, CancellationToken cancellationToken = default)
    {
        var match = await ByServerIdAsync(staging, cancellationToken)
            ?? await ByAssignmentAsync(staging, cancellationToken);
        if (match is not null)
            return await WithCodeHistoryAsync(match, staging, cancellationToken);

        var earlier = await ByEarlierImportAsync(staging, cancellationToken);
        if (earlier is not null)
        {
            earlier = await WithCodeHistoryAsync(earlier, staging, cancellationToken);
            if (earlier.PackageCodeIsFormer || earlier.Building.BuildingId == staging.GetBuildingCode())
                return earlier;
        }

        // A code that never was the earlier building's was corrected on the tablet: a building that
        // really has it comes first
        match = await ByCurrentCodeAsync(staging, cancellationToken)
            ?? await ByFormerCodeAsync(staging, cancellationToken);
        return match is null ? earlier : await WithCodeHistoryAsync(match, staging, cancellationToken);
    }

    private async Task<PackageBuildingMatch> WithCodeHistoryAsync(
        PackageBuildingMatch match, StagingBuilding staging, CancellationToken ct)
    {
        var code = staging.GetBuildingCode();
        return match with
        {
            PackageCodeIsFormer = code != match.Building.BuildingId
                && await _context.BuildingFormerCodes.AnyAsync(f => f.BuildingId == match.Building.Id && f.Code == code, ct)
        };
    }

    public async Task<List<BuildingUpdateNoticeDto>> GetNoticesAsync(
        Guid importPackageId, CancellationToken cancellationToken = default)
    {
        var pending = await _context.StagingBuildings.AsNoTracking()
            .Where(b => b.ImportPackageId == importPackageId && b.CommittedEntityId == null)
            .ToListAsync(cancellationToken);

        var notices = new List<BuildingUpdateNoticeDto>();
        foreach (var staging in pending)
        {
            var match = await ResolveAsync(staging, cancellationToken);
            if (match is not null && PackageBuildingNotice.Create(staging, match) is { } notice)
                notices.Add(notice);
        }
        return notices;
    }

    // A tablet may simply use the server's id (of the building or its assignment) as its own building id,
    // so buildings.id is tried as well

    private async Task<PackageBuildingMatch?> ByServerIdAsync(StagingBuilding staging, CancellationToken ct)
    {
        var building = (staging.ServerBuildingId is { } id ? await FindAsync(id, ct) : null)
            ?? await FindAsync(staging.OriginalEntityId, ct);
        return Match(building, PackageBuildingMatchKind.ServerId);
    }

    private async Task<PackageBuildingMatch?> ByAssignmentAsync(StagingBuilding staging, CancellationToken ct)
    {
        // A cancelled or completed assignment still tells which building was downloaded
        var buildingId = await _context.BuildingAssignments.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.Id == staging.AssignmentId || a.Id == staging.OriginalEntityId)
            .OrderByDescending(a => a.Id == staging.AssignmentId)
            .Select(a => (Guid?)a.BuildingId)
            .FirstOrDefaultAsync(ct);
        return Match(buildingId is { } id ? await FindAsync(id, ct) : null, PackageBuildingMatchKind.Assignment);
    }

    private async Task<PackageBuildingMatch?> ByEarlierImportAsync(StagingBuilding staging, CancellationToken ct)
    {
        var buildingId = await _context.StagingBuildings.AsNoTracking()
            .Where(b => b.OriginalEntityId == staging.OriginalEntityId
                && b.ImportPackageId != staging.ImportPackageId
                && b.CommittedEntityId != null)
            .OrderByDescending(b => b.StagedAtUtc)
            .Select(b => b.CommittedEntityId)
            .FirstOrDefaultAsync(ct);
        return Match(buildingId is { } id ? await FindAsync(id, ct) : null, PackageBuildingMatchKind.EarlierImport);
    }

    private async Task<PackageBuildingMatch?> ByCurrentCodeAsync(StagingBuilding staging, CancellationToken ct)
    {
        var code = staging.GetBuildingCode();
        var building = await _context.Buildings.FirstOrDefaultAsync(b => b.BuildingId == code, ct);
        if (building is null)
            return null;

        var previousHolder = await FindByFormerCodeAsync(code, ct);
        return new PackageBuildingMatch(building, PackageBuildingMatchKind.CurrentCode,
            previousHolder?.Id == building.Id ? null : previousHolder);
    }

    private async Task<PackageBuildingMatch?> ByFormerCodeAsync(StagingBuilding staging, CancellationToken ct) =>
        Match(await FindByFormerCodeAsync(staging.GetBuildingCode(), ct), PackageBuildingMatchKind.FormerCode);

    private Task<Building?> FindByFormerCodeAsync(string code, CancellationToken ct) =>
        (from former in _context.BuildingFormerCodes
         join building in _context.Buildings on former.BuildingId equals building.Id
         where former.Code == code
         orderby former.ReplacedAtUtc descending
         select building).FirstOrDefaultAsync(ct);

    /// <summary>Deleted buildings are hidden by the global query filter and never match.</summary>
    private Task<Building?> FindAsync(Guid id, CancellationToken ct) =>
        _context.Buildings.FirstOrDefaultAsync(b => b.Id == id, ct);

    private static PackageBuildingMatch? Match(Building? building, PackageBuildingMatchKind matchedBy) =>
        building is null ? null : new PackageBuildingMatch(building, matchedBy);
}

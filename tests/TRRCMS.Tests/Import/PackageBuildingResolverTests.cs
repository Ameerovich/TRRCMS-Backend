using TRRCMS.Application.Common.Interfaces;
using TRRCMS.Application.Import;
using TRRCMS.Domain.Entities;
using TRRCMS.Domain.Entities.Staging;
using TRRCMS.Domain.Enums;
using TRRCMS.Infrastructure.Services;
using TRRCMS.Tests.Audit;
using Xunit;

namespace TRRCMS.Tests.Import;

public class PackageBuildingResolverTests : IClassFixture<TestDatabase>
{
    private static readonly Guid User = AuditScope.UserId;

    // Neighborhood picked per building: the numbers alone could collide with the test database's data
    private static string[] NewCode() =>
        new[] { "77", "77", "77", "777", Random.Shared.Next(100, 999).ToString(), Random.Shared.Next(10000, 99999).ToString() };

    private static Building NewBuilding(string[] c)
    {
        var building = Building.Create(c[0], c[1], c[2], c[3], c[4], c[5], "حلب", "", "", "", "",
            BuildingType.Residential, BuildingStatus.Unknown, User);
        building.SetCoordinates(36.2m, 37.1m, User);
        return building;
    }

    private static StagingBuilding Staged(string[] c, Guid? id = null, Guid? package = null, Guid? serverId = null,
        Guid? assignmentId = null, decimal latitude = 36.2m) =>
        StagingBuilding.Create(package ?? Guid.NewGuid(), id ?? Guid.NewGuid(), c[0], c[1], c[2], c[3], c[4], c[5],
            BuildingType.Residential, BuildingStatus.Unknown, 0, 0, 0, latitude, 37.1m,
            serverBuildingId: serverId, assignmentId: assignmentId);

    private static ImportPackage NewPackage() =>
        ImportPackage.Create(Guid.NewGuid(), "t.uhc", 1, "", DateTime.UtcNow, DateTime.UtcNow, User, null, 0, 1, 0, 0, 0, 0, 0, User);

    /// <summary>A building saved with one code, then renumbered as the update screen does.</summary>
    private static async Task<(Building Building, string[] OldCode)> RenumberedAsync(AuditScope scope)
    {
        string[] old = NewCode(), now = NewCode();
        var building = NewBuilding(old);
        scope.Db.Add(building);
        await scope.Db.SaveChangesAsync();
        scope.Db.Add(BuildingFormerCode.Create(building.Id, building.BuildingId, User));
        building.UpdateAdministrativeCodes(now[0], now[1], now[2], now[3], now[4], now[5], null, null, null, null, null, User);
        await scope.Db.SaveChangesAsync();
        return (building, old);
    }

    private static async Task ExpectAsync(AuditScope scope, StagingBuilding staged, Guid buildingId, PackageBuildingMatchKind kind)
    {
        var match = await new PackageBuildingResolver(scope.Db).ResolveAsync(staged);
        Assert.Equal((buildingId, kind), (match!.Building.Id, match.MatchedBy));
    }

    [DatabaseFact]
    public async Task Renumbered_building_is_found_by_every_link_the_package_can_carry()
    {
        await using var scope = new AuditScope();
        var (building, old) = await RenumberedAsync(scope);

        await ExpectAsync(scope, Staged(old), building.Id, PackageBuildingMatchKind.FormerCode);
        await ExpectAsync(scope, Staged(old, serverId: building.Id), building.Id, PackageBuildingMatchKind.ServerId);
        await ExpectAsync(scope, Staged(old, id: building.Id), building.Id, PackageBuildingMatchKind.ServerId);
        // An id the system does not know must not hide the other links
        await ExpectAsync(scope, Staged(old, serverId: Guid.NewGuid()), building.Id, PackageBuildingMatchKind.FormerCode);
    }

    [DatabaseFact]
    public async Task Code_given_to_another_building_does_not_steal_a_package_that_carries_the_id()
    {
        await using var scope = new AuditScope();
        var (building, old) = await RenumberedAsync(scope);
        var newHolder = NewBuilding(old);
        scope.Db.Add(newHolder);
        await scope.Db.SaveChangesAsync();

        await ExpectAsync(scope, Staged(old, serverId: building.Id), building.Id, PackageBuildingMatchKind.ServerId);

        var byCode = await new PackageBuildingResolver(scope.Db).ResolveAsync(Staged(old));
        Assert.Equal((newHolder.Id, building.Id), (byCode!.Building.Id, byCode.PreviousCodeHolder!.Id));
        var notice = PackageBuildingNotice.Create(Staged(old), byCode)!;
        Assert.Equal(building.BuildingId, notice.CodePreviouslyUsedBy);
        // The package may be about the other building, so nothing is overwritten
        Assert.True(notice.SystemDataKept);
    }

    [DatabaseFact]
    public async Task Code_corrected_on_the_tablet_is_not_taken_for_an_outdated_copy()
    {
        await using var scope = new AuditScope();
        string[] mistyped = NewCode(), corrected = NewCode();
        var building = NewBuilding(mistyped);
        var tabletId = Guid.NewGuid();
        var package = NewPackage();
        var committed = Staged(mistyped, tabletId, package.Id);
        committed.SetCommittedEntityId(building.Id);
        scope.Db.AddRange(package, building, committed);
        await scope.Db.SaveChangesAsync();

        var staged = Staged(corrected, tabletId);
        var match = (await new PackageBuildingResolver(scope.Db).ResolveAsync(staged))!;
        Assert.Equal((building.Id, PackageBuildingMatchKind.EarlierImport), (match.Building.Id, match.MatchedBy));
        Assert.True(PackageBuildingNotice.Create(staged, match) is { CodeChanged: true, SystemDataKept: false });

        // When the corrected code is that of a building the system already has, it is that building
        var real = NewBuilding(corrected);
        scope.Db.Add(real);
        await scope.Db.SaveChangesAsync();
        await ExpectAsync(scope, staged, real.Id, PackageBuildingMatchKind.CurrentCode);
    }

    [DatabaseFact]
    public async Task Unknown_building_and_deleted_building_do_not_match()
    {
        await using var scope = new AuditScope();
        Assert.Null(await new PackageBuildingResolver(scope.Db).ResolveAsync(Staged(NewCode())));

        var (building, old) = await RenumberedAsync(scope);
        building.MarkAsDeleted(User);
        await scope.Db.SaveChangesAsync();
        Assert.Null(await new PackageBuildingResolver(scope.Db).ResolveAsync(Staged(old, serverId: building.Id)));
    }

    [Fact]
    public void Notice_is_raised_only_for_a_changed_code_or_location()
    {
        var code = NewCode();
        var building = NewBuilding(code);
        var match = new PackageBuildingMatch(building, PackageBuildingMatchKind.CurrentCode);

        Assert.Null(PackageBuildingNotice.Create(Staged(code), match));
        Assert.Null(PackageBuildingNotice.Create(Staged(code, latitude: 36.2000001m), match));

        var moved = PackageBuildingNotice.Create(Staged(code, latitude: 36.201m), match)!;
        Assert.True(moved is { LocationChanged: true, CodeChanged: false, SystemDataKept: false });
        Assert.Equal("location", Assert.Single(moved.Differences).Field);

        var renumbered = PackageBuildingNotice.Create(Staged(NewCode()), match with { PackageCodeIsFormer = true })!;
        Assert.True(renumbered is { CodeChanged: true, SystemDataKept: true });
        Assert.Contains(building.BuildingId, renumbered.MessageAr);
    }
}

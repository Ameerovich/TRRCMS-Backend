using System.Globalization;
using TRRCMS.Application.Common.Interfaces;
using TRRCMS.Application.Import.Dtos;
using TRRCMS.Domain.Entities;
using TRRCMS.Domain.Entities.Staging;

namespace TRRCMS.Application.Import;

/// <summary>
/// Compares a package building with the system building it was matched to.
/// </summary>
public static class PackageBuildingNotice
{
    /// <summary>Tablets send back the coordinates they were given, so anything beyond rounding is an edit.</summary>
    private const double LocationToleranceMeters = 1;

    /// <summary>
    /// The package must not overwrite the building's attributes: the building is locked, the package was
    /// made from an outdated copy of it, or the package may be about another building that had its code.
    /// </summary>
    public static bool KeepsSystemData(PackageBuildingMatch match) =>
        match.Building.IsLocked || match.PackageCodeIsFormer || match.PreviousCodeHolder is not null;

    /// <summary>Null when there is nothing the reviewer needs to know.</summary>
    public static BuildingUpdateNoticeDto? Create(StagingBuilding staging, PackageBuildingMatch match)
    {
        var building = match.Building;
        var codeChanged = !string.Equals(staging.GetBuildingCode(), building.BuildingId, StringComparison.Ordinal);
        var locationChanged = IsMoved(staging, building);
        if (!codeChanged && !locationChanged && match.PreviousCodeHolder is null)
            return null;

        var systemDataKept = KeepsSystemData(match);
        var notice = new BuildingUpdateNoticeDto
        {
            PackageBuildingId = staging.OriginalEntityId,
            BuildingId = building.Id,
            MatchedBy = match.MatchedBy.ToString(),
            PackageBuildingCode = staging.GetBuildingCode(),
            CurrentBuildingCode = building.BuildingId,
            CodeChanged = codeChanged,
            LocationChanged = locationChanged,
            SystemDataKept = systemDataKept,
            CodePreviouslyUsedBy = match.PreviousCodeHolder?.BuildingId
        };

        void Compare(string field, string? packageValue, string? currentValue)
        {
            if ((packageValue ?? string.Empty) != (currentValue ?? string.Empty))
                notice.Differences.Add(new BuildingFieldDifferenceDto
                {
                    Field = field, PackageValue = packageValue, CurrentValue = currentValue
                });
        }

        Compare("buildingCode", notice.PackageBuildingCode, notice.CurrentBuildingCode);
        if (locationChanged)
            Compare("location", Location(staging.Latitude, staging.Longitude), Location(building.Latitude, building.Longitude));
        if (systemDataKept)
        {
            Compare("buildingType", Number((int)staging.BuildingType), Number((int)building.BuildingType));
            Compare("buildingStatus", Number((int)staging.Status), Number((int)building.Status));
            Compare("numberOfPropertyUnits", Number(staging.NumberOfPropertyUnits), Number(building.NumberOfPropertyUnits));
            Compare("numberOfApartments", Number(staging.NumberOfApartments), Number(building.NumberOfApartments));
            Compare("numberOfShops", Number(staging.NumberOfShops), Number(building.NumberOfShops));
            Compare("notes", staging.Notes?.Trim(), building.Notes?.Trim());
        }

        (notice.MessageAr, notice.MessageEn) = Message(notice, match.PackageCodeIsFormer);
        return notice;
    }

    private static (string Ar, string En) Message(BuildingUpdateNoticeDto notice, bool packageCodeIsFormer)
    {
        if (notice.CodeChanged && packageCodeIsFormer)
            return (
                $"تم تعديل معلومات هذا المبنى في النظام: الرمز في الحزمة {notice.PackageBuildingCode} والرمز الحالي {notice.CurrentBuildingCode}. " +
                "سيتم ربط الحزمة بالمبنى الحالي مع الاحتفاظ بمعلوماته، ولن يتم إنشاء مبنى جديد.",
                $"This building's information was updated in the system: its code is {notice.PackageBuildingCode} in the package and {notice.CurrentBuildingCode} now. " +
                "The package will be linked to the current building, which keeps its information. No new building will be created.");

        if (notice.CodeChanged)
            return (
                $"رمز المبنى في الحزمة {notice.PackageBuildingCode} يختلف عن رمزه في النظام {notice.CurrentBuildingCode}. " +
                "سيتم ربط الحزمة بالمبنى الحالي مع الاحتفاظ برمزه، ولن يتم إنشاء مبنى جديد. إذا كان الرمز في الحزمة هو الصحيح فيرجى تعديله من شاشة المباني.",
                $"The building's code is {notice.PackageBuildingCode} in the package and {notice.CurrentBuildingCode} in the system. " +
                "The package will be linked to the current building, which keeps its code. No new building will be created. If the package's code is the right one, change it on the buildings screen.");

        if (notice.CodePreviouslyUsedBy is not null)
            return (
                $"رمز المبنى {notice.PackageBuildingCode} كان مستخدماً سابقاً لمبنى آخر رمزه الحالي {notice.CodePreviouslyUsedBy}. " +
                "يرجى التأكد من أن الحزمة تخص هذا المبنى قبل الحفظ. سيحتفظ المبنى بمعلوماته الحالية.",
                $"Building code {notice.PackageBuildingCode} was previously used by another building, whose code is now {notice.CodePreviouslyUsedBy}. " +
                "Check that the package belongs to this building before committing. The building keeps its current information.");

        return (
            $"تم تعديل موقع المبنى {notice.CurrentBuildingCode} في النظام. سيتم الاحتفاظ بالموقع الحالي، ولن يتم إنشاء مبنى جديد.",
            $"The location of building {notice.CurrentBuildingCode} was updated in the system. The current location is kept and no new building will be created.");
    }

    private static bool IsMoved(StagingBuilding staging, Building building)
    {
        if (staging.Latitude is not { } lat1 || staging.Longitude is not { } lng1
            || building.Latitude is not { } lat2 || building.Longitude is not { } lng2)
            return false;

        // Flat-earth distance: exact enough at the scale of a tolerance check
        const double metersPerDegree = 111_320;
        var north = (double)(lat2 - lat1) * metersPerDegree;
        var east = (double)(lng2 - lng1) * metersPerDegree * Math.Cos((double)lat1 * Math.PI / 180);
        return Math.Sqrt(north * north + east * east) > LocationToleranceMeters;
    }

    private static string? Location(decimal? latitude, decimal? longitude) =>
        string.Create(CultureInfo.InvariantCulture, $"{latitude},{longitude}");

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
}

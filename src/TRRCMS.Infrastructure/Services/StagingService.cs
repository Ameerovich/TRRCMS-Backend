using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using TRRCMS.Application.Common.Files;
using TRRCMS.Application.Common.Interfaces;
using TRRCMS.Application.Common.Mappings;
using TRRCMS.Domain.Entities;
using TRRCMS.Domain.Entities.Staging;
using TRRCMS.Domain.Enums;

namespace TRRCMS.Infrastructure.Services;

/// <summary>
/// Implementation of IStagingService.
/// Opens the .uhc file as a read-only SQLite database, reads each data table,
/// maps rows to staging entities via their factory Create methods, and bulk-inserts
/// into the PostgreSQL staging tables.
///
/// Attachment blobs (evidence files) are extracted from the SQLite 'attachments'
/// table and saved to the file system via IFileStorageService.
///
/// </summary>
public class StagingService : IStagingService
{
    private readonly IStagingRepository<StagingBuilding> _buildingRepo;
    private readonly IStagingRepository<StagingBuildingDocument> _buildingDocRepo;
    private readonly IStagingRepository<StagingPropertyUnit> _unitRepo;
    private readonly IStagingRepository<StagingPerson> _personRepo;
    private readonly IStagingRepository<StagingHousehold> _householdRepo;
    private readonly IStagingRepository<StagingPersonPropertyRelation> _relationRepo;
    private readonly IStagingRepository<StagingEvidence> _evidenceRepo;
    private readonly IStagingRepository<StagingEvidenceRelation> _evidenceRelationRepo;
    private readonly IStagingRepository<StagingIdentificationDocument> _idDocRepo;
    private readonly IStagingRepository<StagingClaim> _claimRepo;
    private readonly IStagingRepository<StagingSurvey> _surveyRepo;
    private readonly IConflictResolutionRepository _conflictRepo;
    private readonly IFileStorageService _fileStorageService;
    private readonly IVocabularyValidationService _vocabService;
    private readonly ILogger<StagingService> _logger;

    public StagingService(
        IStagingRepository<StagingBuilding> buildingRepo,
        IStagingRepository<StagingBuildingDocument> buildingDocRepo,
        IStagingRepository<StagingPropertyUnit> unitRepo,
        IStagingRepository<StagingPerson> personRepo,
        IStagingRepository<StagingHousehold> householdRepo,
        IStagingRepository<StagingPersonPropertyRelation> relationRepo,
        IStagingRepository<StagingEvidence> evidenceRepo,
        IStagingRepository<StagingEvidenceRelation> evidenceRelationRepo,
        IStagingRepository<StagingIdentificationDocument> idDocRepo,
        IStagingRepository<StagingClaim> claimRepo,
        IStagingRepository<StagingSurvey> surveyRepo,
        IConflictResolutionRepository conflictRepo,
        IFileStorageService fileStorageService,
        IVocabularyValidationService vocabService,
        ILogger<StagingService> logger)
    {
        _buildingRepo = buildingRepo;
        _buildingDocRepo = buildingDocRepo;
        _unitRepo = unitRepo;
        _personRepo = personRepo;
        _householdRepo = householdRepo;
        _relationRepo = relationRepo;
        _evidenceRepo = evidenceRepo;
        _evidenceRelationRepo = evidenceRelationRepo;
        _idDocRepo = idDocRepo;
        _claimRepo = claimRepo;
        _surveyRepo = surveyRepo;
        _conflictRepo = conflictRepo;
        _fileStorageService = fileStorageService;
        _vocabService = vocabService;
        _logger = logger;
    }

    public async Task<StagingResult> UnpackAndStageAsync(
        Guid importPackageId,
        string uhcFilePath,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(uhcFilePath))
            throw new FileNotFoundException("Package file not found", uhcFilePath);

        var result = new StagingResult { ImportPackageId = importPackageId };

        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = uhcFilePath,
            Mode = SqliteOpenMode.ReadOnly
        }.ToString();

        using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken);

        // Stage each entity type in dependency order
        // (buildings first, then building documents, then units, then persons, etc.)
        result.BuildingCount = await StageBuildingsAsync(connection, importPackageId, cancellationToken);
        var (buildingDocCount, buildingDocFiles, buildingDocBytes) =
            await StageBuildingDocumentsAsync(connection, importPackageId, cancellationToken);
        result.BuildingDocumentCount = buildingDocCount;
        result.PropertyUnitCount = await StagePropertyUnitsAsync(connection, importPackageId, cancellationToken);
        result.PersonCount = await StagePersonsAsync(connection, importPackageId, cancellationToken);
        result.HouseholdCount = await StageHouseholdsAsync(connection, importPackageId, cancellationToken);
        result.PersonPropertyRelationCount = await StageRelationsAsync(connection, importPackageId, cancellationToken);
        result.ClaimCount = await StageClaimsAsync(connection, importPackageId, cancellationToken);
        result.SurveyCount = await StageSurveysAsync(connection, importPackageId, cancellationToken);

        // Evidence + attachments last (depends on person/claim references)
        var (evidenceCount, fileCount, fileBytes) = await StageEvidenceAndAttachmentsAsync(
            connection, importPackageId, cancellationToken);
        result.EvidenceCount = evidenceCount;

        // Evidence-relation junction (many-to-many links, optional table)
        await StageEvidenceRelationsAsync(connection, importPackageId, cancellationToken);

        // Identification documents (v1.7+)
        var (idDocFiles, idDocBytes) = await StageIdentificationDocumentsAsync(
            connection, importPackageId, cancellationToken);

        // Total attachment files extracted to server storage across all document types
        // (evidence + building documents + identification documents).
        result.AttachmentFilesExtracted = fileCount + buildingDocFiles + idDocFiles;
        result.AttachmentBytesExtracted = fileBytes + buildingDocBytes + idDocBytes;

        _logger.LogInformation(
            "Staging complete for package {PackageId}: {Total} records, {Files} attachments ({Bytes} bytes)",
            importPackageId, result.TotalRecordCount, result.AttachmentFilesExtracted, result.AttachmentBytesExtracted);

        return result;
    }

    public async Task CleanupStagingAsync(Guid importPackageId, CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Cleaning up staging data for package {PackageId}", importPackageId);

        // Purge unresolved conflicts first — their FirstEntityId / SecondEntityId point at
        // staging OriginalEntityIds that are about to be deleted. Leaving them behind would
        // cause Merge / KeepSeparate to fail with "Could not locate master/discarded entity"
        // once the user tried to act on them. Resolved conflicts (KeepBoth / Merge) are kept
        // for audit — their side-effects are already applied and the stale IDs are harmless.
        var pendingConflicts = (await _conflictRepo.GetByPackageIdAsync(importPackageId, cancellationToken))
            .Where(c => c.Status == "PendingReview")
            .ToList();
        if (pendingConflicts.Count > 0)
        {
            await _conflictRepo.RemoveRangeAsync(pendingConflicts, cancellationToken);
            await _conflictRepo.SaveChangesAsync(cancellationToken);
            _logger.LogInformation(
                "Hard-deleted {Count} PendingReview conflict(s) for package {PackageId} as part of staging cleanup",
                pendingConflicts.Count, importPackageId);
        }

        // Delete in reverse dependency order
        await _idDocRepo.DeleteByPackageIdAsync(importPackageId, cancellationToken);
        await _evidenceRelationRepo.DeleteByPackageIdAsync(importPackageId, cancellationToken);
        await _evidenceRepo.DeleteByPackageIdAsync(importPackageId, cancellationToken);
        await _claimRepo.DeleteByPackageIdAsync(importPackageId, cancellationToken);
        await _surveyRepo.DeleteByPackageIdAsync(importPackageId, cancellationToken);
        await _relationRepo.DeleteByPackageIdAsync(importPackageId, cancellationToken);
        await _householdRepo.DeleteByPackageIdAsync(importPackageId, cancellationToken);
        await _personRepo.DeleteByPackageIdAsync(importPackageId, cancellationToken);
        await _unitRepo.DeleteByPackageIdAsync(importPackageId, cancellationToken);
        await _buildingDocRepo.DeleteByPackageIdAsync(importPackageId, cancellationToken);
        await _buildingRepo.DeleteByPackageIdAsync(importPackageId, cancellationToken);

        _logger.LogInformation("Staging cleanup complete for package {PackageId}", importPackageId);
    }

    private async Task<int> StageBuildingsAsync(
        SqliteConnection connection, Guid packageId, CancellationToken ct)
    {
        if (!await TableExistsAsync(connection, "buildings", ct)) return 0;

        var entities = new List<StagingBuilding>();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT * FROM buildings";
        using var reader = await cmd.ExecuteReaderAsync(ct);

        while (await reader.ReadAsync(ct))
        {
            var govCode    = GetString(reader, "governorate_code");
            var distCode   = GetString(reader, "district_code");
            var subCode    = GetString(reader, "sub_district_code");
            var commCode   = GetString(reader, "community_code");
            var neighCode  = GetString(reader, "neighborhood_code");
            var bldNumber  = GetString(reader, "building_number");

            var buildingId = ResolveBuildingCode(
                GetNullableString(reader, "building_id"),
                govCode, distCode, subCode, commCode, neighCode, bldNumber);

            var entity = StagingBuilding.Create(
                importPackageId: packageId,
                originalEntityId: GetGuid(reader, "id"),
                governorateCode: govCode,
                districtCode: distCode,
                subDistrictCode: subCode,
                communityCode: commCode,
                neighborhoodCode: neighCode,
                buildingNumber: bldNumber,
                buildingType: GetEnum<BuildingType>(reader, "building_type", "building_type"),
                status: GetEnum<BuildingStatus>(reader, "building_status", "building_status"),
                numberOfPropertyUnits: GetInt(reader, "number_of_property_units"),
                numberOfApartments: GetInt(reader, "number_of_apartments"),
                numberOfShops: GetInt(reader, "number_of_shops"),
                latitude: GetNullableDecimal(reader, "latitude"),
                longitude: GetNullableDecimal(reader, "longitude"),
                buildingGeometryWkt: GetNullableString(reader, "building_geometry_wkt"),
                notes: GetNullableString(reader, "notes"),
                buildingId: buildingId,
                governorateName: GetNullableString(reader, "governorate_name"),
                districtName: GetNullableString(reader, "district_name"),
                subDistrictName: GetNullableString(reader, "sub_district_name"),
                communityName: GetNullableString(reader, "community_name"),
                neighborhoodName: GetNullableString(reader, "neighborhood_name"),
                serverBuildingId: GetNullableGuid(reader, "server_building_id"),
                assignmentId: GetNullableGuid(reader, "assignment_id"));

            entities.Add(entity);
        }

        if (entities.Count > 0)
        {
            await _buildingRepo.AddRangeAsync(entities, ct);
            await _buildingRepo.SaveChangesAsync(ct);
        }

        _logger.LogDebug("Staged {Count} buildings", entities.Count);
        return entities.Count;
    }

    private async Task<(int Count, int Files, long Bytes)> StageBuildingDocumentsAsync(
        SqliteConnection connection, Guid packageId, CancellationToken ct)
    {
        if (!await TableExistsAsync(connection, "building_documents", ct)) return (0, 0, 0);

        var entities = new List<StagingBuildingDocument>();
        int fileCount = 0;
        long fileBytes = 0;
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT * FROM building_documents";
        using var reader = await cmd.ExecuteReaderAsync(ct);

        while (await reader.ReadAsync(ct))
        {
            var originalId = GetGuid(reader, "id");
            var originalFileName = GetString(reader, "original_file_name");
            var mimeType = _fileStorageService.GetMimeType(originalFileName);
            var fileSizeBytes = GetLong(reader, "file_size_bytes", 0);

            // Try to extract the attachment blob if available
            string filePath = GetString(reader, "file_path", "");
            var fileHash = GetNullableString(reader, "file_hash");

            // Check if attachment blob is embedded in the SQLite (keyed by building_document_id)
            if (await HasBuildingDocumentBlobAsync(connection, originalId, ct))
            {
                var saved = await ExtractBuildingDocumentAsync(
                    connection, originalId, originalFileName, packageId, ct);
                if (saved != null)
                {
                    (filePath, originalFileName, mimeType) = saved.Value;
                    fileCount++;
                    fileBytes += fileSizeBytes;
                }
            }
            else if (!string.IsNullOrEmpty(originalFileName))
            {
                _logger.LogWarning(
                    "BuildingDocument {DocumentId} in package {PackageId} has no BLOB in attachments table. " +
                    "File '{FileName}' will be missing on server. " +
                    "Mobile app must embed files as BLOBs in the attachments table.",
                    originalId, packageId, originalFileName);
            }

            var entity = StagingBuildingDocument.Create(
                importPackageId: packageId,
                originalEntityId: originalId,
                originalBuildingId: GetGuid(reader, "building_id"),
                originalFileName: originalFileName,
                filePath: filePath,
                fileSizeBytes: fileSizeBytes,
                mimeType: mimeType,
                description: GetNullableString(reader, "description"),
                fileHash: fileHash,
                notes: GetNullableString(reader, "notes"));

            entities.Add(entity);
        }

        if (entities.Count > 0)
        {
            await _buildingDocRepo.AddRangeAsync(entities, ct);
            await _buildingDocRepo.SaveChangesAsync(ct);
        }

        _logger.LogDebug("Staged {Count} building documents, extracted {Files} files ({Bytes} bytes)",
            entities.Count, fileCount, fileBytes);
        return (entities.Count, fileCount, fileBytes);
    }

    private async Task<int> StagePropertyUnitsAsync(
        SqliteConnection connection, Guid packageId, CancellationToken ct)
    {
        if (!await TableExistsAsync(connection, "property_units", ct)) return 0;

        var entities = new List<StagingPropertyUnit>();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT * FROM property_units";
        using var reader = await cmd.ExecuteReaderAsync(ct);

        while (await reader.ReadAsync(ct))
        {
            var entity = StagingPropertyUnit.Create(
                importPackageId: packageId,
                originalEntityId: GetGuid(reader, "id"),
                originalBuildingId: GetGuid(reader, "building_id"),
                unitIdentifier: GetString(reader, "unit_identifier"),
                unitType: GetEnum<PropertyUnitType>(reader, "unit_type", "property_unit_type", PropertyUnitType.Unknown),
                status: GetEnum<PropertyUnitStatus>(reader, "status", "property_unit_status", PropertyUnitStatus.Unknown),
                floorNumber: GetNullableInt(reader, "floor_number"),
                numberOfRooms: GetNullableInt(reader, "number_of_rooms"),
                areaSquareMeters: GetNullableDecimal(reader, "area_square_meters"),
                description: GetNullableString(reader, "description"));

            entities.Add(entity);
        }

        if (entities.Count > 0)
        {
            await _unitRepo.AddRangeAsync(entities, ct);
            await _unitRepo.SaveChangesAsync(ct);
        }

        _logger.LogDebug("Staged {Count} property units", entities.Count);
        return entities.Count;
    }

    private async Task<int> StagePersonsAsync(
        SqliteConnection connection, Guid packageId, CancellationToken ct)
    {
        if (!await TableExistsAsync(connection, "persons", ct)) return 0;

        var entities = new List<StagingPerson>();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT * FROM persons";
        using var reader = await cmd.ExecuteReaderAsync(ct);

        while (await reader.ReadAsync(ct))
        {
            var dateOfBirth = ReadDateOfBirth(reader);

            var entity = StagingPerson.Create(
                importPackageId: packageId,
                originalEntityId: GetGuid(reader, "id"),
                familyNameArabic: GetString(reader, "family_name_arabic"),
                firstNameArabic: GetString(reader, "first_name_arabic"),
                fatherNameArabic: GetString(reader, "father_name_arabic"),
                motherNameArabic: GetNullableString(reader, "mother_name_arabic"),
                nationalId: GetNullableString(reader, "national_id"),
                dateOfBirth: dateOfBirth,
                email: GetNullableString(reader, "email"),
                mobileNumber: GetNullableString(reader, "mobile_number"),
                phoneNumber: GetNullableString(reader, "phone_number"),
                gender: GetNullableEnum<Gender>(reader, "gender", "gender"),
                nationality: GetNullableEnum<Nationality>(reader, "nationality", "nationality"),
                originalHouseholdId: GetNullableGuid(reader, "household_id"),
                relationshipToHead: GetNullableEnum<RelationshipToHead>(reader, "relationship_to_head", "relationship_to_head"),
                isContactPerson: GetBool(reader, "is_contact_person", false));

            entities.Add(entity);
        }

        if (entities.Count > 0)
        {
            await _personRepo.AddRangeAsync(entities, ct);
            await _personRepo.SaveChangesAsync(ct);
        }

        _logger.LogDebug("Staged {Count} persons", entities.Count);
        return entities.Count;
    }

    private async Task<int> StageHouseholdsAsync(
        SqliteConnection connection, Guid packageId, CancellationToken ct)
    {
        if (!await TableExistsAsync(connection, "households", ct)) return 0;

        var entities = new List<StagingHousehold>();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT * FROM households";
        using var reader = await cmd.ExecuteReaderAsync(ct);

        while (await reader.ReadAsync(ct))
        {
            var entity = StagingHousehold.Create(
                importPackageId: packageId,
                originalEntityId: GetGuid(reader, "id"),
                originalPropertyUnitId: GetGuid(reader, "property_unit_id"),
                householdSize: GetInt(reader, "household_size"),
                maleCount: GetNullableInt(reader, "male_count"),
                femaleCount: GetNullableInt(reader, "female_count"),
                adultCount: GetNullableInt(reader, "adult_count"),
                childCount: GetNullableInt(reader, "child_count"),
                elderlyCount: GetNullableInt(reader, "elderly_count"),
                disabledCount: GetNullableInt(reader, "disabled_count"),
                occupancyNature: GetNullableEnum<OccupancyNature>(reader, "occupancy_nature", "occupancy_nature"),
                occupancyStartDate: GetNullableDateTime(reader, "occupancy_start_date"),
                notes: GetNullableString(reader, "notes"),
                isEmptyProperty: GetBool(reader, "is_empty_property", false),
                emptyPropertyJustification: GetNullableString(reader, "empty_property_justification")?.Trim(),
                originalSurveyId: GetNullableGuid(reader, "survey_id"));

            entities.Add(entity);
        }

        if (entities.Count > 0)
        {
            await _householdRepo.AddRangeAsync(entities, ct);
            await _householdRepo.SaveChangesAsync(ct);
        }

        _logger.LogDebug("Staged {Count} households", entities.Count);
        return entities.Count;
    }

    private async Task<int> StageRelationsAsync(
        SqliteConnection connection, Guid packageId, CancellationToken ct)
    {
        if (!await TableExistsAsync(connection, "person_property_relations", ct)) return 0;

        var claimHints = await ReadClaimHintsAsync(connection, ct);

        var entities = new List<StagingPersonPropertyRelation>();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT * FROM person_property_relations";
        using var reader = await cmd.ExecuteReaderAsync(ct);

        while (await reader.ReadAsync(ct))
        {
            var personId = GetGuid(reader, "person_id");
            var propertyUnitId = GetGuid(reader, "property_unit_id");
            claimHints.TryGetValue((personId, propertyUnitId), out var claimHint);

            var packageRelationType = GetEnum<RelationType>(reader, "relation_type", "relation_type");
            var relationType = ResolveRelationType(packageRelationType, claimHint?.ClaimType);
            var ownershipShare = GetNullableDecimal(reader, "ownership_share");
            if (relationType != packageRelationType)
            {
                // Re-typed to match the claim: an ownership relation needs a share (take the claim's),
                // an occupancy relation must not carry one
                ownershipShare = ClaimTypeRelationMapper.ToClaimType(relationType) == ClaimType.OwnershipClaim
                    ? ownershipShare ?? claimHint?.OwnershipShare
                    : null;
            }

            var explicitDetails = GetNullableString(reader, "contract_details");

            var entity = StagingPersonPropertyRelation.Create(
                importPackageId: packageId,
                originalEntityId: GetGuid(reader, "id"),
                originalPersonId: personId,
                originalPropertyUnitId: propertyUnitId,
                relationType: relationType,
                ownershipShare: ownershipShare,
                // "الوصف" on the desktop claim form is the relation's ContractDetails; the tablet
                // writes it to claims.claim_description (a non-blank contract_details column wins)
                contractDetails: Truncate(
                    string.IsNullOrWhiteSpace(explicitDetails) ? claimHint?.ClaimDescription : explicitDetails, 2000),
                notes: GetNullableString(reader, "notes"),
                occupancyType: GetNullableEnum<OccupancyType>(reader, "occupancy_type", "occupancy_type"),
                hasEvidence: GetBool(reader, "has_evidence", false),
                originalSurveyId: GetNullableGuid(reader, "survey_id"));

            entities.Add(entity);
        }

        if (entities.Count > 0)
        {
            await _relationRepo.AddRangeAsync(entities, ct);
            await _relationRepo.SaveChangesAsync(ct);
        }

        _logger.LogDebug("Staged {Count} person-property relations", entities.Count);
        return entities.Count;
    }

    /// <summary>
    /// The tablet's claim form asks for the claim type (ownership / occupancy) and writes it to
    /// claims.claim_type; the matching person_property_relations row may carry relation_type = 0
    /// (seen in app 1.0.19 packages) or a value that contradicts it. Claims are keyed by
    /// (primary_claimant_id, property_unit_id), the same pair that identifies the relation.
    /// </summary>
    private async Task<Dictionary<(Guid PersonId, Guid PropertyUnitId), ClaimHint>> ReadClaimHintsAsync(
        SqliteConnection connection, CancellationToken ct)
    {
        var hints = new Dictionary<(Guid, Guid), ClaimHint>();
        if (!await TableExistsAsync(connection, "claims", ct)) return hints;

        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT * FROM claims";
        using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var claimantId = GetNullableGuid(reader, "primary_claimant_id");
            if (!claimantId.HasValue) continue;

            // Only the two claim types the relation mapping understands; anything else (0, unknown codes)
            // is left for claim validation to report and must not influence the relation
            var claimType = GetNullableEnum<ClaimType>(reader, "claim_type", "claim_type");
            if (claimType is not (ClaimType.OwnershipClaim or ClaimType.OccupancyClaim))
                claimType = null;

            hints.TryAdd((claimantId.Value, GetGuid(reader, "property_unit_id")), new ClaimHint(
                claimType,
                GetNullableString(reader, "claim_description"),
                GetNullableDecimal(reader, "ownership_share")));
        }
        return hints;
    }

    /// <summary>
    /// Keep the relation consistent with the claim type chosen on the tablet: when relation_type is
    /// missing/invalid, or maps to the other claim type, use the default relation for that claim type
    /// (Ownership → Owner, Occupancy → Occupant).
    /// </summary>
    private RelationType ResolveRelationType(RelationType packageValue, ClaimType? claimType)
    {
        var isValid = _vocabService.IsValidCode("relation_type", (int)packageValue);
        if (!claimType.HasValue)
            return packageValue;
        if (isValid && ClaimTypeRelationMapper.IsCompatible(packageValue, claimType.Value))
            return packageValue;

        var resolved = ClaimTypeRelationMapper.ToDefaultRelationType(claimType.Value);
        _logger.LogInformation(
            "relation_type {PackageValue} {Reason} claim_type {ClaimType}; staged as {Resolved}",
            (int)packageValue, isValid ? "contradicts" : "is invalid for", claimType.Value, resolved);
        return resolved;
    }

    private sealed record ClaimHint(ClaimType? ClaimType, string? ClaimDescription, decimal? OwnershipShare);

    private static string? Truncate(string? value, int maxLength)
        => value is { Length: > 0 } && value.Length > maxLength ? value[..maxLength] : value;

    private async Task<int> StageClaimsAsync(
        SqliteConnection connection, Guid packageId, CancellationToken ct)
    {
        if (!await TableExistsAsync(connection, "claims", ct)) return 0;

        var entities = new List<StagingClaim>();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT * FROM claims";
        using var reader = await cmd.ExecuteReaderAsync(ct);

        while (await reader.ReadAsync(ct))
        {
            var entity = StagingClaim.Create(
                importPackageId: packageId,
                originalEntityId: GetGuid(reader, "id"),
                originalPropertyUnitId: GetGuid(reader, "property_unit_id"),
                claimType: GetEnum<ClaimType>(reader, "claim_type", "claim_type"),
                claimSource: GetEnum<ClaimSource>(reader, "claim_source", "claim_source"),
                originalPrimaryClaimantId: GetNullableGuid(reader, "primary_claimant_id"),
                originalOriginatingSurveyId: GetNullableGuid(reader, "originating_survey_id"),
                tenureContractType: GetNullableEnum<TenureContractType>(reader, "tenure_contract_type", "tenure_contract_type"),
                ownershipShare: GetNullableDecimal(reader, "ownership_share"),
                claimDescription: GetNullableString(reader, "claim_description"));

            entities.Add(entity);
        }

        if (entities.Count > 0)
        {
            await _claimRepo.AddRangeAsync(entities, ct);
            await _claimRepo.SaveChangesAsync(ct);
        }

        _logger.LogDebug("Staged {Count} claims", entities.Count);
        return entities.Count;
    }

    private async Task<int> StageSurveysAsync(
        SqliteConnection connection, Guid packageId, CancellationToken ct)
    {
        if (!await TableExistsAsync(connection, "surveys", ct)) return 0;

        var entities = new List<StagingSurvey>();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT * FROM surveys";
        using var reader = await cmd.ExecuteReaderAsync(ct);

        while (await reader.ReadAsync(ct))
        {
            var entity = StagingSurvey.Create(
                importPackageId: packageId,
                originalEntityId: GetGuid(reader, "id"),
                originalBuildingId: GetGuid(reader, "building_id"),
                surveyDate: GetDateTime(reader, "survey_date"),
                originalPropertyUnitId: GetNullableGuid(reader, "property_unit_id"),
                gpsCoordinates: GetNullableString(reader, "gps_coordinates"),
                durationMinutes: GetNullableInt(reader, "duration_minutes"),
                notes: GetNullableString(reader, "notes"),
                originalFieldCollectorId: GetNullableGuid(reader, "field_collector_id"),
                originalContactPersonId: GetNullableGuid(reader, "contact_person_id"),
                referenceCode: GetNullableString(reader, "reference_code"),
                type: GetNullableEnum<SurveyType>(reader, "type", "survey_type"),
                source: GetNullableEnum<SurveySource>(reader, "source", "survey_source"),
                status: GetNullableEnum<SurveyStatus>(reader, "status", "survey_status"));

            entities.Add(entity);
        }

        if (entities.Count > 0)
        {
            await _surveyRepo.AddRangeAsync(entities, ct);
            await _surveyRepo.SaveChangesAsync(ct);
        }

        _logger.LogDebug("Staged {Count} surveys", entities.Count);
        return entities.Count;
    }

    private async Task<(int count, int files, long bytes)> StageEvidenceAndAttachmentsAsync(
        SqliteConnection connection, Guid packageId, CancellationToken ct)
    {
        if (!await TableExistsAsync(connection, "evidences", ct)) return (0, 0, 0);

        // Preload all attachment blobs before opening the evidences reader.
        // SQLite serializes access on a single connection — running attachment
        // queries while the evidences DataReader is open causes the inner queries
        // to silently return 0, so blobs are never extracted.
        var attachmentBlobs = new Dictionary<Guid, byte[]>();
        if (await TableExistsAsync(connection, "attachments", ct))
        {
            using var attCmd = connection.CreateCommand();
            attCmd.CommandText = "SELECT evidence_id, data FROM attachments WHERE evidence_id IS NOT NULL AND data IS NOT NULL";
            using var attReader = await attCmd.ExecuteReaderAsync(ct);
            while (await attReader.ReadAsync(ct))
            {
                if (Guid.TryParse(attReader.GetString(0), out var attId))
                {
                    var blob = attReader[1] as byte[];
                    if (blob != null && blob.Length > 0)
                        attachmentBlobs[attId] = blob;
                }
            }
        }

        var entities = new List<StagingEvidence>();
        int fileCount = 0;
        long totalBytes = 0;

        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT * FROM evidences";
        using var reader = await cmd.ExecuteReaderAsync(ct);

        while (await reader.ReadAsync(ct))
        {
            var originalId = GetGuid(reader, "id");
            var originalFileName = GetString(reader, "original_file_name");
            var mimeType = _fileStorageService.GetMimeType(originalFileName);
            var fileSizeBytes = GetLong(reader, "file_size_bytes", 0);

            // Try to extract the attachment blob if available
            string filePath = GetString(reader, "file_path", "");
            var fileHash = GetNullableString(reader, "file_hash");

            if (attachmentBlobs.TryGetValue(originalId, out var blobData))
            {
                try
                {
                    using var stream = new MemoryStream(blobData);
                    (originalFileName, mimeType) = FileTypes.Describe(originalFileName, null, originalId, stream);
                    var savedPath = await _fileStorageService.SaveFileAsync(
                        stream, originalFileName, "import-attachments", packageId, ct);
                    if (savedPath != null)
                    {
                        filePath = savedPath;
                        fileCount++;
                        totalBytes += fileSizeBytes;
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to extract attachment for evidence {EvidenceId}", originalId);
                }
            }
            else if (!string.IsNullOrEmpty(originalFileName))
            {
                // Tablet file paths are inaccessible on the server — BLOB is required
                _logger.LogWarning(
                    "Evidence {EvidenceId} in package {PackageId} has no BLOB in attachments table. " +
                    "File '{FileName}' will be missing on server. " +
                    "Mobile app must embed files as BLOBs in the attachments table.",
                    originalId, packageId, originalFileName);
            }

            var entity = StagingEvidence.Create(
                importPackageId: packageId,
                originalEntityId: originalId,
                evidenceType: GetEnum<EvidenceType>(reader, "evidence_type", "evidence_type"),
                description: GetString(reader, "description", ""),
                originalFileName: originalFileName,
                filePath: filePath,
                fileSizeBytes: fileSizeBytes,
                mimeType: mimeType,
                originalPersonId: GetNullableGuid(reader, "person_id"),
                originalPersonPropertyRelationId: GetNullableGuid(reader, "person_property_relation_id"),
                originalClaimId: GetNullableGuid(reader, "claim_id"),
                fileHash: fileHash,
                documentIssuedDate: GetNullableDateTime(reader, "document_issued_date"),
                documentExpiryDate: GetNullableDateTime(reader, "document_expiry_date"),
                issuingAuthority: GetNullableString(reader, "issuing_authority"),
                documentReferenceNumber: GetNullableString(reader, "document_reference_number"),
                notes: GetNullableString(reader, "notes"));

            entities.Add(entity);
        }

        if (entities.Count > 0)
        {
            await _evidenceRepo.AddRangeAsync(entities, ct);
            await _evidenceRepo.SaveChangesAsync(ct);
        }

        _logger.LogDebug("Staged {Count} evidence records, extracted {Files} files ({Bytes} bytes)",
            entities.Count, fileCount, totalBytes);

        return (entities.Count, fileCount, totalBytes);
    }

    /// <summary>
    /// Stage evidence_relations junction table from .uhc (optional, v1.8+).
    /// Supports many-to-many evidence-to-relation links.
    /// </summary>
    private async Task StageEvidenceRelationsAsync(
        SqliteConnection connection, Guid packageId, CancellationToken ct)
    {
        if (!await TableExistsAsync(connection, "evidence_relations", ct)) return;

        var entities = new List<StagingEvidenceRelation>();

        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT * FROM evidence_relations";
        using var reader = await cmd.ExecuteReaderAsync(ct);

        while (await reader.ReadAsync(ct))
        {
            var entity = StagingEvidenceRelation.Create(
                importPackageId: packageId,
                originalEntityId: GetGuid(reader, "id"),
                originalEvidenceId: GetGuid(reader, "evidence_id"),
                originalPersonPropertyRelationId: GetGuid(reader, "person_property_relation_id"));

            entities.Add(entity);
        }

        if (entities.Count > 0)
        {
            await _evidenceRelationRepo.AddRangeAsync(entities, ct);
            await _evidenceRelationRepo.SaveChangesAsync(ct);
        }

        _logger.LogDebug("Staged {Count} evidence-relation junction records", entities.Count);
    }

    /// <summary>
    /// Stage identification_documents table from .uhc (v1.7+).
    /// </summary>
    private async Task<(int Files, long Bytes)> StageIdentificationDocumentsAsync(
        SqliteConnection connection, Guid packageId, CancellationToken ct)
    {
        if (!await TableExistsAsync(connection, "identification_documents", ct)) return (0, 0);

        var entities = new List<StagingIdentificationDocument>();
        int fileCount = 0;
        long totalBytes = 0;

        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT * FROM identification_documents";
        using var reader = await cmd.ExecuteReaderAsync(ct);

        while (await reader.ReadAsync(ct))
        {
            var originalId = GetGuid(reader, "id");
            var originalFileName = GetString(reader, "original_file_name");
            var mimeType = _fileStorageService.GetMimeType(originalFileName);
            var fileSizeBytes = GetLong(reader, "file_size_bytes", 0);

            string filePath = GetString(reader, "file_path", "");
            var fileHash = GetNullableString(reader, "file_hash");

            // Extract blob from attachments table if available
            if (await HasIdentificationDocumentBlobAsync(connection, originalId, ct))
            {
                var saved = await ExtractIdentificationDocumentBlobAsync(
                    connection, originalId, originalFileName, packageId, ct);
                if (saved != null)
                {
                    (filePath, originalFileName, mimeType) = saved.Value;
                    fileCount++;
                    totalBytes += fileSizeBytes;
                }
            }

            var entity = StagingIdentificationDocument.Create(
                importPackageId: packageId,
                originalEntityId: originalId,
                originalPersonId: GetGuid(reader, "person_id"),
                documentType: GetNullableEnum<DocumentType>(reader, "document_type", "document_type"),
                description: GetNullableString(reader, "description"),
                originalFileName: originalFileName,
                filePath: filePath,
                fileSizeBytes: fileSizeBytes,
                mimeType: mimeType,
                fileHash: fileHash,
                documentIssuedDate: GetNullableDateTime(reader, "document_issued_date"),
                documentExpiryDate: GetNullableDateTime(reader, "document_expiry_date"),
                issuingAuthority: GetNullableString(reader, "issuing_authority"),
                documentReferenceNumber: GetNullableString(reader, "document_reference_number"),
                notes: GetNullableString(reader, "notes"));

            entities.Add(entity);
        }

        if (entities.Count > 0)
        {
            await _idDocRepo.AddRangeAsync(entities, ct);
            await _idDocRepo.SaveChangesAsync(ct);
        }

        _logger.LogDebug("Staged {Count} identification documents, extracted {Files} files ({Bytes} bytes)",
            entities.Count, fileCount, totalBytes);
        return (fileCount, totalBytes);
    }

    private static async Task<bool> HasIdentificationDocumentBlobAsync(
        SqliteConnection connection, Guid identificationDocumentId, CancellationToken ct)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText =
            "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='attachments'";
        var tableExists = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
        if (tableExists == 0) return false;

        using var checkCmd = connection.CreateCommand();
        checkCmd.CommandText = "SELECT COUNT(*) FROM attachments WHERE identification_document_id = @id";
        checkCmd.Parameters.AddWithValue("@id", identificationDocumentId.ToString());
        return Convert.ToInt32(await checkCmd.ExecuteScalarAsync(ct)) > 0;
    }

    private async Task<(string Path, string FileName, string MimeType)?> ExtractIdentificationDocumentBlobAsync(
        SqliteConnection connection, Guid identificationDocumentId, string originalFileName, Guid packageId, CancellationToken ct)
    {
        try
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT data FROM attachments WHERE identification_document_id = @id LIMIT 1";
            cmd.Parameters.AddWithValue("@id", identificationDocumentId.ToString());

            var blob = await cmd.ExecuteScalarAsync(ct) as byte[];
            if (blob == null || blob.Length == 0) return null;

            using var stream = new MemoryStream(blob);
            var (fileName, mimeType) = FileTypes.Describe(originalFileName, null, identificationDocumentId, stream);
            var savedPath = await _fileStorageService.SaveFileAsync(
                stream, fileName, "import-attachments", packageId, ct);

            return (savedPath, fileName, mimeType);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to extract blob for identification document {DocId}", identificationDocumentId);
            return null;
        }
    }

    private static async Task<bool> HasAttachmentBlobAsync(
        SqliteConnection connection, Guid evidenceId, CancellationToken ct)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText =
            "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='attachments'";
        var tableExists = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
        if (tableExists == 0) return false;

        using var checkCmd = connection.CreateCommand();
        checkCmd.CommandText = "SELECT COUNT(*) FROM attachments WHERE evidence_id = @id";
        checkCmd.Parameters.AddWithValue("@id", evidenceId.ToString());
        var count = Convert.ToInt32(await checkCmd.ExecuteScalarAsync(ct));
        return count > 0;
    }

    private async Task<string?> ExtractAttachmentAsync(
        SqliteConnection connection, Guid evidenceId, string fileName,
        Guid packageId, CancellationToken ct)
    {
        try
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT data FROM attachments WHERE evidence_id = @id LIMIT 1";
            cmd.Parameters.AddWithValue("@id", evidenceId.ToString());

            var blob = await cmd.ExecuteScalarAsync(ct) as byte[];
            if (blob == null || blob.Length == 0) return null;

            using var stream = new MemoryStream(blob);
            var savedPath = await _fileStorageService.SaveFileAsync(
                stream, fileName, "import-attachments", packageId, ct);

            return savedPath;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to extract attachment for evidence {EvidenceId}", evidenceId);
            return null;
        }
    }

    private static async Task<bool> HasBuildingDocumentBlobAsync(
        SqliteConnection connection, Guid buildingDocumentId, CancellationToken ct)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText =
            "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='attachments'";
        var tableExists = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
        if (tableExists == 0) return false;

        using var checkCmd = connection.CreateCommand();
        checkCmd.CommandText = "SELECT COUNT(*) FROM attachments WHERE building_document_id = @id";
        checkCmd.Parameters.AddWithValue("@id", buildingDocumentId.ToString());
        var count = Convert.ToInt32(await checkCmd.ExecuteScalarAsync(ct));
        return count > 0;
    }

    private async Task<(string Path, string FileName, string MimeType)?> ExtractBuildingDocumentAsync(
        SqliteConnection connection, Guid buildingDocumentId, string originalFileName,
        Guid packageId, CancellationToken ct)
    {
        try
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT data FROM attachments WHERE building_document_id = @id LIMIT 1";
            cmd.Parameters.AddWithValue("@id", buildingDocumentId.ToString());

            var blob = await cmd.ExecuteScalarAsync(ct) as byte[];
            if (blob == null || blob.Length == 0) return null;

            using var stream = new MemoryStream(blob);
            var (fileName, mimeType) = FileTypes.Describe(originalFileName, null, buildingDocumentId, stream);
            var savedPath = await _fileStorageService.SaveFileAsync(
                stream, fileName, "building-documents", packageId, ct);

            return (savedPath, fileName, mimeType);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to extract attachment for building document {BuildingDocumentId}",
                buildingDocumentId);
            return null;
        }
    }

    private static async Task<bool> TableExistsAsync(
        SqliteConnection connection, string tableName, CancellationToken ct)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText =
            "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name=@name";
        cmd.Parameters.AddWithValue("@name", tableName);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) > 0;
    }

    private static bool HasColumn(SqliteDataReader reader, string columnName)
    {
        for (int i = 0; i < reader.FieldCount; i++)
        {
            if (string.Equals(reader.GetName(i), columnName, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static Guid GetGuid(SqliteDataReader reader, string column)
    {
        if (!HasColumn(reader, column)) return Guid.NewGuid();
        var value = reader[column];
        if (value is DBNull || value == null) return Guid.NewGuid();
        return Guid.TryParse(value.ToString(), out var result) ? result : Guid.NewGuid();
    }

    private static Guid? GetNullableGuid(SqliteDataReader reader, string column)
    {
        if (!HasColumn(reader, column)) return null;
        var value = reader[column];
        if (value is DBNull || value == null) return null;
        return Guid.TryParse(value.ToString(), out var result) ? result : null;
    }

    /// <summary>
    /// The 17-digit building code of a .uhc building row. The mobile app may store the
    /// entity UUID in building_id instead of the composite code, so validate it and fall
    /// back to computing the code from its parts.
    /// </summary>
    internal static string? ResolveBuildingCode(
        string? rawBuildingId, string gov, string dist, string sub, string comm, string neigh, string num) =>
        IsValid17DigitCode(rawBuildingId)
            ? rawBuildingId
            : ComputeBuildingId(gov, dist, sub, comm, neigh, num);

    private static bool IsValid17DigitCode(string? value) =>
        value != null && value.Length == 17 && value.All(char.IsDigit);

    private static string? ComputeBuildingId(
        string gov, string dist, string sub, string comm, string neigh, string num)
    {
        var computed = $"{gov}{dist}{sub}{comm}{neigh}{num}";
        return computed.Length == 17 && computed.All(char.IsDigit) ? computed : null;
    }

    private static string GetString(SqliteDataReader reader, string column, string defaultValue = "")
    {
        if (!HasColumn(reader, column)) return defaultValue;
        var value = reader[column];
        return value is DBNull || value == null ? defaultValue : value.ToString() ?? defaultValue;
    }

    private static string? GetNullableString(SqliteDataReader reader, string column)
    {
        if (!HasColumn(reader, column)) return null;
        var value = reader[column];
        return value is DBNull || value == null ? null : value.ToString();
    }

    private static int GetInt(SqliteDataReader reader, string column, int defaultValue = 0)
    {
        if (!HasColumn(reader, column)) return defaultValue;
        var value = reader[column];
        if (value is DBNull || value == null) return defaultValue;
        return int.TryParse(value.ToString(), out var result) ? result : defaultValue;
    }

    private static int? GetNullableInt(SqliteDataReader reader, string column)
    {
        if (!HasColumn(reader, column)) return null;
        var value = reader[column];
        if (value is DBNull || value == null) return null;
        return int.TryParse(value.ToString(), out var result) ? result : null;
    }

    private static long GetLong(SqliteDataReader reader, string column, long defaultValue = 0)
    {
        if (!HasColumn(reader, column)) return defaultValue;
        var value = reader[column];
        if (value is DBNull || value == null) return defaultValue;
        return long.TryParse(value.ToString(), out var result) ? result : defaultValue;
    }

    private static decimal? GetNullableDecimal(SqliteDataReader reader, string column)
    {
        if (!HasColumn(reader, column)) return null;
        var value = reader[column];
        if (value is DBNull || value == null) return null;
        return decimal.TryParse(value.ToString(), out var result) ? result : null;
    }

    private static bool GetBool(SqliteDataReader reader, string column, bool defaultValue = false)
    {
        if (!HasColumn(reader, column)) return defaultValue;
        var value = reader[column];
        if (value is DBNull || value == null) return defaultValue;
        var str = value.ToString()?.ToLowerInvariant();
        return str is "1" or "true" or "yes";
    }

    private static DateTime GetDateTime(SqliteDataReader reader, string column)
    {
        if (!HasColumn(reader, column)) return DateTime.UtcNow;
        var value = reader[column];
        if (value is DBNull || value == null) return DateTime.UtcNow;
        return DateTime.TryParse(value.ToString(), out var result) ? result.ToUniversalTime() : DateTime.UtcNow;
    }

    /// <summary>
    /// persons.date_of_birth (TEXT, "yyyy-MM-dd", schema 1.10+) carries the full date entered on the
    /// tablet and wins; older packages only have persons.year_of_birth (INTEGER), stored as Jan 1st.
    /// </summary>
    private DateTime? ReadDateOfBirth(SqliteDataReader reader)
    {
        var raw = GetNullableString(reader, "date_of_birth")?.Trim();
        if (!string.IsNullOrEmpty(raw))
        {
            if (DateTime.TryParseExact(raw, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var dateOnly))
                return Person.NormalizeDateOfBirth(dateOnly);

            if (DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dateTime))
                return Person.NormalizeDateOfBirth(dateTime);

            _logger.LogWarning("Unparseable persons.date_of_birth '{Value}' — falling back to year_of_birth", raw);
        }

        var yearOfBirth = GetNullableInt(reader, "year_of_birth");
        return yearOfBirth is >= 1 and <= 9999
            ? new DateTime(yearOfBirth.Value, 1, 1, 0, 0, 0, DateTimeKind.Utc)
            : null;
    }

    private static DateTime? GetNullableDateTime(SqliteDataReader reader, string column)
    {
        if (!HasColumn(reader, column)) return null;
        var value = reader[column];
        if (value is DBNull || value == null) return null;
        return DateTime.TryParse(value.ToString(), out var result) ? result.ToUniversalTime() : null;
    }

    private T GetEnum<T>(SqliteDataReader reader, string column, string vocabularyName, T defaultValue = default!)
        where T : struct, Enum
    {
        if (!HasColumn(reader, column)) return defaultValue;
        var value = reader[column];
        if (value is DBNull || value == null) return defaultValue;
        var str = value.ToString();
        if (int.TryParse(str, out var intVal) && _vocabService.IsValidCode(vocabularyName, intVal))
            return (T)(object)intVal;
        if (Enum.TryParse<T>(str, ignoreCase: true, out var enumVal))
            return enumVal;
        return defaultValue;
    }

    private T? GetNullableEnum<T>(SqliteDataReader reader, string column, string vocabularyName)
        where T : struct, Enum
    {
        if (!HasColumn(reader, column)) return null;
        var value = reader[column];
        if (value is DBNull || value == null) return null;
        var str = value.ToString();
        if (int.TryParse(str, out var intVal) && _vocabService.IsValidCode(vocabularyName, intVal))
            return (T)(object)intVal;
        if (Enum.TryParse<T>(str, ignoreCase: true, out var enumVal))
            return enumVal;
        return null;
    }
}

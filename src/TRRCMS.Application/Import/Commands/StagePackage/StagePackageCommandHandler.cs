using System.Text.Json;
using MediatR;
using Microsoft.Extensions.Logging;
using TRRCMS.Application.Common.Exceptions;
using TRRCMS.Application.Common.Interfaces;
using TRRCMS.Application.Import.Dtos;
using TRRCMS.Domain.Entities.Staging;
using TRRCMS.Domain.Enums;

namespace TRRCMS.Application.Import.Commands.StagePackage;

/// <summary>
/// Handler for StagePackageCommand.
/// Orchestrates:
///   1. Validate package exists and is in correct status
///   2. If retrying, cleanup previous staging data
///   3. Unpack .uhc → staging tables (IStagingService)
///   4. Run 8-level validation pipeline (IValidationPipeline)
///   5. Update ImportPackage with validation results
///   6. Return StagingSummaryDto
/// </summary>
public class StagePackageCommandHandler : IRequestHandler<StagePackageCommand, StagingSummaryDto>
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IStagingService _stagingService;
    private readonly IValidationPipeline _validationPipeline;
    private readonly IDuplicateDetectionService _duplicateDetectionService;
    private readonly IStagingRepository<StagingBuilding> _buildingRepo;
    private readonly IStagingRepository<StagingPropertyUnit> _unitRepo;
    private readonly IStagingRepository<StagingPerson> _personRepo;
    private readonly IStagingRepository<StagingHousehold> _householdRepo;
    private readonly IStagingRepository<StagingPersonPropertyRelation> _relationRepo;
    private readonly IStagingRepository<StagingEvidence> _evidenceRepo;
    private readonly IStagingRepository<StagingClaim> _claimRepo;
    private readonly IStagingRepository<StagingSurvey> _surveyRepo;
    private readonly IPackageBuildingResolver _buildingResolver;
    private readonly ICurrentUserService _currentUserService;
    private readonly IAuditService _auditService;
    private readonly ILogger<StagePackageCommandHandler> _logger;

    public StagePackageCommandHandler(
        IUnitOfWork unitOfWork,
        IStagingService stagingService,
        IValidationPipeline validationPipeline,
        IDuplicateDetectionService duplicateDetectionService,
        IStagingRepository<StagingBuilding> buildingRepo,
        IStagingRepository<StagingPropertyUnit> unitRepo,
        IStagingRepository<StagingPerson> personRepo,
        IStagingRepository<StagingHousehold> householdRepo,
        IStagingRepository<StagingPersonPropertyRelation> relationRepo,
        IStagingRepository<StagingEvidence> evidenceRepo,
        IStagingRepository<StagingClaim> claimRepo,
        IStagingRepository<StagingSurvey> surveyRepo,
        IPackageBuildingResolver buildingResolver,
        ICurrentUserService currentUserService,
        IAuditService auditService,
        ILogger<StagePackageCommandHandler> logger)
    {
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _stagingService = stagingService;
        _validationPipeline = validationPipeline;
        _duplicateDetectionService = duplicateDetectionService;
        _buildingRepo = buildingRepo;
        _unitRepo = unitRepo;
        _personRepo = personRepo;
        _householdRepo = householdRepo;
        _relationRepo = relationRepo;
        _evidenceRepo = evidenceRepo;
        _claimRepo = claimRepo;
        _surveyRepo = surveyRepo;
        _buildingResolver = buildingResolver;
        _currentUserService = currentUserService;
        _auditService = auditService;
        _logger = logger;
    }

    public async Task<StagingSummaryDto> Handle(
        StagePackageCommand request,
        CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserId
            ?? throw new UnauthorizedAccessException("User is not authenticated");

        // ============================================================
        // STEP 1: Load and validate package
        // ============================================================
        var package = await _unitOfWork.ImportPackages.GetByIdAsync(request.ImportPackageId, cancellationToken)
            ?? throw new NotFoundException(
                $"Import package not found: {request.ImportPackageId}");

        // Allow staging from Validating (fresh upload), ValidationFailed (retry),
        // or Staging (force-retry when a previous staging attempt crashed mid-way)
        if (package.Status != ImportStatus.Validating &&
            package.Status != ImportStatus.ValidationFailed &&
            package.Status != ImportStatus.Staging)
        {
            throw new ConflictException(
                $"Cannot stage package with status '{package.Status}'. " +
                $"Expected Validating, ValidationFailed, or Staging.");
        }

        _logger.LogInformation(
            "Starting staging for package {PackageId} (Id={Id}, Status={Status})",
            package.PackageId, package.Id, package.Status);

        // ============================================================
        // STEP 2: If retrying, cleanup previous staging data
        // ============================================================
        if (package.Status == ImportStatus.ValidationFailed ||
            package.Status == ImportStatus.Staging)
        {
            _logger.LogInformation("Retry detected — cleaning up previous staging data");
            await _stagingService.CleanupStagingAsync(package.Id, cancellationToken);
        }

        try
        {
            // ============================================================
            // STEP 3: Update status → Staging
            // ============================================================
            package.AddValidationResults(null, null, 0, 0, userId);

            // Note: AddValidationResults transitions to Staging when errorCount=0.
            // The status is now ImportStatus.Staging.

            await _unitOfWork.ImportPackages.UpdateAsync(package, cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            // ============================================================
            // STEP 4: Unpack .uhc → staging tables
            // ============================================================
            // The .uhc file path — stored during upload in the package storage path.
            // We retrieve it by convention: {PackageStoragePath}/{PackageId}.uhc
            // or from the ArchivePath if already archived.
            var uhcFilePath = ResolveUhcFilePath(package);

            _logger.LogInformation("Unpacking .uhc from: {FilePath}", uhcFilePath);

            var stagingResult = await _stagingService.UnpackAndStageAsync(
                package.Id, uhcFilePath, cancellationToken);

            _logger.LogInformation(
                "Staging complete: {Total} records ({Surveys}S, {Buildings}B, {Units}U, " +
                "{Persons}P, {Households}H, {Relations}R, {Evidence}E, {Claims}C)",
                stagingResult.TotalRecordCount,
                stagingResult.SurveyCount, stagingResult.BuildingCount,
                stagingResult.PropertyUnitCount, stagingResult.PersonCount,
                stagingResult.HouseholdCount, stagingResult.PersonPropertyRelationCount,
                stagingResult.EvidenceCount, stagingResult.ClaimCount);

            // ============================================================
            // STEP 5: Run 8-level validation pipeline
            // ============================================================
            _logger.LogInformation("Starting validation pipeline...");

            var validationSummary = await _validationPipeline.ValidateAsync(
                package.Id, cancellationToken);

            _logger.LogInformation(
                "Validation complete: {Valid} valid, {Invalid} invalid, " +
                "{Warning} warnings, {Skipped} skipped (in {Duration}ms)",
                validationSummary.ValidCount, validationSummary.InvalidCount,
                validationSummary.WarningCount, validationSummary.SkippedCount,
                validationSummary.TotalDuration.TotalMilliseconds);

            // ============================================================
            // STEP 6: Update ImportPackage with validation results
            // ============================================================
            var errorsJson = validationSummary.InvalidCount > 0
                ? JsonSerializer.Serialize(validationSummary.LevelResults
                    .Where(r => r.ErrorCount > 0)
                    .Select(r => new { r.ValidatorName, r.Level, r.ErrorCount })
                    .ToList())
                : null;

            var warningsJson = validationSummary.WarningCount > 0
                ? JsonSerializer.Serialize(validationSummary.LevelResults
                    .Where(r => r.WarningCount > 0)
                    .Select(r => new { r.ValidatorName, r.Level, r.WarningCount })
                    .ToList())
                : null;

            package.AddValidationResults(
                errorsJson,
                warningsJson,
                validationSummary.InvalidCount,
                validationSummary.WarningCount,
                userId);

            // AddValidationResults transitions to ValidationFailed if errors > 0,
            // or to Staging if errors = 0. We want Staging to proceed to duplicate detection.

            await _unitOfWork.ImportPackages.UpdateAsync(package, cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            // ============================================================
            // STEP 6a: Auto-run duplicate detection if validation passed
            // Only runs when validation has no blocking errors (status == Staging)
            // ============================================================
            DuplicateDetectionResult? dupeResult = null;
            if (package.Status == ImportStatus.Staging && validationSummary.InvalidCount == 0)
            {
                _logger.LogInformation("Auto-running duplicate detection for package {PackageId}...",
                    package.PackageId);

                try
                {
                    dupeResult = await _duplicateDetectionService.DetectAsync(
                        package.Id, userId, cancellationToken);

                    // Update package with conflict results — transitions to
                    // ReviewingConflicts (if conflicts found) or ReadyToCommit (if clean)
                    package.SetConflictResults(
                        dupeResult.PersonDuplicatesFound,
                        dupeResult.PropertyDuplicatesFound,
                        dupeResult.TotalConflictsCreated,
                        userId);

                    await _unitOfWork.ImportPackages.UpdateAsync(package, cancellationToken);
                    await _unitOfWork.SaveChangesAsync(cancellationToken);

                    _logger.LogInformation(
                        "Duplicate detection complete: {PersonDupes} person, {PropertyDupes} property, " +
                        "Package status → {Status}",
                        dupeResult.PersonDuplicatesFound, dupeResult.PropertyDuplicatesFound,
                        package.Status);
                }
                catch (Exception dupeEx)
                {
                    // Duplicate detection failure is non-blocking — staging data is valid.
                    // Persist a note so the GET /packages/{id} response reveals why the
                    // package is still at Staging, prompting a manual POST /detect-duplicates.
                    _logger.LogError(dupeEx,
                        "Auto-duplicate detection failed for package {PackageId}. " +
                        "Staging data is valid — detection can be re-triggered manually.",
                        package.PackageId);

                    package.AddProcessingNotes(
                        $"[AutoDetectionFailed]: {dupeEx.Message} — re-trigger via POST /detect-duplicates.",
                        userId);
                    await _unitOfWork.ImportPackages.UpdateAsync(package, CancellationToken.None);
                    await _unitOfWork.SaveChangesAsync(CancellationToken.None);
                }
            }

            // ============================================================
            // STEP 7: Build response DTO
            // ============================================================
            var summary = await BuildSummaryDtoAsync(
                package.Id, package.PackageNumber, package.Status,
                stagingResult, validationSummary, dupeResult, cancellationToken);

            await _auditService.LogActionAsync(
                actionType: AuditActionType.Validate,
                actionDescription: $"Package '{package.PackageNumber}' staged and validated — " +
                    $"{validationSummary.ValidCount} valid, {validationSummary.InvalidCount} errors, " +
                    $"{validationSummary.WarningCount} warnings → {package.Status}",
                entityType: "ImportPackage",
                entityId: package.Id,
                entityIdentifier: package.PackageNumber,
                cancellationToken: cancellationToken);

            return summary;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Staging failed for package {PackageId}", package.PackageId);

            // Mark package as failed
            package.MarkAsFailed(
                $"Staging failed: {ex.Message}",
                JsonSerializer.Serialize(new { ex.Message, ex.StackTrace }),
                userId);

            // Use CancellationToken.None — the original token may already be cancelled
            // (e.g. HTTP request timeout), but we must always persist the Failed status.
            await _unitOfWork.ImportPackages.UpdateAsync(package, CancellationToken.None);
            await _unitOfWork.SaveChangesAsync(CancellationToken.None);

            throw;
        }
    }

    // ==================== PRIVATE HELPERS ====================

    /// <summary>
    /// Resolve the file system path to the .uhc file for this package.
    /// Priority: UploadedFilePath (set during upload) → ArchivePath → fallback search.
    /// </summary>
    private static string ResolveUhcFilePath(Domain.Entities.ImportPackage package)
    {
        // 1. Primary: Use the path stored during upload
        if (!string.IsNullOrWhiteSpace(package.UploadedFilePath) && File.Exists(package.UploadedFilePath))
        {
            return package.UploadedFilePath;
        }

        // 2. Fallback: Use archive path (if already archived and re-staging)
        if (!string.IsNullOrWhiteSpace(package.ArchivePath) && File.Exists(package.ArchivePath))
        {
            return package.ArchivePath;
        }

        // 3. Last resort: search in the default package storage directory
        var storagePath = Path.Combine("wwwroot", "packages");
        if (Directory.Exists(storagePath))
        {
            var matchingFile = Directory.GetFiles(storagePath, $"*{package.PackageId:N}*")
                .FirstOrDefault();
            if (matchingFile != null)
                return matchingFile;

            var byName = Directory.GetFiles(storagePath, $"*{Path.GetFileNameWithoutExtension(package.FileName)}*")
                .FirstOrDefault();
            if (byName != null)
                return byName;
        }

        throw new FileNotFoundException(
            $"Cannot find .uhc file for package {package.PackageId}. " +
            $"UploadedFilePath='{package.UploadedFilePath}', " +
            $"ArchivePath='{package.ArchivePath}', " +
            $"StoragePath='{storagePath}'");
    }

    /// <summary>
    /// Build the StagingSummaryDto with per-entity-type counts.
    /// </summary>
    private async Task<StagingSummaryDto> BuildSummaryDtoAsync(
        Guid importPackageId,
        string packageNumber,
        ImportStatus status,
        StagingResult stagingResult,
        ValidationSummary validationSummary,
        DuplicateDetectionResult? dupeResult,
        CancellationToken cancellationToken)
    {
        var dto = new StagingSummaryDto
        {
            ImportPackageId = importPackageId,
            PackageNumber = packageNumber,
            Status = (int)status,
            StatusName = status.ToString(),
            TotalRecords = validationSummary.TotalRecords,
            TotalValid = validationSummary.ValidCount,
            TotalInvalid = validationSummary.InvalidCount,
            TotalWarning = validationSummary.WarningCount,
            TotalSkipped = validationSummary.SkippedCount,
            TotalPending = validationSummary.PendingCount,
            AttachmentFilesExtracted = stagingResult.AttachmentFilesExtracted,
            AttachmentBytesExtracted = stagingResult.AttachmentBytesExtracted,
            LevelResults = validationSummary.LevelResults.Select(r => new ValidationLevelResultDto
            {
                Level = r.Level,
                ValidatorName = r.ValidatorName,
                ErrorCount = r.ErrorCount,
                WarningCount = r.WarningCount,
                RecordsChecked = r.RecordsChecked,
                DurationMs = r.Duration.TotalMilliseconds
            }).ToList()
        };

        // Populate duplicate detection results (if detection ran)
        if (dupeResult != null)
        {
            dto.DuplicateDetectionRan = true;
            dto.PersonDuplicatesFound = dupeResult.PersonDuplicatesFound;
            dto.PropertyDuplicatesFound = dupeResult.PropertyDuplicatesFound;
            dto.TotalConflictsFound = dupeResult.TotalConflictsCreated;
        }

        dto.DuplicateDetectionPending = !dto.DuplicateDetectionRan;

        dto.BuildingUpdates = await _buildingResolver.GetNoticesAsync(importPackageId, cancellationToken);

        // Per-entity-type counts
        dto.Buildings = await BuildEntitySummaryAsync(_buildingRepo, "Building", importPackageId, cancellationToken);
        dto.PropertyUnits = await BuildEntitySummaryAsync(_unitRepo, "PropertyUnit", importPackageId, cancellationToken);
        dto.Persons = await BuildEntitySummaryAsync(_personRepo, "Person", importPackageId, cancellationToken);
        dto.Households = await BuildEntitySummaryAsync(_householdRepo, "Household", importPackageId, cancellationToken);
        dto.PersonPropertyRelations = await BuildEntitySummaryAsync(_relationRepo, "PersonPropertyRelation", importPackageId, cancellationToken);
        dto.Evidences = await BuildEntitySummaryAsync(_evidenceRepo, "Evidence", importPackageId, cancellationToken);
        dto.Claims = await BuildEntitySummaryAsync(_claimRepo, "Claim", importPackageId, cancellationToken);
        dto.Surveys = await BuildEntitySummaryAsync(_surveyRepo, "Survey", importPackageId, cancellationToken);

        return dto;
    }

    private static async Task<EntityTypeSummary> BuildEntitySummaryAsync<T>(
        IStagingRepository<T> repo,
        string entityTypeName,
        Guid importPackageId,
        CancellationToken cancellationToken) where T : Domain.Common.BaseStagingEntity
    {
        var counts = await repo.GetStatusCountsByPackageAsync(importPackageId, cancellationToken);

        return new EntityTypeSummary
        {
            EntityType = entityTypeName,
            Total = counts.Values.Sum(),
            Valid = counts.GetValueOrDefault(StagingValidationStatus.Valid, 0),
            Invalid = counts.GetValueOrDefault(StagingValidationStatus.Invalid, 0),
            Warning = counts.GetValueOrDefault(StagingValidationStatus.Warning, 0),
            Skipped = counts.GetValueOrDefault(StagingValidationStatus.Skipped, 0),
            Pending = counts.GetValueOrDefault(StagingValidationStatus.Pending, 0)
        };
    }

}

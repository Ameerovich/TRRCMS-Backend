using MediatR;
using TRRCMS.Application.Common.Exceptions;
using TRRCMS.Application.Common.Interfaces;
using TRRCMS.Application.Common.Mappings;
using TRRCMS.Application.Common.Services;
using TRRCMS.Application.PersonPropertyRelations.Dtos;
using TRRCMS.Domain.Entities;
using TRRCMS.Domain.Enums;

namespace TRRCMS.Application.Surveys.Commands.LinkPersonToPropertyUnit;

public class LinkPersonToPropertyUnitCommandHandler : IRequestHandler<LinkPersonToPropertyUnitCommand, PersonPropertyRelationDto>
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly ICurrentUserService _currentUserService;
    private readonly IAuditService _auditService;

    public LinkPersonToPropertyUnitCommandHandler(
        IUnitOfWork unitOfWork,
        ICurrentUserService currentUserService,
        IAuditService auditService)
    {
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _currentUserService = currentUserService ?? throw new ArgumentNullException(nameof(currentUserService));
        _auditService = auditService ?? throw new ArgumentNullException(nameof(auditService));
    }

    public async Task<PersonPropertyRelationDto> Handle(LinkPersonToPropertyUnitCommand request, CancellationToken cancellationToken)
    {
        var currentUserId = _currentUserService.UserId
            ?? throw new UnauthorizedAccessException("User not authenticated");

        // Get and validate survey
        var survey = await _unitOfWork.Surveys.GetByIdAsync(request.SurveyId, cancellationToken)
            ?? throw new NotFoundException($"Survey with ID {request.SurveyId} not found");

        if (survey.FieldCollectorId != currentUserId)
        {
            var currentUser = await _currentUserService.GetCurrentUserAsync(cancellationToken);
            if (currentUser == null || !currentUser.HasPermission(Permission.Surveys_EditAll))
                throw new UnauthorizedAccessException("You can only link persons in your own surveys");
        }

        if (survey.Status != SurveyStatus.Draft)
            throw new ValidationException($"Cannot modify survey in {survey.Status} status");

        // Get and validate person
        var person = await _unitOfWork.Persons.GetByIdAsync(request.PersonId, cancellationToken)
            ?? throw new NotFoundException($"Person with ID {request.PersonId} not found");

        // Get and validate property unit
        var propertyUnit = await _unitOfWork.PropertyUnits.GetByIdAsync(request.PropertyUnitId, cancellationToken)
            ?? throw new NotFoundException($"Property unit with ID {request.PropertyUnitId} not found");

        if (propertyUnit.BuildingId != survey.BuildingId)
            throw new ValidationException("Property unit does not belong to the survey's building");

        // One relation per person in a survey; an earlier survey of the unit may hold its own
        var existingRelation = (await _unitOfWork.PersonPropertyRelations.GetForSurveyAsync(
                survey.Id, request.PropertyUnitId, cancellationToken))
            .FirstOrDefault(r => r.PersonId == request.PersonId);
        if (existingRelation != null)
            throw new ValidationException($"Person is already linked with relation type: {existingRelation.RelationType}");
        var effectiveRelationType = request.RelationType.HasValue
            ? (RelationType)request.RelationType.Value
            : ClaimTypeRelationMapper.ToDefaultRelationType(
                (ClaimType)request.ClaimType!.Value);
        // Business validations
        if (effectiveRelationType == RelationType.Owner)
        {
            if (!request.OwnershipShare.HasValue || request.OwnershipShare <= 0)
                throw new ValidationException("Ownership share is required for Owner type and must be > 0");
            if (request.OwnershipShare > 2400)
                throw new ValidationException("Ownership share cannot exceed 2400 (100%, qirat-based)");
        }

        // Create relation using factory method — link to originating survey
        var relation = PersonPropertyRelation.Create(
            request.PersonId,
            request.PropertyUnitId,
            effectiveRelationType,
            request.OccupancyType.HasValue ? (OccupancyType)request.OccupancyType.Value : (OccupancyType?)null,
            request.HasEvidence,
            currentUserId,
            surveyId: request.SurveyId);

        // Update with additional details using simplified signature
        relation.UpdateRelationDetails(
            effectiveRelationType,
            request.OccupancyType.HasValue ? (OccupancyType)request.OccupancyType.Value : (OccupancyType?)null,
            request.HasEvidence,
            request.OwnershipShare,
            request.ContractDetails,
            request.Notes,
            currentUserId);

        await _unitOfWork.PersonPropertyRelations.AddAsync(relation, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        // Audit log
        await _auditService.LogActionAsync(
            AuditActionType.Create,
            $"Linked person {person.GetFullNameArabic()} to property unit {propertyUnit.UnitIdentifier} as {effectiveRelationType}",
            "PersonPropertyRelation",
            relation.Id,
            $"{person.GetFullNameArabic()} - {propertyUnit.UnitIdentifier}",
            null,
            System.Text.Json.JsonSerializer.Serialize(new
            {
                relation.Id,
                request.PersonId,
                request.PropertyUnitId,
                RelationType = effectiveRelationType.ToString(),
                ClaimType = request.ClaimType.HasValue
                    ? ((ClaimType)request.ClaimType.Value).ToString()
                    : null,
                OccupancyType = request.OccupancyType.HasValue ? ((OccupancyType)request.OccupancyType.Value).ToString() : null,
                request.HasEvidence,
                request.OwnershipShare
            }),
            "New Person-Property Relation",
            cancellationToken);

        return MapToDto(relation);
    }

    /// <summary>
    /// Maps PersonPropertyRelation entity to PersonPropertyRelationDto.
    /// Updated for office survey workflow - removed deprecated fields.
    /// </summary>
    private static PersonPropertyRelationDto MapToDto(PersonPropertyRelation r)
    {
        return new PersonPropertyRelationDto
        {
            Id = r.Id,
            PersonId = r.PersonId,
            PropertyUnitId = r.PropertyUnitId,
            RelationType = (int)r.RelationType,
            OccupancyType = r.OccupancyType.HasValue ? (int)r.OccupancyType.Value : (int?)null,
            HasEvidence = r.HasEvidence,
            OwnershipShare = r.OwnershipShare,
            ContractDetails = r.ContractDetails,
            Notes = r.Notes,
            IsActive = r.IsActive,
            CreatedAtUtc = r.CreatedAtUtc,
            CreatedBy = r.CreatedBy,
            LastModifiedAtUtc = r.LastModifiedAtUtc,
            LastModifiedBy = r.LastModifiedBy,
            IsDeleted = r.IsDeleted,
            DeletedAtUtc = r.DeletedAtUtc,
            DeletedBy = r.DeletedBy,
            IsOngoing = r.IsActive,
            EvidenceCount = r.EvidenceRelations?.Count(er => er.IsActive && !er.IsDeleted) ?? 0
        };
    }
}

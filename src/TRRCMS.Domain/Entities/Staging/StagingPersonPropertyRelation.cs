using TRRCMS.Domain.Common;
using TRRCMS.Domain.Enums;

namespace TRRCMS.Domain.Entities.Staging;

/// <summary>
/// Staging entity for PersonPropertyRelation records from .uhc packages.
/// Mirrors the <see cref="PersonPropertyRelation"/> production entity in an isolated staging area.
/// Subject to cross-entity relation validation and
/// ownership evidence validation:
/// - OriginalPersonId must exist in StagingPersons for the same package
/// - OriginalPropertyUnitId must exist in StagingPropertyUnits for the same package
/// - Ownership relations should have supporting StagingEvidence records
///</summary>
public class StagingPersonPropertyRelation : BaseStagingEntity
{
    /// <summary>
    /// Original Person UUID from .uhc — not a FK to production Persons.
    /// Must exist in StagingPersons for the same ImportPackageId.
    /// </summary>
    public Guid OriginalPersonId { get; private set; }

    /// <summary>
    /// Original PropertyUnit UUID from .uhc — not a FK to production PropertyUnits.
    /// Must exist in StagingPropertyUnits for the same ImportPackageId.
    /// </summary>
    public Guid OriginalPropertyUnitId { get; private set; }
    /// <summary>Type of person-property relation (Owner, Tenant, Occupant, etc.).</summary>
    public RelationType RelationType { get; private set; }

    /// <summary>Ownership share percentage (0-100).</summary>
    public decimal? OwnershipShare { get; private set; }

    /// <summary>Additional contract or arrangement details.</summary>
    public string? ContractDetails { get; private set; }

    /// <summary>Additional notes about the relation.</summary>
    public string? Notes { get; private set; }

    /// <summary>Occupancy type (OwnerOccupied, TenantOccupied, etc.).</summary>
    public OccupancyType? OccupancyType { get; private set; }

    /// <summary>Whether evidence documents are attached to this relation.</summary>
    public bool HasEvidence { get; private set; }

    /// <summary>
    /// Survey (package id) this record was collected in: optional survey_id column, schema 1.10.
    /// </summary>
    public Guid? OriginalSurveyId { get; private set; }

    /// <summary>Whether this relation is currently active.</summary>
    public bool IsActive { get; private set; }
    /// <summary>EF Core constructor.</summary>
    private StagingPersonPropertyRelation() : base()
    {
        IsActive = true;
    }
    /// <summary>
    /// Create a new StagingPersonPropertyRelation record from .uhc package data.
    /// </summary>
    public static StagingPersonPropertyRelation Create(
        Guid importPackageId,
        Guid originalEntityId,
        Guid originalPersonId,
        Guid originalPropertyUnitId,
        RelationType relationType,
        // --- optional: from command ---
        decimal? ownershipShare = null,
        string? contractDetails = null,
        string? notes = null,
        OccupancyType? occupancyType = null,
        bool hasEvidence = false,
        bool isActive = true,
        Guid? originalSurveyId = null)
    {
        var entity = new StagingPersonPropertyRelation
        {
            OriginalPersonId = originalPersonId,
            OriginalPropertyUnitId = originalPropertyUnitId,
            OriginalSurveyId = originalSurveyId,
            RelationType = relationType,
            OwnershipShare = ownershipShare,
            ContractDetails = contractDetails,
            Notes = notes,
            OccupancyType = occupancyType,
            HasEvidence = hasEvidence,
            IsActive = isActive
        };

        entity.InitializeStagingMetadata(importPackageId, originalEntityId);
        return entity;
    }
}

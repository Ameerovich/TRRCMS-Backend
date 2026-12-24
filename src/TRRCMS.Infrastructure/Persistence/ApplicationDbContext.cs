using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using TRRCMS.Domain.Common;
using TRRCMS.Domain.Entities;
using TRRCMS.Domain.Entities.Staging;

namespace TRRCMS.Infrastructure.Persistence;

public class ApplicationDbContext : DbContext
{
    public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options)
        : base(options)
    {
    }

    // DbSets for entities
    public DbSet<Building> Buildings => Set<Building>();
    public DbSet<BuildingDocument> BuildingDocuments => Set<BuildingDocument>();
    public DbSet<BuildingFormerCode> BuildingFormerCodes => Set<BuildingFormerCode>();
    public DbSet<PropertyUnit> PropertyUnits { get; set; }
    public DbSet<PersonPropertyRelation> PersonPropertyRelations => Set<PersonPropertyRelation>();
    public DbSet<Household> Households => Set<Household>();
    public DbSet<HouseholdFormerMember> HouseholdFormerMembers => Set<HouseholdFormerMember>();
    public DbSet<Person> Persons => Set<Person>();
    public DbSet<Evidence> Evidences => Set<Evidence>();
    public DbSet<EvidenceRelation> EvidenceRelations => Set<EvidenceRelation>();
public DbSet<Claim> Claims => Set<Claim>();
    public DbSet<Case> Cases => Set<Case>();
    public DbSet<IdentificationDocument> IdentificationDocuments => Set<IdentificationDocument>();
    public DbSet<User> Users => Set<User>();
    public DbSet<UserPermission> UserPermissions => Set<UserPermission>();
    public DbSet<Survey> Surveys => Set<Survey>();

    /// <summary>
    /// Building assignments for field collectors
    /// </summary>
    public DbSet<BuildingAssignment> BuildingAssignments => Set<BuildingAssignment>();

    /// <summary>
    /// Neighborhood reference data with PostGIS boundary polygons.
    /// Used for map navigation and building location validation.
    /// </summary>
    public DbSet<Neighborhood> Neighborhoods => Set<Neighborhood>();

    /// <summary>
    /// Governorate (محافظة) - Top-level administrative division
    /// </summary>
    public DbSet<Governorate> Governorates => Set<Governorate>();

    /// <summary>
    /// District (منطقة/قضاء) - Second-level administrative division under Governorate
    /// </summary>
    public DbSet<District> Districts => Set<District>();

    /// <summary>
    /// SubDistrict (ناحية) - Third-level administrative division under District
    /// </summary>
    public DbSet<SubDistrict> SubDistricts => Set<SubDistrict>();

    /// <summary>
    /// Community (قرية/مجتمع) - Fourth-level administrative division under SubDistrict
    /// </summary>
    public DbSet<Community> Communities => Set<Community>();

    /// <summary>
    /// Audit logs for comprehensive system action tracking
    /// </summary>
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();

    /// <summary>
    /// Controlled vocabularies with semantic versioning.
    /// Provides bilingual labels for enum-backed dropdowns.
    /// </summary>
    public DbSet<Vocabulary> Vocabularies => Set<Vocabulary>();

    /// <summary>
    /// Import packages tracking the full .uhc import lifecycle.
    /// </summary>
    public DbSet<ImportPackage> ImportPackages => Set<ImportPackage>();

    /// <summary>
    /// Conflict resolution records for duplicate detection and merge decisions.
    /// </summary>
    public DbSet<ConflictResolution> ConflictResolutions => Set<ConflictResolution>();

    /// <summary>
    /// Staging area for Building records from .uhc packages.
    /// Isolated from production until validation and commit.
    /// </summary>
    public DbSet<StagingBuilding> StagingBuildings => Set<StagingBuilding>();

    /// <summary>
    /// Staging area for BuildingDocument records from .uhc packages.
    /// </summary>
    public DbSet<StagingBuildingDocument> StagingBuildingDocuments => Set<StagingBuildingDocument>();

    /// <summary>
    /// Staging area for PropertyUnit records from .uhc packages.
    /// </summary>
    public DbSet<StagingPropertyUnit> StagingPropertyUnits => Set<StagingPropertyUnit>();

    /// <summary>
    /// Staging area for Person records from .uhc packages.
    /// </summary>
    public DbSet<StagingPerson> StagingPersons => Set<StagingPerson>();

    /// <summary>
    /// Staging area for Household records from .uhc packages.
    /// </summary>
    public DbSet<StagingHousehold> StagingHouseholds => Set<StagingHousehold>();

    /// <summary>
    /// Staging area for PersonPropertyRelation records from .uhc packages.
    /// Subject to cross-entity relation and ownership evidence validation.
    /// </summary>
    public DbSet<StagingPersonPropertyRelation> StagingPersonPropertyRelations => Set<StagingPersonPropertyRelation>();

    /// <summary>
    /// Staging area for Evidence records from .uhc packages.
    /// </summary>
    public DbSet<StagingEvidence> StagingEvidences => Set<StagingEvidence>();

    /// <summary>
    /// Staging area for Evidence-Relation junction records from .uhc packages.
    /// </summary>
    public DbSet<StagingEvidenceRelation> StagingEvidenceRelations => Set<StagingEvidenceRelation>();

    /// <summary>
    /// Staging area for IdentificationDocument records from .uhc packages.
    /// </summary>
    public DbSet<StagingIdentificationDocument> StagingIdentificationDocuments => Set<StagingIdentificationDocument>();

    /// <summary>
    /// Staging area for Claim records from .uhc packages.
    /// </summary>
    public DbSet<StagingClaim> StagingClaims => Set<StagingClaim>();

    /// <summary>
    /// Staging area for Survey records from .uhc packages.
    /// </summary>
    public DbSet<StagingSurvey> StagingSurveys => Set<StagingSurvey>();

    /// <summary>
    /// LAN Sync sessions (telemetry + auditability)
    /// </summary>
    public DbSet<SyncSession> SyncSessions => Set<SyncSession>();

    /// <summary>
    /// Security Policy
    /// </summary>
    public DbSet<SecurityPolicy> SecurityPolicies => Set<SecurityPolicy>();

    /// <summary>
    /// Landmarks — point features for map reference (mosques, schools, etc.)
    /// Managed via QGIS plugin through the API.
    /// </summary>
    public DbSet<Landmark> Landmarks => Set<Landmark>();

    /// <summary>
    /// Streets — line features for map reference.
    /// Managed via QGIS plugin through the API.
    /// </summary>
    public DbSet<Street> Streets => Set<Street>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // Apply all entity configurations from this assembly
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(ApplicationDbContext).Assembly);

        // Global soft-delete filter for all BaseAuditableEntity subtypes
        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            if (!typeof(BaseAuditableEntity).IsAssignableFrom(entityType.ClrType))
                continue;

            var parameter = Expression.Parameter(entityType.ClrType, "e");
            var property = Expression.Property(parameter, nameof(BaseAuditableEntity.IsDeleted));
            var filter = Expression.Lambda(Expression.Not(property), parameter);

            modelBuilder.Entity(entityType.ClrType).HasQueryFilter(filter);
        }
    }
}

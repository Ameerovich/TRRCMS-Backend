using TRRCMS.Domain.Entities;

namespace TRRCMS.Application.Common.Interfaces
{
    /// <summary>
    /// Repository interface for Person entity
    /// </summary>
    public interface IPersonRepository
    {
        /// <summary>
        /// Get person by ID
        /// </summary>
        Task<Person?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

        /// <summary>
        /// Get all persons
        /// </summary>
        Task<List<Person>> GetAllAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// Get all persons in a household
        /// </summary>
        Task<List<Person>> GetByHouseholdIdAsync(Guid householdId, CancellationToken cancellationToken = default);

        /// <summary>
        /// Everyone recorded in the household: its current members, and those another survey has since
        /// moved to its own household. Use it to show a household; use
        /// <see cref="GetByHouseholdIdAsync"/> to change or delete its members.
        /// </summary>
        Task<List<Person>> GetRecordedInHouseholdAsync(Guid householdId, CancellationToken cancellationToken = default);

        /// <summary>Remember that the person was recorded in the household, before moving them out of it.</summary>
        Task KeepFormerMemberAsync(Guid householdId, Guid personId, CancellationToken cancellationToken = default);

        /// <summary>
        /// Before a merge deletes a person: the households they were recorded in keep showing the
        /// surviving person.
        /// </summary>
        Task MoveHouseholdMembershipsAsync(Person discarded, Person master, CancellationToken cancellationToken = default);

        /// <summary>
        /// True when something other than the given survey refers to the person: a claim, another
        /// survey's contact, or a household recorded by another survey. Relations are not looked at.
        /// </summary>
        Task<bool> IsUsedOutsideSurveyAsync(Guid personId, Guid surveyId, CancellationToken cancellationToken = default);
        /// <summary>
        /// Get non-deleted persons by ids (missing ids are skipped)
        /// </summary>
        Task<List<Person>> GetByIdsAsync(IEnumerable<Guid> ids, CancellationToken cancellationToken = default);
        /// <summary>
        /// Get person by National ID
        /// </summary>
        Task<Person?> GetByNationalIdAsync(string nationalId, CancellationToken cancellationToken = default);

        /// <summary>
        /// Get persons whose National ID was cleared at import-commit time for a Keep-Separate
        /// decision and still await reconciliation (NationalIdClearedByKeepSeparate = true).
        /// Ordered by most-recently-modified first. Returns the page plus the total matching count.
        /// </summary>
        Task<(List<Person> Items, int TotalCount)> GetPendingNationalIdReconciliationAsync(
            int page, int pageSize, CancellationToken cancellationToken = default);

        /// <summary>
        /// Search persons by name (Arabic)
        /// </summary>
        Task<List<Person>> SearchByNameAsync(string? firstName, string? fatherName, string? familyName, CancellationToken cancellationToken = default);

        /// <summary>
        /// Add new person
        /// </summary>
        Task<Person> AddAsync(Person person, CancellationToken cancellationToken = default);

        /// <summary>
        /// Update existing person
        /// </summary>
        Task UpdateAsync(Person person, CancellationToken cancellationToken = default);

        /// <summary>
        /// Check if person exists by ID
        /// </summary>
        Task<bool> ExistsAsync(Guid id, CancellationToken cancellationToken = default);

        /// <summary>
        /// Check if National ID already exists
        /// </summary>
        Task<bool> NationalIdExistsAsync(string nationalId, CancellationToken cancellationToken = default);

        /// <summary>
        /// Save changes to database
        /// </summary>
        Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);


        /// <summary>
        /// Get total count of persons (excluding soft-deleted).
        /// </summary>
        Task<int> GetTotalCountAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// Get count of persons grouped by gender.
        /// </summary>
        Task<Dictionary<Domain.Enums.Gender, int>> GetGenderCountsAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// Get count of persons who have a national ID.
        /// </summary>
        Task<int> GetCountWithNationalIdAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// Get monthly creation counts for time-series trends.
        /// </summary>
        Task<List<(int Year, int Month, int Count)>> GetMonthlyCreationCountsAsync(
            DateTime? from = null, DateTime? to = null,
            CancellationToken cancellationToken = default);
    }
}
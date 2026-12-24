using Microsoft.EntityFrameworkCore;
using TRRCMS.Application.Common.Interfaces;
using TRRCMS.Domain.Entities;

namespace TRRCMS.Infrastructure.Persistence.Repositories
{
    /// <summary>
    /// Repository implementation for Person entity
    /// </summary>
    public class PersonRepository : IPersonRepository
    {
        private readonly ApplicationDbContext _context;

        public PersonRepository(ApplicationDbContext context)
        {
            _context = context;
        }

        public async Task<Person?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
        {
            return await _context.Persons
                .Include(p => p.PropertyRelations)
                .Include(p => p.Household)
                .FirstOrDefaultAsync(p => p.Id == id && !p.IsDeleted, cancellationToken);
        }

        public async Task<List<Person>> GetAllAsync(CancellationToken cancellationToken = default)
        {
            return await _context.Persons
                .Where(p => !p.IsDeleted)
                .OrderBy(p => p.FamilyNameArabic)
                .ThenBy(p => p.FirstNameArabic)
                .ToListAsync(cancellationToken);
        }

        public async Task<Person?> GetByNationalIdAsync(string nationalId, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(nationalId))
                return null;

            return await _context.Persons
                .FirstOrDefaultAsync(p => p.NationalId == nationalId && !p.IsDeleted, cancellationToken);
        }

        public async Task<(List<Person> Items, int TotalCount)> GetPendingNationalIdReconciliationAsync(
            int page, int pageSize, CancellationToken cancellationToken = default)
        {
            if (page < 1) page = 1;
            if (pageSize < 1) pageSize = 20;

            var query = _context.Persons
                .Where(p => !p.IsDeleted && p.NationalIdClearedByKeepSeparate)
                .OrderByDescending(p => p.LastModifiedAtUtc);

            var total = await query.CountAsync(cancellationToken);
            var items = await query
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync(cancellationToken);

            return (items, total);
        }
        public async Task<List<Person>> GetByIdsAsync(IEnumerable<Guid> ids, CancellationToken cancellationToken = default)
        {
            var idList = ids.Distinct().ToList();
            if (idList.Count == 0) return new List<Person>();

            return await _context.Persons
                .Where(p => idList.Contains(p.Id) && !p.IsDeleted)
                .ToListAsync(cancellationToken);
        }

        public async Task<List<Person>> GetByHouseholdIdAsync(Guid householdId, CancellationToken cancellationToken = default)
        {
            return await _context.Persons
                .Where(p => p.HouseholdId == householdId && !p.IsDeleted)
                .OrderBy(p => p.CreatedAtUtc)
                .ToListAsync(cancellationToken);
        }

        public async Task<List<Person>> GetRecordedInHouseholdAsync(Guid householdId, CancellationToken cancellationToken = default)
        {
            return await _context.Persons
                .Where(p => p.HouseholdId == householdId
                    || _context.HouseholdFormerMembers.Any(m => m.HouseholdId == householdId && m.PersonId == p.Id))
                .OrderBy(p => p.CreatedAtUtc)
                .ToListAsync(cancellationToken);
        }

        public async Task KeepFormerMemberAsync(Guid householdId, Guid personId, CancellationToken cancellationToken = default)
        {
            if (!await _context.HouseholdFormerMembers.AnyAsync(
                    m => m.HouseholdId == householdId && m.PersonId == personId, cancellationToken))
                _context.HouseholdFormerMembers.Add(HouseholdFormerMember.Create(householdId, personId));
        }

        public async Task MoveHouseholdMembershipsAsync(Person discarded, Person master, CancellationToken cancellationToken = default)
        {
            var memberships = await _context.HouseholdFormerMembers
                .Where(m => m.PersonId == discarded.Id || m.PersonId == master.Id)
                .ToListAsync(cancellationToken);
            var masterHouseholds = memberships.Where(m => m.PersonId == master.Id).Select(m => m.HouseholdId).ToHashSet();
            if (master.HouseholdId is { } current)
                masterHouseholds.Add(current);

            foreach (var membership in memberships.Where(m => m.PersonId == discarded.Id))
            {
                if (masterHouseholds.Add(membership.HouseholdId))
                    membership.RePointTo(master.Id);
                else
                    _context.HouseholdFormerMembers.Remove(membership);
            }

            if (discarded.HouseholdId is { } household && masterHouseholds.Add(household))
                _context.HouseholdFormerMembers.Add(HouseholdFormerMember.Create(household, master.Id));
        }

        public async Task<bool> IsUsedOutsideSurveyAsync(Guid personId, Guid surveyId, CancellationToken cancellationToken = default)
        {
            return await _context.Claims.AnyAsync(c => c.PrimaryClaimantId == personId, cancellationToken)
                || await _context.Surveys.AnyAsync(s => s.ContactPersonId == personId && s.Id != surveyId, cancellationToken)
                || await (from member in _context.HouseholdFormerMembers
                          join household in _context.Households on member.HouseholdId equals household.Id
                          where member.PersonId == personId && household.SurveyId != surveyId
                          select member).AnyAsync(cancellationToken);
        }

        public async Task<List<Person>> SearchByNameAsync(
            string? firstName,
            string? fatherName,
            string? familyName,
            CancellationToken cancellationToken = default)
        {
            // Guard: no name data means no useful filter — a full-table scan would match everyone
            if (string.IsNullOrWhiteSpace(firstName) &&
                string.IsNullOrWhiteSpace(fatherName) &&
                string.IsNullOrWhiteSpace(familyName))
                return new List<Person>();

            var query = _context.Persons
                .Where(p => !p.IsDeleted);

            if (!string.IsNullOrWhiteSpace(firstName))
            {
                query = query.Where(p => p.FirstNameArabic.Contains(firstName));
            }

            if (!string.IsNullOrWhiteSpace(fatherName))
            {
                query = query.Where(p => p.FatherNameArabic.Contains(fatherName));
            }

            if (!string.IsNullOrWhiteSpace(familyName))
            {
                query = query.Where(p => p.FamilyNameArabic.Contains(familyName));
            }

            return await query
                .OrderBy(p => p.FamilyNameArabic)
                .ThenBy(p => p.FirstNameArabic)
                .ToListAsync(cancellationToken);
        }

        public async Task<Person> AddAsync(Person person, CancellationToken cancellationToken = default)
        {
            await _context.Persons.AddAsync(person, cancellationToken);
            return person;
        }

        public async Task UpdateAsync(Person person, CancellationToken cancellationToken = default)
        {
            _context.Persons.Update(person);
            await Task.CompletedTask;
        }

        public async Task<bool> ExistsAsync(Guid id, CancellationToken cancellationToken = default)
        {
            return await _context.Persons
                .AnyAsync(p => p.Id == id && !p.IsDeleted, cancellationToken);
        }

        public async Task<bool> NationalIdExistsAsync(string nationalId, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(nationalId))
                return false;

            return await _context.Persons
                .AnyAsync(p => p.NationalId == nationalId && !p.IsDeleted, cancellationToken);
        }

        public async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            return await _context.SaveChangesAsync(cancellationToken);
        }

        public async Task<int> GetTotalCountAsync(CancellationToken cancellationToken = default)
        {
            return await _context.Persons.Where(p => !p.IsDeleted).CountAsync(cancellationToken);
        }

        public async Task<Dictionary<Domain.Enums.Gender, int>> GetGenderCountsAsync(CancellationToken cancellationToken = default)
        {
            return await _context.Persons
                .Where(p => !p.IsDeleted && p.Gender.HasValue)
                .GroupBy(p => p.Gender!.Value)
                .Select(g => new { Gender = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.Gender, x => x.Count, cancellationToken);
        }

        public async Task<int> GetCountWithNationalIdAsync(CancellationToken cancellationToken = default)
        {
            return await _context.Persons
                .Where(p => !p.IsDeleted && p.NationalId != null && p.NationalId != "")
                .CountAsync(cancellationToken);
        }

        public async Task<List<(int Year, int Month, int Count)>> GetMonthlyCreationCountsAsync(
            DateTime? from = null, DateTime? to = null,
            CancellationToken cancellationToken = default)
        {
            var query = _context.Persons.Where(p => !p.IsDeleted);
            if (from.HasValue) query = query.Where(p => p.CreatedAtUtc >= from.Value);
            if (to.HasValue) query = query.Where(p => p.CreatedAtUtc <= to.Value);

            var results = await query
                .GroupBy(p => new { p.CreatedAtUtc.Year, p.CreatedAtUtc.Month })
                .Select(g => new { g.Key.Year, g.Key.Month, Count = g.Count() })
                .OrderBy(x => x.Year).ThenBy(x => x.Month)
                .ToListAsync(cancellationToken);

            return results.Select(r => (r.Year, r.Month, r.Count)).ToList();
        }
    }
}
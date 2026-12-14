using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using TRRCMS.Application.Audit.Dtos;
using TRRCMS.Application.Common.Interfaces;
using TRRCMS.Domain.Entities;
using TRRCMS.Domain.Enums;
using TRRCMS.Infrastructure.Persistence;

namespace TRRCMS.Infrastructure.Services;

/// <inheritdoc />
public class AuditValueDisplayService : IAuditValueDisplayService
{
    private static readonly JsonSerializerOptions VocabularyJson = new()
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString
    };

    /// <summary>Fields holding a vocabulary code: the enum it is stored as, and the vocabulary with its labels.</summary>
    private static readonly Dictionary<string, (Type Enum, string Vocabulary)> CodedFields = new()
    {
        ["Building.Status"] = (typeof(BuildingStatus), "building_status"),
        ["PropertyUnit.Status"] = (typeof(PropertyUnitStatus), "property_unit_status"),
        ["BuildingType"] = (typeof(BuildingType), "building_type"),
        ["UnitType"] = (typeof(PropertyUnitType), "property_unit_type"),
        ["Gender"] = (typeof(Gender), "gender"),
        ["Nationality"] = (typeof(Nationality), "nationality"),
        ["RelationshipToHead"] = (typeof(RelationshipToHead), "relationship_to_head"),
        ["OccupancyNature"] = (typeof(OccupancyNature), "occupancy_nature"),
        ["RelationType"] = (typeof(RelationType), "relation_type"),
        ["OccupancyType"] = (typeof(OccupancyType), "occupancy_type"),
        ["TenureContractType"] = (typeof(TenureContractType), "tenure_contract_type"),
        ["ClaimType"] = (typeof(ClaimType), "claim_type"),
        ["ClaimSource"] = (typeof(ClaimSource), "claim_source"),
        ["CaseStatus"] = (typeof(CaseStatus), "case_status"),
        ["EvidenceType"] = (typeof(EvidenceType), "evidence_type"),
        ["DocumentType"] = (typeof(DocumentType), "document_type")
    };

    private readonly ApplicationDbContext _context;

    public AuditValueDisplayService(ApplicationDbContext context)
    {
        _context = context;
    }

    public async Task FillAsync(
        IEnumerable<(string? EntityType, AuditChangeDto Change)> changes, CancellationToken cancellationToken = default)
    {
        var all = changes.ToList();

        var coded = all
            .Select(c => (c.Change, Coded: FindCodedField(c.EntityType, c.Change.Field)))
            .Where(c => c.Coded.HasValue)
            .Select(c => (c.Change, c.Coded!.Value.Enum, c.Coded.Value.Vocabulary))
            .ToList();
        var labels = await LoadLabelsAsync(coded.Select(c => c.Vocabulary).Distinct().ToList(), cancellationToken);
        foreach (var (change, enumType, vocabulary) in coded)
        {
            change.OldDisplay = Label(change.OldValue, enumType, labels.GetValueOrDefault(vocabulary));
            change.NewDisplay = Label(change.NewValue, enumType, labels.GetValueOrDefault(vocabulary));
        }

        foreach (var group in all.Select(c => c.Change).GroupBy(c => ReferencedRecord(c.Field)).Where(g => g.Key is not null))
        {
            var ids = group.SelectMany(c => new[] { AsId(c.OldValue), AsId(c.NewValue) })
                .Where(id => id.HasValue).Select(id => id!.Value).Distinct().ToList();
            if (ids.Count == 0)
                continue;

            var names = await LoadNamesAsync(group.Key!, ids, cancellationToken);
            foreach (var change in group)
            {
                change.OldDisplay = AsId(change.OldValue) is { } oldId ? names.GetValueOrDefault(oldId) : null;
                change.NewDisplay = AsId(change.NewValue) is { } newId ? names.GetValueOrDefault(newId) : null;
            }
        }
    }

    private static (Type Enum, string Vocabulary)? FindCodedField(string? entityType, string field) =>
        CodedFields.TryGetValue($"{entityType}.{field}", out var specific) ? specific
        : CodedFields.TryGetValue(field, out var common) ? common
        : null;

    /// <summary>Older entries store some codes as numbers and others by enum name; both are understood.</summary>
    private static string? Label(object? value, Type enumType, Dictionary<int, string>? vocabulary)
    {
        if (value is null || !Enum.TryParse(enumType, value.ToString(), ignoreCase: true, out var parsed))
            return null;

        if (vocabulary is not null && vocabulary.TryGetValue(Convert.ToInt32(parsed), out var label))
            return label;

        var name = Enum.GetName(enumType, parsed!);
        return name is null ? null : enumType.GetField(name)!.GetCustomAttribute<ArabicLabelAttribute>()?.Label;
    }

    private async Task<Dictionary<string, Dictionary<int, string>>> LoadLabelsAsync(
        List<string> vocabularies, CancellationToken cancellationToken)
    {
        if (vocabularies.Count == 0)
            return new();

        var rows = await _context.Vocabularies.AsNoTracking()
            .Where(v => v.IsCurrentVersion && vocabularies.Contains(v.VocabularyName))
            .Select(v => new { v.VocabularyName, v.ValuesJson })
            .ToListAsync(cancellationToken);

        return rows
            .GroupBy(r => r.VocabularyName)
            .ToDictionary(g => g.Key, g => ParseLabels(g.First().ValuesJson));
    }

    private static Dictionary<int, string> ParseLabels(string valuesJson)
    {
        try
        {
            return (JsonSerializer.Deserialize<List<VocabularyValue>>(valuesJson, VocabularyJson) ?? new())
                .Where(v => !string.IsNullOrWhiteSpace(v.LabelAr))
                .GroupBy(v => v.Code)
                .ToDictionary(g => g.Key, g => g.First().LabelAr!);
        }
        catch (JsonException)
        {
            return new(); // Unreadable vocabulary: the labels built into the enums still apply.
        }
    }

    private sealed record VocabularyValue(int Code, string? LabelAr);

    private static string? ReferencedRecord(string field) => field switch
    {
        // On a building this field is its 17-digit code, which AsId rejects and leaves as it is.
        "BuildingId" => nameof(Building),
        "PropertyUnitId" => nameof(PropertyUnit),
        "PersonId" or "PrimaryClaimantId" => nameof(Person),
        "ClaimId" => nameof(Claim),
        "CaseId" => nameof(Case),
        "SurveyId" or "OriginatingSurveyId" => nameof(Survey),
        "EvidenceId" or "PreviousVersionId" => nameof(Evidence),
        _ => null
    };

    private static Guid? AsId(object? value) => value is string text && Guid.TryParse(text, out var id) ? id : null;

    /// <summary>Deleted records are included: they are exactly the ones a history mentions.</summary>
    private async Task<Dictionary<Guid, string?>> LoadNamesAsync(
        string record, List<Guid> ids, CancellationToken cancellationToken)
    {
        if (record == nameof(Person))
        {
            var persons = await _context.Persons.IgnoreQueryFilters().AsNoTracking()
                .Where(p => ids.Contains(p.Id)).ToListAsync(cancellationToken);
            return persons.ToDictionary(p => p.Id, p => (string?)p.GetFullNameArabic());
        }

        var names = record switch
        {
            nameof(Building) => _context.Buildings.IgnoreQueryFilters().Where(b => ids.Contains(b.Id))
                .Select(b => new { b.Id, Name = b.BuildingId }),
            nameof(PropertyUnit) => _context.PropertyUnits.IgnoreQueryFilters().Where(u => ids.Contains(u.Id))
                .Select(u => new { u.Id, Name = u.UnitIdentifier }),
            nameof(Claim) => _context.Claims.IgnoreQueryFilters().Where(c => ids.Contains(c.Id))
                .Select(c => new { c.Id, Name = c.ClaimNumber }),
            nameof(Case) => _context.Cases.IgnoreQueryFilters().Where(c => ids.Contains(c.Id))
                .Select(c => new { c.Id, Name = c.CaseNumber }),
            nameof(Survey) => _context.Surveys.IgnoreQueryFilters().Where(s => ids.Contains(s.Id))
                .Select(s => new { s.Id, Name = s.ReferenceCode }),
            nameof(Evidence) => _context.Evidences.IgnoreQueryFilters().Where(e => ids.Contains(e.Id))
                .Select(e => new { e.Id, Name = e.OriginalFileName }),
            _ => throw new ArgumentOutOfRangeException(nameof(record), record, null)
        };

        return await names.ToDictionaryAsync(n => n.Id, n => (string?)n.Name, cancellationToken);
    }
}

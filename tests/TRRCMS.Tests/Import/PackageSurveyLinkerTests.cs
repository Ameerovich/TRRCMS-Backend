using TRRCMS.Domain.Entities.Staging;
using TRRCMS.Domain.Enums;
using TRRCMS.Infrastructure.Services;
using Xunit;

namespace TRRCMS.Tests.Import;

public class PackageSurveyLinkerTests
{
    private static readonly Guid Package = Guid.NewGuid(), Unit = Guid.NewGuid(), Claimant = Guid.NewGuid();

    private static StagingSurvey Survey(Guid id, SurveyStatus status, int day, Guid? contact = null, Guid? unit = null) =>
        StagingSurvey.Create(Package, id, Guid.NewGuid(), new DateTime(2026, 12, day, 0, 0, 0, DateTimeKind.Utc),
            originalPropertyUnitId: unit ?? Unit, originalContactPersonId: contact, status: status);

    private static StagingClaim Claim(Guid? survey) =>
        StagingClaim.Create(Package, Guid.NewGuid(), Unit, ClaimType.OwnershipClaim, ClaimSource.FieldCollection,
            originalPrimaryClaimantId: Claimant, originalOriginatingSurveyId: survey);

    private readonly Guid _obstructed = Guid.NewGuid(), _completed = Guid.NewGuid();

    private Guid? Find(Guid? stated, StagingSurvey[] surveys, params StagingClaim[] claims) =>
        new PackageSurveyLinker(surveys, claims).FindSurvey(stated, Unit, new[] { Claimant });

    [Fact]
    public void Survey_named_by_the_package_wins()
    {
        var surveys = new[] { Survey(_obstructed, SurveyStatus.Obstructed, 1), Survey(_completed, SurveyStatus.Finalized, 2) };
        Assert.Equal(_obstructed, Find(_obstructed, surveys, Claim(_completed)));
    }

    [Fact]
    public void Id_that_is_not_a_survey_is_ignored()
    {
        // App 1.0.19 writes the relation id here
        Assert.Equal(_completed, Find(Guid.NewGuid(), new[] { Survey(_completed, SurveyStatus.Finalized, 2) }, Claim(Guid.NewGuid())));
    }

    [Fact]
    public void Claimant_is_never_given_to_the_obstructed_visit_even_when_it_is_the_latest()
    {
        var surveys = new[] { Survey(_completed, SurveyStatus.Finalized, 1), Survey(_obstructed, SurveyStatus.Obstructed, 5) };
        Assert.Equal(_completed, Find(null, surveys));
    }

    [Fact]
    public void Between_two_completed_surveys_the_claim_then_the_contact_person_decides()
    {
        var other = Guid.NewGuid();
        var surveys = new[] { Survey(_completed, SurveyStatus.Finalized, 1, contact: Claimant), Survey(other, SurveyStatus.Finalized, 5) };
        Assert.Equal(_completed, Find(null, surveys));
        Assert.Equal(other, Find(null, surveys, Claim(other)));
    }

    [Fact]
    public void No_survey_on_the_unit_gives_none()
    {
        Assert.Null(Find(null, new[] { Survey(_completed, SurveyStatus.Finalized, 1, unit: Guid.NewGuid()) }));
    }
}

using HyFib.HealthCare360.Modules.Clinical.Features.Prescriptions;
using HyFib.HealthCare360.Modules.Clinical.Services;
using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.Clinical.Tests;

/// <summary>
/// The prescriber's registration check as the safety service asks HR (<see cref="IRegistrationStanding"/>): the doctor, the
/// medical council and India's date, not UTC's; and the clinical reason that takes a signature past the block counts
/// trimmed. The service's reading of the database runs end to end (LapsedRegistrationTests).
/// </summary>
public sealed class PrescriberRegistrationWiringTests
{
    private static readonly LapsedRegistration Lapsed = new("Tamil Nadu Medical Council", "54321", new DateOnly(2026, 10, 15));

    private sealed class Standing(LapsedRegistration? answer) : IRegistrationStanding
    {
        public List<(Guid Practitioner, ProfessionalCouncil Council, DateOnly Day)> Asked { get; } = [];

        public Task<LapsedRegistration?> LapsedOnAsync(Guid practitionerId, ProfessionalCouncil council, DateOnly day, CancellationToken cancellationToken)
        {
            Asked.Add((practitionerId, council, day));
            return Task.FromResult(answer);
        }
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static PrescriptionSafetyService Service(IRegistrationStanding standing, DateTimeOffset now) =>
        new(ClinicalModelTests.CreateContext(), new Clock(now), [], standing);

    [Fact]
    public async Task The_prescribers_registration_is_judged_on_the_date_in_India_not_the_date_in_UTC()
    {
        // 19:00 UTC on 20 November is 00:30 IST on 21 November.
        var standing = new Standing(Lapsed);
        var doctor = Guid.CreateVersion7();

        var lapsed = await Service(standing, new DateTimeOffset(2026, 11, 20, 19, 0, 0, TimeSpan.Zero)).LapsedPrescriberAsync(doctor, CancellationToken.None);

        lapsed.ShouldBe(Lapsed);
        standing.Asked.ShouldBe([(doctor, ProfessionalCouncil.Medical, new DateOnly(2026, 11, 21))]);
    }

    [Fact]
    public async Task Just_before_midnight_in_India_it_is_still_the_same_day()
    {
        var standing = new Standing(null);

        var lapsed = await Service(standing, new DateTimeOffset(2026, 11, 21, 18, 29, 0, TimeSpan.Zero)).LapsedPrescriberAsync(Guid.CreateVersion7(), CancellationToken.None);

        lapsed.ShouldBeNull();
        standing.Asked.ShouldHaveSingleItem().Day.ShouldBe(new DateOnly(2026, 11, 21));
    }

    [Theory]
    [InlineData("         x", false)]
    [InlineData("  too short ", false)]
    [InlineData("          ", false)]
    [InlineData("Tolerated for years; no alternative", true)]
    [InlineData("  Tolerated for years; no alternative  ", true)]
    public void A_clinical_reason_counts_trimmed(string reason, bool enough) => OverrideReasons.IsEnough(reason).ShouldBe(enough);

    [Fact]
    public void The_sign_and_refill_requests_refuse_a_reason_padded_with_spaces()
    {
        var sign = new SignPrescriptionRequestValidator();
        var refill = new RefillPrescriptionRequestValidator();

        sign.Validate(new SignPrescriptionRequest("         x", false, false, 1)).Errors.ShouldContain(e => e.PropertyName == "OverrideReason");
        refill.Validate(new RefillPrescriptionRequest("         x", false, false)).Errors.ShouldContain(e => e.PropertyName == "OverrideReason");
        sign.Validate(new SignPrescriptionRequest("  Registration receipt seen; renewal pending  ", false, false, 1)).IsValid.ShouldBeTrue();
        refill.Validate(new RefillPrescriptionRequest("  Registration receipt seen; renewal pending  ", false, false)).IsValid.ShouldBeTrue();
        sign.Validate(new SignPrescriptionRequest(null, false, false, 1)).IsValid.ShouldBeTrue();
        refill.Validate(new RefillPrescriptionRequest(null, false, false)).IsValid.ShouldBeTrue();
    }
}

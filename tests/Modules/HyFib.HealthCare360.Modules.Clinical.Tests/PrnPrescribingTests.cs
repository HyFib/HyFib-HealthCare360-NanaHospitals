using HyFib.HealthCare360.Tests;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Domain.Safety;
using HyFib.HealthCare360.Modules.Clinical.Features.Prescriptions;
using HyFib.HealthCare360.Modules.Clinical.Services;

namespace HyFib.HealthCare360.Modules.Clinical.Tests;

/// <summary>
/// A medicine prescribed only when required (SOS) says the least time between its doses, and may say the most doses in 24
/// hours (MAR-1, review of 2 December 2026). An in-patient prescription is not signed without the least time, for the ward
/// gives the next dose no sooner; an out-patient takes it at home as the printed directions say. The dose check and the
/// quantity count the medicine at the most it may be given in 24 hours.
/// </summary>
public sealed class PrnPrescribingTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 6, 30, 0, TimeSpan.Zero);

    private static readonly PrescriptionSignature Signature = new(Guid.CreateVersion7(), "Zk3_9aB-qR7tLm2xWv5cAbCd", null, "[]", false);

    [Theory]
    [InlineData(4, 6)]
    [InlineData(5, 5)]
    [InlineData(7, 4)]
    [InlineData(0.5, 48)]
    public void A_least_time_between_doses_allows_so_many_in_24_hours(double hours, int doses) =>
        DoseCalculator.MostDosesIn24Hours(ExactDecimal.From(hours)).ShouldBe(doses);

    [Fact]
    public void A_medicine_given_when_required_counts_at_the_most_it_may_be_given_in_24_hours()
    {
        DoseCalculator.DosesPerDay(DoseFrequency.SOS, null, null, 6m).ShouldBe(4m);
        DoseCalculator.DosesPerDay(DoseFrequency.SOS, null, 3m, 6m).ShouldBe(3m, "the stated most is fewer");
        DoseCalculator.DosesPerDay(DoseFrequency.SOS, null, 6m, 6m).ShouldBe(4m, "six-hourly allows no more than four");
        DoseCalculator.DosesPerDay(DoseFrequency.Custom, "PRN", null, 8m).ShouldBe(3m);
        DoseCalculator.DosesPerDay(DoseFrequency.SOS, null, null).ShouldBeNull();
        DoseCalculator.DosesPerDay(DoseFrequency.BD, null, null, 6m).ShouldBe(2m, "a scheduled medicine has no least time");
    }

    [Theory]
    [InlineData(DoseFrequency.SOS, null, true)]
    [InlineData(DoseFrequency.Custom, "PRN", true)]
    [InlineData(DoseFrequency.Custom, "as needed", true)]
    [InlineData(DoseFrequency.Custom, "As directed", false)]
    [InlineData(DoseFrequency.Custom, "1-0-1", false)]
    [InlineData(DoseFrequency.STAT, null, false)]
    public void Which_medicines_are_given_when_required(DoseFrequency frequency, string? custom, bool whenRequired) =>
        DoseCalculator.IsWhenRequired(frequency, custom).ShouldBe(whenRequired);

    [Fact]
    public void The_quantity_of_a_medicine_given_when_required_is_counted_from_its_least_time()
    {
        var item = PrescriptionService.ToItem(Paracetamol(minIntervalHours: 6m));

        item.MinIntervalHours.ShouldBe(6m);
        item.DosesPerDay.ShouldBe(4m);
        item.Quantity.ShouldBe(12m, "1 tablet, at most 4 a day, for 3 days");
    }

    [Theory]
    [InlineData(DoseFrequency.Weekly, 28, 4)]
    [InlineData(DoseFrequency.Weekly, 14, 2)]
    [InlineData(DoseFrequency.BD, 5, 10)]
    public void Any_other_medicine_is_counted_as_before(DoseFrequency frequency, int days, int quantity) =>
        PrescriptionService.ToItem(Paracetamol(minIntervalHours: null) with { Frequency = frequency, DurationDays = days }).Quantity.ShouldBe(quantity);

    [Fact]
    public void A_least_time_on_a_scheduled_medicine_is_not_kept() =>
        PrescriptionService.ToItem(Paracetamol(minIntervalHours: 6m) with { Frequency = DoseFrequency.TDS }).MinIntervalHours.ShouldBeNull();

    [Fact]
    public void The_line_is_checked_for_its_limits()
    {
        var validator = new PrescriptionItemRequestValidator();

        validator.Validate(Paracetamol(minIntervalHours: 6m)).IsValid.ShouldBeTrue();
        validator.Validate(Paracetamol(minIntervalHours: 0.25m)).Errors.ShouldContain(e => e.PropertyName == "MinIntervalHours");
        validator.Validate(Paracetamol(minIntervalHours: 6m) with { Frequency = DoseFrequency.BD }).Errors
            .ShouldContain(e => e.PropertyName == "MinIntervalHours", "only a medicine given when required has a least time");
        validator.Validate(Paracetamol(minIntervalHours: 6m) with { DosesPerDay = 2.5m }).Errors
            .ShouldContain(e => e.PropertyName == "DosesPerDay", "the most doses in 24 hours is a whole number");
        validator.Validate(Paracetamol(minIntervalHours: null, quantity: 10m) with { Frequency = DoseFrequency.Custom, CustomFrequency = "SOS 6 hourly" }).Errors
            .ShouldContain(e => e.PropertyName == "CustomFrequency", "a medicine given when required is written as SOS, with its limits");
        validator.Validate(Paracetamol(minIntervalHours: null, quantity: 10m) with { Frequency = DoseFrequency.Custom, CustomFrequency = "1-0-1" })
            .IsValid.ShouldBeTrue();
    }

    [Theory]
    [InlineData("SOS 6 hourly", true)]
    [InlineData("Q6H PRN", true)]
    [InlineData("PRN for pain", true)]
    [InlineData("when required", true)]
    [InlineData("s.o.s.", true)]
    [InlineData("as reqd", true)]
    [InlineData("As req.", true)]
    [InlineData("whenever needed", true)]
    [InlineData("if necessary", true)]
    [InlineData("As necessary", true)]
    [InlineData("need-based", true)]
    [InlineData("On demand", true)]
    [InlineData("आवश्यकता होने पर", true)]
    [InlineData("जरूरत पड़ने पर", true)]
    [InlineData("ज़रूरत हो तो", true)]
    [InlineData("தேவைப்படும்போது மட்டும்", true)]
    [InlineData("தேவைப்பட்டால்", true)]
    [InlineData("1-0-1", false)]
    [InlineData("8 hourly", false)]
    [InlineData("As directed", false)]
    [InlineData("for 5 doses", false)]
    [InlineData("Alternate days", false)]
    [InlineData("as requested by surgeon", false)]
    [InlineData("As required", true)]
    [InlineData("दिन में दो बार", false)]
    [InlineData("நாளொன்றுக்கு இரண்டு முறை", false)]
    public void Free_text_that_names_a_medicine_given_when_required_is_found(string text, bool mentions) =>
        DoseCalculator.MentionsWhenRequired(text).ShouldBe(mentions);

    [Fact]
    public void A_hindi_letter_with_a_dot_reads_alike_typed_as_one_character_or_as_two() =>
        DoseCalculator.MentionsWhenRequired("ज़रूरत होने पर").ShouldBeTrue("ज़ typed as one character");

    [Fact]
    public void An_inpatient_line_given_when_required_only_in_words_is_not_signed()
    {
        var worded = PrescriptionService.ToItem(Paracetamol(minIntervalHours: null, quantity: 10m) with { Frequency = DoseFrequency.Custom, CustomFrequency = "Q6H PRN" });

        var refused = Draft(inpatient: true, worded).Sign(Signature, Now);

        refused.Error!.Code.ShouldBe(Prescription.PrnFreeTextCode);
        refused.Error.Message.ShouldContain("Paracetamol 650 mg Tablet");
        refused.Error.Message.ShouldContain("\"Q6H PRN\"");
    }

    [Fact]
    public void An_outpatient_line_in_words_is_signed_as_the_directions_say() =>
        Draft(inpatient: false, PrescriptionService.ToItem(Paracetamol(minIntervalHours: null, quantity: 10m) with
        {
            Frequency = DoseFrequency.Custom,
            CustomFrequency = "Q6H PRN",
        })).Sign(Signature, Now).IsSuccess.ShouldBeTrue();

    [Fact]
    public void An_inpatient_prescription_is_not_signed_with_a_medicine_given_when_required_that_has_no_least_time()
    {
        var refused = Draft(inpatient: true, PrescriptionService.ToItem(Paracetamol(minIntervalHours: null, quantity: 10m))).Sign(Signature, Now);

        refused.Error!.Code.ShouldBe("prescription.prn_interval_missing");
        refused.Error.Message.ShouldContain("Paracetamol 650 mg Tablet");
    }

    [Fact]
    public void An_inpatient_prescription_with_the_least_time_is_signed() =>
        Draft(inpatient: true, PrescriptionService.ToItem(Paracetamol(minIntervalHours: 6m))).Sign(Signature, Now).IsSuccess.ShouldBeTrue();

    [Fact]
    public void An_outpatient_prescription_takes_it_as_the_directions_say() =>
        Draft(inpatient: false, PrescriptionService.ToItem(Paracetamol(minIntervalHours: null, quantity: 10m))).Sign(Signature, Now).IsSuccess.ShouldBeTrue();

    [Fact]
    public void An_inpatient_prescription_as_directed_is_not_signed_without_a_limit()
    {
        var refused = Draft(inpatient: true, AsDirected(minIntervalHours: null, dosesPerDay: null)).Sign(Signature, Now);

        refused.Error!.Code.ShouldBe("prescription.as_directed_limits_missing");
        refused.Error.Message.ShouldContain("Paracetamol 650 mg Tablet");
    }

    [Theory]
    [InlineData(6, null)]
    [InlineData(null, 3)]
    [InlineData(6, 3)]
    public void An_inpatient_prescription_as_directed_with_a_limit_is_signed(int? hours, int? most) =>
        Draft(inpatient: true, AsDirected(hours, most)).Sign(Signature, Now).IsSuccess.ShouldBeTrue();

    [Fact]
    public void An_outpatient_prescription_as_directed_is_signed_as_before() =>
        Draft(inpatient: false, AsDirected(minIntervalHours: null, dosesPerDay: null)).Sign(Signature, Now).IsSuccess.ShouldBeTrue();

    [Fact]
    public void A_medicine_as_directed_is_counted_at_the_most_its_limits_allow()
    {
        DoseCalculator.IsAsDirected(DoseFrequency.Custom, "As directed").ShouldBeTrue();
        DoseCalculator.IsAsDirected(DoseFrequency.Custom, " as-directed ").ShouldBeTrue();
        DoseCalculator.IsAsDirected(DoseFrequency.SOS, "As directed").ShouldBeFalse();
        DoseCalculator.IsAsDirected(DoseFrequency.Custom, "1-0-1").ShouldBeFalse();
        DoseCalculator.DosesPerDay(DoseFrequency.Custom, "As directed", null, 6m).ShouldBe(4m);
        DoseCalculator.DosesPerDay(DoseFrequency.Custom, "As directed", 3m, 6m).ShouldBe(3m);
        DoseCalculator.DosesPerDay(DoseFrequency.Custom, "As directed", null).ShouldBeNull();
    }

    private static PrescriptionItem AsDirected(int? minIntervalHours, int? dosesPerDay) => PrescriptionService.ToItem(Paracetamol(minIntervalHours, quantity: 10m) with
    {
        Frequency = DoseFrequency.Custom,
        CustomFrequency = "As directed",
        DosesPerDay = dosesPerDay,
    });

    /// <summary>Tab. Paracetamol 650 mg, 1 tablet when required for fever, for 3 days.</summary>
    private static PrescriptionItemRequest Paracetamol(decimal? minIntervalHours, decimal? quantity = null) => new(
        null, "Paracetamol 650 mg Tablet", "Paracetamol", "650 mg", "Tablet", "Oral", "1 tab", DoseFrequency.SOS, CustomFrequency: null,
        DosesPerDay: null, DurationDays: 3, quantity, "For fever above 100 °F", IsControlledDrug: false, ControlledSchedule: null, minIntervalHours);

    private static Prescription Draft(bool inpatient, PrescriptionItem item)
    {
        var prescription = new Prescription
        {
            Id = Guid.CreateVersion7(),
            FacilityId = Guid.CreateVersion7(),
            PrescriptionNumber = "NHRX260000456",
            PatientId = Guid.CreateVersion7(),
            PractitionerId = Guid.CreateVersion7(),
            IsInpatient = inpatient,
            AdmissionId = inpatient ? Guid.CreateVersion7() : null,
        };
        prescription.ReplaceItems([item]).IsSuccess.ShouldBeTrue();
        return prescription;
    }
}

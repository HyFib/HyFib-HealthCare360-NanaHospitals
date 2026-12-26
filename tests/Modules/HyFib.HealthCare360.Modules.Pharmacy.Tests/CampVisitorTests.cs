using FluentValidation.TestHelper;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.Vitals;
using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Camps;

namespace HyFib.HealthCare360.Modules.Pharmacy.Tests;

/// <summary>The people seen at a medical camp: what is kept of each, the chart's limits and ranges, and how they are counted.</summary>
public sealed class CampVisitorTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);

    private static MedicalCamp Camp() =>
        MedicalCamp.Plan("NHMC260001", "Free eye camp", new DateOnly(2026, 12, 21), "Andipatti panchayat hall", null, null, Guid.NewGuid(), null, null);

    private static SaveCampVisitorRequest Request(
        string name = "Selvi M.", int? years = 38, int? months = null, string? phone = "98000 02290", bool noPhone = false, decimal? temperature = null,
        TemperatureUnit unit = TemperatureUnit.Fahrenheit, int? pulse = null, int? systolic = null, int? diastolic = null, decimal? height = null,
        decimal? weight = null) =>
        new(name, years, months, phone, noPhone, temperature, unit, pulse, null, systolic, diastolic, null, height, weight, null, GlucoseTiming.Random);

    private static CampVisitor Recorded(MedicalCamp camp, SaveCampVisitorRequest request) => CampVisitor.Record(camp, 1, request.ToDetails()).Value;

    private static TestValidationResult<SaveCampVisitorRequest> Validate(SaveCampVisitorRequest request) =>
        new SaveCampVisitorRequestValidator(TimeProvider.System).TestValidate(request);

    [Fact]
    public void A_person_is_kept_with_name_age_phone_and_vital_signs()
    {
        var camp = Camp();
        var visitor = Recorded(camp, Request(" Selvi M. ", temperature: 98.6m, pulse: 76, systolic: 118, diastolic: 76, height: 160m, weight: 64m));

        visitor.CampId.ShouldBe(camp.Id);
        (visitor.SerialNumber, visitor.Name, visitor.AgeYears, visitor.Phone).ShouldBe((1, "Selvi M.", 38, "+919800002290"));
        visitor.TemperatureCelsius.ShouldBe(37.0m);
        visitor.Bmi.ShouldBe(25.0m);
        visitor.HasVitals.ShouldBeTrue();
    }

    [Fact]
    public void A_person_with_no_phone_is_kept_without_one_and_vital_signs_can_wait()
    {
        var request = Request(phone: "98000 02290", noPhone: true);

        Validate(request).ShouldNotHaveAnyValidationErrors();
        var visitor = Recorded(Camp(), request);
        visitor.Phone.ShouldBeNull();
        visitor.HasVitals.ShouldBeFalse();
        visitor.Flags(new DateOnly(2026, 12, 21)).ShouldBeEmpty();
    }

    [Fact]
    public void Name_age_and_phone_are_all_asked_for()
    {
        var result = Validate(Request(name: " ", years: null, phone: null));

        result.ShouldHaveValidationErrorFor(x => x.Name);
        result.ShouldHaveValidationErrorFor(x => x.AgeYears);
        result.ShouldHaveValidationErrorFor(x => x.Phone);
        Validate(Request(phone: "12")).ShouldHaveValidationErrorFor(x => x.Phone);
        Validate(Request(years: 131)).ShouldHaveValidationErrorFor(x => x.AgeYears);
        Validate(Request(years: 0, months: 12)).ShouldHaveValidationErrorFor(x => x.AgeMonths);
    }

    [Fact]
    public void An_alternate_number_is_optional_and_another_number()
    {
        var visitor = Recorded(Camp(), Request() with { AlternatePhone = "+91 98000-06620" });
        visitor.AlternatePhone.ShouldBe("+919800006620");
        Recorded(Camp(), Request() with { AlternatePhone = " " }).AlternatePhone.ShouldBeNull();

        Validate(Request() with { AlternatePhone = "98000 06620" }).ShouldNotHaveAnyValidationErrors();
        Validate(Request() with { AlternatePhone = "+91 9800002290" }).ShouldHaveValidationErrorFor(x => x.AlternatePhone);
        Validate(Request() with { AlternatePhone = "12" }).ShouldHaveValidationErrorFor(x => x.AlternatePhone);

        // One with no phone of their own can still be found by a relative's.
        Validate(Request(phone: null, noPhone: true) with { AlternatePhone = "98000 02290" }).ShouldNotHaveAnyValidationErrors();
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("2345 6789 0124", true)]
    [InlineData("2345-6789-0124", true)]
    [InlineData("2345 6789 0123", false)] // Wrong check digit.
    [InlineData("2345 6789 01", false)]
    [InlineData("1234567890123456", false)] // A Virtual ID stands for no number of the person's to be found by.
    [InlineData("two three four", false)]
    public void An_Aadhaar_number_is_never_required_and_is_refused_when_mistyped(string? number, bool valid)
    {
        var result = Validate(Request() with { AadhaarNumber = number, AadhaarConsent = true });

        result.IsValid.ShouldBe(valid);
        if (!valid)
        {
            result.ShouldHaveValidationErrorFor(x => x.AadhaarNumber).ShouldAllBe(e => !e.ErrorMessage.Contains(number!, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void An_Aadhaar_number_is_taken_only_with_the_tick_that_the_person_agreed()
    {
        var typed = Request() with { AadhaarNumber = "2345 6789 0124" };

        Validate(typed).ShouldHaveValidationErrorFor(x => x.AadhaarConsent);
        Validate(typed with { AadhaarConsent = true }).ShouldNotHaveAnyValidationErrors();
        Validate(typed with { RemoveAadhaar = true }).ShouldNotHaveAnyValidationErrors();
        Validate(Request()).ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void A_record_is_kept_until_the_period_after_the_camp_day() =>
        CampVisitor.KeepUntil(new DateOnly(2028, 2, 29), 5).ShouldBe(new DateOnly(2033, 2, 28));

    [Theory]
    [InlineData(19)]
    [InlineData(20)]
    [InlineData(300)]
    [InlineData(301)]
    public void A_camp_takes_exactly_the_vital_signs_the_chart_does(int pulse)
    {
        var chart = new RecordVitalsRequestValidator(TimeProvider.System).Validate(new RecordVitalsRequest(
            null, null, null, TemperatureUnit.Celsius, pulse, null, null, null, null, false, null, null, null, null, GlucoseTiming.Random, null, null));

        Validate(Request(pulse: pulse)).IsValid.ShouldBe(chart.IsValid);
    }

    [Fact]
    public void Vital_signs_that_cannot_be_right_are_refused_by_field()
    {
        Validate(Request(systolic: 80, diastolic: 120)).ShouldHaveValidationErrorFor(x => x.DiastolicBp);
        Validate(Request(temperature: 37m, unit: TemperatureUnit.Fahrenheit)).ShouldHaveValidationErrorFor(x => x.Temperature);
        Validate(Request(temperature: 37m, unit: TemperatureUnit.Celsius)).ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void Vital_signs_are_flagged_for_the_age_on_the_camp_day()
    {
        var day = new DateOnly(2026, 12, 21);

        // A pulse of 130 is usual for a baby of seven months and fast for an adult.
        Recorded(Camp(), Request(years: 0, months: 7, pulse: 130)).Flags(day).ShouldBeEmpty();
        Recorded(Camp(), Request(years: 40, pulse: 130)).Flags(day).ShouldHaveSingleItem().Parameter.ShouldBe("pulse");
        Recorded(Camp(), Request(years: 64, systolic: 192, diastolic: 90)).Flags(day)
            .ShouldContain(f => f.Parameter == "systolicBp" && f.Severity == FlagSeverity.Critical);
    }

    [Fact]
    public void A_closed_camp_takes_nobody_more_but_a_persons_details_can_still_be_corrected()
    {
        var camp = Camp();
        var visitor = Recorded(camp, Request());
        camp.Close(null, 1, null, Now).IsSuccess.ShouldBeTrue();

        CampVisitor.Record(camp, 2, Request().ToDetails()).Error!.Code.ShouldBe("camp.closed");
        visitor.MarkEnteredInError(camp, "Twice").Error!.Code.ShouldBe("camp.closed");
        visitor.Correct(Request("Selvi Murugan").ToDetails()).IsSuccess.ShouldBeTrue();
        visitor.Name.ShouldBe("Selvi Murugan");
    }

    [Fact]
    public void One_entered_in_error_keeps_its_row_and_reason_and_is_not_edited()
    {
        var camp = Camp();
        var visitor = Recorded(camp, Request());

        visitor.MarkEnteredInError(camp, " Entered twice ").IsSuccess.ShouldBeTrue();

        (visitor.IsEnteredInError, visitor.EnteredInErrorReason, visitor.Name).ShouldBe((true, "Entered twice", "Selvi M."));
        visitor.Correct(Request("Someone else").ToDetails()).Error!.Code.ShouldBe("camp_visitor.voided");
        visitor.MarkEnteredInError(camp, "Again").Error!.Code.ShouldBe("camp_visitor.voided");
    }

    [Theory]
    [InlineData(null, 0, null)] // Neither counted nor recorded.
    [InlineData(412, 0, 412)] // A camp from before people were recorded keeps its count.
    [InlineData(null, 37, 37)]
    [InlineData(30, 37, 37)]
    [InlineData(50, 37, 50)] // Some were seen without being recorded.
    public void The_people_seen_are_the_count_or_those_recorded_when_they_are_more(int? counted, int recorded, int? seen)
    {
        MedicalCamp.CountSeen(counted, recorded).ShouldBe(seen);
    }

    [Fact]
    public void A_camp_closes_with_no_fewer_people_than_were_recorded()
    {
        var camp = Camp();

        camp.Close(36, 37, null, Now).IsFailure.ShouldBeTrue();
        camp.Status.ShouldBe(MedicalCampStatus.Open);

        camp.Close(null, 37, null, Now).IsSuccess.ShouldBeTrue();
        camp.PeopleSeen.ShouldBe(37);
    }

    [Fact]
    public void A_camp_with_people_recorded_took_place_and_is_not_cancelled()
    {
        var camp = Camp();

        camp.Cancel("Rain", 0m, 2, null, Now).Error!.Code.ShouldBe("camp.has_visitors");
        camp.Status.ShouldBe(MedicalCampStatus.Open);
    }
}

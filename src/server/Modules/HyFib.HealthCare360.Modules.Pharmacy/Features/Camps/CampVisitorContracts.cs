using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.Vitals;
using HyFib.HealthCare360.Modules.Pharmacy.Domain;

namespace HyFib.HealthCare360.Modules.Pharmacy.Features.Camps;

/// <param name="AgeMonths">Months beyond the years, for a small child.</param>
/// <param name="NoPhone">The person has no phone; otherwise the number is required.</param>
/// <param name="ConfirmedNotRepeated">Someone of the same name and phone number is already recorded at the camp, and this is another person.</param>
public sealed record SaveCampVisitorRequest(
    string Name,
    int? AgeYears,
    int? AgeMonths,
    string? Phone,
    bool NoPhone,
    decimal? Temperature,
    TemperatureUnit TemperatureUnit,
    int? Pulse,
    int? RespiratoryRate,
    int? SystolicBp,
    int? DiastolicBp,
    int? SpO2,
    decimal? HeightCm,
    decimal? WeightKg,
    decimal? BloodGlucose,
    GlucoseTiming GlucoseTiming,
    bool ConfirmedNotRepeated = false,
    uint? Version = null)
{
    internal CampVisitorDetails ToDetails() => new(
        Name, AgeYears ?? 0, AgeMonths, NoPhone ? null : SharedKernel.Phone.Normalize(Phone), Temperature, TemperatureUnit, Pulse, RespiratoryRate,
        SystolicBp, DiastolicBp, SpO2, HeightCm, WeightKg, BloodGlucose, GlucoseTiming);

    /// <summary>The vital signs as the chart would be sent them, for its limits; null when none was taken.</summary>
    internal RecordVitalsRequest? ToVitals() =>
        Temperature is null && Pulse is null && RespiratoryRate is null && SystolicBp is null && DiastolicBp is null && SpO2 is null && HeightCm is null
        && WeightKg is null && BloodGlucose is null
            ? null
            : new RecordVitalsRequest(null, null, Temperature, TemperatureUnit, Pulse, RespiratoryRate, SystolicBp, DiastolicBp, SpO2, false, HeightCm, WeightKg,
                null, BloodGlucose, GlucoseTiming, null, null);
}

public sealed record CampVisitorErrorRequest(string Reason, uint Version);

/// <summary>A camp as the people recording its visitors see it: no medicines and no cost.</summary>
/// <param name="PeopleRecorded">The people recorded by name.</param>
/// <param name="WithoutVitals">Of those, the ones with no vital sign yet.</param>
public sealed record CampForVisitors(
    Guid Id,
    string Number,
    string Name,
    DateOnly CampDate,
    string Place,
    string? DoctorName,
    MedicalCampStatus Status,
    int PeopleRecorded,
    int WithoutVitals);

/// <param name="Phone">Masked; opening the person shows it in full.</param>
/// <param name="Flags">The vital signs outside the usual range for the age.</param>
public sealed record CampVisitorListItem(
    Guid Id,
    int SerialNumber,
    string Name,
    int AgeYears,
    int? AgeMonths,
    string? Phone,
    bool HasVitals,
    decimal? TemperatureCelsius,
    int? Pulse,
    int? RespiratoryRate,
    int? SystolicBp,
    int? DiastolicBp,
    int? SpO2,
    decimal? HeightCm,
    decimal? WeightKg,
    decimal? Bmi,
    decimal? BloodGlucose,
    GlucoseTiming GlucoseTiming,
    IReadOnlyList<VitalFlag> Flags,
    DateTimeOffset RecordedAt,
    string? RecordedBy);

public sealed record CampVisitorDetail(
    Guid Id,
    int SerialNumber,
    string Name,
    int AgeYears,
    int? AgeMonths,
    string? Phone,
    decimal? Temperature,
    TemperatureUnit TemperatureUnit,
    int? Pulse,
    int? RespiratoryRate,
    int? SystolicBp,
    int? DiastolicBp,
    int? SpO2,
    decimal? HeightCm,
    decimal? WeightKg,
    decimal? Bmi,
    decimal? BloodGlucose,
    GlucoseTiming GlucoseTiming,
    IReadOnlyList<VitalFlag> Flags,
    bool IsEnteredInError,
    string? EnteredInErrorReason,
    uint Version);

/// <summary>A person recorded, with what needs a look at once.</summary>
public sealed record CampVisitorSaved(Guid Id, int SerialNumber, IReadOnlyList<VitalFlag> Flags);

public sealed class SaveCampVisitorRequestValidator : AbstractValidator<SaveCampVisitorRequest>
{
    public SaveCampVisitorRequestValidator(TimeProvider time)
    {
        RuleFor(x => x.Name).NotEmpty().WithMessage("Enter the person's name.").SafeText(CampVisitor.NameLength);
        RuleFor(x => x.AgeYears).NotNull().WithMessage("Enter the age.").InclusiveBetween(0, 130);
        RuleFor(x => x.AgeMonths).InclusiveBetween(0, 11);
        RuleFor(x => x.Phone).NotEmpty().WithMessage("Enter the phone number, or tick No phone.").PhoneNumber().When(x => !x.NoPhone);
        RuleFor(x => x.TemperatureUnit).IsInEnum();
        RuleFor(x => x.GlucoseTiming).IsInEnum();

        // The chart's own limits (a pulse of 720 is a slip of the finger), so a camp takes exactly what the hospital does.
        var vitals = new RecordVitalsRequestValidator(time);
        RuleFor(x => x).Custom((request, context) =>
        {
            if (request.ToVitals() is not { } taken)
            {
                return;
            }

            foreach (var failure in vitals.Validate(taken).Errors)
            {
                context.AddFailure(failure.PropertyName, failure.ErrorMessage);
            }
        });
    }
}

public sealed class CampVisitorErrorRequestValidator : AbstractValidator<CampVisitorErrorRequest>
{
    public CampVisitorErrorRequestValidator()
    {
        RuleFor(x => x.Reason).NotEmpty().SafeText(300);
        RuleFor(x => x.Version).SeenVersion();
    }
}

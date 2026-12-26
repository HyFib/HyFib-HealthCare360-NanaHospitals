using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.Vitals;
using HyFib.HealthCare360.Modules.Pharmacy.Domain;

namespace HyFib.HealthCare360.Modules.Pharmacy.Features.Camps;

/// <param name="AgeMonths">Months beyond the years, for a small child.</param>
/// <param name="NoPhone">The person has no phone; otherwise the number is required.</param>
/// <param name="AlternatePhone">Another number to reach or find the person by, such as a relative's.</param>
/// <param name="AadhaarNumber">
/// Optional: nobody is turned away for not giving one. Kept encrypted, and shown by its last four digits. Left out of a
/// correction, what is on record stays.
/// </param>
/// <param name="RemoveAadhaar">A correction takes the Aadhaar number off the record.</param>
/// <param name="ConfirmedNotRepeated">
/// Someone of the same name and phone number, or the same Aadhaar number, is already recorded at the camp, and this is another person.
/// </param>
/// <param name="AadhaarConsent">It was ticked that the person agreed to give the Aadhaar number: kept with it, with who ticked it and when.</param>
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
    string? AlternatePhone = null,
    string? AadhaarNumber = null,
    bool RemoveAadhaar = false,
    bool ConfirmedNotRepeated = false,
    uint? Version = null,
    bool AadhaarConsent = false)
{
    internal CampVisitorDetails ToDetails() => new(
        Name, AgeYears ?? 0, AgeMonths, NoPhone ? null : SharedKernel.Phone.Normalize(Phone), SharedKernel.Phone.Normalize(AlternatePhone), Temperature,
        TemperatureUnit, Pulse, RespiratoryRate, SystolicBp, DiastolicBp, SpO2, HeightCm, WeightKg, BloodGlucose, GlucoseTiming);

    /// <summary>The Aadhaar number's 12 digits; null when none was given.</summary>
    internal string? AadhaarDigits() => string.IsNullOrWhiteSpace(AadhaarNumber) ? null : SharedKernel.AadhaarNumber.Normalize(AadhaarNumber);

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
    int? PeopleRecorded,
    int? WithoutVitals);

/// <param name="Phone">Masked, like the alternate number; opening the person shows both in full.</param>
/// <param name="AadhaarLast4">The last four digits, all that is shown of the Aadhaar number.</param>
/// <param name="KeepUntil">The day the record is kept until: the camp's day and the hospital's period for camp records.</param>
/// <param name="Flags">The vital signs outside the usual range for the age.</param>
/// <param name="AadhaarInFull">The full Aadhaar number is on record, for those who may open it.</param>
public sealed record CampVisitorListItem(
    Guid Id,
    Guid CampId,
    string CampNumber,
    string CampName,
    DateOnly CampDate,
    int SerialNumber,
    string Name,
    int AgeYears,
    int? AgeMonths,
    string? Phone,
    string? AlternatePhone,
    string? AadhaarLast4,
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
    string? RecordedBy,
    DateOnly KeepUntil,
    bool AadhaarInFull = false);

/// <param name="CampStatus">Someone at a closed camp can be corrected, but not taken off its count.</param>
public sealed record CampVisitorDetail(
    Guid Id,
    Guid CampId,
    string CampNumber,
    string CampName,
    DateOnly CampDate,
    MedicalCampStatus CampStatus,
    int SerialNumber,
    string Name,
    int AgeYears,
    int? AgeMonths,
    string? Phone,
    string? AlternatePhone,
    string? AadhaarLast4,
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
    DateOnly KeepUntil,
    uint Version);

/// <summary>
/// A person recorded, with what needs a look at once, and nothing else of what was saved: whoever entered it may not open
/// it again.
/// </summary>
/// <param name="Version">To correct a slip in what was just saved.</param>
public sealed record CampVisitorSaved(Guid Id, int SerialNumber, IReadOnlyList<VitalFlag> Flags, uint Version);

public sealed class SaveCampVisitorRequestValidator : AbstractValidator<SaveCampVisitorRequest>
{
    public SaveCampVisitorRequestValidator(TimeProvider time)
    {
        RuleFor(x => x.Name).NotEmpty().WithMessage("Enter the person's name.").SafeText(CampVisitor.NameLength);
        RuleFor(x => x.AgeYears).NotNull().WithMessage("Enter the age.").InclusiveBetween(0, 130);
        RuleFor(x => x.AgeMonths).InclusiveBetween(0, 11);
        RuleFor(x => x.Phone).NotEmpty().WithMessage("Enter the phone number, or tick No phone.").PhoneNumber().When(x => !x.NoPhone);
        RuleFor(x => x.AlternatePhone).PhoneNumber().When(x => !string.IsNullOrWhiteSpace(x.AlternatePhone));
        RuleFor(x => x.AlternatePhone)
            .Must((x, alternate) => SharedKernel.Phone.Normalize(alternate) is not { } other || other != SharedKernel.Phone.Normalize(x.Phone))
            .When(x => !x.NoPhone).WithMessage("Enter a different number from the phone number, or leave it blank.");
        RuleFor(x => x.AadhaarNumber).Must(n => SharedKernel.AadhaarNumber.IsAadhaar(SharedKernel.AadhaarNumber.Normalize(n)))
            .When(x => !string.IsNullOrWhiteSpace(x.AadhaarNumber)).WithMessage("Enter a valid 12-digit Aadhaar number, or leave it blank.");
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

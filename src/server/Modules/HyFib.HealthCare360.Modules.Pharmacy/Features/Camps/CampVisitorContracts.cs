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
/// <param name="MayContact">The person agreed that the hospital may call them, so the CRM may have their name, age and phone numbers.</param>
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
    bool MayContact = false,
    uint? Version = null,
    bool AadhaarConsent = false)
{
    internal CampVisitorDetails ToDetails() => new(
        Name, AgeYears ?? 0, AgeMonths, NoPhone ? null : SharedKernel.Phone.Normalize(Phone), SharedKernel.Phone.Normalize(AlternatePhone), Temperature,
        TemperatureUnit, Pulse, RespiratoryRate, SystolicBp, DiastolicBp, SpO2, HeightCm, WeightKg, BloodGlucose, GlucoseTiming, MayContact);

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
    bool MayContact,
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
    bool MayContact,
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

/// <summary>What an uploaded file holds for a camp, and what was or would be saved. A file with a row to correct saves nobody.</summary>
/// <param name="Checked">Nothing was saved: the file was only read.</param>
/// <param name="People">The rows filled in.</param>
/// <param name="Added">The people added, or who would be once nothing needs correcting.</param>
/// <param name="MayContact">Of those, the ones who agreed to be called.</param>
/// <param name="AlreadyRecorded">Rows for people the camp has already, left as they are.</param>
/// <param name="Critical">People added with a vital sign that calls for a doctor at once.</param>
public sealed record CampFileResult(
    bool Checked,
    int People,
    int Added,
    int MayContact,
    IReadOnlyList<CampFilePerson> AlreadyRecorded,
    IReadOnlyList<CampFileProblem> Problems,
    IReadOnlyList<CampFileCritical> Critical);

/// <param name="Row">The row as Excel numbers it.</param>
/// <param name="SerialNumber">The person's number at the camp.</param>
public sealed record CampFilePerson(int Row, string Name, int SerialNumber);

/// <summary>A cell to correct before the file can be saved.</summary>
/// <param name="Column">The column's heading.</param>
public sealed record CampFileProblem(int Row, string Column, string Message);

/// <param name="SerialNumber">The person's number at the camp; null while the file is only checked.</param>
public sealed record CampFileCritical(int Row, string Name, int? SerialNumber, IReadOnlyList<string> Messages);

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
        RuleFor(x => x.AadhaarConsent).Equal(true).When(x => !x.RemoveAadhaar && !string.IsNullOrWhiteSpace(x.AadhaarNumber)).WithMessage(AadhaarCustody.ConsentMessage);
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

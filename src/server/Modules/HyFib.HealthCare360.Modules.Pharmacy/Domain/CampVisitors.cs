using HyFib.HealthCare360.Modules.Clinical.Domain;

namespace HyFib.HealthCare360.Modules.Pharmacy.Domain;

/// <summary>What is written about a person seen at a camp: who they are, and the vital signs taken (each optional).</summary>
public sealed record CampVisitorDetails(
    string Name,
    int AgeYears,
    int? AgeMonths,
    string? Phone,
    string? AlternatePhone,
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
    bool MayContact = false);

/// <summary>
/// A person seen at a <see cref="MedicalCamp"/>: name, age, phone numbers and vital signs, as the hospital keeps them for every
/// camp, with the Aadhaar number, encrypted, of whoever chooses to give it. A light record of its own, not a
/// registered patient: a camp sees many people quickly, few of whom come to the hospital, so it takes no UHID and is in no
/// chart, bill or patient list (a blood donor is kept apart the same way). The name, age and phone number are kept as
/// registration keeps them, so one who does come is registered from them.
/// The vital signs are the chart's (<see cref="VitalSigns"/>): the same units, limits and ranges. Rows are never deleted; one
/// written by mistake is marked entered in error and no longer counted.
/// </summary>
public sealed class CampVisitor : AuditableEntity, IFacilityScoped
{
    public const int NameLength = 200;

    public Guid FacilityId { get; set; }
    public Guid CampId { get; private set; }

    /// <summary>The person's number at the camp (1, 2, 3…), in the order they were recorded.</summary>
    public int SerialNumber { get; private set; }

    public string Name { get; private set; } = string.Empty;

    /// <summary>Completed years on the camp's day.</summary>
    public int AgeYears { get; private set; }

    /// <summary>Months beyond <see cref="AgeYears"/>, for a small child; null when not given.</summary>
    public int? AgeMonths { get; private set; }

    /// <summary>E.164; null for a person who has no phone.</summary>
    public string? Phone { get; private set; }

    /// <summary>Another number the person can be reached or found by (E.164), such as a relative's.</summary>
    public string? AlternatePhone { get; private set; }

    /// <summary>
    /// The last four digits of the Aadhaar number, all that is shown of it, as for a registered patient. Null for the many who
    /// do not give one: nobody is turned away for it.
    /// </summary>
    [SensitiveData]
    public string? AadhaarLast4 { get; private set; }

    /// <summary>
    /// The Aadhaar number, encrypted (<see cref="KeptAadhaar"/>); left out of the audit trail. Null with
    /// <see cref="AadhaarLast4"/> set for a person recorded before HC360 kept the number in full.
    /// </summary>
    [SensitiveData]
    public string? AadhaarCipher { get; private set; }

    /// <summary>
    /// Blind index of the Aadhaar number, to find the person by it. On the original key for good (FixedBlindIndex), as a
    /// registered patient's is; left out of the audit trail.
    /// </summary>
    [SensitiveData]
    public string? AadhaarIndex { get; private set; }

    /// <summary>When it was ticked that the person agreed to give it; null for a number kept before the tick was asked for.</summary>
    public DateTimeOffset? AadhaarConsentAt { get; private set; }

    /// <summary>The member of staff who ticked it.</summary>
    public Guid? AadhaarConsentBy { get; private set; }

    /// <summary>
    /// The person agreed that the hospital may call them afterwards. Only then does the CRM get their name, age and phone
    /// numbers: they came for a check-up, not to be called.
    /// </summary>
    public bool MayContact { get; private set; }

    /// <summary>Temperature as entered, in <see cref="TemperatureUnit"/>.</summary>
    public decimal? Temperature { get; private set; }

    public TemperatureUnit TemperatureUnit { get; private set; }
    public int? Pulse { get; private set; }
    public int? RespiratoryRate { get; private set; }
    public int? SystolicBp { get; private set; }
    public int? DiastolicBp { get; private set; }
    public int? SpO2 { get; private set; }
    public decimal? HeightCm { get; private set; }
    public decimal? WeightKg { get; private set; }

    /// <summary>Computed from height and weight (kg/m², one decimal).</summary>
    public decimal? Bmi { get; private set; }

    /// <summary>Blood glucose in mg/dL.</summary>
    public decimal? BloodGlucose { get; private set; }

    public GlucoseTiming GlucoseTiming { get; private set; }
    public bool IsEnteredInError { get; private set; }
    public string? EnteredInErrorReason { get; private set; }

    public decimal? TemperatureCelsius => Temperature is { } t
        ? TemperatureUnit == TemperatureUnit.Fahrenheit ? Math.Round((t - 32m) * 5m / 9m, 1) : t
        : null;

    /// <summary>At least one vital sign was taken.</summary>
    public bool HasVitals => Temperature is not null || Pulse is not null || RespiratoryRate is not null || SystolicBp is not null || DiastolicBp is not null
                             || SpO2 is not null || HeightCm is not null || WeightKg is not null || BloodGlucose is not null;

    /// <summary>Records a person at an open camp under the camp's next number.</summary>
    public static Result<CampVisitor> Record(MedicalCamp camp, int serialNumber, CampVisitorDetails details)
    {
        if (!camp.IsOpen)
        {
            return Final(camp);
        }

        var visitor = new CampVisitor { FacilityId = camp.FacilityId, CampId = camp.Id, SerialNumber = serialNumber };
        visitor.Set(details);
        return visitor;
    }

    /// <summary>
    /// Corrects the person's details or adds vital signs taken later. A closed camp's people may still be corrected (a person
    /// may ask for it), as that changes nothing the camp counted.
    /// </summary>
    public Result Correct(CampVisitorDetails details)
    {
        if (IsEnteredInError)
        {
            return Error.Rule("camp_visitor.voided", $"No. {SerialNumber} is marked as entered in error: record the person again instead.");
        }

        Set(details);
        return Result.Success();
    }

    /// <summary>
    /// Keeps the Aadhaar number the person gave, with the tick that they agreed (null when it was not ticked); a null number
    /// takes it off, with its tick.
    /// </summary>
    public void KeepAadhaar(KeptAadhaar? number, AadhaarConsent? consent)
    {
        (AadhaarCipher, AadhaarLast4, AadhaarIndex) = (number?.Cipher, number?.Last4, number?.Index);
        (AadhaarConsentAt, AadhaarConsentBy) = number is null ? (null, null) : (consent?.At, consent?.By);
    }

    /// <summary>The day the record is kept until, a period of <paramref name="years"/> from the camp's day.</summary>
    public static DateOnly KeepUntil(DateOnly campDate, int years) => campDate.AddYears(years);

    /// <summary>Takes the person off the camp's count, keeping the row and the reason. Not once the camp is closed: its count is final.</summary>
    public Result MarkEnteredInError(MedicalCamp camp, string reason)
    {
        if (!camp.IsOpen)
        {
            return Final(camp);
        }

        if (IsEnteredInError)
        {
            return Error.Rule("camp_visitor.voided", $"No. {SerialNumber} is already marked as entered in error.");
        }

        IsEnteredInError = true;
        EnteredInErrorReason = reason.Trim();
        return Result.Success();
    }

    /// <summary>The vital signs outside the usual range for the person's age on the camp's day, as the chart flags them.</summary>
    public IReadOnlyList<VitalFlag> Flags(DateOnly campDate) => IsEnteredInError || !HasVitals
        ? []
        : VitalSignsAssessor.Assess(
            new VitalReading(TemperatureCelsius, Pulse, RespiratoryRate, SystolicBp, DiastolicBp, SpO2, OnSupplementalOxygen: false, Bmi, PainScore: null,
                BloodGlucose, GlucoseTiming, Gcs: null),
            Age.EstimateDateOfBirth(AgeYears, AgeMonths ?? 0, campDate), campDate);

    internal static Error Final(MedicalCamp camp) => Error.Rule("camp.closed",
        $"Camp {camp.Number} is {(camp.Status == MedicalCampStatus.Closed ? "closed" : "cancelled")}: the people counted at it are final.");

    private void Set(CampVisitorDetails d)
    {
        Name = d.Name.Trim();
        AgeYears = d.AgeYears;
        AgeMonths = d.AgeMonths;
        Phone = d.Phone;
        AlternatePhone = d.AlternatePhone;
        MayContact = d.MayContact;
        Temperature = d.Temperature;
        TemperatureUnit = d.TemperatureUnit;
        Pulse = d.Pulse;
        RespiratoryRate = d.RespiratoryRate;
        SystolicBp = d.SystolicBp;
        DiastolicBp = d.DiastolicBp;
        SpO2 = d.SpO2;
        HeightCm = d.HeightCm;
        WeightKg = d.WeightKg;
        BloodGlucose = d.BloodGlucose;
        GlucoseTiming = d.GlucoseTiming;
        Bmi = BodyMassIndex.Compute(HeightCm, WeightKg);
    }
}

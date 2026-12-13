using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Platform.Contracts;
using DoseCalculator = HyFib.HealthCare360.Modules.Clinical.Domain.Safety.DoseCalculator;

namespace HyFib.HealthCare360.Modules.Inpatient.Features.Mar;

public sealed record MedicationOrderDto(
    Guid Id,
    Guid? PrescriptionId,
    Guid? DrugItemId,
    string DrugName,
    string? GenericName,
    string? Strength,
    string Dose,
    string? Route,
    string Frequency,
    int? DurationDays,
    DateTimeOffset StartAt,
    DateTimeOffset? EndAt,
    string? Instructions,
    bool IsControlledDrug,
    bool IsAsNeeded,
    MedicationOrderSource Source,
    MedicationOrderStatus Status,
    DateTimeOffset? LastDispensedAt,
    DateTimeOffset? StoppedAt,
    string? StopReason,
    IReadOnlyList<TimeOnly> RoundTimes,
    bool IsHighAlert = false,
    MedicationOrderMode Mode = MedicationOrderMode.Written,
    bool IsEmergency = false,
    Guid? OrderedByPractitionerId = null,
    string? OrderedByName = null,
    string? EnteredByName = null,
    bool AwaitingCountersignature = false,
    DateTimeOffset? CountersignDueAt = null,
    bool CountersignOverdue = false,
    DateTimeOffset? CountersignedAt = null,
    string? CountersignedByName = null,
    bool StopPending = false,
    DateTimeOffset? StopRequestedAt = null,
    string? StopRequestedByName = null,
    string? StopRequestReason = null,
    bool StopCountersignOverdue = false,
    bool DosesHeld = false,
    bool CanCountersign = false,
    uint Version = 0,
    WardAntimicrobialRequest? Stewardship = null,
    decimal? MinIntervalHours = null,
    int? MaxDosesPer24Hours = null,
    string? Limits = null);

/// <summary>
/// A medicine put on the ward's chart. A doctor writing in their own name (<paramref name="OrderedByPractitionerId"/> their
/// own practitioner record, or none) signs it at once. Anyone else writes the doctor's verbal or telephone order: the
/// doctor named, <paramref name="Mode"/> (verbal or telephone) and <paramref name="ReadBack"/> (read back to the doctor, who
/// confirmed it) are required, and the doctor countersigns it. <paramref name="Emergency"/>: a verbal order of a
/// high-alert or controlled medicine to be given before the doctor countersigns it. A medicine picked from the drug master
/// (<paramref name="DrugItemId"/>) takes its flags from it; one typed in is handled as high-alert. The order gets the
/// prescribing safety check; <paramref name="OverrideReason"/> (at least 10 characters) is the clinical reason for writing
/// it over a blocking alert, audited at Critical. A medicine given only when required (SOS, PRN) names the least time
/// between doses (<paramref name="MinIntervalHours"/>) and may name the most doses in 24 hours
/// (<paramref name="MaxDosesPer24Hours"/>): no dose is charted as given beyond them (MAR-1). One "as directed" names at
/// least one of the two, and is kept to them in the same way (SRS revision 2.7).
/// </summary>
public sealed record AddMedicationOrderRequest(
    Guid? DrugItemId,
    string DrugName,
    string? GenericName,
    string? Strength,
    string Dose,
    string? Route,
    string Frequency,
    int? DurationDays,
    DateTimeOffset? StartAt,
    string? Instructions,
    bool IsControlledDrug,
    Guid? OrderedByPractitionerId,
    bool IsHighAlert = false,
    MedicationOrderMode? Mode = null,
    bool ReadBack = false,
    bool Emergency = false,
    string? OverrideReason = null,
    decimal? MinIntervalHours = null,
    int? MaxDosesPer24Hours = null);

/// <summary>A prescriber stops the order at once; anyone else asks for the stop, which the doctor countersigns.</summary>
public sealed record StopMedicationOrderRequest(string Reason);

/// <summary>The doctor named countersigns a verbal or telephone order, as it was when they saw it.</summary>
public sealed record CountersignMedicationOrderRequest(uint Version);

/// <summary>The doctor confirms (countersigns) the stop a nurse asked for, as it was when they saw it.</summary>
public sealed record ConfirmStopRequest(uint Version);

/// <summary>The doctor declines the stop a nurse asked for: the order goes on.</summary>
public sealed record DeclineStopRequest(string Reason, uint Version);

/// <summary>
/// A verbal or telephone order, or a nurse's stop, waiting for the doctor's countersignature, with its patient and bed.
/// <paramref name="Withheld"/>: the user may not open the patient's chart, so the order comes without its medicine (and the
/// name too, for a restricted record).
/// </summary>
public sealed record AwaitingCountersignatureItem(
    MedicationOrderDto Order,
    Guid AdmissionId,
    Guid PatientId,
    string Uhid,
    string PatientName,
    Guid? WardId,
    string? WardName,
    string? BedLabel,
    bool Withheld = false);

/// <summary>A medicine of the drug master for the ward's order form: its flags decide whether its doses are witnessed.</summary>
public sealed record WardDrugDto(Guid Id, string Code, string Name, string? GenericName, string? Strength, string? DosageForm, bool IsControlled, bool IsHighAlert);

public sealed record MarEntryDto(
    Guid Id,
    Guid? MedicationOrderId,
    string DrugName,
    string Dose,
    string? Route,
    DateTimeOffset ScheduledAt,
    MarStatus Status,
    bool IsOverdue,
    bool IsAdHoc,
    DateTimeOffset? AdministeredAt,
    string? RecordedByName,
    string? Reason,
    string? BatchNumber,
    string? WitnessName,
    string? Notes,
    uint Version,
    bool NeedsWitness = false,
    string? HeldBecause = null);

/// <summary>An SOS/STAT or otherwise unscheduled dose; <see cref="GivenNow"/> records it as given in the same step.</summary>
public sealed record AddAdHocDoseRequest(
    Guid? MedicationOrderId,
    string? DrugName,
    string Dose,
    string? Route,
    DateTimeOffset? ScheduledAt,
    bool GivenNow,
    string? Reason,
    string? BatchNumber,
    Guid? WitnessConfirmationId,
    string? Notes);

/// <summary>
/// A dose as given, held, refused or missed. <paramref name="WitnessConfirmationId"/>: for a dose that is witnessed, a second
/// nurse's confirmation, given at this screen with their own user name and password (<c>POST /api/v1/auth/witness</c>,
/// purpose <c>mar.dose</c>).
/// </summary>
public sealed record RecordAdministrationRequest(
    MarStatus Outcome,
    DateTimeOffset? AdministeredAt,
    string? Reason,
    string? BatchNumber,
    Guid? WitnessConfirmationId,
    string? Notes,
    uint Version);

/// <summary>
/// A dose on the ward's round. <paramref name="Notes"/> are the dose's own (an extra dose's reason, what to confirm first);
/// <paramref name="Instructions"/> are its order's ("after food", "confirm the dose with the doctor"). <paramref name="Withheld"/>:
/// the user may not open the patient's chart, so the dose comes without its medicine, dose, route, notes and instructions (and
/// the name too, for a restricted record).
/// </summary>
public sealed record WardMarItem(
    Guid EntryId,
    Guid AdmissionId,
    Guid PatientId,
    string Uhid,
    string PatientName,
    string? BedLabel,
    string DrugName,
    string Dose,
    string? Route,
    DateTimeOffset ScheduledAt,
    bool IsOverdue,
    int MinutesLate,
    uint Version,
    bool NeedsWitness = false,
    string? HeldBecause = null,
    string? Notes = null,
    string? Instructions = null,
    bool Withheld = false);

public sealed record ScheduleResult(Guid MedicationOrderId, int DosesAdded);

public sealed class AddMedicationOrderRequestValidator : AbstractValidator<AddMedicationOrderRequest>
{
    public AddMedicationOrderRequestValidator(TimeProvider time)
    {
        RuleFor(x => x.DrugName).NotEmpty().MaximumLength(200);
        RuleFor(x => x.GenericName).MaximumLength(200);
        RuleFor(x => x.Strength).MaximumLength(64);
        RuleFor(x => x.Dose).NotEmpty().MaximumLength(64);
        RuleFor(x => x.Route).MaximumLength(32);
        RuleFor(x => x.Frequency).NotEmpty().MaximumLength(32);
        RuleFor(x => x.Frequency).Must(f => DoseSchedule.IsWhenRequired(f) || !DoseCalculator.MentionsWhenRequired(f))
            .WithMessage("For a medicine given only when required, write SOS (or PRN) alone and give the least time between doses.");
        RuleFor(x => x.DurationDays).InclusiveBetween(1, 90);
        RuleFor(x => x.Instructions).SafeText(500);
        RuleFor(x => x.StartAt)
            .Must(at => at is null || (at >= time.GetUtcNow().AddHours(-24) && at <= time.GetUtcNow().AddDays(7)))
            .WithMessage("The start time must be within the last 24 hours or the next 7 days.");
        RuleFor(x => x.DrugItemId).OptionalId();
        RuleFor(x => x.OrderedByPractitionerId).OptionalId();
        RuleFor(x => x.Mode).IsInEnum();
        RuleFor(x => x.Emergency).Equal(false).When(x => x.Mode is not (MedicationOrderMode.Verbal or MedicationOrderMode.Telephone))
            .WithMessage("Only a verbal or telephone order is marked as an emergency.");
        RuleFor(x => x.OverrideReason).SafeText(1000);
        RuleFor(x => x.OverrideReason).Must(r => r!.Trim().Length >= 10).When(x => !string.IsNullOrWhiteSpace(x.OverrideReason))
            .WithMessage("Give the clinical reason for ordering it anyway (at least 10 characters).");
        RuleFor(x => x.MinIntervalHours).NotNull().When(x => DoseSchedule.IsWhenRequired(x.Frequency))
            .WithMessage("Enter the least time between doses: a medicine given only when required says how soon the next dose may go.");
        RuleFor(x => x).Must(x => x.MinIntervalHours is not null || x.MaxDosesPer24Hours is not null).When(x => DoseSchedule.IsAsDirected(x.Frequency))
            .OverridePropertyName(nameof(AddMedicationOrderRequest.MinIntervalHours))
            .WithMessage("Enter the least time between doses or the most doses in 24 hours: an order \"as directed\" says how soon, or how many, the ward may give.");
        RuleFor(x => x.MinIntervalHours).InclusiveBetween(0.5m, 72m).When(x => x.MinIntervalHours is not null)
            .WithMessage("The least time between doses is from 30 minutes to 72 hours.");
        RuleFor(x => x.MaxDosesPer24Hours).InclusiveBetween(1, 48).When(x => x.MaxDosesPer24Hours is not null);
        RuleFor(x => x.MinIntervalHours).Null().When(x => !DoseSchedule.IsAsNeeded(x.Frequency))
            .WithMessage("Only a medicine given when required (SOS, PRN) or as directed has a least time between doses.");
        RuleFor(x => x.MaxDosesPer24Hours).Null().When(x => !DoseSchedule.IsAsNeeded(x.Frequency))
            .WithMessage("Only a medicine given when required (SOS, PRN) or as directed has a most doses in 24 hours.");
    }
}

public sealed class StopMedicationOrderRequestValidator : AbstractValidator<StopMedicationOrderRequest>
{
    public StopMedicationOrderRequestValidator() => RuleFor(x => x.Reason).NotEmpty().SafeText(300);
}

public sealed class CountersignMedicationOrderRequestValidator : AbstractValidator<CountersignMedicationOrderRequest>
{
    public CountersignMedicationOrderRequestValidator() => RuleFor(x => x.Version).SeenVersion();
}

public sealed class ConfirmStopRequestValidator : AbstractValidator<ConfirmStopRequest>
{
    public ConfirmStopRequestValidator() => RuleFor(x => x.Version).SeenVersion();
}

public sealed class DeclineStopRequestValidator : AbstractValidator<DeclineStopRequest>
{
    public DeclineStopRequestValidator()
    {
        RuleFor(x => x.Reason).NotEmpty().SafeText(300);
        RuleFor(x => x.Version).SeenVersion();
    }
}

public sealed class AddAdHocDoseRequestValidator : AbstractValidator<AddAdHocDoseRequest>
{
    public AddAdHocDoseRequestValidator(TimeProvider time)
    {
        RuleFor(x => x.DrugName).NotEmpty().When(x => x.MedicationOrderId is null).WithMessage("Enter the drug name.");
        RuleFor(x => x.DrugName).MaximumLength(200);
        RuleFor(x => x.Dose).NotEmpty().MaximumLength(64);
        RuleFor(x => x.Route).MaximumLength(32);
        RuleFor(x => x.ScheduledAt)
            .Must(at => at is null || (at >= time.GetUtcNow().AddHours(-24) && at <= time.GetUtcNow().AddDays(1)))
            .WithMessage("The dose time must be within the last 24 hours or the next day.");
        RuleFor(x => x.Reason).SafeText(300);
        RuleFor(x => x.BatchNumber).MaximumLength(64);
        RuleFor(x => x.WitnessConfirmationId).OptionalId();
        RuleFor(x => x.Notes).SafeText(500);
    }
}

public sealed class RecordAdministrationRequestValidator : AbstractValidator<RecordAdministrationRequest>
{
    public RecordAdministrationRequestValidator(BackEntryService backEntry)
    {
        // A dose written up afterwards, from paper, keeps to the nursing chart's back-entry window; older needs a late back-entry
        // approval (medication-safety-6, review of 4 December 2026: the time given had no limit, and dating a dose back also
        // took it past its batch's expiry check).
        RuleFor(x => x.AdministeredAt).WithinBackEntry(backEntry, BackEntryRecord.NursingChart);
        RuleFor(x => x.Outcome).IsInEnum().Must(o => o is MarStatus.Given or MarStatus.Held or MarStatus.Refused or MarStatus.Missed)
            .WithMessage("Record the dose as given, held, refused or missed.");
        RuleFor(x => x.Reason).NotEmpty().When(x => x.Outcome != MarStatus.Given).WithMessage("Give a reason when a dose is not given.");
        RuleFor(x => x.Reason).SafeText(300);
        RuleFor(x => x.BatchNumber).MaximumLength(64);
        RuleFor(x => x.WitnessConfirmationId).OptionalId();
        RuleFor(x => x.Notes).SafeText(500);
    }
}

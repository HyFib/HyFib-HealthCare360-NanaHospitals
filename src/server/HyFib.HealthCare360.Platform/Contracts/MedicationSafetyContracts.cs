using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.Platform.Contracts;

/// <summary>
/// A medicine on a patient's ward chart, or about to be put on it, as the ward writes it: the frequency in words ("BD",
/// "1-0-1", "Q6H", "SOS", "As directed"). <paramref name="DrugItemId"/> is the drug master's item when it was picked from it.
/// A medicine given only when required says the least time between doses (<paramref name="MinIntervalHours"/>) and may say
/// the most doses in 24 hours (<paramref name="MaxDosesPer24Hours"/>): the maximum daily dose check counts it at that most.
/// </summary>
public sealed record WardMedicine(
    Guid Id,
    Guid? DrugItemId,
    string DrugName,
    string? GenericName,
    string? Strength,
    string? Route,
    string Dose,
    string Frequency,
    decimal? MinIntervalHours = null,
    int? MaxDosesPer24Hours = null);

/// <summary>
/// A dose the ward has given a patient, as the one dose (STAT) it was (<paramref name="Medicine"/>), with what it was given
/// under: its ward order (<paramref name="OrderId"/>) and, for an order charted from a signed e-prescription, that line
/// (<paramref name="PrescriptionLineId"/>). Neither for a dose typed in on the chart with no order.
/// </summary>
public sealed record GivenDose(WardMedicine Medicine, Guid? OrderId = null, Guid? PrescriptionLineId = null);

/// <summary>
/// One prescribing safety finding (ERX-02), as an e-prescription's check reports it. <paramref name="Kind"/> and
/// <paramref name="Severity"/> are its names there (Allergy, ClassAllergy, CrossSensitivity, DuplicateTherapy, Interaction,
/// MaxDose, DoseUnverified, HighAlertMedication, Route, Registration; Info, Minor, Moderate, Major). A blocking one stops the
/// order unless a clinical reason is given for going ahead. <paramref name="AcknowledgedAtSigning"/>: a finding the prescriber
/// overrode, for that line, when signing the prescription being dispensed
/// (<see cref="DispensingSafetyRequest.SigningOverridesAcknowledged"/>), reported again but not blocking.
/// </summary>
public sealed record MedicationSafetyAlert(
    string Key, string Kind, string Severity, bool IsBlocking, string Message, string? Detail, bool AcknowledgedAtSigning = false);

/// <summary>What the prescribing safety check found for a medicine, blocking alerts first.</summary>
public sealed record MedicationSafetyResult(IReadOnlyList<MedicationSafetyAlert> Alerts)
{
    public bool IsBlocked => Alerts.Any(a => a.IsBlocking);
}

/// <summary>
/// The prescribing safety check, kept by Clinical, for a medicine another module puts on a patient's chart without an
/// e-prescription: a ward's medication order, the doctor's own or a verbal or telephone one. It finds what an e-prescription
/// line of that medicine would raise at signing: the patient's active allergies, interactions and duplicate therapy with
/// their current medicines (signed prescriptions and the ward's own orders, <see cref="IWardMedicines"/>), the maximum
/// daily dose and the route; and, as for an e-prescription's prescriber, a doctor whose medical council registration has
/// lapsed (<see cref="IRegistrationStanding"/>).
/// </summary>
public interface IMedicationSafetyCheck
{
    /// <param name="prescriberId">
    /// The doctor the order is written in the name of: the doctor's own, or the ordering doctor of a verbal or telephone
    /// order someone else writes. Null when no doctor is named yet.
    /// </param>
    /// <param name="alreadyGiven">
    /// Doses of medicines the ward has given the patient lately, which the maximum daily dose check adds to the day's total of
    /// the same medicine, each once (SRS revision 2.7): a dose given under an order or prescription line the check counts among
    /// the patient's current medicines is in that medicine's day total already, so it is not added again; any other, typed in
    /// with no order or given under an order or line no longer current, is added as the one dose it was. For a medicine typed
    /// in on the chart with no order. None for a ward order, whose own frequency says its daily total.
    /// </param>
    Task<MedicationSafetyResult> CheckAsync(
        Guid patientId, WardMedicine medicine, Guid? prescriberId, CancellationToken cancellationToken, IReadOnlyList<GivenDose>? alreadyGiven = null);
}

/// <summary>
/// A medicine the pharmacy hands over, as the dispensing safety check reads it: a line of a refill (the earlier
/// prescription's), of an e-prescription dispensed later than the day it was signed, or of a counter sale.
/// <paramref name="DrugItemId"/> is the drug master's item, whose generic name and form the check reads when it has them.
/// <paramref name="Id"/> names the medicine in the findings; for a line of a signed prescription it is the prescription
/// line's, so a finding is known as the one its prescriber overrode for that line.
/// </summary>
public sealed record MedicineHandedOver(Guid Id, Guid? DrugItemId, string DrugName, string? GenericName, string? Strength, string? DosageForm);

/// <summary>
/// A medicine the pharmacy dispensed to a registered patient lately (an out-patient dispensing, a refill, a counter sale), as
/// the dispensing safety check counts it among what the patient is taking: Clinical does not read the pharmacy's sales.
/// <paramref name="Reference"/> is the invoice it went out on, which an alert names. <paramref name="PrescriptionId"/> is the
/// prescription the sale was for, when it was for one: a refill prescription's own source is not among what the patient takes
/// besides it (<see cref="DispensingSafetyRequest.PrescriptionId"/>).
/// </summary>
public sealed record MedicineDispensed(Guid Id, Guid? DrugItemId, string DrugName, string? GenericName, string Reference, Guid? PrescriptionId = null);

/// <summary>What the dispensing safety check is asked about (<see cref="IDispensingSafetyCheck"/>).</summary>
/// <param name="PatientId">The registered patient; null for a walk-in customer, of whom nothing is on record.</param>
/// <param name="Medicines">The medicines handed over now, checked together.</param>
/// <param name="PrescriptionId">
/// The signed e-prescription they are handed over for: the one a refill repeats, or the one dispensed. Its own lines are not
/// among the patient's current medicines; nor, for a refill prescription signed by Clinical (it repeats another one), are the
/// source prescription's, or the pharmacy's sales of it: the refill replaces it, as at signing.
/// </param>
/// <param name="Dispensed">
/// What the pharmacy dispensed to the patient in the last 30 days but for <paramref name="PrescriptionId"/>: counted among the
/// patient's current medicines with their signed prescriptions and the ward's medicines, once each (a medicine of the same
/// ingredients as one already counted is not counted again).
/// </param>
/// <param name="SigningOverridesAcknowledged">
/// The findings the prescriber overrode when signing <paramref name="PrescriptionId"/>, for the line they were overridden for,
/// count as acknowledged: reported (<see cref="MedicationSafetyAlert.AcknowledgedAtSigning"/>), but not blocking.
/// </param>
public sealed record DispensingSafetyRequest(
    Guid? PatientId,
    IReadOnlyList<MedicineHandedOver> Medicines,
    Guid? PrescriptionId = null,
    IReadOnlyList<MedicineDispensed>? Dispensed = null,
    bool SigningOverridesAcknowledged = false);

/// <summary>
/// The allergy and interaction checks of an e-prescription's signing, kept by Clinical, for medicines the pharmacy hands over:
/// a refill of an earlier prescription (when it is queued, and again when it is dispensed), an e-prescription dispensed more
/// than a day after it was signed, and a counter sale. The medicines are checked together, so two lines of one sale interact;
/// for a registered patient, also against their active allergies and current medicines (signed prescriptions but the one
/// handed over, the ward's, <see cref="IWardMedicines"/>, and what the pharmacy dispensed to them lately), as a prescription
/// line is. With no patient (a walk-in customer), line against line only. Dose and route are not checked: a counter sale has
/// neither, and a prescription's were checked when it was signed. A blocking alert stops the hand-over unless a clinical
/// reason is given for going ahead, but for a medicine that reaches an in-patient with no doctor's order
/// (<see cref="UnorderedMedicine"/>), where no reason lets it go.
/// </summary>
public interface IDispensingSafetyCheck
{
    Task<MedicationSafetyResult> CheckAsync(DispensingSafetyRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// The medicines a patient is having on the ward that no signed e-prescription carries, kept by Inpatient: active ward
/// orders (the doctor's own, verbal or telephone) and medicines the pharmacy issued without a prescription line, of a stay
/// still in its bed and not ended. The prescribing safety check counts them among the patient's current medicines.
/// </summary>
public interface IWardMedicines
{
    Task<IReadOnlyList<WardMedicine>> ActiveAsync(Guid patientId, CancellationToken cancellationToken);
}

/// <summary>
/// A medicine that reaches an in-patient with no doctor's order behind it (review medication-safety-4; SRS revision 2.5): an
/// extra dose the ward types in on the medication chart with no order, and a medicine the IP pharmacy issues on an indent with
/// no prescription, or directly, that is not on the patient's ward chart. It passes the safety checks of a doctor's order, and
/// a blocking finding refuses it: no reason lets the ward or the pharmacy go over the alert, as nobody prescribed it. The
/// doctor writes the order over the alert, where the clinical reason is asked for and audited, and the dose is given, and the
/// medicine issued, against that order.
/// </summary>
public static class UnorderedMedicine
{
    public const string BlockCode = "medication.order_required";

    /// <summary>The refusal, naming what blocks it, with every finding for the screen to show, blocking ones first.</summary>
    public static Error Refusal(MedicationSafetyResult safety)
    {
        ArgumentNullException.ThrowIfNull(safety);
        return new Error(BlockCode,
            $"The allergy and interaction check found what stops this: {string.Join(" ", safety.Alerts.Where(a => a.IsBlocking).Select(a => a.Message))} "
            + "No doctor has ordered it for the patient, so it cannot go over the alert: ask the doctor to write the order, with the clinical "
            + "reason for going ahead.")
        {
            Data = safety.Alerts,
        };
    }
}

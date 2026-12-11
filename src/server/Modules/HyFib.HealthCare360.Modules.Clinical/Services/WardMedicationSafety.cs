using HyFib.HealthCare360.Modules.Clinical.Domain.Safety;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;

namespace HyFib.HealthCare360.Modules.Clinical.Services;

/// <summary>
/// The prescribing safety check for a medicine the ward puts on a patient's chart without an e-prescription
/// (<see cref="IMedicationSafetyCheck"/>): the same checks, tables and current medicines as an e-prescription's signing
/// (<see cref="PrescriptionSafetyService"/>), so a ward order finds what an e-prescription line of the same medicine would. A
/// medicine picked from the drug master is named, and its form read, as the master has them. The doctor the order is
/// written in the name of is checked as an e-prescription's prescriber is: a lapsed medical council registration is a
/// blocking alert (<see cref="PrescriberRegistrationCheck"/>). The controlled-drug notice is left out: it asks the prescriber
/// to confirm the register entry an e-prescription makes, which a ward order does not.
/// </summary>
internal sealed class WardMedicationSafety(HospitalDbContext db, PrescriptionSafetyService safety) : IMedicationSafetyCheck
{
    public async Task<MedicationSafetyResult> CheckAsync(
        Guid patientId, WardMedicine medicine, Guid? prescriberId, CancellationToken cancellationToken, IReadOnlyList<GivenDose>? alreadyGiven = null)
    {
        var master = medicine.DrugItemId is { } itemId
            ? await db.Set<Item>().AsNoTracking().Where(i => i.Id == itemId).Select(i => new { i.GenericName, i.DosageForm }).FirstOrDefaultAsync(cancellationToken)
            : null;
        var drug = PrescriptionSafetyService.ToSafetyDrug(medicine, genericName: master?.GenericName, dosageForm: master?.DosageForm);
        var input = await safety.BuildInputAsync(patientId, [drug], [], cancellationToken);
        if (alreadyGiven is { Count: > 0 })
        {
            input = input with { GivenDoses = GivenDosesToAdd(input.CurrentMedications, alreadyGiven) };
        }

        var prescriber = prescriberId is { } doctorId ? await safety.PrescriberAlertAsync(doctorId, [], cancellationToken) : null;
        return ForWard(PrescriberRegistrationCheck.With(PrescriptionSafetyChecker.Check(input), prescriber));
    }

    /// <summary>
    /// The doses given that the day's total adds, each once. A dose given under an order or a prescription line that is among the
    /// current medicines is in that medicine's day total already, which its frequency says, so only the others are added, each
    /// as the one dose it was. What is current is what the check itself counts (signed prescription lines whose course has not
    /// ended, the ward's active orders not ended), not the order's status: a stopped order's prescription line can still be
    /// current, and an order left active past its end no longer is.
    /// </summary>
    internal static IReadOnlyList<SafetyDrug> GivenDosesToAdd(IReadOnlyList<SafetyDrug> current, IReadOnlyList<GivenDose> given)
    {
        var counted = current.Select(c => c.Id).ToHashSet();
        return
        [
            .. given
                .Where(g => !(g.OrderId is { } order && counted.Contains(order)) && !(g.PrescriptionLineId is { } line && counted.Contains(line)))
                .Select(g => PrescriptionSafetyService.ToSafetyDrug(g.Medicine, isCurrent: true) with { IsGiven = true }),
        ];
    }

    /// <summary>The findings as a ward order's check reports them, naming no line (the order is one), without the controlled-drug notice.</summary>
    internal static MedicationSafetyResult ForWard(SafetyCheckResult result) => new(
    [
        .. result.Alerts
            .Where(a => a.Kind != SafetyAlertKind.ControlledDrug)
            .Select(a => new MedicationSafetyAlert(a.Key, a.Kind.ToString(), a.Severity.ToString(), a.IsBlocking, a.Message, a.Detail)),
    ]);
}

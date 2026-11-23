using System.Text.Json;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Domain.Safety;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;

namespace HyFib.HealthCare360.Modules.Clinical.Services;

/// <summary>
/// The allergy and interaction checks for medicines the pharmacy hands over (<see cref="IDispensingSafetyCheck"/>): a refill of
/// an earlier prescription, an e-prescription dispensed more than a day after it was signed, and a counter sale. The same
/// checks, tables and current medicines as an e-prescription's signing (<see cref="PrescriptionSafetyService"/>), with what the
/// pharmacy dispensed to the patient lately counted among their current medicines (the pharmacy passes it: this module does
/// not read its sales), once each. The medicines are checked together so the lines of one sale meet each other; for a walk-in
/// customer, of whom nothing is on record, line against line only. Of what the checks find, the pharmacy is given the
/// allergies, the interactions and duplicate therapy: a sale has no dose or route to check, and a prescription's were checked
/// when it was signed. A medicine of the drug master is named, and its form read, as the master has them. For a prescription
/// dispensed late, a finding its prescriber overrode at signing for that line is reported again as acknowledged, not
/// blocking (the lines are compared in the order they were signed in, so a finding between two of them is known again).
/// </summary>
internal sealed class DispensingMedicationSafety(HospitalDbContext db, PrescriptionSafetyService safety) : IDispensingSafetyCheck
{
    /// <summary>The findings the pharmacy's check reports: allergies (to the drug, to its class, cross-sensitivity), interactions, duplicate therapy.</summary>
    internal static readonly IReadOnlySet<SafetyAlertKind> Reported = new HashSet<SafetyAlertKind>
    {
        SafetyAlertKind.Allergy,
        SafetyAlertKind.ClassAllergy,
        SafetyAlertKind.CrossSensitivity,
        SafetyAlertKind.Interaction,
        SafetyAlertKind.DuplicateTherapy,
    };

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<MedicationSafetyResult> CheckAsync(DispensingSafetyRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Medicines.Count == 0)
        {
            return new MedicationSafetyResult([]);
        }

        // The prescription handed over: its source (a refill prescription repeats another) is left out of what the patient takes, as
        // at signing, and so are the pharmacy's sales of it; the findings its prescriber overrode count only when asked.
        var signed = request.PrescriptionId is { } prescriptionId ? await SignedAsync(prescriptionId, cancellationToken) : null;

        // What the pharmacy dispensed lately is what a registered patient takes; a walk-in customer has nothing on record.
        var dispensed = request.PatientId is null ? [] : WithoutSource(request.Dispensed ?? [], signed?.SourcePrescriptionId);
        var itemIds = request.Medicines.Select(m => m.DrugItemId).Concat(dispensed.Select(d => d.DrugItemId)).OfType<Guid>().Distinct().ToList();
        var master = await db.Set<Item>().AsNoTracking()
            .Where(i => itemIds.Contains(i.Id))
            .Select(i => new { i.Id, i.GenericName, i.DosageForm })
            .ToDictionaryAsync(i => i.Id, cancellationToken);
        var drugs = request.Medicines
            .Select(m => m.DrugItemId is { } id && master.TryGetValue(id, out var drug) ? ToSafetyDrug(m, drug.GenericName, drug.DosageForm) : ToSafetyDrug(m))
            .ToList();

        var acknowledging = request.SigningOverridesAcknowledged ? signed : null;
        if (acknowledging is not null)
        {
            drugs = InSigningOrder(drugs, acknowledging.Sequence);
        }

        SafetyCheckInput input;
        if (request.PatientId is { } patient)
        {
            input = await safety.BuildInputAsync(patient, drugs, [request.PrescriptionId, signed?.SourcePrescriptionId], cancellationToken);
            var lately = dispensed.Select(d => d.DrugItemId is { } id && master.TryGetValue(id, out var drug)
                ? ToSafetyDrug(d, drug.GenericName, drug.DosageForm)
                : ToSafetyDrug(d));
            input = input with { CurrentMedications = WithDispensed(input.CurrentMedications, lately) };
        }
        else
        {
            input = new SafetyCheckInput(drugs, [], [], await safety.InteractionRulesAsync(cancellationToken), []);
        }

        return Findings(input, acknowledging?.Overridden);
    }

    /// <summary>
    /// What the checks find that the pharmacy is given, blocking findings first, as the contract carries them. A finding whose
    /// key is among <paramref name="acknowledged"/> (overridden by the prescriber at signing) is given acknowledged, not blocking.
    /// </summary>
    internal static MedicationSafetyResult Findings(SafetyCheckInput input, IReadOnlySet<string>? acknowledged = null)
    {
        var known = acknowledged?.Select(PairKey).ToHashSet(StringComparer.Ordinal);
        return new(
        [
            .. PrescriptionSafetyChecker.Check(input).Alerts
                .Where(a => Reported.Contains(a.Kind))
                .Select(a => a.IsBlocking && known?.Contains(PairKey(a.Key)) == true
                    ? new MedicationSafetyAlert(a.Key, a.Kind.ToString(), a.Severity.ToString(), IsBlocking: false, a.Message, a.Detail, AcknowledgedAtSigning: true)
                    : new MedicationSafetyAlert(a.Key, a.Kind.ToString(), a.Severity.ToString(), a.IsBlocking, a.Message, a.Detail))
                .OrderByDescending(a => a.IsBlocking),
        ]);
    }

    /// <summary>
    /// A finding's identity for what the prescriber acknowledged at signing. An interaction or duplicate-therapy key names the
    /// ingredients and the two medicines' ids ("interaction:warfarin|aspirin:{id}:{id}"); the ids of a medicine the patient
    /// already takes change from one check to the next (a prescription line, then a sale item), so only the ingredient pair and
    /// the kind of finding are kept. Any other key (an allergy names the line) is kept as it is.
    /// </summary>
    internal static string PairKey(string key)
    {
        if (!key.StartsWith("interaction:", StringComparison.Ordinal) && !key.StartsWith("duplicate:", StringComparison.Ordinal)
            && !key.StartsWith("duplicate-class:", StringComparison.Ordinal))
        {
            return key;
        }

        var parts = key.Split(':');
        return parts.Length > 3 && Guid.TryParse(parts[^1], out _) && Guid.TryParse(parts[^2], out _) ? string.Join(':', parts[..^2]) : key;
    }

    /// <summary>
    /// The keys of the findings the prescriber signed over: the blocking alerts the prescription was signed with, when it was
    /// signed over them (it has the prescriber's override reason). Nothing for a prescription signed without an override, or
    /// whose alerts cannot be read.
    /// </summary>
    internal static IReadOnlySet<string> OverriddenAtSigning(string? overrideReason, string? alertsJson)
    {
        if (string.IsNullOrWhiteSpace(overrideReason) || string.IsNullOrWhiteSpace(alertsJson))
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }

        try
        {
            var alerts = JsonSerializer.Deserialize<List<SignedAlert>>(alertsJson, JsonOptions) ?? [];
            return alerts.Where(a => a.IsBlocking && !string.IsNullOrEmpty(a.Key)).Select(a => PairKey(a.Key!)).ToHashSet(StringComparer.Ordinal);
        }
        catch (JsonException)
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }
    }

    /// <summary>What the pharmacy dispensed lately but for the sales of <paramref name="source"/>, the prescription a refill prescription repeats.</summary>
    internal static IReadOnlyList<MedicineDispensed> WithoutSource(IReadOnlyList<MedicineDispensed> dispensed, Guid? source) =>
        source is null ? dispensed : [.. dispensed.Where(d => d.PrescriptionId != source)];

    /// <summary>
    /// The patient's current medicines with what the pharmacy dispensed to them lately, each medicine once: one of the same
    /// ingredients as a medicine already counted (a refill of a prescription still running, a second sale of it) is not added.
    /// </summary>
    internal static IReadOnlyList<SafetyDrug> WithDispensed(IReadOnlyList<SafetyDrug> current, IEnumerable<SafetyDrug> dispensed)
    {
        var counted = current.ToList();
        foreach (var medicine in dispensed)
        {
            if (medicine.Components.Count > 0 && !counted.Any(c => c.Components.Order(StringComparer.Ordinal).SequenceEqual(medicine.Components.Order(StringComparer.Ordinal))))
            {
                counted.Add(medicine);
            }
        }

        return counted;
    }

    /// <summary>The medicines in the order their prescription lines were signed in (any other after them, as they came).</summary>
    internal static List<SafetyDrug> InSigningOrder(IReadOnlyList<SafetyDrug> drugs, IReadOnlyDictionary<Guid, int> sequence) =>
        [.. drugs.OrderBy(d => sequence.TryGetValue(d.Id, out var line) ? line : int.MaxValue)];

    /// <summary>
    /// A medicine handed over as the checks see it, with no dose, frequency or route to check; <paramref name="genericName"/> and
    /// <paramref name="dosageForm"/> are the drug master's when it has them.
    /// </summary>
    internal static SafetyDrug ToSafetyDrug(MedicineHandedOver medicine, string? genericName = null, string? dosageForm = null) =>
        new(medicine.Id, medicine.DrugName, string.IsNullOrWhiteSpace(genericName) ? medicine.GenericName : genericName.Trim(), medicine.Strength,
            Route: null, Dose: string.Empty, DoseFrequency.Custom, CustomFrequency: null, DosesPerDay: null, IsControlledDrug: false,
            DosageForm: string.IsNullOrWhiteSpace(dosageForm) ? medicine.DosageForm : dosageForm.Trim());

    /// <summary>A medicine the pharmacy dispensed lately as the checks see it: a current medicine, named as dispensed on its invoice.</summary>
    internal static SafetyDrug ToSafetyDrug(MedicineDispensed medicine, string? genericName = null, string? dosageForm = null) =>
        new(medicine.Id, medicine.DrugName, string.IsNullOrWhiteSpace(genericName) ? medicine.GenericName : genericName.Trim(), Strength: null,
            Route: null, Dose: string.Empty, DoseFrequency.Custom, CustomFrequency: null, DosesPerDay: null, IsControlledDrug: false,
            IsCurrentMedication: true, PrescriptionNumber: medicine.Reference, DosageForm: string.IsNullOrWhiteSpace(dosageForm) ? null : dosageForm.Trim(),
            IsDispensed: true);

    /// <summary>The prescription being dispensed as it was signed: the order of its lines, and the findings its prescriber overrode.</summary>
    private async Task<Signed?> SignedAsync(Guid prescriptionId, CancellationToken ct)
    {
        var prescription = await db.Set<Prescription>().AsNoTracking()
            .IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(p => p.Id == prescriptionId)
            .Select(p => new { p.SafetyOverrideReason, p.SafetyAlerts, p.RefillOfPrescriptionId, Lines = p.Items.Select(i => new { i.Id, i.Sequence }).ToList() })
            .FirstOrDefaultAsync(ct);
        return prescription is null
            ? null
            : new Signed(prescription.Lines.ToDictionary(l => l.Id, l => l.Sequence), OverriddenAtSigning(prescription.SafetyOverrideReason, prescription.SafetyAlerts), prescription.RefillOfPrescriptionId);
    }

    private sealed record Signed(IReadOnlyDictionary<Guid, int> Sequence, IReadOnlySet<string> Overridden, Guid? SourcePrescriptionId);

    /// <summary>An alert as the prescription keeps the ones it was signed with (JSON).</summary>
    private sealed record SignedAlert(string? Key, bool IsBlocking);
}

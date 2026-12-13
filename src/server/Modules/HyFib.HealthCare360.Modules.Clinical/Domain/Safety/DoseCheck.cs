using System.Globalization;

namespace HyFib.HealthCare360.Modules.Clinical.Domain.Safety;

/// <summary>
/// Maximum daily dose check (ERX-02). Daily amounts are summed per ingredient across the new prescription and the
/// patient's current medications, because the real danger is the total (for example paracetamol from a plain tablet
/// plus a combination brand). When a limit exists but the dose text cannot be converted to mg, the prescriber is told
/// the dose was not verified instead of the check being silently skipped. Daily methotrexate is always flagged. A dose
/// per kilogram ("15 mg/kg") is worked out from the patient's last recorded weight, and is not verified when no weight is
/// recorded (review medication-safety-1). Doses of the same medicine already given on the ward in the 24 hours before a
/// medicine typed in on the chart (<paramref name="given"/>) are added to its day's total, each as the one dose it was
/// (SRS revision 2.7): several typed-in doses cannot add up past the maximum.
/// </summary>
public static class DoseCheck
{
    private const string Methotrexate = "methotrexate";

    public static IEnumerable<SafetyAlert> Run(
        IReadOnlyList<SafetyDrug> items, IReadOnlyList<SafetyDrug> current, IReadOnlyList<SafetyDoseLimit> limits, PatientWeight? weight = null,
        IReadOnlyList<SafetyDrug>? given = null)
    {
        foreach (var item in items.Where(i => i.Components.Any(c => DrugNames.ContainsTerm(c, Methotrexate)) && IsDailySchedule(i)))
        {
            yield return new SafetyAlert($"high-alert:methotrexate:{item.Id}", SafetyAlertKind.HighAlertMedication, SafetyAlertSeverity.Major, IsBlocking: true,
                $"{item.DrugName}: methotrexate for arthritis/psoriasis is taken ONCE A WEEK. A daily schedule has caused fatal overdoses — check the frequency.",
                "Use the Weekly frequency and write the day of the week in the instructions.", [item.Id]);
        }

        var normalizedLimits = limits
            .Select(l => (Limit: l, Name: DrugNames.Components(l.GenericName).FirstOrDefault() ?? string.Empty, Route: DrugNames.Normalize(l.Route)))
            .Where(l => l.Name.Length > 0 && l.Limit.MaxDailyDoseMg > 0)
            .ToList();
        if (normalizedLimits.Count == 0)
        {
            yield break;
        }

        var totals = new Dictionary<string, (SafetyDoseLimit Limit, decimal Mg, List<(SafetyDrug Drug, decimal Mg)> Parts)>(StringComparer.Ordinal);
        foreach (var drug in items.Concat(current).Concat(given ?? []))
        {
            foreach (var (component, dailyMg) in DailyMgByComponent(drug, weight))
            {
                var route = DrugNames.Normalize(drug.Route);
                var match = normalizedLimits.FirstOrDefault(l =>
                    DrugNames.ContainsTerm(component, l.Name) && (l.Route.Length == 0 || route.Length == 0 || DrugNames.ContainsTerm(route, l.Route)));
                if (match.Limit is null)
                {
                    continue;
                }

                if (dailyMg is null)
                {
                    if (!drug.IsCurrentMedication)
                    {
                        var perKgWithNoWeight = weight is null && DoseCalculator.ParseDosePerKg(drug.Dose) is not null;
                        yield return new SafetyAlert($"dose-unverified:{match.Name}:{drug.Id}", SafetyAlertKind.DoseUnverified, SafetyAlertSeverity.Minor, IsBlocking: false,
                            perKgWithNoWeight
                                ? $"The daily dose of {component} in {drug.DrugName} is written per kilogram, and no weight is recorded for the patient, so it could not be checked automatically. Confirm it is within {Format(match.Limit.MaxDailyDoseMg)} mg/day."
                                : $"The daily dose of {component} in {drug.DrugName} could not be checked automatically. Confirm it is within {Format(match.Limit.MaxDailyDoseMg)} mg/day.",
                            perKgWithNoWeight
                                ? "Record the patient's weight with their vitals, then check again."
                                : "Write the dose as tablets or mg (for example \"1 tab\" or \"500 mg\") with the strength and frequency to enable the check.", [drug.Id]);
                    }

                    continue;
                }

                if (!totals.TryGetValue(match.Name, out var entry))
                {
                    entry = (match.Limit, 0m, new List<(SafetyDrug Drug, decimal Mg)>());
                }

                entry.Parts.Add((drug, dailyMg.Value));
                totals[match.Name] = (entry.Limit, entry.Mg + dailyMg.Value, entry.Parts);
            }
        }

        foreach (var (name, total) in totals)
        {
            if (total.Mg <= total.Limit.MaxDailyDoseMg || total.Parts.All(p => p.Drug.IsCurrentMedication))
            {
                continue;
            }

            var newIds = total.Parts.Where(p => !p.Drug.IsCurrentMedication).Select(p => p.Drug.Id).Distinct().ToList();
            var breakdown = string.Join("; ", total.Parts.Select(p => $"{p.Drug.Label}: {Format(p.Mg)} mg/day{ByWeight(p.Drug, weight)}"));
            yield return new SafetyAlert($"max-dose:{name}:{string.Join(',', newIds)}", SafetyAlertKind.MaxDose, SafetyAlertSeverity.Major, IsBlocking: true,
                $"MAXIMUM DOSE: total {name} would be {Format(total.Mg)} mg/day, above the maximum of {Format(total.Limit.MaxDailyDoseMg)} mg/day.",
                breakdown, newIds);
        }
    }

    /// <summary>
    /// Daily mg per ingredient; a null value means the ingredient's dose cannot be computed from the text (or, for a dose per
    /// kilogram, without <paramref name="weight"/>).
    /// </summary>
    public static IReadOnlyList<(string Component, decimal? DailyMg)> DailyMgByComponent(SafetyDrug drug, PatientWeight? weight = null)
    {
        var components = drug.Components;
        if (components.Count == 0)
        {
            return [];
        }

        // The limit is per day, so a weekly or one-off dose counts once on the day it is taken.
        var perDay = drug.Frequency is DoseFrequency.Weekly or DoseFrequency.STAT
            ? 1m
            : DoseCalculator.DosesPerDay(drug.Frequency, drug.CustomFrequency, drug.DosesPerDay, drug.MinIntervalHours);
        var perAdministration = PerAdministrationMg(drug, components.Count, weight);

        return components
            .Select((c, index) => (Component: c, DailyMg: perDay is > 0 && perAdministration is { } doses ? doses[index] * perDay : (decimal?)null))
            .ToList();
    }

    private static IReadOnlyList<decimal>? PerAdministrationMg(SafetyDrug drug, int componentCount, PatientWeight? weight)
    {
        if (DoseCalculator.ParseDose(drug.Dose) is not { } dose)
        {
            // A dose per kilogram of one ingredient, by the patient's weight; "15 mg/kg" of a combination is ambiguous.
            return componentCount == 1 && PerKgByWeight(drug, weight) is { } byWeight ? [byWeight.PerKg * byWeight.Kg] : null;
        }

        if (dose.Unit == AmountUnit.Mg)
        {
            // A mass dose of a combination product ("500 mg" of what?) is ambiguous.
            return componentCount == 1 ? [dose.Value] : null;
        }

        var perUnit = dose.Unit switch
        {
            AmountUnit.Count => DoseCalculator.ParseStrengthMg(drug.Strength),
            AmountUnit.Ml => DoseCalculator.ParseConcentrationMgPerMl(drug.Strength),
            _ => [],
        };
        return perUnit.Count == componentCount ? perUnit.Select(mg => mg * dose.Value).ToList() : null;
    }

    /// <summary>The dose per kilogram of <paramref name="drug"/> and the weight it is worked out from; null for any other dose, or with no weight.</summary>
    private static (decimal PerKg, decimal Kg, DateOnly RecordedOn)? PerKgByWeight(SafetyDrug drug, PatientWeight? weight) =>
        weight is { Kg: > 0 } && DoseCalculator.ParseDose(drug.Dose) is null && DoseCalculator.ParseDosePerKg(drug.Dose) is { } perKg
            ? (perKg.Value, weight.Kg, weight.RecordedOn)
            : null;

    /// <summary>How a dose per kilogram was worked out, for the breakdown: " (100 mg/kg × 20 kg, weighed on 5 Dec 2026)".</summary>
    private static string ByWeight(SafetyDrug drug, PatientWeight? weight) =>
        PerKgByWeight(drug, weight) is { } w
            ? $" ({Format(w.PerKg)} mg/kg × {Format(w.Kg)} kg, weighed on {w.RecordedOn.ToString("d MMM yyyy", CultureInfo.InvariantCulture)})"
            : string.Empty;

    private static bool IsDailySchedule(SafetyDrug drug) => drug.Frequency switch
    {
        DoseFrequency.Weekly or DoseFrequency.STAT => false,
        DoseFrequency.Custom => DoseCalculator.DosesPerDay(drug.Frequency, drug.CustomFrequency, drug.DosesPerDay, drug.MinIntervalHours) is not { } perDay || perDay >= 1m,
        _ => true,
    };

    private static string Format(decimal value) => Math.Round(value, 2).ToString("0.##", CultureInfo.InvariantCulture);
}

namespace HyFib.HealthCare360.Modules.Clinical.Domain;

public enum TemperatureUnit
{
    Celsius = 0,
    Fahrenheit,
}

/// <summary>When a capillary/plasma glucose was taken — the normal range depends on it.</summary>
public enum GlucoseTiming
{
    Random = 0,
    Fasting,
    PostPrandial,
}

/// <summary>
/// One set of vital signs. Recorded against the patient (not only an encounter) because nurses take vitals at triage,
/// in wards and at health-checkup stations before any doctor opens an encounter. Rows are never deleted; a wrong
/// entry is marked "entered in error" so the chart shows what was seen at the time.
/// </summary>
public sealed class VitalSigns : AuditableEntity
{
    public Guid PatientId { get; set; }
    public Guid? EncounterId { get; set; }

    /// <summary>
    /// The visit the set was taken for, from the visit the vitals screen was opened on (or the encounter's): an out-patient
    /// visit's vitals step is done by a set of its own (SRS OPW-02). Null for sets taken outside a visit, and for those taken
    /// before sets named one.
    /// </summary>
    public Guid? VisitId { get; set; }

    public Guid? FacilityId { get; set; }
    public DateTimeOffset RecordedAt { get; set; }
    public Guid? RecordedByUserId { get; set; }

    /// <summary>Temperature as entered, in <see cref="TemperatureUnit"/>.</summary>
    public decimal? Temperature { get; set; }

    public TemperatureUnit TemperatureUnit { get; set; }
    public int? Pulse { get; set; }
    public int? RespiratoryRate { get; set; }
    public int? SystolicBp { get; set; }
    public int? DiastolicBp { get; set; }
    public int? SpO2 { get; set; }

    /// <summary>SpO₂ taken on supplemental oxygen (a "normal" saturation on oxygen is still clinically significant).</summary>
    public bool OnSupplementalOxygen { get; set; }

    public decimal? HeightCm { get; set; }
    public decimal? WeightKg { get; set; }

    /// <summary>Computed from height and weight on save (kg/m², one decimal).</summary>
    public decimal? Bmi { get; private set; }

    /// <summary>Numeric pain rating 0–10.</summary>
    public int? PainScore { get; set; }

    /// <summary>Blood glucose in mg/dL.</summary>
    public decimal? BloodGlucose { get; set; }

    public GlucoseTiming GlucoseTiming { get; set; }

    /// <summary>Glasgow Coma Scale total (3–15).</summary>
    public int? Gcs { get; set; }

    /// <summary>Level of consciousness on the ACVPU scale, for NEWS2.</summary>
    public Consciousness? Consciousness { get; set; }

    /// <summary>The NEWS2 oxygen-saturation scale: 2 only when a doctor has prescribed a target of 88–92 %.</summary>
    public SpO2Scale SpO2Scale { get; set; } = SpO2Scale.Scale1;

    /// <summary>How hard a child is working to breathe, for the paediatric early warning score (PEWS); null when not assessed.</summary>
    public RespiratoryDistress? RespiratoryDistress { get; set; }

    /// <summary>
    /// Pregnant, or within six weeks after a delivery, when the set was recorded (from her pregnancy flag, the birth
    /// register or a maternity stay, <see cref="Obstetrics"/>): the set is scored on the maternity early warning score
    /// (MEWS), never on NEWS2, with the postnatal pulse bands after a delivery. Null otherwise, and for sets recorded
    /// before HC360 looked.
    /// </summary>
    public ObstetricStage? ObstetricStage { get; set; }

    /// <summary>
    /// PEWS was switched on where the set was recorded (Clinical's <c>clinical.pews.enabled</c>), kept with the set: a
    /// child's set is scored on PEWS, and escalated, only when it was on then, and reads the same whatever the switch says
    /// later. False for sets recorded before PEWS existed, when no child was scored on it.
    /// </summary>
    public bool PewsEnabled { get; set; }

    public string? Notes { get; set; }
    public bool IsEnteredInError { get; private set; }
    public string? EnteredInErrorReason { get; private set; }

    public decimal? TemperatureCelsius => Temperature is { } t
        ? TemperatureUnit == TemperatureUnit.Fahrenheit ? Math.Round((t - 32m) * 5m / 9m, 1) : t
        : null;

    public void ComputeBmi() => Bmi = BodyMassIndex.Compute(HeightCm, WeightKg);

    public Result MarkEnteredInError(string reason)
    {
        if (IsEnteredInError)
        {
            return Error.Rule("vitals.already_voided", "These vitals are already marked as entered in error.");
        }

        IsEnteredInError = true;
        EnteredInErrorReason = reason.Trim();

        // The ward closes the escalation these vital signs raised, so a score that was never real holds nobody's discharge.
        Raise(new VitalSignsEnteredInError(Id, PatientId, EnteredInErrorReason));
        return Result.Success();
    }

    public News2Reading ToNews2Reading() =>
        new(RespiratoryRate, SpO2, SpO2Scale, OnSupplementalOxygen, SystolicBp, Pulse, Consciousness, TemperatureCelsius);

    public EarlyWarningReading ToEarlyWarningReading() =>
        new(RespiratoryRate, SpO2, SpO2Scale, OnSupplementalOxygen, SystolicBp, DiastolicBp, Pulse, Consciousness, TemperatureCelsius, RespiratoryDistress);

    /// <summary>The hospital's calendar day (India time) of <see cref="RecordedAt"/>: the day the set is scored for.</summary>
    public DateOnly RecordedOn => EarlyWarning.HospitalDay(RecordedAt);

    /// <summary>The early warning chart the set is scored on (<see cref="EarlyWarning.ChartFor"/>), by the age on <see cref="RecordedOn"/> and <see cref="ObstetricStage"/>.</summary>
    public EarlyWarningChart ChartFor(DateOnly? dateOfBirth) => EarlyWarning.ChartFor(dateOfBirth, ObstetricStage, RecordedOn);

    /// <summary>
    /// The set's early warning score on the chart the patient was scored on when it was taken (<see cref="EarlyWarning"/>):
    /// by the age on <see cref="RecordedOn"/> and <see cref="ObstetricStage"/>. Null when nothing that chart reads was
    /// measured, or when the chart is PEWS and PEWS was not switched on when the set was recorded (<see cref="PewsEnabled"/>).
    /// </summary>
    public EarlyWarningScore? Score(DateOnly? dateOfBirth) =>
        EarlyWarning.Score(ToEarlyWarningReading(), dateOfBirth, ObstetricStage, RecordedOn, PewsEnabled);

    /// <summary>
    /// Tells the other modules a set of vital signs was taken, with its early warning score (NEWS2, PEWS or MEWS; null
    /// when nothing the chart reads was measured), and the NEWS2 fields when the chart is NEWS2: the ward escalates a score
    /// that calls for an urgent review or an emergency response. A set taken for a visit also resolves the visit's vitals
    /// (<see cref="VisitVitalsResolved"/>). Call once, before saving.
    /// </summary>
    public void MarkRecorded(EarlyWarningScore? score)
    {
        var news2 = score is { Chart: EarlyWarningChart.News2 } ? score : null;
        Raise(new VitalSignsRecorded(Id, PatientId, FacilityId, RecordedAt, RecordedByUserId, news2?.Total, news2?.Parts.Any(p => p.Points == 3) ?? false,
            news2?.IsComplete ?? false, news2?.Summary, score?.ToResult()));
        if (VisitId is { } visitId && FacilityId is { } facilityId)
        {
            Raise(new VisitVitalsResolved(visitId, PatientId, facilityId, Id, null, RecordedByUserId, RecordedAt));
        }
    }

    public VitalReading ToReading() => new(
        TemperatureCelsius, Pulse, RespiratoryRate, SystolicBp, DiastolicBp, SpO2, OnSupplementalOxygen, Bmi, PainScore,
        BloodGlucose, GlucoseTiming, Gcs);
}

public static class BodyMassIndex
{
    /// <summary>BMI = kg / m², rounded to one decimal; null unless both values are plausible.</summary>
    public static decimal? Compute(decimal? heightCm, decimal? weightKg)
    {
        if (heightCm is not > 30m || weightKg is not > 0m)
        {
            return null;
        }

        var metres = heightCm.Value / 100m;
        return Math.Round(weightKg.Value / (metres * metres), 1, MidpointRounding.AwayFromZero);
    }
}

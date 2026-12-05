using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Services;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Realtime;
using HyFib.HealthCare360.Platform.Settings;

namespace HyFib.HealthCare360.Modules.Clinical.Features.Vitals;

/// <summary>/api/v1/emr — vital signs with age-aware abnormal-range flags (EMR-03, EHR-01).</summary>
internal static class VitalEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/emr").WithTags("EMR");

        group.MapGet("/patients/{patientId:guid}/vitals", List).RequirePermission(ClinicalPermissions.EmrRead);
        group.MapPost("/patients/{patientId:guid}/vitals", Record).RequirePermission(ClinicalPermissions.VitalsRecord).WithValidation<RecordVitalsRequest>();
        group.MapPost("/patients/{patientId:guid}/vitals/preview", Preview).RequirePermission(ClinicalPermissions.VitalsRecord).WithValidation<RecordVitalsRequest>();
        group.MapPost("/vitals/{id:guid}/entered-in-error", EnteredInError).RequirePermission(ClinicalPermissions.VitalsRecord).WithValidation<EnteredInErrorRequest>();
    }

    private static async Task<IResult> List(Guid patientId, [AsParameters] PageQuery query, Guid? encounterId, DateOnly? from, DateOnly? to,
        bool? includeEnteredInError, ClinicalAccess access, HospitalDbContext db, TimeProvider time, CancellationToken ct)
    {
        var opened = await access.OpenAsync(patientId, "Viewed vital signs", ct);
        if (opened.IsFailure)
        {
            return opened.Error!.ToProblem();
        }

        var vitals = db.Set<VitalSigns>().AsNoTracking().Where(v => v.PatientId == patientId);
        if (includeEnteredInError != true)
        {
            vitals = vitals.Where(v => !v.IsEnteredInError);
        }

        if (encounterId is not null)
        {
            vitals = vitals.Where(v => v.EncounterId == encounterId);
        }

        if (from is { } f)
        {
            var start = ClinicalClock.StartOfDayUtc(f);
            vitals = vitals.Where(v => v.RecordedAt >= start);
        }

        if (to is { } t)
        {
            var end = ClinicalClock.StartOfDayUtc(t.AddDays(1));
            vitals = vitals.Where(v => v.RecordedAt < end);
        }

        var dob = await DateOfBirthAsync(db, patientId, ct);
        var today = time.Today();
        var page = await vitals.OrderByDescending(v => v.RecordedAt).ToPagedResultAsync(query.ToRequest(), ct);

        // Each set is scored as PEWS stood where and when it was taken (kept with the set), not as the switch stands now: a
        // child's set that raised a PEWS escalation still shows its score, and one taken while PEWS was off shows none.
        return TypedResults.Ok(page.Map(v => ToDto(v, dob, today)));
    }

    private static async Task<IResult> Record(Guid patientId, RecordVitalsRequest request, ClinicalAccess access, HospitalDbContext db, ICurrentUser user,
        IAdmissionDirectory admissions, ISettingsService settings, INotificationService notifications, IRealtimePublisher realtime, TimeProvider time,
        CancellationToken ct)
    {
        var allowed = await access.EnsureCanRecordAsync(patientId, ct);
        if (allowed.IsFailure)
        {
            return allowed.Error!.ToProblem();
        }

        Encounter? encounter = null;
        if (request.EncounterId is { } encounterId)
        {
            encounter = await db.Set<Encounter>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).FirstOrDefaultAsync(e => e.Id == encounterId, ct);
            if (encounter is null || encounter.PatientId != patientId)
            {
                return Error.Field("encounterId", "This encounter does not belong to the patient.").ToProblem();
            }
        }

        var visit = await VisitOfAsync(db, patientId, request, encounter, time, ct);
        if (visit.IsFailure)
        {
            return visit.Error!.ToProblem();
        }

        var vitals = Build(patientId, request, time);
        vitals.VisitId = visit.Value;
        vitals.FacilityId = user.FacilityId;
        vitals.RecordedByUserId = user.UserId;
        var dateOfBirth = await DateOfBirthAsync(db, patientId, ct);

        // Scored on the chart for the patient as they are on the hospital day the set was taken (MEWS while pregnant or within
        // six weeks after a delivery, PEWS under 16 where the hospital has switched it on, NEWS2 otherwise); the stage is kept
        // with the set, so it reads the same later. A child's set with PEWS off has no score, so raises no escalation.
        vitals.ObstetricStage = await ObstetricRecords.StageAsync(db, admissions, patientId, vitals.RecordedAt, ct);
        vitals.PewsEnabled = await EarlyWarningSettings.PewsEnabledAsync(settings, user.FacilityId, ct);
        vitals.MarkRecorded(vitals.Score(dateOfBirth));

        // Saved in a transaction, so an escalation the set raises (Inpatient, before the commit) takes the stay's lock, as a
        // discharge does, and is never added to a stay that a discharge closed meanwhile.
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            db.Add(vitals);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }

        var dto = ToDto(vitals, dateOfBirth, time.Today());
        await realtime.PublishAsync(Topics.Patient(patientId), "clinical.vitals.recorded", new { vitals.Id }, ct);
        if (dto.Flags.Any(f => f.Severity == FlagSeverity.Critical) && encounter is not null)
        {
            // Critical vitals taken by nursing staff must reach the treating doctor immediately (EHR-03).
            var users = await db.Set<User>().Where(u => u.PractitionerId == encounter.PractitionerId && u.IsActive).Select(u => u.Id).ToListAsync(ct);
            var uhid = await db.Set<Patient>().Where(p => p.Id == patientId).Select(p => p.Uhid).FirstOrDefaultAsync(ct);
            await notifications.NotifyUsersAsync(users, "Critical vital signs",
                $"{uhid}: {string.Join("; ", dto.Flags.Where(f => f.Severity == FlagSeverity.Critical).Select(f => f.Message))}",
                $"/emr/patients/{patientId}", "clinical", "critical", ct);
        }

        return TypedResults.Created($"/api/v1/emr/patients/{patientId}/vitals", dto);
    }

    /// <summary>Flags for values being typed, before saving (live banner colouring on the vitals form).</summary>
    private static async Task<IResult> Preview(Guid patientId, RecordVitalsRequest request, HospitalDbContext db, TimeProvider time, CancellationToken ct)
    {
        var vitals = Build(patientId, request, time);
        return TypedResults.Ok(VitalSignsAssessor.Assess(vitals.ToReading(), await DateOfBirthAsync(db, patientId, ct), time.Today()));
    }

    private static async Task<IResult> EnteredInError(Guid id, EnteredInErrorRequest request, ClinicalAccess access, HospitalDbContext db,
        TimeProvider time, CancellationToken ct)
    {
        var vitals = await db.Set<VitalSigns>().FirstOrDefaultAsync(v => v.Id == id, ct);
        if (vitals is null)
        {
            return Error.NotFound("Vital signs", id).ToProblem();
        }

        var allowed = await access.EnsureCanOpenAsync(vitals.PatientId, ct);
        if (allowed.IsFailure)
        {
            return allowed.Error!.ToProblem();
        }

        var result = vitals.MarkEnteredInError(request.Reason);
        if (result.IsFailure)
        {
            return result.Error!.ToProblem();
        }

        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(ToDto(vitals, await DateOfBirthAsync(db, vitals.PatientId, ct), time.Today()));
    }

    private static VitalSigns Build(Guid patientId, RecordVitalsRequest r, TimeProvider time)
    {
        var vitals = new VitalSigns
        {
            PatientId = patientId,
            EncounterId = r.EncounterId,
            RecordedAt = r.RecordedAt ?? time.GetUtcNow(),
            Temperature = r.Temperature,
            TemperatureUnit = r.TemperatureUnit,
            Pulse = r.Pulse,
            RespiratoryRate = r.RespiratoryRate,
            SystolicBp = r.SystolicBp,
            DiastolicBp = r.DiastolicBp,
            SpO2 = r.SpO2,
            OnSupplementalOxygen = r.OnSupplementalOxygen,
            HeightCm = r.HeightCm,
            WeightKg = r.WeightKg,
            PainScore = r.PainScore,
            BloodGlucose = r.BloodGlucose,
            GlucoseTiming = r.GlucoseTiming,
            Gcs = r.Gcs,
            Consciousness = r.Consciousness,
            SpO2Scale = r.SpO2Scale,
            RespiratoryDistress = r.RespiratoryDistress,
            Notes = string.IsNullOrWhiteSpace(r.Notes) ? null : r.Notes.Trim(),
        };
        vitals.ComputeBmi();
        return vitals;
    }

    private static Task<DateOnly?> DateOfBirthAsync(HospitalDbContext db, Guid patientId, CancellationToken ct) =>
        db.Set<Patient>().Where(p => p.Id == patientId).Select(p => p.DateOfBirth).FirstOrDefaultAsync(ct);

    /// <summary>
    /// The visit the set is taken for (SRS OPW-02): the one the vitals screen names, which must be the patient's (and the
    /// encounter's, when both are given); else the encounter's visit; else, with no encounter either, the patient's one open
    /// out-patient visit or teleconsultation of the day at this facility, if there is exactly one. None otherwise: a set taken
    /// on the ward or outside a visit counts for no visit's journey.
    /// </summary>
    private static async Task<Result<Guid?>> VisitOfAsync(HospitalDbContext db, Guid patientId, RecordVitalsRequest request, Encounter? encounter,
        TimeProvider time, CancellationToken ct)
    {
        if (request.VisitId is { } visitId)
        {
            var owner = await db.Set<Visit>().AsNoTracking().Where(v => v.Id == visitId).Select(v => (Guid?)v.PatientId).FirstOrDefaultAsync(ct);
            if (owner != patientId)
            {
                return Error.Field("visitId", "This visit does not belong to the patient.");
            }

            if (encounter?.VisitId is { } encounterVisit && encounterVisit != visitId)
            {
                return Error.Field("visitId", "The encounter belongs to another visit.");
            }

            return (Guid?)visitId;
        }

        if (encounter is not null)
        {
            return encounter.VisitId;
        }

        return await OutpatientVisits.OpenTodayAsync(db, patientId, time, ct);
    }

    /// <summary>
    /// The set as the chart shows it: the vital-sign flags for the patient's age today, and the early warning score on the
    /// chart the patient was scored on when the set was taken (none for a set entered in error), or why it has none: PEWS
    /// not switched on when the set was taken (<see cref="VitalSigns.PewsEnabled"/>), or none of the chart's parameters taken.
    /// </summary>
    internal static VitalsDto ToDto(VitalSigns v, DateOnly? dateOfBirth, DateOnly today)
    {
        var score = v.IsEnteredInError ? null : v.Score(dateOfBirth);
        return new(
            v.Id, v.PatientId, v.EncounterId, v.RecordedAt, v.RecordedByUserId, v.Temperature, v.TemperatureUnit, v.TemperatureCelsius, v.Pulse, v.RespiratoryRate,
            v.SystolicBp, v.DiastolicBp, v.SpO2, v.OnSupplementalOxygen, v.HeightCm, v.WeightKg, v.Bmi, v.PainScore, v.BloodGlucose, v.GlucoseTiming, v.Gcs,
            v.Notes, v.IsEnteredInError, v.EnteredInErrorReason,
            v.IsEnteredInError ? [] : VitalSignsAssessor.Assess(v.ToReading(), dateOfBirth, today),
            v.Consciousness, v.SpO2Scale,
            score is { Chart: EarlyWarningChart.News2 } ? News2.Score(v.ToNews2Reading(), dateOfBirth, v.RecordedOn) : null,
            v.RespiratoryDistress, v.ObstetricStage, score,
            score is null && !v.IsEnteredInError ? EarlyWarning.WhyNoScore(v.ChartFor(dateOfBirth), v.PewsEnabled) : null,
            v.VisitId);
    }
}

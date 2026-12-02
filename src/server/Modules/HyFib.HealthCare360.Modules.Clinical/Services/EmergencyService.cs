using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Domain.Emergency;
using HyFib.HealthCare360.Modules.Clinical.Features.Emergency;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Documents;
using HyFib.HealthCare360.Platform.Messaging;
using HyFib.HealthCare360.Platform.Numbering;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Settings;
using HyFib.HealthCare360.Platform.Realtime;
using Npgsql;

namespace HyFib.HealthCare360.Modules.Clinical.Services;

/// <summary>What closing an emergency case was asked for: the disposition, when, the notes, the time of death, the certificate's path and the police intimation, as they stood.</summary>
public sealed record ErDispositionAskPayload(
    Guid CaseId,
    EmergencyDisposition Disposition,
    DateTimeOffset AskedAt,
    string Notes,
    DateTimeOffset? DiedAt,
    bool CertificatePendingPostMortem,
    string? OverrideReason,
    ErPoliceIntimation? PoliceIntimation);

/// <summary>
/// The emergency department: each emergency visit opens a case; the triage nurse grades it on the Emergency Severity
/// Index (and the triage vitals go to the patient's chart), the doctor sees the patient and decides where they go, and a
/// medico-legal case is entered in the MLC register and reported to the police. The ER board shows the open cases, most
/// urgent first, with the waits that the department is measured by.
/// </summary>
/// <remarks>
/// A death or an abscondence is not on one person's word (wave 3), as on the ward (Inpatient's <c>DischargeService</c>):
/// <list type="bullet">
/// <item>A death closes at once only with the patient's death certificate a second doctor confirmed
/// (<see cref="DeathCertificateStandings"/>, <see cref="ErDeath"/>). Without one, a medico-legal death whose certificate
/// waits for the post-mortem (<see cref="ErDeathPendingPostMortemApproval"/>), or any other through the emergency override
/// with the doctor's clinical reason, audited at Critical (<see cref="ErDeathOverrideApproval"/>), closes only when a second
/// doctor approves. With a certificate, the time declared agrees with the certificate's. Closed, the patient is marked
/// deceased (<see cref="PatientDeaths"/>) from the certificate's time of death, or else the declared one.</item>
/// <item>An abscondence closes only when another doctor of the department approves (<see cref="ErAbscondedApproval"/>).</item>
/// <item>A medico-legal case that ends in either needs the police told first (after the patient arrived), unless the MLC
/// register records the intimation.</item>
/// </list>
/// Until it is approved the patient stays on the board, and the case is closed no other way (every closing is made under
/// the case's lock); a rejected request changes nothing, and an approval closes only the case as it was asked for.
/// </remarks>
internal sealed class EmergencyService(
    HospitalDbContext db,
    INumberSeries numbers,
    PatientAccessGuard guard,
    IRealtimePublisher realtime,
    AgainstAdviceDeclarations againstAdvice,
    DeathCertificateStandings certificates,
    PatientDeaths deaths,
    IApprovals approvals,
    IAuditLogger audit,
    ICurrentUser currentUser,
    IAdmissionDirectory admissions,
    ISettingsService settings,
    TimeProvider time)
{
    public const string ChangedEvent = "er.changed";

    /// <summary>An emergency case closed as absconded: another doctor of the department approves.</summary>
    public const string AbscondedKind = "clinical.er_absconded";

    /// <summary>A medico-legal emergency death closed before its certificate, which waits for the post-mortem: a second doctor approves.</summary>
    public const string DeathPendingPostMortemKind = "clinical.er_death_pending_postmortem";

    /// <summary>Any other emergency death closed without its certificate, through the emergency override: a second doctor approves.</summary>
    public const string DeathOverrideKind = "clinical.er_death_without_certificate";

    private static readonly string[] DepartureKinds = [AbscondedKind, DeathPendingPostMortemKind, DeathOverrideKind];

    private const string Restricted = "Restricted";

    public Task<EmergencyCase?> FindAsync(Guid id, CancellationToken ct) => db.Set<EmergencyCase>().AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct);

    public async Task<ErBoard> BoardAsync(CancellationToken ct)
    {
        var cases = await db.Set<EmergencyCase>().AsNoTracking().Where(c => c.Disposition == null).ToListAsync(ct);
        var caseIds = cases.Select(c => c.Id).ToList();
        var complaints = (await db.Set<EsiTriage>().AsNoTracking().Where(t => caseIds.Contains(t.CaseId))
                .Select(t => new { t.CaseId, t.AssessedAt, t.ChiefComplaint }).ToListAsync(ct))
            .GroupBy(t => t.CaseId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(t => t.AssessedAt).First().ChiefComplaint);
        var visitIds = cases.Select(c => c.VisitId).ToList();
        var visits = await db.Set<Visit>().AsNoTracking().Where(v => visitIds.Contains(v.Id))
            .ToDictionaryAsync(v => v.Id, v => new { v.ChiefComplaint, v.IsMlc, v.MlcNumber }, ct);
        var mlcs = await db.Set<MlcRecord>().AsNoTracking().Where(m => visitIds.Contains(m.VisitId)).ToDictionaryAsync(m => m.VisitId, ct);
        var people = await PeopleAsync(cases.Select(c => c.PatientId), ct);
        var bayIds = cases.Where(c => c.BayId != null).Select(c => c.BayId!.Value).ToList();
        var bays = await db.Set<ErBay>().AsNoTracking().Where(b => bayIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id, b => b.Code, ct);
        var now = time.GetUtcNow();
        var closing = await WaitingClosingsAsync(caseIds, ct);
        var rows = cases
            .Select(c =>
            {
                var person = people[c.PatientId];
                var visit = visits.GetValueOrDefault(c.VisitId);
                var mlc = mlcs.GetValueOrDefault(c.VisitId);
                return new ErBoardRow(
                    c.Id, c.VisitId, c.PatientId, person.Name, person.Uhid, person.Gender?.ToString(), person.AgeYears, c.ArrivedAt, c.ArrivalMode, c.Level,
                    complaints.GetValueOrDefault(c.Id) ?? visit?.ChiefComplaint, Minutes(c.ArrivedAt, now), c.TriagedAt is { } t ? Minutes(c.ArrivedAt, t) : null,
                    c.DoctorSeenAt is { } d ? Minutes(c.ArrivedAt, d) : null, c.DoctorName, visit?.IsMlc ?? false, mlc?.Number ?? visit?.MlcNumber,
                    mlc?.IntimationOverdue(now) ?? false, c.Version, c.BayId, c.BayId is { } bay ? bays.GetValueOrDefault(bay) : null,
                    closing.TryGetValue(c.Id, out var waiting) ? waiting : null);
            })
            .OrderBy(r => r.Level ?? 0)
            .ThenBy(r => r.ArrivedAt)
            .ToList();
        return new ErBoard(rows, rows.Count(r => r.Level is null), [.. Enumerable.Range(1, 5).Select(l => rows.Count(r => r.Level == l))]);
    }

    public async Task<EmergencyCaseDetail> DetailAsync(EmergencyCase c, CancellationToken ct)
    {
        var person = (await PeopleAsync([c.PatientId], ct))[c.PatientId];
        var triages = await db.Set<EsiTriage>().AsNoTracking().Where(t => t.CaseId == c.Id).OrderByDescending(t => t.AssessedAt).ToListAsync(ct);
        var mlc = await db.Set<MlcRecord>().AsNoTracking().FirstOrDefaultAsync(m => m.VisitId == c.VisitId, ct);
        var bayCode = c.BayId is { } bayId ? await db.Set<ErBay>().AsNoTracking().Where(b => b.Id == bayId).Select(b => b.Code).FirstOrDefaultAsync(ct) : null;
        var wound = mlc is null ? null : await db.Set<WoundCertificate>().AsNoTracking().FirstOrDefaultAsync(w => w.MlcRecordId == mlc.Id, ct);
        var isMlc = mlc is not null || await db.Set<Visit>().AsNoTracking().Where(v => v.Id == c.VisitId).Select(v => v.IsMlc).FirstOrDefaultAsync(ct);
        return new EmergencyCaseDetail(
            c.Id, c.VisitId, c.PatientId, person.Name, person.Uhid, person.Gender?.ToString(), person.AgeYears, c.ArrivedAt, c.ArrivalMode, c.Level, c.TriagedAt,
            c.DoctorSeenAt, c.DoctorName, c.Disposition, c.DisposedAt, c.DisposedByName, c.DispositionNotes, c.ReferredTo,
            triages.Select(Dto).ToList(), mlc is null ? null : Dto(mlc, person.Gender), c.Version,
            c.LamaSignedBy is { } signedBy
                ? new AgainstAdviceDto(signedBy, c.LamaSignatoryName, c.LamaRelationship, c.LamaDoctorName ?? string.Empty, c.LamaWitnessName ?? string.Empty, c.LamaSignedFormFileId)
                : null,
            c.BayId, bayCode, c.BayAssignedAt, wound is null ? null : Dto(wound), isMlc, Departure(c),
            c.IsOpen ? await PendingDispositionAsync(c.Id, ct) : null,
            c.IsOpen ? await DeathCertificateAsync(c.PatientId, isMlc, ct) : null);
    }

    /// <summary>The closing of this case waiting for a second person (died without its certificate, or absconded), if any.</summary>
    public async Task<ErPendingDisposition?> PendingDispositionAsync(Guid caseId, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var request = await db.Set<ApprovalRequest>().AsNoTracking()
            .Where(r => DepartureKinds.Contains(r.Kind) && r.SubjectType == nameof(EmergencyCase) && r.SubjectId == caseId
                        && r.Status == ApprovalStatus.Pending && r.ExpiresAt > now)
            .OrderByDescending(r => r.RequestedAt)
            .Select(r => new { r.Id, r.Kind, r.Summary, r.RequestedByName, r.RequestedAt })
            .FirstOrDefaultAsync(ct);
        return request is null
            ? null
            : new ErPendingDisposition(request.Id, request.Kind == AbscondedKind ? EmergencyDisposition.Absconded : EmergencyDisposition.Died, request.Summary,
                request.RequestedByName, request.RequestedAt);
    }

    /// <summary>What the cases' waiting closings are (died or absconded), for the board and the bay view to say so beside the patient.</summary>
    private async Task<Dictionary<Guid, EmergencyDisposition>> WaitingClosingsAsync(IReadOnlyCollection<Guid> caseIds, CancellationToken ct)
    {
        if (caseIds.Count == 0)
        {
            return [];
        }

        var now = time.GetUtcNow();
        var waiting = await db.Set<ApprovalRequest>().AsNoTracking()
            .Where(r => DepartureKinds.Contains(r.Kind) && r.SubjectType == nameof(EmergencyCase) && caseIds.Contains(r.SubjectId)
                        && r.Status == ApprovalStatus.Pending && r.ExpiresAt > now)
            .Select(r => new { r.SubjectId, r.Kind })
            .ToListAsync(ct);
        return waiting.GroupBy(r => r.SubjectId).ToDictionary(g => g.Key, g => g.Any(r => r.Kind != AbscondedKind) ? EmergencyDisposition.Died : EmergencyDisposition.Absconded);
    }

    /// <summary>The patient's death certificate as it stands, for the doctor about to close the case as died: whether it closes it, and if not, why.</summary>
    private async Task<ErDeathCertificateDto?> DeathCertificateAsync(Guid patientId, bool medicoLegal, CancellationToken ct)
    {
        if (await certificates.ForPatientAsync(patientId, ct) is not { } certificate)
        {
            return null;
        }

        var check = ErDeath.Check(certificate, medicoLegal, pendingPostMortem: false, overrideReason: null);
        return new ErDeathCertificateDto(certificate.Id, certificate.SerialNumber, check.IsSuccess,
            check.IsSuccess
                ? $"Death certificate {certificate.Words}: the case can be closed as died, with the time of death declared within "
                  + $"{ErDeath.CertificateTimeTolerance.TotalMinutes:0} minutes of the certificate's ({DocumentFormat.DateTime(certificate.DiedAt)})."
                : check.Error!.Message,
            certificate.DiedAt, certificate.AdmissionId is not null);
    }

    /// <summary>How a death or an abscondence closed the case; null for any other disposition, or an open case.</summary>
    private static ErDepartureDto? Departure(EmergencyCase c) => c.Disposition is EmergencyDisposition.Died or EmergencyDisposition.Absconded
        ? new ErDepartureDto(
            c.DiedAt, c.DeathCertificateNumber, c.DeathCertificatePending, c.CertificatePendingPostMortem, c.CertificateOverrideReason,
            c is { PoliceStation: { } station, PoliceIntimatedAt: { } at, PoliceInformedBy: { } by } ? new ErPoliceIntimation(station, at, by, c.PoliceReference) : null,
            c.DispositionApprovedByName)
        : null;

    /// <summary>The department's bays in board order, with who is in each now.</summary>
    public async Task<ErBays> BaysAsync(CancellationToken ct)
    {
        var bays = await db.Set<ErBay>().AsNoTracking().OrderBy(b => b.DisplayOrder).ThenBy(b => b.Code).ToListAsync(ct);
        var bayIds = bays.Select(b => b.Id).ToList();
        var occupants = await db.Set<EmergencyCase>().AsNoTracking().Where(c => c.Disposition == null && c.BayId != null && bayIds.Contains(c.BayId.Value))
            .ToDictionaryAsync(c => c.BayId!.Value, ct);
        var people = await PeopleAsync(occupants.Values.Select(c => c.PatientId), ct);
        var closing = await WaitingClosingsAsync([.. occupants.Values.Select(c => c.Id)], ct);
        var rows = bays.Select(b =>
        {
            var c = occupants.GetValueOrDefault(b.Id);
            var person = c is null ? null : people[c.PatientId];
            return new ErBayDto(b.Id, b.Code, b.Area, b.DisplayOrder, b.IsActive, c?.Id, person?.Name, person?.Uhid, c?.Level, c?.BayAssignedAt, b.Version,
                c is not null && closing.TryGetValue(c.Id, out var waiting) ? waiting : null);
        }).ToList();
        return new ErBays(rows, rows.Count(r => r.IsActive && r.CaseId is null), rows.Count(r => r.CaseId is not null));
    }

    /// <summary>Adds a bay to the department (<paramref name="id"/> null) or changes one.</summary>
    public async Task<Result<ErBayDto>> SaveBayAsync(Guid? id, SaveErBayRequest request, CancellationToken ct)
    {
        var code = request.Code.Trim().ToUpperInvariant();
        ErBay? bay;
        if (id is null)
        {
            if (currentUser.FacilityId is not { } facilityId)
            {
                return Error.Rule("facility.required", "Select a facility first.");
            }

            bay = new ErBay { FacilityId = facilityId };
            db.Add(bay);
        }
        else
        {
            bay = await db.Set<ErBay>().FirstOrDefaultAsync(b => b.Id == id, ct);
            if (bay is null)
            {
                return Error.NotFound("ER bay", id.Value);
            }

            if (request.Version is not { } version)
            {
                return Error.Field("version", "Send the version of the bay you edited.");
            }

            db.SetExpectedVersion(bay, version);
        }

        if (await db.Set<ErBay>().AnyAsync(b => b.Code == code && b.Id != bay.Id, ct))
        {
            return Error.Conflict("er.bay_code_taken", $"There is already a bay {code}.");
        }

        (bay.Code, bay.Area, bay.DisplayOrder, bay.IsActive) = (code, request.Area, request.DisplayOrder, request.IsActive);
        await db.SaveChangesAsync(ct);
        await realtime.ToFacilityAsync(bay.FacilityId, ChangedEvent, new { BayId = bay.Id }, ct);
        return new ErBayDto(bay.Id, bay.Code, bay.Area, bay.DisplayOrder, bay.IsActive, null, null, null, null, null, bay.Version);
    }

    /// <summary>
    /// Puts the patient in a bay, or moves them from theirs to another: a bay holds one patient, so a taken bay is refused
    /// (409 <c>er.bay_taken</c>, naming the case in it), as is one out of use.
    /// </summary>
    public async Task<Result<EmergencyCaseDetail>> AssignBayAsync(Guid id, AssignBayRequest request, CancellationToken ct)
    {
        var c = await db.Set<EmergencyCase>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null)
        {
            return Error.NotFound("Emergency case", id);
        }

        db.SetExpectedVersion(c, request.Version);
        var bay = await db.Set<ErBay>().AsNoTracking().FirstOrDefaultAsync(b => b.Id == request.BayId, ct);
        if (bay is null)
        {
            return Error.Field("bayId", "Choose a bay of this emergency department.");
        }

        if (await db.Set<EmergencyCase>().AsNoTracking().Where(o => o.BayId == bay.Id && o.Id != c.Id && o.Disposition == null)
                .Select(o => (Guid?)o.Id).FirstOrDefaultAsync(ct) is { } taken)
        {
            return BayTaken(bay.Code, taken);
        }

        var put = c.PutInBay(bay, time.GetUtcNow());
        if (put.IsFailure)
        {
            return put.Error!;
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Another nurse put a patient in the bay a moment ago.
            return BayTaken(bay.Code, null);
        }

        await PublishAsync(c, ct);
        return await DetailAsync(c, ct);
    }

    /// <summary>Frees the patient's bay while they stay in the department (gone for a scan, moved to a chair).</summary>
    public async Task<Result<EmergencyCaseDetail>> ReleaseBayAsync(Guid id, uint version, CancellationToken ct)
    {
        var c = await db.Set<EmergencyCase>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null)
        {
            return Error.NotFound("Emergency case", id);
        }

        db.SetExpectedVersion(c, version);
        var released = c.ReleaseBay();
        if (released.IsFailure)
        {
            return released.Error!;
        }

        await db.SaveChangesAsync(ct);
        await PublishAsync(c, ct);
        return await DetailAsync(c, ct);
    }

    /// <summary>
    /// Writes the case's wound certificate while it is a draft: the MLC entry must exist, as the certificate is its
    /// examination. Signed, it is fixed (422 <c>wound_certificate.signed</c>).
    /// </summary>
    public async Task<Result<EmergencyCaseDetail>> SaveWoundCertificateAsync(Guid id, SaveWoundCertificateRequest request, CancellationToken ct)
    {
        var c = await db.Set<EmergencyCase>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null)
        {
            return Error.NotFound("Emergency case", id);
        }

        var mlc = await db.Set<MlcRecord>().AsNoTracking().FirstOrDefaultAsync(m => m.VisitId == c.VisitId, ct);
        if (mlc is null)
        {
            return Error.Rule("mlc.missing", "Enter the case in the MLC register first.");
        }

        var certificate = await db.Set<WoundCertificate>().FirstOrDefaultAsync(w => w.MlcRecordId == mlc.Id, ct);
        if (certificate is null)
        {
            if (request.Version is not null)
            {
                return Error.NotFound("Wound certificate", id);
            }

            certificate = new WoundCertificate { FacilityId = mlc.FacilityId, PatientId = mlc.PatientId, VisitId = mlc.VisitId, MlcRecordId = mlc.Id };
            db.Add(certificate);
        }
        else
        {
            if (request.Version is not { } version)
            {
                return Error.Conflict("wound_certificate.exists", "This case already has a wound certificate; correct it instead.");
            }

            db.SetExpectedVersion(certificate, version);
        }

        var written = certificate.Write(request.ExaminedAt, request.IdentificationMarks, request.History, request.Injuries, request.Remarks, time.GetUtcNow());
        if (written.IsFailure)
        {
            return written.Error!;
        }

        await db.SaveChangesAsync(ct);
        return await DetailAsync(c, ct);
    }

    /// <summary>
    /// The examining doctor signs the wound certificate from their own sign-in: an account linked to a doctor in the
    /// practitioner master, whose name and registration are printed on it (403 <c>wound_certificate.doctor_only</c>).
    /// </summary>
    public async Task<Result<EmergencyCaseDetail>> SignWoundCertificateAsync(Guid id, uint version, CancellationToken ct)
    {
        var c = await db.Set<EmergencyCase>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null)
        {
            return Error.NotFound("Emergency case", id);
        }

        var certificate = await (from w in db.Set<WoundCertificate>()
                                 join m in db.Set<MlcRecord>() on w.MlcRecordId equals m.Id
                                 where m.VisitId == c.VisitId
                                 select w).FirstOrDefaultAsync(ct);
        if (certificate is null)
        {
            return Error.Rule("wound_certificate.missing", "Write the wound certificate first.");
        }

        var doctor = currentUser.PractitionerId is { } practitionerId
            ? await db.Set<Practitioner>().AsNoTracking().Where(p => p.Id == practitionerId && p.IsActive && Doctors.Contains(p.Kind))
                .Select(p => new { p.Id, p.DisplayName, p.RegistrationCouncil, p.RegistrationNumber }).FirstOrDefaultAsync(ct)
            : null;
        if (doctor is null || currentUser.UserId is not { } userId)
        {
            return Error.Forbidden("wound_certificate.doctor_only",
                "The examining doctor signs the wound certificate from their own sign-in: your account is not linked to a doctor in the practitioner list.");
        }

        db.SetExpectedVersion(certificate, version);
        var registration = string.Join(" ", new[] { doctor.RegistrationCouncil, doctor.RegistrationNumber }.Where(s => !string.IsNullOrWhiteSpace(s)));
        var signed = certificate.Sign(userId, doctor.Id, doctor.DisplayName, registration.Length == 0 ? null : registration, time.GetUtcNow());
        if (signed.IsFailure)
        {
            return signed.Error!;
        }

        await db.SaveChangesAsync(ct);
        return await DetailAsync(c, ct);
    }

    /// <summary>The case's MLC entry, its signed wound certificate (a draft is not evidence) and the patient, for the printed documents.</summary>
    public async Task<MedicoLegalRecord?> MedicoLegalAsync(EmergencyCase c, CancellationToken ct)
    {
        var mlc = await db.Set<MlcRecord>().AsNoTracking().FirstOrDefaultAsync(m => m.VisitId == c.VisitId, ct);
        if (mlc is null)
        {
            return null;
        }

        var wound = await db.Set<WoundCertificate>().AsNoTracking().FirstOrDefaultAsync(w => w.MlcRecordId == mlc.Id, ct);
        var patient = await db.Set<Patient>().AsNoTracking().FirstAsync(p => p.Id == c.PatientId, ct);
        var doctor = wound?.SignedByPractitionerId is { } signer ? await PrintQueries.PrescriberAsync(db, signer, ct) : null;
        return new MedicoLegalRecord(c, mlc, wound, patient, doctor);
    }

    private static Error BayTaken(string code, Guid? caseId) =>
        Error.Conflict("er.bay_taken", $"Bay {code} has a patient in it. Move them first, or choose another bay.", new { caseId });

    public async Task<TriagePreview> PreviewAsync(EmergencyCase c, TriagePreviewRequest r, CancellationToken ct)
    {
        var assessment = EmergencySeverityIndex.Assess(
            new EsiAnswers(r.NeedsLifeSavingIntervention, r.HighRiskSituation, r.ConfusedLethargicOrDisoriented, r.SevereDistress, r.ExpectedResources),
            new TriageVitals(r.Pulse, r.RespiratoryRate, r.SpO2, r.SystolicBp, r.DiastolicBp, r.TemperatureCelsius, r.Gcs, r.PainScore),
            await AgeInDaysAsync(c.PatientId, ct));
        return new TriagePreview(assessment.Level, assessment.Reasons, assessment.DangerZoneVitals);
    }

    public async Task<Result<EmergencyCaseDetail>> TriageAsync(Guid id, TriageRequest request, CancellationToken ct)
    {
        var c = await db.Set<EmergencyCase>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null)
        {
            return Error.NotFound("Emergency case", id);
        }

        db.SetExpectedVersion(c, request.Version);
        var now = time.GetUtcNow();
        var assessed = EsiTriage.Assess(
            c.Id, request.ChiefComplaint, Answers(request), Vitals(request), await AgeInDaysAsync(c.PatientId, ct), request.Level, request.OverrideReason,
            Me, now);
        if (assessed.IsFailure)
        {
            return assessed.Error!;
        }

        var triage = assessed.Value;
        var triaged = c.Triage(triage, request.ArrivalMode);
        if (triaged.IsFailure)
        {
            return triaged.Error!;
        }

        // The triage vitals are the patient's first vitals in the ER: they go to the chart once, not typed again.
        if (request is { Pulse: not null } or { RespiratoryRate: not null } or { SpO2: not null } or { SystolicBp: not null }
            or { TemperatureCelsius: not null } or { Gcs: not null } or { PainScore: not null })
        {
            var vitals = new VitalSigns
            {
                PatientId = c.PatientId,
                FacilityId = c.FacilityId,
                RecordedAt = now,
                RecordedByUserId = currentUser.UserId,
                Pulse = request.Pulse,
                RespiratoryRate = request.RespiratoryRate,
                SpO2 = request.SpO2,
                SystolicBp = request.SystolicBp,
                DiastolicBp = request.DiastolicBp,
                Temperature = request.TemperatureCelsius,
                TemperatureUnit = TemperatureUnit.Celsius,
                Gcs = request.Gcs,
                PainScore = request.PainScore,
                Notes = $"ER triage, ESI level {triage.Level}",

                // On the chart the set is scored on the patient's early warning chart: the maternity one in pregnancy.
                ObstetricStage = await ObstetricRecords.StageAsync(db, admissions, c.PatientId, now, ct),

                // A child's set is scored on PEWS as the switch stands where and when it is taken (VitalSigns.PewsEnabled).
                PewsEnabled = await EarlyWarningSettings.PewsEnabledAsync(settings, c.FacilityId, ct),
            };
            db.Add(vitals);
            triage.VitalSignsId = vitals.Id;
        }

        db.Add(triage);
        var visit = await db.Set<Visit>().FirstOrDefaultAsync(v => v.Id == c.VisitId, ct);
        if (visit is not null && string.IsNullOrWhiteSpace(visit.ChiefComplaint))
        {
            visit.ChiefComplaint = triage.ChiefComplaint;
        }

        await db.SaveChangesAsync(ct);
        await PublishAsync(c, ct);
        return await DetailAsync(c, ct);
    }

    public async Task<Result<EmergencyCaseDetail>> SeenAsync(Guid id, uint version, CancellationToken ct)
    {
        var c = await db.Set<EmergencyCase>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null)
        {
            return Error.NotFound("Emergency case", id);
        }

        db.SetExpectedVersion(c, version);
        var now = time.GetUtcNow();
        var seen = c.SeenBy(Me, now);
        if (seen.IsFailure)
        {
            return seen.Error!;
        }

        (await db.Set<Visit>().FirstOrDefaultAsync(v => v.Id == c.VisitId, ct))?.Start();
        await db.SaveChangesAsync(ct);
        await PublishAsync(c, ct);
        return await DetailAsync(c, ct);
    }

    /// <summary>
    /// Where the patient goes. The emergency visit closes with it: an admitted patient's stay goes on as the admission's
    /// own visit, which the admission desk opens from the bed. A death or an abscondence closes at once only with the
    /// patient's death certificate a second doctor confirmed; otherwise it is asked for (<see cref="ErDispositionOutcome.Asked"/>)
    /// and a second person approves it (<see cref="DepartAsync"/>). While such a closing waits, the case is closed no other
    /// way (409 <c>approval.already_requested</c>): a patient who died is not discharged meanwhile and never marked deceased.
    /// </summary>
    public async Task<Result<ErDispositionOutcome>> DisposeAsync(Guid id, DispositionRequest request, CancellationToken ct)
    {
        var c = await db.Set<EmergencyCase>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null)
        {
            return Error.NotFound("Emergency case", id);
        }

        // Under the case's lock (its visit's, EncounterLocks), held to the commit, with the case read again under it: two
        // doctors closing it at the same moment, one as absconded and one as died, are taken one after the other, so the
        // closing one asked a second person to approve is found by the other, and nothing else closes the case while it waits.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await EncounterLocks.LockAsync(db, [c.VisitId], ct);
        await db.Entry(c).ReloadAsync(ct);
        db.SetExpectedVersion(c, request.Version);
        if (c.IsOpen && await PendingDispositionAsync(c.Id, ct) is { } waiting)
        {
            return Error.Conflict("approval.already_requested",
                $"Closing this case is already waiting for approval ({waiting.Summary}, asked for by {waiting.RequestedBy}), and it is closed no other way meanwhile. "
                + "Whoever asked can withdraw it (Approvals, Asked by me), or it is decided first.");
        }

        var now = time.GetUtcNow();
        var closed = request.Disposition is EmergencyDisposition.Died or EmergencyDisposition.Absconded
            ? await DepartAsync(c, request, now, ct)
            : await CloseAsync(c, request, now, ct);
        if (closed.IsFailure)
        {
            return closed.Error!;
        }

        await transaction.CommitAsync(ct);
        await PublishAsync(c, ct);
        return closed.Value;
    }

    /// <summary>Discharged, admitted, referred out or LAMA, in the caller's transaction: closed at once, the visit with it.</summary>
    private async Task<Result<ErDispositionOutcome>> CloseAsync(EmergencyCase c, DispositionRequest request, DateTimeOffset now, CancellationToken ct)
    {
        // LAMA (maker-checker, slice 8): who signed, the doctor who explained the risks, and a witness who confirms with their
        // own credentials at this screen; the confirmations are spent with this save.
        AgainstAdviceRecord? declaration = null;
        if (request.Disposition == EmergencyDisposition.Lama && request.AgainstAdvice is { } asked && c.IsOpen)
        {
            var recorded = await againstAdvice.RecordAsync(asked, AgainstAdviceDeclarations.ErWitness.Key, c.PatientId, nameof(EmergencyCase), c.Id, ct);
            if (recorded.IsFailure)
            {
                return recorded.Error!;
            }

            declaration = recorded.Value;
        }

        var disposed = c.Dispose(request.Disposition, request.Notes, request.ReferredTo, Me, now, declaration);
        if (disposed.IsFailure)
        {
            return disposed.Error!;
        }

        if (await CompleteVisitAsync(c, now, ct) is { } notCompleted)
        {
            return notCompleted;
        }

        await db.SaveChangesAsync(ct);
        return new ErDispositionOutcome(await DetailAsync(c, ct), null);
    }

    /// <summary>
    /// A death or an abscondence (wave 3), in the caller's transaction under the case's lock. What it closes with is checked
    /// first: a death's declared time and the patient's death certificate (the two times agreeing), and a medico-legal case's
    /// police intimation (the MLC register's, when it records one). A death with its confirmed certificate closes at once
    /// and marks the patient deceased from the certificate's time of death; a death without one, and an abscondence, are
    /// asked for, for a second person to approve (<see cref="AskDepartureAsync"/>).
    /// </summary>
    private async Task<Result<ErDispositionOutcome>> DepartAsync(EmergencyCase c, DispositionRequest request, DateTimeOffset now, CancellationToken ct)
    {
        // What any closing needs (the case still open, the notes) is said first, as for the other dispositions.
        if (c.ClosingLacks(request.Disposition, request.Notes, null) is { } unready)
        {
            return unready;
        }

        var (medicoLegal, mlc) = await MedicoLegalStandingAsync(c, ct);
        var departure = new ErDeparture(
            MedicoLegal: medicoLegal, PoliceIntimation: medicoLegal ? request.PoliceIntimation : null, IntimatedInMlcRegister: mlc?.IsIntimated == true);
        DeathCertificateStanding? certificate = null;
        if (request.Disposition == EmergencyDisposition.Died)
        {
            certificate = await certificates.ForPatientAsync(c.PatientId, ct);
            var death = ErDeath.Check(certificate, medicoLegal, request.CertificatePendingPostMortem, request.OverrideReason, request.DiedAt);
            if (death.IsFailure)
            {
                return death.Error!;
            }

            departure = departure with
            {
                DiedAt = request.DiedAt,
                Certificate = death.Value == ErDeathOutcome.Certified ? new ErDeathCertificate(certificate!.Id, certificate.SerialNumber) : null,
                CertificatePendingPostMortem = death.Value == ErDeathOutcome.AskPendingPostMortem,
                OverrideReason = death.Value == ErDeathOutcome.AskOverride ? request.OverrideReason!.Trim() : null,
            };
        }

        if (c.Lacks(request.Disposition, request.Notes, null, now, departure) is { } lacks)
        {
            return lacks;
        }

        if (ErDepartureRules.WaitsForSecondPerson(request.Disposition, departure))
        {
            // Asked for the case as the doctor saw it (read again under the lock): one changed since is shown to them again first.
            return c.Version != request.Version
                ? Error.ConcurrencyConflict
                : await AskDepartureAsync(c, request.Disposition, request.Notes!, departure, certificate, mlc, now, ct);
        }

        // A death with the certificate a second doctor confirmed: closed at once, the patient deceased from the certificate's
        // time of death (which the declared one agrees with, ErDeath.Disagrees).
        var disposed = c.Dispose(EmergencyDisposition.Died, request.Notes, null, Me, now, null, departure);
        if (disposed.IsFailure)
        {
            return disposed.Error!;
        }

        if (await CompleteVisitAsync(c, now, ct) is { } notCompleted)
        {
            return notCompleted;
        }

        await deaths.MarkDeceasedAsync(c.PatientId, certificate!.DiedAt, $"the emergency department's death, with death certificate {certificate.SerialNumber}", ct);
        audit.Add(CaseAudit(c, "er.died",
            $"Emergency case closed as died at {DocumentFormat.DateTime(departure.DiedAt)} with death certificate {certificate.Words}{PoliceClause(departure, mlc)}",
            AuditSeverity.Warning,
            new
            {
                certificate = certificate.SerialNumber,
                departure.DiedAt,
                certificateDiedAt = certificate.DiedAt,
                departure.MedicoLegal,
                police = departure.PoliceIntimation,
                departure.IntimatedInMlcRegister,
            }));
        await db.SaveChangesAsync(ct);
        return new ErDispositionOutcome(await DetailAsync(c, ct), null);
    }

    /// <summary>
    /// Asks a second person to approve closing the case, in the caller's transaction under the case's lock (so no other
    /// closing is asked for or made meanwhile): a second doctor who confirms death certificates for a death without its
    /// confirmed certificate (the post-mortem pending, or the emergency override, whose reason is audited at Critical at
    /// once), another doctor of the department for an abscondence. Until then the case stays open, on the board. The request
    /// says what the approver decides on: the closing, the declared time of death and the certificate as it stands, the
    /// police intimation, the notes and the clinical reason.
    /// </summary>
    private async Task<Result<ErDispositionOutcome>> AskDepartureAsync(
        EmergencyCase c, EmergencyDisposition disposition, string notes, ErDeparture departure, DeathCertificateStanding? certificate, MlcRecord? mlc,
        DateTimeOffset now, CancellationToken ct)
    {
        var absconded = disposition == EmergencyDisposition.Absconded;
        var kind = absconded ? AbscondedKind : departure.CertificatePendingPostMortem ? DeathPendingPostMortemKind : DeathOverrideKind;
        var patient = await db.Set<Patient>().AsNoTracking().Where(p => p.Id == c.PatientId).Select(p => new { p.Uhid, p.FullName, p.IsVip }).FirstAsync(ct);
        var mlcNumber = mlc?.Number ?? await db.Set<Visit>().AsNoTracking().Where(v => v.Id == c.VisitId).Select(v => v.MlcNumber).FirstOrDefaultAsync(ct);
        List<ApprovalDetail> details =
        [
            new("Patient", $"{patient.Uhid} · {(patient.IsVip ? PatientNames.Restricted(patient.FullName) : patient.FullName)}"),
            new("Arrived", DocumentFormat.DateTime(c.ArrivedAt)),
            new("Status", $"in the emergency department → {(absconded ? "absconded" : "died")}"),
            new("Medico-legal", departure.MedicoLegal ? mlcNumber is { Length: > 0 } number ? $"Yes, MLC no. {number}" : "Yes" : "No"),
        ];
        if (!absconded)
        {
            details.Add(new("Time of death (declared)", DocumentFormat.DateTime(departure.DiedAt)));
            details.Add(new("Death certificate", (departure.CertificatePendingPostMortem, certificate) switch
            {
                (true, _) => "Not yet issued: the cause of death waits for the post-mortem",
                (false, { } standing) =>
                    $"{standing.Words}, time of death {DocumentFormat.DateTime(standing.DiedAt)}: closed without its confirmation through the emergency override",
                _ => "Not yet issued: closed without it through the emergency override",
            }));
            if (departure.OverrideReason is { } overrideReason)
            {
                details.Add(new("Clinical reason (emergency override)", overrideReason));
            }
        }

        if (PoliceWords(departure, mlc) is { } police)
        {
            details.Add(new("Police told", police));
        }

        details.Add(new("Notes", notes.Trim()));
        details.Add(new("What it reaches", absconded
            ? "The case closes as absconded and the emergency visit closes. The patient's bay is freed now, and until this is approved they stay on the board without one: if they come back, withdraw or reject the request (a patient put in a bay, or seen again, after this was asked for is not closed on it)."
            : "The case closes as died with its certificate pending, the emergency visit closes and the patient is recorded as deceased (no more bookings or messages to them). Until this is approved the patient stays on the board."));

        // The request, and the override's Critical audit entry, are kept together or not at all (the caller's transaction).
        if (kind == DeathOverrideKind)
        {
            // The emergency override is used: its reason is on the audit trail at once, whatever the second doctor decides.
            audit.Add(CaseAudit(c, "er.died_override_asked",
                $"Emergency death to be closed without its certificate (emergency override), declared {DocumentFormat.DateTime(departure.DiedAt)}: {departure.OverrideReason}",
                AuditSeverity.Critical, new { departure.DiedAt, overrideReason = departure.OverrideReason, departure.MedicoLegal, police = departure.PoliceIntimation }));
        }

        // An abscondence frees the patient's bay (the case stays on the board, without one): a patient who comes back and is put in
        // a bay changes the case, so a later approval is stale however the same bay is put back, and freeing the bay later cannot
        // stale it. Saved now, so that the version the request records is the one the case has from here (a death keeps its bay).
        if (absconded && c.BayId is not null)
        {
            c.ReleaseBay();
            await db.SaveChangesAsync(ct);
        }

        var asked = await approvals.RequestAsync(
            kind,
            new ApprovalSubject(nameof(EmergencyCase), c.Id, c.Version, c.FacilityId, c.PatientId),
            new ErDispositionAskPayload(c.Id, disposition, now, notes.Trim(), departure.DiedAt, departure.CertificatePendingPostMortem, departure.OverrideReason,
                departure.PoliceIntimation?.Cleaned()),
            $"Emergency case of {DocumentFormat.DateTime(c.ArrivedAt)}: " + (absconded
                ? "close as absconded"
                : departure.CertificatePendingPostMortem ? "close as died, certificate pending post-mortem" : "close as died without its certificate (emergency override)"),
            details,
            departure.OverrideReason ?? notes.Trim(),
            ct);
        return asked.IsFailure ? asked.Error! : new ErDispositionOutcome(null, asked.Value);
    }

    /// <summary>
    /// Closes the case a second person approved, in the approval's transaction (the approval saves): only a case still open,
    /// whose approver may open the patient's record, and as it was when the closing was asked for (its version,
    /// <see cref="ApprovalRequest.SubjectVersion"/>: a patient thought gone who came back and was put in a bay is not closed
    /// as absconded); for a death, only while the patient still has no confirmed certificate (with one, the case is closed
    /// with it) and the way of closing without it still holds (<see cref="ErDeath"/>, a certificate made since agreeing with
    /// the declared time). What a medico-legal case needs is checked again. The patient who died is marked deceased from the
    /// certificate's time of death, or else the declared one, and the closing audited with both names. A rejected request
    /// never reaches here.
    /// </summary>
    internal async Task<Result<string>> ApplyApprovedDepartureAsync(ApprovalRequest request, CancellationToken ct)
    {
        var asked = ApprovalPayload.Read<ErDispositionAskPayload>(request.Payload);
        var c = await db.Set<EmergencyCase>().FirstOrDefaultAsync(x => x.Id == asked.CaseId, ct);
        if (c is null)
        {
            return Error.Rule("er.gone", "The emergency case no longer exists, so nothing was changed.");
        }

        // The approver opens the patient's record as the case opens (a restricted record, a sensitive category).
        var open = await guard.EnsureCanOpenChartAsync(c.PatientId, ct);
        if (open.IsFailure)
        {
            return open.Error!;
        }

        if (!c.IsOpen)
        {
            return Error.Rule("er.closed", "The patient has already left the emergency department (the case was closed meanwhile), so nothing was changed.");
        }

        // The case as it was asked for, or nothing: the approver decided on that case (moved, triaged again or seen since, it
        // is another), and the save is made against the version checked here.
        var approval = new ErApproval(request.Id, currentUser.UserId, Me, request.SubjectVersion);
        if (c.StaleApproval(approval, asked.Disposition) is { } stale)
        {
            return stale;
        }

        // A patient seen again after it was asked for (vitals, an order, a note, a triage) did not leave, whatever the case row says.
        if (EmergencyCase.SeenSinceAsked(asked.Disposition, asked.AskedAt, await LastSeenAsync(c, asked.AskedAt, ct)) is { } seenSince)
        {
            return seenSince;
        }

        var (medicoLegal, mlc) = await MedicoLegalStandingAsync(c, ct);
        var died = asked.Disposition == EmergencyDisposition.Died;
        DeathCertificateStanding? certificate = null;
        if (died)
        {
            // A certificate confirmed since closes the case at once with it; otherwise what was asked must still hold.
            certificate = await certificates.ForPatientAsync(c.PatientId, ct);
            if (certificate is { Settled: true, AdmissionId: null })
            {
                return Error.Rule("approval.stale",
                    $"Death certificate {certificate.SerialNumber} has been confirmed since this was asked for, so nothing was changed. Close the case as died with the certificate.");
            }

            var death = ErDeath.Check(certificate, medicoLegal, asked.CertificatePendingPostMortem, asked.OverrideReason, asked.DiedAt);
            if (death.IsFailure)
            {
                return death.Error!;
            }
        }

        // The intimation the doctor recorded when asking is kept, though the register may have one since; without it, the register's stands.
        var departure = new ErDeparture(
            asked.DiedAt, null, asked.CertificatePendingPostMortem, asked.OverrideReason, medicoLegal, medicoLegal ? asked.PoliceIntimation : null,
            mlc?.IsIntimated == true, approval);
        var disposed = c.Dispose(asked.Disposition, asked.Notes, null, request.RequestedByName, asked.AskedAt, null, departure);
        if (disposed.IsFailure)
        {
            return disposed.Error!;
        }

        if (await CompleteVisitAsync(c, asked.AskedAt, ct) is { } notCompleted)
        {
            return notCompleted;
        }

        if (died)
        {
            // One death, one time: the certificate's when there is one (it agrees with the declared time), else the declared.
            await deaths.MarkDeceasedAsync(c.PatientId, certificate?.DiedAt ?? asked.DiedAt!.Value, $"the emergency department's death, approved by {Me}", ct);
        }

        // Both names come before the free text, so that cutting a long entry to its length never loses them.
        var words = !died ? "absconded" : asked.CertificatePendingPostMortem ? "died, certificate pending post-mortem" : "died without its certificate (emergency override)";
        var deathTime = died ? $", time of death {DocumentFormat.DateTime(asked.DiedAt)}" : string.Empty;
        var reason = asked.OverrideReason is { } overrideReason ? $"; clinical reason: {overrideReason}" : string.Empty;
        audit.Add(CaseAudit(c, !died ? "er.absconded" : asked.CertificatePendingPostMortem ? "er.died_pending_postmortem" : "er.died_override",
            $"Emergency case closed as {words}{deathTime} (asked for by {request.RequestedByName}, approved by {Me}){reason}{PoliceClause(departure, mlc)}; notes: {asked.Notes}",
            asked.OverrideReason is not null ? AuditSeverity.Critical : AuditSeverity.Warning,
            new
            {
                disposition = asked.Disposition.ToString(),
                asked.DiedAt,
                asked.OverrideReason,
                departure.MedicoLegal,
                police = departure.PoliceIntimation,
                departure.IntimatedInMlcRegister,
                approval = request.Id,
                requestedBy = request.RequestedBy,
                approvedBy = currentUser.UserId,
            }));
        // The board and the bay view drop the patient (and free the bay) when the approval commits, not at their next poll.
        var (facilityId, caseId) = (c.FacilityId, c.Id);
        db.AfterCommit(() => _ = realtime.ToFacilityAsync(facilityId, ChangedEvent, new { CaseId = caseId }, CancellationToken.None));
        return $"Emergency case closed as {words}";
    }

    /// <summary>The latest time the patient was seen on this visit after <paramref name="since"/>: vital signs, an order, a note or a triage; null when none.</summary>
    private async Task<DateTimeOffset?> LastSeenAsync(EmergencyCase c, DateTimeOffset since, CancellationToken ct)
    {
        var encounterIds = db.Set<Encounter>().AsNoTracking().Where(e => e.VisitId == c.VisitId).Select(e => e.Id);
        var times = new List<DateTimeOffset>();
        times.AddRange(await db.Set<VitalSigns>().AsNoTracking()
            .Where(v => v.PatientId == c.PatientId && !v.IsEnteredInError && v.RecordedAt > since).Select(v => v.RecordedAt).ToListAsync(ct));
        times.AddRange(await db.Set<ClinicalOrder>().AsNoTracking().Where(o => o.VisitId == c.VisitId && o.OrderedAt > since).Select(o => o.OrderedAt).ToListAsync(ct));
        times.AddRange(await db.Set<ClinicalNote>().AsNoTracking()
            .Where(n => n.EncounterId != null && encounterIds.Contains(n.EncounterId.Value) && n.CreatedAt > since).Select(n => n.CreatedAt).ToListAsync(ct));
        times.AddRange(await db.Set<EsiTriage>().AsNoTracking().Where(t => t.CaseId == c.Id && t.AssessedAt > since).Select(t => t.AssessedAt).ToListAsync(ct));
        return times.Count == 0 ? null : times.Max();
    }

    /// <summary>Whether the case is medico-legal (its visit is marked, or the MLC register has its entry), and its MLC entry.</summary>
    private async Task<(bool MedicoLegal, MlcRecord? Entry)> MedicoLegalStandingAsync(EmergencyCase c, CancellationToken ct)
    {
        var mlc = await db.Set<MlcRecord>().AsNoTracking().FirstOrDefaultAsync(m => m.VisitId == c.VisitId, ct);
        return (mlc is not null || await db.Set<Visit>().AsNoTracking().Where(v => v.Id == c.VisitId).Select(v => v.IsMlc).FirstOrDefaultAsync(ct), mlc);
    }

    /// <summary>The emergency visit closes with the case; a visit that cannot be completed (cancelled) stops the disposition.</summary>
    private async Task<Error?> CompleteVisitAsync(EmergencyCase c, DateTimeOffset at, CancellationToken ct) =>
        await db.Set<Visit>().FirstOrDefaultAsync(v => v.Id == c.VisitId, ct) is { } visit && visit.Complete(at) is { IsFailure: true } completed
            ? completed.Error
            : null;

    /// <summary>
    /// How the police were told of a medico-legal case's death or abscondence ("Adyar, 21 Nov 2026, 10:05, informed by …, ref.
    /// GD 45/2026", as recorded with the closing, or else the MLC register's intimation); null for a case that is not medico-legal.
    /// </summary>
    private static string? PoliceWords(ErDeparture departure, MlcRecord? mlc) => departure switch
    {
        { MedicoLegal: false } => null,
        { PoliceIntimation: { } told } =>
            $"{told.PoliceStation.Trim()}, {DocumentFormat.DateTime(told.IntimatedAt)}, informed by {told.InformedBy.Trim()}"
            + (string.IsNullOrWhiteSpace(told.Reference) ? string.Empty : $", ref. {told.Reference.Trim()}"),
        { IntimatedInMlcRegister: true } when mlc is not null =>
            $"{mlc.PoliceStation}, {DocumentFormat.DateTime(mlc.IntimatedAt)}, received by {mlc.ReceivedBy}"
            + (mlc.PoliceEntryNumber is { } entry ? $", GD/DD {entry}" : string.Empty) + " (the MLC register's intimation)",
        _ => null,
    };

    /// <summary>"; police told: …" for an audit entry's summary, or nothing.</summary>
    private static string PoliceClause(ErDeparture departure, MlcRecord? mlc) => PoliceWords(departure, mlc) is { } police ? $"; police told: {police}" : string.Empty;

    private static AuditEntry CaseAudit(EmergencyCase c, string action, string summary, AuditSeverity severity, object details) =>
        new(AuditCategories.Clinical, action, summary.Length <= 1000 ? summary : summary[..999] + "…")
        {
            PatientId = c.PatientId,
            EntityType = nameof(EmergencyCase),
            EntityId = c.Id.ToString(),
            Severity = severity,
            Details = details,
        };

    /// <summary>Opens the case's MLC entry (numbered in the register, and marked on the visit) or corrects it before the police are told.</summary>
    public async Task<Result<EmergencyCaseDetail>> SaveMlcAsync(Guid id, SaveMlcRequest request, CancellationToken ct)
    {
        var c = await db.Set<EmergencyCase>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null)
        {
            return Error.NotFound("Emergency case", id);
        }

        var now = time.GetUtcNow();

        // A child is under 18 on the day of the incident (or of the case, when that is not known). A date of birth under 18
        // makes the patient a child whatever is said; without one, the doctor says, for a sexual assault, as the POCSO Act
        // protects a child.
        var dateOfBirth = await db.Set<Patient>().AsNoTracking().Where(p => p.Id == c.PatientId).Select(p => p.DateOfBirth).FirstOrDefaultAsync(ct);
        if (request.Cause == MlcCause.SexualAssault && dateOfBirth is null && request.ChildVictim is null)
        {
            return Error.Field("childVictim", "The patient's date of birth is not known: say whether they are under 18, as the POCSO Act protects a child.");
        }

        // A new entry's MLC number is taken with the entry: an entry refused, or failing to save, gives it back, so the
        // register keeps no gap.
        await using var transaction = await RegisterTransaction.BeginAsync(db, ct);
        var mlc = await db.Set<MlcRecord>().FirstOrDefaultAsync(m => m.VisitId == c.VisitId, ct);
        if (mlc is null)
        {
            if (request.Version is not null)
            {
                return Error.NotFound("MLC entry", id);
            }

            mlc = new MlcRecord
            {
                FacilityId = c.FacilityId,
                PatientId = c.PatientId,
                VisitId = c.VisitId,
                Number = await numbers.NextAsync(ClinicalNumberSeries.MlcRegister, c.FacilityId, ct),
                IdentifiedAt = now,
            };
            db.Add(mlc);
        }
        else
        {
            if (request.Version is not { } version)
            {
                return Error.Conflict("mlc.exists", "This case is already in the MLC register; correct its entry instead.");
            }

            db.SetExpectedVersion(mlc, version);
        }

        var incidentDay = DateOnly.FromDateTime((request.IncidentAt ?? mlc.IdentifiedAt).ToOffset(Ist).DateTime);
        var isChild = (dateOfBirth is { } dob && dob.AddYears(18) > incidentDay) || request.ChildVictim == true;
        var described = mlc.Describe(
            request.BroughtBy, request.BroughtByName, request.Cause, request.IncidentAt, request.IncidentPlace, request.Injuries, request.ConsciousOnArrival,
            request.SmellOfAlcohol, request.PoliceStation, isChild, now);
        if (described.IsFailure)
        {
            return described.Error!;
        }

        mlc.DoctorName = Me;
        mlc.DoctorRegistrationNumber = string.IsNullOrWhiteSpace(request.DoctorRegistrationNumber) ? null : request.DoctorRegistrationNumber.Trim();
        if (await db.Set<Visit>().FirstOrDefaultAsync(v => v.Id == c.VisitId, ct) is { } visit)
        {
            visit.IsMlc = true;
            visit.MlcNumber = mlc.Number;
        }

        if (request.Cause == MlcCause.SexualAssault)
        {
            // Nothing may make a victim's identity known (BNS 2023, s.72): the record is kept in the sexual-violence category.
            await guard.FlagAsync(c.PatientId, SensitiveCategory.SexualViolence, $"a sexual-assault MLC ({mlc.Number})", ct);
        }

        // The victim of a sexual offence or an acid attack is treated free of cost (BNSS 2023, s.397): the visit, and the
        // visits that go on from it, are billed at nothing. A corrected cause bills them as usual again.
        await FreeTreatment.MarkAsync(db, mlc, ct);

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await PublishAsync(c, ct);
        return await DetailAsync(c, ct);
    }

    public async Task<Result<EmergencyCaseDetail>> IntimateAsync(Guid id, MlcIntimationRequest request, CancellationToken ct)
    {
        var c = await db.Set<EmergencyCase>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null)
        {
            return Error.NotFound("Emergency case", id);
        }

        var mlc = await db.Set<MlcRecord>().FirstOrDefaultAsync(m => m.VisitId == c.VisitId, ct);
        if (mlc is null)
        {
            return Error.Rule("mlc.missing", "Enter the case in the MLC register first.");
        }

        db.SetExpectedVersion(mlc, request.Version);
        var intimated = mlc.Intimate(request.IntimatedAt, request.Mode, request.ReceivedBy, request.PoliceEntryNumber, request.ReportedTo, time.GetUtcNow());
        if (intimated.IsFailure)
        {
            return intimated.Error!;
        }

        await db.SaveChangesAsync(ct);
        await PublishAsync(c, ct);
        return await DetailAsync(c, ct);
    }

    /// <summary>
    /// Records the medical examination of a victim of sexual assault by a registered medical practitioner in the
    /// practitioner master, whose name, registration and gender come from it (BNSS 2023, s.184; for a child, POCSO s.27).
    /// </summary>
    public async Task<Result<EmergencyCaseDetail>> RecordExaminationAsync(Guid id, MlcExaminationRequest request, CancellationToken ct)
    {
        var c = await db.Set<EmergencyCase>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null)
        {
            return Error.NotFound("Emergency case", id);
        }

        var mlc = await db.Set<MlcRecord>().FirstOrDefaultAsync(m => m.VisitId == c.VisitId, ct);
        if (mlc is null)
        {
            return Error.Rule("mlc.missing", "Enter the case in the MLC register first.");
        }

        db.SetExpectedVersion(mlc, request.Version);
        var examiner = await db.Set<Practitioner>().AsNoTracking()
            .Where(p => p.Id == request.ExaminerId && p.IsActive && Doctors.Contains(p.Kind))
            .Select(p => new { p.DisplayName, p.RegistrationCouncil, p.RegistrationNumber, p.Gender })
            .FirstOrDefaultAsync(ct);
        if (examiner is null)
        {
            return Error.Field("examinerId", "The examination is by a registered medical practitioner: choose the doctor from the practitioner list.");
        }

        var patientGender = await db.Set<Patient>().AsNoTracking().Where(p => p.Id == c.PatientId).Select(p => p.Gender).FirstAsync(ct);
        var registration = string.Join(" ", new[] { examiner.RegistrationCouncil, examiner.RegistrationNumber }.Where(s => !string.IsNullOrWhiteSpace(s)));
        var recorded = mlc.RecordExamination(
            new SexualAssaultExamination(
                request.ExaminerId, examiner.DisplayName, registration.Length == 0 ? null : registration, examiner.Gender, request.StartedAt, request.EndedAt,
                request.ConsentGivenBy, request.AttendantKind, request.AttendantName),
            patientGender, time.GetUtcNow());
        if (recorded.IsFailure)
        {
            return recorded.Error!;
        }

        await db.SaveChangesAsync(ct);
        await PublishAsync(c, ct);
        return await DetailAsync(c, ct);
    }

    /// <summary>Records that the examination's report went to the investigating officer (BNSS s.184(6), within seven days).</summary>
    public async Task<Result<EmergencyCaseDetail>> ForwardReportAsync(Guid id, MlcReportRequest request, CancellationToken ct)
    {
        var c = await db.Set<EmergencyCase>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null)
        {
            return Error.NotFound("Emergency case", id);
        }

        var mlc = await db.Set<MlcRecord>().FirstOrDefaultAsync(m => m.VisitId == c.VisitId, ct);
        if (mlc is null)
        {
            return Error.Rule("mlc.missing", "Enter the case in the MLC register first.");
        }

        db.SetExpectedVersion(mlc, request.Version);
        var forwarded = mlc.ForwardReport(request.ForwardedAt, request.InvestigatingOfficer, time.GetUtcNow());
        if (forwarded.IsFailure)
        {
            return forwarded.Error!;
        }

        await db.SaveChangesAsync(ct);
        await PublishAsync(c, ct);
        return await DetailAsync(c, ct);
    }

    /// <summary>The MLC register: every entry identified from <paramref name="from"/> to <paramref name="to"/> (hospital days).</summary>
    public async Task<IReadOnlyList<MlcRegisterRow>> RegisterAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        var start = StartOfDay(from);
        var end = StartOfDay(to.AddDays(1));
        var entries = await db.Set<MlcRecord>().AsNoTracking().Where(m => m.IdentifiedAt >= start && m.IdentifiedAt < end)
            .OrderBy(m => m.IdentifiedAt).ToListAsync(ct);
        var visitIds = entries.Select(e => e.VisitId).ToList();
        var cases = await db.Set<EmergencyCase>().AsNoTracking().Where(c => visitIds.Contains(c.VisitId)).ToDictionaryAsync(c => c.VisitId, c => c.Id, ct);
        var people = await PeopleAsync(entries.Select(e => e.PatientId), ct);
        var now = time.GetUtcNow();
        return entries.Select(m =>
        {
            var person = people[m.PatientId];
            return new MlcRegisterRow(
                m.Id, cases.GetValueOrDefault(m.VisitId), m.Number, m.IdentifiedAt, person.Name, person.Uhid, m.Cause, m.PoliceStation, m.IntimatedAt,
                m.ReceivedBy, m.IntimationOverdue(now), m.DoctorName, m.IsPocso, m.ReportDueAt, m.ReportForwardedAt, m.ReportOverdue(now),
                person.Gender is { } gender && m.MissingSafeguards(gender).Count > 0);
        }).ToList();
    }

    public async Task<(MlcRecord Entry, Patient Patient)?> MlcAsync(EmergencyCase c, CancellationToken ct)
    {
        var mlc = await db.Set<MlcRecord>().AsNoTracking().FirstOrDefaultAsync(m => m.VisitId == c.VisitId, ct);
        return mlc is null ? null : (mlc, await db.Set<Patient>().AsNoTracking().FirstAsync(p => p.Id == c.PatientId, ct));
    }

    /// <summary>India Standard Time, in which the hospital's days (and a patient's birthdays) begin.</summary>
    private static readonly TimeSpan Ist = TimeSpan.FromHours(5.5);

    private static readonly PractitionerKind[] Doctors = [.. PractitionerKinds.Doctors];

    private string Me => currentUser.DisplayName ?? currentUser.UserName ?? "Staff";

    private Task PublishAsync(EmergencyCase c, CancellationToken ct) => realtime.ToFacilityAsync(c.FacilityId, ChangedEvent, new { CaseId = c.Id }, ct);

    private sealed record Person(string Name, string Uhid, Gender? Gender, int? AgeYears);

    /// <summary>The patients' names; a restricted (VIP) patient the user may not open shows initials (R-3).</summary>
    private async Task<Dictionary<Guid, Person>> PeopleAsync(IEnumerable<Guid> patientIds, CancellationToken ct)
    {
        var ids = patientIds.Distinct().ToList();
        var patients = await db.Set<Patient>().AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        var vip = patients.Values.Where(p => p.IsVip).Select(p => p.Id).ToList();
        var openable = vip.Count == 0 ? new HashSet<Guid>() : (await guard.OpenableAsync(vip, ct)).ToHashSet();
        var today = time.Today();
        return ids.ToDictionary(id => id, id =>
        {
            var p = patients.GetValueOrDefault(id);
            if (p is null)
            {
                return new Person(string.Empty, string.Empty, null, null);
            }

            var hidden = p.IsVip && !openable.Contains(p.Id);
            int? age = p.DateOfBirth is { } dob ? today.Year - dob.Year - (today < dob.AddYears(today.Year - dob.Year) ? 1 : 0) : null;
            return new Person(hidden ? PatientNames.Restricted(p.FullName) : p.FullName, hidden ? Restricted : p.Uhid, p.Gender, age);
        });
    }

    private async Task<int?> AgeInDaysAsync(Guid patientId, CancellationToken ct)
    {
        var dateOfBirth = await db.Set<Patient>().AsNoTracking().Where(p => p.Id == patientId).Select(p => p.DateOfBirth).FirstOrDefaultAsync(ct);
        return dateOfBirth is { } dob ? time.Today().DayNumber - dob.DayNumber : null;
    }

    /// <summary>The instant an Indian calendar day begins.</summary>
    private static DateTimeOffset StartOfDay(DateOnly date) => new(date.ToDateTime(TimeOnly.MinValue), Ist);

    private static int Minutes(DateTimeOffset from, DateTimeOffset to) => (int)Math.Max(0, (to - from).TotalMinutes);

    private static EsiAnswers Answers(TriageRequest r) =>
        new(r.NeedsLifeSavingIntervention, r.HighRiskSituation, r.ConfusedLethargicOrDisoriented, r.SevereDistress, r.ExpectedResources);

    private static TriageVitals Vitals(TriageRequest r) =>
        new(r.Pulse, r.RespiratoryRate, r.SpO2, r.SystolicBp, r.DiastolicBp, r.TemperatureCelsius, r.Gcs, r.PainScore);

    private static WoundCertificateDto Dto(WoundCertificate w) => new(
        w.Id, w.ExaminedAt, w.IdentificationMarks, w.History, w.Injuries, w.Remarks, w.IsSigned, w.SignedAt, w.DoctorName, w.DoctorRegistration, w.Version);

    private static EsiTriageDto Dto(EsiTriage t) => new(
        t.Id, t.AssessedAt, t.AssessedByName, t.ChiefComplaint, t.ComputedLevel, t.Level, t.Reasons.Split('\n', StringSplitOptions.RemoveEmptyEntries),
        t.OverrideReason, t.Pulse, t.RespiratoryRate, t.SpO2, t.SystolicBp, t.DiastolicBp, t.TemperatureCelsius, t.Gcs, t.PainScore);

    private MlcDto Dto(MlcRecord m, Gender? patientGender)
    {
        var now = time.GetUtcNow();
        var examination = m is { ExaminerId: { } examinerId, ExaminationStartedAt: { } started, ExaminationEndedAt: { } ended }
            ? new MlcExaminationDto(examinerId, m.ExaminerName ?? string.Empty, m.ExaminerRegistration, started, ended, m.ConsentGivenBy ?? string.Empty,
                m.AttendantKind, m.AttendantName, patientGender is { } gender ? m.MissingSafeguards(gender) : [])
            : null;
        return new(
            m.Id, m.Number, m.IdentifiedAt, m.BroughtBy, m.BroughtByName, m.Cause, m.IncidentAt, m.IncidentPlace, m.Injuries, m.ConsciousOnArrival,
            m.SmellOfAlcohol, m.DoctorName, m.DoctorRegistrationNumber, m.PoliceStation, m.IntimatedAt, m.IntimationMode, m.ReceivedBy, m.PoliceEntryNumber,
            m.IntimationOverdue(now), m.Version, m.IsChild, m.IsPocso, m.ReportedTo, examination, m.InvestigatingOfficer, m.ReportForwardedAt, m.ReportDueAt,
            m.ReportOverdue(now));
    }
}

/// <summary>What the medico-legal documents print: the case, its MLC entry, its wound certificate (if any), the patient and the doctor who signed it.</summary>
public sealed record MedicoLegalRecord(EmergencyCase Case, MlcRecord Entry, WoundCertificate? Wound, Patient Patient, PrescriberInfo? Doctor);

/// <summary>
/// An emergency case closed as absconded: decided by another doctor of the department (<see cref="ClinicalPermissions.ErDisposition"/>),
/// never the one who asked (wave 3). Until then the patient stays on the board.
/// </summary>
internal sealed class ErAbscondedApproval(EmergencyService er) : IApprovalAction
{
    public string Kind => EmergencyService.AbscondedKind;

    public string Title => "Emergency case closed as absconded";

    public string ApprovePermission => ClinicalPermissions.ErDisposition;

    public Task<Result<string>> ApplyAsync(ApprovalRequest request, CancellationToken ct) => er.ApplyApprovedDepartureAsync(request, ct);
}

/// <summary>
/// A medico-legal emergency death closed before its certificate, which waits for the post-mortem: decided by a second doctor
/// who confirms death certificates (<see cref="ClinicalPermissions.DeathsConfirm"/>), never the one who asked, as on the ward.
/// </summary>
internal sealed class ErDeathPendingPostMortemApproval(EmergencyService er) : IApprovalAction
{
    public string Kind => EmergencyService.DeathPendingPostMortemKind;

    public string Title => "Emergency death closed pending post-mortem";

    public string ApprovePermission => ClinicalPermissions.DeathsConfirm;

    public Task<Result<string>> ApplyAsync(ApprovalRequest request, CancellationToken ct) => er.ApplyApprovedDepartureAsync(request, ct);
}

/// <summary>
/// Any other emergency death closed without its certificate, through the emergency override: the doctor's clinical reason
/// (audited at Critical) and a second doctor who confirms death certificates (<see cref="ClinicalPermissions.DeathsConfirm"/>),
/// never the one who asked. The case then shows its certificate pending.
/// </summary>
internal sealed class ErDeathOverrideApproval(EmergencyService er) : IApprovalAction
{
    public string Kind => EmergencyService.DeathOverrideKind;

    public string Title => "Emergency death closed without its certificate";

    public string ApprovePermission => ClinicalPermissions.DeathsConfirm;

    public Task<Result<string>> ApplyAsync(ApprovalRequest request, CancellationToken ct) => er.ApplyApprovedDepartureAsync(request, ct);
}

/// <summary>An emergency visit opens its case in the ER, in the visit's own transaction, so the board never misses an arrival.</summary>
internal sealed class EmergencyCaseOpener(HospitalDbContext db, TimeProvider time) : IDomainEventHandler<VisitCreated>
{
    public async Task HandleAsync(VisitCreated created, CancellationToken cancellationToken)
    {
        if (created.Type != VisitType.Emergency || await db.Set<EmergencyCase>().AnyAsync(c => c.VisitId == created.VisitId, cancellationToken))
        {
            return;
        }

        var visit = await db.Set<Visit>().FindAsync([created.VisitId], cancellationToken);
        db.Add(new EmergencyCase
        {
            FacilityId = created.FacilityId,
            PatientId = created.PatientId,
            VisitId = created.VisitId,
            ArrivedAt = visit?.VisitedAt ?? time.GetUtcNow(),
            ArrivalMode = visit?.ReferralSource == ReferralSource.Doctor || visit?.ReferralSource == ReferralSource.Hospital ? ArrivalMode.ReferredIn : ArrivalMode.WalkIn,
        });
    }
}

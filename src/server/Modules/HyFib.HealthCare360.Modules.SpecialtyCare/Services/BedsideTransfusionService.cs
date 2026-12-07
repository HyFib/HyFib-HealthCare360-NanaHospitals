using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.BloodBank;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Common;
using HyFib.HealthCare360.Modules.SpecialtyCare.Features.BloodBank;
using HyFib.HealthCare360.Platform.Identity;

namespace HyFib.HealthCare360.Modules.SpecialtyCare.Services;

/// <summary>
/// The ward's side of a unit of blood: the bedside check by two staff before it is started, the observations
/// while it runs, and its end. The patient and the unit are read from the wristband and the bag and checked against
/// the issue; the second member of staff proves who they are at the starter's screen (<see cref="BedsideWitness"/>).
/// </summary>
public sealed class BedsideTransfusionService(
    HospitalDbContext db,
    IWitnessConfirmations witnesses,
    IAuditLogger audit,
    ICurrentUser currentUser,
    PatientAccessGuard guard,
    TimeProvider time)
{
    /// <summary>
    /// What a second member of staff witnesses at the bedside: a unit of blood checked against the patient before it is
    /// started. Whoever may start a transfusion (nurses, doctors) may witness one, never their own.
    /// </summary>
    public static readonly WitnessPurpose BedsideWitness = new("blood.bedside_check", SpecialtyCarePermissions.BloodBankTransfuse, "a unit of blood checked at the bedside");

    /// <summary>
    /// The patient's units issued to the ward, newest first, with what became of each, the consent a start would rely on, and
    /// how far the group of each unit's request may be relied on (<see cref="BloodRequest.StandingGiven"/>): resting on one
    /// sample, or disputed by samples of the patient that disagree, instead of the first sample's group.
    /// </summary>
    public async Task<Result<PatientBloodUnits>> ForPatientAsync(Guid patientId, CancellationToken ct)
    {
        var patient = await db.Set<Patient>().AsNoTracking().Where(p => p.Id == patientId).Select(p => new { p.Uhid, p.FullName }).FirstOrDefaultAsync(ct);
        if (patient is null)
        {
            return Error.NotFound(nameof(Patient), patientId);
        }

        var issues = await (
                from i in db.Set<BloodIssue>().AsNoTracking()
                join r in db.Set<BloodRequest>() on i.RequestId equals r.Id
                join c in db.Set<BloodComponent>() on i.ComponentId equals c.Id
                where i.PatientId == patientId
                orderby i.IssuedAt descending
                select new { Issue = i, r.RequestNumber, r.AdmissionId, RequestedAt = r.CreatedAt, c.VolumeMl, c.ExpiresAt })
            .Take(30)
            .ToListAsync(ct);
        var requestIds = issues.Select(i => i.Issue.RequestId).Distinct().ToList();
        var groupings = await db.Set<BloodRequest>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(r => r.PatientId == patientId && (r.GroupedAt != null || requestIds.Contains(r.Id)))
            .OrderByDescending(r => r.GroupedAt)
            .ToListAsync(ct);
        var standings = requestIds.ToDictionary(id => id, id => GroupStanding(groupings.FirstOrDefault(r => r.Id == id), groupings));

        // Where a cross-match from before draws were kept counts from: the request's draw (the earlier of two that agreed).
        var crossMatchDrawnAt = requestIds.ToDictionary(id => id, id => groupings.FirstOrDefault(r => r.Id == id)?.CrossMatchDrawnAt);
        var crossMatchIds = issues.Where(i => i.Issue.CrossMatchId is not null).Select(i => i.Issue.CrossMatchId!.Value).ToList();
        var crossMatches = await db.Set<CrossMatch>().AsNoTracking().Where(x => crossMatchIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, ct);
        var issueIds = issues.Select(i => i.Issue.Id).ToList();
        var transfusions = await db.Set<Transfusion>().AsNoTracking().Include(t => t.Observations).Where(t => issueIds.Contains(t.IssueId))
            .ToDictionaryAsync(t => t.IssueId, ct);
        var consents = await ConsentsAsync(patientId, ct);
        var admittedAt = await AdmittedAtAsync(issues.Where(i => i.AdmissionId is not null).Select(i => i.AdmissionId!.Value), ct);

        var units = issues.Select(i => new WardBloodUnit(
                i.Issue.Id, i.RequestNumber, i.Issue.UnitNumber, i.Issue.ComponentType, i.Issue.UnitBloodGroup, i.VolumeMl, i.ExpiresAt,
                i.Issue.IsEmergencyRelease,
                i.Issue.CrossMatchId is { } x && crossMatches.TryGetValue(x, out var match) ? match.ValidUntil(crossMatchDrawnAt[i.Issue.RequestId]) : null,
                i.Issue.IssuedAt, i.Issue.IssuedToName, i.Issue.IssuedAt + BedsideCheck.OutOfStorageLimit, i.Issue.ReturnedAt,
                ConsentFor(consents, BedsideCheck.ConsentSince(i.RequestedAt, i.AdmissionId is { } a ? admittedAt.GetValueOrDefault(a) : null))?.CapturedAt,
                transfusions.TryGetValue(i.Issue.Id, out var t) ? ToDto(t) : null)
        {
            PatientBloodGroup = standings[i.Issue.RequestId].Group,
            GroupStanding = standings[i.Issue.RequestId].Standing,
            DisputedGroups = standings[i.Issue.RequestId].Disputed,
        })
            .ToList();
        var newest = units.FirstOrDefault();
        return new PatientBloodUnits(patientId, patient.Uhid, patient.FullName,
            newest is { GroupStanding: PatientGroupStanding.Grouped } ? newest.PatientBloodGroup : BloodGroup.Unknown, units);
    }

    /// <summary>
    /// The group <paramref name="request"/> goes on and how far it may be relied on, given the samples grouped on the
    /// patient's other requests (<paramref name="patientRequests"/>): a group resting on one sample is disputed while another
    /// sample of the patient disagrees with it.
    /// </summary>
    private static (BloodGroup Group, PatientGroupStanding Standing, IReadOnlyList<BloodGroup> Disputed) GroupStanding(
        BloodRequest? request, IReadOnlyList<BloodRequest> patientRequests)
    {
        if (request is null)
        {
            return (BloodGroup.Unknown, PatientGroupStanding.NotGrouped, []);
        }

        var contrary = request.AwaitingSecondSample
            ? GroupingHistory.Contrary(request.PatientBloodGroup, patientRequests.Where(r => r.Id != request.Id).SelectMany(GroupingHistory.SamplesOf))
            : null;
        return (request.IsGrouped ? request.PatientBloodGroup : BloodGroup.Unknown, request.StandingGiven(contrary), request.DisputedGroups(contrary));
    }

    /// <summary>
    /// The bedside check and the start. Refused, before anything is saved, once the stay has ended, for another patient's
    /// wristband or another bag (each audited as a near miss), a unit not released in an emergency whose request's group
    /// samples of the patient now disagree on, unless it suits every group found (audited as a near miss, at Critical: it
    /// may have been cross-matched on another patient's blood), a unit no longer usable, or no consent; the witness's
    /// confirmation is spent in the same save as the start.
    /// <para>
    /// Two things that may happen to the unit at the same moment are each kept to one. The start is saved under the stay's
    /// lock (<see cref="EncounterLocks"/>), held to the commit, which the discharge takes before it asks for the stay's
    /// running units (<see cref="TransfusionDischargeHolds"/>): a discharge saved at the same moment either commits first,
    /// and the stay is found ended here, or waits and then finds this unit running. And the start writes the issue, as a
    /// return to stock does, so of a start and a return saved at the same moment the second is refused on the issue's
    /// version (409); it writes the unit too, as a hold after a reaction to another unit of its donation does, so of a start
    /// and a hold saved at the same moment the second is refused on the unit's version.
    /// </para>
    /// </summary>
    public async Task<Result<TransfusionDto>> StartAsync(Guid issueId, StartTransfusionRequest request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var issue = await db.Set<BloodIssue>().FirstOrDefaultAsync(i => i.Id == issueId, ct);
        if (issue is null)
        {
            return Error.NotFound(nameof(BloodIssue), issueId);
        }

        // Starting a transfusion changes the patient's record: only someone who may open the chart (EHR-07), as the ward's list of the patient's units is.
        var access = await guard.EnsureCanOpenChartAsync(issue.PatientId, ct);
        if (access.IsFailure)
        {
            return access.Error!;
        }

        // The patient's grouping lock first (BloodGroupingLocks), held to the commit, and the request read under it: a
        // disagreeing sample grouped at the same moment is either seen here, refusing the start, or recorded after it. Taken
        // before the stay's lock; nothing that takes the stay's lock takes this one after it, so the two never wait on each other.
        await BloodGroupingLocks.LockAsync(db, issue.PatientId, ct);
        var bloodRequest = await db.Set<BloodRequest>().AsNoTracking().FirstAsync(r => r.Id == issue.RequestId, ct);
        DateTimeOffset? admittedAt = null;
        if (bloodRequest.AdmissionId is { } stayId)
        {
            // Read under the lock: the discharge closes the stay (PatientDischarged) in the transaction that holds it.
            await EncounterLocks.LockAsync(db, [stayId], ct);
            var stay = await db.Set<AdmissionRecord>().AsNoTracking().Where(a => a.Id == stayId)
                .Select(a => new { a.AdmittedAt, a.DischargedAt }).FirstOrDefaultAsync(ct);
            if (stay?.DischargedAt is not null)
            {
                return Error.Rule("bloodbank.stay_ended",
                    $"The patient's stay has ended: unit {issue.UnitNumber} is not started after the discharge. Return it to the blood bank.");
            }

            admittedAt = stay?.AdmittedAt;
        }
        else if (await SpecialtyLookups.ActiveAdmissionAsync(db, issue.PatientId, ct) is { } current)
        {
            // Blood of no stay given to a patient in a bed holds the stay's discharge too (TransfusionDischargeHolds): the start
            // takes that stay's lock as well, so a discharge saved at the same moment either commits first or finds this unit running.
            await EncounterLocks.LockAsync(db, [current.Id], ct);
        }

        if (issue.IsReturned)
        {
            return Error.Rule("bloodbank.already_returned", "This unit was returned to the blood bank.");
        }

        if (await db.Set<Transfusion>().AnyAsync(t => t.IssueId == issueId, ct))
        {
            return Error.Conflict("bloodbank.transfusion_started", $"Unit {issue.UnitNumber} has already been started.");
        }

        var patient = await db.Set<Patient>().AsNoTracking().Where(p => p.Id == issue.PatientId).Select(p => new { p.Uhid }).FirstAsync(ct);
        var identity = BedsideCheck.Identity(patient.Uhid, request.WristbandUhid, issue.UnitNumber, request.BagUnitNumber);
        if (identity.IsFailure)
        {
            // A near miss: the hospital learns of it even though nothing was started.
            await audit.WriteAsync(new AuditEntry(AuditCategories.Clinical, "bloodbank.bedside_mismatch",
                $"Bedside check of unit {issue.UnitNumber} refused ({identity.Error!.Code}): wristband {Fit(request.WristbandUhid)}, bag {Fit(request.BagUnitNumber)}")
            {
                EntityType = nameof(BloodIssue),
                EntityId = issue.Id.ToString(),
                PatientId = issue.PatientId,
                Severity = AuditSeverity.Warning,
            }, ct);
            return identity.Error!;
        }

        // Samples of the patient that disagree on the group the unit was cross-matched for (possible wrong blood in a tube,
        // found after it was issued): the unit is started only if it suits every group found. A near miss again.
        var disputed = bloodRequest.DisputedGroups(await PatientGroupings.ContraryAsync(db, bloodRequest, ct));
        var grouping = BedsideCheck.Grouping(issue.ComponentType, issue.UnitBloodGroup, issue.IsEmergencyRelease, disputed);
        if (grouping.IsFailure)
        {
            await audit.WriteAsync(new AuditEntry(AuditCategories.Clinical, "bloodbank.bedside_mismatch",
                $"Bedside check of unit {issue.UnitNumber} ({issue.UnitBloodGroup}) refused ({grouping.Error!.Code}): samples of the patient grouped {string.Join(" and ", disputed)}, possible wrong blood in tube")
            {
                EntityType = nameof(BloodIssue),
                EntityId = issue.Id.ToString(),
                PatientId = issue.PatientId,
                Severity = AuditSeverity.Critical,
            }, ct);
            return grouping.Error!;
        }

        var now = time.GetUtcNow();
        var unit = await db.Set<BloodComponent>().FirstAsync(c => c.Id == issue.ComponentId, ct);
        var crossMatch = issue.CrossMatchId is { } crossMatchId
            ? await db.Set<CrossMatch>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == crossMatchId, ct)
            : null;
        var usable = BedsideCheck.Usable(now, issue.IssuedAt, unit.ExpiresAt, issue.IsEmergencyRelease, crossMatch, bloodRequest.CrossMatchDrawnAt, onHold: unit.IsHeld);
        if (usable.IsFailure)
        {
            return usable.Error!;
        }

        var consent = ConsentFor(await ConsentsAsync(issue.PatientId, ct), BedsideCheck.ConsentSince(bloodRequest.CreatedAt, admittedAt));
        var consented = BedsideCheck.Consent(consent is not null, issue.IsEmergencyRelease, request.ConsentDeferredReason);
        if (consented.IsFailure)
        {
            return consented.Error!;
        }

        var userName = currentUser.DisplayName ?? currentUser.UserName ?? string.Empty;
        var transfusion = new Transfusion
        {
            FacilityId = issue.FacilityId,
            IssueId = issue.Id,
            RequestId = issue.RequestId,
            PatientId = issue.PatientId,
            UnitNumber = issue.UnitNumber,
            ComponentType = issue.ComponentType,
            StartedAt = now,
            StartedByUserId = currentUser.UserId,
            StartedByName = userName,
            ConsentId = consent?.Id,
            ConsentDeferredReason = consent is null ? request.ConsentDeferredReason!.Trim() : null,
            Status = TransfusionStatus.InProgress,
        };
        var witness = await witnesses.UseAsync(request.WitnessConfirmationId, BedsideWitness.Key, issue.PatientId, nameof(Transfusion), transfusion.Id, ct);
        if (witness.IsFailure)
        {
            return witness.Error!;
        }

        (transfusion.WitnessUserId, transfusion.WitnessName) = (witness.Value.UserId, witness.Value.Name);
        transfusion.Observations.Add(Observation(transfusion.Id, TransfusionObservationKind.Baseline, now, request.Baseline, userName));
        db.Add(transfusion);

        // Written with the start so that a return to stock saved meanwhile, which writes the issue too, conflicts with it; and the
        // unit, so that a hold placed on it at the same moment (a reaction to another unit of its donation) conflicts with the
        // start too (409), and the unit is never started on a hold the check above did not see.
        issue.UpdatedAt = now;
        unit.UpdatedAt = now;
        audit.Add(new AuditEntry(AuditCategories.Clinical, "bloodbank.transfusion_started",
            $"Unit {issue.UnitNumber} checked at the bedside with {witness.Value.Name} and started")
        {
            EntityType = nameof(Transfusion),
            EntityId = transfusion.Id.ToString(),
            PatientId = issue.PatientId,
            Details = new { issue = issue.Id, witness = witness.Value.UserId, consent = consent?.Id },
        });
        if (consent is null)
        {
            audit.Add(new AuditEntry(AuditCategories.Clinical, "bloodbank.consent_deferred",
                Fit($"Unit {issue.UnitNumber}, released in an emergency, started before the patient's consent was taken: {transfusion.ConsentDeferredReason}", 1000))
            {
                EntityType = nameof(Transfusion),
                EntityId = transfusion.Id.ToString(),
                PatientId = issue.PatientId,
                Severity = AuditSeverity.Warning,
            });
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return ToDto(transfusion);
    }

    /// <summary>A set of observations while the transfusion runs.</summary>
    public async Task<Result<TransfusionDto>> ObserveAsync(Guid transfusionId, RecordTransfusionObservationRequest request, CancellationToken ct)
    {
        var transfusion = await db.Set<Transfusion>().Include(t => t.Observations).FirstOrDefaultAsync(t => t.Id == transfusionId, ct);
        if (transfusion is null)
        {
            return Error.NotFound(nameof(Transfusion), transfusionId);
        }

        // Observations are part of the patient's record: only someone who may open the chart (EHR-07).
        var access = await guard.EnsureCanOpenChartAsync(transfusion.PatientId, ct);
        if (access.IsFailure)
        {
            return access.Error!;
        }

        db.SetExpectedVersion(transfusion, request.Version);
        var observation = Observation(transfusion.Id, request.Kind, request.RecordedAt ?? time.GetUtcNow(), request.Values,
            currentUser.DisplayName ?? currentUser.UserName ?? string.Empty);
        var observed = transfusion.Observe(observation);
        if (observed.IsFailure)
        {
            return observed.Error!;
        }

        db.Add(observation);
        transfusion.UpdatedAt = time.GetUtcNow();
        await db.SaveChangesAsync(ct);
        return ToDto(transfusion);
    }

    /// <summary>Ends the transfusion, completed or stopped, with the volume given and the observations at the end.</summary>
    public async Task<Result<TransfusionDto>> EndAsync(Guid transfusionId, EndTransfusionRequest request, CancellationToken ct)
    {
        var transfusion = await db.Set<Transfusion>().Include(t => t.Observations).FirstOrDefaultAsync(t => t.Id == transfusionId, ct);
        if (transfusion is null)
        {
            return Error.NotFound(nameof(Transfusion), transfusionId);
        }

        // Ending it records the vitals and the volume given, and answers with them: only someone who may open the chart (EHR-07).
        var access = await guard.EnsureCanOpenChartAsync(transfusion.PatientId, ct);
        if (access.IsFailure)
        {
            return access.Error!;
        }

        db.SetExpectedVersion(transfusion, request.Version);
        var issue = await db.Set<BloodIssue>().AsNoTracking().Where(i => i.Id == transfusion.IssueId).Select(i => new { i.ComponentId }).FirstAsync(ct);
        var volume = await db.Set<BloodComponent>().AsNoTracking().Where(c => c.Id == issue.ComponentId).Select(c => c.VolumeMl).FirstAsync(ct);
        var endedAt = request.EndedAt ?? time.GetUtcNow();
        var userName = currentUser.DisplayName ?? currentUser.UserName ?? string.Empty;
        var observation = Observation(transfusion.Id, TransfusionObservationKind.End, endedAt, request.Observation, userName);
        var ended = transfusion.End(endedAt, request.Stopped, request.StopReason, request.VolumeMl, volume, observation, currentUser.UserId, userName);
        if (ended.IsFailure)
        {
            return ended.Error!;
        }

        db.Add(observation);
        audit.Add(new AuditEntry(AuditCategories.Clinical, request.Stopped ? "bloodbank.transfusion_stopped" : "bloodbank.transfusion_completed",
            Fit(request.Stopped
                ? $"Unit {transfusion.UnitNumber} stopped after {request.VolumeMl} ml: {transfusion.StopReason}"
                : $"Unit {transfusion.UnitNumber} completed, {request.VolumeMl} ml given", 1000))
        {
            EntityType = nameof(Transfusion),
            EntityId = transfusion.Id.ToString(),
            PatientId = transfusion.PatientId,
            Severity = request.Stopped ? AuditSeverity.Warning : AuditSeverity.Info,
        });
        await db.SaveChangesAsync(ct);
        return ToDto(transfusion);
    }

    /// <summary>The patient's transfusion consents in force (given and not withdrawn), newest first.</summary>
    private async Task<List<(Guid Id, DateTimeOffset CapturedAt)>> ConsentsAsync(Guid patientId, CancellationToken ct) =>
        (await db.Set<PatientConsent>().AsNoTracking()
            .Where(c => c.PatientId == patientId && c.Type == ConsentType.BloodTransfusion && c.Granted && c.RevokedAt == null)
            .OrderByDescending(c => c.CapturedAt)
            .Select(c => new { c.Id, c.CapturedAt })
            .ToListAsync(ct))
        .Select(c => (c.Id, c.CapturedAt))
        .ToList();

    private static (Guid Id, DateTimeOffset CapturedAt)? ConsentFor(List<(Guid Id, DateTimeOffset CapturedAt)> consents, DateTimeOffset since) =>
        consents.Where(c => c.CapturedAt >= since).Select(c => ((Guid Id, DateTimeOffset CapturedAt)?)c).FirstOrDefault();

    private async Task<Dictionary<Guid, DateTimeOffset?>> AdmittedAtAsync(IEnumerable<Guid> admissionIds, CancellationToken ct)
    {
        var ids = admissionIds.Distinct().ToList();
        return ids.Count == 0
            ? []
            : await db.Set<AdmissionRecord>().AsNoTracking().Where(a => ids.Contains(a.Id))
                .ToDictionaryAsync(a => a.Id, a => (DateTimeOffset?)a.AdmittedAt, ct);
    }

    private TransfusionObservation Observation(Guid transfusionId, TransfusionObservationKind kind, DateTimeOffset at, TransfusionObservationValues values,
        string userName) => new()
        {
            TransfusionId = transfusionId,
            Kind = kind,
            RecordedAt = at,
            RecordedByUserId = currentUser.UserId,
            RecordedByName = userName,
            TemperatureC = values.TemperatureC,
            PulsePerMinute = values.PulsePerMinute,
            SystolicMmHg = values.SystolicMmHg,
            DiastolicMmHg = values.DiastolicMmHg,
            RespiratoryRate = values.RespiratoryRate,
            SpO2Percent = values.SpO2Percent,
        };

    internal static TransfusionDto ToDto(Transfusion t) => new(
        t.Id, t.IssueId, t.StartedAt, t.StartedByName, t.WitnessName, t.ConsentId, t.ConsentDeferredReason, t.Status, t.EndedAt, t.EndedByName, t.VolumeMl,
        t.StopReason,
        [.. t.Observations.OrderBy(o => o.RecordedAt).ThenBy(o => o.Kind).Select(o => new TransfusionObservationDto(
            o.Kind, o.RecordedAt, o.RecordedByName, o.TemperatureC, o.PulsePerMinute, o.SystolicMmHg, o.DiastolicMmHg, o.RespiratoryRate, o.SpO2Percent))],
        t.Version);

    private static string Fit(string text, int length = 32) => text.Length <= length ? text : text[..(length - 1)] + "…";
}

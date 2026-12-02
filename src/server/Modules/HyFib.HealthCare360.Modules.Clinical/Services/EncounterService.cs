using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.Encounters;
using HyFib.HealthCare360.Modules.Clinical.Persistence;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Settings;

namespace HyFib.HealthCare360.Modules.Clinical.Services;

/// <summary>
/// Physician-desktop encounters (EMR-02..07): start from a visit or admission (optionally from a speciality template),
/// edit the SOAP note, sign it, and amend signed notes with an attested reason. Internal referrals notify the
/// referred doctor in-app when the note is signed. An encounter is its author's: a doctor starts one in their own name,
/// and another doctor writes or signs it only while covering for its author (maker-checker, slice 15).
/// </summary>
public sealed class EncounterService(
    HospitalDbContext db,
    ClinicalAccess access,
    VisitService visits,
    IAdmissionDirectory admissions,
    IStayCareTeams careTeams,
    ICurrentUser currentUser,
    INotificationService notifications,
    ISettingsService settings,
    IApprovals approvals,
    IAuditLogger audit,
    TimeProvider time)
{
    /// <summary>Another doctor's signed encounter amended with its author's, or the head of department's, approval (slice 15).</summary>
    public const string AmendKind = "clinical.encounter_amend";

    /// <summary>How many times a start is tried when another write to its visit, token or appointment, or another start of the doctor's note on the visit, is saved first.</summary>
    private const int StartAttempts = 3;

    /// <summary>
    /// Starts an encounter. Started for a visit, it starts the visit and puts the visit's queue token in service in the same
    /// transaction (<see cref="VisitService.StartWithTokenAsync"/>): the worklist's <em>Start</em> is this one call. Another
    /// write to the visit, its token or its appointment saved between this one's reads and its save (the token started from
    /// the front desk's queue screen, or by a staff app still open from before, which sent both calls at once) is a
    /// concurrency conflict: the start then reads them again and starts over, rather than fail as changed by someone else.
    /// So is another start of the doctor's note on the visit saved first, which the database refuses this one for
    /// (<see cref="EncounterConfiguration.OneOpenPerVisitAndDoctor"/>): reading again, the start finds that encounter and
    /// answers that it is already open, with its id.
    /// </summary>
    public async Task<Result<EncounterDetail>> StartAsync(StartEncounterRequest request, CancellationToken ct)
    {
        for (var attempt = 1; attempt < StartAttempts; attempt++)
        {
            try
            {
                return await StartOnceAsync(request, ct);
            }
            catch (DbUpdateException saveFailed) when (saveFailed is DbUpdateConcurrencyException || EncounterConfiguration.SecondOpenEncounter(saveFailed))
            {
                db.ChangeTracker.Clear();
            }
        }

        return await StartOnceAsync(request, ct);
    }

    private async Task<Result<EncounterDetail>> StartOnceAsync(StartEncounterRequest request, CancellationToken ct)
    {
        if (currentUser.FacilityId is not { } facilityId)
        {
            return Error.Rule("facility.required", "Select a facility first.");
        }

        var allowed = await access.EnsureCanRecordAsync(request.PatientId, ct);
        if (allowed.IsFailure)
        {
            return allowed.Error!;
        }

        if ((request.PractitionerId ?? currentUser.PractitionerId) is not { } practitionerId)
        {
            return Error.Rule("practitioner.required", "Your user account is not linked to a doctor. Choose the treating practitioner.");
        }

        // A doctor's note is in their own name. Only an account not linked to a doctor (a scribe) names the treating doctor,
        // whose note it is and who signs it.
        if (currentUser.PractitionerId is { } own && practitionerId != own)
        {
            return Error.Forbidden("encounter.own_name",
                "A doctor starts an encounter in their own name. Leave the treating doctor out, or ask that doctor to start it.");
        }

        // An encounter of a stay is the patient's own: orders and prescriptions made in it take the stay from it.
        if (await ClinicalStays.RefusalAsync(admissions, request.AdmissionId, request.PatientId, null, mustGoOn: false, "recorded", ct) is { } wrongStay)
        {
            return wrongStay;
        }

        var type = request.Type ?? EncounterType.OutPatient;
        var departmentId = request.DepartmentId;
        string? complaint = request.ChiefComplaint;
        var now = time.GetUtcNow();
        QueueToken? token = null;

        if (request.VisitId is { } visitId)
        {
            var visit = await db.Set<Visit>().FirstOrDefaultAsync(v => v.Id == visitId, ct);
            if (visit is null || visit.PatientId != request.PatientId)
            {
                return Error.Field("visitId", "This visit does not belong to the patient.");
            }

            if (visit.Status == VisitStatus.Cancelled)
            {
                return Error.Rule("visit.cancelled", "This visit was cancelled.");
            }

            var open = await db.Set<Encounter>()
                .Where(e => e.VisitId == visitId && e.PractitionerId == practitionerId && e.Status == EncounterStatus.InProgress)
                .Select(e => (Guid?)e.Id)
                .FirstOrDefaultAsync(ct);
            if (open is not null)
            {
                return Error.Conflict("encounter.already_open", "An unsigned encounter already exists for this visit. Continue it instead.", new { encounterId = open });
            }

            type = request.Type ?? MapVisitType(visit.Type);
            departmentId ??= visit.DepartmentId;
            complaint ??= visit.ChiefComplaint;
            token = await visits.StartWithTokenAsync(visit, now, ct);
        }

        var encounter = new Encounter
        {
            FacilityId = facilityId,
            PatientId = request.PatientId,
            VisitId = request.VisitId,
            AdmissionId = request.AdmissionId,
            PractitionerId = practitionerId,
            DepartmentId = departmentId ?? await db.Set<Practitioner>().Where(p => p.Id == practitionerId).Select(p => p.DepartmentId).FirstOrDefaultAsync(ct),
            Type = type,
            StartedAt = now,
            TemplateId = request.TemplateId,
        };

        var content = new EncounterContent(complaint, null, null, null, null, null, null, null, null, null, null);
        if (request.TemplateId is { } templateId)
        {
            var template = await db.Set<ClinicalTemplate>().AsNoTracking().FirstOrDefaultAsync(t => t.Id == templateId && t.IsActive, ct);
            if (template is null)
            {
                return Error.Field("templateId", "Choose an active template.");
            }

            content = content with
            {
                ChiefComplaint = complaint ?? template.ChiefComplaint,
                HistoryOfPresentIllness = template.HistoryOfPresentIllness,
                Examination = template.Examination,
                Assessment = template.Assessment,
                Plan = template.Plan,
                FollowUpAdvice = template.FollowUpAdvice,
                FollowUpDate = template.FollowUpDays is > 0 ? time.Today().AddDays(template.FollowUpDays.Value) : null,
            };
        }

        encounter.Update(content);
        db.Add(encounter);
        await db.SaveChangesAsync(ct);
        if (token is not null)
        {
            await visits.PublishQueueChangeAsync(token, ct);
        }

        return await DetailAsync(encounter, ct);
    }

    /// <summary>
    /// Edits the open note: by its author or a doctor covering for them (<see cref="AuthorshipRefusalAsync"/>). A follow-up
    /// date set or moved is between today and two years ahead; one left as it was is kept, however old the note.
    /// </summary>
    public Task<Result<EncounterDetail>> UpdateAsync(Guid id, UpdateEncounterRequest request, CancellationToken ct) =>
        ChangeAsync(id, request.Version, async e =>
        {
            // A signed note is refused as such by Update: it changes only through an amendment.
            if (!e.IsLocked
                && (await AuthorshipRefusalAsync(e, signing: false, ct) ?? EncounterFollowUpRule.Refusal(e.FollowUpDate, request.FollowUpDate, time.Today())) is { } refused)
            {
                return refused;
            }

            return e.Update(request.ToContent());
        }, ct);

    /// <summary>
    /// Signs the open note as the signed-in doctor: its author, or a doctor covering for them, and never in another's name
    /// from an account not linked to a doctor (<see cref="AuthorshipRefusalAsync"/>).
    /// </summary>
    public Task<Result<EncounterDetail>> SignAsync(Guid id, uint version, CancellationToken ct) =>
        ChangeAsync(id, version, async e =>
        {
            if (!e.IsLocked && await AuthorshipRefusalAsync(e, signing: true, ct) is { } refused)
            {
                return refused;
            }

            var result = e.Sign(currentUser.UserId, currentUser.PractitionerId, time.GetUtcNow());
            if (result.IsSuccess)
            {
                await NotifyReferralAsync(e, ct);
            }

            return result;
        }, ct);

    /// <summary>
    /// Why the signed-in user may not write, or sign, the open <paramref name="encounter"/>; null when they may. Its author
    /// writes and signs it, or a doctor covering for them: on the care team of the encounter's stay with the author, or
    /// handed the patient over by the author (<see cref="ClinicalSignOff.MayWriteEncounter"/>). An account not linked to a
    /// doctor writes the note it was given (a scribe) but never signs it, as a signature records the signer's own doctor.
    /// A hospital that lets any doctor amend another's encounter (<see cref="ClinicalSignOff.EncounterAmendByAuthorSetting"/>
    /// off, which a second administrator approves) lets any doctor write and sign it as well.
    /// </summary>
    private async Task<Error?> AuthorshipRefusalAsync(Encounter encounter, bool signing, CancellationToken ct)
    {
        if (await settings.GetAsync<bool?>(ClinicalSignOff.EncounterAmendByAuthorSetting, encounter.FacilityId, ct) == false)
        {
            return null;
        }

        if (currentUser.PractitionerId is not { } doctor)
        {
            return signing
                ? Error.Forbidden("encounter.doctor_required",
                    "An encounter is signed by a doctor as themselves: your account is not linked to a doctor in the practitioner list. Its doctor signs it.")
                : null;
        }

        if (doctor == encounter.PractitionerId)
        {
            return null;
        }

        var now = time.GetUtcNow();
        var stay = encounter.AdmissionId is { } admissionId ? await careTeams.OfAdmissionAsync(admissionId, ct) : null;
        var handovers = await db.Set<DoctorHandover>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(h => h.FromPractitionerId == encounter.PractitionerId && h.ToPractitionerId == doctor && h.EndedAt == null && h.Until > now)
            .ToListAsync(ct);
        if (ClinicalSignOff.MayWriteEncounter(encounter, doctor, stay, handovers, now))
        {
            return null;
        }

        var author = (await PrintQueries.PractitionerNamesAsync(db, [encounter.PractitionerId], ct)).GetValueOrDefault(encounter.PractitionerId) ?? "another doctor";
        return Error.Forbidden("encounter.not_author",
            $"This encounter is {author}'s. It is written and signed by {author}, a doctor on the same stay's care team, or a doctor {author} handed the patient over to.");
    }

    /// <summary>
    /// Amends a signed encounter, keeping the original (the amendment history holds the text as it was). Its author amends
    /// at once; another doctor asks, and the amendment is made when the author or the head of the encounter's department
    /// approves it (maker-checker, slice 15), unless the hospital lets any doctor amend
    /// (<see cref="ClinicalSignOff.EncounterAmendByAuthorSetting"/> off, which a second administrator approves).
    /// </summary>
    public async Task<Result<EncounterAmendOutcome>> AmendAsync(Guid id, AmendEncounterRequest request, CancellationToken ct)
    {
        var encounter = await db.Set<Encounter>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking().FirstOrDefaultAsync(e => e.Id == id, ct);
        if (encounter is null)
        {
            return Error.NotFound(nameof(Encounter), id);
        }

        if (encounter.IsLocked
            && ClinicalSignOff.AmendNeedsApproval(encounter, currentUser.UserId, currentUser.PractitionerId)
            && await settings.GetAsync<bool?>(ClinicalSignOff.EncounterAmendByAuthorSetting, encounter.FacilityId, ct) != false)
        {
            var allowed = await access.EnsureCanOpenAsync(encounter.PatientId, ct);
            if (allowed.IsFailure)
            {
                return allowed.Error!;
            }

            if (encounter.Version != request.Version)
            {
                return Error.Conflict("concurrency.conflict", "This encounter was changed by someone else. Reload it and make the change again.");
            }

            if (string.IsNullOrWhiteSpace(request.Reason))
            {
                return Error.Field("reason", "Give a reason for the amendment.");
            }

            if (EncounterFollowUpRule.Refusal(encounter.FollowUpDate, request.FollowUpDate, time.Today()) is { } badDate)
            {
                return badDate;
            }

            var asked = await AskAmendAsync(encounter, request, ct);
            return asked.IsFailure ? asked.Error! : new EncounterAmendOutcome(null, asked.Value);
        }

        // The follow-up date is checked only where the amendment sets or moves it: an old note's date, long past, stays as
        // it was, and so does the follow-up it booked.
        var amended = await ChangeAsync(id, request.Version, e => Task.FromResult(
            EncounterFollowUpRule.Refusal(e.FollowUpDate, request.FollowUpDate, time.Today()) is { } refused
                ? refused
                : e.Amend(request.ToContent(), request.Reason, currentUser.UserId, time.GetUtcNow())), ct);
        return amended.IsFailure ? amended.Error! : new EncounterAmendOutcome(amended.Value, null);
    }

    private async Task<Result<ApprovalRequestDto>> AskAmendAsync(Encounter encounter, AmendEncounterRequest request, CancellationToken ct)
    {
        var uhid = await db.Set<Patient>().AsNoTracking().Where(p => p.Id == encounter.PatientId).Select(p => p.Uhid).FirstAsync(ct);
        var authorId = encounter.SignedByPractitionerId ?? encounter.PractitionerId;
        var names = await PrintQueries.PractitionerNamesAsync(db, [authorId], ct);
        var author = names.GetValueOrDefault(authorId) ?? "the author";
        var changed = EncounterAmendments.Changed(encounter.Content, request.ToContent());
        return await approvals.RequestAsync(
            AmendKind,
            new ApprovalSubject(nameof(Encounter), encounter.Id, encounter.Version, encounter.FacilityId, encounter.PatientId),
            new EncounterAmendPayload(encounter.Id, request),
            $"Amend {author}'s signed encounter of {uhid} ({encounter.StartedAt.ToOffset(TimeSpan.FromHours(5.5)):d MMM yyyy})",
            [
                new("Patient", uhid),
                new("Encounter", $"{encounter.Type}, {encounter.StartedAt.ToOffset(TimeSpan.FromHours(5.5)):d MMM yyyy HH:mm}, signed by {author}"),
                new("What changes", changed.Count == 0 ? "Nothing in the note's text" : string.Join(", ", changed)),
                new("Who decides", $"{author}, or the head of the encounter's department. The original note is kept in the amendment history either way."),
            ],
            request.Reason,
            ct);
    }

    /// <summary>
    /// Makes an amendment another doctor asked for, once the author or the head of the encounter's department approves it:
    /// over the encounter as it was asked (<c>approval.stale</c>), recorded as the asking doctor's amendment with the approver
    /// named, and audited with both.
    /// </summary>
    internal async Task<Result<string>> ApplyAmendAsync(ApprovalRequest request, CancellationToken ct)
    {
        var asked = ApprovalPayload.Read<EncounterAmendPayload>(request.Payload);
        var encounter = await db.Set<Encounter>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).Include(e => e.Amendments)
            .FirstOrDefaultAsync(e => e.Id == asked.EncounterId, ct);
        if (encounter is null)
        {
            return Error.Rule("encounter.gone", "The encounter no longer exists, so nothing was changed.");
        }

        if (!await MayApproveAmendAsync(encounter, ct))
        {
            return Error.Forbidden("encounter.amend_approver",
                "Only the doctor who wrote this encounter, or the head of its department, approves another doctor's amendment.");
        }

        if (encounter.Version != request.SubjectVersion)
        {
            return Error.Rule("approval.stale", "The encounter changed after this amendment was asked for, so nothing was changed. Ask again.");
        }

        // A follow-up date the amendment moves was checked when it was asked for; by now it may have passed.
        if (EncounterFollowUpRule.Refusal(encounter.FollowUpDate, asked.Request.FollowUpDate, time.Today()) is not null)
        {
            return Error.Rule("encounter.follow_up_passed",
                "The follow-up date this amendment sets has passed since it was asked for, so nothing was changed. Ask again with a new date.");
        }

        var approver = currentUser.DisplayName ?? currentUser.UserName ?? "the approver";
        var amended = encounter.Amend(asked.Request.ToContent(), $"{asked.Request.Reason.Trim()} (approved by {approver})", request.RequestedBy, time.GetUtcNow());
        if (amended.IsFailure)
        {
            return amended.Error!;
        }

        audit.Add(new AuditEntry(AuditCategories.Clinical, "encounter.amended_with_approval",
            $"Signed encounter amended by {request.RequestedByName}, approved by {approver}: {asked.Request.Reason.Trim()}")
        {
            PatientId = encounter.PatientId,
            EntityType = nameof(Encounter),
            EntityId = encounter.Id.ToString(),
            Severity = AuditSeverity.Warning,
            Details = new { approval = request.Id, requestedBy = request.RequestedBy, approvedBy = currentUser.UserId },
        });
        return "Encounter amended; the original is kept";
    }

    /// <summary>The author of the encounter, or the head of its department, approves another doctor's amendment.</summary>
    private async Task<bool> MayApproveAmendAsync(Encounter encounter, CancellationToken ct)
    {
        if (ClinicalSignOff.IsAuthor(encounter, currentUser.UserId, currentUser.PractitionerId))
        {
            return true;
        }

        if (currentUser.PractitionerId is not { } approver || encounter.DepartmentId is not { } departmentId)
        {
            return false;
        }

        return await db.Set<Department>().IgnoreQueryFilters().AnyAsync(d => d.Id == departmentId && d.HeadPractitionerId == approver, ct);
    }

    /// <summary>
    /// The encounter as the API gives it, with who signed it and who amended it last as the print names them (the doctor
    /// signing may be one covering for its author). Its <see cref="Encounter.Amendments"/> must be loaded.
    /// </summary>
    public async Task<Result<EncounterDetail>> DetailAsync(Encounter encounter, CancellationToken ct)
    {
        var practitioners = await PrintQueries.PractitionerNamesAsync(db, [encounter.PractitionerId, encounter.SignedByPractitionerId], ct);
        var departments = await PrintQueries.DepartmentNamesAsync(db, [encounter.DepartmentId], ct);
        var latest = encounter.Amendments.OrderByDescending(a => a.AmendedAt).FirstOrDefault();
        return EncounterMapping.ToDetail(encounter, practitioners.GetValueOrDefault(encounter.PractitionerId),
            encounter.DepartmentId is { } d ? departments.GetValueOrDefault(d) : null) with
        {
            SignedByName = encounter.SignedByPractitionerId is { } signer ? practitioners.GetValueOrDefault(signer) : null,
            AmendedByName = latest is null ? null : await PrintQueries.UserNameAsync(db, latest.AmendedByUserId, ct),
        };
    }

    private async Task<Result<EncounterDetail>> ChangeAsync(Guid id, uint version, Func<Encounter, Task<Result>> change, CancellationToken ct)
    {
        var encounter = await db.Set<Encounter>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Include(e => e.Amendments)
            .FirstOrDefaultAsync(e => e.Id == id, ct);
        if (encounter is null)
        {
            return Error.NotFound(nameof(Encounter), id);
        }

        var allowed = await access.EnsureCanOpenAsync(encounter.PatientId, ct);
        if (allowed.IsFailure)
        {
            return allowed.Error!;
        }

        db.SetExpectedVersion(encounter, version);
        var result = await change(encounter);
        if (result.IsFailure)
        {
            return result.Error!;
        }

        await db.SaveChangesAsync(ct);
        return await DetailAsync(encounter, ct);
    }

    /// <summary>In-app notice to the referred doctor (users linked to that practitioner) once the note is signed.</summary>
    private async Task NotifyReferralAsync(Encounter encounter, CancellationToken ct)
    {
        if (encounter.ReferralPractitionerId is not { } referredTo)
        {
            return;
        }

        var users = await db.Set<User>().Where(u => u.PractitionerId == referredTo && u.IsActive).Select(u => u.Id).ToListAsync(ct);
        var uhid = await db.Set<Patient>().Where(p => p.Id == encounter.PatientId).Select(p => p.Uhid).FirstOrDefaultAsync(ct);
        await notifications.NotifyUsersAsync(users, "New referral", $"Patient {uhid} has been referred to you: {encounter.ReferralReason}",
            $"/emr/patients/{encounter.PatientId}", "clinical", "info", ct);
    }

    private static EncounterType MapVisitType(VisitType type) => type switch
    {
        VisitType.InPatient => EncounterType.InPatient,
        VisitType.Emergency => EncounterType.Emergency,
        VisitType.Telehealth => EncounterType.Telehealth,
        VisitType.HealthCheckup => EncounterType.HealthCheckup,
        _ => EncounterType.OutPatient,
    };
}

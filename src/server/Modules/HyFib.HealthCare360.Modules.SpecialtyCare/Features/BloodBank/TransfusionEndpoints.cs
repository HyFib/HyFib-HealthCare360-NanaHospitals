using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.BloodBank;
using HyFib.HealthCare360.Modules.SpecialtyCare.Services;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Settings;

namespace HyFib.HealthCare360.Modules.SpecialtyCare.Features.BloodBank;

/// <summary>/api/v1/blood-bank/requests, /issues and /reactions — requests, grouping, cross-match, issue/return and reactions.</summary>
internal static class TransfusionEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/blood-bank").WithTags("Blood Bank").RequireFeature(FeatureKeys.BloodBank);

        group.MapGet("/requests", ListRequests).RequirePermission(SpecialtyCarePermissions.BloodBankRead);
        group.MapGet("/requests/{id:guid}", GetRequest).RequirePermission(SpecialtyCarePermissions.BloodBankRead);
        group.MapPost("/requests", async (CreateBloodRequestRequest r, TransfusionService s, CancellationToken ct) =>
                (await s.CreateRequestAsync(r, ct)).ToHttpResult(x => TypedResults.Created($"/api/v1/blood-bank/requests/{x.Id}", new { x.Id, x.RequestNumber })))
            .RequirePermission(SpecialtyCarePermissions.BloodBankRequests).WithValidation<CreateBloodRequestRequest>();
        group.MapPost("/requests/{id:guid}/cancel", async (Guid id, BloodReasonRequest r, TransfusionService s, CancellationToken ct) =>
                (await s.CancelRequestAsync(id, r.Reason, ct)).ToNoContent())
            .RequirePermission(SpecialtyCarePermissions.BloodBankRequests).WithValidation<BloodReasonRequest>();
        // A request part of which was issued cannot be cancelled: the blood bank, which issues the rest, says when no more are to come.
        group.MapPost("/requests/{id:guid}/close", async (Guid id, BloodReasonRequest r, TransfusionService s, CancellationToken ct) =>
                (await s.CloseRequestAsync(id, r.Reason, ct)).ToNoContent())
            .RequirePermission(SpecialtyCarePermissions.BloodBankIssue).WithValidation<BloodReasonRequest>();
        group.MapPost("/requests/{id:guid}/grouping", async (Guid id, GroupPatientRequest r, TransfusionService s, CancellationToken ct) =>
                (await s.GroupPatientAsync(id, r, ct)).ToNoContent())
            .RequirePermission(SpecialtyCarePermissions.BloodBankCrossmatch).WithValidation<GroupPatientRequest>();
        // The treating doctor, from their own sign-in: one who may ask for blood and whose account is a doctor's (checked
        // by the service), never the blood bank typing a name.
        group.MapPost("/requests/{id:guid}/emergency-release", async (Guid id, EmergencyReleaseRequest r, TransfusionService s, CancellationToken ct) =>
                (await s.AuthoriseEmergencyReleaseAsync(id, r, ct)).ToNoContent())
            .RequirePermission(SpecialtyCarePermissions.BloodBankRequests).WithValidation<EmergencyReleaseRequest>();
        // Group-specific blood on one sample, before a second sample confirms the group: the treating doctor again, from
        // their own sign-in, with the clinical reason (the emergency override of the two-sample rule).
        group.MapPost("/requests/{id:guid}/single-sample-override", async (Guid id, SingleSampleOverrideRequest r, TransfusionService s, CancellationToken ct) =>
                (await s.AuthoriseSingleSampleOverrideAsync(id, r, ct)).ToNoContent())
            .RequirePermission(SpecialtyCarePermissions.BloodBankRequests).WithValidation<SingleSampleOverrideRequest>();
        group.MapGet("/requests/{id:guid}/compatible-units", CompatibleUnits).RequirePermission(SpecialtyCarePermissions.BloodBankCrossmatch);
        group.MapPost("/requests/{id:guid}/crossmatches", async (Guid id, RecordCrossMatchRequest r, TransfusionService s, TimeProvider t, CancellationToken ct) =>
                (await s.CrossMatchAsync(id, r, ct)).ToHttpResult(c => TypedResults.Ok(ToDto(c, t.GetUtcNow()))))
            .RequirePermission(SpecialtyCarePermissions.BloodBankCrossmatch).WithValidation<RecordCrossMatchRequest>();
        group.MapPost("/requests/{id:guid}/issues", async (Guid id, IssueBloodRequest r, TransfusionService s, CancellationToken ct) =>
                (await s.IssueAsync(id, r, ct)).ToHttpResult(i => TypedResults.Ok(ToDto(i))))
            .RequirePermission(SpecialtyCarePermissions.BloodBankIssue).WithValidation<IssueBloodRequest>();

        group.MapPost("/issues/{id:guid}/return", async (Guid id, ReturnBloodRequest r, TransfusionService s, CancellationToken ct) =>
                (await s.ReturnAsync(id, r, ct)).ToHttpResult(i => TypedResults.Ok(ToDto(i))))
            .RequirePermission(SpecialtyCarePermissions.BloodBankIssue).WithValidation<ReturnBloodRequest>();
        group.MapPost("/issues/{id:guid}/reactions", async (Guid id, ReportReactionRequest r, TransfusionService s, CancellationToken ct) =>
                (await s.ReportReactionAsync(id, r, ct)).ToHttpResult(x => TypedResults.Created($"/api/v1/blood-bank/reactions/{x.Id}", new { x.Id })))
            .RequirePermission(SpecialtyCarePermissions.BloodBankReactions).WithValidation<ReportReactionRequest>();

        group.MapGet("/reactions", ListReactions).RequirePermission(SpecialtyCarePermissions.BloodBankRead);
        group.MapPost("/reactions/{id:guid}/investigate", async (Guid id, TransfusionService s, CancellationToken ct) =>
                (await s.InvestigateReactionAsync(id, ct)).ToNoContent())
            .RequirePermission(SpecialtyCarePermissions.BloodBankReactionsInvestigate);
        // Lowering the severity or imputability waits for the blood bank medical officer (202); anything else is made at once (204).
        group.MapPut("/reactions/{id:guid}/classification", async (Guid id, ClassifyReactionRequest r, ReactionClassificationService s, CancellationToken ct) =>
                (await s.ClassifyAsync(id, r, ct)).ToHttpResult(o => o.Asked is { } asked ? TypedResults.Accepted($"/api/v1/approvals/{asked.Id}", asked) : TypedResults.NoContent()))
            .RequirePermission(SpecialtyCarePermissions.BloodBankReactionsInvestigate).WithValidation<ClassifyReactionRequest>();
        // A unit held after a reaction to another unit of its donation: only the blood bank lifts it, with a reason (at least 10
        // characters; audited at Critical). Closing the reaction as not related lifts it too.
        group.MapPost("/units/{id:guid}/release-hold", async (Guid id, BloodReasonRequest r, TransfusionService s, CancellationToken ct) =>
                (await s.ReleaseHoldAsync(id, r.Reason, ct)).ToNoContent())
            .RequirePermission(SpecialtyCarePermissions.BloodBankReactionsInvestigate).WithValidation<BloodReasonRequest>();
        group.MapPost("/reactions/{id:guid}/close", async (Guid id, CloseReactionRequest r, TransfusionService s, CancellationToken ct) =>
                (await s.CloseReactionAsync(id, r, ct)).ToNoContent())
            .RequirePermission(SpecialtyCarePermissions.BloodBankReactionsInvestigate).WithValidation<CloseReactionRequest>();
    }

    /// <summary>
    /// Requests, emergencies first. <c>oneOfficer</c>: those with a unit issued on one officer's checks where the facility has
    /// no second officer, open or closed, for the medical officer's review. As on the bed board, a restricted (VIP) patient
    /// whose chart the user may not open is not named (<see cref="WorkListPrivacy"/>); the UHID, the component and the blood
    /// group stay, so the blood is still issued.
    /// </summary>
    private static async Task<IResult> ListRequests(
        [AsParameters] PageQuery query, BloodRequestStatus? status, bool? openOnly, Guid? patientId, bool? oneOfficer, HospitalDbContext db,
        IFieldProtector protector, PatientAccessGuard guard, CancellationToken ct)
    {
        var page = query.ToRequest();
        var requests = db.Set<BloodRequest>().AsNoTracking();
        if (status is not null)
        {
            requests = requests.Where(r => r.Status == status);
        }
        else if (openOnly != false && oneOfficer != true)
        {
            requests = requests.Where(r => r.Status != BloodRequestStatus.Issued && r.Status != BloodRequestStatus.Cancelled && r.Status != BloodRequestStatus.Closed);
        }

        if (oneOfficer == true)
        {
            var reviewed = db.Set<BloodIssue>().Where(i => i.IssuedOnOwnChecks).Select(i => i.RequestId);
            requests = requests.Where(r => reviewed.Contains(r.Id));
        }

        if (patientId is not null)
        {
            requests = requests.Where(r => r.PatientId == patientId);
        }

        if (page.SearchTerm is { } term)
        {
            var matching = db.Set<Patient>().Search(term, protector).Select(p => p.Id);
            var number = term.ToUpperInvariant();
            requests = requests.Where(r => r.RequestNumber == number || matching.Contains(r.PatientId));
        }

        var result = await (
                from r in requests
                join p in db.Set<Patient>() on r.PatientId equals p.Id
                // Enums are stored as text, so rank urgency explicitly (emergency first) instead of sorting alphabetically.
                orderby r.Urgency == BloodRequestUrgency.Emergency ? 0 : r.Urgency == BloodRequestUrgency.Urgent ? 1 : 2, r.CreatedAt
                select new BloodRequestListItem(
                    r.Id, r.RequestNumber, r.PatientId, p.Uhid, p.FullName, r.ComponentType, r.UnitsRequested, r.UnitsReserved, r.UnitsIssued, r.Urgency,
                    r.Status, r.PatientBloodGroup, r.CreatedAt, r.RequiredBy)
                {
                    AwaitingSecondSample = r.SecondSampleRequired && r.RegroupedAt == null,
                })
            .ToPagedResultAsync(page, ct);
        var withheld = await guard.WithheldChartsAsync([.. result.Items.Select(r => r.PatientId).Distinct()], ct);
        return TypedResults.Ok(result.Map(r => r with { PatientName = WorkListPrivacy.Name(r.PatientName, WorkListPrivacy.Of(withheld, r.PatientId)) }));
    }

    private static async Task<IResult> GetRequest(
        Guid id, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, ISettingsService settings, TimeProvider time, CancellationToken ct)
    {
        var row = await (
                from x in db.Set<BloodRequest>().AsNoTracking()
                join p in db.Set<Patient>() on x.PatientId equals p.Id
                where x.Id == id
                select new { r = x, p.Uhid, p.FullName })
            .FirstOrDefaultAsync(ct);
        if (row is null)
        {
            return Error.NotFound(nameof(BloodRequest), id).ToProblem();
        }

        var access = await guard.EnsureCanOpenChartAsync(row.r.PatientId, ct);
        if (access.IsFailure)
        {
            return access.Error!.ToProblem();
        }

        await audit.PatientRecordAccessedAsync(row.r.PatientId, $"Viewed blood request {row.r.RequestNumber}", ct);
        var now = time.GetUtcNow();
        var crossMatches = await db.Set<CrossMatch>().AsNoTracking().Where(c => c.RequestId == id).OrderByDescending(c => c.PerformedAt).ToListAsync(ct);
        var issues = await db.Set<BloodIssue>().AsNoTracking().Where(i => i.RequestId == id).OrderBy(i => i.IssuedAt).ToListAsync(ct);
        var r = row.r;

        // A grouping resting on one sample is held while a sample grouped on another request of the patient disagrees with it,
        // recorded or not: the screen shows that sample as the disagreeing one, as the server refuses on it.
        var contrary = await PatientGroupings.ContraryAsync(db, r, ct);
        var disagreeing = r.DisagreeingSampleGroup is null ? contrary : null;
        return TypedResults.Ok(new BloodRequestDetail(
            r.Id, r.RequestNumber, r.PatientId, row.Uhid, row.FullName, r.AdmissionId, r.VisitId, r.OrderItemId, r.ComponentType, r.UnitsRequested,
            r.UnitsReserved, r.UnitsIssued, r.Urgency, r.Indication, r.RequiredBy, r.RequestedByName, r.HaemoglobinGdl, r.PlateletCount,
            r.PatientBloodGroup, r.GroupedAt, r.GroupedByUserId, r.GroupedByName, r.EarlierGroup, r.FirstSampleGroup, r.RegroupedAt, r.HeldGiven(contrary),
            r.EmergencyReleaseAuthorisedBy, r.EmergencyReleaseByUserId, r.EmergencyReleaseAt, r.EmergencyReleaseReason,
            await settings.SeparateVerifierAsync(r.FacilityId, ct), r.Status, r.CancelReason, crossMatches.Select(c => ToDto(c, now, r.CrossMatchDrawnAt)).ToList(),
            issues.Select(ToDto).ToList(), r.Version)
        {
            SampleDrawnAt = r.SampleDrawnAt,
            SampleDrawnBy = r.SampleDrawnBy,
            SampleReceivedAt = r.SampleReceivedAt,
            FirstSampleDrawnAt = r.FirstSampleDrawnAt,
            FirstSampleDrawnBy = r.FirstSampleDrawnBy,
            PreviousSampleDrawnAt = r.PreviousSampleDrawnAt,
            PreviousSampleDrawnBy = r.PreviousSampleDrawnBy,
            PreviousSampleReceivedAt = r.PreviousSampleReceivedAt,
            SampleReplacedAt = r.SampleReplacedAt,
            CrossMatchDrawnAt = r.CrossMatchDrawnAt,
            SecondSampleRequired = r.SecondSampleRequired,
            AwaitingSecondSample = r.AwaitingSecondSample,
            DisagreeingSampleGroup = disagreeing?.Group ?? r.DisagreeingSampleGroup,
            DisagreeingSampleAt = disagreeing is null ? r.DisagreeingSampleAt : null,
            DisagreeingSampleDrawnAt = disagreeing is null ? r.DisagreeingSampleDrawnAt : disagreeing.DrawnAt,
            DisagreeingSampleDrawnBy = disagreeing is null ? r.DisagreeingSampleDrawnBy : disagreeing.DrawnBy,
            DisagreeingSampleRequestNumber = disagreeing is null ? r.DisagreeingSampleRequestNumber : disagreeing.RequestNumber,
            SingleSampleOverrideBy = r.SingleSampleOverrideBy,
            SingleSampleOverrideByUserId = r.SingleSampleOverrideByUserId,
            SingleSampleOverrideAt = r.SingleSampleOverrideAt,
            SingleSampleOverrideReason = r.SingleSampleOverrideReason,
        });
    }

    /// <summary>Units the blood bank can offer: ABO/Rh compatible with the grouped patient, in date, first-expiry-first-out.</summary>
    private static async Task<IResult> CompatibleUnits(Guid id, HospitalDbContext db, TimeProvider time, CancellationToken ct)
    {
        var request = await db.Set<BloodRequest>().AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (request is null)
        {
            return Error.NotFound(nameof(BloodRequest), id).ToProblem();
        }

        if (!request.IsGrouped)
        {
            return Error.Rule("bloodbank.patient_not_grouped", "Group the patient's sample first.").ToProblem();
        }

        var contrary = await PatientGroupings.ContraryAsync(db, request, ct);
        if (request.HeldGiven(contrary))
        {
            return TransfusionService.GroupingHeldError(request, contrary).ToProblem();
        }

        var now = time.GetUtcNow();
        var candidates = await db.Set<BloodComponent>().AsNoTracking()
            .Where(c => c.ComponentType == request.ComponentType && c.ExpiresAt > now
                        && c.HoldReactionId == null
                        && (c.Status == BloodUnitStatus.Available || (c.Status == BloodUnitStatus.Reserved && c.ReservedForRequestId == id)))
            .OrderBy(c => c.ExpiresAt)
            .Take(500)
            .ToListAsync(ct);

        return TypedResults.Ok(candidates
            .Where(c => BloodCompatibility.IsCompatible(c.ComponentType, c.BloodGroup, request.PatientBloodGroup))
            .OrderByDescending(c => c.ReservedForRequestId == id)
            .ThenByDescending(c => c.BloodGroup == request.PatientBloodGroup)
            .ThenBy(c => c.ExpiresAt)
            .Take(50)
            .Select(c => new CompatibleUnitDto(c.Id, c.UnitNumber, c.BloodGroup, c.VolumeMl, c.ExpiresAt, c.ReservedForRequestId == id))
            .ToList());
    }

    /// <summary>
    /// Reactions, newest first. A patient whose chart the user may not open is not named when restricted (VIP), and what the
    /// reaction was in words (the signs, the vitals, the actions taken, the findings and a lowering's reason) is left out for
    /// either (<see cref="WorkListPrivacy"/>); its type, severity, imputability and state stay, so the investigation is followed.
    /// </summary>
    private static async Task<IResult> ListReactions(
        [AsParameters] PageQuery query, ReactionStatus? status, HospitalDbContext db, PatientAccessGuard guard, TimeProvider time, CancellationToken ct)
    {
        var page = query.ToRequest();
        var reactions = db.Set<TransfusionReaction>().AsNoTracking();
        if (status is not null)
        {
            reactions = reactions.Where(r => r.Status == status);
        }

        var result = await (
                from r in reactions
                join p in db.Set<Patient>() on r.PatientId equals p.Id
                orderby r.ReportedAt descending
                select new { r, p.Uhid, p.FullName })
            .ToPagedResultAsync(page, ct);
        var ids = result.Items.Select(x => x.r.Id).ToList();
        var now = time.GetUtcNow();
        var waiting = (await db.Set<ApprovalRequest>().AsNoTracking()
                .Where(a => a.Kind == ReactionClassificationService.LowerKind && a.SubjectType == nameof(TransfusionReaction) && ids.Contains(a.SubjectId)
                            && a.Status == ApprovalStatus.Pending && a.ExpiresAt > now)
                .Select(a => new { a.SubjectId, a.Id })
                .ToListAsync(ct))
            .GroupBy(a => a.SubjectId).ToDictionary(g => g.Key, g => (Guid?)g.First().Id);
        var withheld = await guard.WithheldChartsAsync([.. result.Items.Select(x => x.r.PatientId).Distinct()], ct);
        return TypedResults.Ok(result.Map(x =>
        {
            var why = WorkListPrivacy.Of(withheld, x.r.PatientId);
            var open = why is null;
            return new TransfusionReactionDto(
                x.r.Id, x.r.IssueId, x.r.RequestId, x.r.PatientId, x.Uhid, WorkListPrivacy.Name(x.FullName, why), x.r.UnitNumber, x.r.ReportedAt,
                x.r.ReportedByName, x.r.OnsetAt, open ? x.r.Symptoms : [], open ? x.r.Vitals : null, x.r.TransfusionStopped, x.r.VolumeTransfusedMl,
                open ? x.r.ActionsTaken : null, x.r.Severity, x.r.Type, x.r.Status, open ? x.r.InvestigationFindings : null, x.r.ReportedToHaemovigilance,
                x.r.ClosedAt, x.r.ClosedByName)
            {
                Imputability = x.r.Imputability,
                LoweredByName = x.r.LoweredByName,
                LowerRequestedByName = x.r.LowerRequestedByName,
                LowerReason = open ? x.r.LowerReason : null,
                LowerPendingApprovalId = waiting.GetValueOrDefault(x.r.Id),
                Version = x.r.Version,
            };
        }));
    }

    private static CrossMatchDto ToDto(CrossMatch c, DateTimeOffset now, DateTimeOffset? requestSampleDrawnAt = null) => new(
        c.Id, c.ComponentId, c.UnitNumber, c.Method, c.Result, c.PerformedAt, c.PerformedByUserId, c.PerformedByName, c.Remarks,
        c.IsValidCompatibleAt(now, requestSampleDrawnAt), c.ChargeStatus)
    {
        SampleDrawnAt = c.SampleDrawnAt,
        ValidUntil = c.ValidUntil(requestSampleDrawnAt),
    };

    private static BloodIssueDto ToDto(BloodIssue i) => new(
        i.Id, i.RequestId, i.ComponentId, i.UnitNumber, i.ComponentType, i.UnitBloodGroup, i.IsEmergencyRelease, i.IssuedAt, i.IssuedByName, i.IssuedToName,
        i.ReturnedAt, i.Restocked, i.ReturnNotes, i.ChargeStatus, i.ChargeError, i.IssuedOnOwnChecks);
}

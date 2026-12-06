using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory.Rules;
using HyFib.HealthCare360.Modules.Diagnostics.Features.UnmatchedResults;

namespace HyFib.HealthCare360.Modules.Diagnostics.Services;

/// <summary>
/// The lab's unmatched analyser results (INT-LAB, LIS-04): results an analyser sent that could not go on an open test,
/// kept by <see cref="InstrumentResultSink"/>. A lab user assigns one to the right sample's test, where it is recorded as
/// an entered result with the analyser's reading and waits for a person to verify it on its sample's own result sheet
/// (never auto-validated, nor verified in bulk, since a person chose where it goes: <see cref="AssignedResults"/>), or
/// discards it with a reason. Both are audited.
/// </summary>
internal sealed class UnmatchedResultService(
    HospitalDbContext db,
    ResultEvaluator evaluator,
    ResultCalculator calculator,
    LabWorkflow workflow,
    LabResultService results,
    CriticalValueNotifier critical,
    DiagnosticsLookups lookups,
    WorkListPrivacy privacy,
    DiagnosticsRealtime realtime,
    IAuditLogger audit,
    ICurrentUser currentUser,
    TimeProvider time)
{
    /// <summary>Stored on a result assigned by hand, and shown to whoever verifies it (<see cref="AssignedResults.AssignedReason"/>).</summary>
    internal const string AssignedReason = AssignedResults.AssignedReason;

    /// <summary>Stored as well on a patient mismatch assigned by hand (<see cref="AssignedResults.PatientMismatchReason"/>).</summary>
    internal const string PatientMismatchReason = AssignedResults.PatientMismatchReason;

    /// <summary>Stored as well on a mistyped tube number's result assigned by hand (<see cref="AssignedResults.MistypedTubeNumberReason"/>).</summary>
    internal const string MistypedTubeNumberReason = AssignedResults.MistypedTubeNumberReason;

    /// <summary>Why a result assigned by hand waits for a person (<see cref="AssignedResults.HeldReasons"/>).</summary>
    internal static IReadOnlyList<string> HeldReasons(UnmatchedLabResult unmatched) => AssignedResults.HeldReasons(unmatched);

    /// <summary>
    /// The facility's results waiting to be matched (or those assigned or discarded), newest first. A sample's patient whose
    /// chart the user may not open is shown as the bed board shows them (<see cref="WorkListPrivacy"/>). A patient mismatch's
    /// detail names the sample's patient: for a restricted one, their name and UHID are taken out of it, and what the
    /// analyser sent, whom it named among it, stays for the lab to judge the mismatch (<see cref="WithoutSamplePatient"/>).
    /// A restricted patient's reading goes too, as the critical call register leaves out its finding: the value, its unit and
    /// the analyser's flags read "Restricted record", and the barcode, test and channel stay so the result is still matched.
    /// The analyser's comment, free text the bench does not need, goes for either kind of record (Codex review of #431).
    /// </summary>
    public async Task<PagedResult<UnmatchedResultDto>> ListAsync(PageRequest page, UnmatchedResultStatus status, CancellationToken ct)
    {
        var rows = db.Set<UnmatchedLabResult>().AsNoTracking().Where(u => u.Status == status);
        if (page.SearchTerm is { } term)
        {
            var code = term.ToUpperInvariant();
            rows = rows.Where(u => u.SampleBarcode == term || u.InstrumentCode == code || u.ChannelCode == term);
        }

        var paged = await rows.OrderByDescending(u => u.ReceivedAt).ThenBy(u => u.ChannelCode).ToPagedResultAsync(page, ct);
        var patients = await lookups.PatientsAsync(paged.Items.Select(u => u.PatientId).OfType<Guid>().Distinct().ToList(), ct);
        var resultIds = paged.Items.Select(u => u.LabResultId).OfType<Guid>().Distinct().ToList();
        var tests = resultIds.Count == 0
            ? []
            : await db.Set<LabResult>().AsNoTracking().Where(r => resultIds.Contains(r.Id)).ToDictionaryAsync(r => r.Id, r => r.TestName, ct);
        var users = await lookups.UserNamesAsync(paged.Items.Select(u => u.ResolvedBy), ct);
        var withheld = await privacy.WithheldAsync(paged.Items.Select(u => u.PatientId), ct);
        await privacy.ListedAsync("lab.unmatched.searched", "the unmatched analyser results", page.SearchTerm, new { status }, page.Page,
            paged.TotalCount, paged.Items.Select(u => u.PatientId), ct);
        return paged.Map(u =>
        {
            var patient = u.PatientId is { } patientId ? patients.GetValueOrDefault(patientId) : null;
            var restricted = withheld.IsRestricted(u.PatientId);
            return new UnmatchedResultDto(
                u.Id, u.InstrumentCode, u.SampleBarcode, u.SampleId, u.PatientId, patient?.Uhid, withheld.Name(u.PatientId, patient?.FullName),
                u.LabResultId, u.LabResultId is { } resultId ? tests.GetValueOrDefault(resultId) : null, u.ChannelCode,
                restricted ? WorkListPrivacy.RestrictedText : u.Value, restricted ? null : u.InstrumentUnit, restricted ? null : u.InstrumentFlags,
                u.InstrumentStatus, withheld.Text(u.PatientId, u.InstrumentComment), u.ResultedAt, u.ReceivedAt, u.Reason,
                restricted ? WithoutSamplePatient(u) : u.Detail, u.Status, u.AssignedResultId, u.DiscardReason,
                u.ResolvedBy is { } by ? users.GetValueOrDefault(by) : null, u.ResolvedAt)
            {
                IsRestricted = restricted,
                IsConfidential = withheld.IsConfidential(u.PatientId),
            };
        });
    }

    /// <summary>
    /// The detail of a result kept for a restricted sample patient, as the list shows it to a user who may not open the
    /// record: a patient mismatch's without the sample's patient's name and UHID (<see cref="InstrumentResultSink.WithoutSamplePatient"/>),
    /// "Restricted record" for one not worded as a mismatch is, and any other reason's as it is: it names no patient.
    /// </summary>
    internal static string WithoutSamplePatient(UnmatchedLabResult unmatched) => unmatched.Reason == UnmatchedResultReason.PatientMismatch
        ? InstrumentResultSink.WithoutSamplePatient(unmatched.Detail) ?? WorkListPrivacy.RestrictedText
        : unmatched.Detail;

    /// <summary>The patient of the tube the analyser named, when it named one of the lab's tubes; null otherwise, or when there is no such result.</summary>
    public Task<Guid?> PatientOfAsync(Guid id, CancellationToken ct) =>
        db.Set<UnmatchedLabResult>().AsNoTracking().Where(u => u.Id == id).Select(u => u.PatientId).FirstOrDefaultAsync(ct);

    /// <summary>
    /// Puts the analyser's result on a test of a sample in the lab, through the result entry path: interpreted against
    /// the patient's interval, delta-checked, with the analyser's unit, flags and status, and left for a person to verify.
    /// A verified result is not replaced: a pathologist reopens it first.
    /// </summary>
    public async Task<Result> AssignAsync(Guid id, AssignUnmatchedResultRequest request, CancellationToken ct)
    {
        var unmatched = await db.Set<UnmatchedLabResult>().FirstOrDefaultAsync(u => u.Id == id, ct);
        if (unmatched is null)
        {
            return Error.NotFound(nameof(UnmatchedLabResult), id);
        }

        // Resolved already, or the analyser's withdrawal of a result: no value to put on a test.
        var assignable = unmatched.EnsureAssignable();
        if (assignable.IsFailure)
        {
            return assignable;
        }

        var target = await db.Set<LabResult>().FirstOrDefaultAsync(r => r.Id == request.ResultId, ct);
        if (target is null)
        {
            return Error.NotFound(nameof(LabResult), request.ResultId);
        }

        if (target.Status == LabResultStatus.Verified)
        {
            return Error.Rule("lab.result_verified",
                $"{target.TestName} is verified already. A pathologist reopens it first, if the analyser's result is to replace it.");
        }

        var context = await evaluator.LoadAsync([target], ct);
        var editable = context.EnsureEditable(target);
        if (editable.IsFailure)
        {
            return editable;
        }

        var reading = new AnalyserReading(unmatched.InstrumentUnit, unmatched.InstrumentFlags, unmatched.InstrumentStatus, unmatched.InstrumentComment)
        {
            Value = unmatched.Value,
        };
        var capture = context.Capture(target, unmatched.Value, remarks: null, organism: null, colonyCount: null, unmatched.InstrumentCode, reading);
        if (capture.IsFailure)
        {
            return Error.Rule("lab.unmatched_value_invalid", $"{unmatched.Value} cannot be the result of {target.TestName}: {capture.Error!.Message}");
        }

        var now = time.GetUtcNow();
        var assigned = unmatched.Assign(target.Id, currentUser.UserId, now);
        if (assigned.IsFailure)
        {
            return assigned;
        }

        // Entered at the time the analyser measured it, as a result straight from the analyser is (never in the future);
        // the assignment keeps its own time.
        var resultedAt = unmatched.ResultedAt is { } at && at <= now ? at : now;
        var recorded = target.Record(capture.Value, currentUser.UserId, resultedAt);
        if (recorded.IsFailure)
        {
            return recorded;
        }

        // Why a person chose the test goes beside the notice about the tube's number that the entry kept (DX-8): that doubt is
        // about the tube, and a value put on it by hand does not settle it.
        target.AddHeldReasons(HeldReasons(unmatched));
        var sample = context.Sample(target.SampleId)?.Barcode;
        audit.Add(new AuditEntry(AuditCategories.Clinical, "lab.unmatched.assigned",
            $"Put {unmatched.InstrumentCode}'s {unmatched.ChannelCode} result {unmatched.Value} on {target.TestName} of sample {sample}")
        {
            PatientId = target.PatientId,
            EntityType = nameof(UnmatchedLabResult),
            EntityId = unmatched.Id.ToString(),
            Severity = AuditSeverity.Warning,
            Details = new { unmatched.SampleBarcode, sample, resultId = target.Id, reason = unmatched.Reason.ToString() },
        });

        // What HC360 calculates from the value is calculated again (N7).
        var calculated = await calculator.CalculateAsync([target.SampleId], now, ct);
        await workflow.RefreshAsync([target.LabOrderId], now, ct);
        await db.SaveChangesAsync(ct);

        var criticals = calculated.Where(r => r.Status == LabResultStatus.Entered).Prepend(target).Where(r => r.IsCritical).Distinct().ToList();
        if (criticals.Count > 0)
        {
            await critical.AlertVerifiersAsync(await results.AlertsAsync(criticals, ct), ct);
        }

        await realtime.PublishAsync(target.FacilityId, "lab.results.entered", new { OrderIds = new[] { target.LabOrderId } }, ct);
        await realtime.PublishAsync(target.FacilityId, InstrumentResultSink.UnmatchedEvent, new { unmatched.Id }, ct);
        return Result.Success();
    }

    /// <summary>Sets the result aside with the reason (a duplicate, a control run, a sample rerun on its own tube).</summary>
    public async Task<Result> DiscardAsync(Guid id, string reason, CancellationToken ct)
    {
        var unmatched = await db.Set<UnmatchedLabResult>().FirstOrDefaultAsync(u => u.Id == id, ct);
        if (unmatched is null)
        {
            return Error.NotFound(nameof(UnmatchedLabResult), id);
        }

        var discarded = unmatched.Discard(reason, currentUser.UserId, time.GetUtcNow());
        if (discarded.IsFailure)
        {
            return discarded;
        }

        audit.Add(new AuditEntry(AuditCategories.Clinical, "lab.unmatched.discarded",
            $"Discarded {unmatched.InstrumentCode}'s {unmatched.ChannelCode} result {unmatched.Value}"
            + (unmatched.SampleBarcode is { } barcode ? $" for sample {barcode}" : string.Empty) + $": {unmatched.DiscardReason}")
        {
            PatientId = unmatched.PatientId,
            EntityType = nameof(UnmatchedLabResult),
            EntityId = unmatched.Id.ToString(),
            Severity = AuditSeverity.Warning,
            Details = new { unmatched.SampleBarcode, reason = unmatched.Reason.ToString(), discardReason = unmatched.DiscardReason },
        });
        await db.SaveChangesAsync(ct);
        await realtime.PublishAsync(unmatched.FacilityId, InstrumentResultSink.UnmatchedEvent, new { unmatched.Id }, ct);
        return Result.Success();
    }
}

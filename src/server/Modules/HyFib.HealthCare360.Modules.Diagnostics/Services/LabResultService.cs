using HyFib.HealthCare360.Modules.Diagnostics.Domain;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory.Rules;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabResults;
using HyFib.HealthCare360.Platform.Settings;

namespace HyFib.HealthCare360.Modules.Diagnostics.Services;

/// <summary>
/// Result entry and pathologist verification (LIS-02, LIS-04, LIS-05, LIS-06). Values are interpreted against the
/// patient's reference interval and delta-checked at entry. Verification is refused while QC is failing for the assay
/// (unless overridden with an audited reason; where the lab asks for a second pathologist, that override covers only the
/// results verified with it). A critical value cannot be verified until the call to the clinician is
/// documented with read-back, for that value: a value phoned and then changed is phoned again, even when it is no
/// longer critical (<see cref="CriticalCalls"/>). Verification sends the critical SMS in the same transaction and in-app
/// alerts after commit. It signs off each result as the verifier saw it, by the version its screen showed, checked again as
/// it saves (L5); the results of one sample, as its result sheet shows them; and a bulk verification, the only one across
/// samples, signs off normal results only (<see cref="BulkVerification"/>). Otherwise nothing is verified.
/// </summary>
internal sealed class LabResultService(
    HospitalDbContext db,
    ResultEvaluator evaluator,
    ResultCalculator calculator,
    LabWorkflow workflow,
    QualityControlService qc,
    CriticalValueNotifier critical,
    LabReportService reports,
    DiagnosticsLookups lookups,
    DiagnosticsRealtime realtime,
    AnalyserOrders analyserOrders,
    IAuditLogger audit,
    ICurrentUser currentUser,
    ISettingsService settings,
    TimeProvider time)
{
    /// <summary>
    /// Facility setting: a second person verifies what one entered (true), or the pathologist who entered a result may
    /// verify it too (false, the default, for a lab with one pathologist).
    /// </summary>
    public const string SeparateVerifierSetting = "lab.separateVerifier";

    /// <summary>The patients whose results these are: whose records a user entering, verifying or reopening them must be able to open.</summary>
    public async Task<IReadOnlyList<Guid>> PatientsOfAsync(IEnumerable<Guid> resultIds, CancellationToken ct)
    {
        var ids = resultIds.Distinct().ToList();
        return ids.Count == 0
            ? []
            : await db.Set<LabResult>().AsNoTracking().Where(r => ids.Contains(r.Id)).Select(r => r.PatientId).Distinct().ToListAsync(ct);
    }

    public async Task<Result<ResultSheet>> SheetAsync(Guid sampleId, CancellationToken ct)
    {
        var tube = await db.Set<LabSample>().AsNoTracking().FirstOrDefaultAsync(s => s.Id == sampleId, ct);
        if (tube is null)
        {
            return Error.NotFound(nameof(LabSample), sampleId);
        }

        var results = await db.Set<LabResult>().AsNoTracking().Include(r => r.Susceptibilities).Where(r => r.SampleId == sampleId).ToListAsync(ct);
        var order = await db.Set<LabOrder>().AsNoTracking().Where(o => o.Id == tube.LabOrderId)
            .Select(o => new { o.AccessionNumber, o.ClinicalNotes }).FirstAsync(ct);
        var patient = await lookups.PatientAsync(tube.PatientId, ct);
        var context = await evaluator.LoadAsync(results, ct);
        var lines = await LinesAsync(results, context, ct);

        return new ResultSheet(
            tube.Id, tube.Barcode, tube.Status, tube.LabOrderId, order.AccessionNumber, tube.PatientId, patient?.Uhid ?? string.Empty,
            patient?.FullName ?? string.Empty, patient?.AgeSex(DiagnosticsTime.Today(time)) ?? string.Empty, order.ClinicalNotes, lines);
    }

    /// <summary>
    /// Bulk entry (a whole tube, or a batch from the worklist). All-or-nothing, with per-line error messages. The results
    /// HC360 calculates from those entered (N7) are calculated again on the same tubes, and come back with them.
    /// </summary>
    public async Task<Result<IReadOnlyList<ResultSheetLine>>> EnterAsync(EnterResultsRequest request, CancellationToken ct)
    {
        var ids = request.Entries.Select(e => e.ResultId).Distinct().ToList();
        var results = await db.Set<LabResult>().Include(r => r.Susceptibilities).Where(r => ids.Contains(r.Id)).ToListAsync(ct);
        if (results.Count != ids.Count)
        {
            return Error.NotFound(nameof(LabResult), string.Join(", ", ids.Except(results.Select(r => r.Id))));
        }

        var context = await evaluator.LoadAsync(results, ct);
        var now = time.GetUtcNow();
        var errors = new Dictionary<string, string[]>();
        for (var i = 0; i < request.Entries.Count; i++)
        {
            var entry = request.Entries[i];
            var result = results.First(r => r.Id == entry.ResultId);
            var error = context.EnsureEditable(result).Error
                        ?? Record(result, context, entry, now);
            if (error is not null)
            {
                errors[$"entries[{i}].value"] = [error.Message];
            }
        }

        if (errors.Count > 0)
        {
            return Error.Validation("lab.results_invalid", "Some results could not be saved. Correct the highlighted values.", errors);
        }

        var calculated = await calculator.CalculateAsync(results.Select(r => r.SampleId), now, ct);
        var changed = results.Concat(calculated.Where(c => !results.Contains(c))).ToList();
        await workflow.RefreshAsync(changed.Select(r => r.LabOrderId).ToList(), now, ct);
        await db.SaveChangesAsync(ct);

        var criticals = changed.Where(r => r.IsCritical && r.Status == LabResultStatus.Entered).ToList();
        if (criticals.Count > 0)
        {
            await critical.AlertVerifiersAsync(await AlertsAsync(criticals, ct), ct);
        }

        foreach (var facility in changed.GroupBy(r => r.FacilityId))
        {
            await realtime.PublishAsync(facility.Key, "lab.results.entered", new { OrderIds = facility.Select(r => r.LabOrderId).Distinct().ToList() }, ct);
        }

        var shown = calculated.Count == 0 ? context : await evaluator.LoadAsync(changed, ct);
        return Result<IReadOnlyList<ResultSheetLine>>.Ok(await LinesAsync(changed, shown, ct));
    }

    public async Task<Result<VerificationOutcome>> VerifyAsync(VerifyResultsRequest request, CancellationToken ct)
    {
        var ids = request.Results.Select(r => r.ResultId).Distinct().ToList();
        var results = await db.Set<LabResult>().Where(r => ids.Contains(r.Id)).ToListAsync(ct);
        if (results.Count != ids.Count)
        {
            return Error.NotFound(nameof(LabResult), string.Join(", ", ids.Except(results.Select(r => r.Id))));
        }

        // L5: a verification signs off the results of one sample, as its result sheet shows them. Only a bulk verification
        // (the worklist's "Verify normal results"), which verifies normal results only, names results of several tubes.
        if (!request.Bulk && results.Select(r => r.SampleId).Distinct().Count() > 1)
        {
            return OneSampleOnly(results, await TubeNumbersAsync(results, ct));
        }

        // L5: each result is signed off as the verifier saw it. One changed since the screen showed it (entered again by hand
        // or by an analyser, corrected, withdrawn or reopened) is not verified, nor is anything else in the request: the
        // verifier opens the results again and looks. The save checks the version once more (the row's concurrency token),
        // so a change made while this request runs is refused the same way.
        var changed = ChangedSinceShown(results, request.Results);
        if (changed.Count > 0)
        {
            return ResultChanged(changed, await TubeNumbersAsync(changed, ct));
        }

        var missing = results.Where(r => r.Status == LabResultStatus.Pending).Select(r => r.TestName).ToList();
        if (missing.Count > 0)
        {
            return Error.Rule("lab.result_missing", $"Enter values before verifying: {string.Join(", ", missing)}.");
        }

        var toVerify = results.Where(r => r.Status == LabResultStatus.Entered).ToList();
        var now = time.GetUtcNow();
        var outcome = new VerificationOutcome(0, 0, 0, []);
        if (toVerify.Count == 0 && !request.Release)
        {
            return outcome;
        }

        var noticedTubes = await NoticedTubesAsync(toVerify.Select(r => r.SampleId), ct);

        // The calls documented for the results (LIS-05): a value phoned and changed since is phoned again before it is verified.
        var calls = await CallsAsync(toVerify.Select(r => r.Id).ToList(), ct);

        // A bulk verification (the worklist's "Verify normal results") verifies normal results only, whatever the client sent
        // (L5): when it names any other, nothing is verified, and the refusal says which and why. Those are verified on their
        // sample's own result sheet, with the critical call, QC override and tube-number notice asked for there.
        if (request.Bulk)
        {
            var fromAssigned = await CalculatedFromAssignedAsync(toVerify, ct);
            var notNormal = toVerify
                .Select(r => (Result: r, Reasons: BulkVerification.WhyNotNormal(
                    r, HasTubeNumberNotice(r, noticedTubes), calls[r.Id], calculatedFromAssigned: fromAssigned.Contains(r.Id))))
                .Where(r => r.Reasons.Count > 0)
                .ToList();
            if (notNormal.Count > 0)
            {
                var tubes = await TubeNumbersAsync(notNormal.Select(n => n.Result), ct);
                var refused = Error.Rule(
                    "lab.bulk_not_normal",
                    "Only normal results are verified in bulk, so nothing was verified. Open each sample's results to verify these: " +
                    $"{string.Join(", ", notNormal.Select(n => $"{n.Result.TestName} {n.Result.Describe()}{OnTube(n.Result, tubes)} ({string.Join("; ", n.Reasons)})"))}.");
                return refused with
                {
                    Data = new
                    {
                        results = notNormal.Select(n => new { n.Result.Id, n.Result.TestName, value = n.Result.Describe(), n.Result.SampleId, n.Reasons }).ToList(),
                    },
                };
            }
        }

        // A result waiting on a tube whose number may have been mistyped is verified on its own sheet, where the notice shows,
        // and only when the sheet says it showed it for that result (a bulk verification does not). The doubt is about the
        // tube: every result waiting on it needs it, the ones HC360 calculates from the analyser's among them.
        var noticed = toVerify.Where(r => HasTubeNumberNotice(r, noticedTubes)).ToList();
        var acknowledged = request.AcknowledgedTubeNumberNoticeIds?.ToHashSet() ?? [];
        var unacknowledged = noticed.Where(r => !acknowledged.Contains(r.Id)).ToList();
        if (unacknowledged.Count > 0)
        {
            return Error.Rule(
                "lab.tube_number_notice",
                $"{string.Join(", ", unacknowledged.Select(r => r.TestName).Distinct(StringComparer.Ordinal))} is on a tube whose number may have been mistyped (an analyser result came for it). " +
                "Open the sample's result sheet, check the patient's name on the analyser against the tube's label, and verify it there.");
        }

        var context = await evaluator.LoadAsync(toVerify, ct);
        foreach (var result in toVerify)
        {
            var editable = context.EnsureEditable(result);
            if (editable.IsFailure)
            {
                return editable.Error!;
            }
        }

        // Maker-checker where the facility asks for it (R-6): whoever entered a value does not also verify it.
        foreach (var facility in toVerify.GroupBy(r => r.FacilityId))
        {
            var own = facility.Where(r => r.EnteredBy is not null && r.EnteredBy == currentUser.UserId).ToList();
            if (own.Count > 0 && await settings.GetAsync<bool?>(SeparateVerifierSetting, facility.Key, ct) == true)
            {
                return Error.Rule("lab.verify_own_result",
                    $"You entered {string.Join(", ", own.Select(r => r.TestName))}, so another pathologist must verify it.");
            }
        }

        // QC lockout (LIS-06): refuse, or record an audited override when a reason is given.
        var overrides = 0;
        foreach (var facility in toVerify.GroupBy(r => r.FacilityId))
        {
            var lockouts = await qc.LockoutsAsync(facility.Key, facility.Select(r => r.LabTestId).Distinct().ToList(), ct);
            if (lockouts.Count == 0)
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(request.QcOverrideReason))
            {
                var qcFailed = Error.Rule(
                    "lab.qc_lockout",
                    $"Today's QC failed for {string.Join(", ", lockouts.Select(l => l.TestName))}. Resolve QC, or verify with an override reason.");
                return qcFailed with { Data = new { lockouts } };
            }

            // Where the lab asks for a second pathologist, the override covers the locked results verified now and no
            // other: the next result of the assay is locked again (an override for the day is asked for on the QC screen
            // and approved by another pathologist).
            var lockedIds = lockouts.Select(l => l.LabTestId).ToHashSet();
            var covered = await qc.SeparateVerifierAsync(facility.Key, ct)
                ? facility.Where(r => lockedIds.Contains(r.LabTestId)).Select(r => r.Id).ToList()
                : null;
            overrides += await qc.RecordOverridesAsync(lockouts, request.QcOverrideReason, ct, covered);
        }

        // Critical values (LIS-05): a documented call with read-back is mandatory before verification, for the value as it
        // is now. A call made for another value (entered again, rerun or reopened since) counts for none of it: the value is
        // phoned again, and one no longer critical too, so the ward hears that the value it acted on was wrong.
        var criticalResults = toVerify.Where(r => r.IsCritical).ToList();
        var needCall = toVerify.Where(r => CriticalCalls.NeedsCall(r, calls[r.Id].ToList())).ToList();
        if (needCall.Count > 0)
        {
            if (request.CriticalCall is null)
            {
                var callRequired = Error.Rule("lab.critical_call_required", CallRequired(needCall, calls));
                return callRequired with
                {
                    Data = new
                    {
                        results = needCall.Select(r => new { r.Id, r.TestName, value = r.Describe(), r.Flag, told = CriticalCalls.Last(calls[r.Id])?.Finding }).ToList(),
                    },
                };
            }

            foreach (var result in needCall)
            {
                var log = CriticalCallLog.Record(
                    new CriticalFindingRef(DiagnosticKind.Laboratory, result.FacilityId, result.PatientId, CallFinding(result, calls[result.Id]), LabResultId: result.Id),
                    request.CriticalCall,
                    currentUser.UserId,
                    now);
                if (log.IsFailure)
                {
                    return log.Error!;
                }

                db.Add(log.Value);
            }
        }

        foreach (var result in toVerify)
        {
            result.Verify(currentUser.UserId, now, automatic: false);
        }

        foreach (var result in noticed)
        {
            audit.Add(new AuditEntry(
                AuditCategories.Clinical, "lab.result.tube_number_notice_verified",
                $"Verified {result.TestName} ({result.Describe()}) after the notice that its tube's number may have been mistyped")
            {
                PatientId = result.PatientId,
                EntityType = nameof(LabResult),
                EntityId = result.Id.ToString(),
                Severity = AuditSeverity.Warning,
            });
        }

        var orderIds = results.Select(r => r.LabOrderId).Distinct().ToList();
        await workflow.RefreshAsync(orderIds, now, ct);

        var alerts = await AlertsAsync(criticalResults, ct);
        await critical.QueueDoctorSmsAsync(alerts, ct);

        var released = request.Release ? await reports.ReleaseForOrdersAsync(orderIds, ct) : [];
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // A row changed while this request ran, between reading it above and this save (L5): nothing was saved. When a
            // result it names moved on (entered again at that moment, by hand or by an analyser), it is refused as one changed
            // before the request; the results are read again to name the ones that moved. Nothing of this request is kept.
            db.ChangeTracker.Clear();
            var asTheyAre = await db.Set<LabResult>().AsNoTracking().Where(r => ids.Contains(r.Id)).ToListAsync(ct);
            return ChangedOnSave(asTheyAre, request.Results, await TubeNumbersAsync(asTheyAre, ct));
        }

        await critical.NotifyVerifiedAsync(alerts, ct);
        foreach (var facility in results.GroupBy(r => r.FacilityId))
        {
            await realtime.PublishAsync(facility.Key, "lab.results.verified", new { OrderIds = facility.Select(r => r.LabOrderId).Distinct().ToList() }, ct);
        }

        if (released.Count > 0)
        {
            await reports.AnnounceReleasedAsync(released, ct);
        }

        return new VerificationOutcome(toVerify.Count, needCall.Count, overrides, released.SelectMany(r => r.ReleasedItemIds).ToList());
    }

    /// <summary>Sends a verified, unreleased result back for correction or a rerun (audited).</summary>
    public async Task<Result> ReopenAsync(Guid resultId, string reason, CancellationToken ct)
    {
        var result = await db.Set<LabResult>().FirstOrDefaultAsync(r => r.Id == resultId, ct);
        if (result is null)
        {
            return Error.NotFound(nameof(LabResult), resultId);
        }

        var item = await db.Set<LabOrderItem>().FirstAsync(i => i.Id == result.LabOrderItemId, ct);
        if (item.Status == LabOrderItemStatus.Released)
        {
            return Error.Rule("lab.result_released", $"{result.TestName} is released; amend the report to correct it.");
        }

        var reopened = result.Reopen();
        if (reopened.IsFailure)
        {
            return reopened;
        }

        audit.Add(new AuditEntry(AuditCategories.Clinical, "lab.result.reopened", $"Reopened {result.TestName} ({result.Describe()}): {reason.Trim()}")
        {
            PatientId = result.PatientId,
            EntityType = nameof(LabResult),
            EntityId = result.Id.ToString(),
            Severity = AuditSeverity.Warning,
        });

        var now = time.GetUtcNow();
        await workflow.RefreshAsync([result.LabOrderId], now, ct);

        // Bidirectional analysers that run the test are asked to run it again.
        await analyserOrders.ResultReopenedAsync(result, ct);
        await db.SaveChangesAsync(ct);
        await realtime.PublishAsync(result.FacilityId, "lab.results.reopened", new { result.LabOrderId, ResultId = result.Id }, ct);
        return Result.Success();
    }

    /// <summary>
    /// Documents an (additional) call for a critical result, for example a second attempt or a call to the ward; or the call
    /// that corrects a value phoned before and changed since, critical or not.
    /// </summary>
    public async Task<Result<Guid>> RecordCriticalCallAsync(Guid resultId, CriticalCallDetails call, CancellationToken ct)
    {
        var result = await db.Set<LabResult>().AsNoTracking().FirstOrDefaultAsync(r => r.Id == resultId, ct);
        if (result is null)
        {
            return Error.NotFound(nameof(LabResult), resultId);
        }

        var calls = (await CallsAsync([result.Id], ct))[result.Id].ToList();
        if (!result.IsCritical && !CriticalCalls.NeedsCall(result, calls))
        {
            return Error.Rule("lab.not_critical", $"{result.TestName} is not flagged critical.");
        }

        var log = CriticalCallLog.Record(
            new CriticalFindingRef(DiagnosticKind.Laboratory, result.FacilityId, result.PatientId, CallFinding(result, calls), LabResultId: result.Id),
            call,
            currentUser.UserId,
            time.GetUtcNow());
        if (log.IsFailure)
        {
            return log.Error!;
        }

        db.Add(log.Value);
        await db.SaveChangesAsync(ct);
        return log.Value.Id;
    }

    /// <summary>
    /// "Critical values need a documented call before verification: Potassium 7.2 mmol/L." and, for a value phoned before
    /// and changed since, "The doctor was told another value: Potassium 2.7 mmol/L (told: Potassium 7.2 mmol/L
    /// (CriticalHigh)). Document the call that corrects it."
    /// </summary>
    private static string CallRequired(IReadOnlyCollection<LabResult> needCall, ILookup<Guid, CriticalCallMade> calls)
    {
        var parts = new List<string>();
        var uncalled = needCall.Where(r => !calls[r.Id].Any()).ToList();
        if (uncalled.Count > 0)
        {
            parts.Add($"Critical values need a documented call before verification: {string.Join(", ", uncalled.Select(r => $"{r.TestName} {r.Describe()}"))}.");
        }

        var changed = needCall.Where(r => calls[r.Id].Any()).ToList();
        if (changed.Count > 0)
        {
            parts.Add($"The doctor was told another value: {string.Join(", ", changed.Select(r => $"{r.TestName} {r.Describe()} (told: {CriticalCalls.Last(calls[r.Id])!.Finding})"))}. " +
                      "Document the call that corrects it before verification.");
        }

        return string.Join(" ", parts);
    }

    /// <summary>What a new call about <paramref name="result"/> records: its value, and what it corrects when another value was told.</summary>
    private static string CallFinding(LabResult result, IEnumerable<CriticalCallMade> calls) =>
        CriticalCalls.Last(calls) is { } told && !CriticalCalls.IsFor(told, result) ? CriticalCalls.Correcting(result, told) : CriticalCalls.Finding(result);

    /// <summary>The calls documented for each of the results, as the critical call register keeps them.</summary>
    private async Task<ILookup<Guid, CriticalCallMade>> CallsAsync(IReadOnlyCollection<Guid> resultIds, CancellationToken ct) =>
        resultIds.Count == 0
            ? Array.Empty<CriticalCallMade>().ToLookup(_ => Guid.Empty)
            : (await db.Set<CriticalCallLog>().AsNoTracking()
                .Where(c => c.LabResultId != null && resultIds.Contains(c.LabResultId.Value))
                .Select(c => new { ResultId = c.LabResultId!.Value, c.Finding, c.InformedAt, c.CreatedAt })
                .ToListAsync(ct))
            .ToLookup(c => c.ResultId, c => new CriticalCallMade(c.Finding, c.InformedAt, c.CreatedAt));

    internal async Task<IReadOnlyList<CriticalAlert>> AlertsAsync(IReadOnlyCollection<LabResult> results, CancellationToken ct)
    {
        if (results.Count == 0)
        {
            return [];
        }

        var orderIds = results.Select(r => r.LabOrderId).Distinct().ToList();
        var doctors = await db.Set<LabOrder>().AsNoTracking()
            .Where(o => orderIds.Contains(o.Id))
            .ToDictionaryAsync(o => o.Id, o => o.OrderingPractitionerId, ct);
        return results.Select(r => new CriticalAlert(
            DiagnosticKind.Laboratory, r.FacilityId, r.PatientId, doctors.GetValueOrDefault(r.LabOrderId), r.TestName,
            $"{r.Describe()} ({r.Flag})", $"/lab/orders/{r.LabOrderId}")).ToList();
    }

    private Error? Record(LabResult result, ResultEvaluationContext context, ResultEntry entry, DateTimeOffset now)
    {
        var capture = context.Capture(result, entry.Value, entry.Remarks, entry.Organism, entry.ColonyCount, instrumentCode: null);
        if (capture.IsFailure)
        {
            return capture.Error;
        }

        var recorded = result.Record(capture.Value, currentUser.UserId, now);
        if (recorded.IsFailure)
        {
            return recorded.Error;
        }

        if (result.ResultType == LabResultType.Culture && entry.Susceptibilities is { } susceptibilities)
        {
            ReplaceSusceptibilities(result, susceptibilities);
        }

        return null;
    }

    /// <summary>The antibiogram is replaced as a whole; earlier rows are soft-deleted so the audit trail keeps them.</summary>
    private void ReplaceSusceptibilities(LabResult result, IReadOnlyList<SusceptibilityDto> susceptibilities)
    {
        foreach (var old in result.Susceptibilities.ToList())
        {
            db.Remove(old);
            result.Susceptibilities.Remove(old);
        }

        var order = 0;
        foreach (var s in susceptibilities)
        {
            result.Susceptibilities.Add(new LabSusceptibility
            {
                LabResultId = result.Id,
                Antibiotic = s.Antibiotic.Trim(),
                Interpretation = s.Interpretation,
                Mic = string.IsNullOrWhiteSpace(s.Mic) ? null : s.Mic.Trim(),
                DisplayOrder = ++order,
            });
        }
    }

    /// <summary>
    /// The tubes among <paramref name="sampleIds"/> on which some result carries a tube-number notice (an analyser's result
    /// came for a tube whose number may have been mistyped), whatever its status: read from the database, so a line the
    /// caller holds on its own still knows of the notice on its tube.
    /// </summary>
    private async Task<HashSet<Guid>> NoticedTubesAsync(IEnumerable<Guid?> sampleIds, CancellationToken ct)
    {
        var ids = sampleIds.OfType<Guid>().Distinct().Select(id => (Guid?)id).ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        var held = await db.Set<LabResult>().AsNoTracking()
            .Where(r => ids.Contains(r.SampleId))
            .Select(r => new { r.SampleId, r.HeldReasons })
            .ToListAsync(ct);
        return held.Where(r => r.HeldReasons.Any(AutoValidationPolicy.IsTubeNumberNotice)).Select(r => r.SampleId!.Value).ToHashSet();
    }

    /// <summary>
    /// True when <paramref name="result"/> needs the tube-number acknowledgement: it carries the notice itself, or it waits
    /// (is Entered) on a tube where a result does (<paramref name="noticedTubes"/>), as a value HC360 calculates from the
    /// analyser's does.
    /// </summary>
    internal static bool HasTubeNumberNotice(LabResult result, IReadOnlySet<Guid> noticedTubes) =>
        result.CarriesTubeNumberNotice || (result.Status == LabResultStatus.Entered && result.SampleId is { } tube && noticedTubes.Contains(tube));

    /// <summary>
    /// The results among <paramref name="results"/> that HC360 calculated, waiting for a person, from a result a lab user
    /// put on its test by hand from the unmatched results (<see cref="AssignedResults.CalculatedFromAssigned"/>): read from
    /// the database, so a line the caller holds on its own still knows of the inputs on its order and tube.
    /// </summary>
    private async Task<HashSet<Guid>> CalculatedFromAssignedAsync(IReadOnlyCollection<LabResult> results, CancellationToken ct)
    {
        var calculated = results.Where(r => r.Status == LabResultStatus.Entered && r.SampleId is not null && CalculatedResults.IsCalculated(r)).ToList();
        var tubes = calculated.Select(r => r.SampleId).Distinct().ToList();
        if (tubes.Count == 0)
        {
            return [];
        }

        var onTubes = await db.Set<LabResult>().AsNoTracking()
            .Where(r => tubes.Contains(r.SampleId))
            .Select(r => new { r.LabOrderId, r.SampleId, r.TestCode, r.HeldReasons })
            .ToListAsync(ct);
        var assigned = onTubes.Where(r => AssignedResults.AssignedByHand(r.HeldReasons)).Select(r => (r.LabOrderId, r.SampleId, r.TestCode)).ToList();
        return calculated.Where(r => AssignedResults.CalculatedFromAssigned(r, assigned)).Select(r => r.Id).ToHashSet();
    }

    /// <summary>
    /// The results among <paramref name="results"/> that changed since the verifier saw them (L5): still to verify, and a
    /// version <paramref name="shown"/> names for one is not the version it has now (or none is named). The version is the
    /// row's concurrency token, which moves on with every change to the result. A verified result is not signed off again,
    /// whatever version is named for it.
    /// </summary>
    internal static IReadOnlyList<LabResult> ChangedSinceShown(IEnumerable<LabResult> results, IReadOnlyCollection<VerifiedResult> shown)
    {
        var versions = shown.ToLookup(s => s.ResultId, s => s.Version);
        return results
            .Where(r => r.Status != LabResultStatus.Verified && (!versions.Contains(r.Id) || versions[r.Id].Any(version => version != r.Version)))
            .ToList();
    }

    /// <summary>
    /// The refusal of a verification naming results that changed since the verifier saw them (409 <c>lab.result_changed</c>):
    /// "Potassium on tube 1000012342 changed since the results were opened, so nothing was verified. ...", with the results
    /// in its data (id, testName, sampleId), for the screen to take them out of the selection.
    /// </summary>
    internal static Error ResultChanged(IReadOnlyCollection<LabResult> changed, IReadOnlyDictionary<Guid, string> tubes) =>
        Error.Conflict(
            "lab.result_changed",
            $"{string.Join(", ", changed.Select(r => r.TestName + OnTube(r, tubes)))} changed since the results were opened, so nothing was verified. " +
            "Open the results again and look at them as they are now before verifying.",
            new { results = changed.Select(r => new { r.Id, r.TestName, r.SampleId }).ToList() });

    /// <summary>
    /// The answer to a verification whose save found a row changed since it was read, read again as it is now
    /// (<paramref name="now"/>): when a result it names and still to verify moved on from the version the verifier saw, it
    /// is refused as one changed before the request was made (<see cref="ResultChanged"/>, naming those); otherwise another
    /// row changed at the same moment (the accession or its report, saved by another verification or entry on it, or a
    /// result verified meanwhile), and it is refused as any such save is (409 <c>concurrency</c>).
    /// </summary>
    internal static Error ChangedOnSave(IReadOnlyCollection<LabResult> now, IReadOnlyCollection<VerifiedResult> shown, IReadOnlyDictionary<Guid, string> tubes)
    {
        var moved = ChangedSinceShown(now, shown);
        return moved.Count > 0 ? ResultChanged(moved, tubes) : Error.ConcurrencyConflict;
    }

    /// <summary>
    /// The refusal of a verification, other than a bulk one, that names results of several samples (422
    /// <c>lab.verify_one_sample</c>): a pathologist verifies a sample's results on its own result sheet, and only the
    /// worklist's bulk verification, of normal results, crosses tubes.
    /// </summary>
    internal static Error OneSampleOnly(IReadOnlyCollection<LabResult> results, IReadOnlyDictionary<Guid, string> tubes)
    {
        var samples = results.Select(r => r.SampleId).Distinct().ToList();
        var barcodes = samples.OfType<Guid>().Select(id => tubes.GetValueOrDefault(id)).OfType<string>().Order(StringComparer.Ordinal);
        return Error.Rule(
            "lab.verify_one_sample",
            $"A verification signs off the results of one sample, as its result sheet shows them, so nothing was verified: these are on {samples.Count} tubes " +
            $"({string.Join(", ", barcodes)}). Verify each sample on its own result sheet, or verify their normal results together with " +
            "\"Verify normal results\" on the worklist.");
    }

    /// <summary>The numbers of the tubes the results are on, to name them in a refusal of a verification across tubes.</summary>
    private async Task<IReadOnlyDictionary<Guid, string>> TubeNumbersAsync(IEnumerable<LabResult> results, CancellationToken ct)
    {
        var ids = results.Select(r => r.SampleId).OfType<Guid>().Distinct().ToList();
        return ids.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.Set<LabSample>().AsNoTracking().Where(s => ids.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Barcode, ct);
    }

    /// <summary>" on tube 1000012342", or nothing for a result on no tube known.</summary>
    private static string OnTube(LabResult result, IReadOnlyDictionary<Guid, string> tubes) =>
        result.SampleId is { } id && tubes.TryGetValue(id, out var barcode) ? $" on tube {barcode}" : string.Empty;

    private async Task<IReadOnlyList<ResultSheetLine>> LinesAsync(IReadOnlyCollection<LabResult> results, ResultEvaluationContext context, CancellationToken ct)
    {
        var ids = results.Select(r => r.Id).ToList();
        var itemIds = results.Select(r => r.LabOrderItemId).Distinct().ToList();

        // Called for the value it has now: a call made for another value does not count (CriticalCalls).
        var calls = await CallsAsync(ids, ct);
        var called = results.Where(r => CriticalCalls.Last(calls[r.Id]) is { } last && CriticalCalls.IsFor(last, r)).Select(r => r.Id).ToHashSet();
        var itemNames = await db.Set<LabOrderItem>().AsNoTracking()
            .Where(i => itemIds.Contains(i.Id))
            .ToDictionaryAsync(i => i.Id, i => i.TestName, ct);
        var noticedTubes = await NoticedTubesAsync(results.Select(r => r.SampleId), ct);
        var fromAssigned = await CalculatedFromAssignedAsync(results, ct);

        return results
            .OrderBy(r => itemNames.GetValueOrDefault(r.LabOrderItemId))
            .ThenBy(r => r.DisplayOrder)
            .Select(r =>
            {
                var test = context.Test(r.LabTestId);
                var previous = context.PreviousFor(r);
                return new ResultSheetLine(
                    r.Id, r.LabOrderItemId, itemNames.GetValueOrDefault(r.LabOrderItemId, r.TestName), r.LabTestId, r.TestCode, r.TestName, r.GroupName,
                    r.DisplayOrder, r.ResultType, r.Status, r.ValueText, r.Unit, test?.Decimals ?? 0, test?.Options ?? [], r.Flag, r.IsCritical,
                    r.ReferenceText ?? context.ReferenceTextFor(r), r.PreviousValue ?? previous?.Value, r.PreviousResultAt ?? previous?.At,
                    r.DeltaPercent, r.DeltaExceeded, r.AutoValidated, r.InstrumentCode, r.InstrumentUnit, r.InstrumentFlags, r.InstrumentStatus,
                    r.InstrumentComment, r.HeldReasons, r.Method, r.Remarks, r.Organism, r.ColonyCount,
                    r.Susceptibilities.Where(s => !s.IsDeleted).OrderBy(s => s.DisplayOrder)
                        .Select(s => new SusceptibilityDto(s.Antibiotic, s.Interpretation, s.Mic)).ToList(),
                    r.EnteredAt, r.VerifiedAt, called.Contains(r.Id), r.Version, r.InstrumentValue)
                {
                    IsCalculated = CalculatedResults.IsCalculated(r),
                    TubeNumberNotice = HasTubeNumberNotice(r, noticedTubes),
                    AssignedFromUnmatched = r.AssignedFromUnmatched,
                    CalculatedFromAssigned = fromAssigned.Contains(r.Id),
                    Formula = ResultFormulas.For(r.TestCode)?.Expression,
                    SuggestedValue = ResultFormulas.SuggestedValue(r.TestCode),
                    Told = CriticalCalls.ToldOtherValue(r, calls[r.Id])?.Finding,
                };
            })
            .ToList();
    }
}

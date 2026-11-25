using HyFib.HealthCare360.Modules.Diagnostics.Domain;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory.Rules;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabSamples;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Numbering;
using HyFib.HealthCare360.Platform.Settings;

namespace HyFib.HealthCare360.Modules.Diagnostics.Services;

/// <summary>
/// Pre-analytical workflow (LIS-02, LIS-03): collection with barcode labels, receipt in the lab by scanning, and
/// rejection with a standard reason followed by a recollection tube. Out-patient collection is gated on payment
/// (setting <c>lab.requirePaymentBeforeCollection</c>, default on); in-patient, emergency and day-care work is never held up,
/// nor is that of a victim treated free of cost by law (BNSS 2023, s.397). A tube number typed at the counter whose check
/// digit does not match finds no tube, and says so (<see cref="TubeNumbers"/>).
/// </summary>
internal sealed class SampleService(
    HospitalDbContext db,
    INumberSeries numbers,
    IBillingStatusProvider billing,
    ISettingsService settings,
    DiagnosticsLookups lookups,
    LabWorkflow workflow,
    DiagnosticsRealtime realtime,
    AnalyserOrders analyserOrders,
    TubeNumbers tubeNumbers,
    ICurrentUser currentUser,
    TimeProvider time)
{
    public const string RequirePaymentSetting = "lab.requirePaymentBeforeCollection";

    /// <summary>
    /// Collects the order's waiting tubes. A collection moves its tests from ordered to drawn, which a closing visit or
    /// stay reads: a discharge leaves drawn tests to their results and holds a planned discharge for them, and withdraws
    /// those not yet drawn (<see cref="PendingResults"/>). So the collection takes the encounter's lock before it reads
    /// the order, as the closing does (<see cref="EncounterLocks"/>), and holds it to its commit: a collection committed
    /// first is a hold the discharge finds, and one waiting for the discharge finds its tests withdrawn and draws nothing.
    /// </summary>
    public async Task<Result<IReadOnlyList<SampleLabel>>> CollectAsync(Guid orderId, CollectSamplesRequest request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var encounter = await db.Set<LabOrder>().AsNoTracking().Where(o => o.Id == orderId)
            .Select(o => new { o.VisitId, o.AdmissionId }).FirstOrDefaultAsync(ct);
        if (encounter is null)
        {
            return Error.NotFound(nameof(LabOrder), orderId);
        }

        await EncounterLocks.LockAsync(db, [encounter.VisitId, encounter.AdmissionId], ct);
        var order = await db.Set<LabOrder>().Include(o => o.Items).FirstAsync(o => o.Id == orderId, ct);

        var tubes = await db.Set<LabSample>().Where(s => s.LabOrderId == orderId && s.Status == SampleStatus.Pending).ToListAsync(ct);
        if (request.SampleIds is { Count: > 0 } requested)
        {
            tubes = tubes.Where(s => requested.Contains(s.Id)).ToList();
        }

        if (tubes.Count == 0)
        {
            return Error.Rule("lab.nothing_to_collect", "No samples on this order are waiting to be collected.");
        }

        var tubeIds = tubes.Select(s => s.Id).ToHashSet();
        var items = order.Items.Where(i => i.IsActive && i.SampleId is { } id && tubeIds.Contains(id)).ToList();
        if (items.Count == 0 && order.Items.Any(i => i.SampleId is { } id && tubeIds.Contains(id)))
        {
            return Error.Rule("lab.nothing_to_collect",
                "The tests on these samples have been cancelled (the visit or the stay has ended): there is nothing to draw.");
        }

        var payment = await CheckPaymentAsync(order, items, ct);
        if (payment.IsFailure)
        {
            return payment.Error!;
        }

        var consent = await RecordConsentsAsync(items, request.Consents, ct);
        if (consent.IsFailure)
        {
            return consent.Error!;
        }

        var now = time.GetUtcNow();
        var collectedAt = request.CollectedAt ?? now;
        if (collectedAt > now + DiagnosticsTime.FutureTolerance)
        {
            return Error.Field("collectedAt", "The collection time cannot be in the future.");
        }

        foreach (var tube in tubes)
        {
            var collected = tube.Collect(currentUser.UserId, collectedAt, request.CollectionSite);
            if (collected.IsFailure)
            {
                return collected.Error!;
            }
        }

        foreach (var item in items)
        {
            item.MarkCollected();
        }

        order.RefreshStatus(now);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await realtime.PublishAsync(order.FacilityId, "lab.sample.collected", new { OrderId = order.Id, SampleIds = tubeIds }, ct);
        return Result<IReadOnlyList<SampleLabel>>.Ok(await LabelsAsync(order, tubes, ct));
    }

    /// <summary>
    /// An HIV test's sample is drawn only on the patient's informed consent, their representative's, or a court's order
    /// (HIV and AIDS Act 2017, s.5 and 6), recorded on the test after pre-test counselling: now, from
    /// <paramref name="given"/>, or before. Refused, the tests still waiting for it are named.
    /// </summary>
    private async Task<Result> RecordConsentsAsync(IReadOnlyList<LabOrderItem> items, IReadOnlyList<TestConsentInput>? given, CancellationToken ct)
    {
        var pending = items.Where(i => i.ConsentRecordedAt is null).ToList();
        if (pending.Count == 0)
        {
            return Result.Success();
        }

        // The tests ordered and every test under them, through panels within panels, as the laboratory expands them.
        var testIds = pending.Select(i => i.LabTestId).Distinct().ToList();
        var tests = await LabWorkflow.TestsUnderAsync(db, testIds, ct);
        var hiv = testIds.Where(id => tests.TryGetValue(id, out var test) && HivTestConsent.Needed(test, tests)).ToHashSet();

        var now = time.GetUtcNow();
        var missing = new List<LabOrderItem>();
        foreach (var item in pending.Where(i => hiv.Contains(i.LabTestId)))
        {
            if (given?.FirstOrDefault(c => c.ItemId == item.Id) is not { } consent)
            {
                missing.Add(item);
                continue;
            }

            var recorded = item.RecordConsent(consent.Basis, consent.GivenBy, consent.Relation, consent.Reference, currentUser.UserId, now);
            if (recorded.IsFailure)
            {
                return recorded;
            }
        }

        if (missing.Count == 0)
        {
            return Result.Success();
        }

        var refused = Error.Rule(
            "lab.consent_required",
            $"{string.Join(", ", missing.Select(i => i.TestName))}: an HIV test needs the patient's informed consent, given after pre-test "
            + "counselling, before its sample is drawn (HIV and AIDS Act 2017, s.5). Record who consented, or the court's order, then collect.");
        return refused with { Data = new { tests = missing.Select(i => new { itemId = i.Id, name = i.TestName, sampleId = i.SampleId }).ToList() } };
    }

    /// <summary>Label data for reprinting (a torn or smudged label must be replaced with an identical one).</summary>
    public async Task<Result<IReadOnlyList<SampleLabel>>> LabelsAsync(Guid orderId, Guid? sampleId, CancellationToken ct)
    {
        var order = await db.Set<LabOrder>().AsNoTracking().Include(o => o.Items).FirstOrDefaultAsync(o => o.Id == orderId, ct);
        if (order is null)
        {
            return Error.NotFound(nameof(LabOrder), orderId);
        }

        var tubes = await db.Set<LabSample>().AsNoTracking()
            .Where(s => s.LabOrderId == orderId && s.Status != SampleStatus.Cancelled && (sampleId == null || s.Id == sampleId))
            .OrderBy(s => s.Section)
            .ToListAsync(ct);
        return Result<IReadOnlyList<SampleLabel>>.Ok(await LabelsAsync(order, tubes, ct));
    }

    /// <summary>
    /// Bulk receipt by barcode scan, or by tube numbers typed in. Each gets its own outcome, so one bad label does not block
    /// the rack; a number whose check digit does not match finds no tube.
    /// </summary>
    public async Task<IReadOnlyList<ReceiveOutcome>> ReceiveAsync(IReadOnlyList<string> barcodes, CancellationToken ct)
    {
        var codes = barcodes.Select(b => b.Trim()).Where(b => b.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        var checking = codes.Where(TubeNumbers.Verifies).ToList();
        var tubes = await db.Set<LabSample>().Where(s => checking.Contains(s.Barcode)).ToListAsync(ct);
        var now = time.GetUtcNow();
        var outcomes = new List<ReceiveOutcome>();
        var received = new List<LabSample>();

        foreach (var code in codes)
        {
            // A number that does not check finds at most a tube numbered before the check digit (TubeNumbers): rare, one by one.
            var tube = TubeNumbers.Verifies(code)
                ? tubes.FirstOrDefault(s => s.Barcode == code)
                : await db.Set<LabSample>().Where(await tubeNumbers.MatchingAsync(code, ct)).FirstOrDefaultAsync(ct);
            if (tube is null)
            {
                var why = await tubeNumbers.IsClosedOldNumberAsync(code, ct) ? TubeNumbers.BeforeCheckDigitMessage(code)
                    : TubeNumbers.IsMistyped(code) ? TubeNumbers.MistypedMessage(code) : "No sample has this barcode.";
                outcomes.Add(new ReceiveOutcome(code, false, null, why));
                continue;
            }

            var result = tube.Receive(currentUser.UserId, now);
            outcomes.Add(result.IsSuccess
                ? new ReceiveOutcome(code, true, tube.Id, null)
                : new ReceiveOutcome(code, false, tube.Id, result.Error!.Message));
            if (result.IsSuccess)
            {
                received.Add(tube);
            }
        }

        if (received.Count > 0)
        {
            await workflow.PrepareResultsAsync(received, ct);
            await workflow.RefreshAsync(received.Select(s => s.LabOrderId).ToList(), now, ct);
            await analyserOrders.SamplesReceivedAsync(received, null, ct);
            await db.SaveChangesAsync(ct);
            foreach (var facility in received.GroupBy(s => s.FacilityId))
            {
                await realtime.PublishAsync(facility.Key, "lab.sample.received", new { SampleIds = facility.Select(s => s.Id).ToList() }, ct);
            }
        }

        return outcomes;
    }

    public async Task<Result<SampleRejected>> RejectAsync(Guid sampleId, RejectSampleRequest request, CancellationToken ct)
    {
        var tube = await db.Set<LabSample>().FirstOrDefaultAsync(s => s.Id == sampleId, ct);
        if (tube is null)
        {
            return Error.NotFound(nameof(LabSample), sampleId);
        }

        var results = await db.Set<LabResult>().Where(r => r.SampleId == sampleId).ToListAsync(ct);
        if (results.Any(r => r.Status == LabResultStatus.Verified))
        {
            return Error.Rule("lab.sample_has_verified_results", "Some results from this sample are already verified. Reopen them before rejecting the sample.");
        }

        var now = time.GetUtcNow();
        var rejected = tube.Reject(request.Reason, request.Remarks, currentUser.UserId, now);
        if (rejected.IsFailure)
        {
            return rejected.Error!;
        }

        // Values measured on a rejected tube must never reach a report; the audit trail keeps them (soft delete).
        foreach (var result in results)
        {
            db.Remove(result);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var replacement = request.Recollect ? await CreateRecollectionAsync(tube, ct) : null;
        if (replacement is { IsFailure: true })
        {
            return replacement.Error!;
        }

        var items = await db.Set<LabOrderItem>().Where(i => i.SampleId == sampleId && i.Status != LabOrderItemStatus.Cancelled).ToListAsync(ct);

        // Analysers that were sent the tube's order cancel it; the recollection is ordered when it reaches the lab.
        await analyserOrders.SampleRejectedAsync(tube, items, ct);
        foreach (var item in items)
        {
            item.AwaitRecollection(replacement?.Value.Id ?? sampleId);
        }

        await workflow.RefreshAsync([tube.LabOrderId], now, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await realtime.PublishAsync(tube.FacilityId, "lab.sample.rejected", new { SampleId = tube.Id, tube.LabOrderId, RecollectionSampleId = replacement?.Value.Id }, ct);
        return new SampleRejected(tube.Id, replacement?.Value.Id, replacement?.Value.Barcode);
    }

    /// <summary>Requests a recollection for a tube rejected earlier without one.</summary>
    public async Task<Result<SampleRejected>> RecollectAsync(Guid sampleId, CancellationToken ct)
    {
        var tube = await db.Set<LabSample>().FirstOrDefaultAsync(s => s.Id == sampleId, ct);
        if (tube is null)
        {
            return Error.NotFound(nameof(LabSample), sampleId);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var replacement = await CreateRecollectionAsync(tube, ct);
        if (replacement.IsFailure)
        {
            return replacement.Error!;
        }

        var items = await db.Set<LabOrderItem>().Where(i => i.SampleId == sampleId && i.Status != LabOrderItemStatus.Cancelled).ToListAsync(ct);
        foreach (var item in items)
        {
            item.AwaitRecollection(replacement.Value.Id);
        }

        await workflow.RefreshAsync([tube.LabOrderId], time.GetUtcNow(), ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await realtime.PublishAsync(tube.FacilityId, "lab.sample.recollection", new { SampleId = tube.Id, RecollectionSampleId = replacement.Value.Id }, ct);
        return new SampleRejected(tube.Id, replacement.Value.Id, replacement.Value.Barcode);
    }

    /// <summary>
    /// The tube with <paramref name="barcode"/>, scanned or typed in. A number whose check digit does not match finds no
    /// tube, and the lab is told it was typed wrong (<see cref="TubeNumbers"/>).
    /// </summary>
    public async Task<Result<SampleLookup>> FindByBarcodeAsync(string barcode, CancellationToken ct)
    {
        var code = barcode.Trim();
        var tube = await db.Set<LabSample>().AsNoTracking().Where(await tubeNumbers.MatchingAsync(code, ct)).FirstOrDefaultAsync(ct);
        if (tube is null)
        {
            if (await tubeNumbers.IsClosedOldNumberAsync(code, ct))
            {
                return Error.Rule(TubeNumbers.BeforeCheckDigitCode, TubeNumbers.BeforeCheckDigitMessage(code));
            }

            return TubeNumbers.IsMistyped(code)
                ? Error.Rule(TubeNumbers.MistypedCode, TubeNumbers.MistypedMessage(code))
                : Error.NotFound(nameof(LabSample), code);
        }

        var order = await db.Set<LabOrder>().AsNoTracking().Where(o => o.Id == tube.LabOrderId).Select(o => new { o.AccessionNumber }).FirstAsync(ct);
        var tests = await db.Set<LabOrderItem>().AsNoTracking()
            .Where(i => i.SampleId == tube.Id && i.Status != LabOrderItemStatus.Cancelled)
            .Select(i => i.TestName)
            .ToListAsync(ct);
        var patient = await lookups.PatientAsync(tube.PatientId, ct);
        return new SampleLookup(
            tube.Id, tube.Barcode, tube.Status, tube.LabOrderId, order.AccessionNumber, tube.PatientId, patient?.Uhid ?? string.Empty,
            patient?.FullName ?? string.Empty, patient?.AgeSex(DiagnosticsTime.Today(time)) ?? string.Empty, tube.Container, tube.SpecimenType,
            tube.Section, tube.Priority, tests, tube.CollectedAt, tube.ReceivedAt, tube.RejectionReason);
    }

    /// <summary>Applies the payment gate for the tests on the tubes being drawn.</summary>
    internal async Task<Result> CheckPaymentAsync(LabOrder order, IReadOnlyCollection<LabOrderItem> items, CancellationToken ct)
    {
        var required = await settings.GetAsync<bool?>(RequirePaymentSetting, order.FacilityId, ct) ?? true;
        if (!required || !order.PatientClass.PaysBeforeService() || items.Count == 0)
        {
            return Result.Success();
        }

        // The victim of a sexual offence or an acid attack is treated free of cost (BNSS 2023, s.397): nothing is paid first.
        if (order.VisitId is { } visitId && await db.Set<Visit>().AnyAsync(v => v.Id == visitId && v.FreeTreatmentReason != null, ct))
        {
            return Result.Success();
        }

        var lines = items.Select(i => new PaymentLine(i.Id.ToString(), i.TestName, i.IsPackageComponent)).ToList();
        var charged = lines.Where(l => !l.CoveredByPackage).Select(l => l.Reference).ToList();
        var states = charged.Count == 0
            ? new Dictionary<string, ChargeBillingState>()
            : await billing.GetStatesAsync(ChargeSources.Lab, charged, ct);
        return PaymentGate.Check(order.PatientClass, required, lines, states);
    }

    private async Task<Result<LabSample>> CreateRecollectionAsync(LabSample tube, CancellationToken ct)
    {
        if (tube.Status != SampleStatus.Rejected)
        {
            return Error.Rule("sample.not_rejected", "Only a rejected sample can be recollected.");
        }

        var barcode = await numbers.NextAsync(DiagnosticsNumberSeries.LabSample, null, ct);
        var replacement = tube.CreateRecollection(barcode);
        if (replacement.IsSuccess)
        {
            db.Add(replacement.Value);
        }

        return replacement;
    }

    private async Task<IReadOnlyList<SampleLabel>> LabelsAsync(LabOrder order, IReadOnlyCollection<LabSample> tubes, CancellationToken ct)
    {
        var patient = await lookups.PatientAsync(order.PatientId, ct);
        var testIds = order.Items.Select(i => i.LabTestId).Distinct().ToList();
        var shortNames = await db.Set<LabTest>().AsNoTracking()
            .Where(t => testIds.Contains(t.Id))
            .ToDictionaryAsync(t => t.Id, t => t.ShortName ?? t.Code, ct);
        var today = DiagnosticsTime.Today(time);

        return tubes.Select(s => new SampleLabel(
            s.Id,
            s.Barcode,
            order.AccessionNumber,
            patient?.Uhid ?? string.Empty,
            patient?.FullName ?? string.Empty,
            patient?.AgeSex(today) ?? string.Empty,
            s.Container,
            s.SpecimenType,
            s.Section,
            s.Priority,
            order.Items.Where(i => i.SampleId == s.Id && i.IsActive).Select(i => shortNames.GetValueOrDefault(i.LabTestId, i.TestCode)).ToList(),
            s.CollectedAt)).ToList();
    }
}

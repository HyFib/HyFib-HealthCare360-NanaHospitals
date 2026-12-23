using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Bills;
using HyFib.HealthCare360.Modules.Billing.Services.EventHandlers;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Downtime;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Numbering;
using HyFib.HealthCare360.Platform.Realtime;

namespace HyFib.HealthCare360.Modules.Billing.Services;

/// <summary>
/// OP billing and the bill lifecycle (OPB-01..07, MB-05): draft from a visit's unbilled charges, ad-hoc services,
/// packages, finalization under a gap-free number, cancellation with approval (charges released, payments made
/// refundable) and discarding drafts. IP-specific preparation lives in <see cref="IpBillingService"/>.
/// </summary>
public sealed class BillService(
    HospitalDbContext db,
    ChargeService charges,
    PayerCoverageService coverage,
    DiscountService discounts,
    RefundService refunds,
    AdvanceService advances,
    INumberSeries numbers,
    IRealtimePublisher realtime,
    IAuditLogger audit,
    ChargeRefusals refusals,
    ICurrentUser currentUser,
    TimeProvider time,
    DowntimeNumberService downtimeNumbers,
    LateEntryQueue lateEntries,
    PackageChoiceApprovals packageChoices,
    PatientAccessGuard guard)
{
    /// <summary>
    /// Drafts the visit's OP bills: the consultation's and the investigations', each with its services, or one bill for all of
    /// them (<see cref="OpBillKind"/>). Returns the consultation's when both were made; the other is among its visit's bills.
    /// </summary>
    public async Task<Result<Guid>> CreateOpDraftAsync(CreateBillRequest request, CancellationToken ct)
    {
        if (currentUser.FacilityId is not { } facilityId)
        {
            return BillingDb.FacilityRequired;
        }

        Visit? visit = null;
        Guid patientId;
        if (request.VisitId is { } visitId)
        {
            visit = await db.Set<Visit>().AsNoTracking().FirstOrDefaultAsync(v => v.Id == visitId, ct);
            if (visit is null)
            {
                return Error.NotFound(nameof(Visit), visitId);
            }

            if (visit.Type == VisitType.InPatient)
            {
                return Error.Rule("billing.use_ip_account", "In-patient services are billed from the IP account.");
            }

            var draft = await db.Set<Bill>().Where(b => b.VisitId == visitId && b.Status == BillStatus.Draft).OrderBy(b => b.CreatedAt).Select(b => (Guid?)b.Id).FirstOrDefaultAsync(ct);
            if (draft is { } existing)
            {
                return Error.Conflict("billing.draft_exists", "This visit already has a draft bill.", new { billId = existing });
            }

            patientId = visit.PatientId;
        }
        else
        {
            patientId = request.PatientId!.Value;
        }

        var patient = await db.Set<Patient>().Where(p => p.Id == patientId).Select(p => new { p.MergedIntoPatientId, p.IsActive }).FirstOrDefaultAsync(ct);
        if (patient is null)
        {
            return Error.NotFound(nameof(Patient), patientId);
        }

        if (patient.MergedIntoPatientId is not null)
        {
            return Error.Rule("patient.merged", "This record was merged into another UHID. Bill the surviving record.");
        }

        var terms = visit is null ? await coverage.SelfPayAsync(facilityId, ct) : await coverage.ForVisitAsync(visit, ct);
        var available = await AvailableOpChargesAsync(patientId, visit?.Id, request.ChargeIds, ct);
        List<Bill> drafts = [];
        foreach (var kind in Kinds(available, OpBillKinds.BilledApart(terms, null)))
        {
            var bill = await StageOpDraftAsync(facilityId, patientId, visit?.Id, terms, kind, ct);
            await AttachAsync(bill, available.Where(c => kind == OpBillKind.Whole || OpBillKinds.For(c.Category) == kind).ToList(), ct);
            drafts.Add(bill);
        }

        await db.SaveChangesAsync(ct);
        foreach (var bill in drafts)
        {
            await PublishAsync(bill, ct);
        }

        return drafts[0].Id;
    }

    /// <summary>The bills these services make, the consultation's first; with none to bill, one draft to add services to.</summary>
    private static IReadOnlyList<OpBillKind> Kinds(IReadOnlyCollection<Charge> services, bool apart) => !apart
        ? [OpBillKind.Whole]
        : services.Count == 0 ? [OpBillKind.Consultation] : [.. services.Select(c => OpBillKinds.For(c.Category)).Distinct().Order()];

    /// <summary>An empty OP draft of a kind on the terms given. Does not save.</summary>
    private async Task<Bill> StageOpDraftAsync(Guid facilityId, Guid patientId, Guid? visitId, BillPayerTerms terms, OpBillKind kind, CancellationToken ct)
    {
        var bill = Bill.Draft(facilityId, BillType.OutPatient, false, patientId, visitId, null, null, terms);
        bill.HoldOnly(kind);
        await BillPlaceOfSupply.ApplyAsync(db, bill, ct);
        await BillFreeTreatment.ApplyAsync(db, bill, ct);
        db.Add(bill);
        return bill;
    }

    /// <summary>
    /// Puts services on an OP draft, those of the other kind on the visit's draft of that kind, made when there is none. A
    /// draft with nothing on it yet takes the kind of what it is given first. Does not save.
    /// </summary>
    private async Task PlaceAsync(Bill bill, IReadOnlyCollection<Charge> services, CancellationToken ct)
    {
        if (bill.OpKind == OpBillKind.Whole)
        {
            await AttachAsync(bill, services, ct);
            return;
        }

        var others = services.Where(c => OpBillKinds.For(c.Category) != bill.OpKind).ToList();
        if (others.Count == 0)
        {
            await AttachAsync(bill, services, ct);
            return;
        }

        var kind = OpBillKinds.For(others[0].Category);
        var other = (await OtherDraftsAsync(bill, ct)).FirstOrDefault(b => b.OpKind == kind);
        if (other is null && bill.Lines.Count == 0 && others.Count == services.Count)
        {
            bill.HoldOnly(kind);
            await AttachAsync(bill, services, ct);
            return;
        }

        other ??= await StageOpDraftAsync(bill.FacilityId, bill.PatientId, bill.VisitId, bill.GetPayerTerms(), kind, ct);
        await AttachAsync(other, others, ct);
        await AttachAsync(bill, services.Except(others).ToList(), ct);
    }

    /// <summary>
    /// The visit's other open OP drafts, the newest first, with their lines. For services without a visit, the patient's other
    /// drafts that are billed apart.
    /// </summary>
    private Task<List<Bill>> OtherDraftsAsync(Bill bill, CancellationToken ct) =>
        OtherDrafts(bill).Include(b => b.Lines).OrderByDescending(b => b.CreatedAt).ToListAsync(ct);

    private IQueryable<Bill> OtherDrafts(Bill bill) =>
        db.Set<Bill>().Where(b => b.Id != bill.Id && b.FacilityId == bill.FacilityId && b.PatientId == bill.PatientId && b.VisitId == bill.VisitId
            && b.Type == BillType.OutPatient && b.Status == BillStatus.Draft && (b.VisitId != null || b.OpKind != OpBillKind.Whole));

    /// <summary>
    /// Moves lines of an OP draft to another draft of the visit, each keeping the staff discount it had; a discount given on
    /// the whole bill stays on the bill it was given on. Does not save.
    /// </summary>
    private async Task MoveLinesAsync(Bill from, Bill to, IReadOnlyCollection<BillLine> lines, CancellationToken ct)
    {
        var discounts = lines.ToDictionary(l => l.ChargeId, l => l.LineDiscountAmount);
        var services = await db.Set<Charge>().Where(c => discounts.Keys.Contains(c.Id)).ToListAsync(ct);
        foreach (var line in lines.ToList())
        {
            from.RemoveLine(line.Id);
        }

        foreach (var service in services)
        {
            service.Release();
        }

        await AttachAsync(to, services, ct);
        foreach (var line in to.Lines.Where(l => l.Quantity > 0m && discounts.ContainsKey(l.ChargeId)))
        {
            line.LineDiscountAmount = discounts[line.ChargeId];
        }

        from.Recalculate();
        to.Recalculate();
    }

    /// <summary>
    /// Gathers the visit's OP drafts on one, for a package: its price covers services of both kinds, and it absorbs only what
    /// is on its own bill. Does not save.
    /// </summary>
    private async Task GatherAsync(Bill bill, CancellationToken ct)
    {
        foreach (var other in bill.OpKind == OpBillKind.Whole ? [] : await OtherDraftsAsync(bill, ct))
        {
            await MoveLinesAsync(other, bill, other.Lines, ct);
            await StageDiscardAsync(other, "Billed with the package on the visit's other draft", ct);
        }

        bill.HoldOnly(OpBillKind.Whole);
    }

    /// <summary>
    /// Bills an OP draft apart again once no package holds it together: its investigations go to the visit's investigation
    /// draft. Does not save.
    /// </summary>
    private async Task PartAsync(Bill bill, CancellationToken ct)
    {
        if (bill.OpKind != OpBillKind.Whole || !OpBillKinds.BilledApart(bill.GetPayerTerms(), bill.PackageId))
        {
            return;
        }

        var investigations = bill.Lines.Where(l => OpBillKinds.For(l.Category) == OpBillKind.Investigation).ToList();
        if (investigations.Count > 0 && investigations.Count == bill.Lines.Count)
        {
            bill.HoldOnly(OpBillKind.Investigation);
            return;
        }

        bill.HoldOnly(OpBillKind.Consultation);
        if (investigations.Count > 0)
        {
            var other = (await OtherDraftsAsync(bill, ct)).FirstOrDefault(b => b.OpKind == OpBillKind.Investigation)
                ?? await StageOpDraftAsync(bill.FacilityId, bill.PatientId, bill.VisitId, bill.GetPayerTerms(), OpBillKind.Investigation, ct);
            await MoveLinesAsync(bill, other, investigations, ct);
        }
    }

    /// <summary>
    /// Adds a service directly on an OP draft (posted as a <c>billing.adhoc</c> charge, so it is priced and audited like any
    /// other), or on the visit's draft of the service's own kind (<see cref="OpBillKind"/>).
    /// </summary>
    public async Task<Result> AddServiceAsync(Guid billId, AddBillLineRequest request, CancellationToken ct)
    {
        var bill = await BillQueries.LoadAsync(db, billId, ct);
        if (bill is null)
        {
            return Error.NotFound(nameof(Bill), billId);
        }

        if (bill.Status != BillStatus.Draft)
        {
            return Error.Rule("billing.bill_not_draft", "Only draft bills can be changed.");
        }

        if (bill.Type == BillType.InPatient)
        {
            return Error.Rule("billing.use_ip_charges", "Charge in-patient services on the IP account, then refresh the bill.");
        }

        db.GuardVersion(bill, request.Version);
        var item = await db.Set<ServiceItem>().AsNoTracking().FirstOrDefaultAsync(s => s.Id == request.ServiceItemId && s.IsActive, ct);
        if (item is null)
        {
            return Error.Field("serviceItemId", "Choose an active service.");
        }

        if (ChargeService.ImplantAtTheDesk(item.Code) is { } implant)
        {
            return implant;
        }

        if (request.UnitPrice is not null && !item.IsPriceEditable)
        {
            return Error.Field("unitPrice", "The price of this service is fixed by the tariff.");
        }

        var staged = await charges.StageAsync(new ChargeRequest
        {
            PatientId = bill.PatientId,
            VisitId = bill.VisitId,
            ServiceItemId = item.Id,
            Quantity = request.Quantity,
            UnitPriceOverride = request.UnitPrice,
            Description = request.Description,
            SourceModule = ChargeService.AdhocSource,
            SourceReference = Guid.CreateVersion7().ToString("N"),
            PractitionerId = request.PractitionerId,
            DepartmentId = request.DepartmentId,
            ServiceDate = time.GetUtcNow(),
        }, isFreeFollowUp: false, ct);
        if (staged.IsFailure)
        {
            return staged.Error!;
        }

        await PlaceAsync(bill, [staged.Value], ct);
        await OpPackageCover.ApplyAsync(db, bill, ct);
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    /// <summary>
    /// Bills an OP draft at a package (MB-02, OPB), or no longer (<c>null</c>). The package is one line at its price, and
    /// the services it includes are absorbed up to its caps (<see cref="OpPackageCover"/>); choosing another package
    /// replaces the line. The package must be active, for out-patient visits, and priced for the bill's tariff plan or
    /// for any plan. A package is a concession, so choosing one is asked for and a second person decides
    /// (<see cref="PackageChoiceApprovals"/>): the request is returned, and the draft is unchanged until it is approved.
    /// Taking the package off, which bills every service at its own price again, is made at once.
    /// </summary>
    public async Task<Result<ApprovalRequestDto?>> SetPackageAsync(Guid billId, SetBillPackageRequest request, CancellationToken ct)
    {
        var bill = await BillQueries.LoadAsync(db, billId, ct);
        if (bill is null)
        {
            return Error.NotFound(nameof(Bill), billId);
        }

        if (bill.Status != BillStatus.Draft)
        {
            return Error.Rule("billing.bill_not_draft", "Only draft bills can be changed.");
        }

        if (bill.Type == BillType.InPatient)
        {
            return Error.Rule("billing.use_ip_package", "An admission's package is chosen on its IP account.");
        }

        db.GuardVersion(bill, request.Version);
        if (bill.PackageId == request.PackageId)
        {
            return Result<ApprovalRequestDto?>.Ok(null);
        }

        var package = request.PackageId is { } packageId ? await BillPackageAsync(bill, packageId, ct) : null;
        if (package is { IsFailure: true } refused)
        {
            return refused.Error!;
        }

        if (package is { Value: { } chosen })
        {
            // Asked for on the draft as the desk read it: a stale screen is refused rather than asked over.
            if (bill.Version != request.Version)
            {
                return Error.ConcurrencyConflict;
            }

            // A package is a concession: the approver reads why it is asked for.
            if (request.Reason?.Trim() is not { Length: >= 5 })
            {
                return Error.Rule("billing.package_reason", "Say why the package is asked for, in a few words (at least 5 characters): the approver reads it.");
            }

            var asked = await packageChoices.AskForBillAsync(bill, chosen, request.Reason?.Trim(), ct);
            return asked.IsSuccess ? asked.Value : asked.Error!;
        }

        var removed = await StagePackageAsync(bill, null, ct);
        if (removed.IsFailure)
        {
            return removed.Error!;
        }

        await db.SaveChangesAsync(ct);
        await PublishAsync(bill, ct);
        return Result<ApprovalRequestDto?>.Ok(null);
    }

    /// <summary>
    /// Bills an approved OP draft at the package asked, in the approval's transaction (the approval saves), if the bill is
    /// still a draft, its package still the one the request replaces, and the package still one that may price it.
    /// </summary>
    internal async Task<Result<string>> PackageApprovedAsync(ApprovalRequest request, CancellationToken ct)
    {
        var asked = ApprovalPayload.Read<BillPackagePayload>(request.Payload);
        var bill = await BillQueries.LoadAsync(db, asked.BillId, ct);
        if (bill is null)
        {
            return Error.Rule("billing.bill_gone", "The draft bill was discarded, so nothing was set.");
        }

        // The bill's package prices the patient's account: set only by an approver who may open the record, as asking was
        // (EHR-07). A refusal leaves the request waiting for one who may.
        var access = await guard.EnsureCanOpenAsync(bill.PatientId, ct);
        if (access.IsFailure)
        {
            return access.Error!;
        }

        if (bill.Status != BillStatus.Draft)
        {
            return Error.Rule("billing.bill_not_draft", $"Bill {bill.BillNumber} was finalized after this was asked for, so nothing was set.");
        }

        if (bill.PackageId != asked.Replaced)
        {
            return Error.Rule(TariffApprovals.ChangedCode, "The draft bill's package changed after this was asked for, so nothing was set. Ask again.");
        }

        var package = await BillPackageAsync(bill, asked.PackageId, ct);
        if (package.IsFailure)
        {
            return Error.Rule(package.Error!.Code, package.Error.Message + " Nothing was set.");
        }

        var staged = await StagePackageAsync(bill, package.Value, ct);
        if (staged.IsFailure)
        {
            return staged.Error!;
        }

        var words = $"draft bill billed at package {package.Value.Code} {package.Value.Name} (₹{Money.FormatInr(package.Value.Price)})";
        audit.Add(new AuditEntry(AuditCategories.Data, "billing.bill.package_changed",
            $"{words} (asked for by {request.RequestedByName}, approved by {currentUser.DisplayName ?? currentUser.UserName})")
        {
            EntityType = nameof(Bill),
            EntityId = bill.Id.ToString(),
            PatientId = bill.PatientId,
            Severity = AuditSeverity.Warning,
            Details = new { replaced = asked.Replaced, package = asked.PackageId, package.Value.Price, approval = request.Id, requestedBy = request.RequestedBy },
        });
        return words;
    }

    /// <summary>The package asked for an OP draft, when it may price it: in use, for out-patient visits, and priced for the bill's plan or any.</summary>
    private async Task<Result<Package>> BillPackageAsync(Bill bill, Guid packageId, CancellationToken ct)
    {
        var package = await db.Set<Package>().AsNoTracking().FirstOrDefaultAsync(p => p.Id == packageId && p.IsActive, ct);
        if (package is null)
        {
            return Error.Field("packageId", "Choose an active package.");
        }

        if (!package.CanBill(BillType.OutPatient))
        {
            return Error.Field("packageId", $"{package.Name} is a package for in-patient stays.");
        }

        if (package.TariffPlanId is { } planId && planId != bill.TariffPlanId)
        {
            return Error.Field("packageId", $"{package.Name} is priced for another tariff plan than this bill's.");
        }

        return package;
    }

    /// <summary>
    /// Bills the OP draft at <paramref name="package"/> (or none): the old package line is cancelled, the new one added at the
    /// package's price, and what the package absorbs worked out again. Does not save.
    /// </summary>
    private async Task<Result> StagePackageAsync(Bill bill, Package? package, CancellationToken ct)
    {
        // The package line exists only on this draft: changing or removing the package cancels it.
        var now = time.GetUtcNow();
        foreach (var old in await db.Set<Charge>().Where(c => c.BillId == bill.Id && c.SourceModule == ChargeService.PackageSource).ToListAsync(ct))
        {
            if (bill.Lines.FirstOrDefault(l => l.ChargeId == old.Id) is { } line)
            {
                bill.RemoveLine(line.Id);
            }

            old.Release();
            old.Cancel(package is null ? "Package removed from the draft bill" : "Package changed on the draft bill", now);
        }

        var chosen = bill.UsePackage(package?.Id);
        if (chosen.IsFailure)
        {
            return chosen;
        }

        if (package is not null)
        {
            var practitionerId = bill.VisitId is { } visitId
                ? await db.Set<Visit>().Where(v => v.Id == visitId).Select(v => v.PractitionerId).FirstOrDefaultAsync(ct)
                : null;
            var staged = await charges.StageAsync(new ChargeRequest
            {
                PatientId = bill.PatientId,
                VisitId = bill.VisitId,
                ServiceItemId = package.ServiceItemId,
                UnitPriceOverride = package.Price,
                Description = package.Name,
                SourceModule = ChargeService.PackageSource,

                // A package chosen again after it was removed is a new line, so each choice has a reference of its own.
                SourceReference = $"{bill.Id:N}:{Guid.CreateVersion7():N}",
                PractitionerId = practitionerId,
                ServiceDate = now,
            }, isFreeFollowUp: false, ct);
            if (staged.IsFailure)
            {
                return staged.Error!;
            }

            await GatherAsync(bill, ct);
            await AttachAsync(bill, [staged.Value], ct);
        }
        else
        {
            await PartAsync(bill, ct);
        }

        await OpPackageCover.ApplyAsync(db, bill, ct);
        return Result.Success();
    }

    public async Task<Result> RemoveLineAsync(Guid billId, Guid lineId, uint version, CancellationToken ct)
    {
        var bill = await BillQueries.LoadAsync(db, billId, ct);
        if (bill is null)
        {
            return Error.NotFound(nameof(Bill), billId);
        }

        db.GuardVersion(bill, version);
        var removed = bill.RemoveLine(lineId);
        if (removed.IsFailure)
        {
            return removed.Error!;
        }

        var charge = await db.Set<Charge>().FirstAsync(c => c.Id == removed.Value, ct);
        charge.Release();
        if (charge.SourceModule == ChargeService.AdhocSource)
        {
            charge.Cancel("Removed from the draft bill", time.GetUtcNow());
        }
        else if (charge.SourceModule == ChargeService.PackageSource && bill.Type == BillType.OutPatient)
        {
            // The OP package's own line: without it the bill is no longer billed at the package.
            charge.Cancel("Package removed from the draft bill", time.GetUtcNow());
            bill.UsePackage(null);
            await PartAsync(bill, ct);
        }

        await OpPackageCover.ApplyAsync(db, bill, ct);
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    /// <summary>
    /// Pulls services posted since the OP draft was created: a procedure onto the consultation's draft, a lab test ordered
    /// meanwhile onto the investigations', drafted when there is none.
    /// </summary>
    public async Task<Result<int>> RefreshAsync(Guid billId, uint version, CancellationToken ct)
    {
        var bill = await BillQueries.LoadAsync(db, billId, ct);
        if (bill is null)
        {
            return Error.NotFound(nameof(Bill), billId);
        }

        if (bill.Status != BillStatus.Draft)
        {
            return Error.Rule("billing.bill_not_draft", "Only draft bills can be changed.");
        }

        if (bill.Type == BillType.InPatient)
        {
            return Error.Rule("billing.use_ip_refresh", "Refresh in-patient bills from the IP account.");
        }

        db.GuardVersion(bill, version);

        // The visit may have been marked free by law (BNSS 2023, s.397) since the draft was made.
        await BillFreeTreatment.ApplyAsync(db, bill, ct);
        var available = await AvailableOpChargesAsync(bill.PatientId, bill.VisitId, null, ct);
        await PlaceAsync(bill, available, ct);
        await OpPackageCover.ApplyAsync(db, bill, ct);
        await db.SaveChangesAsync(ct);
        return available.Count;
    }

    /// <summary>
    /// Finalizes a draft: re-checks the discount against the finalizing user's authority, allocates the bill number in
    /// the same transaction as the update (gap-free), marks the charges billed and raises BillFinalized. An online
    /// prepayment of the visit's appointment is adjusted against the new OP bill in the same transaction.
    /// </summary>
    public async Task<Result> FinalizeAsync(Guid billId, uint version, CancellationToken ct) => await FinalizeAsync(billId, version, null, ct);

    /// <param name="paper">A bill written on paper during a downtime: it keeps the downtime bill number and the time on the paper.</param>
    public async Task<Result> FinalizeAsync(Guid billId, uint version, PaperNumber? paper, CancellationToken ct)
    {
        var bill = await BillQueries.LoadAsync(db, billId, ct);
        if (bill is null)
        {
            return Error.NotFound(nameof(Bill), billId);
        }

        if (bill.Status != BillStatus.Draft)
        {
            return Error.Rule("billing.bill_not_draft", "This bill is already finalized.");
        }

        db.GuardVersion(bill, version);

        // The payer's GSTIN may have been entered since the draft, and the visit marked free by law: the bill is taxed and
        // charged as it is finalised. A discount awaiting approval holds a bill up, unless nothing is left to discount.
        await BillPlaceOfSupply.ApplyAsync(db, bill, ct);
        await BillFreeTreatment.ApplyAsync(db, bill, ct);
        if (bill.FreeTreatmentReason is null
            && await db.Set<DiscountApproval>().AnyAsync(a => a.BillId == billId && a.Status == DiscountApprovalStatus.Pending, ct))
        {
            return Error.Rule("billing.discount_pending", "A discount on this bill is awaiting approval.");
        }

        // A package asked for the bill, or for the stay a final bill is of, holds it up as a discount does: finalized meanwhile,
        // the bill would be billed without it, or the approval made over a bill that can no longer change.
        if (bill.Type == BillType.OutPatient && await packageChoices.WaitingAsync(PackageChoiceApprovals.BillKind, nameof(Bill), bill.Id, ct))
        {
            return Error.Rule("billing.package_pending", "A package for this bill is waiting for approval. Wait for its decision, or withdraw it, before finalizing the bill.");
        }

        // One asked for the other draft of the visit, or of the patient's services without one, holds this one up too: once
        // approved, the package takes the services of both (GatherAsync). It never takes a whole bill made without a visit.
        if (bill.Type == BillType.OutPatient && (bill.VisitId is not null || bill.OpKind != OpBillKind.Whole))
        {
            foreach (var other in await OtherDrafts(bill).Select(b => b.Id).ToListAsync(ct))
            {
                if (await packageChoices.WaitingAsync(PackageChoiceApprovals.BillKind, nameof(Bill), other, ct))
                {
                    return Error.Rule("billing.package_pending",
                        "A package asked for this patient's other draft bill is waiting for approval, and it may cover services on this one. Wait for its decision, or withdraw it, before finalizing the bill.");
                }
            }
        }

        // An interim bill too: the package, once approved, bills on the final bill the services it covers, those this interim
        // bill would have billed already among them.
        if (bill.Type == BillType.InPatient && bill.IpAccountId is { } packageAccount
            && await packageChoices.WaitingAsync(PackageChoiceApprovals.StayKind, nameof(IpAccount), packageAccount, ct))
        {
            return Error.Rule("billing.package_pending", bill.IsFinalBill
                ? "A package for this stay is waiting for approval. Wait for its decision, or withdraw it, before finalizing the final bill."
                : "A package for this stay is waiting for approval: a package stay is billed on its final bill. Wait for its decision, or withdraw it, before finalizing an interim bill.");
        }

        var totals = bill.Recalculate();
        var authority = await discounts.AuthorityAsync(ct);
        if (DiscountPolicy.RequiresApproval(totals.UserDiscount, totals.DiscountBase, authority, bill.ApprovedDiscountAmount))
        {
            return Error.Rule("billing.discount_needs_approval", "The discount on this bill is above your limit. Request approval before finalizing.");
        }

        if (bill.IsFinalBill && bill.AdmissionId is { } admissionId
            && await db.Set<Charge>().AnyAsync(c => c.AdmissionId == admissionId && c.Status == ChargeStatus.Unbilled && c.BillId == null, ct))
        {
            return Error.Rule("billing.final_bill_stale", "New services were charged after this final bill was prepared. Refresh the final bill first.");
        }

        // A final bill is split for the payer terms the stay had when it was prepared. Moved onto another payer since, or onto
        // another policy of it, or approved otherwise since, the draft would bill (and a claim would follow) terms the stay no
        // longer has: another payer's, or a policy and approval that are not the ones that apply now.
        if (bill.IsFinalBill && bill.IpAccountId is { } accountId
            && await db.Set<IpAccount>().AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, ct) is { } stayOfBill)
        {
            if ((stayOfBill.PayerType, stayOfBill.PayerId) != (bill.PayerType, bill.PayerId))
            {
                return Error.Rule("billing.final_bill_payer_changed",
                    "The stay's payer changed after this final bill was prepared. Prepare the final bill again, so it is split for the payer the stay has now.");
            }

            var stayTerms = await coverage.ForAccountAsync(stayOfBill, ct);
            if ((stayTerms.PolicyId, stayTerms.PreAuthorizationId) != (bill.PolicyId, bill.PreAuthorizationId))
            {
                return Error.Rule("billing.final_bill_payer_changed",
                    "The stay's policy or its approval changed after this final bill was prepared. Prepare the final bill again, so it is split as they stand now.");
            }
        }

        // A return is billed where the charge it returns stands when it is billed (ReturnCredits.Place): an interim bill that
        // held that charge may have been finalized, cancelled or discarded since this bill was prepared.
        var returns = bill.Type == BillType.InPatient && bill.Lines.Any(l => l.Quantity < 0m);
        if (returns && await ReturnCreditService.MisplacedReturnAsync(db, bill, ct) is { } moved)
        {
            return ReturnCredits.Refusal(moved, bill.IsFinalBill, bill.Notes == IpBillingService.InterimReturnsNote);
        }

        // A day billing refused (a bed's service out of use, say) is posted again until it is charged: the final bill
        // waits for it rather than leave it unbilled.
        if (bill.IsFinalBill && bill.AdmissionId is { } stay && await refusals.ForAdmissionAsync(stay, ct) is { Count: > 0 } refused)
        {
            return ChargeRefusals.FinalBillHeld(refused);
        }

        await using var transaction = await db.BeginOwnedTransactionAsync(ct);

        // The interim bill that holds what a return returns may be cancelled at this very moment, and the check above passed
        // before that cancellation committed. Both lock the charges the returns return, so one waits for the other; the check
        // is made again once they are locked, on what the other saved, and the return is not finalized where it no longer belongs.
        if (returns)
        {
            await ReturnCreditService.LockReturnedAsync(db, bill, ct);
            if (await ReturnCreditService.MisplacedReturnAsync(db, bill, ct) is { } movedMeanwhile)
            {
                return ReturnCredits.Refusal(movedMeanwhile, bill.IsFinalBill, bill.Notes == IpBillingService.InterimReturnsNote);
            }
        }

        string number;
        if (paper is not null)
        {
            var claimed = await downtimeNumbers.ClaimAsync(bill.Type == BillType.InPatient ? DowntimeNumberKind.IpBill : DowntimeNumberKind.OpBill,
                paper, nameof(Bill), bill.Id, bill.PatientId, ct);
            if (claimed.IsFailure)
            {
                return claimed.Error!;
            }

            number = claimed.Value.Number;
        }
        else
        {
            number = bill.Type == BillType.InPatient
                ? await numbers.NextAsync(BillingNumberSeries.IpBill, bill.FacilityId, ct)
                : await numbers.NextAsync(BillingNumberSeries.OpBill, bill.FacilityId, ct);
        }

        var finalized = bill.Finalize(number, currentUser.UserId, paper?.At ?? time.GetUtcNow());
        if (finalized.IsFailure)
        {
            return finalized;
        }

        if (paper is not null)
        {
            bill.EnteredFromPaperAt = time.GetUtcNow();

            // The bill is in the day book of the day on the paper, which may have gone to Tally already.
            lateEntries.Dated(bill.FacilityId, paper.At, "billing.bill", number);
        }

        var chargeIds = bill.Lines.Select(l => l.ChargeId).ToList();
        foreach (var charge in await db.Set<Charge>().Where(c => chargeIds.Contains(c.Id)).ToListAsync(ct))
        {
            charge.MarkBilled();
        }

        foreach (var approval in await db.Set<DiscountApproval>().Where(a => a.BillId == billId && a.Status == DiscountApprovalStatus.Pending).ToListAsync(ct))
        {
            approval.Withdraw(time.GetUtcNow());
        }

        await advances.ApplyVisitPrepaymentAsync(bill, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await PublishAsync(bill, ct);
        return Result.Success();
    }

    /// <summary>
    /// Cancels a finalized bill (holders of <c>billing.bills.cancel</c> only): charges return to the unbilled pool,
    /// advance adjustments go back to the IP deposit or the patient advance they came from, and any cash/card collected
    /// becomes a refund request that a second person must approve. Not while a claim is open on it or it has a live IRN,
    /// nor once anything was recorded against it (a credit note or write-off, a debit note, an insurer's settlement or
    /// deduction, a rejected claim's included: <see cref="Bill.AdjustedSinceFinalized"/>), as the cancellation reverses
    /// the whole bill in the books and the GST returns while those stay. Nor once the GSTR-1 of the bill's month is recorded as
    /// filed with the bill in it (<c>billing.bill_in_filed_return</c>): the bill would drop out of every return, so it is
    /// corrected with a credit note, which the next return reports. Nor, for an in-patient bill, while a return of one
    /// of its services is credited on another bill (<c>billing.bill_return_credited_elsewhere</c>): the service would be billed
    /// again while that credit stands. A return still on a draft follows its service instead (<see cref="ReturnCredits.Place"/>).
    /// </summary>
    public async Task<Result> CancelAsync(Guid billId, CancelBillRequest request, CancellationToken ct)
    {
        var bill = await BillQueries.LoadAsync(db, billId, ct);
        if (bill is null)
        {
            return Error.NotFound(nameof(Bill), billId);
        }

        if (await db.Set<InsuranceClaim>().AnyAsync(c => c.BillId == billId && c.Status != ClaimStatus.Rejected, ct))
        {
            return Error.Rule("billing.bill_has_claim",
                "An insurance claim is open on this bill, so it is not cancelled. Once the insurer settles or rejects the claim, correct the bill with a credit note.");
        }

        if (await db.Set<EInvoice>().AnyAsync(e => e.Source == "bill" && e.SourceId == billId && e.Status == EInvoiceStatus.Registered, ct))
        {
            return Error.Rule("einvoice.active",
                "This bill has an IRN. Cancel the IRN on the portal within 24 hours and record it in the e-invoice register, or issue a credit note.");
        }

        // A bill in a GSTR-1 already filed is in that return as issued: cancelled, it would drop out of every return. It is
        // corrected with a credit note, which the next return reports.
        if (await FiledReturnHoldingAsync(bill, ct) is { } filed)
        {
            return Error.Rule("billing.bill_in_filed_return",
                $"Bill {bill.BillNumber} is in GSTR-1 for {GstFilingService.Words((filed.Year, filed.Month))}, filed on {filed.FiledOn:d MMM yyyy} (ARN {filed.Arn}). " +
                "Correct it with a credit note instead: the next GSTR-1 reports it.");
        }

        // Cancelling frees the bill's services to be billed again (on the stay's final bill, to a payer the stay has moved onto
        // since, say), while a return of one of them credited on another bill keeps its credit: it would be credited twice.
        var creditable = bill.Type == BillType.InPatient && bill.Status is BillStatus.Finalized or BillStatus.PartiallyPaid or BillStatus.Paid;
        if (creditable && await ReturnCreditService.CreditedElsewhereAsync(db, bill, ct) is { } credited)
        {
            return CreditedElsewhere(bill, credited);
        }

        db.GuardVersion(bill, request.Version);
        var reason = request.Reason.Trim();
        var now = time.GetUtcNow();
        var cancelled = bill.Cancel(reason, currentUser.UserId, now);
        if (cancelled.IsFailure)
        {
            return cancelled;
        }

        foreach (var charge in await db.Set<Charge>().Where(c => c.BillId == bill.Id).ToListAsync(ct))
        {
            charge.Release();
            if (bill.Type == BillType.OutPatient && charge.SourceModule == ChargeService.PackageSource)
            {
                // The package line belonged to this bill alone; a new bill of the visit chooses its package again.
                charge.Cancel($"Bill {bill.BillNumber} cancelled", now);
            }
        }

        await using var transaction = await db.BeginOwnedTransactionAsync(ct);

        // A bill of returns may be finalized at this very moment with a return of one of these services, and the check above
        // passed before it committed. Both lock these charges, so one waits for the other; the check is made again once they
        // are locked, on what the other saved.
        if (creditable)
        {
            await ReturnCreditService.LockChargesOnAsync(db, bill.Id, ct);
            if (await ReturnCreditService.CreditedElsewhereAsync(db, bill, ct) is { } creditedMeanwhile)
            {
                return CreditedElsewhere(bill, creditedMeanwhile);
            }
        }

        var advance = await AdvanceHeldByBillAsync(bill.Id, ct);
        if (advance > 0 && bill.IpAccountId is { } accountId)
        {
            var account = await db.Set<IpAccount>().FirstAsync(a => a.Id == accountId, ct);
            var restored = Math.Min(advance, bill.RefundableAmount);
            if (restored > 0 && bill.ApplyRefund(restored).IsSuccess)
            {
                account.ReverseAdjustment(restored);
                await refunds.StageAdvanceReturnAsync(bill, restored, $"Advance restored: bill {bill.BillNumber} cancelled", ct);
            }
        }
        else if (advance > 0)
        {
            await advances.RestoreForCancelledBillAsync(bill, ct);
        }

        var toRefund = bill.RefundableAmount - await refunds.OutstandingForBillAsync(bill.Id, ct);
        if (toRefund > 0)
        {
            await refunds.StageRequestAsync(bill.FacilityId, RefundPurpose.Bill, bill.PatientId, bill.Id, bill.IpAccountId, toRefund, $"Bill {bill.BillNumber} cancelled: {reason}", ct);
        }

        audit.Add(new AuditEntry(AuditCategories.Data, "billing.bill.cancelled", $"Cancelled bill {bill.BillNumber}: {reason}")
        {
            PatientId = bill.PatientId,
            EntityType = nameof(Bill),
            EntityId = bill.Id.ToString(),
            Severity = AuditSeverity.Warning,
            Details = new { bill.NetAmount, bill.PaidAmount, refundRequested = Math.Max(toRefund, 0m) },
        });

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await PublishAsync(bill, ct);
        return Result.Success();
    }

    /// <summary>Why a bill a return of whose services another bill credited is not cancelled (<see cref="ReturnCreditService.CreditedElsewhereAsync"/>).</summary>
    private static Error CreditedElsewhere(Bill bill, (string Description, string? BillNumber) credited) =>
        Error.Rule("billing.bill_return_credited_elsewhere",
            $"{credited.Description} came back and was credited on bill {credited.BillNumber}. Cancelling bill {bill.BillNumber} would bill the service again " +
            "while that credit stands: correct this bill with a credit note instead, or cancel that bill first.");

    /// <summary>
    /// The GSTR-1 recorded as filed, by the bill's facility's GSTIN, for the month the bill was finalized in, when the bill is
    /// in it; null when none is, the facility has no GSTIN, or the bill was entered from paper after the filing was recorded
    /// (it is reported as an amendment in a later return instead).
    /// </summary>
    private async Task<GstReturnFiling?> FiledReturnHoldingAsync(Bill bill, CancellationToken ct)
    {
        if (bill.FinalizedAt is not { } finalized)
        {
            return null;
        }

        var own = await db.Set<Facility>().AsNoTracking().IgnoreQueryFilters().Where(f => f.Id == bill.FacilityId).Select(f => f.Gstin).FirstOrDefaultAsync(ct);
        if (Gstin.Normalize(own) is not { } gstin)
        {
            return null;
        }

        var date = BillingTime.LocalDate(finalized);
        var filing = await db.Set<GstReturnFiling>().AsNoTracking()
            .FirstOrDefaultAsync(f => f.Gstin == gstin && f.ReturnType == GstReturnFiling.Gstr1 && f.Year == date.Year && f.Month == date.Month, ct);

        // A paper bill entered after the filing was recorded was never in it.
        return filing is null || (bill.EnteredFromPaperAt is { } entered && entered >= filing.RecordedAt) ? null : filing;
    }

    /// <summary>Deletes a draft: its charges return to the unbilled pool (ad-hoc services are cancelled).</summary>
    public async Task<Result> DiscardDraftAsync(Guid billId, uint version, CancellationToken ct)
    {
        var bill = await BillQueries.LoadAsync(db, billId, ct);
        if (bill is null)
        {
            return Error.NotFound(nameof(Bill), billId);
        }

        if (bill.Status != BillStatus.Draft)
        {
            return Error.Rule("billing.bill_not_draft", "Finalized bills are cancelled, not discarded.");
        }

        db.SetExpectedVersion(bill, version);
        await StageDiscardAsync(bill, "Draft bill discarded", ct);
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    /// <summary>
    /// Discards a draft in the caller's unit of work: its charges return to the unbilled pool (ad-hoc services and an
    /// OP bill's package line, which exist only on the draft, are cancelled) and pending discount requests are
    /// withdrawn. Does not save.
    /// </summary>
    internal async Task StageDiscardAsync(Bill bill, string reason, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var reserved = await db.Set<Charge>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).Where(c => c.BillId == bill.Id).ToListAsync(ct);
        // A service moved to another draft in this same change (GatherAsync) is still this bill's in the database only.
        reserved.RemoveAll(c => c.BillId != bill.Id);
        reserved.AddRange(db.Set<Charge>().Local.Where(c => c.BillId == bill.Id && !reserved.Contains(c)));
        foreach (var charge in reserved)
        {
            charge.Release();
            if (charge.SourceModule == ChargeService.AdhocSource
                || (charge.SourceModule == ChargeService.PackageSource && bill.Type == BillType.OutPatient))
            {
                charge.Cancel(reason, now);
            }
        }

        foreach (var approval in await db.Set<DiscountApproval>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
                     .Where(a => a.BillId == bill.Id && a.Status == DiscountApprovalStatus.Pending).ToListAsync(ct))
        {
            approval.Withdraw(now);
        }

        bill.Lines.Clear();
        db.Remove(bill);
    }

    /// <summary>Adds charges to a draft (marking payer-excluded items) and recalculates it. Does not save.</summary>
    internal async Task AttachAsync(Bill bill, IReadOnlyCollection<Charge> available, CancellationToken ct)
    {
        if (available.Count > 0)
        {
            var isNonPayable = await coverage.NonPayableMatcherAsync(bill.HasPayer ? bill.PayerId : null, ct);
            var itemIds = available.Select(c => c.ServiceItemId).Distinct().ToList();
            var sacCodes = await db.Set<ServiceItem>().Where(s => itemIds.Contains(s.Id)).Select(s => new { s.Id, s.SacCode }).ToDictionaryAsync(s => s.Id, s => s.SacCode, ct);
            foreach (var charge in available.OrderBy(c => c.ServiceDate))
            {
                bill.AddCharge(charge, !isNonPayable(charge.ServiceItemId, charge.Category), sacCodes.GetValueOrDefault(charge.ServiceItemId));
            }

            // A return on a bill other than its sale's (the patient's) is credited less what its sale had off: its share of the
            // sale line's staff discount and of the sale bill's discount. It takes no share of this bill's own bill discount, given
            // before or after (BillTotalsCalculator): one reduction.
            if (!bill.HasPayer && available.Any(c => c.IsCredit))
            {
                var shares = await ReturnCreditService.DiscountSharesAsync(db, bill.Id, available, ct);
                foreach (var line in bill.Lines.Where(l => shares.ContainsKey(l.ChargeId)))
                {
                    line.LineDiscountAmount = shares[line.ChargeId];
                }
            }
        }

        bill.Recalculate();
    }

    private async Task<List<Charge>> AvailableOpChargesAsync(Guid patientId, Guid? visitId, IReadOnlyList<Guid>? chargeIds, CancellationToken ct)
    {
        // An OP package line is made for one bill (SetPackageAsync) and never waits in the unbilled pool for another.
        var query = db.Set<Charge>().Where(c => c.PatientId == patientId && c.Status == ChargeStatus.Unbilled && c.BillId == null && c.AdmissionId == null
                                                && c.SourceModule != ChargeService.PackageSource);
        query = visitId is { } id ? query.Where(c => c.VisitId == id) : query.Where(c => c.VisitId == null);
        if (chargeIds is { Count: > 0 })
        {
            query = query.Where(c => chargeIds.Contains(c.Id));
        }

        // A return of what a finalized bill of the visit charged, when a payer or a package shared it, is credited on that
        // bill (ReturnCredits): on a new bill the patient would be refunded what the payer or the package paid. The visit's
        // consultation and investigations may each be on a bill of their own.
        IReadOnlyList<Charge> available = await query.OrderBy(c => c.ServiceDate).ToListAsync(ct);
        if (visitId is { } visit && available.Any(c => c.IsCredit))
        {
            foreach (var shared in await SharedBillsOfVisitAsync(visit, ct))
            {
                available = ReturnCredits.ForNewBill(
                    shared, available, await ReturnCreditService.ChargedElsewhereAsync(db, shared, ct), await ReturnCreditService.BillsOfReturnedAsync(db, available, ct));
            }
        }

        return [.. available];
    }

    /// <summary>The finalized OP bills of the visit (not cancelled) that a payer or a package shared.</summary>
    private async Task<IReadOnlyList<Bill>> SharedBillsOfVisitAsync(Guid visitId, CancellationToken ct)
    {
        var finalized = await db.Set<Bill>().AsNoTracking().Include(b => b.Lines)
            .Where(b => b.VisitId == visitId && b.Type == BillType.OutPatient && b.Status != BillStatus.Draft && b.Status != BillStatus.Cancelled
                        && b.Status != BillStatus.Refunded)
            .ToListAsync(ct);
        return [.. finalized.Where(ReturnCredits.CreditedOnTheBill)];
    }

    /// <summary>Advance (deposit) adjusted on this bill and not yet restored.</summary>
    private async Task<decimal> AdvanceHeldByBillAsync(Guid billId, CancellationToken ct)
    {
        var adjusted = await db.Set<Receipt>().Where(r => r.BillId == billId).SelectMany(r => r.Payments)
            .Where(p => p.Mode == PaymentMode.Advance).SumAsync(p => p.Amount, ct);
        var restored = await db.Set<Refund>()
            .Where(r => r.BillId == billId && r.Mode == PaymentMode.Advance && r.Status == RefundStatus.Paid).SumAsync(r => r.Amount, ct);
        return adjusted - restored;
    }

    private Task PublishAsync(Bill bill, CancellationToken ct) =>
        realtime.ToFacilityAsync(bill.FacilityId, "billing.bill.changed", new { bill.Id, bill.PatientId, bill.Status }, ct);
}

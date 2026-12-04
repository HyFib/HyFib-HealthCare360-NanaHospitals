using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.DoctorFees;
using HyFib.HealthCare360.Platform.Numbering;
using HyFib.HealthCare360.Platform.Settings;

namespace HyFib.HealthCare360.Modules.Billing.Services;

/// <summary>
/// Doctor fee accounting (DFA-01..05): accrues each doctor's share of billed lines when a bill is finalized (or settled,
/// per setting), takes it down pro rata when a credit note or a return credits its line, reverses it when the bill is
/// cancelled, and turns a period's unpaid accruals into a payout with deductions and TDS that a second person approves
/// before it is paid.
/// </summary>
public sealed class DoctorFeeService(
    HospitalDbContext db, INumberSeries numbers, ISettingsService settings, IAuditLogger audit, ICurrentUser currentUser, ShareRuleApprovals ruleApprovals, TimeProvider time,
    DoctorTaxService tax)
{
    /// <summary>"finalized" (default: fee earned when billed) or "paid" (earned when the patient's share is fully paid).</summary>
    public const string TriggerSetting = "doctorfees.accrual.trigger";

    /// <summary>
    /// The s.194J rate on professional fees for a doctor with a PAN, when set; otherwise the year's rate in
    /// <c>ProfessionalFeeTds</c> (10 %). The threshold and the 20 % without a PAN (s.206AA) apply either way.
    /// </summary>
    public const string TdsSetting = "doctorfees.tds.percent";

    internal async Task<bool> AccruesOnPaymentAsync(Guid facilityId, CancellationToken ct) =>
        string.Equals(await settings.GetAsync<string>(TriggerSetting, facilityId, ct), "paid", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Accrues the doctors' shares of a finalized bill (idempotent per bill line: a line accrues again only once its
    /// accrual was reversed in full, as when a bill paid, then owing again, is paid again). A line's share is of what is
    /// left of it, pro rata: less what returns of it on the bill took back and what credit notes issued since took off it
    /// (<see cref="LeftOfLinesAsync"/>), so a bill credited before it is paid accrues what it came to. Does not save.
    /// </summary>
    internal async Task AccrueAsync(Bill bill, CancellationToken ct)
    {
        if (bill.BillNumber is null)
        {
            return;
        }

        var lines = bill.Lines.Where(l => l.PractitionerId is not null && l.TaxableAmount > 0).ToList();
        if (lines.Count == 0)
        {
            return;
        }

        var lineIds = lines.Select(l => l.Id).ToList();
        // Every accrual of these lines, with what was taken off it since, saved or about to be.
        var entries = (await db.Set<DoctorFeeAccrual>().IgnoreQueryFilters().AsNoTracking()
                .Where(a => lineIds.Contains(a.BillLineId))
                .Select(a => new FeeEntry(a.Id, a.BillLineId, a.ReversalOfId, a.Occurrence, a.ShareAmount))
                .ToListAsync(ct))
            .Concat(db.Set<DoctorFeeAccrual>().Local.Where(a => lineIds.Contains(a.BillLineId))
                .Select(a => new FeeEntry(a.Id, a.BillLineId, a.ReversalOfId, a.Occurrence, a.ShareAmount)))
            .DistinctBy(e => e.Id)
            .ToList();
        // A line is accrued while an accrual of it stands: the accrual and what was taken off it since (credits, a reversal:
        // the entries of its line and occurrence) have not come to nothing.
        var accrued = entries.GroupBy(e => (e.BillLineId, e.Occurrence))
            .Where(g => g.Any(e => e.ReversalOfId is null) && g.Sum(e => e.ShareAmount) != 0m)
            .Select(g => g.Key.BillLineId)
            .ToHashSet();
        var lastOccurrence = entries.Where(e => e.ReversalOfId is null).GroupBy(e => e.BillLineId).ToDictionary(g => g.Key, g => g.Max(e => e.Occurrence));
        // Where fees are earned on payment, money written off was never collected: it comes off the shares too.
        var left = await LeftOfLinesAsync(bill, await AccruesOnPaymentAsync(bill.FacilityId, ct), ct);

        var practitionerIds = lines.Select(l => l.PractitionerId!.Value).Distinct().ToList();
        var rules = (await db.Set<DoctorShareRule>().AsNoTracking()
                .Where(r => r.IsActive && (r.PractitionerId == null || practitionerIds.Contains(r.PractitionerId.Value)))
                .ToListAsync(ct))
            .Select(r => r.ToView())
            .ToList();
        var today = BillingTime.Today(time);

        foreach (var line in lines.Where(l => !accrued.Contains(l.Id)))
        {
            var practitionerId = line.PractitionerId!.Value;
            var serviceDate = BillingTime.LocalDate(line.ServiceDate);
            var share = DoctorShareCalculator.Calculate(
                rules, new ShareLine(practitionerId, line.ServiceItemId, line.Category, bill.PayerType, line.Quantity, line.TaxableAmount, serviceDate));
            var kept = left.GetValueOrDefault(line.Id, 1m);
            var amount = Money.Round(share.Amount * kept);
            if (share.Rule is null || amount <= 0)
            {
                continue;
            }

            db.Add(new DoctorFeeAccrual
            {
                FacilityId = bill.FacilityId,
                PractitionerId = practitionerId,
                BillId = bill.Id,
                BillLineId = line.Id,
                BillNumber = bill.BillNumber,
                PatientId = bill.PatientId,
                ServiceItemId = line.ServiceItemId,
                ServiceCode = line.ServiceCode,
                Description = line.Description,
                Category = line.Category,
                PayerType = bill.PayerType,
                ServiceDate = serviceDate,
                AccruedOn = today,
                BasisAmount = Money.Round(line.TaxableAmount * kept),
                RuleId = share.Rule.Id,
                Method = share.Rule.Method,
                Rate = share.Rule.Value,
                ShareAmount = amount,
                Status = AccrualStatus.Accrued,
                Occurrence = lastOccurrence.GetValueOrDefault(line.Id) + 1,
            });
        }
    }

    /// <summary>
    /// Brings the doctors' shares of <paramref name="bill"/> in line with what is left of its lines once a credit note is
    /// issued on it (a correction, the payer's credit, or the credit of returns; a write-off is a bad debt and leaves them
    /// as they are): each standing accrual is taken down pro rata to what was credited off its line
    /// (<see cref="LeftOfLinesAsync"/>), by a dated negative entry against it, so the Tally journal follows and a share
    /// already paid out is recovered from the doctor's next payout. Run after the note is staged; does not save.
    /// </summary>
    internal async Task FollowCreditsAsync(Bill bill, CancellationToken ct)
    {
        var lines = bill.Lines.Where(l => l.PractitionerId is not null && l.TaxableAmount > 0).ToDictionary(l => l.Id);
        if (lines.Count == 0)
        {
            return;
        }

        var lineIds = lines.Keys.ToList();
        var entries = await db.Set<DoctorFeeAccrual>().IgnoreQueryFilters().Where(a => lineIds.Contains(a.BillLineId)).ToListAsync(ct);
        entries.AddRange(db.Set<DoctorFeeAccrual>().Local.Where(a => lineIds.Contains(a.BillLineId) && !entries.Contains(a)));
        var left = await LeftOfLinesAsync(bill, await AccruesOnPaymentAsync(bill.FacilityId, ct), ct);
        var today = BillingTime.Today(time);
        foreach (var chain in Chains(entries).Where(c => c.Standing != 0m && c.Original.BasisAmount > 0m))
        {
            // The share as accrued was of what was left of the line then; it is now of what is left of it, at the same rate.
            var basis = Money.Round(lines[chain.Original.BillLineId].TaxableAmount * left.GetValueOrDefault(chain.Original.BillLineId, 1m));
            var change = Money.Round(chain.Original.ShareAmount * basis / chain.Original.BasisAmount) - chain.Standing;
            if (change != 0m)
            {
                db.Add(Against(chain, $"Credited: {chain.Original.Description}", basis - chain.Basis, change, AccrualStatus.Accrued, today));
            }
        }
    }

    /// <summary>
    /// What is left of each of the bill's lines, as a fraction of it: less what returns of it on the bill took back and
    /// what credit notes issued on it credited. A credit note that names no services (on a bill without GST) is taken off
    /// all of them alike, in proportion to what is left of each; so is a write-off when <paramref name="writeOffs"/> (fees
    /// earned on payment: money written off was never collected), and otherwise it is left aside (fees earned on the bill).
    /// </summary>
    private async Task<Dictionary<Guid, decimal>> LeftOfLinesAsync(Bill bill, bool writeOffs, CancellationToken ct)
    {
        var lineIds = bill.Lines.Select(l => l.Id).ToList();
        var credited = (await db.Set<CreditNoteLine>().AsNoTracking()
                .Where(l => lineIds.Contains(l.BillLineId))
                .Select(l => new { l.Id, l.BillLineId, l.Amount })
                .ToListAsync(ct))
            .Concat(db.Set<CreditNoteLine>().Local.Where(l => lineIds.Contains(l.BillLineId)).Select(l => new { l.Id, l.BillLineId, l.Amount }))
            .DistinctBy(l => l.Id)
            .GroupBy(l => l.BillLineId)
            .ToDictionary(g => g.Key, g => g.Sum(l => l.Amount));

        // Credit notes of the bill that name no services: saved, or issued in this unit of work.
        var unnamed = (await db.Set<CreditNote>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
                .Where(c => c.BillId == bill.Id && (writeOffs || c.Kind != CreditNoteKind.WriteOff) && !db.Set<CreditNoteLine>().Any(l => l.CreditNoteId == c.Id))
                .Select(c => new { c.Id, c.Amount })
                .ToListAsync(ct))
            .Concat(db.Set<CreditNote>().Local.Where(c => c.BillId == bill.Id && (writeOffs || c.Kind != CreditNoteKind.WriteOff) && c.Lines.Count == 0)
                .Select(c => new { c.Id, c.Amount }))
            .DistinctBy(c => c.Id)
            .Sum(c => c.Amount);

        // Returns on the bill itself, each taken back from the line that charged it: the charge it names, else a line of the
        // same service at the same price and rate with enough left to take it (as the e-invoice nets them, BillEInvoiceLines).
        var returned = new Dictionary<Guid, decimal>();
        var returns = bill.Lines.Where(l => l.Quantity < 0m || l.NetAmount < 0m).ToList();
        if (returns.Count > 0)
        {
            var chargeIds = returns.Select(l => l.ChargeId).ToList();
            var returnOf = await db.Set<Charge>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
                .Where(c => chargeIds.Contains(c.Id) && c.ReturnOfChargeId != null)
                .ToDictionaryAsync(c => c.Id, c => c.ReturnOfChargeId!.Value, ct);
            foreach (var line in returns)
            {
                var sale = (returnOf.TryGetValue(line.ChargeId, out var soldCharge) ? bill.Lines.FirstOrDefault(l => l.ChargeId == soldCharge && l.NetAmount > 0m) : null)
                           ?? bill.Lines.FirstOrDefault(l => l.NetAmount > 0m && l.ServiceItemId == line.ServiceItemId && l.UnitPrice == line.UnitPrice
                                                             && l.TaxRate == line.TaxRate && l.NetAmount - returned.GetValueOrDefault(l.Id) + line.NetAmount >= 0m);
                if (sale is not null)
                {
                    returned[sale.Id] = returned.GetValueOrDefault(sale.Id) - line.NetAmount;
                }
            }
        }

        var lineLeft = bill.Lines.Where(l => l.NetAmount > 0m)
            .ToDictionary(l => l.Id, l => Math.Clamp(1m - ((credited.GetValueOrDefault(l.Id) + returned.GetValueOrDefault(l.Id)) / l.NetAmount), 0m, 1m));
        var value = bill.Lines.Where(l => l.NetAmount > 0m).Sum(l => l.NetAmount * lineLeft[l.Id]);
        var kept = unnamed <= 0m ? 1m : value > 0m ? Math.Clamp(1m - (unnamed / value), 0m, 1m) : 0m;
        return lineLeft.ToDictionary(s => s.Key, s => s.Value * kept);
    }

    /// <summary>
    /// The accruals among <paramref name="entries"/>, each with what was taken off it since (credits, a reversal), which
    /// carry its line and occurrence: each names the one before it (<see cref="DoctorFeeAccrual.ReversalOfId"/>, unique),
    /// so the next names the last.
    /// </summary>
    private static List<FeeChain> Chains(IEnumerable<DoctorFeeAccrual> entries) =>
        entries.GroupBy(e => (e.BillLineId, e.Occurrence))
            .Select(g => g.ToList())
            .Where(g => g.Any(e => e.ReversalOfId is null))
            .Select(g =>
            {
                var original = g.First(e => e.ReversalOfId is null);
                var taken = g.Where(e => e.ReversalOfId is not null).ToList();
                var named = taken.Select(e => e.ReversalOfId!.Value).ToHashSet();
                return new FeeChain(original, taken, taken.FirstOrDefault(e => !named.Contains(e.Id)) ?? original);
            })
            .ToList();

    /// <summary>An entry taken off <paramref name="chain"/>'s accrual (or added back), naming its last entry, dated <paramref name="on"/>.</summary>
    private static DoctorFeeAccrual Against(FeeChain chain, string description, decimal basis, decimal share, AccrualStatus status, DateOnly on)
    {
        var original = chain.Original;
        return new DoctorFeeAccrual
        {
            FacilityId = original.FacilityId,
            PractitionerId = original.PractitionerId,
            BillId = original.BillId,
            BillLineId = original.BillLineId,
            BillNumber = original.BillNumber,
            PatientId = original.PatientId,
            ServiceItemId = original.ServiceItemId,
            ServiceCode = original.ServiceCode,
            Description = description.Length <= 300 ? description : description[..300],
            Category = original.Category,
            PayerType = original.PayerType,
            ServiceDate = original.ServiceDate,
            AccruedOn = on,
            BasisAmount = basis,
            RuleId = original.RuleId,
            Method = original.Method,
            Rate = original.Rate,
            ShareAmount = share,
            Status = status,
            ReversalOfId = chain.Last.Id,
            Occurrence = original.Occurrence,
        };
    }

    /// <summary>
    /// Reverses what stands of the accruals of a cancelled bill (or one owing again) with dated negative entries, so the
    /// Tally journal reverses too. An accrual none of whose entries went into a payout cancels out with them; otherwise what
    /// stands is recovered from the doctor's next payout.
    /// </summary>
    internal async Task ReverseAsync(Guid billId, CancellationToken ct)
    {
        var entries = await db.Set<DoctorFeeAccrual>().IgnoreQueryFilters().Where(a => a.BillId == billId).ToListAsync(ct);
        var today = BillingTime.Today(time);
        foreach (var chain in Chains(entries).Where(c => c.Standing != 0m))
        {
            var unpaid = chain.Entries.All(e => e.Status == AccrualStatus.Accrued && e.PayoutId == null);
            db.Add(Against(chain, $"Reversal: {chain.Original.Description}", -chain.Basis, -chain.Standing, unpaid ? AccrualStatus.Reversed : AccrualStatus.Accrued, today));
            if (unpaid)
            {
                foreach (var entry in chain.Entries)
                {
                    entry.Status = AccrualStatus.Reversed;
                }
            }
        }
    }

    /// <summary>
    /// Saves a sharing rule (maker-checker): its notes at once, and its terms only when a second person approves them
    /// (<see cref="ShareRuleApprovals"/>). A new rule is saved with the terms asked, out of use until they are approved.
    /// </summary>
    public async Task<Result<SavedShareRule>> SaveRuleAsync(Guid? id, SaveShareRuleRequest request, CancellationToken ct)
    {
        if (request.PractitionerId is { } practitionerId && !await db.Set<Practitioner>().AnyAsync(p => p.Id == practitionerId, ct))
        {
            return Error.Field("practitionerId", "Choose a practitioner.");
        }

        if (request.ServiceItemId is { } serviceItemId && !await db.Set<ServiceItem>().AnyAsync(s => s.Id == serviceItemId, ct))
        {
            return Error.Field("serviceItemId", "Choose a service.");
        }

        var asked = ShareRuleTerms.Of(request);
        DoctorShareRule rule;
        ShareRuleTerms before;
        if (id is { } existingId)
        {
            var found = await db.Set<DoctorShareRule>().FirstOrDefaultAsync(r => r.Id == existingId, ct);
            if (found is null)
            {
                return Error.NotFound(nameof(DoctorShareRule), existingId);
            }

            db.SetExpectedVersion(found, request.Version ?? 0);
            rule = found;
            before = ShareRuleTerms.Of(found);
        }
        else
        {
            rule = new DoctorShareRule();
            before = asked.OutOfUse();
            before.ApplyTo(rule);
            db.Add(rule);
        }

        rule.Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim();
        if (asked == before)
        {
            await db.SaveChangesAsync(ct);
            return new SavedShareRule(rule.Id, null);
        }

        // One change of a rule waits at a time: saving what already waits does not ask twice, and another change is refused.
        if (id is not null && (await ruleApprovals.PendingAsync([rule.Id], ct)).GetValueOrDefault(rule.Id) is { } waiting)
        {
            if (waiting.Asked != asked)
            {
                return Error.Conflict("approval.already_requested", "A change of this rule is already waiting for approval. Withdraw it, or wait for its decision, before asking for another.");
            }

            await db.SaveChangesAsync(ct);
            return new SavedShareRule(rule.Id, null);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.SaveChangesAsync(ct);
        var requested = await ruleApprovals.AskAsync(rule, before, asked, id is null, request.Reason, ct);
        if (requested.IsFailure)
        {
            return requested.Error!;
        }

        await transaction.CommitAsync(ct);
        return new SavedShareRule(rule.Id, requested.Value);
    }

    /// <summary>
    /// Deletes a rule out of use, which shares nothing, at once. A rule in use is not deleted: taking it out of use, which a
    /// second person approves, comes first.
    /// </summary>
    public async Task<Result> DeleteRuleAsync(Guid id, CancellationToken ct)
    {
        var rule = await db.Set<DoctorShareRule>().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (rule is null)
        {
            return Error.NotFound(nameof(DoctorShareRule), id);
        }

        if (rule.IsActive)
        {
            return Error.Conflict("doctorfees.rule_in_use",
                "A rule in use is not deleted: ask to take it out of use, which a second person approves, and delete it then.");
        }

        db.Remove(rule);
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    /// <summary>Closes the period for a doctor: unpaid accruals in it are locked into a draft payout.</summary>
    public async Task<Result<Guid>> CreatePayoutAsync(CreatePayoutRequest request, CancellationToken ct)
    {
        if (currentUser.FacilityId is not { } facilityId)
        {
            return BillingDb.FacilityRequired;
        }

        if (!await db.Set<Practitioner>().AnyAsync(p => p.Id == request.PractitionerId, ct))
        {
            return Error.Field("practitionerId", "Choose a practitioner.");
        }

        var accruals = await db.Set<DoctorFeeAccrual>()
            .Where(a => a.PractitionerId == request.PractitionerId && a.Status == AccrualStatus.Accrued && a.PayoutId == null
                        && a.AccruedOn >= request.PeriodFrom && a.AccruedOn <= request.PeriodTo)
            .ToListAsync(ct);
        if (accruals.Count == 0)
        {
            return Error.Rule("doctorfees.nothing_to_pay", "There are no unpaid fees for this doctor in the period.");
        }

        var deductions = request.Deductions ?? [];
        var gross = Money.Round(accruals.Sum(a => a.ShareAmount));
        var tdsRate = await settings.GetAsync<decimal?>(TdsSetting, facilityId, ct);
        var fee = await tax.PayoutTdsAsync(request.PractitionerId, gross, tdsRate, request.TdsPercent, BillingTime.Today(time), ct);
        if (fee.IsFailure)
        {
            return fee.Error!;
        }

        var deducted = Money.Round(Math.Max(0, deductions.Sum(d => d.Amount)));
        var amounts = new PayoutAmounts(gross, deducted, fee.Value.Tax.RatePercent, fee.Value.Tax.Tds, gross - fee.Value.Tax.Tds - deducted);
        if (amounts.Net < 0)
        {
            return Error.Rule("doctorfees.negative_payout", "Deductions and TDS exceed the fees of this period.");
        }

        await using var transaction = await db.BeginOwnedTransactionAsync(ct);
        var payout = new DoctorPayout
        {
            FacilityId = facilityId,
            PayoutNumber = await numbers.NextAsync(BillingNumberSeries.DoctorPayout, facilityId, ct),
            PractitionerId = request.PractitionerId,
            PeriodFrom = request.PeriodFrom,
            PeriodTo = request.PeriodTo,
            Status = PayoutStatus.Draft,
            Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim(),
            Deductions = deductions.Select(d => new DoctorPayoutDeduction { Description = d.Description.Trim(), Amount = Money.Round(d.Amount) }).ToList(),
        };
        payout.ApplyAmounts(amounts);
        payout.TdsBasis = fee.Value.Tax.Basis;
        payout.TdsRemark = fee.Value.Tax.Remark;
        payout.TdsPanCipher = fee.Value.PanCipher;
        db.Add(payout);
        foreach (var accrual in accruals)
        {
            accrual.Status = AccrualStatus.InPayout;
            accrual.PayoutId = payout.Id;
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return payout.Id;
    }

    public async Task<Result> ApprovePayoutAsync(Guid id, uint version, CancellationToken ct)
    {
        var payout = await db.Set<DoctorPayout>().FirstOrDefaultAsync(p => p.Id == id, ct);
        if (payout is null)
        {
            return Error.NotFound(nameof(DoctorPayout), id);
        }

        if (currentUser.UserId is not { } approverId)
        {
            return BillingDb.SignInRequired;
        }

        db.SetExpectedVersion(payout, version);

        // Approval credits the fees to the doctor (Form 26Q's date): the year its TDS was worked out for must be that one.
        // Checked before the payout is approved, so a refusal leaves it as it was.
        if (payout.Status == PayoutStatus.Draft
            && DoctorTaxService.CreditYearMatches(payout.PayoutNumber, BillingTime.LocalDate(payout.CreatedAt), BillingTime.Today(time)) is { IsFailure: true } year)
        {
            return year;
        }

        var approved = payout.Approve(approverId, time.GetUtcNow());
        if (approved.IsFailure)
        {
            return approved;
        }

        await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    public async Task<Result> PayPayoutAsync(Guid id, PayPayoutRequest request, CancellationToken ct)
    {
        var payout = await db.Set<DoctorPayout>().FirstOrDefaultAsync(p => p.Id == id, ct);
        if (payout is null)
        {
            return Error.NotFound(nameof(DoctorPayout), id);
        }

        db.SetExpectedVersion(payout, request.Version);
        var paid = payout.MarkPaid(request.Mode, request.Reference, time.GetUtcNow());
        if (paid.IsFailure)
        {
            return paid;
        }

        foreach (var accrual in await db.Set<DoctorFeeAccrual>().Where(a => a.PayoutId == payout.Id).ToListAsync(ct))
        {
            accrual.Status = AccrualStatus.Paid;
        }

        audit.Add(new AuditEntry(AuditCategories.Data, "doctorfees.payout.paid", $"Paid doctor payout {payout.PayoutNumber}: net ₹{Money.FormatInr(payout.NetAmount)}")
        {
            EntityType = nameof(DoctorPayout),
            EntityId = payout.Id.ToString(),
            Severity = AuditSeverity.Warning,
        });
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    /// <summary>Deletes a draft payout and returns its accruals to the unpaid pool.</summary>
    public async Task<Result> DiscardPayoutAsync(Guid id, uint version, CancellationToken ct)
    {
        var payout = await db.Set<DoctorPayout>().Include(p => p.Deductions).FirstOrDefaultAsync(p => p.Id == id, ct);
        if (payout is null)
        {
            return Error.NotFound(nameof(DoctorPayout), id);
        }

        if (payout.Status != PayoutStatus.Draft)
        {
            return Error.Rule("doctorfees.payout_not_draft", "Only draft payouts can be discarded.");
        }

        db.SetExpectedVersion(payout, version);
        foreach (var accrual in await db.Set<DoctorFeeAccrual>().Where(a => a.PayoutId == payout.Id).ToListAsync(ct))
        {
            accrual.Status = AccrualStatus.Accrued;
            accrual.PayoutId = null;
        }

        db.Remove(payout);
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    /// <summary>An accrual of a bill line, or an entry taken off one, as far as accruing it again needs.</summary>
    private sealed record FeeEntry(Guid Id, Guid BillLineId, Guid? ReversalOfId, int Occurrence, decimal ShareAmount);

    /// <summary>An accrual, what was taken off it since (oldest first), and the last of them, which the next names.</summary>
    private sealed record FeeChain(DoctorFeeAccrual Original, IReadOnlyList<DoctorFeeAccrual> Taken, DoctorFeeAccrual Last)
    {
        public IEnumerable<DoctorFeeAccrual> Entries => Taken.Prepend(Original);

        /// <summary>What the doctor's share of the line stands at.</summary>
        public decimal Standing => Original.ShareAmount + Taken.Sum(e => e.ShareAmount);

        public decimal Basis => Original.BasisAmount + Taken.Sum(e => e.BasisAmount);
    }
}

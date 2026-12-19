using System.Globalization;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.Pharmacy.Domain;

public enum SaleType
{
    /// <summary>Dispensed against an e-prescription from the queue (or a refill).</summary>
    Prescription = 0,

    /// <summary>Counter sale: OTC, or against an outside (paper) prescription.</summary>
    Counter,
}

/// <summary>
/// Pharmacy GST invoice (PH-01/02, MB-06). The pharmacy runs its own counter billing: items carry the batch,
/// expiry and MRP actually handed over, GST is split CGST/SGST, and payments may be split across cash, card,
/// UPI and credit. Invoices are immutable; corrections are same-day cancellation or a sales return.
/// </summary>
public sealed class PharmacySale : AuditableEntity, IFacilityScoped
{
    public Guid FacilityId { get; set; }
    public string InvoiceNumber { get; set; } = string.Empty;
    public SaleType Type { get; set; }
    public Guid StoreId { get; set; }
    public Guid? PatientId { get; set; }
    public string? CustomerName { get; set; }
    public string? CustomerPhone { get; set; }
    public Guid? QueueEntryId { get; set; }
    public Guid? PrescriptionId { get; set; }

    /// <summary>
    /// The out-patient visit whose prescription the sale dispenses (SRS OPW-05): the visit's pharmacy bill. Null for a counter
    /// sale, a refill, and a sale made before sales named their visit.
    /// </summary>
    public Guid? VisitId { get; set; }

    public string? PrescriptionNumber { get; set; }
    public Guid? PractitionerId { get; set; }
    public string? PrescriberName { get; set; }
    public string? PrescriberRegistrationNumber { get; set; }

    /// <summary>The date written on an outside prescription sold against at the counter: the paper the sale is matched to.</summary>
    public DateOnly? PrescriptionDate { get; set; }

    /// <summary>The time the sale was made: for a sale written on paper during a downtime, the time on the paper.</summary>
    public DateTimeOffset SoldAt { get; set; }

    /// <summary>
    /// When a sale written on paper during a downtime was entered into HC360, under the downtime number on the paper
    /// (<see cref="InvoiceNumber"/>); <c>null</c> for a sale made on the screen at the time. <see cref="SoldAt"/> is the
    /// time on the paper.
    /// </summary>
    public DateTimeOffset? EnteredFromPaperAt { get; set; }

    public bool IsBackEntered => EnteredFromPaperAt is not null;

    /// <summary>
    /// Dates the sale at the time on the paper and marks it as entered from paper at <paramref name="enteredAt"/>. A paper of
    /// an earlier day belongs to that day's day book, which may have gone to Tally already: <see cref="DayBookEntryBackdated"/>
    /// is raised, and Billing sends the day again when it went. A paper of today needs nothing: tonight's post sends it.
    /// </summary>
    public void EnterFromPaper(DateTimeOffset paperAt, DateTimeOffset enteredAt)
    {
        SoldAt = paperAt;
        EnteredFromPaperAt = enteredAt;
        if (HospitalClock.ToLocalDate(paperAt) < HospitalClock.ToLocalDate(enteredAt))
        {
            Raise(new DayBookEntryBackdated(FacilityId, HospitalClock.ToLocalDate(paperAt), "pharmacy.sale", InvoiceNumber));
        }
    }

    /// <summary>
    /// What a register line of a sale entered from paper says about it, or <c>null</c> for a sale made at the time. The
    /// controlled-drug register is bound and in order: a line is dated when it is written, so the time on the paper goes in the remark.
    /// </summary>
    public string? RegisterRemark => EnteredFromPaperAt is null
        ? null
        : string.Create(CultureInfo.InvariantCulture, $"Entered from the paper sale of {HospitalClock.ToLocalTime(SoldAt):d MMM yyyy HH:mm} IST, invoice {InvoiceNumber}");

    public Guid? SoldByUserId { get; set; }
    public string? CounsellingNotes { get; set; }
    public decimal DiscountPercent { get; set; }

    /// <summary>
    /// Why the medicines are given free of cost by law: the visit's reason (the victim of a sexual offence or an acid
    /// attack, BNSS 2023 s.397, and the MLC entry). Every line comes to nothing and no payment is taken; <c>null</c> for a
    /// sale paid as usual.
    /// </summary>
    public string? FreeTreatmentReason { get; set; }
    public decimal GrossAmount { get; private set; }
    public decimal DiscountAmount { get; private set; }
    public decimal TaxableAmount { get; private set; }
    public decimal CgstAmount { get; private set; }
    public decimal SgstAmount { get; private set; }

    /// <summary>GST on goods delivered in another state (<see cref="IsInterState"/>).</summary>
    public decimal IgstAmount { get; private set; }

    public decimal RoundOff { get; private set; }
    public decimal NetAmount { get; private set; }
    public decimal PaidAmount { get; private set; }
    public decimal DueAmount { get; private set; }
    public decimal ReturnedAmount { get; private set; }
    public decimal RefundedAmount { get; private set; }
    public SaleStatus Status { get; private set; }
    public DateTimeOffset? CancelledAt { get; private set; }
    public string? CancelReason { get; private set; }
    public List<PharmacySaleItem> Items { get; set; } = [];
    public List<PharmacyPayment> Payments { get; set; } = [];

    /// <summary>
    /// The pharmacy's own GSTIN the invoice is issued under (<see cref="PharmacyGstRegistration"/>), stamped when the sale is
    /// made on or after the day the pharmacy's registration applies; null for an invoice issued under the hospital's GSTIN,
    /// as every invoice before that day was. Its returns are credit notes of the same GSTIN.
    /// </summary>
    public string? SellerGstin { get; private set; }

    /// <summary>The legal name of the pharmacy's registration, as the invoice prints it; null under the hospital's GSTIN.</summary>
    public string? SellerLegalName { get; private set; }

    /// <summary>The name the pharmacy trades under, printed above its legal name when they differ.</summary>
    public string? SellerTradeName { get; private set; }

    /// <summary>Issued under the pharmacy's own GSTIN, not the hospital's.</summary>
    public bool IsPharmacyGstin => SellerGstin is not null;

    /// <summary>
    /// Stamps the registration the invoice is issued under, from its sale date: the pharmacy's once its GSTIN applies
    /// (<paramref name="seller"/>), else the hospital's (null). Set once, as the sale is made, and never rewritten.
    /// </summary>
    public void IssueUnder(PharmacySeller? seller)
    {
        SellerGstin = seller?.Gstin;
        SellerLegalName = seller?.LegalName;
        SellerTradeName = seller?.TradeName;
    }

    /// <summary>A registered buyer (B2B): the GSTIN and legal name the tax invoice is made out to.</summary>
    public string? BuyerGstin { get; private set; }

    public string? BuyerLegalName { get; private set; }

    /// <summary>The buyer's address with its PIN code, which the e-invoice needs.</summary>
    public string? BuyerAddress { get; private set; }

    /// <summary>The state of supply as its GST code: where the goods are delivered (the counter's own state when handed over there).</summary>
    public string? PlaceOfSupply { get; private set; }

    public bool IsInterState { get; private set; }

    /// <summary>
    /// The buyer and the place of supply, before the items are priced: goods handed over at the counter are supplied in
    /// the facility's state; goods dispatched to another state are an inter-state supply, taxed as IGST.
    /// </summary>
    public void SetSupply(string? buyerGstin, string? buyerLegalName, string? facilityState, string? deliveryState, string? buyerAddress = null)
    {
        BuyerGstin = buyerGstin;
        BuyerLegalName = buyerLegalName;
        BuyerAddress = buyerAddress;
        PlaceOfSupply = deliveryState ?? facilityState;
        IsInterState = deliveryState is not null && facilityState is not null && deliveryState != facilityState;
    }

    /// <summary>Totals the priced items and records the payment split taken at the counter.</summary>
    public Result Complete(IReadOnlyList<SalePayment> payments, bool creditAllowed, DateTimeOffset now, Guid? userId)
    {
        if (Items.Count == 0)
        {
            return Error.Rule("sale.empty", "Nothing was sold.");
        }

        var totals = SalePricing.Total(Items.Select(i => new SaleLinePrice(i.GrossAmount, i.DiscountAmount, i.TaxableAmount, i.CgstAmount, i.SgstAmount, i.NetAmount, i.IgstAmount)));
        var settled = SalePricing.Settle(totals.Net, payments, creditAllowed);
        if (settled.IsFailure)
        {
            return settled.Error!;
        }

        GrossAmount = totals.Gross;
        DiscountAmount = totals.Discount;
        TaxableAmount = totals.Taxable;
        CgstAmount = totals.Cgst;
        SgstAmount = totals.Sgst;
        IgstAmount = totals.Igst;
        RoundOff = totals.RoundOff;
        NetAmount = totals.Net;
        PaidAmount = settled.Value.Paid;
        DueAmount = settled.Value.Due;
        Status = settled.Value.Status;
        foreach (var payment in payments)
        {
            Payments.Add(new PharmacyPayment
            {
                PharmacySaleId = Id,
                Mode = payment.Mode,
                Amount = payment.Amount,
                Reference = payment.Reference?.Trim(),
                TerminalSaleId = payment.TerminalSaleId,
                ReceivedAt = now,
                ReceivedByUserId = userId,
            });
        }

        return Result.Success();
    }

    /// <summary>Collects an outstanding (credit) balance later; <paramref name="terminalSaleId"/> is the terminal sale a card or UPI payment was taken on.</summary>
    public Result CollectPayment(PaymentMode mode, decimal amount, string? reference, DateTimeOffset now, Guid? userId, Guid? terminalSaleId = null)
    {
        if (Status == SaleStatus.Cancelled)
        {
            return Error.Rule("sale.cancelled", $"Invoice {InvoiceNumber} is cancelled.");
        }

        if (mode == PaymentMode.Credit)
        {
            return Error.Field("mode", "Collect the balance in cash, card or UPI.");
        }

        if (amount <= 0 || amount > DueAmount)
        {
            return Error.Rule("payment.exceeds_due", $"The balance due on {InvoiceNumber} is Rs.{Money.FormatInr(DueAmount)}.");
        }

        Payments.Add(new PharmacyPayment { PharmacySaleId = Id, Mode = mode, Amount = amount, Reference = reference?.Trim(), TerminalSaleId = terminalSaleId, ReceivedAt = now, ReceivedByUserId = userId });
        PaidAmount += amount;
        DueAmount -= amount;
        Status = SalePricing.StatusFor(PaidAmount, DueAmount);
        return Result.Success();
    }

    /// <summary>
    /// Tells the visit's journey that this invoice of its medicines is settled (SRS OPW-06, <see cref="VisitBillSettled"/>):
    /// nothing is left due, or it is left on credit to the payer the visit is on (<paramref name="payerCovers"/>: an insurer, a
    /// corporate or a government scheme verified at check-in). Nothing for a sale of no visit, a cancelled one, or one with a
    /// balance the patient still owes.
    /// </summary>
    public void SettleForVisit(bool payerCovers, Guid? userId, DateTimeOffset now)
    {
        if (VisitId is not { } visitId || PatientId is not { } patientId || Status == SaleStatus.Cancelled)
        {
            return;
        }

        VisitBillSettlement? settlement = DueAmount <= 0 ? VisitBillSettlement.Paid : payerCovers ? VisitBillSettlement.OnPayerCredit : null;
        if (settlement is { } settled)
        {
            Raise(new VisitBillSettled(visitId, patientId, FacilityId, OutpatientBill.Pharmacy, Id, InvoiceNumber, NetAmount, settled, userId, now));
        }
    }

    /// <summary>
    /// Whether <paramref name="userId"/> sold this invoice or took money on it. No one cancels it or pays it back on their
    /// own word (separation of duties): whoever sold it, or took its payment, neither asks nor approves.
    /// </summary>
    public bool HandledBy(Guid? userId) =>
        userId is { } user && (SoldByUserId == user || Payments.Any(p => !p.IsRefund && p.Mode != PaymentMode.Credit && p.ReceivedByUserId == user));

    /// <summary>What is left of the invoice to give back: what was paid and not paid back yet, and what is still due.</summary>
    public decimal ReturnableAmount => PaidAmount - RefundedAmount + DueAmount;

    /// <summary>
    /// Works out a return before anything changes: each line's refund, whether it goes back on the shelf (only unexpired
    /// stock is restocked), what is set against the balance due and how the rest is paid back (<see cref="SaleRefunds"/>).
    /// Each line comes back at its own share, and the invoice's rounding to the rupee is the return's round-off
    /// (<see cref="SalePricing.ReturnRoundOff"/>): a return of everything still out gives back what is left of it, and no
    /// return gives back more than is left (<see cref="ReturnableAmount"/>).
    /// </summary>
    public Result<SaleReturnPlan> PlanReturn(IReadOnlyList<ReturnInput> lines, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (Status == SaleStatus.Cancelled)
        {
            return Error.Rule("sale.cancelled", $"Invoice {InvoiceNumber} is cancelled.");
        }

        var planned = new List<SaleReturnPlanLine>();
        foreach (var input in lines)
        {
            var item = Items.FirstOrDefault(i => i.Id == input.LineId);
            if (item is null)
            {
                return Error.NotFound(nameof(PharmacySaleItem), input.LineId);
            }

            var refund = item.RefundFor(input.Quantity);
            if (refund.IsFailure)
            {
                return refund.Error!;
            }

            var expired = item.ExpiryDate is { } expiry && expiry < today;
            planned.Add(new SaleReturnPlanLine(item, input.Quantity, refund.Value, input.Restock && !expired, expired));
        }

        var everything = planned.Count > 0 && Items.All(i => i.ReturnableQuantity == planned.Where(l => l.Item.Id == i.Id).Sum(l => l.Quantity));
        var own = planned.Sum(l => l.Refund);
        var roundOff = SalePricing.ReturnRoundOff(own, ReturnableAmount, everything);
        var total = own + roundOff;
        var againstDue = Math.Min(total, DueAmount);
        return new SaleReturnPlan(planned, total, againstDue, SaleRefunds.Plan(Payments, total - againstDue), roundOff);
    }

    /// <summary>
    /// Books a sales return worth <paramref name="refund"/>: it first reduces any balance still due (a credit note), the rest
    /// is paid back the way it was paid (<see cref="SaleRefunds"/>), each part a refund against its payment. Returns what
    /// was set against the due and the parts paid back.
    /// </summary>
    public Result<(decimal AdjustedAgainstDue, IReadOnlyList<RefundPart> PaidBack)> ApplyReturn(decimal refund, DateTimeOffset now, Guid? userId)
    {
        if (Status == SaleStatus.Cancelled)
        {
            return Error.Rule("sale.cancelled", $"Invoice {InvoiceNumber} is cancelled.");
        }

        var adjusted = Math.Min(refund, DueAmount);
        var parts = SaleRefunds.Plan(Payments, refund - adjusted);
        if (parts.Sum(p => p.Amount) != refund - adjusted)
        {
            return Error.Rule("return.exceeds_paid", $"Only ₹{Money.FormatInr(PaidAmount - RefundedAmount)} paid on {InvoiceNumber} is left to pay back.");
        }

        DueAmount -= adjusted;
        ReturnedAmount += refund;
        PayBack(parts, now, userId);
        Status = SalePricing.StatusFor(PaidAmount, DueAmount);
        return (adjusted, parts);
    }

    /// <summary>Whether the invoice may still be voided: today's, not cancelled, and with nothing returned against it.</summary>
    public Result CanCancel(DateOnly today, DateOnly soldOn)
    {
        if (Status == SaleStatus.Cancelled)
        {
            return Error.Rule("sale.cancelled", $"Invoice {InvoiceNumber} is already cancelled.");
        }

        if (soldOn != today)
        {
            return Error.Rule("sale.cancel_window", "Only today's invoices can be cancelled; use a sales return for older invoices.");
        }

        return ReturnedAmount > 0 || Items.Any(i => i.ReturnedQuantity > 0)
            ? Error.Rule("sale.has_returns", "Invoices with returns cannot be cancelled.")
            : Result.Success();
    }

    /// <summary>
    /// Same-day void of an invoice with no returns: every payment taken is paid back whole, the way it was paid (a card
    /// payment to the card, never in cash), and stock goes back. Returns the parts paid back.
    /// </summary>
    public Result<IReadOnlyList<RefundPart>> Cancel(string reason, DateOnly today, DateOnly soldOn, DateTimeOffset now, Guid? userId)
    {
        var allowed = CanCancel(today, soldOn);
        if (allowed.IsFailure)
        {
            return allowed.Error!;
        }

        var parts = SaleRefunds.Plan(Payments, PaidAmount - RefundedAmount);
        PayBack(parts, now, userId);
        DueAmount = 0;
        Status = SaleStatus.Cancelled;
        CancelledAt = now;
        CancelReason = reason;
        return Result<IReadOnlyList<RefundPart>>.Ok(parts);
    }

    /// <summary>
    /// A refund against each payment, in its mode and with its reference (the sale's RRN or UTR, under which the acquirer
    /// reports the refund, so the card and UPI settlement finds it).
    /// </summary>
    private void PayBack(IReadOnlyList<RefundPart> parts, DateTimeOffset now, Guid? userId)
    {
        foreach (var part in parts)
        {
            Payments.Add(new PharmacyPayment
            {
                PharmacySaleId = Id,
                Mode = part.Mode,
                Amount = part.Amount,
                Reference = part.Reference,
                ReceivedAt = now,
                ReceivedByUserId = userId,
                IsRefund = true,
                RefundOfPaymentId = part.PaymentId,
            });
            RefundedAmount += part.Amount;
        }
    }

    /// <summary>Feeds the medication history / MAR (<see cref="MedicationDispensed"/>) for registered patients.</summary>
    public void MarkDispensed(Guid? admissionId)
    {
        if (PatientId is not { } patientId)
        {
            return;
        }

        Raise(new MedicationDispensed(
            Id, patientId, admissionId, PrescriptionId,
            Items.Select(i => new DispensedLine(i.PrescriptionLineId, i.ItemId, i.ItemName, i.BatchNumber, i.Quantity)).ToList(),
            SoldAt));
    }
}

public sealed class PharmacySaleItem : Entity
{
    public Guid PharmacySaleId { get; set; }
    public Guid ItemId { get; set; }
    public string ItemName { get; set; } = string.Empty;
    public string? GenericName { get; set; }
    public string? HsnCode { get; set; }
    public DrugSchedule Schedule { get; set; }
    public bool IsControlled { get; set; }
    public Guid BatchId { get; set; }
    public string BatchNumber { get; set; } = string.Empty;
    public DateOnly? ExpiryDate { get; set; }
    public decimal Quantity { get; set; }

    /// <summary>MRP per unit sold (GST inclusive).</summary>
    public decimal UnitMrp { get; set; }

    /// <summary>
    /// What one unit sold cost the hospital (the batch's purchase rate, excluding GST, on the day of sale). A batch's rate is
    /// re-averaged whenever more of it is received, so the cost of what was sold is kept on the line: the margin reports
    /// value the goods sold at this, and a later receipt never moves the margin of an earlier sale. Null on lines sold
    /// before it was kept; the reports then use the batch's rate.
    /// </summary>
    public decimal? UnitCost { get; set; }

    public decimal GstRate { get; set; }
    public decimal GrossAmount { get; private set; }
    public decimal DiscountAmount { get; private set; }
    public decimal TaxableAmount { get; private set; }
    public decimal CgstAmount { get; private set; }
    public decimal SgstAmount { get; private set; }
    public decimal IgstAmount { get; private set; }
    public decimal NetAmount { get; private set; }
    public decimal ReturnedQuantity { get; private set; }
    public decimal RefundedAmount { get; private set; }
    public Guid? QueueLineId { get; set; }
    public Guid? PrescriptionLineId { get; set; }
    public bool IsSubstitution { get; set; }
    public string? PrescribedDrugName { get; set; }
    public string? SubstitutionReason { get; set; }
    public bool PrescriberConsent { get; set; }

    public decimal ReturnableQuantity => Quantity - ReturnedQuantity;

    public void Price(decimal discountPercent, bool interState = false)
    {
        var price = SalePricing.PriceLine(UnitMrp, Quantity, GstRate, discountPercent, interState);
        GrossAmount = price.Gross;
        DiscountAmount = price.Discount;
        TaxableAmount = price.Taxable;
        CgstAmount = price.Cgst;
        SgstAmount = price.Sgst;
        IgstAmount = price.Igst;
        NetAmount = price.Net;
    }

    /// <summary>The refund due for returning <paramref name="quantity"/> of the line, without returning it.</summary>
    public Result<decimal> RefundFor(decimal quantity) =>
        quantity <= 0 || quantity > ReturnableQuantity
            ? Error.Rule("return.exceeds_sold", $"{ItemName}: at most {StockErrors.Format(ReturnableQuantity)} can be returned.")
            : SalePricing.RefundFor(NetAmount, Quantity, ReturnedQuantity, RefundedAmount, quantity);

    /// <summary>
    /// Returns part of the line for <paramref name="refund"/>, the refund its invoice's return worked out for it
    /// (<see cref="PharmacySale.PlanReturn"/>): the line's own share (<see cref="RefundFor"/>).
    /// </summary>
    public Result Return(decimal quantity, decimal refund)
    {
        if (quantity <= 0 || quantity > ReturnableQuantity)
        {
            return Error.Rule("return.exceeds_sold", $"{ItemName}: at most {StockErrors.Format(ReturnableQuantity)} can be returned.");
        }

        ReturnedQuantity += quantity;
        RefundedAmount += refund;
        return Result.Success();
    }
}

/// <summary>A payment (or refund) against an invoice.</summary>
public sealed class PharmacyPayment : Entity
{
    public Guid PharmacySaleId { get; set; }
    public PaymentMode Mode { get; set; }
    public decimal Amount { get; set; }
    public string? Reference { get; set; }

    /// <summary>The terminal sale a card or UPI payment was taken on (Billing's record of it); null for a payment keyed in from a slip.</summary>
    public Guid? TerminalSaleId { get; set; }

    /// <summary>The approval code the terminal reported for the payment.</summary>
    public string? ApprovalCode { get; set; }

    /// <summary>The last four digits of the card the terminal reported; never more of the number.</summary>
    public string? CardLast4 { get; set; }

    public DateTimeOffset ReceivedAt { get; set; }
    public Guid? ReceivedByUserId { get; set; }
    public bool IsRefund { get; set; }

    /// <summary>
    /// A refund: the payment it pays back (cash from the till, a card payment to the card, a UPI payment by UPI). Refunds
    /// made before refunds went back the way they were paid do not name it.
    /// </summary>
    public Guid? RefundOfPaymentId { get; set; }
}

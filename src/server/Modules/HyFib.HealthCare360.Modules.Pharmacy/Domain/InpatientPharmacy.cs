using HyFib.HealthCare360.Modules.SupplyChain.Domain;

namespace HyFib.HealthCare360.Modules.Pharmacy.Domain;

public enum WardIndentStatus
{
    Pending = 0,
    PartiallyIssued,
    Issued,
    Cancelled,
}

public enum IndentUrgency
{
    Routine = 0,

    /// <summary>Needed immediately (emergency drug, deteriorating patient); shown first at the IP counter.</summary>
    Stat,
}

/// <summary>A nurse's request for medicines/consumables for one admitted patient (PH-03 ward indent).</summary>
public sealed class WardIndent : AuditableEntity, IFacilityScoped
{
    public Guid FacilityId { get; set; }
    public string Number { get; set; } = string.Empty;
    public Guid PatientId { get; set; }
    public Guid AdmissionId { get; set; }
    public Guid? VisitId { get; set; }
    public string? WardName { get; set; }
    public string? BedLabel { get; set; }
    public IndentUrgency Urgency { get; set; }
    public WardIndentStatus Status { get; private set; }
    public Guid? RaisedByUserId { get; set; }
    public DateTimeOffset RaisedAt { get; set; }
    public Guid? PrescriptionId { get; set; }
    public string? Remarks { get; set; }
    public DateTimeOffset? LastIssuedAt { get; private set; }
    public string? CancelReason { get; private set; }
    public List<WardIndentLine> Lines { get; set; } = [];

    public bool IsOpen => Status is WardIndentStatus.Pending or WardIndentStatus.PartiallyIssued;

    public Result RecordIssued(Guid lineId, decimal quantity, DateTimeOffset now)
    {
        if (!IsOpen)
        {
            return Error.Rule("ward_indent.closed", $"Ward indent {Number} is {Status}.");
        }

        var line = Lines.FirstOrDefault(l => l.Id == lineId);
        if (line is null)
        {
            return Error.NotFound(nameof(WardIndentLine), lineId);
        }

        if (quantity <= 0 || quantity > line.RemainingQuantity)
        {
            return Error.Rule("ward_indent.over_issue", $"{line.ItemName}: only {StockErrors.Format(line.RemainingQuantity)} is pending on this indent.");
        }

        line.IssuedQuantity += quantity;
        LastIssuedAt = now;
        Status = Lines.All(l => l.RemainingQuantity <= 0) ? WardIndentStatus.Issued : WardIndentStatus.PartiallyIssued;
        return Result.Success();
    }

    /// <summary>Cancelled by the ward or on discharge; issued quantities stay issued (return them with a ward return).</summary>
    public Result Cancel(string reason)
    {
        if (!IsOpen)
        {
            return Error.Rule("ward_indent.closed", $"Ward indent {Number} is already {Status}.");
        }

        Status = Lines.Any(l => l.IssuedQuantity > 0) ? WardIndentStatus.Issued : WardIndentStatus.Cancelled;
        CancelReason = reason;
        return Result.Success();
    }
}

public sealed class WardIndentLine : Entity
{
    public Guid WardIndentId { get; set; }
    public Guid ItemId { get; set; }
    public string ItemName { get; set; } = string.Empty;
    public decimal RequestedQuantity { get; set; }
    public decimal IssuedQuantity { get; internal set; }
    public string? Remarks { get; set; }

    public decimal RemainingQuantity => Math.Max(RequestedQuantity - IssuedQuantity, 0);
}

/// <summary>
/// Patient-wise issue from the IP pharmacy to the ward (PH-03). Every line is charged to the IP account through
/// <c>IChargePoster</c> at MRP (idempotent on the line id) and the issue feeds the nursing MAR via
/// <see cref="MedicationDispensed"/>.
/// </summary>
public sealed class IpIssue : AuditableEntity, IFacilityScoped
{
    public Guid FacilityId { get; set; }
    public string Number { get; set; } = string.Empty;
    public Guid StoreId { get; set; }
    public Guid PatientId { get; set; }
    public Guid AdmissionId { get; set; }
    public Guid? VisitId { get; set; }
    public Guid? WardIndentId { get; set; }
    public Guid? QueueEntryId { get; set; }
    public Guid? PrescriptionId { get; set; }
    public DateTimeOffset IssuedAt { get; set; }
    public Guid? IssuedByUserId { get; set; }
    public decimal TotalAmount { get; set; }

    /// <summary>Touched by every ward return so two returns of one line cannot both succeed.</summary>
    public DateTimeOffset? LastReturnedAt { get; private set; }

    /// <summary>
    /// The pharmacy's own GSTIN the issue was made under (<see cref="PharmacyGstRegistration"/>): from the day its
    /// registration applies, an issue to a ward is the pharmacy's tax invoice to the patient, numbered by the issue's own
    /// <see cref="Number"/>, each line's GST carved out of its MRP. The patient's IP bill still collects it, for the pharmacy.
    /// Null for an issue under the hospital's GSTIN, as every issue before that day was: part of the hospital's care.
    /// </summary>
    public string? SellerGstin { get; private set; }

    public string? SellerLegalName { get; private set; }

    public string? SellerTradeName { get; private set; }

    /// <summary>Made under the pharmacy's own GSTIN: a tax invoice of the pharmacy's.</summary>
    public bool IsPharmacyInvoice => SellerGstin is not null;

    /// <summary>The invoice's value: what its lines are charged, GST inside.</summary>
    public decimal TaxableAmount => Lines.Sum(l => l.TaxableAmount);

    public List<IpIssueLine> Lines { get; set; } = [];

    /// <summary>
    /// Stamps the registration the issue is made under, once its lines are in: under the pharmacy's own GSTIN
    /// (<paramref name="seller"/>), each line's GST is carved out of what it is charged at its rate, as at the counter (the
    /// supply is within the state, CGST and SGST); under the hospital's (null), the lines carry no GST of the pharmacy's.
    /// </summary>
    public void IssueUnder(PharmacySeller? seller)
    {
        SellerGstin = seller?.Gstin;
        SellerLegalName = seller?.LegalName;
        SellerTradeName = seller?.TradeName;
        foreach (var line in Lines)
        {
            var tax = seller is null ? new TaxBreakup(0m, 0m, 0m, 0m, 0m) : GstCalculator.FromInclusive(line.Amount, line.GstRate);
            line.TaxableAmount = tax.Taxable;
            line.CgstAmount = tax.Cgst;
            line.SgstAmount = tax.Sgst;
        }
    }

    public void MarkIssued() => Raise(new MedicationDispensed(
        Id, PatientId, AdmissionId, PrescriptionId,
        Lines.Select(l => new DispensedLine(l.PrescriptionLineId, l.ItemId, l.ItemName, l.BatchNumber, l.Quantity)).ToList(),
        IssuedAt));

    /// <summary>
    /// Works out a ward return before anything changes: each line's credit at the price it was charged, and whether it goes
    /// back on the shelf (only unexpired stock is restocked). One not restocked waits for a second pharmacist.
    /// </summary>
    public Result<WardReturnPlan> PlanReturn(IReadOnlyList<ReturnInput> lines, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var planned = new List<WardReturnPlanLine>();
        foreach (var input in lines)
        {
            var line = Lines.FirstOrDefault(l => l.Id == input.LineId);
            if (line is null)
            {
                return Error.NotFound(nameof(IpIssueLine), input.LineId);
            }

            if (input.Quantity <= 0 || input.Quantity > line.Quantity - line.ReturnedQuantity)
            {
                return Error.Rule("ward_return.exceeds_issued", $"{line.ItemName}: at most {StockErrors.Format(line.Quantity - line.ReturnedQuantity)} can be returned.");
            }

            var expired = line.ExpiryDate is { } expiry && expiry < today;
            planned.Add(new WardReturnPlanLine(line, input.Quantity, Money.Round(input.Quantity * line.UnitPrice), input.Restock && !expired, expired));
        }

        return new WardReturnPlan(planned);
    }

    /// <summary>Returns part of a line from the ward and gives the credit due at the line's unit price, as it was charged.</summary>
    public Result<decimal> ReturnLine(Guid lineId, decimal quantity, DateTimeOffset now)
    {
        var line = Lines.FirstOrDefault(l => l.Id == lineId);
        if (line is null)
        {
            return Error.NotFound(nameof(IpIssueLine), lineId);
        }

        if (quantity <= 0 || quantity > line.Quantity - line.ReturnedQuantity)
        {
            return Error.Rule("ward_return.exceeds_issued", $"{line.ItemName}: at most {StockErrors.Format(line.Quantity - line.ReturnedQuantity)} can be returned.");
        }

        line.ReturnedQuantity += quantity;
        LastReturnedAt = now;
        return Money.Round(quantity * line.UnitPrice);
    }
}

public sealed class IpIssueLine : Entity
{
    public Guid IpIssueId { get; set; }
    public Guid ItemId { get; set; }
    public string ItemName { get; set; } = string.Empty;
    public ItemType ItemType { get; set; }
    public DrugSchedule Schedule { get; set; }
    public bool IsControlled { get; set; }
    public Guid BatchId { get; set; }
    public string BatchNumber { get; set; } = string.Empty;
    public DateOnly? ExpiryDate { get; set; }
    public decimal Quantity { get; set; }
    public decimal UnitMrp { get; set; }

    /// <summary>
    /// What a unit is charged: its MRP, or for a price-controlled implant its NPPA ceiling price when that is lower (a pack
    /// printed before the ceiling was cut). A return is credited at the same price.
    /// </summary>
    public decimal UnitPrice { get; set; }

    public decimal Amount { get; set; }
    public Guid? WardIndentLineId { get; set; }
    public Guid? QueueLineId { get; set; }
    public Guid? PrescriptionLineId { get; set; }

    /// <summary>
    /// Why the line went to the ward from a batch that does not last the days the issue supplies (review finding PH-3): no
    /// stock in the store lasted that long, and the pharmacist gave this reason for a batch in date today. The ward slip and
    /// the issue show its expiry; null for a batch that lasts.
    /// </summary>
    public string? ShortExpiryReason { get; set; }

    /// <summary>Charge id returned by billing (null until posted).</summary>
    public Guid? ChargeId { get; set; }

    public decimal ReturnedQuantity { get; internal set; }

    /// <summary>The item's HSN code, which the pharmacy's invoice and GST returns name.</summary>
    public string? HsnCode { get; set; }

    /// <summary>The GST rate in force on the day of issue (the item master).</summary>
    public decimal GstRate { get; set; }

    /// <summary>
    /// The taxable value and GST inside <see cref="Amount"/> when the issue is the pharmacy's own invoice
    /// (<see cref="IpIssue.IssueUnder"/>); zero under the hospital's GSTIN.
    /// </summary>
    public decimal TaxableAmount { get; internal set; }

    public decimal CgstAmount { get; internal set; }
    public decimal SgstAmount { get; internal set; }
}

public enum ChargeReversal
{
    /// <summary>The whole line came back before billing: the original charge was cancelled.</summary>
    Cancelled = 0,

    /// <summary>A negative-quantity credit line was posted against the IP account.</summary>
    Credited,
}

/// <summary>Medicines returned from the ward (PH-03): restocked into their batch and taken off the patient's IP bill.</summary>
public sealed class WardReturn : AuditableEntity, IFacilityScoped
{
    public Guid FacilityId { get; set; }
    public string Number { get; set; } = string.Empty;
    public Guid IpIssueId { get; set; }
    public Guid PatientId { get; set; }
    public Guid AdmissionId { get; set; }
    public DateTimeOffset ReturnedAt { get; set; }
    public string Reason { get; set; } = string.Empty;
    public decimal CreditAmount { get; set; }

    /// <summary>
    /// The pharmacy's own GSTIN when the issue the goods came back from was its invoice: the return is then its credit note
    /// (CGST Act s.34), numbered by the return's <see cref="Number"/>. Null for a return of an issue under the hospital's GSTIN.
    /// </summary>
    public string? SellerGstin { get; private set; }

    public List<WardReturnLine> Lines { get; set; } = [];

    /// <summary>
    /// A credit note of the issue's GSTIN, once its lines are in: each line's GST carved out of its credit at the issued
    /// line's rate, as the issue charged it, or none once the time to reduce the issue's GST has passed
    /// (<see cref="GstCreditNotes.LastDay"/>: the value comes back, the GST does not).
    /// </summary>
    public void CreditUnder(IpIssue issue, DateOnly returnedOn)
    {
        ArgumentNullException.ThrowIfNull(issue);
        SellerGstin = issue.SellerGstin;
        var timeBarred = returnedOn > GstCreditNotes.LastDay(HospitalClock.ToLocalDate(issue.IssuedAt));
        foreach (var line in Lines)
        {
            var rate = issue.Lines.FirstOrDefault(l => l.Id == line.IpIssueLineId)?.GstRate ?? 0m;
            var tax = issue.SellerGstin is null ? new TaxBreakup(0m, 0m, 0m, 0m, 0m)
                : timeBarred ? new TaxBreakup(Money.Round(line.CreditAmount), 0m, 0m, 0m, 0m)
                : GstCalculator.FromInclusive(line.CreditAmount, rate);
            line.GstRate = issue.SellerGstin is null || timeBarred ? 0m : rate;
            line.TaxableAmount = tax.Taxable;
            line.CgstAmount = tax.Cgst;
            line.SgstAmount = tax.Sgst;
        }
    }
}

public sealed class WardReturnLine : Entity
{
    public Guid WardReturnId { get; set; }
    public Guid IpIssueLineId { get; set; }
    public Guid ItemId { get; set; }
    public string ItemName { get; set; } = string.Empty;
    public Guid BatchId { get; set; }
    public string BatchNumber { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
    public decimal CreditAmount { get; set; }
    public bool Restocked { get; set; }
    public ChargeReversal ChargeReversal { get; set; }

    /// <summary>The GST rate the credit takes back at (the issued line's), zero when it takes back none.</summary>
    public decimal GstRate { get; internal set; }

    /// <summary>The taxable value and GST inside <see cref="CreditAmount"/> on the pharmacy's credit note; zero otherwise.</summary>
    public decimal TaxableAmount { get; internal set; }

    public decimal CgstAmount { get; internal set; }
    public decimal SgstAmount { get; internal set; }
}

/// <summary>A line of a ward return as worked out: the credit due, and whether it is restocked or written off.</summary>
public sealed record WardReturnPlanLine(IpIssueLine Line, decimal Quantity, decimal Credit, bool Restock, bool Expired);

/// <summary>
/// A ward return worked out before anything changes (<see cref="IpIssue.PlanReturn"/>). Restocked, it is made at once; a
/// line not restocked (opened, damaged or expired) is a write-off, made only when a second pharmacist approves it.
/// </summary>
public sealed record WardReturnPlan(IReadOnlyList<WardReturnPlanLine> Lines)
{
    public decimal Credit => Lines.Sum(l => l.Credit);

    public bool WritesOff => Lines.Any(l => !l.Restock);
}

/// <summary>
/// The stay an in-patient pharmacy request is for (PH-03). The ward names the patient and the admission; what the pharmacy
/// indents, issues and charges goes on that stay. So the stay must be the patient's own, in the facility the pharmacy
/// serves, and still going on: an admission of another patient or another facility is refused as a wrong
/// <c>admissionId</c>, and a stay that ended or was cancelled takes nothing more. Asked before anything is stored or
/// charged; returns from the ward follow the issue they reverse, until the patient has left (<see cref="ReturnRefusal"/>). The visit an indent or a direct issue names is the stay's own
/// visit (<see cref="VisitFor"/>): another patient's visit id does not end up on this patient's charges.
/// </summary>
public static class InpatientStays
{
    /// <summary>
    /// The visit an indent or an issue and its charges carry on <paramref name="stay"/>: the stay's own visit when none is
    /// named; a visit that is neither the stay's nor empty is refused as a wrong <c>visitId</c>.
    /// </summary>
    public static Result<Guid?> VisitFor(StaySummary stay, Guid? requested) =>
        requested is null || requested == stay.VisitId
            ? Result<Guid?>.Ok(stay.VisitId)
            : Error.Field("visitId", "This visit is not the admission's own visit: leave it empty and the admission's visit is used.");

    /// <summary>
    /// The visit an issue from an indent or from the pharmacy queue is charged to: the visit they carry when it is the stay's
    /// own, otherwise the stay's visit. The charge always lands on the stay's encounter, whatever an older prescription or
    /// indent named.
    /// </summary>
    public static Guid? ChargedVisit(StaySummary stay, Guid? carried) =>
        VisitFor(stay, carried) is { IsSuccess: true } kept ? kept.Value : stay.VisitId;

    /// <summary>Why the ward returns nothing more on <paramref name="stay"/>: the patient was discharged. Null while the stay goes on.</summary>
    public static Error? ReturnRefusal(StaySummary? stay) =>
        stay?.Status == StayStatus.Discharged
            ? Error.Rule("pharmacy.return_after_discharge", $"The patient was discharged from admission {stay.AdmissionNumber}. No medicine is taken back after the discharge.")
            : null;

    /// <summary>Why <paramref name="stay"/> (null when no admission has its id) takes no indent or issue for the patient here; null when it does.</summary>
    public static Error? Refusal(StaySummary? stay, Guid patientId, Guid facilityId)
    {
        if (stay is null)
        {
            return Error.Field("admissionId", "This admission was not found. Choose the patient's current admission.");
        }

        // Another patient's admission is not named back: its number is that patient's.
        if (stay.PatientId != patientId)
        {
            return Error.Field("admissionId",
                "This admission is not this patient's: nothing is indented, issued or charged on it for them. Choose the patient's own admission.");
        }

        if (stay.FacilityId != facilityId)
        {
            return Error.Field("admissionId",
                $"Admission {stay.AdmissionNumber} is in another facility: its ward indents and issues are made by that facility's IP pharmacy.");
        }

        return stay.Status switch
        {
            StayStatus.Cancelled => Error.Rule("admission.cancelled", $"Admission {stay.AdmissionNumber} was cancelled: nothing is indented or issued on it."),
            StayStatus.Discharged => Error.Rule("admission.closed",
                $"The patient was discharged from admission {stay.AdmissionNumber}: nothing more is indented or issued on it."),
            _ => null,
        };
    }
}

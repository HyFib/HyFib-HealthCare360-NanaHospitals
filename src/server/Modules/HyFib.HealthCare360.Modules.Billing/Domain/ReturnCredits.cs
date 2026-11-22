namespace HyFib.HealthCare360.Modules.Billing.Domain;

/// <summary>
/// A return (a credit: ward stock sent back unused, say) that came back after the bill that charged it was finalized.
/// <paramref name="Line"/> is the return as a line of that bill would take it: its negative gross, the part its package
/// gives back (negative or nothing), its tariff concession and GST rate, and whether the payer pays for it.
/// <paramref name="ValueBefore"/> is what the bill's returns before it were worth after their discounts (negative or
/// nothing, <see cref="ReturnedDiscount"/>): they took their share of the bill discount first.
/// </summary>
public sealed record LateReturn(Guid ChargeId, Guid ServiceItemId, string Description, decimal UnitPrice, BillLineInput Line, decimal ValueBefore = 0m);

/// <summary>
/// What a return gives back of the discounts its sale had on a finalized bill (<see cref="ReturnCredits.DiscountsReturned"/>):
/// <paramref name="Line"/>, its share of its sale line's staff line discount (positive); <paramref name="Value"/>, what it is
/// worth after its package cover, its tariff concession and that line discount (negative or nothing), which its share of the
/// bill discount is worked out on; and <paramref name="ValueBefore"/>, the same of the bill's returns before it, which took
/// their share of the bill discount first (<see cref="ReturnCredits.BillDiscountReturned"/>).
/// </summary>
public readonly record struct ReturnedDiscount(decimal Line, decimal Value, decimal ValueBefore);

/// <summary>What crediting one return takes off the bill, GST included: the payer's part and the patient's.</summary>
public sealed record ReturnCreditPart(Guid ChargeId, decimal Payer, decimal Patient)
{
    public decimal Amount => Payer + Patient;
}

/// <summary>What the credit takes off one of the bill's lines, GST included, for the payer and for the patient.</summary>
public sealed record ReturnCreditLine(Guid BillLineId, decimal Payer, decimal Patient);

/// <summary>A service charged, under the name its charge gave it (the IP pharmacy's names the item and its batch).</summary>
public readonly record struct ChargedItem(Guid ServiceItemId, string Description);

/// <summary>
/// A bill a return, or the charge it returns, is on, as <see cref="ReturnCredits.Place"/> sees it: a draft or finalized, the
/// stay's final bill or another (an interim, supplementary or refund bill). A cancelled bill holds nothing.
/// </summary>
public readonly record struct BillHolder(Guid BillId, bool IsDraft, bool IsFinalBill);

/// <summary>Where a return of a stay is billed, as the charge it returns stands now (<see cref="ReturnCredits.Place"/>).</summary>
public enum ReturnPlace
{
    /// <summary>
    /// Where it is: with the charge it returns, on a self-pay bill of its own, on the self-paying final bill, or waiting with
    /// that charge for the final bill.
    /// </summary>
    Stays,

    /// <summary>
    /// With the charge it returns: on the draft that holds that charge, which it reduces, or, that charge waiting for a bill,
    /// with it on the final bill.
    /// </summary>
    WithItsCharge,

    /// <summary>
    /// On a self-pay bill of its own, the patient's: the charge it returns is on a finalized interim bill, which the patient
    /// paid, and a payer or a package shares the final bill, which would otherwise take it.
    /// </summary>
    OnItsOwn,
}

/// <summary>
/// A return on a bill being finalized that belongs elsewhere now (<see cref="ReturnCredits.Place"/>), and where the charge it
/// returns is, as <see cref="ReturnCredits.Refusal"/> words the refusal.
/// </summary>
/// <param name="Description">The return, as its charge names it.</param>
/// <param name="ChargeOn">
/// The bill that holds the charge it returns: another draft, or a finalized interim bill; none while that charge waits for a
/// bill. For a return that names no charge, <see cref="ReturnCredits.InterimBillByName"/> when its name says a finalized interim
/// bill charged it, and none when it no longer does.
/// </param>
/// <param name="ChargeBill">
/// That bill as the stay's bills show it: its number once finalized; a draft, which has no number yet, by its kind and the day
/// it was drafted ("the draft interim bill of 20 Nov 2026"). None while the charge waits, and for a return placed by its name.
/// </param>
/// <param name="ByName">The return names no charge (older data, one the migration could not link): it is placed by its name.</param>
/// <param name="PatientIn">The patient is still in (the discharge not initiated), so the stay's final bill is not prepared yet.</param>
public sealed record MisplacedReturn(string Description, BillHolder? ChargeOn, string? ChargeBill, bool ByName, bool PatientIn, bool SelfPaying = true);

/// <summary>
/// Returns credited on a finalized bill as the bill split them: <see cref="Payer"/> comes off what the payer owes and
/// <see cref="Patient"/> off what the patient owes. <see cref="Lines"/> are the bill lines the credit names: those that
/// charged what came back. A return its package absorbed gives the package its allowance back and nobody money.
/// </summary>
public sealed record ReturnCredit(IReadOnlyList<ReturnCreditPart> Returns, IReadOnlyList<ReturnCreditLine> Lines)
{
    public decimal Payer => Returns.Sum(r => r.Payer);

    public decimal Patient => Returns.Sum(r => r.Patient);

    public decimal Amount => Payer + Patient;
}

/// <summary>
/// Returns that come back after their bill was finalized. After a self-paying bill a return goes on a bill of its own (a
/// supplementary bill of the stay, the visit's next OP bill) and is refunded to the patient. After a bill a payer or a
/// package shared, that would hand the patient money the payer or the package paid: the payer's share is clamped at
/// nothing on a bill of returns, so the whole credit fell to the patient. Such a return is credited on the bill that
/// charged it, which knows the split (<see cref="Split"/>), by a credit note: the patient's part as a credit note to the
/// patient, the payer's as a payer return credit note (<see cref="CreditNoteKind.PayerReturn"/>).
/// </summary>
public static class ReturnCredits
{
    /// <summary>What the IP pharmacy puts before the item's name on a return's charge.</summary>
    private const string ReturnedPrefix = "Returned: ";

    /// <summary>
    /// Whether returns that come back after <paramref name="bill"/> was finalized are credited on it, those of what it
    /// charged (<see cref="IsCreditedOn"/>): when a payer took part of it, or a package absorbed services on it (an
    /// admission's package on its final bill, an OP bill's own).
    /// </summary>
    public static bool CreditedOnTheBill(Bill bill) =>
        bill.HasPayer || bill.PackageId is not null || bill.Lines.Any(l => l.Category == ServiceCategory.Package || l.PackageCoveredAmount != 0m);

    /// <summary>
    /// Whether <paramref name="credit"/>, a return that came back after <paramref name="billed"/> was finalized, is
    /// credited on it: the bill was shared (<see cref="CreditedOnTheBill"/>) and charged what came back.
    /// <para>
    /// A return that names the charge it returns (<see cref="Charge.ReturnOfChargeId"/>) is credited on the bill that
    /// charged that unit, by <paramref name="billOfCharge"/> (each charge of the stay or visit and the bill that holds it,
    /// none while it waits): never by name, so a unit the patient paid on an interim bill is never credited to the
    /// insurer's final bill, even when both bills charged the same batch.
    /// </para>
    /// <para>
    /// Only a return with no reference (older data) falls back to the name. A return names what it returns, so the bill
    /// charged it when one of its lines of the same service and GST rate bears that name. When none does, the bill still
    /// charged it if it charged that service at that rate and no other charge of the stay or visit bears the name
    /// (<paramref name="chargedElsewhere"/>: what was charged and is not on this bill). When both this bill and another
    /// charged the same name, the name cannot say which one it came from, and this bill, the shared one, takes it.
    /// The return of something charged after the bill (issued since, on a supplementary bill or waiting for one) goes on a
    /// bill of its own, with it.
    /// </para>
    /// </summary>
    public static bool IsCreditedOn(
        Bill billed, Charge credit, IReadOnlyCollection<ChargedItem> chargedElsewhere, IReadOnlyDictionary<Guid, Guid?>? billOfCharge = null)
    {
        ArgumentNullException.ThrowIfNull(billed);
        ArgumentNullException.ThrowIfNull(credit);
        ArgumentNullException.ThrowIfNull(chargedElsewhere);
        if (!credit.IsCredit || !CreditedOnTheBill(billed))
        {
            return false;
        }

        if (credit.ReturnOfChargeId is { } original && billOfCharge is not null && billOfCharge.TryGetValue(original, out var chargedOn))
        {
            return chargedOn == billed.Id;
        }

        var name = ItemReturned(credit.Description);
        var charged = billed.Lines.Where(l => l.ServiceItemId == credit.ServiceItemId && l.TaxRate == credit.TaxRate && l.Quantity > 0m).ToList();
        return charged.Exists(l => string.Equals(l.Description, name, StringComparison.Ordinal))
            || (charged.Count > 0 && !chargedElsewhere.Contains(new ChargedItem(credit.ServiceItemId, name)));
    }

    /// <summary>
    /// The late charges a new bill takes after <paramref name="billed"/>, the finalized bill they follow (none: every
    /// one): all but the returns credited on it (<see cref="IsCreditedOn"/>), so all of them after a self-paying bill.
    /// </summary>
    public static IReadOnlyList<Charge> ForNewBill(
        Bill? billed, IReadOnlyList<Charge> late, IReadOnlyCollection<ChargedItem> chargedElsewhere, IReadOnlyDictionary<Guid, Guid?>? billOfCharge = null) =>
        billed is null ? late : late.Where(c => !IsCreditedOn(billed, c, chargedElsewhere, billOfCharge)).ToList();

    /// <summary>
    /// Whether <paramref name="original"/>, the charge a return names (<c>ChargeRequest.ReturnOf</c>), is one it can return: a
    /// charge (a positive quantity), not cancelled, of the same patient, of the same admission (or, for a return of no
    /// admission, the same visit) and of the same service. A return that names any other is placed by its name instead
    /// (<see cref="IsCreditedOn"/>), so a wrong reference never routes a credit to another stay's or another service's bill.
    /// </summary>
    public static bool CanReturn(Charge original, Guid patientId, Guid? admissionId, Guid? visitId, Guid serviceItemId)
    {
        ArgumentNullException.ThrowIfNull(original);
        return original.Quantity > 0m
            && original.Status != ChargeStatus.Cancelled
            && !original.IsDeleted
            && original.PatientId == patientId
            && original.ServiceItemId == serviceItemId
            && (admissionId is { } admission ? original.AdmissionId == admission : original.AdmissionId is null && original.VisitId == visitId);
    }

    /// <summary>
    /// Where a return that is on no finalized bill (<paramref name="returnOn"/>: the draft it is on, none while it waits) is
    /// billed, as the charge it returns stands now (<paramref name="chargeOn"/>: that charge's bill, none while it waits for
    /// one). The return follows its charge:
    /// <list type="bullet">
    /// <item>while the charge is on a draft, the return goes on that draft and reduces it, as a whole line that comes back is
    /// cancelled off it; while it waits for a bill, the return waits with it, and the final bill takes both. The two net to
    /// nothing wherever they are billed, so nobody pays for, or is credited with, what came back;</item>
    /// <item>once the charge is on a finalized interim bill, the patient paid it whatever payer or package the stay has
    /// since, so the return is the patient's. When a payer or a package shares the final bill
    /// (<paramref name="finalBillShared"/>), the return goes on a self-pay bill of its own, never on the final bill, whose
    /// payer share and package cover would take it. A self-paying final bill takes it as any return of the stay, the patient
    /// paying the final bill less what came back; and a self-pay draft it is on already (another interim bill) keeps it;</item>
    /// <item>once it is on the finalized final bill, <see cref="IsCreditedOn"/> says whether the return is credited on it.</item>
    /// </list>
    /// An interim bill cancelled or discarded frees its charges, and the return follows them again; a stay that gains a payer
    /// or a package sends the return its final bill holds to a bill of its own. Nothing moves a return already finalized on a bill.
    /// </summary>
    public static ReturnPlace Place(BillHolder? returnOn, BillHolder? chargeOn, bool finalBillShared)
    {
        if (returnOn is { } on && chargeOn is { } charged && on.BillId == charged.BillId)
        {
            return ReturnPlace.Stays;
        }

        return chargeOn switch
        {
            null => returnOn is null or { IsFinalBill: true } ? ReturnPlace.Stays : ReturnPlace.WithItsCharge,
            { IsDraft: true } => ReturnPlace.WithItsCharge,
            { IsFinalBill: true } => ReturnPlace.Stays,
            _ => finalBillShared && (returnOn is null or { IsFinalBill: true }) ? ReturnPlace.OnItsOwn : ReturnPlace.Stays,
        };
    }

    /// <summary>
    /// A finalized interim bill as the name of a return that names no charge says one charged it (<see cref="ReturnsInterimBilled"/>):
    /// which one, the name does not say.
    /// </summary>
    public static BillHolder InterimBillByName { get; } = new(Guid.Empty, IsDraft: false, IsFinalBill: false);

    /// <summary>
    /// Where a return that names no charge is billed (older data: a return posted before returns named their charge, which the
    /// migration could not link). Only the name rule ever placed one waiting, on the draft final bill or on the bill of returns,
    /// so there it is placed by its name again: as the return of a charge on a finalized interim bill when its name says a
    /// finalized interim bill charged it (<paramref name="interimBilled"/>, <see cref="ReturnsInterimBilled"/>), and as the
    /// return of a charge that waits for the final bill when it does not (the interim bill was cancelled since, say, or the
    /// stay was charged the same name again). One on any other draft stays there: that draft took it as it was.
    /// </summary>
    public static ReturnPlace PlaceByName(BillHolder? returnOn, bool interimBilled, bool finalBillShared) =>
        Place(returnOn, interimBilled ? InterimBillByName : null, finalBillShared);

    /// <summary>
    /// Why <paramref name="moved"/> keeps the bill it is on (<paramref name="finalBill"/>: the stay's final bill;
    /// <paramref name="billOfReturns"/>: the stay's bill of returns) from being finalized, and what the billing desk does about it:
    /// <list type="bullet">
    /// <item>the charge it returns is on another draft: finalize that bill first (a draft interim bill), or refresh the final
    /// bill (the draft final bill), which takes the return to where that charge is billed;</item>
    /// <item>on the final bill, the charge is on a finalized interim bill the patient paid, while a payer or a package shares
    /// the final bill: refresh it, which sends the return to the patient's bill of returns
    /// (<c>billing.final_bill_stale</c>);</item>
    /// <item>the charge waits for a bill (its interim bill was cancelled or discarded since): the final bill takes the two
    /// together. Once the discharge is initiated, prepare the final bill again, which moves the return; while the patient is
    /// still in, the final bill should be prepared once the discharge is initiated (a self-paying stay with no package can
    /// instead draft its interim bill again, which takes the two together; with a payer or a package no interim bill is
    /// drafted).</item>
    /// </list>
    /// Every other bill answers <c>billing.return_moved</c>.
    /// </summary>
    public static Error Refusal(MisplacedReturn moved, bool finalBill, bool billOfReturns)
    {
        ArgumentNullException.ThrowIfNull(moved);
        var returned = moved.Description;
        if (finalBill)
        {
            return Error.Rule("billing.final_bill_stale", moved.ChargeOn is { IsDraft: true }
                ? $"{returned} returns a service on {moved.ChargeBill}, which is not finalized. Finalize that bill first, or refresh the final bill, which moves the return onto that bill with its service."
                : moved.ByName
                    ? $"{returned} returns a service that an interim bill charged under that name, which the patient paid there. Refresh the final bill first: the return then goes to the patient on a bill of returns, not to the payer or the package."
                    : $"{returned} returns a service the patient paid on interim bill {moved.ChargeBill}. Refresh the final bill first: the return then goes to the patient on a bill of returns, not to the payer or the package.");
        }

        if (moved.ChargeOn is { IsDraft: true } draft)
        {
            return Error.Rule("billing.return_moved", draft.IsFinalBill
                ? $"{returned} returns a service on the draft final bill. Refresh the final bill first: it takes the return with that service."
                : $"{returned} returns a service on {moved.ChargeBill}, which is not finalized. Finalize that bill first.");
        }

        var gone = moved.ByName
            ? $"{returned} names a service that no finalized interim bill alone charged any more (an older return, placed by its name)"
            : $"{returned} returns a service that is no longer on a finalized bill (its interim bill was cancelled or discarded)";
        return Error.Rule("billing.return_moved", !moved.PatientIn
            ? $"{gone}. Prepare the final bill again: the return goes with that service."
            : billOfReturns
                ? $"{gone}: the final bill takes the return with that service. Prepare the final bill once the patient's discharge is initiated."
                : moved.SelfPaying
                    ? $"{gone}. Discard this draft and draft the interim bill again, which takes the service and its return together, or leave both to the final bill, prepared once the patient's discharge is initiated."
                    : $"{gone}. Leave both to the final bill, prepared once the patient's discharge is initiated: no interim bill is drafted while a payer or a package shares the stay.");
    }

    /// <summary>
    /// Whether <paramref name="credit"/>, a return that comes back before the stay's final bill is finalized, returns what a
    /// finalized interim bill charged: the patient paid that bill whatever payer or package the stay has now, so the return is
    /// the patient's and never goes on the final bill under the payer's or the package's terms. A return that names its
    /// charge is the interim bill's when <paramref name="interimBilled"/> holds that charge (<see cref="Place"/> places it).
    /// One with no reference (older data) is, by name, when a finalized interim bill charged that service under that name and
    /// nothing else of the stay did (<paramref name="waiting"/>: what is charged and not on a finalized interim bill).
    /// </summary>
    public static bool ReturnsInterimBilled(
        Charge credit, ISet<Guid> interimBilled, IReadOnlyCollection<ChargedItem> interimItems, IReadOnlyCollection<ChargedItem> waiting)
    {
        ArgumentNullException.ThrowIfNull(credit);
        ArgumentNullException.ThrowIfNull(interimBilled);
        ArgumentNullException.ThrowIfNull(interimItems);
        ArgumentNullException.ThrowIfNull(waiting);
        if (!credit.IsCredit)
        {
            return false;
        }

        if (credit.ReturnOfChargeId is { } original)
        {
            return interimBilled.Contains(original);
        }

        var item = new ChargedItem(credit.ServiceItemId, ItemReturned(credit.Description));
        return interimItems.Contains(item) && !waiting.Contains(item);
    }

    /// <summary>
    /// The part of the bill discount that came with a returned unit, as a negative line discount (<see cref="BillTotalsCalculator"/>):
    /// <paramref name="afterTariff"/> (the return's negative value after its tariff concession and after the share of its sale
    /// line's staff discount it gives back, <see cref="DiscountGivenBack"/>) taken in proportion of the
    /// <paramref name="billDiscount"/> over the <paramref name="discountBase"/> of the bill that charged it, as that bill shared
    /// its discount out, never beyond the return itself; nothing when the bill gave none. The share of a bill's first return:
    /// those after it take theirs in turn (<see cref="BillDiscountReturned"/>).
    /// </summary>
    public static decimal DiscountShare(decimal afterTariff, decimal billDiscount, decimal discountBase) =>
        BillDiscountReturned(0m, afterTariff, billDiscount, discountBase);

    /// <summary>
    /// The part of the bill discount that came with a return worth <paramref name="value"/> (negative: after its package cover,
    /// tariff concession and line discount, <see cref="ReturnedDiscount"/>), coming back after the bill's returns worth
    /// <paramref name="valueBefore"/>, as a negative line discount: the <paramref name="billDiscount"/> on them all, over the
    /// <paramref name="discountBase"/> the bill shared it out on, rounded, less the same on those before it; never beyond the
    /// return itself, and nothing when the bill gave none. So a bill's returns, however many, give back its discount at most,
    /// and all of it once everything came back: ₹5 off 1,000 units of ₹10, returned a unit at a time, gives back ₹5, not ₹0.01
    /// a unit.
    /// </summary>
    public static decimal BillDiscountReturned(decimal valueBefore, decimal value, decimal billDiscount, decimal discountBase)
    {
        if (value >= 0m || billDiscount <= 0m || discountBase <= 0m)
        {
            return 0m;
        }

        decimal On(decimal returned) => Money.Round(Math.Max(returned, -discountBase) * billDiscount / discountBase);
        return Math.Clamp(On(Math.Min(valueBefore, 0m) + value) - On(Math.Min(valueBefore, 0m)), value, 0m);
    }

    /// <summary>
    /// What each return of what the finalized bill <paramref name="sale"/> charged gives back of the discounts its sale had
    /// there (<see cref="ReturnedDiscount"/>): <paramref name="returns"/> are the bill's returns that are not cancelled, wherever
    /// they are, those that came back as lines of the bill itself while it was a draft among them. The returns after the bill
    /// are taken in turn, by service date and then by id (made in turn), so each takes the discounts on all that came back with
    /// it, rounded, less the same on those before it, and the returns, however many, give back the discounts at most, and all
    /// of them once everything came back. A sale line's staff discount is on the units the line still held when the bill was
    /// finalized: its own, less those that came back as lines of the bill (their share came off the discount then, or the bill
    /// charged the rest with all of it): ₹50 off 10,000 units, returned a unit at a time, gives back ₹50, not ₹0.01 a unit;
    /// ₹100 off three vials with one back on the draft keeps ₹66.67 on the two, and the two back later give back ₹33.34 and
    /// ₹33.33. A return's value, after its package cover (<paramref name="covered"/>, what the bill's package gives back of it,
    /// where known), its tariff concession and that line discount, takes its share of the bill discount the same way, after the
    /// value of the returns before it (<see cref="BillDiscountReturned"/>). A return that allows no discount gives back none and
    /// counts for nothing in the bill discount.
    /// </summary>
    public static IReadOnlyDictionary<Guid, ReturnedDiscount> DiscountsReturned(
        Bill sale, IEnumerable<Charge> returns, IReadOnlyDictionary<Guid, decimal>? covered = null)
    {
        ArgumentNullException.ThrowIfNull(sale);
        ArgumentNullException.ThrowIfNull(returns);
        var asLines = sale.Lines.Where(l => l.Quantity < 0m).Select(l => l.ChargeId).ToHashSet();
        var all = returns.Where(r => r.Quantity < 0m).DistinctBy(r => r.Id).Select(r => (Return: r, Sold: SaleLine(sale, r))).ToList();
        var holds = sale.Lines.Where(l => l.Quantity > 0m).ToDictionary(l => l.Id, l => l.Quantity);
        foreach (var (onTheBill, sold) in all.Where(r => r.Sold is not null && asLines.Contains(r.Return.Id)))
        {
            holds[sold!.Id] += onTheBill.Quantity;
        }

        var unitsBefore = new Dictionary<Guid, decimal>();
        var valueBefore = 0m;
        var returned = new Dictionary<Guid, ReturnedDiscount>();
        foreach (var (credit, sold) in all.Where(r => !asLines.Contains(r.Return.Id)).OrderBy(r => r.Return.ServiceDate).ThenBy(r => r.Return.Id))
        {
            var share = 0m;
            if (sold is not null)
            {
                var held = holds[sold.Id];
                var before = unitsBefore.GetValueOrDefault(sold.Id);
                unitsBefore[sold.Id] = before - credit.Quantity;
                if (sold.LineDiscountAmount > 0m && held > 0m)
                {
                    decimal On(decimal units) => Money.Round(sold.LineDiscountAmount * Math.Min(units, held) / held);
                    share = On(before - credit.Quantity) - On(before);
                }
            }

            var (value, line) = credit.IsDiscountAllowed ? AfterLine(credit.GrossAmount, covered?.GetValueOrDefault(credit.Id) ?? 0m, credit.DiscountPercent, share) : (0m, 0m);
            returned[credit.Id] = new ReturnedDiscount(line, value, valueBefore);
            valueBefore += value;
        }

        return returned;
    }

    /// <summary>
    /// A discounted return's value as a line of the bill would take it, after the part its package gives back
    /// (<paramref name="covered"/>, negative or nothing), its tariff concession and the <paramref name="lineDiscountBack"/> of
    /// its sale line it gives back (positive), never beyond what is left of it: negative or nothing, with the line discount
    /// given back as it fits (positive).
    /// </summary>
    private static (decimal Value, decimal LineDiscount) AfterLine(decimal gross, decimal covered, decimal tariffPercent, decimal lineDiscountBack)
    {
        var billable = Math.Min(Money.Round(gross) - Math.Min(Money.Round(covered), 0m), 0m);
        var tariff = Math.Max(Money.PercentOf(billable, Math.Clamp(tariffPercent, 0m, 100m)), billable);
        var given = Math.Clamp(-Money.Round(lineDiscountBack), billable - tariff, 0m);
        return (billable - tariff - given, -given);
    }

    /// <summary>
    /// The line of <paramref name="bill"/> that sold what <paramref name="credit"/> returns: the line of the charge it names, or,
    /// for a return that names none (older data), the first line of the same service under the name it returns.
    /// </summary>
    public static BillLine? SaleLine(Bill bill, Charge credit)
    {
        ArgumentNullException.ThrowIfNull(bill);
        ArgumentNullException.ThrowIfNull(credit);
        if (credit.ReturnOfChargeId is { } original)
        {
            return bill.Lines.FirstOrDefault(l => l.ChargeId == original && l.Quantity > 0m);
        }

        var name = ItemReturned(credit.Description);
        return bill.Lines.Where(l => l.ServiceItemId == credit.ServiceItemId && l.Quantity > 0m && string.Equals(l.Description, name, StringComparison.Ordinal))
            .OrderBy(l => l.SortOrder)
            .FirstOrDefault();
    }

    /// <summary>
    /// What <paramref name="credit"/>, a return credited on a bill other than <paramref name="sale"/>, the finalized bill that
    /// charged what it returns, gives back of the discounts its sale had there, as a negative line discount
    /// (<see cref="BillTotalsCalculator"/>): the returned units' share of the sale line's staff line discount, and their share
    /// of the sale bill's bill discount worked out on what is left after that line discount, over what that bill shared its
    /// discount out on (its lines that allow a discount and give back none), each in turn with the bill's other
    /// <paramref name="returns"/> (<see cref="DiscountsReturned"/>); never beyond the return itself. The patient is then
    /// refunded what was paid for those units: ₹3,000 with ₹100 off its line, paid ₹2,900, refunds ₹2,900; with 10% off the
    /// bill as well, paid ₹2,610, refunds ₹2,610.
    /// </summary>
    public static decimal DiscountGivenBack(Bill sale, Charge credit, IEnumerable<Charge> returns)
    {
        ArgumentNullException.ThrowIfNull(sale);
        ArgumentNullException.ThrowIfNull(credit);
        ArgumentNullException.ThrowIfNull(returns);
        var afterTariff = credit.GrossAmount - credit.DiscountAmount;
        if (!credit.IsCredit || !credit.IsDiscountAllowed || afterTariff >= 0m)
        {
            return 0m;
        }

        var returned = DiscountsReturned(sale, returns.Append(credit)).GetValueOrDefault(credit.Id);
        var bill = BillDiscountReturned(returned.ValueBefore, returned.Value, sale.BillDiscountAmount, DiscountBase(sale));
        return Math.Clamp(bill - returned.Line, afterTariff, 0m);
    }

    /// <summary>What <paramref name="bill"/> shared its bill discount out on: its lines that allow a discount and give back none of their sale's.</summary>
    private static decimal DiscountBase(Bill bill) =>
        bill.Lines.Where(l => l.IsDiscountAllowed && l.LineDiscountAmount >= 0m).Sum(l => l.TaxableAmount + l.BillDiscountShare);

    /// <summary>
    /// What the package of <paramref name="bill"/> (<paramref name="packagePrice"/>, <paramref name="rules"/>) gives back of each
    /// of its returns after it, <paramref name="late"/> (negative or nothing): worked out over the bill's services and all those
    /// returns, those credited on the bill before included, as the bill worked it out (<see cref="PackageCalculator"/>). The
    /// package takes the returns in turn, by service date and then by id, each refunding what was paid beyond its inclusion
    /// before it gives the package its allowance back, so a return credited in a later go is worked out after those credited
    /// before it, not as if they had not come back: ₹12,000 of consumables over a ₹10,000 inclusion, ₹1,500 back and then
    /// ₹1,500 more, gives the package back nothing and then ₹1,000, refunding ₹1,500 and ₹500 of the ₹2,000 paid beyond it.
    /// </summary>
    public static IReadOnlyDictionary<Guid, decimal> PackageCover(Bill bill, decimal packagePrice, IReadOnlyList<PackageRule> rules, IEnumerable<Charge> late)
    {
        ArgumentNullException.ThrowIfNull(bill);
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(late);
        var returns = late.Where(c => c.Quantity < 0m).DistinctBy(c => c.Id).ToList();
        var returned = returns.Select(c => c.Id).ToHashSet();
        var usages = bill.Lines.Where(l => l.Category != ServiceCategory.Package)
            .Select(l => new PackageUsage(l.Id, l.ServiceItemId, l.Category, l.Quantity, l.UnitPrice, l.GrossAmount, l.ServiceDate))
            .Concat(returns.Select(c => new PackageUsage(c.Id, c.ServiceItemId, c.Category, c.Quantity, c.UnitPrice, c.GrossAmount, c.ServiceDate)));
        return PackageCalculator.Allocate(packagePrice, rules, usages).Lines
            .Where(a => returned.Contains(a.Key))
            .ToDictionary(a => a.Key, a => a.Covered);
    }

    /// <summary>What a return names as returned: its description, less the IP pharmacy's "Returned: ".</summary>
    public static string ItemReturned(string description) =>
        description.StartsWith(ReturnedPrefix, StringComparison.Ordinal) ? description[ReturnedPrefix.Length..] : description;

    /// <summary>
    /// What crediting <paramref name="returns"/> on the finalized <paramref name="bill"/> takes off the payer's and the
    /// patient's shares, as the bill split them. Each return is taken as the bill would have taken it: its package gives
    /// back what it absorbed, the rest is credited at the sale's tariff concession, less the returned units' share of their
    /// sale line's staff line discount (the return's line discount, negative), with its share of the bill discount on what is
    /// left after the returns before it (<see cref="LateReturn.ValueBefore"/>; both in turn, <see cref="DiscountsReturned"/>),
    /// and GST at its rate. The payer's share is worked out again
    /// with the returns on the bill's co-pay and cap, so a payer capped at its approved amount still pays it, and the whole
    /// credit is the patient's. Each return's credit is set against the bill lines that charged the same service at the same
    /// GST rate (the line it came from first), none beyond what is left of it after <paramref name="creditedBefore"/>, what
    /// earlier credit notes took off each line.
    /// </summary>
    public static Result<ReturnCredit> Split(Bill bill, IReadOnlyList<LateReturn> returns, IReadOnlyDictionary<Guid, decimal> creditedBefore)
    {
        ArgumentNullException.ThrowIfNull(bill);
        ArgumentNullException.ThrowIfNull(returns);
        ArgumentNullException.ThrowIfNull(creditedBefore);

        // A bill free of cost by law charged nothing, so a return of it gives nothing back. The bill discount was shared out on
        // the lines that allow one, but for a return that gave back its own sale's (BillTotalsCalculator).
        var free = bill.FreeTreatmentReason is not null;
        var discountBase = DiscountBase(bill);
        var amounts = returns.Select(r => free ? 0m : -Net(r.Line, bill.BillDiscountAmount, discountBase, r.ValueBefore)).ToArray();
        var payer = free ? 0m : PayerPart(bill, returns, amounts);

        // The payer's part goes to the returns it pays for, in proportion; the rest of each is the patient's.
        var payerShares = new decimal[returns.Count];
        var payable = Enumerable.Range(0, returns.Count).Where(i => returns[i].Line.PayerPayable && amounts[i] > 0m).ToList();
        if (payer > 0m && payable.Count > 0)
        {
            var basis = payable.Sum(i => amounts[i]);
            foreach (var i in payable)
            {
                payerShares[i] = Money.Round(payer * amounts[i] / basis);
            }

            var largest = payable.MaxBy(i => amounts[i]);
            payerShares[largest] += payer - payerShares.Sum();
            foreach (var i in payable)
            {
                payerShares[i] = Math.Clamp(payerShares[i], 0m, amounts[i]);
            }
        }

        var parts = returns.Select((r, i) => new ReturnCreditPart(r.ChargeId, payerShares[i], amounts[i] - payerShares[i])).ToList();
        var left = bill.Lines.ToDictionary(l => l.Id, l => l.NetAmount - creditedBefore.GetValueOrDefault(l.Id));
        var credited = new Dictionary<Guid, (decimal Payer, decimal Patient)>();
        for (var i = 0; i < returns.Count; i++)
        {
            if (parts[i].Amount == 0m)
            {
                continue;
            }

            var candidates = Candidates(bill, returns[i]);
            var unplaced = Place(candidates, left, credited, parts[i].Payer, payer: true) + Place(candidates, left, credited, parts[i].Patient, payer: false);
            if (unplaced > 0m)
            {
                return Error.Rule("billing.return_not_on_bill",
                    $"{returns[i].Description} is not on bill {bill.BillNumber}, or is credited on it already, so its return cannot be credited on it.");
            }
        }

        return new ReturnCredit(parts, credited.Select(c => new ReturnCreditLine(c.Key, c.Value.Payer, c.Value.Patient)).ToList());
    }

    /// <summary>
    /// A return's value as a line of the bill: negative, GST included (as <see cref="BillTotalsCalculator"/> takes a credit
    /// line, the line discount it gives back of its sale's included), with its share of the bill discount taken after the
    /// returns worth <paramref name="valueBefore"/> (<see cref="BillDiscountReturned"/>).
    /// </summary>
    private static decimal Net(BillLineInput line, decimal billDiscount, decimal discountBase, decimal valueBefore)
    {
        var afterLine = line.DiscountAllowed
            ? AfterLine(line.Gross, line.PackageCovered, line.TariffDiscountPercent, -line.LineDiscount).Value
            : Math.Min(Money.Round(line.Gross) - Math.Min(Money.Round(line.PackageCovered), 0m), 0m);
        var share = line.DiscountAllowed ? BillDiscountReturned(valueBefore, afterLine, billDiscount, discountBase) : 0m;
        var taxable = afterLine - share;
        var tax = line.TaxRate > 0m ? Money.PercentOf(taxable, line.TaxRate) : 0m;
        return taxable + tax;
    }

    /// <summary>How much less the payer pays once the returns are taken off what it pays for, on the bill's co-pay and cap.</summary>
    private static decimal PayerPart(Bill bill, IReadOnlyList<LateReturn> returns, decimal[] amounts)
    {
        if (!bill.HasPayer)
        {
            return 0m;
        }

        var returned = Enumerable.Range(0, returns.Count).Where(i => returns[i].Line.PayerPayable).Sum(i => amounts[i]);
        var payable = bill.Lines.Where(l => l.IsPayerPayable).Sum(l => l.NetAmount) - returned;
        var coPay = payable > 0m ? Money.PercentOf(payable, Math.Clamp(bill.CoPayPercent, 0m, 100m)) : 0m;
        var payerAfter = Math.Max(Math.Min(payable - coPay, bill.PayerCoverageLimit ?? decimal.MaxValue), 0m);
        return Math.Clamp(bill.PayerAmount - payerAfter, 0m, returned);
    }

    /// <summary>
    /// The bill lines a return is credited against: charged lines of the same service and GST rate, worth something; the
    /// one it came from first (the same item, named as the return names it), then at its price, then the latest.
    /// </summary>
    private static List<BillLine> Candidates(Bill bill, LateReturn returned)
    {
        var name = ItemReturned(returned.Description);
        return bill.Lines
            .Where(l => l.ServiceItemId == returned.ServiceItemId && l.TaxRate == returned.Line.TaxRate && l.Quantity > 0m && l.NetAmount > 0m)
            .OrderByDescending(l => string.Equals(l.Description, name, StringComparison.Ordinal))
            .ThenByDescending(l => l.UnitPrice == returned.UnitPrice)
            .ThenByDescending(l => l.SortOrder)
            .ToList();
    }

    /// <summary>Sets <paramref name="amount"/> against the candidates, each up to what is left of it; returns what found no room.</summary>
    private static decimal Place(
        List<BillLine> candidates, Dictionary<Guid, decimal> left, Dictionary<Guid, (decimal Payer, decimal Patient)> credited, decimal amount, bool payer)
    {
        foreach (var line in candidates)
        {
            if (amount <= 0m)
            {
                break;
            }

            var room = Math.Min(left[line.Id], amount);
            if (room <= 0m)
            {
                continue;
            }

            var before = credited.GetValueOrDefault(line.Id);
            credited[line.Id] = payer ? (before.Payer + room, before.Patient) : (before.Payer, before.Patient + room);
            left[line.Id] -= room;
            amount -= room;
        }

        return amount;
    }
}

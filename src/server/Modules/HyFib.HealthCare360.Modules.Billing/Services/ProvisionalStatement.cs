using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Bills;
using HyFib.HealthCare360.Modules.Billing.Features.Inpatient;

namespace HyFib.HealthCare360.Modules.Billing.Services;

/// <summary>
/// The arithmetic of a provisional bill, from the final bill's lines as staged: each line under its claim head, the heads'
/// sums, the totals A to E, and the patient-share estimate. Nothing is rounded here that the final bill did not round: every
/// amount is a sum of the lines' own.
/// </summary>
internal static class ProvisionalStatement
{
    /// <summary>
    /// Each line under its claim head (<see cref="ClaimHeads.Assign"/>), in the form's order of heads, then by day, then as on
    /// the bill; a non-payable line with the reason its payer's rule gives.
    /// </summary>
    /// <param name="rooms">Each line's room kind, by charge (beds only; Inpatient sets it from the ward).</param>
    /// <param name="reason">Why a line the payer's rules exclude is excluded.</param>
    public static IReadOnlyList<ProvisionalLine> Lines(
        IReadOnlyList<BillLineDto> lines, IReadOnlyDictionary<Guid, RoomCharge?> rooms, Func<BillLineDto, string> reason)
    {
        var heads = ClaimHeads.Assign([.. lines.Select(l => new ClaimLine(
            l.ServiceCode, l.Category, rooms.GetValueOrDefault(l.ChargeId), l.ServiceDate))]);
        return [.. lines
            .Select((line, i) => new ProvisionalLine(line, heads[i], line.IsPayerPayable ? null : reason(line)))
            .Select((line, order) => (line, order))
            .OrderBy(x => x.line.Head)
            .ThenBy(x => BillingTime.LocalDate(x.line.Line.ServiceDate))
            .ThenBy(x => x.order)
            .Select(x => x.line)];
    }

    /// <summary>Every head of the form, in its order, with its lines' sums; a head with no lines sums to nothing.</summary>
    public static IReadOnlyList<ProvisionalHead> Heads(IReadOnlyList<ProvisionalLine> lines) =>
    [
        .. ClaimHeads.All.Select(info =>
        {
            var of = lines.Where(l => l.Head == info.Head).Select(l => l.Line).ToList();
            var net = of.Sum(l => l.NetAmount);
            var nonPayable = of.Where(l => !l.IsPayerPayable).Sum(l => l.NetAmount);
            return new ProvisionalHead(
                info.Head, info.Name, info.RoomPricing, of.Sum(l => l.GrossAmount),
                of.Sum(l => l.PackageCoveredAmount + l.TariffDiscountAmount + l.LineDiscountAmount + l.BillDiscountShare),
                of.Sum(l => l.CgstAmount + l.SgstAmount + l.IgstAmount), net, nonPayable, net - nonPayable);
        }),
    ];

    /// <summary>
    /// A to E: A the lines' net, B the net of the lines the payer's rules exclude, C = A − B presented to the insurer, D the
    /// amount approved so far, and E = C − D the further approval asked for (never below nothing).
    /// </summary>
    public static (decimal A, decimal B, decimal C, decimal D, decimal E) Amounts(IReadOnlyList<ProvisionalLine> lines, decimal approvedSoFar)
    {
        var a = lines.Sum(l => l.Line.NetAmount);
        var b = lines.Where(l => !l.Line.IsPayerPayable).Sum(l => l.Line.NetAmount);
        var c = a - b;
        return (a, b, c, approvedSoFar, Math.Max(c - approvedSoFar, 0m));
    }

    /// <summary>
    /// What the family is estimated to pay if the insurer approves what is presented: the non-payable items and the co-pay on
    /// what is presented (as the final bill takes it, <see cref="BillTotalsCalculator"/>), less the deposit held.
    /// </summary>
    public static ProvisionalPatientShare Share(decimal nonPayable, decimal presented, decimal coPayPercent, decimal depositHeld)
    {
        var coPay = presented > 0 ? Money.PercentOf(presented, Math.Clamp(coPayPercent, 0m, 100m)) : 0m;
        var estimated = nonPayable + coPay;
        return new ProvisionalPatientShare(nonPayable, coPayPercent, coPay, estimated, depositHeld, estimated - depositHeld);
    }
}

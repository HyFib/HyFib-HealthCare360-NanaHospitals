using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Common;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.OperationTheatre;
using HyFib.HealthCare360.Modules.SupplyChain.Services;

namespace HyFib.HealthCare360.Modules.SpecialtyCare.Services;

/// <summary>
/// Gives back implants and consumables recorded for an operation that did not take place, or was entered by mistake before
/// it started: the charge is withdrawn from the patient's bill, the OT store takes the stock back, and the line goes. Runs
/// in the caller's transaction (the store's locks need one) and saves nothing: the caller saves with <see cref="SaveAsync"/>
/// and commits. If Billing cannot withdraw a charge (its bill is finalised), the line is refused and nothing is given back.
/// </summary>
public sealed class SurgeryMaterialReturns(HospitalDbContext db, SpecialtyChargeService charges, StockService stock)
{
    /// <summary>The source reference of an implant or consumable line's charge.</summary>
    internal static string ChargeReference(SurgeryMaterial material) => $"{material.SurgeryBookingId}:material:{material.Id}";

    /// <summary>Gives back one line (<paramref name="reason"/> goes on the charge's cancellation and the stock return).</summary>
    public async Task<Result> ReturnAsync(SurgeryMaterial material, string reason, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(material);
        if (material.ChargeStatus == ChargeStatus.Posted)
        {
            var cancelled = await charges.CancelAsync(ChargeSources.Ot, ChargeReference(material), reason, ct);
            if (cancelled.Status == ChargeStatus.Failed)
            {
                return Error.Rule("surgery.charge_cancel_failed", $"The charge for {material.ItemName} could not be withdrawn: {cancelled.Error}");
            }
        }

        if (material.SupplyItemId is not null)
        {
            var returned = await stock.ReverseConsumptionAsync(new StockReference(OtClinicalService.StockSource, material.Id, null, reason), ct);
            if (returned.IsFailure)
            {
                return returned.Error!;
            }
        }

        db.Remove(material);
        return Result.Success();
    }

    /// <summary>
    /// Gives back every line of the operation still standing (none is superseded or a correction before the operation starts):
    /// how many lines went back, or the refusal of the first that could not.
    /// </summary>
    public async Task<Result<int>> ReturnAllAsync(SurgeryBooking booking, string reason, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(booking);
        var lines = await db.Set<SurgeryMaterial>()
            .Where(m => m.SurgeryBookingId == booking.Id && m.SupersededAt == null)
            .OrderBy(m => m.CreatedAt)
            .ToListAsync(ct);
        foreach (var line in lines)
        {
            var returned = await ReturnAsync(line, reason, ct);
            if (returned.IsFailure)
            {
                return returned.Error!;
            }
        }

        return lines.Count;
    }

    /// <summary>Saves the returns with whatever else the caller changed, a stock row changed meanwhile refused as the store refuses it.</summary>
    public Task<Result> SaveAsync(CancellationToken ct) => stock.SaveAsync(ct);
}

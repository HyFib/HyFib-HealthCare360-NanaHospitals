using HyFib.HealthCare360.Modules.Pharmacy.Domain;

namespace HyFib.HealthCare360.Modules.Pharmacy.Tests;

/// <summary>A line returned at its own share, as a return plans it (<see cref="PharmacySaleItem.RefundFor"/>), for the tests.</summary>
internal static class SaleItemReturns
{
    public static Result<decimal> Return(this PharmacySaleItem item, decimal quantity)
    {
        var refund = item.RefundFor(quantity);
        if (refund.IsFailure)
        {
            return refund;
        }

        var returned = item.Return(quantity, refund.Value);
        return returned.IsFailure ? returned.Error! : refund;
    }
}

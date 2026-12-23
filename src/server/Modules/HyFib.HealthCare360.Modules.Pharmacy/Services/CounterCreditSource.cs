using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.Pharmacy.Services;

/// <summary>
/// The counter's credit bills a patient still owes (<see cref="ICounterCreditSource"/>). A cancelled sale and one paid or
/// returned since owe nothing, so neither is among them.
/// </summary>
internal sealed class CounterCreditSource(HospitalDbContext db) : ICounterCreditSource
{
    public async Task<IReadOnlyList<CounterCreditBill>> OwedAsync(Guid patientId, DateTimeOffset from, DateTimeOffset? to, CancellationToken cancellationToken) =>
        await db.Set<PharmacySale>().AsNoTracking()
            .Where(s => s.PatientId == patientId && s.DueAmount > 0 && s.SoldAt >= from && (to == null || s.SoldAt <= to))
            .OrderBy(s => s.SoldAt)
            .Select(s => new CounterCreditBill(s.InvoiceNumber, s.SoldAt, s.NetAmount, s.PaidAmount, s.DueAmount))
            .ToListAsync(cancellationToken);
}

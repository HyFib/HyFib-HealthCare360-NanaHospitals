using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;

namespace HyFib.HealthCare360.Modules.Pharmacy.Services;

/// <summary>
/// One Schedule H medicine handed out: a line of the register Rule 65 of the Drugs and Cosmetics Rules 1945 asks the
/// pharmacy to keep (date of supply, who it went to, who prescribed it, the drug, batch and quantity). Quantity is what was
/// kept, net of returns. The patient's and the prescriber's addresses are not on the line: <see cref="ScheduleHRegisterQuery"/>
/// reads them from the patient record and the facility.
/// </summary>
public sealed record ScheduleHLine(
    DateTimeOffset IssuedAt,
    string DocumentNumber,
    string Source,
    Guid FacilityId,
    Guid? PatientId,
    string? PatientName,
    string? PrescriberName,
    string? PrescriberRegistrationNumber,
    string? PrescriptionNumber,
    DateOnly? PrescriptionDate,
    string ItemName,
    string BatchNumber,
    DateOnly? ExpiryDate,
    decimal Quantity);

/// <summary>
/// The Schedule H register's rows, shared by the pharmacy's register screen and CSV export and by the Schedule H report, so
/// the two always list the same sales. Translatable to SQL; the callers cap and page it.
/// </summary>
public static class ScheduleHRegisterQuery
{
    /// <summary>Schedule H medicines sold at the counters (cancelled invoices and fully returned lines left out).</summary>
    public static IQueryable<ScheduleHLine> Sales(HospitalDbContext db, DateTimeOffset start, DateTimeOffset end, Guid? storeId) =>
        from i in db.Set<PharmacySaleItem>().AsNoTracking()
        join s in db.Set<PharmacySale>() on i.PharmacySaleId equals s.Id
        where i.Schedule == DrugSchedule.H && s.Status != SaleStatus.Cancelled && s.SoldAt >= start && s.SoldAt < end
              && i.Quantity - i.ReturnedQuantity > 0 && (storeId == null || s.StoreId == storeId)
        select new ScheduleHLine(
            s.SoldAt, s.InvoiceNumber, "Pharmacy sale", s.FacilityId, s.PatientId, s.CustomerName, s.PrescriberName, s.PrescriberRegistrationNumber,
            s.PrescriptionNumber, s.PrescriptionDate, i.ItemName, i.BatchNumber, i.ExpiryDate, i.Quantity - i.ReturnedQuantity);

    /// <summary>Schedule H medicines issued to the wards for an admitted patient (the prescriber is on the prescription, not the issue).</summary>
    public static IQueryable<ScheduleHLine> WardIssues(HospitalDbContext db, DateTimeOffset start, DateTimeOffset end, Guid? storeId) =>
        from l in db.Set<IpIssueLine>().AsNoTracking()
        join i in db.Set<IpIssue>() on l.IpIssueId equals i.Id
        join p in db.Set<Patient>() on i.PatientId equals p.Id
        where l.Schedule == DrugSchedule.H && i.IssuedAt >= start && i.IssuedAt < end && l.Quantity - l.ReturnedQuantity > 0
              && (storeId == null || i.StoreId == storeId)
        select new ScheduleHLine(
            i.IssuedAt, i.Number, "IP issue", i.FacilityId, i.PatientId, p.FullName, null, null, null, null, l.ItemName, l.BatchNumber, l.ExpiryDate,
            l.Quantity - l.ReturnedQuantity);

    /// <summary>The patients' addresses, one line each, for the patients of a page of the register (the address fields only).</summary>
    public static async Task<Dictionary<Guid, string>> PatientAddressesAsync(HospitalDbContext db, IEnumerable<Guid?> patientIds, CancellationToken ct)
    {
        var result = new Dictionary<Guid, string>();
        foreach (var chunk in patientIds.OfType<Guid>().Distinct().Chunk(1000))
        {
            var ids = chunk.ToList();
            var found = await db.Set<Patient>().IgnoreQueryFilters([HospitalDbContext.SoftDeleteFilter]).AsNoTracking()
                .Where(p => ids.Contains(p.Id))
                .Select(p => new { p.Id, p.Address.Line1, p.Address.Line2, p.Address.City, p.Address.District, p.Address.State, p.Address.PinCode })
                .ToListAsync(ct);
            foreach (var p in found)
            {
                var address = new Address { Line1 = p.Line1, Line2 = p.Line2, City = p.City, District = p.District, State = p.State, PinCode = p.PinCode }.ToString();
                if (address.Length > 0)
                {
                    result[p.Id] = address;
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Where a prescriber practises, as the register records it: the facility's address. The hospital's own prescribers practise
    /// there; the practitioner master keeps no address of its own, and an outside prescriber's address is not taken at the counter.
    /// </summary>
    public static async Task<Dictionary<Guid, string>> FacilityAddressesAsync(HospitalDbContext db, IEnumerable<Guid> facilityIds, CancellationToken ct)
    {
        var ids = facilityIds.Distinct().ToList();
        var found = await db.Set<Facility>().AsNoTracking()
            .Where(f => ids.Contains(f.Id))
            .Select(f => new { f.Id, f.Name, f.Address.Line1, f.Address.Line2, f.Address.City, f.Address.District, f.Address.State, f.Address.PinCode })
            .ToListAsync(ct);
        return found.ToDictionary(
            f => f.Id,
            f => string.Join(", ", new[]
            {
                f.Name, new Address { Line1 = f.Line1, Line2 = f.Line2, City = f.City, District = f.District, State = f.State, PinCode = f.PinCode }.ToString(),
            }.Where(part => !string.IsNullOrWhiteSpace(part))));
    }
}

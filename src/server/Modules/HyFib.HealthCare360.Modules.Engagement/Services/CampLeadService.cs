using System.Globalization;
using HyFib.HealthCare360.Modules.Engagement.Domain;
using HyFib.HealthCare360.Modules.Engagement.Features.Leads;
using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Services;
using HyFib.HealthCare360.Platform.Numbering;

namespace HyFib.HealthCare360.Modules.Engagement.Services;

/// <summary>
/// Puts the people of a medical camp into the CRM as leads (CRM-01), to be called and brought to the hospital. Only those who
/// agreed to be called (<see cref="CampVisitor.MayContact"/>), and only what a call needs: name, age, phone numbers and which
/// camp. Vital signs and the Aadhaar number stay in the camp's records, since CRM staff may not see those.
/// </summary>
public sealed class CampLeadService(HospitalDbContext db, INumberSeries numbers)
{
    /// <summary>Adds whoever is not there yet. It can be run again as more people are recorded.</summary>
    public async Task<Result<CampLeadsAdded>> AddAsync(Guid campId, CancellationToken ct)
    {
        // Two administrators adding the same camp take turns, so nobody is added twice.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await CampVisitorService.LockCampAsync(db, campId, ct);
        var camp = await db.Set<MedicalCamp>().AsNoTracking().FirstOrDefaultAsync(c => c.Id == campId, ct);
        if (camp is null)
        {
            return Error.NotFound(nameof(MedicalCamp), campId);
        }

        var people = await db.Set<CampVisitor>().AsNoTracking().Where(v => v.CampId == campId && !v.IsEnteredInError).OrderBy(v => v.SerialNumber).ToListAsync(ct);
        var agreed = people.Where(v => v.MayContact).ToList();
        var reachable = agreed.Where(v => (v.Phone ?? v.AlternatePhone) is not null).ToList();

        // Whatever became of the lead since: one marked lost, or taken off the list, is not opened again.
        var ids = reachable.Select(v => v.Id).ToList();
        var linked = (await db.Set<Lead>().IgnoreQueryFilters().Where(l => l.CampVisitorId != null && ids.Contains(l.CampVisitorId.Value))
            .Select(l => l.CampVisitorId!.Value).ToListAsync(ct)).ToHashSet();

        // Someone who enquired before the camp, by the number and the name: a family shares a phone.
        var phones = reachable.Select(v => v.Phone ?? v.AlternatePhone).ToList();
        var open = await db.Set<Lead>().AsNoTracking()
            .Where(l => phones.Contains(l.Phone) && (l.Status == LeadStatus.New || l.Status == LeadStatus.Contacted || l.Status == LeadStatus.Qualified))
            .Select(l => new { l.Phone, l.Name }).ToListAsync(ct);

        var fresh = reachable
            .Where(v => !linked.Contains(v.Id) && !open.Any(l => l.Phone == (v.Phone ?? v.AlternatePhone) && LeadMatching.IsSameFullName(l.Name, v.Name)))
            .ToList();
        var detail = string.Create(CultureInfo.InvariantCulture, $"{camp.Name}, {camp.Place}, {camp.CampDate:d MMM yyyy}");
        foreach (var visitor in fresh)
        {
            var phone = visitor.Phone ?? visitor.AlternatePhone;
            db.Add(new Lead
            {
                FacilityId = camp.FacilityId,
                LeadNumber = await numbers.NextAsync(EngagementNumberSeries.Lead, camp.FacilityId, ct),
                Name = visitor.Name,
                Phone = phone,
                AgeYears = visitor.AgeYears,
                Source = LeadSource.HealthCamp,
                SourceDetail = detail.Length > 200 ? detail[..200] : detail,
                Notes = visitor.AlternatePhone is { } other && other != phone ? $"Alternate number {other}." : null,
                CampVisitorId = visitor.Id,

                // Nobody's yet: whoever works the leads takes them, not the administrator who added them.
                OwnerUserId = null,
            });
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new CampLeadsAdded(fresh.Count, reachable.Count - fresh.Count, people.Count - agreed.Count, agreed.Count - reachable.Count);
    }
}

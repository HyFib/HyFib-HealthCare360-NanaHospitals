using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Platform.Settings;

namespace HyFib.HealthCare360.Modules.Inpatient.Services;

/// <summary>
/// A stay as the documents of a stay print it (<see cref="IStayDetailsSource"/>): Clinical's discharge summary and Billing's
/// claim documents. Read in every facility, as <see cref="AdmissionDirectory"/> reads it. Its days are the days the bill
/// charges: <see cref="BedDayCalculator"/> over the stay's bed history under the facility's bed-day policy, as
/// <see cref="InpatientChargeService"/> counts them, and a critical-care day is one the bill charges as intensive care.
/// The ward, bed and bed class of each period are read as they are named now, removed or not: they are history.
/// </summary>
internal sealed class StayDetailsSource(HospitalDbContext db, ISettingsService settings, TimeProvider time) : IStayDetailsSource
{
    public async Task<StayDetails?> FindAsync(Guid admissionId, DateTimeOffset? countTo, CancellationToken cancellationToken)
    {
        var admission = await db.Set<Admission>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == admissionId, cancellationToken);
        if (admission is null || admission.Status == AdmissionStatus.Cancelled)
        {
            return null;
        }

        var assignments = await db.Set<BedAssignment>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(b => b.AdmissionId == admissionId)
            .OrderBy(b => b.FromAt)
            .ToListAsync(cancellationToken);
        var wardIds = assignments.Select(b => b.WardId).Distinct().ToList();
        var bedIds = assignments.Select(b => b.BedId).Distinct().ToList();
        var classIds = assignments.Select(b => b.BedServiceItemId).OfType<Guid>().Distinct().ToList();
        var wards = await db.Set<Ward>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter, HospitalDbContext.SoftDeleteFilter]).AsNoTracking()
            .Where(w => wardIds.Contains(w.Id))
            .ToDictionaryAsync(w => w.Id, w => w.Name, cancellationToken);
        var beds = await db.Set<Bed>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter, HospitalDbContext.SoftDeleteFilter]).AsNoTracking()
            .Where(b => bedIds.Contains(b.Id))
            .ToDictionaryAsync(b => b.Id, b => b.Label, cancellationToken);
        var classes = await db.Set<ServiceItem>().IgnoreQueryFilters([HospitalDbContext.SoftDeleteFilter]).AsNoTracking()
            .Where(s => classIds.Contains(s.Id))
            .ToDictionaryAsync(s => s.Id, s => s.Name, cancellationToken);

        var policy = await InpatientChargeService.PolicyAsync(settings, admission.FacilityId, cancellationToken);
        var days = DaysOf(
            admission,
            [.. assignments.Select(b => new BedStay(b.FromAt, b.ToAt, b.BedServiceItemId, b.WardId, b.IsCriticalCare))],
            countTo,
            time.GetUtcNow(),
            policy);

        var record = new StayDetails(
            admission.Id,
            admission.AdmissionNumber,
            admission.PatientId,
            KindOf(admission.Type),
            SourceOf(admission.Source),
            admission.AdmittedAt,
            admission.ProvisionalDiagnosis,
            admission.ReferredBy,
            admission.IsMlc,
            admission.MlcNumber,
            admission.DischargeInitiatedAt,
            admission.DischargeType is { } type ? EndingOf(type) : null,
            admission.DischargedAt,
            admission.DischargeNotes,
            [
                .. assignments.Select(b => new StayBedPeriod(
                    wards.GetValueOrDefault(b.WardId) ?? string.Empty,
                    beds.GetValueOrDefault(b.BedId) ?? string.Empty,
                    b.BedServiceItemId is { } bedClass ? classes.GetValueOrDefault(bedClass) : null,
                    b.IsCriticalCare,
                    b.FromAt,
                    b.ToAt,
                    b.Reason == BedAssignmentReason.Transfer ? b.TransferReason : null)),
            ],
            days);

        if (admission.DischargeType is not (DischargeType.Lama or DischargeType.Dama or DischargeType.Absconded or DischargeType.Expired))
        {
            return record;
        }

        var declaration = await db.Set<DischargeDeclaration>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .FirstOrDefaultAsync(d => d.AdmissionId == admissionId && d.Type == admission.DischargeType, cancellationToken);
        return declaration is null ? record : WithDeclaration(record, declaration);
    }

    public async Task<IReadOnlyDictionary<Guid, string>> WardsAsync(IReadOnlyCollection<Guid> admissionIds, CancellationToken cancellationToken)
    {
        if (admissionIds.Count == 0)
        {
            return new Dictionary<Guid, string>();
        }

        var beds = await db.Set<BedAssignment>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(b => admissionIds.Contains(b.AdmissionId))
            .Select(b => new { b.AdmissionId, b.WardId, b.FromAt })
            .ToListAsync(cancellationToken);
        var last = beds.GroupBy(b => b.AdmissionId).ToDictionary(g => g.Key, g => g.MaxBy(b => b.FromAt)!.WardId);
        var wardIds = last.Values.Distinct().ToList();
        var wards = await db.Set<Ward>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter, HospitalDbContext.SoftDeleteFilter]).AsNoTracking()
            .Where(w => wardIds.Contains(w.Id))
            .ToDictionaryAsync(w => w.Id, w => w.Name, cancellationToken);
        return last.Where(stay => wards.ContainsKey(stay.Value)).ToDictionary(stay => stay.Key, stay => wards[stay.Value]);
    }

    /// <summary>
    /// The stay's days as its bill charges them (<see cref="BedDayCalculator.DueDays"/>), counted to <see cref="EndOfCount"/>:
    /// a discharge the summary records for later today or after counts to it, as the final bill will once it comes. A day is
    /// critical care when the bed the patient was in at its census point was, as the bill charges it intensive care.
    /// </summary>
    internal static StayDays DaysOf(Admission admission, IReadOnlyList<BedStay> beds, DateTimeOffset? countTo, DateTimeOffset now, BedDayPolicy policy)
    {
        var endedAt = EndOfCount(admission, countTo, now);
        var days = BedDayCalculator.DueDays(admission.AdmittedAt, endedAt, beds, endedAt is { } end && end > now ? end : now, policy);
        return new StayDays(days.Count, days.Count(d => d.IsCriticalCare), policy == BedDayPolicy.CalendarDay);
    }

    /// <summary>
    /// Where the stay's days are counted to: its discharge; while it goes on, the discharge the caller records
    /// (<paramref name="countTo"/>); else, once the discharge has begun, now, as the final bill drafted then counts them; else
    /// no end, and only the census points already passed count.
    /// </summary>
    internal static DateTimeOffset? EndOfCount(Admission admission, DateTimeOffset? countTo, DateTimeOffset now) =>
        admission.DischargedAt
        ?? countTo
        ?? (admission.Status == AdmissionStatus.DischargeInitiated ? now : null);

    internal static StayDetails WithDeclaration(StayDetails record, DischargeDeclaration declaration) => declaration.Type switch
    {
        DischargeType.Lama or DischargeType.Dama when declaration.SignedBy is { } signer => record with
        {
            AgainstAdvice = new StayAgainstAdvice(
                SignerOf(signer),
                declaration.SignatoryName,
                declaration.SignatoryRelationship,
                declaration.RisksExplainedByName,
                declaration.WitnessName,
                declaration.SignedFormFileId is not null),
        },
        DischargeType.Absconded => record with
        {
            Absconding = new StayAbsconding(
                declaration.LastSeenAt,
                declaration.SearchedBy,
                declaration.PoliceInformed,
                declaration.PoliceStation,
                declaration.PoliceReference,
                declaration.RelativesInformed,
                declaration.RelativeInformed),
        },
        DischargeType.Expired => record with
        {
            DeathCertificateNumber = declaration.DeathCertificateNumber,
            CertificatePendingPostMortem = declaration.CertificatePendingPostMortem,
        },
        _ => record,
    };

    internal static StayAdmissionKind KindOf(AdmissionType type) => type switch
    {
        AdmissionType.Elective => StayAdmissionKind.Elective,
        AdmissionType.Emergency => StayAdmissionKind.Emergency,
        AdmissionType.DayCare => StayAdmissionKind.DayCare,
        AdmissionType.Maternity => StayAdmissionKind.Maternity,
        AdmissionType.TransferIn => StayAdmissionKind.TransferIn,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "An admission type the documents of a stay do not know."),
    };

    internal static StayAdmissionSource SourceOf(AdmissionSource source) => source switch
    {
        AdmissionSource.OutPatient => StayAdmissionSource.OutPatient,
        AdmissionSource.Emergency => StayAdmissionSource.Emergency,
        AdmissionSource.Referral => StayAdmissionSource.Referral,
        AdmissionSource.Direct => StayAdmissionSource.Direct,
        _ => throw new ArgumentOutOfRangeException(nameof(source), source, "An admission source the documents of a stay do not know."),
    };

    internal static StayEnding EndingOf(DischargeType type) => type switch
    {
        DischargeType.Normal => StayEnding.Normal,
        DischargeType.Referred => StayEnding.Referred,
        DischargeType.Lama => StayEnding.Lama,
        DischargeType.Dama => StayEnding.Dama,
        DischargeType.Absconded => StayEnding.Absconded,
        DischargeType.Expired => StayEnding.Expired,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "A discharge type the documents of a stay do not know."),
    };

    internal static StayFormSigner SignerOf(AgainstAdviceSignatory signer) => signer switch
    {
        AgainstAdviceSignatory.Patient => StayFormSigner.Patient,
        AgainstAdviceSignatory.Relative => StayFormSigner.Relative,
        AgainstAdviceSignatory.RefusedToSign => StayFormSigner.RefusedToSign,
        _ => throw new ArgumentOutOfRangeException(nameof(signer), signer, "A signatory the documents of a stay do not know."),
    };
}

using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.BloodBank;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Common;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Dialysis;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.OperationTheatre;
using HyFib.HealthCare360.Platform.Messaging;

namespace HyFib.HealthCare360.Modules.SpecialtyCare.Services;

/// <summary>
/// Keeps the local admission projection in step with Inpatient (by id only), so OT, blood and IP dialysis charges
/// land on the running IP bill, brings the patient's work booked before the stay into it (waiting surgeries, open blood
/// requests and units still on the ward, dialysis sessions still to come), and tidies up work that cannot continue once
/// the admission ends (discharge or cancellation).
/// <para>
/// It keeps a copy in step (MODULE-ROLLOUT-PLAN.md, section 3.4), so it runs whether or not the theatre, dialysis or the
/// blood bank is on: a copy with holes could not be mended when they are turned on.
/// </para>
/// </summary>
internal sealed class AdmissionEventHandlers(HospitalDbContext db, TimeProvider time) :
    IDomainEventHandler<PatientAdmitted>,
    IDomainEventHandler<PatientDischarged>,
    IDomainEventHandler<AdmissionCancelled>
{
    public async Task HandleAsync(PatientAdmitted domainEvent, CancellationToken cancellationToken)
    {
        var existing = await db.Set<AdmissionRecord>().IgnoreQueryFilters().FirstOrDefaultAsync(a => a.Id == domainEvent.AdmissionId, cancellationToken);
        if (existing is not null)
        {
            return;
        }

        db.Add(new AdmissionRecord
        {
            Id = domainEvent.AdmissionId,
            FacilityId = domainEvent.FacilityId,
            PatientId = domainEvent.PatientId,
            VisitId = domainEvent.VisitId,
            AdmissionNumber = domainEvent.AdmissionNumber,
            AdmittedAt = domainEvent.AdmittedAt,
        });

        // A surgery booked at this hospital before the admission (at the OPD, or with no visit) and still waiting for its day
        // belongs to the stay from now on: its theatre and implant charges go to the running IP bill and count for the
        // discharge clearance. Its visit is kept, so that it can be given back if the stay ends first (CloseAsync).
        var waiting = await db.Set<SurgeryBooking>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(b => b.PatientId == domainEvent.PatientId && b.FacilityId == domainEvent.FacilityId && b.AdmissionId == null
                        && (b.Status == SurgeryStatus.Requested || b.Status == SurgeryStatus.Scheduled || b.Status == SurgeryStatus.Postponed))
            .ToListAsync(cancellationToken);
        waiting.ForEach(b => b.AdmissionId = domainEvent.AdmissionId);

        // Blood asked for before the admission (in casualty, at the OPD) is the stay's from now on, as long as it is still
        // being worked on or a unit of it is still on the ward: what it is charged from now goes to the running IP bill, and a
        // unit being transfused holds the discharge (TransfusionDischargeHolds) under the stay's lock. Its visit is kept, so it
        // can be given back if the stay ends first (CloseAsync), and its consent still counts from when it was asked for.
        var issues = db.Set<BloodIssue>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]);
        var transfusions = db.Set<Transfusion>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]);
        var requests = await db.Set<BloodRequest>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(r => r.PatientId == domainEvent.PatientId && r.FacilityId == domainEvent.FacilityId && r.AdmissionId == null
                        && r.Status != BloodRequestStatus.Cancelled
                        && ((r.Status != BloodRequestStatus.Issued && r.Status != BloodRequestStatus.Closed)
                            || issues.Any(i => i.RequestId == r.Id && i.ReturnedAt == null
                                               && !transfusions.Any(t => t.IssueId == i.Id && t.Status != TransfusionStatus.InProgress))))
            .ToListAsync(cancellationToken);
        requests.ForEach(r => r.AdmissionId = domainEvent.AdmissionId);

        // Dialysis booked for the days of the stay (or running as the patient is admitted) is IP dialysis: charged to the stay.
        var from = SpecialtyClock.ToLocalDate(domainEvent.AdmittedAt);
        var sessions = await db.Set<DialysisSession>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(s => s.PatientId == domainEvent.PatientId && s.FacilityId == domainEvent.FacilityId && s.AdmissionId == null
                        && (s.Status == DialysisSessionStatus.InProgress || (s.Status == DialysisSessionStatus.Scheduled && s.ScheduledDate >= from)))
            .ToListAsync(cancellationToken);
        sessions.ForEach(s => s.AdmissionId = domainEvent.AdmissionId);
    }

    /// <summary>
    /// On discharge: close the projection; cancel surgeries still waiting that were booked during the stay (a new
    /// admission gets a new booking) and give back those booked before it; cancel open blood requests without issued units
    /// made during the stay and free their reserved units for others, and give back those asked for before it; detach future
    /// dialysis sessions from the closed admission so they bill as out-patient sessions (one booked before the stay keeps its visit).
    /// </summary>
    public Task HandleAsync(PatientDischarged domainEvent, CancellationToken cancellationToken) =>
        CloseAsync(domainEvent.AdmissionId, domainEvent.DischargedAt, "Patient discharged before surgery", "Patient discharged", cancellationToken);

    /// <summary>A cancelled admission closes the same way: nothing more can be done or charged under it.</summary>
    public Task HandleAsync(AdmissionCancelled domainEvent, CancellationToken cancellationToken) =>
        CloseAsync(domainEvent.AdmissionId, domainEvent.CancelledAt, "Admission cancelled", "Admission cancelled", cancellationToken);

    private async Task CloseAsync(Guid admissionId, DateTimeOffset closedAt, string surgeryReason, string bloodReason, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var admission = await db.Set<AdmissionRecord>().IgnoreQueryFilters().FirstOrDefaultAsync(a => a.Id == admissionId, cancellationToken);
        if (admission is not null)
        {
            // The projection only records whether the admission is still open.
            admission.DischargedAt ??= closedAt;
        }

        var bookings = await db.Set<SurgeryBooking>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(b => b.AdmissionId == admissionId
                        && (b.Status == SurgeryStatus.Requested || b.Status == SurgeryStatus.Scheduled || b.Status == SurgeryStatus.Postponed))
            .ToListAsync(cancellationToken);
        foreach (var booking in bookings)
        {
            // A surgery booked before the stay joined it at admission: it goes back to waiting on its own, slot and all,
            // rather than being cancelled with a stay it was not booked for.
            if (admission is not null && booking.CreatedAt < admission.AdmittedAt)
            {
                booking.AdmissionId = null;
            }
            else
            {
                booking.Cancel(surgeryReason);
            }
        }

        var requests = await db.Set<BloodRequest>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(r => r.AdmissionId == admissionId && r.Status != BloodRequestStatus.Cancelled)
            .ToListAsync(cancellationToken);

        // Blood asked for before the stay joined it at admission: it goes back to its visit, reservations, issued units and
        // all, rather than being cancelled with, or left on, a stay it was not asked for (a unit still on the ward can then be
        // started, and its charges go to the visit, not to the closed stay).
        var askedBefore = requests.Where(r => BookedBefore(r.CreatedAt, admission)).ToList();
        askedBefore.ForEach(r => r.AdmissionId = null);
        var cancelled = requests.Except(askedBefore)
            .Where(r => r.UnitsIssued == 0 && r.IsOpen)
            .ToList();
        if (cancelled.Count > 0)
        {
            var requestIds = cancelled.Select(r => r.Id).ToList();
            var reserved = await db.Set<BloodComponent>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
                .Where(c => c.ReservedForRequestId != null && requestIds.Contains(c.ReservedForRequestId.Value) && c.Status == BloodUnitStatus.Reserved)
                .ToListAsync(cancellationToken);
            reserved.ForEach(c => c.ReleaseReservation(now));
            cancelled.ForEach(r => r.Cancel(bloodReason, now));
        }

        var sessions = await db.Set<DialysisSession>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(s => s.AdmissionId == admissionId && s.Status == DialysisSessionStatus.Scheduled)
            .ToListAsync(cancellationToken);
        foreach (var session in sessions)
        {
            session.AdmissionId = null;
            if (!BookedBefore(session.CreatedAt, admission))
            {
                session.VisitId = null;
            }
        }
    }

    /// <summary>Whether the work was booked before the stay began, and so only joined it at admission.</summary>
    private static bool BookedBefore(DateTimeOffset bookedAt, AdmissionRecord? admission) => admission is not null && bookedAt < admission.AdmittedAt;
}

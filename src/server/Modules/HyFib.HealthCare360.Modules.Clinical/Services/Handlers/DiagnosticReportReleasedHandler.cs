using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Platform.Messaging;

namespace HyFib.HealthCare360.Modules.Clinical.Services.Handlers;

/// <summary>
/// A lab/imaging/cardiology report was released: complete the ordered line and put the report on the ordering doctor's
/// "results to review" list (EMR-01). The doctor is the clinical order's; a test ordered at the lab counter has no clinical
/// order, so the doctor the counter order names (the event's referring practitioner) takes its place. A re-released (amended) report re-opens the review so a changed result is seen. A
/// report has one review, however many of its tests are released, together or one after another. The line completed is
/// pushed to the EMRs open on the patient once the release commits (<see cref="ClinicalOrderRealtime"/>), once for the order
/// however many of its tests the release completes; a report released again, corrected or with an addendum, changes nothing
/// on the line, and pushes nothing.
/// </summary>
internal sealed class DiagnosticReportReleasedHandler(HospitalDbContext db, IOutbox outbox) : IDomainEventHandler<DiagnosticReportReleased>
{
    public async Task HandleAsync(DiagnosticReportReleased domainEvent, CancellationToken cancellationToken)
    {
        ClinicalOrder? order = null;
        if (domainEvent.OrderItemId is { } itemId)
        {
            order = await db.Set<ClinicalOrder>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
                .Include(o => o.Items)
                .FirstOrDefaultAsync(o => o.Items.Any(i => i.Id == itemId), cancellationToken);
            if (order is not null && order.CompleteWithReport(itemId, domainEvent.ReportId, domainEvent.ReleasedAt))
            {
                ClinicalOrderRealtime.ChangedAfterCommit(db, outbox, order);
            }
        }

        // The tests of a lab report released together are announced one by one in the same save: the review added for the
        // first of them is not in the database yet.
        var review = db.Set<ResultReview>().Local.FirstOrDefault(r => r.ReportId == domainEvent.ReportId)
                     ?? await db.Set<ResultReview>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
                         .FirstOrDefaultAsync(r => r.ReportId == domainEvent.ReportId, cancellationToken);
        var (practitionerId, facilityId) = ResultReview.Route(
            order?.OrderingPractitionerId, order?.FacilityId, domainEvent.ReferringPractitionerId, domainEvent.FacilityId);
        if (review is not null)
        {
            // A review filed before the doctor and facility reached the event (a counter order's) is completed here.
            review.FillMissingRouting(practitionerId, facilityId);
            review.Reopen(domainEvent.Title, domainEvent.HasCriticalFindings, domainEvent.ReleasedAt);
            return;
        }

        db.Add(new ResultReview
        {
            FacilityId = facilityId,
            PatientId = domainEvent.PatientId,
            ReportId = domainEvent.ReportId,
            Kind = domainEvent.Kind,
            Title = domainEvent.Title,
            HasCriticalFindings = domainEvent.HasCriticalFindings,
            ReleasedAt = domainEvent.ReleasedAt,
            OrderId = order?.Id,
            OrderItemId = domainEvent.OrderItemId,
            VisitId = domainEvent.VisitId ?? order?.VisitId,
            EncounterId = order?.EncounterId,
            PractitionerId = practitionerId,
        });
    }
}

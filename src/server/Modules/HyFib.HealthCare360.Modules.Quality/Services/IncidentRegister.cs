using HyFib.HealthCare360.Modules.Quality.Domain;
using HyFib.HealthCare360.Modules.Quality.Features.Incidents;
using HyFib.HealthCare360.Platform.Numbering;

namespace HyFib.HealthCare360.Modules.Quality.Services;

/// <summary>
/// The incident register as other modules raise into it (<see cref="IIncidentRegister"/>): a never event the department
/// found itself, such as a retained swab, named to the member of staff who raised it, sentinel whatever its harm, so its
/// root-cause analysis is due and the quality team is alerted at once. Added in the caller's unit of work and transaction; a
/// caller with no transaction gets one here, so the incident number is never taken by a save that then fails (no gap in the
/// register).
/// </summary>
internal sealed class IncidentRegister(HospitalDbContext db, INumberSeries numbers, ICurrentUser currentUser, IncidentService incidents, TimeProvider time)
    : IIncidentRegister
{
    public async Task<Result<RaisedIncident>> RaiseAsync(PatientSafetyIncident incident, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(incident);
        if (currentUser.UserId is not { } reporter)
        {
            return Error.Forbidden("incident.staff_only", "Only staff raise incidents.");
        }

        var row = new Incident
        {
            FacilityId = incident.FacilityId,
            OccurredAt = incident.OccurredAt,
            ReportedAt = time.GetUtcNow(),
            Location = Fit(incident.Location, 150),
            PatientId = incident.PatientId,
            InvolvedStaffUserIds = [],
            Description = Fit(incident.Description, 4000),
            InvolvesDevice = incident.InvolvesDevice,
            ImmediateAction = incident.ImmediateAction is { Length: > 0 } action ? Fit(action, 2000) : null,
            ReporterUserId = reporter,
            ReporterName = currentUser.DisplayName ?? currentUser.UserName,
            Status = IncidentStatus.Reported,
        };
        row.Classify(IncidentType.Clinical, Harm(incident.Harm), Kind(incident.Kind), flaggedSentinel: true);
        await SaveNumberedAsync(row, incident.FacilityId, cancellationToken);
        await incidents.EscalateAsync(new IncidentReceipt(row.Id, row.IncidentNumber, row.IsSentinel, row.Severity, row.Type), row.FacilityId, row.Location,
            cancellationToken);
        return new RaisedIncident(row.Id, row.IncidentNumber);
    }

    public async Task<Result<RaisedIncident>> ReportAsync(ReportedSafetyEvent safetyEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(safetyEvent);
        var existing = await db.Set<Incident>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(i => i.SourceRecordType == safetyEvent.SourceRecordType && i.SourceRecordId == safetyEvent.SourceRecordId)
            .Select(i => new RaisedIncident(i.Id, i.IncidentNumber))
            .FirstOrDefaultAsync(cancellationToken);
        if (existing is not null)
        {
            return existing;
        }

        var row = new Incident
        {
            FacilityId = safetyEvent.FacilityId,
            OccurredAt = safetyEvent.OccurredAt,
            ReportedAt = time.GetUtcNow(),
            Location = Fit(safetyEvent.Location.Length > 0 ? safetyEvent.Location : "Not recorded", 150),
            PatientId = safetyEvent.PatientId,
            InvolvedStaffUserIds = [],
            Description = Fit(safetyEvent.Description, 4000),
            ImmediateAction = safetyEvent.ImmediateAction is { Length: > 0 } action ? Fit(action, 2000) : null,
            ReporterUserId = currentUser.UserId,
            ReporterName = currentUser.DisplayName ?? currentUser.UserName ?? $"HC360 ({safetyEvent.SourceModule})",
            Status = IncidentStatus.Reported,
            SourceModule = Fit(safetyEvent.SourceModule, 32),
            SourceRecordType = Fit(safetyEvent.SourceRecordType, 48),
            SourceRecordId = safetyEvent.SourceRecordId,
            SourceReference = Fit(safetyEvent.SourceReference, 120),
        };
        row.Classify(TypeOf(safetyEvent.Kind), Harm(safetyEvent.Harm), sentinelKind: null, flaggedSentinel: false);
        await SaveNumberedAsync(row, safetyEvent.FacilityId, cancellationToken);
        await incidents.EscalateAsync(new IncidentReceipt(row.Id, row.IncidentNumber, row.IsSentinel, row.Severity, row.Type), row.FacilityId, row.Location,
            cancellationToken);
        return new RaisedIncident(row.Id, row.IncidentNumber);
    }

    /// <summary>Numbers the incident and saves it, with the caller's other changes, in one transaction: the caller's, or its own.</summary>
    private async Task SaveNumberedAsync(Incident row, Guid facilityId, CancellationToken cancellationToken)
    {
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        row.IncidentNumber = await numbers.NextAsync(QualityNumberSeries.Incident, facilityId, cancellationToken);
        row.MarkReported();
        db.Add(row);
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }
    }

    /// <summary>The incident type each reported event is registered under.</summary>
    internal static IncidentType TypeOf(SafetyEventKind kind) => kind switch
    {
        SafetyEventKind.MedicationError => IncidentType.MedicationError,
        SafetyEventKind.PatientFall => IncidentType.PatientFall,
        SafetyEventKind.PressureInjury => IncidentType.PressureInjury,
        SafetyEventKind.TransfusionReaction => IncidentType.TransfusionReaction,
        _ => IncidentType.AdverseDrugReaction,
    };

    private static IncidentSeverity Harm(IncidentHarm harm) => harm switch
    {
        IncidentHarm.NearMiss => IncidentSeverity.NearMiss,
        IncidentHarm.NoHarm => IncidentSeverity.NoHarm,
        IncidentHarm.Mild => IncidentSeverity.Mild,
        IncidentHarm.Moderate => IncidentSeverity.Moderate,
        IncidentHarm.Severe => IncidentSeverity.Severe,
        _ => IncidentSeverity.Death,
    };

    private static SentinelEventKind Kind(NeverEvent kind) =>
        kind == NeverEvent.RetainedForeignObject ? SentinelEventKind.RetainedForeignObject : SentinelEventKind.Other;

    private static string Fit(string text, int length) => text.Trim().Length <= length ? text.Trim() : text.Trim()[..(length - 1)] + "…";
}

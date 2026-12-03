using HyFib.HealthCare360.Modules.Quality.Domain;
using HyFib.HealthCare360.Modules.Quality.Domain.Audits;
using HyFib.HealthCare360.Modules.Quality.Features.Capas;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Numbering;
using HyFib.HealthCare360.Platform.Settings;
using CapaEntity = HyFib.HealthCare360.Modules.Quality.Domain.Capa;

namespace HyFib.HealthCare360.Modules.Quality.Services;

/// <summary>
/// CAPA tracking (IRMS-04). Owners start and complete their own actions (with the reporting permission every staff
/// member has); quality managers create, re-plan, verify effectiveness and cancel. Creating a CAPA for an incident
/// under review moves the incident to "CAPA in progress" when the workflow allows it.
/// </summary>
public sealed class CapaService(
    HospitalDbContext db,
    INumberSeries numbers,
    ICurrentUser currentUser,
    IPermissionService permissions,
    INotificationService notifications,
    IncidentService incidents,
    ISettingsService settings,
    IAuditLogger audit,
    TimeProvider time)
{
    public async Task<Result<Guid>> CreateAsync(CreateCapaRequest request, CancellationToken ct)
    {
        if (currentUser.FacilityId is not { } facilityId)
        {
            return Error.Rule("facility.required", "Select a facility first.");
        }

        if (!await IsActiveStaffAsync(request.OwnerUserId, ct))
        {
            return Error.Field("ownerUserId", "Choose an active staff member as owner.");
        }

        Incident? incident = null;
        if (request.IncidentId is { } incidentId)
        {
            incident = await db.Set<Incident>().FirstOrDefaultAsync(i => i.Id == incidentId, ct);
            if (incident is null || incident.Status == IncidentStatus.Closed)
            {
                return Error.Field("incidentId", "Choose an open incident of this facility.");
            }

            // Deciding an incident's corrective actions is part of its review: not by someone involved in it.
            if (IncidentService.InvolvedActor(incident, currentUser.UserId) is { } involved)
            {
                return involved;
            }
        }

        if (request.RiskId is { } riskId && !await db.Set<Risk>().AnyAsync(r => r.Id == riskId, ct))
        {
            return Error.Field("riskId", "Choose a risk of this facility.");
        }

        // Its own transaction, or the caller's (an audit saves the CAPA and its link to the finding together): the number is
        // taken in the transaction that saves the CAPA.
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        if (incident is not null)
        {
            // Under the incident's lock, held to the commit: an incident closing meanwhile counts this action or is found closed.
            await IncidentLocks.LockAsync(db, incident.Id, ct);
            await db.Entry(incident).ReloadAsync(ct);
            if (incident.Status == IncidentStatus.Closed)
            {
                return Error.Field("incidentId", "Choose an open incident of this facility.");
            }
        }

        var capa = new CapaEntity
        {
            FacilityId = facilityId,
            CapaNumber = await numbers.NextAsync(QualityNumberSeries.Capa, facilityId, ct),
            Source = request.Source,
            IncidentId = request.IncidentId,
            RiskId = request.RiskId,
            Type = request.Type,
            Action = request.Action.Trim(),
            OwnerUserId = request.OwnerUserId,
            DueDate = request.DueDate,
            Status = CapaStatus.Open,
        };
        db.Add(capa);
        await db.SaveChangesAsync(ct);

        if (incident is { Status: IncidentStatus.UnderReview or IncidentStatus.Investigation })
        {
            var progress = await incidents.ProgressAsync(incident.Id, ct);
            if (incident.MoveTo(IncidentStatus.CapaInProgress, $"CAPA {capa.CapaNumber} raised", progress, time.GetUtcNow()).IsSuccess)
            {
                await db.SaveChangesAsync(ct);
            }
        }

        if (transaction is null)
        {
            // In the caller's transaction: the caller tells the owner once it has committed (NotifyOwnerAsync), so nobody is
            // told of an action that is then rolled back.
            return capa.Id;
        }

        await transaction.CommitAsync(ct);
        await NotifyOwnerAsync(capa, ct);
        return capa.Id;
    }

    /// <summary>Tells a CAPA's owner it was assigned to them (not when they raised it themselves); after the CAPA is committed.</summary>
    public async Task NotifyOwnerAsync(Guid capaId, CancellationToken ct)
    {
        var capa = await db.Set<CapaEntity>().AsNoTracking().FirstOrDefaultAsync(c => c.Id == capaId, ct);
        if (capa is not null)
        {
            await NotifyOwnerAsync(capa, ct);
        }
    }

    private async Task NotifyOwnerAsync(CapaEntity capa, CancellationToken ct)
    {
        if (capa.OwnerUserId != currentUser.UserId)
        {
            await notifications.NotifyUsersAsync([capa.OwnerUserId], $"Action {capa.CapaNumber} assigned to you",
                $"{capa.Type} action due {capa.DueDate:dd MMM yyyy}: {Shorten(capa.Action)}", "/quality/capas/mine", "quality", "info", ct);
        }
    }

    public async Task<Result> UpdateAsync(Guid id, UpdateCapaRequest request, CancellationToken ct)
    {
        var capa = await db.Set<CapaEntity>().FirstOrDefaultAsync(c => c.Id == id, ct);
        if (capa is null)
        {
            return Error.NotFound(nameof(Capa), id);
        }

        if (!capa.IsOpen && capa.Status != CapaStatus.Completed)
        {
            return Error.Rule("capa.closed", "Verified or cancelled actions cannot be changed.");
        }

        // Replanning an incident's corrective action (what, who, by when) is part of its review, as creating it is.
        if (await InvolvedInIncidentAsync(capa, ct) is { } involved)
        {
            return involved;
        }

        if (!await IsActiveStaffAsync(request.OwnerUserId, ct))
        {
            return Error.Field("ownerUserId", "Choose an active staff member as owner.");
        }

        db.SetExpectedVersion(capa, request.Version);
        var ownerChanged = capa.OwnerUserId != request.OwnerUserId;
        capa.Action = request.Action.Trim();
        capa.OwnerUserId = request.OwnerUserId;
        capa.DueDate = request.DueDate;
        var previousCheck = capa.EffectivenessCheckDue;
        if (request.EffectivenessCheckDue is { } due && due != previousCheck)
        {
            var scheduled = capa.ScheduleEffectivenessCheck(due, capa.CompletedAt is { } done ? QualityClock.LocalDate(done) : null,
                await MinEffectivenessDelayAsync(capa.FacilityId, ct));
            if (scheduled.IsFailure)
            {
                return scheduled;
            }

            audit.Add(new AuditEntry(AuditCategories.Data, "quality.capa.effectiveness_due_changed",
                $"Effectiveness check of {capa.CapaNumber} moved from {previousCheck?.ToString("yyyy-MM-dd") ?? "unset"} to {due:yyyy-MM-dd}")
            {
                EntityType = nameof(Capa),
                EntityId = capa.Id.ToString(),
                Severity = AuditSeverity.Warning,
                Details = new { capa.CapaNumber, previous = previousCheck, due },
            });
        }

        await db.SaveChangesAsync(ct);

        if (ownerChanged && capa.OwnerUserId != currentUser.UserId)
        {
            await notifications.NotifyUsersAsync([capa.OwnerUserId], $"Action {capa.CapaNumber} assigned to you",
                $"Due {capa.DueDate:dd MMM yyyy}: {Shorten(capa.Action)}", "/quality/capas/mine", "quality", "info", ct);
        }

        return Result.Success();
    }

    public Task<Result> StartAsync(Guid id, CancellationToken ct) =>
        OwnerActionAsync(id, (capa, now) => capa.Start(now), ct);

    public async Task<Result> CompleteAsync(Guid id, string note, CancellationToken ct)
    {
        var facility = await db.Set<CapaEntity>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).Where(c => c.Id == id)
            .Select(c => (Guid?)c.FacilityId).FirstOrDefaultAsync(ct);
        var delay = await MinEffectivenessDelayAsync(facility, ct);
        var result = await OwnerActionAsync(id, (capa, now) => capa.Complete(note, now, time.LocalToday(), currentUser.UserId ?? Guid.Empty, delay), ct);
        if (result.IsSuccess)
        {
            var capa = await db.Set<CapaEntity>().AsNoTracking().FirstAsync(c => c.Id == id, ct);
            await notifications.NotifyPermissionHoldersAsync(QualityPermissions.CapaManage, capa.FacilityId,
                $"Action {capa.CapaNumber} completed", $"Check its effectiveness from {capa.EffectivenessCheckDue:dd MMM yyyy}.",
                $"/quality/capas/{capa.Id}", "quality", "info", ct);
        }

        return result;
    }

    public async Task<Result> VerifyAsync(Guid id, VerifyCapaRequest request, CancellationToken ct)
    {
        if (currentUser.UserId is not { } userId)
        {
            return Error.Forbidden("auth.required", "Sign in first.");
        }

        var capa = await db.Set<CapaEntity>().FirstOrDefaultAsync(c => c.Id == id, ct);
        if (capa is null)
        {
            return Error.NotFound(nameof(Capa), id);
        }

        if (await InvolvedInIncidentAsync(capa, ct) is { } involved)
        {
            return involved;
        }

        var result = capa.Verify(request.Effective, request.Note, userId, time.GetUtcNow(), time.LocalToday());
        if (result.IsFailure)
        {
            return result;
        }

        await db.SaveChangesAsync(ct);
        if (!request.Effective)
        {
            await notifications.NotifyUsersAsync([capa.OwnerUserId], $"Action {capa.CapaNumber} was not effective",
                $"Please rework it: {Shorten(request.Note)}", "/quality/capas/mine", "quality", "warning", ct);
        }

        return Result.Success();
    }

    public async Task<Result> CancelAsync(Guid id, string reason, CancellationToken ct)
    {
        var capa = await db.Set<CapaEntity>().FirstOrDefaultAsync(c => c.Id == id, ct);
        if (capa is null)
        {
            return Error.NotFound(nameof(Capa), id);
        }

        if (await InvolvedInIncidentAsync(capa, ct) is { } involved)
        {
            return involved;
        }

        var result = capa.Cancel(reason);
        if (result.IsFailure)
        {
            return result;
        }

        // An audit's non-compliance whose CAPA is cancelled has none again: while the audit is open the finding can be answered
        // again, and a non-compliance needs another CAPA before the audit completes or closes. The audit's version moves, so a
        // screen that still shows the CAPA is told to read it again.
        if (capa.Source == CapaSource.Audit)
        {
            var audits = await db.Set<QualityAudit>().Include(a => a.Findings)
                .Where(a => a.Findings.Any(f => f.CapaId == capa.Id))
                .ToListAsync(ct);
            foreach (var audit in audits.Where(a => a.CapaCancelled(capa.Id)))
            {
                db.Entry(audit).Property(nameof(IAuditable.UpdatedAt)).IsModified = true;
            }
        }

        await db.SaveChangesAsync(ct);
        return result;
    }

    /// <summary>
    /// Checking or cancelling an incident's corrective action is part of the incident's review: refused to someone involved in
    /// it (<see cref="IncidentService.InvolvedActor"/>). Null for an action of no incident.
    /// </summary>
    private async Task<Error?> InvolvedInIncidentAsync(CapaEntity capa, CancellationToken ct)
    {
        if (capa.IncidentId is not { } incidentId)
        {
            return null;
        }

        var incident = await db.Set<Incident>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking().FirstOrDefaultAsync(i => i.Id == incidentId, ct);
        return incident is null ? null : IncidentService.InvolvedActor(incident, currentUser.UserId);
    }

    /// <summary>Owners act on their own actions; quality managers may act on any.</summary>
    private async Task<Result> OwnerActionAsync(Guid id, Func<CapaEntity, DateTimeOffset, Result> action, CancellationToken ct)
    {
        if (currentUser.UserId is not { } userId)
        {
            return Error.Forbidden("auth.required", "Sign in first.");
        }

        var capa = await db.Set<CapaEntity>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).FirstOrDefaultAsync(c => c.Id == id, ct);
        if (capa is null)
        {
            return Error.NotFound(nameof(Capa), id);
        }

        var isManager = capa.FacilityId == currentUser.FacilityId && await permissions.HasPermissionAsync(userId, QualityPermissions.CapaManage, ct);
        if (capa.OwnerUserId != userId && !isManager)
        {
            return Error.Forbidden("capa.not_owner", "Only the action owner or the quality team can update this action.");
        }

        var result = action(capa, time.GetUtcNow());
        if (result.IsSuccess)
        {
            await db.SaveChangesAsync(ct);
        }

        return result;
    }

    /// <summary>The least days between completing an action and checking it: the hospital's setting, from 1 to 365 days, default 30.</summary>
    private async Task<int> MinEffectivenessDelayAsync(Guid? facilityId, CancellationToken ct)
    {
        var configured = await settings.GetAsync<int?>(CapaEntity.EffectivenessDelaySettingKey, facilityId, ct);
        return Math.Clamp(configured ?? CapaEntity.DefaultEffectivenessDelayDays, 1, 365);
    }

    private Task<bool> IsActiveStaffAsync(Guid userId, CancellationToken ct) =>
        db.Set<User>().AnyAsync(u => u.Id == userId && u.IsActive && u.Type == UserType.Staff, ct);

    private static string Shorten(string text) => text.Length <= 120 ? text : text[..117] + "…";
}

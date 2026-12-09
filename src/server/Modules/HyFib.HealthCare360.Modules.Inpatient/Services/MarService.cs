using HyFib.HealthCare360.Modules.Clinical;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Features.Mar;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Settings;
using DoseCalculator = HyFib.HealthCare360.Modules.Clinical.Domain.Safety.DoseCalculator;
using PrescriptionItem = HyFib.HealthCare360.Modules.Clinical.Domain.PrescriptionItem;

namespace HyFib.HealthCare360.Modules.Inpatient.Services;

/// <summary>
/// Medication chart and administration record (PH-03 MAR feed). Signed in-patient prescriptions become chart lines;
/// when the IP pharmacy first dispenses them, the next 24 hours of doses are scheduled on the ward's medication rounds, and
/// <see cref="MarChartAheadJob"/> keeps every such line a day ahead until it stops or ends; nurses record each dose once.
/// Methods used by domain-event handlers only stage changes (the raising module commits them).
/// <para>
/// A ward order is signed at once only by the doctor it is written in the name of, signed in as themselves and holding
/// <c>clinical.prescriptions.sign</c>. Anyone else (a nurse, or a doctor writing another doctor's order) records that
/// doctor's verbal or telephone order, read back, and the doctor countersigns it from their own sign-in within the
/// hospital's time (<see cref="CountersignHoursSetting"/>); a high-alert, controlled or chemotherapy medicine gives no
/// dose until then unless it was taken as an emergency order. A nurse's stop waits for the doctor's countersignature with
/// the doses held. What is not countersigned in time is listed for the ward and the doctor, and both are told.
/// </para>
/// <para>
/// A ward order gets the prescribing safety check an e-prescription line of the same medicine gets at signing
/// (<see cref="IMedicationSafetyCheck"/>, kept by Clinical): a blocking alert (an allergy, a major interaction, a dose above
/// the maximum, no route, or a doctor named whose medical council registration has lapsed, the doctor's own order or a
/// verbal or telephone one written for them) stops it unless a clinical reason is given for going ahead, kept in the audit
/// trail at Critical.
/// </para>
/// <para>
/// A ward order of a restricted antibiotic (WHO AWaRe, <see cref="IAntimicrobialStewardship"/>, kept by Clinical) raises the
/// stewardship request a prescription line of it raises, in the order's own save, and stopping the order withdraws it while
/// it still waits. Its first doses go within 24 hours as a prescription's do; then, or once the team rejects it, or once an
/// approval is no longer in force, a dose of it is not charted as given (<c>ams.approval_required</c>), and the pharmacy
/// issues none for the patient. The refusal is judged at a time the server bounds (<see cref="WardStewardshipGate"/>: an
/// extra dose when it is recorded as given) and covers a line the pharmacy made and a dose with no order, by patient and
/// antibiotic. Other medicines are charted as they always were. There is no emergency override: a prescription has none
/// either.
/// </para>
/// </summary>
public sealed class MarService(
    HospitalDbContext db,
    ISettingsService settings,
    ICurrentUser currentUser,
    IWitnessConfirmations witnesses,
    IPermissionService permissions,
    INotificationService notifications,
    IAuditLogger audit,
    TimeProvider time,
    IIncidentRegister incidents,
    IMedicationSafetyCheck safetyCheck,
    IAntimicrobialStewardship stewardship) : IMarChartAhead
{
    /// <summary>
    /// What a second nurse witnesses on the MAR: a controlled drug or a high-alert medicine given. Whoever keeps the MAR
    /// (nurses, doctors) may witness, at the recording nurse's screen, with their own user name and password.
    /// </summary>
    public static readonly WitnessPurpose DoseWitness = new("mar.dose", InpatientPermissions.NursingMar, "a controlled drug or high-alert medicine given");

    /// <summary>Facility setting: minutes after the scheduled time before a due dose shows as overdue (default 30).</summary>
    public const string GraceSetting = "inpatient.marGraceMinutes";

    /// <summary>
    /// Facility setting: hours within which the doctor countersigns a verbal or telephone order, or a nurse's stop (1 to 72;
    /// 24 by default, and for any other value). Lengthening it waits for a second administrator (SettingGuard).
    /// </summary>
    public const string CountersignHoursSetting = "inpatient.verbalOrderCountersignHours";

    public const int DefaultCountersignHours = 24;

    /// <summary>How far ahead doses are charted (<see cref="MarRules.ChartAhead"/>): a day.</summary>
    public static readonly TimeSpan Horizon = MarRules.ChartAhead;

    /// <summary>Where the orders waiting for a countersignature are listed in the staff app (the notifications link there).</summary>
    public const string CountersignaturesLink = "/nursing/countersignatures";

    private const string AsDirected = MedicationOrder.AsDirected;
    private const string Category = "nursing";

    private static readonly PractitionerKind[] Doctors = [.. PractitionerKinds.Doctors];

    public async Task<TimeSpan> GraceAsync(Guid? facilityId, CancellationToken ct)
    {
        var minutes = await settings.GetAsync<int?>(GraceSetting, facilityId, ct);
        return minutes is >= 5 and <= 240 ? TimeSpan.FromMinutes(minutes.Value) : MarRules.DefaultGrace;
    }

    /// <summary>How long the doctor has to countersign a verbal or telephone order, or a nurse's stop, in this facility.</summary>
    public async Task<TimeSpan> CountersignWindowAsync(Guid? facilityId, CancellationToken ct)
    {
        var hours = await settings.GetAsync<int?>(CountersignHoursSetting, facilityId, ct);
        return TimeSpan.FromHours(hours is >= 1 and <= 72 ? hours.Value : DefaultCountersignHours);
    }

    /// <summary>Stages Due rows for the order's doses in the next 24 hours, skipping doses already on the chart.</summary>
    public async Task<int> ScheduleAsync(MedicationOrder order, DateTimeOffset from, string? batchNumber, Guid? dispenseId, CancellationToken ct)
    {
        // Nothing is put on the round while the order's doses are held: a stop waiting for the doctor, or a high-alert verbal
        // order not yet countersigned. The doctor's countersignature schedules them.
        if (order.Status != MedicationOrderStatus.Active || order.DosesHeld)
        {
            return 0;
        }

        var until = from + Horizon;
        if (order.DosesToChart(from, []).Count == 0)
        {
            return 0;
        }

        var staged = db.ChangeTracker.Entries<MedicationAdministration>()
            .Where(e => e.Entity.MedicationOrderId == order.Id)
            .Select(e => e.Entity.ScheduledAt)
            .ToList();

        // A STAT order is a single dose: never charted twice, whatever the dispense time (MedicationOrder.DosesToChart).
        var hasDoses = DoseSchedule.IsImmediate(order.Frequency)
                       && (staged.Count > 0 || await db.Set<MedicationAdministration>().AnyAsync(m => m.MedicationOrderId == order.Id, ct));
        var existing = (await db.Set<MedicationAdministration>().AsNoTracking()
                .Where(m => m.MedicationOrderId == order.Id && m.ScheduledAt >= from && m.ScheduledAt < until)
                .Select(m => m.ScheduledAt)
                .ToListAsync(ct))
            .Concat(staged)
            .ToHashSet();

        var doses = order.DosesToChart(from, existing, hasDoses);
        foreach (var at in doses)
        {
            db.Add(NewDose(order, at, isAdHoc: false, batchNumber, dispenseId));
        }

        return doses.Count;
    }

    public async Task<Result<MedicationOrderDto>> AddOrderAsync(AdmissionRef admission, AddMedicationOrderRequest request, CancellationToken ct)
    {
        // A late entry after the discharge records what was done; nothing is started for a patient who has gone home.
        if (admission.DischargedAt is not null)
        {
            return Error.Rule("medication.discharged",
                "The patient has been discharged, so no medicine is started now. To record a dose given before the discharge, add it as given.");
        }

        var now = time.GetUtcNow();
        var start = request.StartAt ?? now;

        // The drug master says whether a medicine is controlled or high-alert; what the form sends can only add care. One
        // typed in without an item of the master is handled as high-alert (MarRules.Unclassified): its doses are witnessed
        // and, ordered verbally, wait for the doctor, so typing a name instead of picking the drug clears nothing.
        var drug = MarRules.Unclassified;
        if (request.DrugItemId is { } itemId && !(await DrugClassesAsync([itemId], ct)).TryGetValue(itemId, out drug))
        {
            return Error.Field("drugItemId", "This medicine is not in the drug master. Choose it again, or type it in.");
        }

        var doctorId = request.OrderedByPractitionerId ?? currentUser.PractitionerId;
        var doctor = doctorId is null
            ? null
            : await db.Set<Practitioner>().AsNoTracking()
                .Where(p => p.Id == doctorId && p.IsActive && Doctors.Contains(p.Kind))
                .Select(p => new { p.Id, p.DisplayName })
                .FirstOrDefaultAsync(ct);
        if (doctor is null)
        {
            return Error.Field("orderedByPractitionerId", "Choose the doctor who ordered it, from the practitioner list.");
        }

        // The doctor named, signed in as themselves and a prescriber, signs their own order. Anyone else writes the doctor's
        // verbal or telephone order: it says which, it was read back, and the doctor countersigns it.
        var verbal = !(currentUser.PractitionerId == doctor.Id && await PrescribesAsync(ct));
        if (verbal && request.Mode is not (MedicationOrderMode.Verbal or MedicationOrderMode.Telephone))
        {
            return Error.Rule("medication.verbal_order_required",
                $"You are writing {doctor.DisplayName}'s order: record it as a verbal or telephone order, read back to the doctor, for them to countersign.");
        }

        if (verbal && !request.ReadBack)
        {
            return Error.Rule("medication.read_back_required",
                $"Read the order back to {doctor.DisplayName} and record that they confirmed it before it goes on the chart.");
        }

        var order = new MedicationOrder
        {
            FacilityId = admission.FacilityId,
            AdmissionId = admission.Id,
            PatientId = admission.PatientId,
            DrugItemId = request.DrugItemId,
            DrugName = request.DrugName.Trim(),
            GenericName = Clean(request.GenericName),
            Strength = Clean(request.Strength),
            Dose = request.Dose.Trim(),
            Route = Clean(request.Route),
            Frequency = request.Frequency.Trim(),
            DurationDays = request.DurationDays,
            StartAt = start,
            EndAt = request.DurationDays is > 0 ? start.AddDays(request.DurationDays.Value) : null,
            Instructions = Clean(request.Instructions),
            MinIntervalHours = DoseSchedule.IsAsNeeded(request.Frequency) ? request.MinIntervalHours : null,
            MaxDosesPer24Hours = DoseSchedule.IsAsNeeded(request.Frequency) ? request.MaxDosesPer24Hours : null,
            IsControlledDrug = request.IsControlledDrug || drug.Controlled,
            IsHighAlert = request.IsHighAlert || drug.HighAlert,
            Source = MedicationOrderSource.Manual,
            Status = MedicationOrderStatus.Active,
            OrderedByPractitionerId = doctor.Id,
            Mode = verbal ? request.Mode!.Value : MedicationOrderMode.Written,
            ReadBack = verbal,
            IsEmergency = verbal && request.Emergency,
            EnteredBy = currentUser.UserId,
            EnteredByName = Name(),
            CountersignDueAt = verbal ? now + await CountersignWindowAsync(admission.FacilityId, ct) : null,
        };

        // The prescribing safety check, as an e-prescription line of the medicine gets at signing, the doctor named included
        // (whoever writes it): a blocking alert stops the order unless the request gives the clinical reason for going ahead.
        var safety = await safetyCheck.CheckAsync(admission.PatientId, Proposed(order), doctor.Id, ct);
        var overrideReason = Clean(request.OverrideReason);
        if (safety.IsBlocked && (overrideReason is null || overrideReason.Length < 10))
        {
            return SafetyBlock(safety);
        }

        var overridden = safety.IsBlocked ? $"; written over a safety alert: {overrideReason}" : "";
        db.Add(order);
        await ScheduleAsync(order, start > now ? start : now, null, null, ct);
        if (safety.IsBlocked)
        {
            audit.Add(SafetyOverrideAudit(order, safety, overrideReason!));
        }

        // A restricted antibiotic asks the stewardship team for approval, as a prescription line of it does.
        var stewardshipRequest = await WardStewardshipGate.RaiseAsync(
            stewardship, order, doctor.Id, doctor.DisplayName, currentUser.PractitionerId, currentUser.UserId, () => DoctorUserAsync(doctor.Id, ct), now, ct);
        if (stewardshipRequest is not null)
        {
            audit.Add(OrderAudit(order, "medication.stewardship_requested",
                $"{Words(order)}: {stewardshipRequest.Antimicrobial} ({stewardshipRequest.Group}) is a restricted antibiotic; asked for stewardship approval, due by {Local(stewardshipRequest.ApprovalDueBy)}",
                AuditSeverity.Warning));
        }

        if (verbal)
        {
            audit.Add(OrderAudit(order, "medication.verbal_order",
                $"{Words(order)}: {(order.Mode == MedicationOrderMode.Telephone ? "telephone" : "verbal")} order of {doctor.DisplayName}, read back, written by {order.EnteredByName}"
                + (order.IsEmergency ? " as an emergency" : "") + (order.DosesHeld ? "; no dose until countersigned" : "") + overridden,
                AuditSeverity.Warning));
        }

        await db.SaveChangesAsync(ct);
        if (verbal)
        {
            await NotifyDoctorAsync(doctor.Id, "Verbal order to countersign",
                $"{Words(order)}, written in your name by {order.EnteredByName}. Countersign it by {Local(order.CountersignDueAt!.Value)}."
                + (order.DosesHeld ? " No dose is given until you do." : "")
                + (safety.IsBlocked ? $" It was written over a safety alert ({string.Join(" ", safety.Alerts.Where(a => a.IsBlocking).Select(a => a.Message))}), for this reason: {overrideReason}" : ""),
                ct);
        }

        return (await ToDtosAsync([order], ct))[0];
    }

    /// <summary>
    /// The prescribing safety check of a ward order before it is written: what <see cref="AddOrderAsync"/> will find, for the
    /// order form to show, and to ask for the clinical reason a blocking alert needs. The doctor named is the one the order
    /// would be written in the name of (the signed-in doctor when none is named).
    /// </summary>
    public async Task<Result<MedicationSafetyResult>> CheckOrderAsync(AdmissionRef admission, AddMedicationOrderRequest request, CancellationToken ct)
    {
        if (request.DrugItemId is { } itemId && !(await DrugClassesAsync([itemId], ct)).ContainsKey(itemId))
        {
            return Error.Field("drugItemId", "This medicine is not in the drug master. Choose it again, or type it in.");
        }

        return await safetyCheck.CheckAsync(admission.PatientId, new WardMedicine(Guid.CreateVersion7(), request.DrugItemId, request.DrugName.Trim(),
                Clean(request.GenericName), Clean(request.Strength), Clean(request.Route), request.Dose.Trim(), request.Frequency.Trim(),
                request.MinIntervalHours, request.MaxDosesPer24Hours),
            request.OrderedByPractitionerId ?? currentUser.PractitionerId, ct);
    }

    /// <summary>The order as the prescribing safety check reads it.</summary>
    private static WardMedicine Proposed(MedicationOrder order) =>
        new(order.Id, order.DrugItemId, order.DrugName, order.GenericName, order.Strength, order.Route, order.Dose, order.Frequency,
            order.MinIntervalHours, order.MaxDosesPer24Hours);

    /// <summary>The refusal of a ward order a blocking safety alert stops, with every alert for the form to show, as an e-prescription's.</summary>
    private static Error SafetyBlock(MedicationSafetyResult safety) =>
        new("medication.safety_block",
            "The safety check found problems that stop this order. Change it, or give the clinical reason for ordering it anyway: the reason is recorded and reviewed.")
        {
            Data = safety.Alerts,
        };

    /// <summary>
    /// A ward order written over a blocking safety alert, audited at Critical as an e-prescription's override is: the reason,
    /// and the alerts as the check found them.
    /// </summary>
    private static AuditEntry SafetyOverrideAudit(MedicationOrder order, MedicationSafetyResult safety, string reason) =>
        OrderAudit(order, "medication.safety_override", $"{Words(order)}: {reason}", AuditSeverity.Critical) with
        {
            Details = new
            {
                order.AdmissionId,
                order.Mode,
                order.OrderedByPractitionerId,
                order.EnteredBy,
                OverrideReason = reason,
                Overridden = safety.Alerts.Where(a => a.IsBlocking).ToList(),
                Alerts = safety.Alerts,
            },
        };

    /// <summary>
    /// A prescriber stops the order at once: every dose still due is cancelled, an overdue one too, so none is given after
    /// the stop. Anyone else asks for the stop: the doses are held while it waits, and the doctor named (or the patient's
    /// consultant) confirms it or declines it.
    /// </summary>
    public async Task<Result<MedicationOrderDto>> StopOrderAsync(Guid orderId, string reason, CancellationToken ct)
    {
        var order = await db.Set<MedicationOrder>().FirstOrDefaultAsync(o => o.Id == orderId, ct);
        if (order is null)
        {
            return Error.NotFound("Medication order", orderId);
        }

        var now = time.GetUtcNow();
        if (await PrescribesAsync(ct))
        {
            var stopped = order.Stop(currentUser.UserId, reason, now);
            if (stopped.IsFailure)
            {
                return stopped.Error!;
            }

            await CancelDueAsync(order.Id, "Medication order stopped", ct);

            // A restricted antibiotic's request still waiting for the team ends with the order: out of the queue, carried over by none.
            await stewardship.WithdrawForStoppedLineAsync(order.Id, order.PrescriptionLineId, $"Order stopped: {order.StopReason}", ct);
            await db.SaveChangesAsync(ct);
            return (await ToDtosAsync([order], ct))[0];
        }

        var countersigner = await StopCountersignerAsync(order, ct);
        var requested = order.RequestStop(currentUser.UserId ?? Guid.Empty, Name(), reason, now, now + await CountersignWindowAsync(order.FacilityId, ct));
        if (requested.IsFailure)
        {
            return requested.Error!;
        }

        audit.Add(OrderAudit(order, "medication.stop_requested",
            $"{Words(order)}: stop asked for by {order.StopRequestedByName} ({order.StopRequestReason}); doses held until the doctor countersigns", AuditSeverity.Warning));
        await db.SaveChangesAsync(ct);
        if (countersigner is { } doctorId)
        {
            await NotifyDoctorAsync(doctorId, "Stop of a medicine to countersign",
                $"{Words(order)}: {order.StopRequestedByName} asks to stop it ({order.StopRequestReason}). Its doses are held until you confirm or decline the stop.", ct);
        }

        return (await ToDtosAsync([order], ct))[0];
    }

    /// <summary>
    /// The doctor named countersigns the verbal or telephone order someone else wrote in their name: only from their own
    /// account (the practitioner linked to it), as a prescriber. Doses held until now are scheduled.
    /// </summary>
    public async Task<Result<MedicationOrderDto>> CountersignAsync(Guid orderId, uint version, CancellationToken ct)
    {
        var order = await db.Set<MedicationOrder>().FirstOrDefaultAsync(o => o.Id == orderId, ct);
        if (order is null)
        {
            return Error.NotFound("Medication order", orderId);
        }

        var allowed = await EnsureCountersignerAsync(order.OrderedByPractitionerId, "the order", ct);
        if (allowed.IsFailure)
        {
            return allowed.Error!;
        }

        db.SetExpectedVersion(order, version);
        var now = time.GetUtcNow();
        var signed = order.Countersign(currentUser.UserId!.Value, Name(), now);
        if (signed.IsFailure)
        {
            return signed.Error!;
        }

        var scheduled = await ScheduleAsync(order, order.StartAt > now ? order.StartAt : now, null, null, ct);
        audit.Add(OrderAudit(order, "medication.countersigned",
            $"{Words(order)}: countersigned by {order.CountersignedByName}"
            + (order.CountersignDueAt is { } due && now > due ? $", {Late(now - due)} after the time it was due by" : "")
            + (scheduled > 0 ? $"; {scheduled} doses scheduled" : ""),
            AuditSeverity.Info));
        await db.SaveChangesAsync(ct);
        return (await ToDtosAsync([order], ct))[0];
    }

    /// <summary>The doctor confirms the stop a nurse asked for: the order stops, and every dose still due is cancelled.</summary>
    public async Task<Result<MedicationOrderDto>> ConfirmStopAsync(Guid orderId, uint version, CancellationToken ct)
    {
        var order = await db.Set<MedicationOrder>().FirstOrDefaultAsync(o => o.Id == orderId, ct);
        if (order is null)
        {
            return Error.NotFound("Medication order", orderId);
        }

        var allowed = await EnsureCountersignerAsync(await StopCountersignerAsync(order, ct), "the stop", ct);
        if (allowed.IsFailure)
        {
            return allowed.Error!;
        }

        db.SetExpectedVersion(order, version);
        var now = time.GetUtcNow();
        var askedBy = order.StopRequestedByName;
        var stopped = order.ConfirmStop(currentUser.UserId!.Value, now);
        if (stopped.IsFailure)
        {
            return stopped.Error!;
        }

        // The doses held since the stop was asked for were never given, and one due before it and not given is not given now:
        // every dose still due is cancelled with the stop, as for any stop.
        await CancelDueAsync(order.Id, "Medication order stopped", ct);
        await stewardship.WithdrawForStoppedLineAsync(order.Id, order.PrescriptionLineId, $"Order stopped: {order.StopReason}", ct);
        audit.Add(OrderAudit(order, "medication.stop_countersigned", $"{Words(order)}: stop asked for by {askedBy} countersigned by {Name()}", AuditSeverity.Info));
        await db.SaveChangesAsync(ct);
        return (await ToDtosAsync([order], ct))[0];
    }

    /// <summary>The doctor declines the stop a nurse asked for: the order goes on and its doses are given again; the nurse is told.</summary>
    public async Task<Result<MedicationOrderDto>> DeclineStopAsync(Guid orderId, string reason, uint version, CancellationToken ct)
    {
        var order = await db.Set<MedicationOrder>().FirstOrDefaultAsync(o => o.Id == orderId, ct);
        if (order is null)
        {
            return Error.NotFound("Medication order", orderId);
        }

        var allowed = await EnsureCountersignerAsync(await StopCountersignerAsync(order, ct), "the stop", ct);
        if (allowed.IsFailure)
        {
            return allowed.Error!;
        }

        db.SetExpectedVersion(order, version);
        var (askedBy, askedByName, askedReason) = (order.StopRequestedBy, order.StopRequestedByName, order.StopRequestReason);
        var declined = order.DeclineStop();
        if (declined.IsFailure)
        {
            return declined.Error!;
        }

        audit.Add(OrderAudit(order, "medication.stop_declined",
            $"{Words(order)}: stop asked for by {askedByName} ({askedReason}) declined by {Name()}: {reason.Trim()}", AuditSeverity.Warning));
        await db.SaveChangesAsync(ct);
        if (askedBy is { } nurse && nurse != Guid.Empty)
        {
            await notifications.NotifyUsersAsync([nurse], "Stop of a medicine declined", $"{Words(order)}: {Name()} declined the stop ({reason.Trim()}). Its doses go on.",
                CountersignaturesLink, Category, "warning", ct);
        }

        return (await ToDtosAsync([order], ct))[0];
    }

    /// <summary>
    /// Charts the next 24 hours of doses now: for a line the pharmacy has not supplied (given from ward stock), which
    /// <see cref="MarChartAheadJob"/> then keeps a day ahead as it does every line already on the chart.
    /// </summary>
    public async Task<Result<ScheduleResult>> ExtendScheduleAsync(Guid orderId, CancellationToken ct)
    {
        var order = await db.Set<MedicationOrder>().FirstOrDefaultAsync(o => o.Id == orderId, ct);
        if (order is null)
        {
            return Error.NotFound("Medication order", orderId);
        }

        if (order.Status != MedicationOrderStatus.Active)
        {
            return Error.Rule("medication.not_active", "This medication order is no longer active.");
        }

        if (order.IsAsNeeded || DoseSchedule.TimesOfDay(order.Frequency).Count == 0)
        {
            return Error.Rule("medication.not_schedulable", "This frequency has no fixed rounds; record doses as they are given.");
        }

        var held = order.CanGiveDose();
        if (held.IsFailure)
        {
            return held.Error!;
        }

        var added = await ScheduleAsync(order, time.GetUtcNow(), null, null, ct);
        await db.SaveChangesAsync(ct);
        return new ScheduleResult(order.Id, added);
    }

    /// <summary>
    /// The orders <see cref="MarChartAheadJob"/> charts now: those whose chart is kept a day ahead
    /// (<see cref="MedicationOrder.KeptChartedAhead"/>), of patients still in their bed, that lack a dose in the next
    /// <see cref="Horizon"/>. In every facility: the job has no signed-in user.
    /// </summary>
    public async Task<IReadOnlyList<Guid>> OrdersToChartAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var kept = (await ChartAheadCandidates(now).ToListAsync(ct))
            .Where(c => c.Order.KeptChartedAhead(c.HasDoses, now))
            .Select(c => c.Order)
            .ToList();
        if (kept.Count == 0)
        {
            return [];
        }

        var ids = kept.Select(o => o.Id).ToList();
        var until = now + Horizon;
        var charted = (await db.Set<MedicationAdministration>().AsNoTracking()
                .Where(m => m.MedicationOrderId != null && ids.Contains(m.MedicationOrderId.Value) && m.ScheduledAt >= now && m.ScheduledAt < until)
                .Select(m => new { OrderId = m.MedicationOrderId!.Value, m.ScheduledAt })
                .ToListAsync(ct))
            .ToLookup(m => m.OrderId, m => m.ScheduledAt);
        return [.. kept.Where(o => o.DosesToChart(now, charted[o.Id].ToHashSet()).Count > 0).Select(o => o.Id)];
    }

    /// <summary>
    /// Charts and saves the order's doses for the day from now (<see cref="ScheduleAsync"/>): <see cref="MarChartAheadJob"/>'s
    /// work for one order. Nothing once the order is no longer kept ahead, or its patient has left the bed. The doses carry no
    /// batch: the nurse records the one given, as for a dose charted with the schedule button.
    /// </summary>
    public async Task<int> ChartAheadAsync(Guid orderId, CancellationToken ct)
    {
        var order = await db.Set<MedicationOrder>().FirstOrDefaultAsync(o => o.Id == orderId, ct);
        if (order is null || await ActiveAdmissionAsync(order.AdmissionId, ct) is null)
        {
            return 0;
        }

        var now = time.GetUtcNow();
        var hasDoses = await db.Set<MedicationAdministration>().AnyAsync(m => m.MedicationOrderId == orderId, ct);
        if (!order.KeptChartedAhead(hasDoses, now))
        {
            return 0;
        }

        var added = await ScheduleAsync(order, now, null, null, ct);
        if (added > 0)
        {
            await db.SaveChangesAsync(ct);
        }

        return added;
    }

    /// <summary>
    /// The active orders that may be kept charted ahead now (not ended, no stop waiting, starting within the day) of patients
    /// admitted or about to be discharged, each with whether a dose of it is charted. The order decides the rest
    /// (<see cref="MedicationOrder.KeptChartedAhead"/>).
    /// </summary>
    internal IQueryable<ChartAheadCandidate> ChartAheadCandidates(DateTimeOffset now)
    {
        var until = now + Horizon;
        return from o in db.Set<MedicationOrder>().AsNoTracking()
               join a in db.Set<Admission>() on o.AdmissionId equals a.Id
               where o.Status == MedicationOrderStatus.Active && o.StopRequestedAt == null && o.StartAt < until && (o.EndAt == null || o.EndAt > now)
                     && (a.Status == AdmissionStatus.Admitted || a.Status == AdmissionStatus.DischargeInitiated)
               select new ChartAheadCandidate(o, db.Set<MedicationAdministration>().Any(m => m.MedicationOrderId == o.Id));
    }

    internal sealed record ChartAheadCandidate(MedicationOrder Order, bool HasDoses);

    public async Task<Result<MarEntryDto>> RecordAsync(Guid entryId, RecordAdministrationRequest request, CancellationToken ct)
    {
        var entry = await db.Set<MedicationAdministration>().FirstOrDefaultAsync(m => m.Id == entryId, ct);
        if (entry is null)
        {
            return Error.NotFound("Medication dose", entryId);
        }

        db.SetExpectedVersion(entry, request.Version);
        var order = entry.MedicationOrderId is { } orderId ? await db.Set<MedicationOrder>().AsNoTracking().FirstOrDefaultAsync(o => o.Id == orderId, ct) : null;
        if (entry.Status == MarStatus.Due && request.Outcome == MarStatus.Given && order?.CanGiveDose() is { IsFailure: true } held)
        {
            return held.Error!;
        }

        var now = time.GetUtcNow();
        var grace = await GraceAsync(entry.FacilityId, ct);

        // A dose charted as given is checked and saved in one transaction, the stewardship requests it relies on read FOR SHARE,
        // so a rejection, a stop or a withdrawal recorded at that moment is read by the check or recorded after the dose.
        await using var given = entry.Status == MarStatus.Due && request.Outcome == MarStatus.Given ? await db.Database.BeginTransactionAsync(ct) : null;
        if (given is not null)
        {
            // A restricted antibiotic past its first 24 hours, rejected, or no longer approved, is not charted as given, at a time
            // the server bounds: a slot's own time less the grace, or now for an extra dose put on the chart for later. Other
            // medicines are not checked.
            var stewardshipCheck = await WardStewardshipGate.CheckRecordAsync(stewardship, entry, order, request.AdministeredAt, grace, now, ct);
            if (stewardshipCheck.IsFailure)
            {
                return stewardshipCheck.Error!;
            }

            // A medicine given only when required goes no sooner after another, and no more often in 24 hours, than its order says;
            // so does an extra dose of an order the round schedules (a slot's own dose keeps to its grace period, above).
            if (order is not null && await PrnRefusalAsync(order, entry.Id, request.AdministeredAt ?? now, entry.IsAdHoc, grace, ct) is { } prn)
            {
                return prn;
            }

            // Nor is a dose given from a batch on recall or hold, or one that had expired by the day it was given (PH-3).
            if (await UnusableBatchAsync(entry.FacilityId, order?.DrugItemId, BatchGiven(request.BatchNumber, entry.BatchNumber), entry.DrugName,
                    request.AdministeredAt ?? now, ct) is { } expired)
            {
                return expired;
            }
        }

        var witness = await WitnessAsync(request.WitnessConfirmationId, entry, ct);
        if (witness.IsFailure)
        {
            return witness.Error!;
        }

        // A dose on the round is not charted as given before its order was written, nor more than the ward's grace period before
        // it is due, whatever the medicine (medication-safety-6).
        var recorded = entry.Record(
            new MarOutcome(request.Outcome, request.AdministeredAt, request.Reason, request.BatchNumber, witness.Value, request.Notes),
            currentUser.UserId, currentUser.DisplayName, MarRules.RequiresWitness(order), now, grace, order?.CreatedAt);
        if (recorded.IsFailure)
        {
            return recorded.Error!;
        }

        if (entry.Status != MarStatus.Missed)
        {
            await db.SaveChangesAsync(ct);
            if (given is not null)
            {
                await given.CommitAsync(ct);
            }

            return ToDto(entry, now, grace, order);
        }

        // A dose recorded as missed is an error of omission (NCC MERP): it goes to the incident register in the same save.
        // A refusal or a dose held on purpose is the patient's choice or a clinical decision, not an error, and is not reported.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.SaveChangesAsync(ct);
        var raised = await incidents.ReportAsync(new ReportedSafetyEvent(
            entry.FacilityId, entry.PatientId, SafetyEventKind.MedicationError, IncidentHarm.NoHarm, entry.ScheduledAt,
            await WardNameAsync(entry.AdmissionId, ct),
            $"Dose missed (omission): {entry.DrugName} {entry.Dose}{(entry.Route is { } route ? " " + route : string.Empty)} due {entry.ScheduledAt:u}. Reason recorded: {entry.Reason}",
            null, "Inpatient", nameof(MedicationAdministration), entry.Id, $"{entry.DrugName} {entry.Dose}"), ct);
        if (raised.IsFailure)
        {
            return raised.Error!;
        }

        await transaction.CommitAsync(ct);
        return ToDto(entry, now, grace, order);
    }

    /// <summary>
    /// Why a dose of a medicine given only when required or as directed, of one given less often than daily, or an extra dose
    /// (<paramref name="extraDose"/>) of one the round schedules, may not be charted as given at <paramref name="at"/>
    /// (<see cref="PrnLimits"/>), or null. It runs in the dose's own transaction, under the order's lock
    /// (<see cref="PrnDoseLocks"/>) held to its commit, so two nurses charting a dose of it at once are judged one after the
    /// other: the second sees the first.
    /// </summary>
    private async Task<Error?> PrnRefusalAsync(
        MedicationOrder order, Guid? entryId, DateTimeOffset at, bool extraDose, TimeSpan grace, CancellationToken ct)
    {
        if (!PrnLimits.Applies(order, extraDose))
        {
            return null;
        }

        await PrnDoseLocks.LockAsync(db, order.Id, ct);
        var reach = PrnLimits.Reach(order);
        var (from, to) = (at - reach, at + reach);
        var given = await db.Set<MedicationAdministration>().AsNoTracking()
            .Where(m => m.MedicationOrderId == order.Id && m.Id != entryId && m.Status == MarStatus.Given
                        && m.AdministeredAt != null && m.AdministeredAt > from && m.AdministeredAt < to)
            .Select(m => m.AdministeredAt!.Value)
            .ToListAsync(ct);
        return PrnLimits.Refusal(order, given, at, extraDose, grace);
    }

    /// <summary>
    /// The batch a dose is charted as given from, as <see cref="MedicationAdministration.Record"/> keeps it: the one the nurse
    /// records, or the one the pharmacy issued the dose from (<paramref name="issued"/>) when the nurse records none. A blank or
    /// all-spaces number names none, so it cannot pass the expiry check while the issued batch, expired, is kept on the dose.
    /// </summary>
    private static string? BatchGiven(string? recorded, string? issued) => Clean(recorded) ?? issued;

    /// <summary>
    /// Why a dose of an order of the drug-master item <paramref name="orderedItemId"/> may not be charted as given from
    /// <paramref name="batch"/>, looking at the stock rows of that batch number in the facility, of the ordered item or another
    /// brand of the same generic medicine (the IP pharmacy may issue one in its place). The number is matched whatever its case
    /// or the spaces around it, and one batch number may come from several suppliers; another product's batch of the same
    /// number is not looked at. Refused, in this order, when a row of it is on a recall, or on a quality or cold-chain hold
    /// (medication-safety-5, review of 4 December 2026: these were enforced only at store issue, so a pack already on the ward
    /// was still given), or when every row had expired before the day, in IST, the dose was given (<paramref name="at"/>, PH-3).
    /// Null when the dose may be charted: no item (a medicine typed in), no batch recorded, a batch the stores do not have (the
    /// patient's own medicine), or one row of the number in date or with no expiry recorded and none held.
    /// </summary>
    private async Task<Error?> UnusableBatchAsync(Guid facilityId, Guid? orderedItemId, string? batch, string drug, DateTimeOffset at, CancellationToken ct)
    {
        if (orderedItemId is not { } ordered || string.IsNullOrWhiteSpace(batch))
        {
            return null;
        }

        // The ordered item and its other brands: the items of the same generic name, or the item alone when it names none.
        var generic = await db.Set<Item>().AsNoTracking().Where(i => i.Id == ordered).Select(i => i.GenericName).FirstOrDefaultAsync(ct);
        var key = string.IsNullOrWhiteSpace(generic) ? null : generic.Trim().ToUpperInvariant();
        List<Guid> items = key is null
            ? [ordered]
            : await db.Set<Item>().AsNoTracking().Where(i => i.Id == ordered || (i.GenericName != null && i.GenericName.Trim().ToUpper() == key))
                .Select(i => i.Id).ToListAsync(ct);

        var number = batch.Trim();
        var upper = number.ToUpperInvariant();
        var rows = await db.Set<StockBatch>().AsNoTracking()
            .Where(b => b.FacilityId == facilityId && items.Contains(b.ItemId) && b.BatchNumber.Trim().ToUpper() == upper)
            .Select(b => new { b.ExpiryDate, b.IsBlocked, b.IsRecalled, b.BlockReason, b.ColdChainHoldReason })
            .ToListAsync(ct);
        if (rows.FirstOrDefault(r => r.IsRecalled) is { } recalled)
        {
            return Error.Rule("medication.batch_recalled",
                $"Batch {number} of {drug} is recalled ({recalled.BlockReason}). Do not give it: return the pack to the pharmacy, give the dose from another batch and record its number.");
        }

        if (rows.FirstOrDefault(r => r.IsBlocked || r.ColdChainHoldReason is not null) is { } held)
        {
            var why = string.Join("; ", new[] { held.BlockReason, held.ColdChainHoldReason }.Where(r => !string.IsNullOrWhiteSpace(r)));
            return Error.Rule("medication.batch_held",
                $"Batch {number} of {drug} is on hold{(why.Length == 0 ? string.Empty : $" ({why})")}. Give the dose from another batch and record its number, and ask the pharmacy about this pack.");
        }

        var expiries = rows.Select(r => r.ExpiryDate).ToList();
        var day = IndiaClock.LocalDate(at);
        if (expiries.Count == 0 || expiries.Any(e => e is null || e >= day))
        {
            return null;
        }

        var expiredOn = expiries.Max()!.Value.ToString("dd-MMM-yyyy", System.Globalization.CultureInfo.InvariantCulture);
        return Error.Rule("medication.batch_expired",
            $"Batch {number} of {drug} expired on {expiredOn}. Give the dose from an in-date pack and record its batch number.");
    }

    private async Task<string> WardNameAsync(Guid admissionId, CancellationToken ct) =>
        await (from a in db.Set<Admission>()
               join w in db.Set<Ward>() on a.WardId equals w.Id
               where a.Id == admissionId
               select w.Name).FirstOrDefaultAsync(ct) ?? "Ward";

    public async Task<Result<MarEntryDto>> AddAdHocAsync(AdmissionRef admission, AddAdHocDoseRequest request, CancellationToken ct)
    {
        MedicationOrder? order = null;
        if (request.MedicationOrderId is { } orderId)
        {
            order = await db.Set<MedicationOrder>().FirstOrDefaultAsync(o => o.Id == orderId && o.AdmissionId == admission.Id, ct);
            if (order is null)
            {
                return Error.Field("medicationOrderId", "This medication is not on the patient's chart.");
            }

            // No extra dose of an order that has stopped or whose doses are held, given now or put on the chart for later.
            var held = order.CanGiveDose();
            if (held.IsFailure)
            {
                return held.Error!;
            }
        }

        var now = time.GetUtcNow();
        if (admission.DischargedAt is { } dischargedAt && (!request.GivenNow || (request.ScheduledAt ?? now) > dischargedAt))
        {
            return Error.Rule("medication.discharged",
                "The patient has been discharged: record only a dose given before the discharge, with the time it was given.");
        }

        // An extra dose of a restricted antibiotic, given now, is judged now, whatever time it names; so is a drug typed in with no
        // order behind it (judged on the patient and the antibiotic). One put on the chart for later is judged when it is recorded.
        // Given now, it is checked and saved in one transaction, as a dose recorded as given is (RecordAsync).
        await using var given = request.GivenNow ? await db.Database.BeginTransactionAsync(ct) : null;
        if (given is not null)
        {
            var stewardshipCheck = await WardStewardshipGate.CheckExtraDoseAsync(
                stewardship, WardStewardshipGate.Medicine(order, admission.FacilityId, admission.PatientId, admission.Id, order?.DrugName ?? request.DrugName!.Trim()), now, ct);
            if (stewardshipCheck.IsFailure)
            {
                return stewardshipCheck.Error!;
            }

            // A dose given when required goes no sooner after another, and no more often in 24 hours, than its order says; a dose of
            // an order given less often than daily (weekly, alternate days) no sooner than its interval allows; an extra dose of an
            // order the round schedules no nearer another than its round times are less the grace period, and no more in 24 hours
            // than the order's doses a day.
            if (order is not null
                && await PrnRefusalAsync(order, null, request.ScheduledAt ?? now, true, await GraceAsync(admission.FacilityId, ct), ct) is { } prn)
            {
                return prn;
            }
        }

        // A medicine typed in with no order behind it has had no prescribing safety check: it gets the one a ward order gets
        // (the patient's allergies, interactions and duplicates with their current medicines, the maximum dose). A blocking
        // alert refuses it, and no reason lets the ward go over it: nobody ordered it. The doctor writes the order over the
        // alert, where the reason is asked for and audited, and the dose is given against that order (SRS revision 2.5). An
        // extra dose of an order was checked when the order was written.
        var entryId = Guid.CreateVersion7();
        if (order is null)
        {
            // Its day's total is the doses of the same medicine already charted as given in the 24 hours before it, and this one: the
            // maximum daily dose cannot be passed a typed-in dose at a time. Two nurses at once are judged one after the other.
            var at = request.ScheduledAt ?? now;
            if (given is not null)
            {
                await PrnDoseLocks.LockAsync(db, admission.PatientId, ct);
            }

            var safety = AdHocSafety(await safetyCheck.CheckAsync(admission.PatientId, new WardMedicine(entryId, null, request.DrugName!.Trim(), null, null,
                Clean(request.Route), request.Dose.Trim(), "STAT"), null, ct, await GivenInDayBeforeAsync(admission.PatientId, at, ct)));
            if (safety.IsBlocked)
            {
                return UnorderedMedicine.Refusal(safety);
            }
        }

        var entry = new MedicationAdministration
        {
            Id = entryId,
            FacilityId = admission.FacilityId,
            AdmissionId = admission.Id,
            PatientId = admission.PatientId,
            MedicationOrderId = order?.Id,
            DrugName = order?.DrugName ?? request.DrugName!.Trim(),
            Dose = request.Dose.Trim(),
            Route = Clean(request.Route) ?? order?.Route,
            ScheduledAt = request.ScheduledAt ?? now,
            Status = MarStatus.Due,
            IsAdHoc = true,
            Notes = Clean(request.Notes),
        };
        db.Add(entry);

        if (request.GivenNow)
        {
            // No dose is given from a batch on recall or hold, or one that had expired by the day it was given (PH-3).
            if (await UnusableBatchAsync(admission.FacilityId, order?.DrugItemId, BatchGiven(request.BatchNumber, entry.BatchNumber), entry.DrugName,
                    entry.ScheduledAt, ct) is { } expired)
            {
                return expired;
            }

            var witness = await WitnessAsync(request.WitnessConfirmationId, entry, ct);
            if (witness.IsFailure)
            {
                return witness.Error!;
            }

            // A dose with no order behind it is always witnessed: nobody prescribed it, so the second nurse is the only check.
            var recorded = entry.Record(
                new MarOutcome(MarStatus.Given, entry.ScheduledAt, request.Reason, request.BatchNumber, witness.Value, request.Notes),
                currentUser.UserId, currentUser.DisplayName, MarRules.RequiresWitness(order), now, await GraceAsync(admission.FacilityId, ct), order?.CreatedAt);
            if (recorded.IsFailure)
            {
                return recorded.Error!;
            }
        }

        await db.SaveChangesAsync(ct);
        if (given is not null)
        {
            await given.CommitAsync(ct);
        }

        return ToDto(entry, now, await GraceAsync(admission.FacilityId, ct), order);
    }

    /// <summary>
    /// The doses charted as given to the patient in the 24 hours up to <paramref name="at"/>, each as the one dose (STAT) it was,
    /// with the order and the prescription line it was given under. The safety check adds to the day's total of a medicine typed
    /// in those that no current medicine it counts already carries (<see cref="IMedicationSafetyCheck"/>): it, not the order's
    /// status here, knows what it counts, so a dose is neither counted twice nor left out.
    /// </summary>
    private async Task<IReadOnlyList<GivenDose>> GivenInDayBeforeAsync(Guid patientId, DateTimeOffset at, CancellationToken ct)
    {
        var rows = await (from m in db.Set<MedicationAdministration>().AsNoTracking()
                          join o in db.Set<MedicationOrder>().AsNoTracking() on m.MedicationOrderId equals o.Id into orders
                          from o in orders.DefaultIfEmpty()
                          where m.PatientId == patientId && m.Status == MarStatus.Given && m.AdministeredAt > at - TimeSpan.FromHours(24) && m.AdministeredAt <= at
                          select new
                          {
                              m.Id,
                              m.DrugName,
                              m.Dose,
                              m.Route,
                              m.MedicationOrderId,
                              LineId = o != null ? o.PrescriptionLineId : null,
                              ItemId = o != null ? o.DrugItemId : null,
                              Generic = o != null ? o.GenericName : null,
                              Strength = o != null ? o.Strength : null,
                          })
            .ToListAsync(ct);
        return [.. rows.Select(r => new GivenDose(
            new WardMedicine(r.Id, r.ItemId, r.DrugName, r.Generic, r.Strength, r.Route, r.Dose, "STAT"), r.MedicationOrderId, r.LineId))];
    }

    /// <summary>
    /// What the safety check of a medicine typed in on the MAR reports: everything but the route, which an extra dose names
    /// when the nurse knows it and never blocked it.
    /// </summary>
    private static MedicationSafetyResult AdHocSafety(MedicationSafetyResult safety) =>
        new([.. safety.Alerts.Where(a => a.Kind != "Route")]);

    /// <summary>
    /// The second nurse who witnessed the dose, from their confirmation at this screen; none when none was sent. The
    /// confirmation is spent with the dose's save, so a dose not recorded leaves it for another try.
    /// </summary>
    private async Task<Result<MarWitness?>> WitnessAsync(Guid? confirmationId, MedicationAdministration entry, CancellationToken ct)
    {
        if (confirmationId is not { } id)
        {
            return Result<MarWitness?>.Ok(null);
        }

        var used = await witnesses.UseAsync(id, DoseWitness.Key, entry.PatientId, nameof(MedicationAdministration), entry.Id, ct);
        return used.IsFailure ? used.Error! : new MarWitness(used.Value.UserId, used.Value.Name);
    }

    /// <summary>
    /// How the drug master classes these items: a controlled drug (Schedule H1 or X, or NDPS), and a high-alert medicine.
    /// An order copies it when it is made, so a dose given is witnessed whatever the form said. Items not in the master are
    /// left out: <see cref="MarRules.DrugClass"/> charts them high-alert.
    /// </summary>
    private async Task<Dictionary<Guid, (bool Controlled, bool HighAlert)>> DrugClassesAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken ct)
    {
        if (itemIds.Count == 0)
        {
            return [];
        }

        var items = await db.Set<Item>().AsNoTracking().Where(i => itemIds.Contains(i.Id))
            .Select(i => new { i.Id, i.Schedule, i.IsControlled, i.IsHighAlert })
            .ToListAsync(ct);
        return items.ToDictionary(i => i.Id, i => (Item.NeedsRegister(i.Schedule, i.IsControlled), i.IsHighAlert));
    }

    // ------------------------------------------------------------------ integration events (stage only, never save)

    /// <summary>
    /// Charts the lines of a signed in-patient prescription; doses are scheduled when pharmacy dispenses them. A line takes
    /// its class from the drug master (<see cref="MarRules.DrugClass"/>): one typed in by hand, or naming an item the master
    /// no longer has, is high-alert, so its doses are witnessed. Only on the stay of the prescription's own patient: a
    /// prescription naming another patient's stay puts nothing on that patient's chart.
    /// </summary>
    public async Task ChartPrescriptionAsync(PrescriptionSigned signed, CancellationToken ct)
    {
        if (!signed.IsInpatient || signed.AdmissionId is not { } admissionId)
        {
            return;
        }

        var admission = await ActiveAdmissionAsync(admissionId, ct);
        if (admission is null || admission.Value.PatientId != signed.PatientId)
        {
            return;
        }

        var lineIds = signed.Lines.Select(l => l.LineId).ToList();
        var charted = await db.Set<MedicationOrder>()
            .Where(o => o.PrescriptionLineId != null && lineIds.Contains(o.PrescriptionLineId.Value))
            .Select(o => o.PrescriptionLineId!.Value)
            .ToListAsync(ct);

        var drugs = await DrugClassesAsync([.. signed.Lines.Where(l => l.DrugItemId is not null).Select(l => l.DrugItemId!.Value).Distinct()], ct);
        var limits = await PrnLimitsOfLinesAsync(lineIds, ct);
        foreach (var line in signed.Lines.Where(l => !charted.Contains(l.LineId)))
        {
            var order = MedicationOrder.FromPrescriptionLine(signed, line, admission.Value.FacilityId, admissionId, admission.Value.PatientId, drugs);
            if (DoseSchedule.IsAsNeeded(order.Frequency) && limits.TryGetValue(line.LineId, out var limit))
            {
                (order.MinIntervalHours, order.MaxDosesPer24Hours) = limit;
            }

            db.Add(order);
        }
    }

    /// <summary>
    /// The least time between doses and the most doses in 24 hours of the prescription lines given only when required
    /// (MAR-1) or as directed, by line. The prescription is being signed in this save, so its lines are read where the save holds them first.
    /// </summary>
    private async Task<Dictionary<Guid, (decimal? MinIntervalHours, int? MaxDosesPer24Hours)>> PrnLimitsOfLinesAsync(
        IReadOnlyCollection<Guid> lineIds, CancellationToken ct)
    {
        var tracked = db.ChangeTracker.Entries<PrescriptionItem>().Select(e => e.Entity).Where(i => lineIds.Contains(i.Id)).ToList();
        var missing = lineIds.Except(tracked.Select(i => i.Id)).ToList();
        var stored = missing.Count == 0
            ? []
            : await db.Set<PrescriptionItem>().AsNoTracking().Where(i => missing.Contains(i.Id)).ToListAsync(ct);
        return tracked.Concat(stored)
            .Where(i => DoseCalculator.IsWhenRequired(i.Frequency, i.CustomFrequency) || DoseCalculator.IsAsDirected(i.Frequency, i.CustomFrequency))
            .ToDictionary(i => i.Id, i => (
                i.MinIntervalHours is > 0 ? i.MinIntervalHours : null,
                i.DosesPerDay is >= 1 ? (int?)(int)Math.Floor(i.DosesPerDay.Value) : null));
    }

    public async Task StopPrescriptionAsync(PrescriptionCancelled cancelled, CancellationToken ct)
    {
        var orders = await db.Set<MedicationOrder>()
            .Where(o => o.PrescriptionId == cancelled.PrescriptionId && o.Status == MedicationOrderStatus.Active)
            .ToListAsync(ct);
        if (orders.Count == 0)
        {
            return;
        }

        var now = time.GetUtcNow();
        var reason = Fit($"Prescription cancelled: {cancelled.Reason}", 300)!;
        orders.ForEach(o => o.Stop(null, reason, now));

        // Every dose still due, overdue ones too: none of a cancelled prescription is given.
        var ids = orders.Select(o => o.Id).ToList();
        var due = await db.Set<MedicationAdministration>()
            .Where(m => m.MedicationOrderId != null && ids.Contains(m.MedicationOrderId.Value) && m.Status == MarStatus.Due)
            .ToListAsync(ct);
        due.ForEach(m => m.CancelIfDue("Prescription cancelled"));
    }

    /// <summary>
    /// A completed discharge ends the stay's medicines: its active chart lines stop and the doses scheduled from the
    /// discharge on are cancelled, so the MAR, a legal record, does not show a dose as due for a patient who has gone.
    /// Doses that fell due before the discharge stay for the nurse to document, as when a line is stopped.
    /// </summary>
    public async Task StopForDischargeAsync(PatientDischarged discharged, CancellationToken ct)
    {
        const string reason = "Patient discharged";
        var orders = await db.Set<MedicationOrder>()
            .Where(o => o.AdmissionId == discharged.AdmissionId && o.Status == MedicationOrderStatus.Active)
            .ToListAsync(ct);
        orders.ForEach(o => o.Stop(null, reason, discharged.DischargedAt));
        var future = await db.Set<MedicationAdministration>()
            .Where(m => m.AdmissionId == discharged.AdmissionId && m.Status == MarStatus.Due && m.ScheduledAt >= discharged.DischargedAt)
            .ToListAsync(ct);
        future.ForEach(m => m.CancelIfDue(reason));
    }

    /// <summary>
    /// Charts what the pharmacy issued, line by line (<see cref="MarRules.OrderSupplied"/>). The chart line a prescription line
    /// became gets the next 24 hours of its doses (kept a day ahead from then, <see cref="MarChartAheadJob"/>). So does an active
    /// line of the same drug, for a medicine issued with no prescription line on the chart: a ward indent or a direct issue
    /// supplies the order already there (a replacement ampoule of a STAT order charts nothing more), and makes no second line.
    /// Only when the chart has no line of the drug is one made for it, "as directed" and with no dose: the doctor orders the
    /// dose and frequency before any is given. That line takes the drug's class from the master, as one typed on the ward
    /// does, and an item the master no longer has is charted high-alert (<see cref="MarRules.DrugClass"/>). For patients
    /// already in discharge, a medicine with no line is a take-home medicine and not put on the ward MAR. Nothing is charted
    /// on a stay that is not the issue's patient's.
    /// </summary>
    public async Task ChartDispenseAsync(MedicationDispensed dispensed, CancellationToken ct)
    {
        if (dispensed.AdmissionId is not { } admissionId)
        {
            return;
        }

        var admission = await ActiveAdmissionAsync(admissionId, ct);
        if (admission is null || admission.Value.PatientId != dispensed.PatientId)
        {
            return;
        }

        var lineIds = dispensed.Lines.Where(l => l.PrescriptionLineId != null).Select(l => l.PrescriptionLineId!.Value).ToList();
        var itemIds = dispensed.Lines.Select(l => l.ItemId).Distinct().ToList();
        var orders = await db.Set<MedicationOrder>()
            .Where(o => o.AdmissionId == admissionId
                        && ((o.PrescriptionLineId != null && lineIds.Contains(o.PrescriptionLineId.Value))
                            || (o.Status == MedicationOrderStatus.Active && o.DrugItemId != null && itemIds.Contains(o.DrugItemId.Value))))
            .ToListAsync(ct);
        var drugs = await DrugClassesAsync(
            [.. dispensed.Lines.Where(l => MarRules.OrderSupplied(l.PrescriptionLineId, l.ItemId, orders) is null).Select(l => l.ItemId).Distinct()], ct);

        foreach (var line in dispensed.Lines)
        {
            if (MarRules.OrderSupplied(line.PrescriptionLineId, line.ItemId, orders) is { } order)
            {
                order.LastDispensedAt = dispensed.DispensedAt;
                await ScheduleAsync(order, dispensed.DispensedAt, Fit(line.BatchNumber, 64), dispensed.DispenseId, ct);
                continue;
            }

            if (admission.Value.Status != AdmissionStatus.Admitted)
            {
                continue;
            }

            // A controlled or high-alert medicine issued this way is witnessed when given, as the master says; so is one the
            // master no longer has.
            var pharmacyOrder = MedicationOrder.FromPharmacyIssue(dispensed, line, admission.Value.FacilityId, admissionId, admission.Value.PatientId, drugs);
            db.Add(pharmacyOrder);

            // Another batch of the same drug in this issue supplies the line just made.
            orders.Add(pharmacyOrder);
        }
    }

    public async Task<IReadOnlyList<WardMarItem>> WardDueAsync(Guid wardId, int withinMinutes, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var until = now.AddMinutes(withinMinutes);
        var rows = await (
                from m in db.Set<MedicationAdministration>().AsNoTracking()
                join a in db.Set<Admission>() on m.AdmissionId equals a.Id
                join p in db.Set<Patient>() on m.PatientId equals p.Id
                join b in db.Set<Bed>() on a.BedId equals b.Id into beds
                from b in beds.DefaultIfEmpty()
                join o in db.Set<MedicationOrder>() on m.MedicationOrderId equals (Guid?)o.Id into orders
                from o in orders.DefaultIfEmpty()
                where a.WardId == wardId && (a.Status == AdmissionStatus.Admitted || a.Status == AdmissionStatus.DischargeInitiated)
                      && m.Status == MarStatus.Due && m.ScheduledAt < until
                orderby m.ScheduledAt
                select new
                {
                    m.Id,
                    m.AdmissionId,
                    m.PatientId,
                    p.Uhid,
                    p.FullName,
                    BedLabel = b != null ? b.Label : null,
                    m.DrugName,
                    m.Dose,
                    m.Route,
                    m.ScheduledAt,
                    m.Version,
                    m.Notes,
                    Order = o,
                })
            .Take(500)
            .ToListAsync(ct);
        var grace = await GraceAsync(currentUser.FacilityId, ct);
        var holds = await StewardshipOfAsync(rows.Where(r => r.Order is not null).Select(r => r.Order!).DistinctBy(o => o.Id), ct);
        return rows.Select(r => new WardMarItem(r.Id, r.AdmissionId, r.PatientId, r.Uhid, r.FullName, r.BedLabel, r.DrugName, r.Dose, r.Route, r.ScheduledAt,
                MarRules.IsOverdue(MarStatus.Due, r.ScheduledAt, now, grace), (int)Math.Max(0, (now - r.ScheduledAt).TotalMinutes), r.Version,
                MarRules.RequiresWitness(r.Order),
                HeldBecause(r.Order, r.Order is null ? null : holds.GetValueOrDefault(r.Order.Id)), r.Notes, r.Order?.Instructions))
            .ToList();
    }

    /// <summary>
    /// The verbal and telephone orders, and the nurses' stops, waiting for a doctor's countersignature in this facility,
    /// longest waiting first: for one ward (its nurses and nurse in charge), for the signed-in doctor (<paramref name="mine"/>:
    /// those they countersign), and only those past their time (<paramref name="overdueOnly"/>).
    /// </summary>
    public async Task<IReadOnlyList<AwaitingCountersignatureItem>> AwaitingCountersignatureAsync(Guid? wardId, bool mine, bool overdueOnly, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var me = currentUser.PractitionerId;
        if (mine && me is null)
        {
            return [];
        }

        var rows = from o in db.Set<MedicationOrder>().AsNoTracking()
                   join a in db.Set<Admission>() on o.AdmissionId equals a.Id
                   join p in db.Set<Patient>() on o.PatientId equals p.Id
                   join w in db.Set<Ward>() on a.WardId equals w.Id into wards
                   from w in wards.DefaultIfEmpty()
                   join b in db.Set<Bed>() on a.BedId equals b.Id into beds
                   from b in beds.DefaultIfEmpty()
                   where (o.Mode != MedicationOrderMode.Written && o.CountersignedAt == null)
                         || (o.StopRequestedAt != null && o.Status == MedicationOrderStatus.Active)
                   select new
                   {
                       Order = o,
                       AdmissionId = a.Id,
                       a.PatientId,
                       p.Uhid,
                       p.FullName,
                       a.WardId,
                       WardName = w != null ? w.Name : null,
                       BedLabel = b != null ? b.Label : null,
                       Countersigner = o.OrderedByPractitionerId ?? a.ConsultantPractitionerId,
                       Due = o.Mode != MedicationOrderMode.Written && o.CountersignedAt == null ? o.CountersignDueAt : o.StopCountersignDueAt,
                   };
        if (wardId is { } ward)
        {
            rows = rows.Where(r => r.WardId == ward);
        }

        if (mine)
        {
            rows = rows.Where(r => r.Countersigner == me);
        }

        if (overdueOnly)
        {
            rows = rows.Where(r => (r.Order.Mode != MedicationOrderMode.Written && r.Order.CountersignedAt == null && r.Order.CountersignDueAt < now)
                                   || (r.Order.StopRequestedAt != null && r.Order.Status == MedicationOrderStatus.Active && r.Order.StopCountersignDueAt < now));
        }

        var found = await rows.OrderBy(r => r.Due).Take(500).ToListAsync(ct);
        var orders = await ToDtosAsync([.. found.Select(r => r.Order)], ct);
        return [.. found.Select((r, i) => new AwaitingCountersignatureItem(orders[i], r.AdmissionId, r.PatientId, r.Uhid, r.FullName, r.WardId, r.WardName, r.BedLabel))];
    }

    /// <summary>
    /// Tells the doctor, and the facility's nurses in charge (<c>nursing.in_charge</c>), of each verbal or telephone order and
    /// each nurse's stop not countersigned in time, once each, audited at Warning. Run by <see cref="CountersignOverdueJob"/>.
    /// </summary>
    public async Task<int> NotifyOverdueCountersignaturesAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var due = await (
                from o in db.Set<MedicationOrder>()
                join a in db.Set<Admission>() on o.AdmissionId equals a.Id
                join w in db.Set<Ward>() on a.WardId equals w.Id into wards
                from w in wards.DefaultIfEmpty()
                where (o.Mode != MedicationOrderMode.Written && o.CountersignedAt == null && o.CountersignDueAt < now && o.CountersignOverdueNotifiedAt == null)
                      || (o.StopRequestedAt != null && o.Status == MedicationOrderStatus.Active && o.StopCountersignDueAt < now && o.StopOverdueNotifiedAt == null)
                select new { Order = o, Countersigner = o.OrderedByPractitionerId ?? a.ConsultantPractitionerId, WardName = w != null ? w.Name : null })
            .Take(200)
            .ToListAsync(ct);
        if (due.Count == 0)
        {
            return 0;
        }

        var told = new List<(Guid FacilityId, Guid? Doctor, string Title, string Body)>();
        foreach (var row in due)
        {
            var order = row.Order;
            var where = row.WardName is null ? "" : $" on {row.WardName}";
            if (order.CountersignOverdue(now) && order.CountersignOverdueNotifiedAt is null)
            {
                order.CountersignOverdueNotifiedAt = now;
                var body = $"{Words(order)}{where}: {(order.Mode == MedicationOrderMode.Telephone ? "telephone" : "verbal")} order written by {order.EnteredByName} on {Local(order.CreatedAt)}, not countersigned by {Local(order.CountersignDueAt!.Value)}.";
                audit.Add(OrderAudit(order, "medication.countersign_overdue", body, AuditSeverity.Warning));
                told.Add((order.FacilityId, row.Countersigner, "Verbal order not countersigned in time", body));
            }

            if (order.StopCountersignOverdue(now) && order.StopOverdueNotifiedAt is null)
            {
                order.StopOverdueNotifiedAt = now;
                var body = $"{Words(order)}{where}: stop asked for by {order.StopRequestedByName} on {Local(order.StopRequestedAt!.Value)}, not countersigned by {Local(order.StopCountersignDueAt!.Value)}. Its doses are held.";
                audit.Add(OrderAudit(order, "medication.stop_countersign_overdue", body, AuditSeverity.Warning));
                told.Add((order.FacilityId, row.Countersigner, "Stop of a medicine not countersigned in time", body));
            }
        }

        await db.SaveChangesAsync(ct);
        foreach (var (facilityId, doctor, title, body) in told)
        {
            if (doctor is { } doctorId)
            {
                await NotifyDoctorAsync(doctorId, title, body, ct, "warning");
            }

            await notifications.NotifyPermissionHoldersAsync(InpatientPermissions.NursingInCharge, facilityId, title, body, CountersignaturesLink, Category, "warning", ct);
        }

        return told.Count;
    }

    /// <summary>The orders as the chart shows them: the doctor named, and whether the signed-in user countersigns what waits.</summary>
    public async Task<List<MedicationOrderDto>> ToDtosAsync(IReadOnlyList<MedicationOrder> orders, CancellationToken ct)
    {
        if (orders.Count == 0)
        {
            return [];
        }

        var admissionIds = orders.Select(o => o.AdmissionId).Distinct().ToList();
        var consultants = await db.Set<Admission>().AsNoTracking().Where(a => admissionIds.Contains(a.Id))
            .Select(a => new { a.Id, a.ConsultantPractitionerId })
            .ToDictionaryAsync(a => a.Id, a => a.ConsultantPractitionerId, ct);
        var doctorIds = orders.Select(o => o.OrderedByPractitionerId).OfType<Guid>().Distinct().ToList();
        var names = await db.Set<Practitioner>().AsNoTracking().Where(p => doctorIds.Contains(p.Id))
            .Select(p => new { p.Id, p.DisplayName })
            .ToDictionaryAsync(p => p.Id, p => p.DisplayName, ct);
        var me = currentUser.PractitionerId;
        var prescribes = me is not null && orders.Any(o => o.AwaitingCountersignature || o.StopPending) && await PrescribesAsync(ct);
        var now = time.GetUtcNow();
        var requests = await stewardship.RequestsForMedicinesAsync([.. orders.Select(o => WardStewardshipGate.Medicine(o, o.FacilityId, o.PatientId, o.AdmissionId, o.DrugName))], ct);
        return
        [
            .. orders.Select(o =>
            {
                var countersigner = o.OrderedByPractitionerId ?? consultants.GetValueOrDefault(o.AdmissionId);
                var canCountersign = prescribes && countersigner == me && (o.AwaitingCountersignature || o.StopPending);
                return ToDto(o, o.OrderedByPractitionerId is { } id ? names.GetValueOrDefault(id) : null, canCountersign, now, requests.GetValueOrDefault(o.Id));
            }),
        ];
    }

    internal static MedicationOrderDto ToDto(
        MedicationOrder o, string? orderedByName, bool canCountersign, DateTimeOffset now, WardAntimicrobialRequest? stewardship = null) => new(
        o.Id, o.PrescriptionId, o.DrugItemId, o.DrugName, o.GenericName, o.Strength, o.Dose, o.Route, o.Frequency, o.DurationDays, o.StartAt, o.EndAt,
        o.Instructions, o.IsControlledDrug, o.IsAsNeeded, o.Source, o.Status, o.LastDispensedAt, o.StoppedAt, o.StopReason, DoseSchedule.TimesOfDay(o.Frequency),
        o.IsHighAlert, o.Mode, o.IsEmergency, o.OrderedByPractitionerId, orderedByName, o.EnteredByName, o.AwaitingCountersignature, o.CountersignDueAt,
        o.CountersignOverdue(now), o.CountersignedAt, o.CountersignedByName, o.StopPending, o.StopPending ? o.StopRequestedAt : null,
        o.StopPending ? o.StopRequestedByName : null, o.StopPending ? o.StopRequestReason : null, o.StopCountersignOverdue(now), o.DosesHeld, canCountersign,
        o.Version, stewardship, o.MinIntervalHours, o.MaxDosesPer24Hours, PrnLimits.Describe(o.MinIntervalHours, o.MaxDosesPer24Hours));

    internal static MarEntryDto ToDto(
        MedicationAdministration m, DateTimeOffset now, TimeSpan grace, MedicationOrder? order, WardAntimicrobialRequest? stewardship = null) => new(
        m.Id, m.MedicationOrderId, m.DrugName, m.Dose, m.Route, m.ScheduledAt, m.Status, m.IsOverdue(now, grace), m.IsAdHoc, m.AdministeredAt,
        m.RecordedByName, m.Reason, m.BatchNumber, m.WitnessName, m.Notes, m.Version, MarRules.RequiresWitness(order),
        m.Status == MarStatus.Due ? HeldBecause(order, stewardship) : null);

    /// <summary>
    /// The stewardship requests that cover these chart lines, by order id, for the chart to show which doses stewardship holds
    /// (<see cref="WardAntimicrobialRequest.DoseRefusal"/>).
    /// </summary>
    internal async Task<IReadOnlyDictionary<Guid, WardAntimicrobialRequest>> StewardshipOfAsync(IEnumerable<MedicationOrder> orders, CancellationToken ct) =>
        await stewardship.RequestsForMedicinesAsync([.. orders.Select(o => WardStewardshipGate.Medicine(o, o.FacilityId, o.PatientId, o.AdmissionId, o.DrugName))], ct);

    /// <summary>
    /// Why the order's doses are held (the refusal's code), or null when a dose may be given: the order itself (not active, a
    /// countersignature or stop waiting), else stewardship (<see cref="WardStewardshipGate.ApprovalRequired"/>).
    /// </summary>
    private static string? HeldBecause(MedicationOrder? order, WardAntimicrobialRequest? stewardship = null) =>
        order?.CanGiveDose() is { IsFailure: true } held ? held.Error!.Code : stewardship?.DoseRefusal is not null ? WardStewardshipGate.ApprovalRequired : null;

    private static MedicationAdministration NewDose(MedicationOrder order, DateTimeOffset at, bool isAdHoc, string? batchNumber, Guid? dispenseId) => new()
    {
        FacilityId = order.FacilityId,
        AdmissionId = order.AdmissionId,
        PatientId = order.PatientId,
        MedicationOrderId = order.Id,
        DispenseId = dispenseId,
        DrugName = order.DrugName,
        Dose = order.Dose,
        Route = order.Route,
        ScheduledAt = at,
        Status = MarStatus.Due,
        IsAdHoc = isAdHoc,
        BatchNumber = batchNumber,
    };

    private async Task<(Guid FacilityId, Guid PatientId, AdmissionStatus Status)?> ActiveAdmissionAsync(Guid admissionId, CancellationToken ct)
    {
        var admission = await db.Set<Admission>().AsNoTracking()
            .Where(a => a.Id == admissionId && (a.Status == AdmissionStatus.Admitted || a.Status == AdmissionStatus.DischargeInitiated))
            .Select(a => new { a.FacilityId, a.PatientId, a.Status })
            .FirstOrDefaultAsync(ct);
        return admission is null ? null : (admission.FacilityId, admission.PatientId, admission.Status);
    }

    /// <summary>Whether the signed-in user may sign prescriptions (<c>clinical.prescriptions.sign</c>): a prescriber.</summary>
    private async Task<bool> PrescribesAsync(CancellationToken ct) =>
        currentUser.UserId is { } userId && !currentUser.IsPatient && await permissions.HasPermissionAsync(userId, ClinicalPermissions.PrescriptionsSign, ct);

    /// <summary>
    /// Only the doctor who countersigns, from their own account (the practitioner linked to it) and as a prescriber: never
    /// the nurse who wrote the order or asked for the stop, and never another doctor.
    /// </summary>
    private async Task<Result> EnsureCountersignerAsync(Guid? doctorId, string what, CancellationToken ct)
    {
        if (doctorId is { } id && currentUser.PractitionerId == id && await PrescribesAsync(ct))
        {
            return Result.Success();
        }

        var name = doctorId is { } named
            ? await db.Set<Practitioner>().AsNoTracking().Where(p => p.Id == named).Select(p => p.DisplayName).FirstOrDefaultAsync(ct)
            : null;
        return Error.Forbidden("medication.countersign_not_prescriber",
            $"Only {name ?? "the doctor named on the order"} countersigns {what}, signed in as themselves.");
    }

    /// <summary>The doctor's own staff account, when they have exactly one (an order in their name is theirs to justify to stewardship); else null.</summary>
    private async Task<Guid?> DoctorUserAsync(Guid practitionerId, CancellationToken ct)
    {
        var users = await db.Set<User>().AsNoTracking()
            .Where(u => u.PractitionerId == practitionerId && u.IsActive && u.Type == UserType.Staff)
            .Select(u => u.Id)
            .Take(2)
            .ToListAsync(ct);
        return users.Count == 1 ? users[0] : null;
    }

    /// <summary>Who countersigns a nurse's stop: the doctor the order is in the name of, or else the patient's consultant.</summary>
    private async Task<Guid?> StopCountersignerAsync(MedicationOrder order, CancellationToken ct) =>
        order.OrderedByPractitionerId
        ?? await db.Set<Admission>().AsNoTracking().Where(a => a.Id == order.AdmissionId).Select(a => a.ConsultantPractitionerId).FirstOrDefaultAsync(ct);

    /// <summary>
    /// Cancels every dose of the order still due, an overdue one too: a stopped medicine is not given, whenever its dose fell
    /// due. A dose given before the stop and not yet recorded is added as a dose with no order, with the time it was given.
    /// </summary>
    private async Task CancelDueAsync(Guid orderId, string reason, CancellationToken ct)
    {
        var due = await db.Set<MedicationAdministration>()
            .Where(m => m.MedicationOrderId == orderId && m.Status == MarStatus.Due)
            .ToListAsync(ct);
        due.ForEach(m => m.CancelIfDue(reason));
    }

    /// <summary>Tells the doctor, on every staff account linked to their practitioner record.</summary>
    private async Task NotifyDoctorAsync(Guid practitionerId, string title, string body, CancellationToken ct, string severity = "info")
    {
        var users = await db.Set<User>().AsNoTracking()
            .Where(u => u.PractitionerId == practitionerId && u.IsActive && u.Type == UserType.Staff)
            .Select(u => u.Id)
            .ToListAsync(ct);
        await notifications.NotifyUsersAsync(users, title, body, CountersignaturesLink, Category, severity, ct);
    }

    private static AuditEntry OrderAudit(MedicationOrder order, string action, string summary, AuditSeverity severity) =>
        new(AuditCategories.Clinical, action, summary.Length <= 1000 ? summary : summary[..999] + "…")
        {
            PatientId = order.PatientId,
            EntityType = nameof(MedicationOrder),
            EntityId = order.Id.ToString(),
            Severity = severity,
            Details = new
            {
                order.AdmissionId,
                order.Mode,
                order.IsEmergency,
                order.IsControlledDrug,
                order.IsHighAlert,
                order.OrderedByPractitionerId,
                order.EnteredBy,
                order.CountersignDueAt,
                order.CountersignedBy,
                order.StopRequestedBy,
                order.StopCountersignDueAt,
            },
        };

    /// <summary>"Morphine 2 mg IV, STAT".</summary>
    private static string Words(MedicationOrder order) =>
        $"{order.DrugName} {order.Dose}{(order.Route is null ? "" : " " + order.Route)}, {order.Frequency}";

    private static string Local(DateTimeOffset at) => IndiaClock.ToLocal(at).ToString("dd-MM-yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture);

    private static string Late(TimeSpan by) => by.TotalHours >= 1 ? $"{(int)by.TotalHours} h {by.Minutes} min" : $"{Math.Max(1, (int)by.TotalMinutes)} min";

    private string Name() => currentUser.DisplayName ?? currentUser.UserName ?? "Unknown user";

    /// <summary>Other modules' text may exceed this module's column sizes; truncating keeps their transaction from failing.</summary>
    private static string? Fit(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        return trimmed.Length <= max ? trimmed : trimmed[..max];
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Dialysis;
using HyFib.HealthCare360.Modules.SpecialtyCare.Features.Dialysis;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Settings;

namespace HyFib.HealthCare360.Modules.SpecialtyCare.Services;

/// <summary>The infection status asked for, on the lab result that supports it.</summary>
public sealed record InfectionStatusPayload(Guid PatientId, SeroStatus From, SeroStatus To, Guid LabResultId, DateOnly TestedOn, string Reason);

/// <summary>A change made at once (<see cref="Made"/>), or asked for (<see cref="Asked"/>).</summary>
public sealed record InfectionStatusOutcome(bool Made, ApprovalRequestDto? Asked);

/// <summary>
/// A dialysis patient's infection status (DIA-02), which decides the machine they are dialysed on and their isolation: it
/// changes only with a verified lab result of the patient, for the infection concerned, from the last 90 days. A
/// sero-negative patient found positive is isolated at once; taking a patient off a positive status (to sero-negative, or
/// to another positive status) waits for a second person who approves infection status changes, never the one who asked
/// (maker-checker, slice 15). A hospital lets one person make that change only by switching
/// <see cref="ApprovalSetting"/> off, which waits for a second administrator; the lab result is required either way.
/// </summary>
public sealed class InfectionStatusService(
    HospitalDbContext db, IApprovals approvals, ISettingsService settings, IAuditLogger audit, ICurrentUser currentUser, MergedRecords merged,
    PatientAccessGuard guard, TimeProvider time)
{
    public const string ChangeKind = "dialysis.infection_status";

    /// <summary>Facility setting (bool, on unless false): taking a patient off a positive status waits for a second person.</summary>
    public const string ApprovalSetting = "dialysis.infectionStatusApproval";

    public async Task<Result<InfectionStatusOutcome>> ChangeAsync(Guid patientId, ChangeInfectionStatusRequest request, CancellationToken ct)
    {
        // Records or asks for the patient's HIV, HBV or HCV status: only someone who may open the chart (EHR-07), as GetProfile and InfectionResults.
        var access = await guard.EnsureCanOpenChartAsync(patientId, ct);
        if (access.IsFailure)
        {
            return access.Error!;
        }

        var profile = await db.Set<DialysisPatientProfile>().FirstOrDefaultAsync(p => p.PatientId == patientId, ct);
        if (profile is null)
        {
            return Error.NotFound("Dialysis profile", patientId);
        }

        if (request.SeroStatus is not { } to)
        {
            return Error.Field("seroStatus", "Choose the infection status: negative, HBsAg, HCV or HIV.");
        }

        db.SetExpectedVersion(profile, request.Version);
        var rescreening = InfectionStatusChange.IsRescreening(profile.SeroStatus, to);
        if (profile.SeroStatus == to && !rescreening)
        {
            return Error.Rule("dialysis.infection_status_same", $"The patient is already {SeroSegregation.Describe(profile.SeroStatus)}.");
        }

        if (!InfectionStatusChange.CanBeAsked(to))
        {
            return Error.Field("seroStatus", "A status comes with a lab result: choose negative, HBsAg, HCV or HIV.");
        }

        var evidence = await EvidenceAsync(profile, to, request.LabResultId, ct);
        if (evidence.IsFailure)
        {
            return evidence.Error!;
        }

        var name = Name();
        if (rescreening)
        {
            // The status stays as it is, on the shared machines it is already on: no second person. The next re-screening
            // falls due from the oldest of the three results.
            Apply(profile, to, request.LabResultId, evidence.Value, name, null);
            audit.Add(new AuditEntry(AuditCategories.Data, "dialysis.rescreening_recorded",
                Clip($"Re-screening of a sero-negative dialysis patient recorded by {name}, still sero-negative, on {evidence.Value.Words} — {request.Reason.Trim()}"))
            {
                PatientId = profile.PatientId,
                EntityType = nameof(DialysisPatientProfile),
                EntityId = profile.Id.ToString(),
                Severity = AuditSeverity.Info,
                Details = new { profile.SeroStatus, profile.SeroTestedOn, profile.SeroLabResultId, changedBy = currentUser.UserId },
            });
            await db.SaveChangesAsync(ct);
            return new InfectionStatusOutcome(true, null);
        }

        var waits = InfectionStatusChange.Waits(profile.SeroStatus, to);
        if (!waits || await settings.GetAsync<bool?>(ApprovalSetting, profile.FacilityId, ct) == false)
        {
            var from = profile.SeroStatus;
            Apply(profile, to, request.LabResultId, evidence.Value, name, null);
            Audit(profile, Words(from, to, evidence.Value, name, request.Reason.Trim(), waits), null,
                waits || (from == SeroStatus.AwaitingSerology && to == SeroStatus.Negative) ? AuditSeverity.Warning : AuditSeverity.Info);
            await db.SaveChangesAsync(ct);
            return new InfectionStatusOutcome(true, null);
        }

        List<ApprovalDetail> details =
        [
            new("Infection status", $"{SeroSegregation.Describe(profile.SeroStatus)} → {SeroSegregation.Describe(to)}"),
            new("Lab result", evidence.Value.Words),
            new("Machine", to == SeroStatus.Negative && profile.SeroStatus == SeroStatus.AwaitingSerology
                ? "From now on dialysed on the shared sero-negative machines, no longer on those dedicated to patients awaiting serology"
                : $"From now on dialysed only on machines dedicated to {SeroSegregation.Describe(to)} patients"),
            new("Reason", request.Reason.Trim()),
            new("Who decides", "Someone who approves infection status changes, never the one who asked."),
        ];
        var asked = await approvals.RequestAsync(ChangeKind,
            new ApprovalSubject(nameof(DialysisPatientProfile), profile.Id, profile.Version, profile.FacilityId, profile.PatientId),
            new InfectionStatusPayload(patientId, profile.SeroStatus, to, request.LabResultId, evidence.Value.TestedOn, request.Reason.Trim()),
            $"Change a dialysis patient's infection status: {SeroSegregation.Describe(profile.SeroStatus)} → {SeroSegregation.Describe(to)}",
            details, request.Reason, ct);
        return asked.IsFailure ? asked.Error! : new InfectionStatusOutcome(false, asked.Value);
    }

    /// <summary>The audit summary of a change made by one person: a first status in its own words, then isolation, then the rest.</summary>
    private static string Words(SeroStatus from, SeroStatus to, Evidence evidence, string name, string reason, bool waits)
    {
        var change = $"{SeroSegregation.Describe(from)} → {SeroSegregation.Describe(to)}";
        if (from == SeroStatus.AwaitingSerology)
        {
            return $"First infection status of a dialysis patient recorded by {name} ({change}){(waits ? " without a second person (not required here)" : ", isolated at once")}, on {evidence.Words} — {reason}";
        }

        return waits
            ? $"Dialysis infection status changed by {name} alone (a second person is not required here): {change}, on {evidence.Words} — {reason}"
            : $"Dialysis patient isolated at once: {change}, on {evidence.Words} — {reason}";
    }

    /// <summary>Makes an approved change in the approval's transaction: only over the profile as it was asked for, on a result still recent.</summary>
    internal async Task<Result<string>> ChangeApprovedAsync(ApprovalRequest approval, CancellationToken ct)
    {
        var asked = ApprovalPayload.Read<InfectionStatusPayload>(approval.Payload);
        var profile = await db.Set<DialysisPatientProfile>().FirstOrDefaultAsync(p => p.PatientId == asked.PatientId, ct);
        if (profile is null)
        {
            return Error.NotFound("Dialysis profile", asked.PatientId);
        }

        // The status is the patient's chart: changed only by an approver who may open it, as asking was (a restricted record,
        // a sensitive category: EHR-07). A refusal leaves the request waiting for one who may.
        var open = await guard.EnsureCanOpenChartAsync(profile.PatientId, ct);
        if (open.IsFailure)
        {
            return open.Error!;
        }

        if (profile.Version != approval.SubjectVersion || profile.SeroStatus != asked.From)
        {
            return Error.Rule("approval.stale", "The patient's dialysis profile changed after this was asked for, so nothing was changed. Ask again.");
        }

        var evidence = await EvidenceAsync(profile, asked.To, asked.LabResultId, ct);
        if (evidence.IsFailure)
        {
            return Error.Rule("approval.stale", $"The lab result no longer supports the change, so nothing was changed: {evidence.Error!.Message}");
        }

        var name = Name();
        Apply(profile, asked.To, asked.LabResultId, evidence.Value, name, approval.RequestedByName);
        var outcome = asked.From == SeroStatus.AwaitingSerology
            ? $"First infection status of a dialysis patient recorded: {SeroSegregation.Describe(asked.From)} → {SeroSegregation.Describe(asked.To)}"
            : $"Dialysis infection status changed: {SeroSegregation.Describe(asked.From)} → {SeroSegregation.Describe(asked.To)}";
        Audit(profile, $"{outcome}, on {evidence.Value.Words}. Asked for by {approval.RequestedByName}, approved by {name}: {asked.Reason}", approval, AuditSeverity.Warning);
        return outcome;
    }

    private sealed record Evidence(DateOnly TestedOn, string Words);

    /// <summary>A screen and its clinical test date (<see cref="SerologyResults"/>: when the sample was collected, or verified when it has none).</summary>
    private sealed record Screen(
        Guid Id, SeroStatus Infection, string TestCode, string TestName, string? ValueText, decimal? NumericValue, ResultFlag? Flag, DateOnly On, bool Collected);

    // Only the result's words are read as words: a numeric value (an S/CO ratio) is read by its flag.
    private static ScreenReading ReadOf(Screen r) => InfectionStatusChange.Read(r.ValueText, r.Flag switch
    {
        null => null,
        ResultFlag.Normal => ResultFlagKind.Normal,
        ResultFlag.Abnormal => ResultFlagKind.Abnormal,
        ResultFlag.High => ResultFlagKind.High,
        ResultFlag.Critical or ResultFlag.CriticalHigh => ResultFlagKind.Critical,
        _ => ResultFlagKind.Other,
    });

    private static string ScreenWords(Screen r)
    {
        var value = r.ValueText ?? r.NumericValue?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "—";
        return $"{r.TestName}: {value}{(r.Flag is { } flag ? $" ({flag})" : string.Empty)}, {SerologyResults.DateWords(r.On, r.Collected)}";
    }

    /// <summary>
    /// The supporting result, read for its value: the patient's own (or one kept under a record merged into the patient, as the
    /// user may see it: <see cref="MergedRecords"/>), verified, from the last 90 days, for the infection concerned. Going positive
    /// needs a reactive result of that infection; going negative a non-reactive one of the infection the patient is positive for.
    /// A patient awaiting serology goes to sero-negative only when the latest verified result of each of the three screens
    /// (HBsAg, anti-HCV, HIV) is non-reactive.
    /// </summary>
    private async Task<Result<Evidence>> EvidenceAsync(DialysisPatientProfile profile, SeroStatus asked, Guid labResultId, CancellationToken ct)
    {
        var records = await merged.ShownWithAsync(profile.PatientId, ct);
        var result = await db.Set<LabResult>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .FirstOrDefaultAsync(r => r.Id == labResultId && records.Contains(r.PatientId), ct);
        if (result is null)
        {
            return Error.Field("labResultId", "Choose one of this patient's lab results.");
        }

        if (result.Status != LabResultStatus.Verified || result.VerifiedAt is not { } verifiedAt)
        {
            return Error.Rule("dialysis.lab_result_unverified", $"{result.TestName} is not verified yet; the infection status changes on a verified result.");
        }

        // A patient awaiting serology going on sero-negative, and a sero-negative patient re-screened, rest on all three screens.
        var awaitingNegative = InfectionStatusChange.RestsOnAllScreens(profile.SeroStatus, asked);
        var tested = InfectionStatusChange.Tested(profile.SeroStatus, asked);
        if (awaitingNegative ? !InfectionStatusChange.TestsForAny(result.TestCode, result.TestName) : !InfectionStatusChange.TestsFor(tested, result.TestCode, result.TestName))
        {
            return Error.Rule("dialysis.lab_result_mismatch", awaitingNegative
                ? $"{result.TestName} is not an infection screen. Choose the patient's HBsAg, anti-HCV or HIV result."
                : $"{result.TestName} does not test for {Infection(tested)}. Choose the patient's {Infection(tested)} result.");
        }

        // A screen is as old as its specimen: an old stored sample verified today is not a current screen.
        var collectedAt = result.SampleId is { } sampleId
            ? await db.Set<LabSample>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
                .Where(x => x.Id == sampleId).Select(x => x.CollectedAt).FirstOrDefaultAsync(ct)
            : null;
        var on = HospitalClock.ToLocalDate(collectedAt ?? verifiedAt);
        if (!InfectionStatusChange.Recent(on, time.Today()))
        {
            return Error.Rule("dialysis.lab_result_old",
                $"{result.TestName} was {SerologyResults.DateWords(on, collectedAt is not null)}; use a result of a sample taken in the last {InfectionStatusChange.MaxResultAgeDays} days.");
        }

        var infection = InfectionStatusChange.Screens.First(s => InfectionStatusChange.TestsFor(s, result.TestCode, result.TestName));
        var chosen = new Screen(result.Id, infection, result.TestCode, result.TestName, result.ValueText, result.NumericValue, result.Flag, on, collectedAt is not null);
        var reading = ReadOf(chosen);
        if (asked == SeroStatus.Negative ? reading != ScreenReading.NonReactive : reading != ScreenReading.Reactive)
        {
            return Error.Rule("dialysis.lab_result_value", asked == SeroStatus.Negative
                ? $"{result.TestName} is not read as non-reactive ({ScreenWords(chosen)}), so it does not support sero-negative."
                : $"{result.TestName} is not read as reactive ({ScreenWords(chosen)}), so it does not support {SeroSegregation.Describe(asked)}.");
        }

        if (!awaitingNegative)
        {
            return new Evidence(on, ScreenWords(chosen));
        }

        // The other screens: the latest verified result of each (across the merged records) must be non-reactive too.
        // A sample taken in the last 90 days was verified since then too, so the verification date bounds the read.
        var since = time.GetUtcNow().AddDays(-InfectionStatusChange.MaxResultAgeDays - 1);
        var rows = await SerologyResults.ListAsync(db, records, since, ct);
        var today = time.Today();
        var latest = new List<Screen>();
        foreach (var screen in InfectionStatusChange.Screens)
        {
            var row = rows.Where(r => InfectionStatusChange.TestsFor(screen, r.TestCode, r.TestName))
                .Select(r => new Screen(r.Id, screen, r.TestCode, r.TestName, r.ValueText, r.NumericValue, r.Flag, r.TestedOn, r.Collected))
                .Where(r => InfectionStatusChange.Recent(r.On, today))
                .FirstOrDefault();
            if (row is null)
            {
                return Error.Rule("dialysis.screens_missing", profile.SeroStatus == SeroStatus.Negative
                    ? $"A re-screening is recorded on verified results of all three screens from the last {InfectionStatusChange.MaxResultAgeDays} days: no {Infection(screen)} result yet."
                    : $"A patient awaiting serology goes on sero-negative only on verified results of all three screens from the last {InfectionStatusChange.MaxResultAgeDays} days: no {Infection(screen)} result yet.");
            }

            if (ReadOf(row) != ScreenReading.NonReactive)
            {
                return Error.Rule("dialysis.lab_result_value", profile.SeroStatus == SeroStatus.Negative
                    ? $"{row.TestName} is not read as non-reactive ({ScreenWords(row)}): record it as the infection it shows (Change infection status), which isolates the patient."
                    : $"{row.TestName} is not read as non-reactive ({ScreenWords(row)}), so the patient does not go on sero-negative.");
            }

            latest.Add(row);
        }

        return new Evidence(latest.Min(r => r.On), string.Join("; ", latest.Select(ScreenWords)));
    }

    private static void Apply(DialysisPatientProfile profile, SeroStatus to, Guid labResultId, Evidence evidence, string by, string? requestedBy)
    {
        profile.SeroStatus = to;
        profile.SeroTestedOn = evidence.TestedOn;
        profile.SeroLabResultId = labResultId;
        profile.SeroChangedByName = by;
        profile.SeroChangeRequestedByName = requestedBy;
    }

    private void Audit(DialysisPatientProfile profile, string summary, ApprovalRequest? approval, AuditSeverity severity) =>
        audit.Add(new AuditEntry(AuditCategories.Data, "dialysis.infection_status_changed", Clip(summary))
        {
            PatientId = profile.PatientId,
            EntityType = nameof(DialysisPatientProfile),
            EntityId = profile.Id.ToString(),
            Severity = severity,
            Details = new { profile.SeroStatus, profile.SeroLabResultId, approval = approval?.Id, requestedBy = approval?.RequestedBy, changedBy = currentUser.UserId },
        });

    private string Name() => currentUser.DisplayName ?? currentUser.UserName ?? "Staff";

    private static string Clip(string summary) => summary.Length <= 1000 ? summary : summary[..999] + "…";

    private static string Infection(SeroStatus status) => status switch
    {
        SeroStatus.HBsAg => "hepatitis B (HBsAg)",
        SeroStatus.HCV => "hepatitis C (anti-HCV)",
        SeroStatus.HIV => "HIV",
        _ => "the infection",
    };
}

/// <summary>A dialysis patient taken off a positive infection status: one asks with the lab result, a second person approves.</summary>
internal sealed class InfectionStatusApproval(InfectionStatusService service) : IApprovalAction
{
    public string Kind => InfectionStatusService.ChangeKind;

    public string Title => "Dialysis infection status change";

    public string ApprovePermission => SpecialtyCarePermissions.DialysisInfectionStatusApprove;

    public Task<Result<string>> ApplyAsync(ApprovalRequest request, CancellationToken ct) => service.ChangeApprovedAsync(request, ct);
}

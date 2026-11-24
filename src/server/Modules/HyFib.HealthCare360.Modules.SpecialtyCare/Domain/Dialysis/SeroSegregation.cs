namespace HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Dialysis;

/// <summary>
/// A doctor's clinical reason to go ahead with a dialysis session although the patient's re-screening is overdue (the emergency
/// override of a new clinical block): the patient's own nephrologist or a Consultant, signed in as themselves.
/// </summary>
/// <param name="IsDoctor">
/// The person may override: their account is linked to an active practitioner who is the patient's nephrologist or a Consultant
/// (see <see cref="SeroSegregation.MayOverride"/>); a resident or a visiting doctor who is not the patient's nephrologist may not.
/// </param>
public sealed record RescreeningOverride(string? Reason, Guid? ByUserId, string ByName, bool IsDoctor);

/// <summary>What a session needs to know about the patient's infection status to be scheduled or started.</summary>
public sealed record SeroCheck(SeroStatus Status, DateOnly? TestedOn, DateOnly Today, RescreeningOverride? Override = null)
{
    /// <summary>The check for a patient whose status is current (tested today): no re-screening is due.</summary>
    public static SeroCheck Current(SeroStatus status, DateOnly today) => new(status, today, today);
}

/// <summary>
/// Infection-control rules for haemodialysis (DIA-02). Hepatitis B, hepatitis C and HIV spread between patients
/// through shared machines, so every machine is dedicated to one sero category and a patient may only be dialysed
/// on a machine of exactly their category. Enforced when a session is scheduled and again when it starts. A patient with no
/// result on record is awaiting serology (never "negative" by default) and has machines of their own, and a sero-negative
/// patient whose re-screening is overdue is dialysed only on a doctor's clinical reason.
/// </summary>
public static class SeroSegregation
{
    /// <summary>Sero-negative patients are re-screened every 3 months (common Indian unit policy); older results are flagged.</summary>
    public const int RescreeningIntervalDays = 90;

    /// <summary>The shortest clinical reason a doctor may go ahead with an overdue re-screening on.</summary>
    public const int MinimumReasonLength = 10;

    /// <summary>
    /// Whether a practitioner may go ahead with an overdue re-screening: an active practitioner who is the patient's nephrologist
    /// (whatever their kind), or a Consultant. Residents and visiting doctors who are not the patient's nephrologist may not.
    /// </summary>
    public static bool MayOverride(Guid? practitionerId, bool active, bool isConsultant, Guid? nephrologistId) =>
        practitionerId is { } id && active && (isConsultant || nephrologistId == id);

    public static bool IsCompatible(SeroStatus patient, SeroStatus machineDedication) => patient == machineDedication;

    public static Result EnsureCompatible(SeroStatus patient, SeroStatus machineDedication, string machineCode) =>
        IsCompatible(patient, machineDedication)
            ? Result.Success()
            : Error.Rule(
                "dialysis.sero_mismatch",
                $"Machine {machineCode} is dedicated to {Describe(machineDedication)} patients; this patient is {Describe(patient)}. Use a machine of the same sero category.");

    /// <summary>
    /// HBsAg-positive patients must not take part in dialyzer reuse (CDC / ISN guidance): single-use only. So are patients
    /// whose status is not known yet.
    /// </summary>
    public static bool AllowsDialyzerReuse(SeroStatus patient) => patient is not (SeroStatus.HBsAg or SeroStatus.AwaitingSerology);

    public static bool IsRescreeningDue(DateOnly? testedOn, DateOnly today) =>
        testedOn is not { } tested || today.DayNumber - tested.DayNumber > RescreeningIntervalDays;

    /// <summary>Whether the re-screening shown for the patient is due: not for a patient awaiting their first result.</summary>
    public static bool IsRescreeningDue(SeroStatus status, DateOnly? testedOn, DateOnly today) =>
        status != SeroStatus.AwaitingSerology && IsRescreeningDue(testedOn, today);

    /// <summary>
    /// Whether an overdue re-screening stops a session: for a sero-negative patient, whose result is the one that may have
    /// gone stale (a missed seroconversion on a negative machine). A positive patient is on a positive machine whatever the
    /// date, and a patient awaiting serology on a machine of their own, until their result is recorded.
    /// </summary>
    public static bool BlocksSession(SeroStatus status, DateOnly? testedOn, DateOnly today) =>
        status == SeroStatus.Negative && IsRescreeningDue(testedOn, today);

    /// <summary>
    /// Scheduling or starting a session for a sero-negative patient whose re-screening is overdue is refused, unless the
    /// patient's nephrologist or a Consultant goes ahead with a clinical reason of at least
    /// <see cref="MinimumReasonLength"/> characters (for example the sample is drawn and the result pending). Success says
    /// whether the session goes ahead on an overdue re-screening.
    /// </summary>
    public static Result<bool> CheckRescreening(SeroCheck check)
    {
        ArgumentNullException.ThrowIfNull(check);
        if (!BlocksSession(check.Status, check.TestedOn, check.Today))
        {
            return false;
        }

        var tested = check.TestedOn is { } on ? $"last tested on {on:dd MMM yyyy}" : "never tested";
        var reason = check.Override?.Reason?.Trim();
        if (string.IsNullOrEmpty(reason))
        {
            return Error.Rule("dialysis.rescreening_overdue",
                $"This sero-negative patient's re-screening is overdue on {check.Today:dd MMM yyyy} ({tested}; every {RescreeningIntervalDays} days). Send a new sample and record the result, "
                + "or the patient's nephrologist or a Consultant may go ahead with a clinical reason.");
        }

        if (reason.Length < MinimumReasonLength)
        {
            return Error.Field("rescreeningReason", $"Give the clinical reason in at least {MinimumReasonLength} characters (for example: sample drawn, result pending).");
        }

        if (!check.Override!.IsDoctor)
        {
            return Error.Forbidden("dialysis.rescreening_override_doctor",
                "Only the patient's nephrologist or a Consultant, signed in as themselves, may go ahead with an overdue re-screening; a resident or a visiting doctor may not. Ask the nephrologist.");
        }

        return true;
    }

    public static string Describe(SeroStatus status) => status switch
    {
        SeroStatus.Negative => "sero-negative",
        SeroStatus.HBsAg => "HBsAg-positive",
        SeroStatus.HCV => "HCV-positive",
        SeroStatus.AwaitingSerology => "awaiting-serology",
        _ => "HIV-positive",
    };
}

using HyFib.HealthCare360.Modules.Clinical.Services;
using HyFib.HealthCare360.Platform.Documents;

namespace HyFib.HealthCare360.Modules.Clinical.Domain.Emergency;

/// <summary>
/// The police told that a medico-legal patient died in, or absconded from, the emergency department: the police station,
/// when, who informed it, and the station's reference (its GD or DD entry), if it gave one.
/// </summary>
public sealed record ErPoliceIntimation(string PoliceStation, DateTimeOffset IntimatedAt, string InformedBy, string? Reference)
{
    /// <summary>
    /// How far a time a desk sends as "now" may run ahead of the server's clock and still be taken as now; and how far
    /// before the patient's arrival a time typed to the minute may fall (as the MLC register's intimation, <see cref="MlcRecord.Intimate"/>).
    /// </summary>
    private static readonly TimeSpan ClockTolerance = TimeSpan.FromMinutes(5);

    /// <summary>
    /// What the intimation lacks; null when it says enough. The police are told of this patient after they arrived
    /// (<paramref name="arrivedAt"/>) and not in the future: an older time is another case's, or a mistyped date.
    /// </summary>
    public Error? Check(DateTimeOffset now, DateTimeOffset arrivedAt)
    {
        if (string.IsNullOrWhiteSpace(PoliceStation))
        {
            return Error.Field("policeIntimation.policeStation", "Name the police station that was told.");
        }

        if (IntimatedAt > now + ClockTolerance)
        {
            return Error.Field("policeIntimation.intimatedAt", "The police are told before the case is closed, not in the future.");
        }

        if (IntimatedAt < arrivedAt - ClockTolerance)
        {
            return Error.Field("policeIntimation.intimatedAt",
                $"The police are told of this patient after they arrived ({DocumentFormat.DateTime(arrivedAt)}): check the date and time they were told.");
        }

        return string.IsNullOrWhiteSpace(InformedBy)
            ? Error.Field("policeIntimation.informedBy", "Say who informed the police (and the officer who took it, if known).")
            : null;
    }

    /// <summary>The intimation as it is kept: trimmed, and an empty reference left out.</summary>
    public ErPoliceIntimation Cleaned() =>
        new(PoliceStation.Trim(), IntimatedAt, InformedBy.Trim(), string.IsNullOrWhiteSpace(Reference) ? null : Reference.Trim());
}

/// <summary>The patient's death certificate (MCCD) an emergency case closed with: its register entry and number.</summary>
public sealed record ErDeathCertificate(Guid Id, string SerialNumber);

/// <summary>
/// The second person who approved closing an emergency case: the approval request, who decided it, and the version of the
/// case it was asked for (<see cref="Platform.Approvals.ApprovalRequest.SubjectVersion"/>). It closes only the case as it
/// was then (<see cref="EmergencyCase.StaleApproval"/>).
/// </summary>
public sealed record ErApproval(Guid ApprovalId, Guid? ApprovedByUserId, string ApprovedByName, uint? AskedVersion);

/// <summary>
/// What closing an emergency case as died or absconded rests on (wave 3). For a death: the time of death as the doctor
/// declared it, and the patient's death certificate a second doctor confirmed, or that the certificate is pending (a
/// medico-legal death's post-mortem, or the emergency override with the doctor's clinical reason). For a medico-legal case:
/// the police told of it, or the intimation the MLC register already records. And the second person who approved, for the
/// closings one person does not make (<see cref="ErDepartureRules.WaitsForSecondPerson"/>).
/// </summary>
public sealed record ErDeparture(
    DateTimeOffset? DiedAt = null,
    ErDeathCertificate? Certificate = null,
    bool CertificatePendingPostMortem = false,
    string? OverrideReason = null,
    bool MedicoLegal = false,
    ErPoliceIntimation? PoliceIntimation = null,
    bool IntimatedInMlcRegister = false,
    ErApproval? Approval = null);

/// <summary>How closing an emergency case as died goes, from the patient's death certificate.</summary>
public enum ErDeathOutcome
{
    /// <summary>The certificate is settled (confirmed, reported, or the facility asks for no confirmation): closed at once.</summary>
    Certified = 0,

    /// <summary>A medico-legal death whose certificate waits for the post-mortem: a second doctor approves closing it without one.</summary>
    AskPendingPostMortem,

    /// <summary>Any other death without its certificate: the emergency override, with the doctor's clinical reason and a second doctor's approval.</summary>
    AskOverride,
}

/// <summary>
/// When an emergency death closes, mirroring the ward's (Inpatient's <c>ExpiredDischarge</c>): at once only with the
/// patient's death certificate a second doctor confirmed (<see cref="DeathCertificateStanding.Settled"/>). Without a
/// certificate, a medico-legal death whose certificate waits for the post-mortem waits for a second doctor. Without a
/// confirmed one, any other death closes only through the emergency override, with a clinical reason of at least
/// <see cref="ErDepartureRules.MinimumOverrideReason"/> characters and a second doctor's approval. With a certificate, the
/// time of death declared agrees with the certificate's (<see cref="CertificateTimeTolerance"/>): one death, one time.
/// </summary>
public static class ErDeath
{
    /// <summary>
    /// How far the time of death the doctor declares may be from the one on the patient's death certificate: both are typed
    /// to the minute, often by different doctors, but a larger gap is another death's certificate or a mistyped time.
    /// </summary>
    public static readonly TimeSpan CertificateTimeTolerance = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Whether the case may close as died with <paramref name="certificate"/>, the patient's certificate (null when none is
    /// certified), and how; otherwise the reason it waits. With <paramref name="declaredDiedAt"/>, the time of death the
    /// doctor declares, a certificate whose time of death differs by more than <see cref="CertificateTimeTolerance"/> is
    /// refused, naming both times.
    /// </summary>
    public static Result<ErDeathOutcome> Check(
        DeathCertificateStanding? certificate, bool medicoLegal, bool pendingPostMortem, string? overrideReason, DateTimeOffset? declaredDiedAt = null)
    {
        if (certificate is null)
        {
            return WithoutCertificate(medicoLegal, pendingPostMortem, overrideReason);
        }

        // An emergency death is not an admission's: a certificate naming a stay is another episode's.
        if (certificate.AdmissionId is not null)
        {
            return Error.Rule("er.death_certificate_other_stay",
                $"Death certificate {certificate.SerialNumber} names a stay on the ward, not this emergency visit. Correct the certificate, or close the stay it names.");
        }

        if (declaredDiedAt is { } declared && Disagrees(declared, certificate) is { } disagrees)
        {
            return disagrees;
        }

        if (certificate.Settled)
        {
            return ErDeathOutcome.Certified;
        }

        // Certified, not yet confirmed: the case waits for the confirmation, or closes now through the emergency override.
        if (!pendingPostMortem && !string.IsNullOrWhiteSpace(overrideReason))
        {
            return Override(overrideReason);
        }

        return new Error("er.death_certificate_unconfirmed",
            $"Death certificate {certificate.SerialNumber} is not yet confirmed by a second doctor. The case is closed as died once it is"
            + (certificate.ConfirmationWaitingSince is not null ? " (the confirmation is asked for and waiting)" : " (the certifying doctor asks for the confirmation)")
            + "; or now through the emergency override, with your clinical reason and a second doctor's approval.",
            ErrorType.BusinessRule)
        {
            Data = new { certificate = certificate.SerialNumber, waitingSince = certificate.ConfirmationWaitingSince },
        };
    }

    /// <summary>A death without its certificate: the post-mortem path of a medico-legal case, the emergency override, or neither.</summary>
    internal static Result<ErDeathOutcome> WithoutCertificate(bool medicoLegal, bool pendingPostMortem, string? overrideReason)
    {
        if (pendingPostMortem)
        {
            return medicoLegal
                ? ErDeathOutcome.AskPendingPostMortem
                : Error.Rule("er.postmortem_not_mlc",
                    "Only a medico-legal death is closed before its certificate while the post-mortem is pending. Certify the cause of death, or close the case through the emergency override.");
        }

        if (string.IsNullOrWhiteSpace(overrideReason))
        {
            return new Error("er.death_certificate_required",
                "Certify the cause of death (MCCD, Form 4) first: the case is closed as died with the death certificate, once a second doctor confirms it. "
                + "A medico-legal death whose post-mortem is pending is closed with a second doctor's approval; any other death without its certificate only through "
                + "the emergency override, with your clinical reason and a second doctor's approval.",
                ErrorType.BusinessRule);
        }

        return Override(overrideReason);
    }

    /// <summary>
    /// Whether the time of death declared, <paramref name="declared"/>, is more than <see cref="CertificateTimeTolerance"/>
    /// from <paramref name="certificate"/>'s: the refusal names both, for the doctor to correct whichever is wrong. Null
    /// when they agree.
    /// </summary>
    public static Error? Disagrees(DateTimeOffset declared, DeathCertificateStanding certificate) =>
        (declared - certificate.DiedAt).Duration() <= CertificateTimeTolerance
            ? null
            : Error.Field("diedAt",
                $"The time of death declared, {DocumentFormat.DateTime(declared)}, does not agree with the one on death certificate {certificate.SerialNumber}, "
                + $"{DocumentFormat.DateTime(certificate.DiedAt)}: they may differ by {CertificateTimeTolerance.TotalMinutes:0} minutes at most. Correct the time "
                + "declared, or the certificate.");

    /// <summary>The emergency override, with its clinical reason of at least <see cref="ErDepartureRules.MinimumOverrideReason"/> characters.</summary>
    private static Result<ErDeathOutcome> Override(string overrideReason) =>
        overrideReason.Trim().Length < ErDepartureRules.MinimumOverrideReason
            ? Error.Field("overrideReason", $"Give the clinical reason for closing the death without its certificate (at least {ErDepartureRules.MinimumOverrideReason} characters).")
            : ErDeathOutcome.AskOverride;
}

/// <summary>The closings of an emergency case one person does not make, and what a death or an abscondence must say.</summary>
public static class ErDepartureRules
{
    /// <summary>The emergency override's clinical reason: at least this many characters, as a prescription's override.</summary>
    public const int MinimumOverrideReason = 10;

    /// <summary>How far before the arrival a declared time of death may be (a body brought in dead): more is taken as a mistyped date.</summary>
    public static readonly TimeSpan DiedBeforeArrivalAtMost = TimeSpan.FromDays(1);

    /// <summary>How far a time a desk sends as "now" may run ahead of the server's clock and still be taken as now.</summary>
    private static readonly TimeSpan ClockTolerance = TimeSpan.FromMinutes(5);

    /// <summary>
    /// The closings a second person approves (maker-checker, as the ward's): an abscondence, and a death closed without its
    /// certificate (a medico-legal death pending the post-mortem, or the emergency override).
    /// </summary>
    public static bool WaitsForSecondPerson(EmergencyDisposition disposition, ErDeparture? departure) =>
        disposition == EmergencyDisposition.Absconded || (disposition == EmergencyDisposition.Died && departure?.Certificate is null);

    /// <summary>
    /// What a death or an abscondence lacks: a death's declared time and its certificate (or the post-mortem or the override
    /// it closes without one), and a medico-legal case's police intimation. Null when it says enough, or for another disposition.
    /// </summary>
    public static Error? Lacks(EmergencyDisposition disposition, ErDeparture? departure, DateTimeOffset arrivedAt, DateTimeOffset now)
    {
        if (disposition == EmergencyDisposition.Died)
        {
            if (departure is null)
            {
                return ErDeath.WithoutCertificate(false, false, null).Error;
            }

            if (departure.DiedAt is not { } diedAt)
            {
                return Error.Field("diedAt", "Enter the time of death as declared.");
            }

            if (diedAt > now + ClockTolerance)
            {
                return Error.Field("diedAt", "The time of death cannot be in the future.");
            }

            if (arrivedAt - diedAt > DiedBeforeArrivalAtMost)
            {
                return Error.Field("diedAt", "The time of death is more than a day before the patient arrived: check the date.");
            }

            if (departure.Certificate is null
                && ErDeath.WithoutCertificate(departure.MedicoLegal, departure.CertificatePendingPostMortem, departure.OverrideReason) is { IsFailure: true } without)
            {
                return without.Error;
            }
        }

        if (disposition is not (EmergencyDisposition.Died or EmergencyDisposition.Absconded) || departure is not { MedicoLegal: true })
        {
            return null;
        }

        // The intimation recorded with the closing says enough, whatever the register holds; without one, the register's stands.
        if (departure.PoliceIntimation is { } police)
        {
            return police.Check(now, arrivedAt);
        }

        return departure.IntimatedInMlcRegister
            ? null
            : Error.Rule("er.police_intimation_required",
                disposition == EmergencyDisposition.Died
                    ? "This is a medico-legal case: tell the police of the death, and record the station, when, who informed it and the reference (GD or DD entry), before the case is closed."
                    : "This is a medico-legal case: tell the police the patient has gone, and record the station, when, who informed it and the reference (GD or DD entry), before the case is closed.");
    }
}

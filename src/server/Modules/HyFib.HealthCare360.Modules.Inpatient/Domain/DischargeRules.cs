using HyFib.HealthCare360.Modules.Clinical.Services;

namespace HyFib.HealthCare360.Modules.Inpatient.Domain;

/// <summary>
/// Policy for how each discharge type is processed. Death and abscondence are recorded immediately: a body must not be
/// held for unpaid bills and an absconded patient cannot wait for billing, so neither needs billing clearance nor the
/// initiate step. Families of deceased or absconded patients are not sent the routine "discharged, get well soon" SMS.
/// </summary>
public static class DischargeRules
{
    public static AdmissionStatus StatusFor(DischargeType type) => type switch
    {
        DischargeType.Lama => AdmissionStatus.Lama,
        DischargeType.Dama => AdmissionStatus.Dama,
        DischargeType.Absconded => AdmissionStatus.Absconded,
        DischargeType.Expired => AdmissionStatus.Expired,
        _ => AdmissionStatus.Discharged,
    };

    public static bool RequiresBillingClearance(DischargeType type) => type is not (DischargeType.Expired or DischargeType.Absconded);

    public static bool RequiresInitiation(DischargeType type) => RequiresBillingClearance(type);

    /// <summary>A discharge the doctor planned: home, or referred to another hospital (not a death, against advice or absconded).</summary>
    public static bool IsPlanned(DischargeType type) => type is DischargeType.Normal or DischargeType.Referred;

    public static bool NotifiesPatient(DischargeType type) => RequiresBillingClearance(type);

    /// <summary>LAMA, DAMA and abscondence are medico-legal events: the record must say who was informed and what was signed.</summary>
    public static bool RequiresNotes(DischargeType type) => type is DischargeType.Lama or DischargeType.Dama or DischargeType.Absconded;

    /// <summary>
    /// LAMA and DAMA go with who signed the form (or that nobody would), the doctor who explained the risks and a witness
    /// (maker-checker, slice 8).
    /// </summary>
    public static bool IsAgainstAdvice(DischargeType type) => type is DischargeType.Lama or DischargeType.Dama;

    /// <summary>
    /// The stays one person does not close (maker-checker, slice 8): an absconded patient, and a death closed without its
    /// certificate (a medico-legal case whose certificate waits for the post-mortem). A second person approves.
    /// </summary>
    public static bool WaitsForSecondPerson(DischargeType type, bool certificatePendingPostMortem) =>
        type == DischargeType.Absconded || (type == DischargeType.Expired && certificatePendingPostMortem);
}

/// <summary>
/// Whether a discharge goes while the stay's holds stand (<see cref="IDischargeHoldSource"/>). A hold that holds every
/// ending (the theatre, a transfusion) holds this one; one that holds only a planned discharge holds only a planned one.
/// An absolute hold refuses the discharge whatever is said. A clinical hold a doctor may go over (an early-warning
/// escalation nobody answered, tests drawn and not resulted) refuses it too, unless a doctor gives the clinical reason for
/// going anyway (at least <see cref="MinimumOverrideReason"/> characters); the discharge then goes over those holds, which
/// the ward audits at Critical.
/// </summary>
public static class DischargeHolds
{
    public const int MinimumOverrideReason = 10;

    /// <summary>A discharge over a clinical hold asked for by someone who is not a doctor.</summary>
    public const string DoctorOnlyCode = "discharge.override_doctor_only";

    /// <summary>
    /// The holds a discharge of <paramref name="type"/> goes over (none when nothing holds it), or why it does not go.
    /// <paramref name="byDoctor"/>: the one discharging is a doctor (a practitioner who signs encounters).
    /// <paramref name="acknowledgedHolds"/>: the keys of the clinical holds the doctor saw when giving the reason
    /// (<see cref="DischargeHold.Key"/>: what exactly each named, its escalations or its tests); a hold that applies now and
    /// is not among them is refused again with every hold, so the screen shows it and the doctor gives a reason for it. One
    /// that opened since the doctor last looked, of a new kind or naming an escalation or a test that came since, is not
    /// gone over on a reason written for another.
    /// </summary>
    public static Result<IReadOnlyList<DischargeHold>> Decide(
        DischargeType type, IReadOnlyList<DischargeHold> holds, string? overrideReason, bool byDoctor, IReadOnlyCollection<string>? acknowledgedHolds)
    {
        var planned = DischargeRules.IsPlanned(type);
        var applying = holds.Where(h => planned || !h.PlannedDischargeOnly).ToList();
        if (applying.Count == 0)
        {
            return Result<IReadOnlyList<DischargeHold>>.Ok([]);
        }

        var words = string.Join(" ", applying.Select(h => h.Message));
        var refused = new DischargeHoldsRefused(applying);
        if (applying.FirstOrDefault(h => !h.Overridable) is { } absolute)
        {
            return new Error(absolute.Code, words, ErrorType.BusinessRule) { Data = refused };
        }

        if ((overrideReason?.Trim().Length ?? 0) < MinimumOverrideReason)
        {
            return new Error(applying[0].Code,
                $"{words} A doctor may discharge the patient anyway, giving the clinical reason (at least {MinimumOverrideReason} characters; for results still to come, how they will be followed up and by whom).",
                ErrorType.BusinessRule)
            {
                Data = refused,
            };
        }

        var unseen = applying.Where(h => acknowledgedHolds?.Contains(h.Key, StringComparer.Ordinal) != true).ToList();
        if (unseen.Count > 0)
        {
            return new Error(unseen[0].Code,
                $"{words} {(unseen.Count == 1 ? "This hold was" : "These holds were")} not on the screen when the reason was given: "
                + $"{string.Join(" ", unseen.Select(h => h.Message))} Review {(unseen.Count == 1 ? "it" : "them")} and give the clinical reason again.",
                ErrorType.BusinessRule)
            {
                Data = refused,
            };
        }

        if (!byDoctor)
        {
            return new Error(DoctorOnlyCode, $"{words} Only a doctor discharges a patient over these holds, with the clinical reason: ask the patient's doctor.",
                ErrorType.BusinessRule)
            {
                Data = refused,
            };
        }

        return Result<IReadOnlyList<DischargeHold>>.Ok(applying);
    }
}

/// <summary>
/// What a refused discharge carries for the screen (the problem's <c>data</c>): every hold that applies, each saying
/// whether a doctor may go over it with the clinical reason (<see cref="DischargeHold.Overridable"/>).
/// </summary>
public sealed record DischargeHoldsRefused(IReadOnlyList<DischargeHold> Holds);

/// <summary>What closing a stay as expired needs, from the patient's death certificate (maker-checker, slice 8).</summary>
public enum ExpiredDischargeOutcome
{
    /// <summary>The certificate is confirmed (or reported, or the facility does not ask for confirmation): closed at once.</summary>
    Certified = 0,

    /// <summary>A medico-legal death whose certificate waits for the post-mortem: a second doctor approves closing it without one.</summary>
    AskPendingPostMortem,
}

public static class ExpiredDischarge
{
    /// <summary>
    /// Whether the stay may be closed as expired with <paramref name="certificate"/>, the patient's certificate (null when
    /// none is certified): the certificate is this stay's (or names none) and a second doctor confirmed it. Without one,
    /// only a medico-legal stay whose certificate waits for the post-mortem goes on, and then only with a second doctor's
    /// approval. Otherwise the reason it waits.
    /// </summary>
    public static Result<ExpiredDischargeOutcome> Check(DeathCertificateStanding? certificate, Guid admissionId, bool medicoLegal, bool pendingPostMortem)
    {
        if (certificate is null)
        {
            if (!pendingPostMortem)
            {
                return new Error("discharge.death_certificate_required",
                    "Certify the cause of death (MCCD, Form 4) first: the stay is closed as expired with the death certificate, once a second doctor confirms it.",
                    ErrorType.BusinessRule);
            }

            return medicoLegal
                ? ExpiredDischargeOutcome.AskPendingPostMortem
                : Error.Rule("discharge.postmortem_not_mlc",
                    "Only a medico-legal death is closed before its certificate, while the post-mortem is pending. Certify the cause of death first.");
        }

        if (certificate.AdmissionId is { } stay && stay != admissionId)
        {
            return Error.Rule("discharge.death_certificate_other_stay",
                $"Death certificate {certificate.SerialNumber} names another stay. Correct the certificate, or close the stay it names.");
        }

        if (!certificate.Settled)
        {
            return new Error("discharge.death_certificate_unconfirmed",
                $"Death certificate {certificate.SerialNumber} is not yet confirmed by a second doctor. The stay is closed as expired once it is"
                + (certificate.ConfirmationWaitingSince is not null ? " (the confirmation is asked for and waiting)." : "; the certifying doctor asks for the confirmation."),
                ErrorType.BusinessRule)
            {
                Data = new { certificate = certificate.SerialNumber, waitingSince = certificate.ConfirmationWaitingSince },
            };
        }

        return ExpiredDischargeOutcome.Certified;
    }
}

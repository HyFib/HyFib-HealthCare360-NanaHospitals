namespace HyFib.HealthCare360.Modules.Billing.Domain;

public enum AdvanceMessageStatus
{
    /// <summary>Waits for someone to check the advance.</summary>
    Waiting = 0,

    /// <summary>Checked, and sent to the patient on WhatsApp.</summary>
    Sent,

    /// <summary>Held back, with the reason. It can still be sent once that is settled.</summary>
    Held,
}

/// <summary>
/// The WhatsApp receipt of an in-patient advance, waiting to be checked before it goes to the patient. The hospital asked
/// for it (Nana Hospitals, 22 Dec 2026): the advances taken are looked through once an hour, and their receipts go on
/// WhatsApp only when approved. One per receipt. Whoever took the money does not check their own advance.
/// </summary>
public sealed class AdvanceMessage : AuditableEntity, IFacilityScoped
{
    public const int ReasonMaxLength = 300;

    public const string OwnAdvanceCode = "billing.advance_message_own";

    public Guid FacilityId { get; set; }
    public Guid ReceiptId { get; set; }

    /// <summary>Who took the advance; none for one paid online.</summary>
    public Guid? TakenBy { get; set; }

    public AdvanceMessageStatus Status { get; set; }

    /// <summary>Why it was held back; kept when it is sent afterwards.</summary>
    public string? HeldReason { get; set; }

    public DateTimeOffset? DecidedAt { get; set; }
    public Guid? DecidedBy { get; set; }
    public string? DecidedByName { get; set; }

    public static AdvanceMessage For(Receipt receipt) =>
        new() { FacilityId = receipt.FacilityId, ReceiptId = receipt.Id, TakenBy = receipt.ReceivedBy };

    public Result Send(Guid? by, string? byName, DateTimeOffset at) => Decide(AdvanceMessageStatus.Sent, by, byName, at);

    public Result Hold(string reason, Guid? by, string? byName, DateTimeOffset at)
    {
        var decided = Decide(AdvanceMessageStatus.Held, by, byName, at);
        if (decided.IsSuccess)
        {
            HeldReason = reason.Trim();
        }

        return decided;
    }

    private Result Decide(AdvanceMessageStatus status, Guid? by, string? byName, DateTimeOffset at)
    {
        if (Status == AdvanceMessageStatus.Sent)
        {
            return Error.Rule("billing.advance_message_sent", "This receipt was already sent on WhatsApp.");
        }

        if (TakenBy is not null && TakenBy == by)
        {
            return Error.Rule(OwnAdvanceCode, "You took this advance, so someone else checks it.");
        }

        (Status, DecidedBy, DecidedByName, DecidedAt) = (status, by, byName, at);
        return Result.Success();
    }
}

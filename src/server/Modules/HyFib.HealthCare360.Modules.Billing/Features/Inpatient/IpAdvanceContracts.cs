using FluentValidation;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Services;

namespace HyFib.HealthCare360.Modules.Billing.Features.Inpatient;

/// <summary>One advance on the IP advance list: its receipt, and the patient and stay it was taken for.</summary>
/// <param name="ReceivedByName">Who took the advance, at <paramref name="Counter"/>.</param>
/// <param name="Age">The patient's age on the day the advance was taken.</param>
/// <param name="Doctor">The stay's consultant.</param>
/// <param name="Ward">The ward the patient is in, or was in last.</param>
/// <param name="ReversedAmount">What a reversal took back of <paramref name="Amount"/> as money not received (a cheque returned).</param>
/// <param name="Message">How the advance's WhatsApp receipt stands; none when it was not to go there.</param>
public sealed record IpAdvanceListItem(
    Guid Id,
    string ReceiptNumber,
    DateTimeOffset ReceivedAt,
    string? ReceivedByName,
    string? Counter,
    Guid PatientId,
    string? Uhid,
    string? PatientName,
    string? Age,
    Gender? Gender,
    Guid IpAccountId,
    string AdmissionNumber,
    string? Doctor,
    string? Ward,
    string Modes,
    decimal Amount,
    decimal ReversedAmount,
    AdvanceMessageStatus? Message = null);

/// <summary>A page of the IP advance list, with the totals of every advance that matches, not only the page's.</summary>
/// <param name="TotalAmount">What was taken, before reversals.</param>
/// <param name="TotalReversed">What reversals took back of it.</param>
public sealed record IpAdvanceList(
    IReadOnlyList<IpAdvanceListItem> Items, int Page, int PageSize, long TotalCount, decimal TotalAmount, decimal TotalReversed);

/// <summary>One advance receipt for WhatsApp.</summary>
/// <param name="Phone">The number it goes to, all but the last four digits masked.</param>
/// <param name="TakenByMe">The reader took this advance, so someone else checks it.</param>
public sealed record IpAdvanceMessageItem(
    IpAdvanceListItem Advance, string? Phone, bool TakenByMe, string? HeldReason, DateTimeOffset? DecidedAt, string? DecidedByName);

/// <param name="InUse">Whether the hospital's WhatsApp receipt is switched on; while it is off, nothing new waits here.</param>
/// <param name="EveryMinutes">How often the people who check are told that receipts wait.</param>
/// <param name="IntervalVersion">The facility's saved interval as it was read; none before it was first saved.</param>
public sealed record IpAdvanceMessageList(
    IReadOnlyList<IpAdvanceMessageItem> Items, int Page, int PageSize, long TotalCount, bool InUse, int EveryMinutes, uint? IntervalVersion);

public sealed record SendAdvanceMessagesRequest(IReadOnlyList<Guid> ReceiptIds);

public sealed record AdvanceMessagesSent(int Sent, IReadOnlyList<AdvanceMessageNotSent> NotSent);

public sealed record HoldAdvanceMessageRequest(string Reason);

public sealed record AdvanceMessageIntervalRequest(int EveryMinutes, uint? Version);

public sealed class SendAdvanceMessagesRequestValidator : AbstractValidator<SendAdvanceMessagesRequest>
{
    public SendAdvanceMessagesRequestValidator()
    {
        RuleFor(x => x.ReceiptIds).NotEmpty().WithMessage("Choose the receipts to send.");
        RuleFor(x => x.ReceiptIds).Must(ids => ids is null || ids.Count <= 200).WithMessage("Send at most 200 at a time.");
    }
}

public sealed class HoldAdvanceMessageRequestValidator : AbstractValidator<HoldAdvanceMessageRequest>
{
    public HoldAdvanceMessageRequestValidator() =>
        RuleFor(x => x.Reason).NotEmpty().WithMessage("Say why it is held back.").MaximumLength(AdvanceMessage.ReasonMaxLength);
}

public sealed class AdvanceMessageIntervalRequestValidator : AbstractValidator<AdvanceMessageIntervalRequest>
{
    public AdvanceMessageIntervalRequestValidator() =>
        RuleFor(x => x.EveryMinutes).Must(AdvanceMessageService.EveryMinutesChoices.Contains).WithMessage("Choose 30 minutes, 1, 2 or 4 hours.");
}

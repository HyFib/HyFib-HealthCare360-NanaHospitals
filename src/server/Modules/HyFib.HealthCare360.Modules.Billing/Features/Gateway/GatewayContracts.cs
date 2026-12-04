using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Platform.Integrations;

namespace HyFib.HealthCare360.Modules.Billing.Features.Gateway;

/// <summary>Push an amount to a card/UPI terminal for a bill (payment) or an IP account (advance).</summary>
public sealed record StartPosSaleRequest(Guid? BillId, Guid? IpAccountId, decimal Amount, string TerminalId, PaymentMode Mode);

public sealed record PosSaleDto(
    Guid Id,
    string Provider,
    string TerminalId,
    string TransactionId,
    decimal Amount,
    PaymentMode Mode,
    PosTransactionStatus Status,
    string? ApprovalCode,
    string? CardLast4,
    string? Rrn,
    string? Message,
    Guid? ReceiptId,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt,
    DateTimeOffset? RetryAfter = null);

/// <summary>
/// The cashier's note when cancelling a terminal sale. For a sale whose answer was lost it is required: the cashier
/// confirms that the terminal shows no sale, and says what they checked.
/// </summary>
public sealed record CancelPosSaleRequest(string? Note);

/// <summary>
/// A note, when the cancel has one, is no longer than the screen lets the cashier type. Whether the sale needs one is
/// the sale's own rule (<see cref="Services.PosService"/>).
/// </summary>
public sealed class CancelPosSaleRequestValidator : AbstractValidator<CancelPosSaleRequest>
{
    public CancelPosSaleRequestValidator() => RuleFor(x => x.Note).SafeText(200);
}

/// <summary>
/// A sale HC360 cannot follow, recorded from the terminal's slip: the slip's reference (RRN or transaction number) and,
/// when the slip shows them, the approval code and the card's last four digits.
/// </summary>
public sealed record RecordPosSaleFromSlipRequest(string SlipReference, string? ApprovalCode, string? CardLast4);

public sealed class RecordPosSaleFromSlipRequestValidator : AbstractValidator<RecordPosSaleFromSlipRequest>
{
    public RecordPosSaleFromSlipRequestValidator()
    {
        RuleFor(x => x.SlipReference).NotEmpty().WithMessage("Enter the reference printed on the slip (RRN or transaction number).")
            .MinimumLength(4).WithMessage("Enter the reference printed on the slip (RRN or transaction number).")
            .SafeText(40);
        RuleFor(x => x.ApprovalCode).SafeText(20);
        RuleFor(x => x.CardLast4).Matches("^[0-9]{4}$").When(x => !string.IsNullOrEmpty(x.CardLast4)).WithMessage("The card's last four digits.");
    }
}

/// <summary>Payment link for a bill (defaults to its balance) or an advance for an admission (amount required).</summary>
public sealed record CreatePaymentLinkRequest(Guid? BillId, Guid? IpAccountId, decimal? Amount, bool SendSms = true, bool SendWhatsApp = false);

/// <param name="PaidAt">When the gateway took the payment (the receipt's time).</param>
/// <param name="LastError">Why it failed, expired or was cancelled, or why its paid receipt could not be recorded yet.</param>
/// <param name="PaymentId">The gateway's payment id once someone paid.</param>
public sealed record GatewayOrderDto(
    Guid Id,
    string Provider,
    GatewayOrderKind Kind,
    string OrderId,
    decimal Amount,
    string Currency,
    GatewayOrderStatus Status,
    string? LinkUrl,
    string? CheckoutKey,
    Guid? BillId,
    Guid? IpAccountId,
    Guid? ReceiptId,
    PaymentChannel Channel,
    DateTimeOffset CreatedAt,
    DateTimeOffset? PaidAt,
    string? LastError = null,
    string? PaymentId = null);

public sealed record WebhookAck(bool Processed);

public sealed class StartPosSaleRequestValidator : AbstractValidator<StartPosSaleRequest>
{
    public StartPosSaleRequestValidator()
    {
        RuleFor(x => x).Must(x => (x.BillId is null) != (x.IpAccountId is null)).WithName("billId").WithMessage("Choose a bill or an IP account.");
        RuleFor(x => x.Amount).Amount();
        RuleFor(x => x.TerminalId).TerminalId();
        RuleFor(x => x.Mode).Must(mode => mode is PaymentMode.Card or PaymentMode.Upi).WithMessage("Terminal sales are card or UPI payments.");
    }
}

public sealed class CreatePaymentLinkRequestValidator : AbstractValidator<CreatePaymentLinkRequest>
{
    public CreatePaymentLinkRequestValidator()
    {
        RuleFor(x => x).Must(x => (x.BillId is null) != (x.IpAccountId is null)).WithName("billId").WithMessage("Choose a bill or an IP account.");
        RuleFor(x => x.Amount).OptionalAmount();
        RuleFor(x => x.Amount).NotNull().When(x => x.IpAccountId is not null).WithMessage("Enter the advance amount to request.");
    }
}

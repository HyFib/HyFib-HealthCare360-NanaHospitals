using FluentValidation;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.Platform.Security;

/// <summary>
/// An Aadhaar number as HC360 keeps it, wherever one is given (a patient, an in-patient's attendant, an attendant's pass, a
/// person at a medical camp): the number itself encrypted, its last four digits to show, and a blind index to find it by.
/// </summary>
/// <param name="Cipher">The twelve digits, encrypted (<see cref="IFieldProtector.Protect"/>): a column marked <c>IsProtectedValue</c>.</param>
/// <param name="Last4">What the screens show, as XXXX XXXX 1234.</param>
/// <param name="Index">
/// On the original key for good (<see cref="IFieldProtector.FixedBlindIndex"/>): the numbers linked before HC360 kept them in
/// full have only this, and it cannot be computed again, so every number is looked for the same way.
/// </param>
public sealed record KeptAadhaar(string Cipher, string Last4, string Index);

/// <summary>The desk's tick that the person agreed to give the number: when, and which member of staff ticked it.</summary>
public sealed record AadhaarConsent(DateTimeOffset At, Guid? By);

/// <summary>How an Aadhaar number is kept, looked for and shown (SECURITY.md, "Aadhaar numbers").</summary>
public static class AadhaarCustody
{
    /// <summary>The refusal of a number that is not an Aadhaar number.</summary>
    public const string InvalidMessage = "Enter a valid 12-digit Aadhaar number.";

    /// <summary>
    /// The refusal of a number entered without the tick beside it. HC360 has no consent wording of its own: what the person is
    /// told, and how, is the hospital's to settle (SECURITY.md, "Aadhaar numbers").
    /// </summary>
    public const string ConsentMessage = "Tick \"The person agreed\" to keep the Aadhaar number.";

    /// <summary>The twelve digits of an Aadhaar number as typed (spaces and dashes dropped); null for anything else.</summary>
    public static string? Digits(string? typed) =>
        AadhaarNumber.Normalize(typed) is { } digits && AadhaarNumber.IsAadhaar(digits) ? digits : null;

    /// <summary>The number as it is kept. <paramref name="digits"/> comes from <see cref="Digits"/>.</summary>
    public static KeptAadhaar KeepAadhaar(this IFieldProtector protector, string digits)
    {
        ArgumentNullException.ThrowIfNull(protector);
        if (!AadhaarNumber.IsAadhaar(digits))
        {
            throw new ArgumentException("Not an Aadhaar number.", nameof(digits));
        }

        return new KeptAadhaar(protector.Protect(digits), AadhaarNumber.Last4(digits), protector.FixedBlindIndex(digits));
    }

    /// <summary>The blind index to look for the number <paramref name="typed"/> by; null when it is not an Aadhaar number.</summary>
    public static string? AadhaarIndexOf(this IFieldProtector protector, string? typed)
    {
        ArgumentNullException.ThrowIfNull(protector);
        return Digits(typed) is { } digits ? protector.FixedBlindIndex(digits) : null;
    }

    /// <summary>XXXX XXXX 1234.</summary>
    public static string Masked(string last4) => $"XXXX XXXX {last4}";

    /// <summary>
    /// A search term as the audit trail keeps it: who searched for what is recorded, but a full Aadhaar number typed in a search
    /// box is recorded masked. Twelve digits that are no Aadhaar number (one mistyped) are masked too, unless they are a mobile
    /// number written with its 91.
    /// </summary>
    public static string? AuditedTerm(string? term)
    {
        if (term is null || term.Any(c => !char.IsAsciiDigit(c) && c is not ' ' and not '-'))
        {
            return term;
        }

        var digits = new string([.. term.Where(char.IsAsciiDigit)]);
        var mobile = digits.StartsWith("91", StringComparison.Ordinal) && digits.Length == 12 && digits[2] >= '6';
        return digits.Length == 12 && digits[0] >= '2' && (AadhaarNumber.IsAadhaar(digits) || !mobile) ? Masked(digits[^4..]) : term;
    }

    /// <summary>A valid Aadhaar number, or nothing.</summary>
    public static IRuleBuilderOptions<T, string?> AadhaarOrNothing<T>(this IRuleBuilder<T, string?> rule) =>
        rule.Must(value => string.IsNullOrWhiteSpace(value) || Digits(value) is not null).WithMessage(InvalidMessage);
}

/// <summary>Whose Aadhaar number is opened, for the audit trail.</summary>
/// <param name="Whose">In words, without a name: "patient NH-000123", "the attendant of admission IP-000045".</param>
public sealed record AadhaarHolder(string Whose, string EntityType, Guid EntityId, Guid? PatientId);

/// <summary>Asks to see an Aadhaar number in full.</summary>
/// <param name="Reason">Why, at least ten characters; kept in the audit trail.</param>
public sealed record OpenAadhaarRequest(string Reason);

/// <summary>An Aadhaar number in full, in groups of four. Never stored with the answer, logged or printed.</summary>
public sealed record OpenedAadhaar(string Number);

public sealed class OpenAadhaarRequestValidator : AbstractValidator<OpenAadhaarRequest>
{
    public OpenAadhaarRequestValidator() =>
        RuleFor(x => x.Reason).NotEmpty().MinimumLength(10).MaximumLength(300).WithMessage("Say why you need the full number (at least 10 characters).")
            .Must(reason => reason is null || !reason.Any(char.IsControl)).WithMessage("Contains characters that are not allowed.");
}

/// <summary>
/// Opens an Aadhaar number in full, for those who hold <see cref="PlatformPermissions.AadhaarOpen"/>. Each opening is in the
/// audit trail, with who, whose and why, before the number is given: if it cannot be recorded, the number is not shown.
/// </summary>
public sealed class AadhaarOpening(IFieldProtector protector, IAuditLogger audit)
{
    /// <summary>The audit action of each opening.</summary>
    public const string Action = "aadhaar.opened";

    /// <summary>The code of the refusal when only the last four digits are on record.</summary>
    public const string NotKeptCode = "aadhaar.not_kept";

    public async Task<Result<OpenedAadhaar>> OpenAsync(string? cipher, AadhaarHolder holder, string reason, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(holder);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        if (cipher is null)
        {
            return Error.Rule(NotKeptCode,
                "The full Aadhaar number is not on this record. If only its last four digits show, it was linked before HC360 kept the number: enter it again to add it.");
        }

        await audit.WriteAsync(new AuditEntry(AuditCategories.PhiAccess, Action, $"Opened the full Aadhaar number of {holder.Whose}: {SensitiveText.Redact(reason.Trim())}")
        {
            EntityType = holder.EntityType,
            EntityId = holder.EntityId.ToString(),
            PatientId = holder.PatientId,
            Severity = AuditSeverity.Warning,
        }, ct);
        var digits = protector.Unprotect(cipher)!;
        return new OpenedAadhaar($"{digits[..4]} {digits[4..8]} {digits[8..]}");
    }
}

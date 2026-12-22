
namespace HyFib.HealthCare360.Modules.Billing.Features.Inpatient;

/// <summary>One advance on the IP advance list: its receipt, and the patient and stay it was taken for.</summary>
/// <param name="ReceivedByName">Who took the advance, at <paramref name="Counter"/>.</param>
/// <param name="Age">The patient's age on the day the advance was taken.</param>
/// <param name="Doctor">The stay's consultant.</param>
/// <param name="Ward">The ward the patient is in, or was in last.</param>
/// <param name="ReversedAmount">What a reversal took back of <paramref name="Amount"/> as money not received (a cheque returned).</param>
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
    decimal ReversedAmount);

/// <summary>A page of the IP advance list, with the totals of every advance that matches, not only the page's.</summary>
/// <param name="TotalAmount">What was taken, before reversals.</param>
/// <param name="TotalReversed">What reversals took back of it.</param>
public sealed record IpAdvanceList(
    IReadOnlyList<IpAdvanceListItem> Items, int Page, int PageSize, long TotalCount, decimal TotalAmount, decimal TotalReversed);

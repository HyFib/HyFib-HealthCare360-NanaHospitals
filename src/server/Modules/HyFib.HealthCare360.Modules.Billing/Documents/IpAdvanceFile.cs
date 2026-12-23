using System.Globalization;
using System.Text;
using HyFib.HealthCare360.Modules.Billing.Features.Inpatient;
using HyFib.HealthCare360.Modules.Billing.Services;

namespace HyFib.HealthCare360.Modules.Billing.Documents;

/// <summary>
/// The IP advance list as a CSV file (RFC 4180) that opens in Excel, ending with the total. A cell a spreadsheet would read
/// as a formula is written as text, and the byte order mark lets Excel read Indian names.
/// </summary>
internal static class IpAdvanceFile
{
    private static readonly string[] Headings =
    [
        "No.", "Advance no.", "Date", "Received by", "Counter", "UHID", "IP no.", "Patient", "Age", "Sex", "Doctor", "Ward", "Mode", "Amount", "Not received",
    ];

    public static byte[] Build(IReadOnlyList<IpAdvanceListItem> advances)
    {
        var text = new StringBuilder();
        Append(text, Headings);
        var number = 0;
        foreach (var a in advances)
        {
            Append(text,
            [
                (++number).ToString(CultureInfo.InvariantCulture), a.ReceiptNumber,
                BillingTime.ToLocal(a.ReceivedAt).ToString("dd-MM-yyyy HH:mm", CultureInfo.InvariantCulture),
                a.ReceivedByName, a.Counter, a.Uhid, a.AdmissionNumber, a.PatientName, a.Age, a.Gender?.ToString(), a.Doctor, a.Ward, a.Modes,
                Amount(a.Amount), a.ReversedAmount == 0 ? null : Amount(a.ReversedAmount),
            ]);
        }

        Append(text,
        [
            "Total", null, null, null, null, null, null, null, null, null, null, null, null,
            Amount(advances.Sum(a => a.Amount)), advances.Sum(a => a.ReversedAmount) is var back && back == 0 ? null : Amount(back),
        ]);
        return [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(text.ToString())];
    }

    private static string Amount(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);

    private static void Append(StringBuilder text, IEnumerable<string?> cells) => text.AppendJoin(',', cells.Select(Cell)).Append("\r\n");

    private static string Cell(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        if (value[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
        {
            value = "'" + value;
        }

        return value.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\"" : value;
    }
}

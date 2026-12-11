namespace HyFib.HealthCare360.Modules.Billing.Domain;

/// <summary>Why a provisional bill is sent to the stay's insurer or TPA.</summary>
public enum ProvisionalBillPurpose
{
    /// <summary>To ask for more than was approved so far, as the charges approach it.</summary>
    Enhancement = 0,

    /// <summary>For the final authorisation, with the signed discharge summary, before the patient leaves.</summary>
    FinalAuthorisation,

    /// <summary>In reply to the insurer's query about the charges.</summary>
    QueryReply,
}

/// <summary>
/// A provisional bill sent to a stay's payer: the stay's charges at a stated time (<see cref="AsAt"/>), computed exactly as the
/// final bill would be then, with the payer's approvals so far. It is not a bill: it has no GST invoice number, is not in the
/// issued-document register, and changes neither the running bill nor the final bill. Each one sent is numbered
/// <c>{IP number}/PB/{n}</c> in its stay and keeps the PDF sent (<see cref="FileId"/>, with its SHA-256), which also goes into
/// the pre-auth's documents, so it can be shown later what the insurer saw at each step. Totals as on the print:
/// <see cref="NetCharges"/> (A), <see cref="NonPayable"/> (B), <see cref="Presented"/> (C = A − B), <see cref="ApprovedSoFar"/>
/// (D) and <see cref="FurtherRequested"/> (E = C − D, never below nothing).
/// </summary>
public sealed class ProvisionalBill : AuditableEntity, IFacilityScoped
{
    public Guid FacilityId { get; set; }
    public Guid IpAccountId { get; set; }
    public Guid AdmissionId { get; set; }
    public Guid PayerId { get; set; }
    public Guid? PreAuthorizationId { get; set; }

    /// <summary>The n of <c>{IP number}/PB/{n}</c>: 1 for the stay's first provisional bill.</summary>
    public int Sequence { get; set; }

    public string Number { get; set; } = string.Empty;
    public ProvisionalBillPurpose Purpose { get; set; }

    /// <summary>The time the charges are stated at.</summary>
    public DateTimeOffset AsAt { get; set; }

    public decimal NetCharges { get; set; }
    public decimal NonPayable { get; set; }
    public decimal Presented { get; set; }
    public decimal ApprovedSoFar { get; set; }
    public decimal FurtherRequested { get; set; }

    /// <summary>The PDF sent, as kept in the file store.</summary>
    public Guid FileId { get; set; }

    public string FileName { get; set; } = string.Empty;
    public string Sha256 { get; set; } = string.Empty;

    /// <summary>"HSPIP26000123/PB/2": the stay's IP number, then the provisional bill's place in the stay.</summary>
    public static string NumberFor(string admissionNumber, int sequence) => $"{admissionNumber}/PB/{sequence}";
}

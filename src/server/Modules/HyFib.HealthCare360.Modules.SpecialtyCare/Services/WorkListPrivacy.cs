using HyFib.HealthCare360.Modules.Patients.Services;

namespace HyFib.HealthCare360.Modules.SpecialtyCare.Services;

/// <summary>
/// What the theatre's, the blood bank's, the dialysis unit's and the physiotherapists' work lists show of a patient whose
/// clinical record the user may not open (<see cref="PatientAccessGuard.WithheldChartsAsync"/>), as the bed board, the ward
/// round and the doctor's worklist show it (SECURITY.md, restricted records):
/// <list type="bullet">
/// <item>a restricted (VIP) record appears as "Restricted patient";</item>
/// <item>a record in a sensitive category the user does not hold (HIV, mental health, MTP, sexual violence) keeps its name.</item>
/// </list>
/// Either way the row's clinical text (the operation, the reason for a referral, what a transfusion reaction was) is left
/// out, as the chart would refuse to show it. The UHID, the times, the theatre, machine or shift and the state of the work
/// stay, so the work is still seen to. Nothing says why: the user is not told the categories.
/// </summary>
internal static class WorkListPrivacy
{
    public const string RestrictedName = "Restricted patient";
    public const string RestrictedText = "Restricted record";
    public const string ConfidentialText = "Confidential record";

    /// <summary>The name a work list shows: "Restricted patient" for a restricted record the user may not open, the name otherwise.</summary>
    public static string Name(string fullName, ChartWithholding? withheld) => withheld == ChartWithholding.Restricted ? RestrictedName : fullName;

    /// <summary>What a work list shows in place of the clinical text of a record the user may not open.</summary>
    public static string Text(ChartWithholding withheld) => withheld == ChartWithholding.Restricted ? RestrictedText : ConfidentialText;

    /// <summary>Why the patient's chart is closed to the user, or null when it is open to them.</summary>
    public static ChartWithholding? Of(IReadOnlyDictionary<Guid, ChartWithholding> withheld, Guid patientId) =>
        withheld.TryGetValue(patientId, out var why) ? why : null;
}

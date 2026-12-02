using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Modules.VirtualCare.Features.Rpm;
using HyFib.HealthCare360.Modules.VirtualCare.Features.Telehealth;

namespace HyFib.HealthCare360.Modules.VirtualCare.Services;

/// <summary>
/// What the video consultation list, the remote monitoring worklist and the alert queue show of a patient whose chart the
/// user may not open (<see cref="PatientAccessGuard.WithheldChartsAsync"/>), as the doctor's worklist, the ward round and
/// the bed board show it (EHR-07):
/// <list type="bullet">
/// <item>a restricted (VIP) record appears as "Restricted patient";</item>
/// <item>a record in a sensitive category the user does not hold (HIV, mental health, MTP, sexual violence) keeps its
/// name, so the patient is still found and served.</item>
/// </list>
/// Either way an alert's clinical text goes: the reading, its message and the notes on it. The UHID, the times, the
/// status, the kind and the severity stay, so the work is still seen and done; opening the chart asks for break-the-glass.
/// Nothing says why: the categories are not named.
/// </summary>
internal static class WorkListPrivacy
{
    public const string RestrictedName = "Restricted patient";
    public const string RestrictedText = "Restricted record";
    public const string ConfidentialText = "Confidential record";

    public static TelehealthSessionListItem Mask(TelehealthSessionListItem session, ChartWithholding withheld) =>
        withheld == ChartWithholding.Restricted ? session with { PatientName = RestrictedName } : session;

    public static RpmEnrollmentListItem Mask(RpmEnrollmentListItem enrollment, ChartWithholding withheld) =>
        withheld == ChartWithholding.Restricted ? enrollment with { PatientName = RestrictedName } : enrollment;

    public static RpmAlertDto Mask(RpmAlertDto alert, ChartWithholding withheld) => alert with
    {
        PatientName = withheld == ChartWithholding.Restricted ? RestrictedName : alert.PatientName,
        ReadingType = null,
        Value = null,
        Unit = null,
        Message = withheld == ChartWithholding.Restricted ? RestrictedText : ConfidentialText,
        Notes = null,
    };
}

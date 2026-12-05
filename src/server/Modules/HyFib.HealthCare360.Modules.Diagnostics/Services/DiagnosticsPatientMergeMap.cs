using HyFib.HealthCare360.Modules.Diagnostics.Domain;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Cardiology;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Imaging;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory;
using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.Diagnostics.Services;

/// <summary>What a merge of two patient records does with each record of Diagnostics's that names a patient (<see cref="IPatientMergeMap"/>).</summary>
internal sealed class DiagnosticsPatientMergeMap : IPatientMergeMap
{
    public void Describe(PatientMergeMap map) =>
        map
            .Keeps<CardiologyReport>(nameof(CardiologyReport.PatientId),
                "Kept as issued: a tube, an image or a report carries the UHID it was issued under, which the analyser's identity check, the PACS link and the statutory registers rely on; the record kept shows it through MergedRecords.")
            .Keeps<CardiologyStudy>(nameof(CardiologyStudy.PatientId),
                "Kept as issued: a tube, an image or a report carries the UHID it was issued under, which the analyser's identity check, the PACS link and the statutory registers rely on; the record kept shows it through MergedRecords.")
            .Keeps<CriticalCallLog>(nameof(CriticalCallLog.PatientId),
                "The record of a critical value telephoned, kept with the result it was for, which is kept as issued.")
            .Keeps<FormF>(nameof(FormF.PatientId),
                "A PCPNDT Form F: a statutory register entry, kept as filed with the scan it was for.")
            .Keeps<ImagingStudy>(nameof(ImagingStudy.PatientId),
                "Kept as issued: a tube, an image or a report carries the UHID it was issued under, which the analyser's identity check, the PACS link and the statutory registers rely on; the record kept shows it through MergedRecords.")
            .Keeps<LabOrder>(nameof(LabOrder.PatientId),
                "Kept as issued: a tube, an image or a report carries the UHID it was issued under, which the analyser's identity check, the PACS link and the statutory registers rely on; the record kept shows it through MergedRecords.")
            .Keeps<LabReport>(nameof(LabReport.PatientId),
                "Kept as issued: a tube, an image or a report carries the UHID it was issued under, which the analyser's identity check, the PACS link and the statutory registers rely on; the record kept shows it through MergedRecords.")
            .Keeps<LabResult>(nameof(LabResult.PatientId),
                "Kept as issued: a tube, an image or a report carries the UHID it was issued under, which the analyser's identity check, the PACS link and the statutory registers rely on; the record kept shows it through MergedRecords.")
            .Keeps<LabSample>(nameof(LabSample.PatientId),
                "Kept as issued: a tube, an image or a report carries the UHID it was issued under, which the analyser's identity check, the PACS link and the statutory registers rely on; the record kept shows it through MergedRecords.")
            .Keeps<RadiologyReport>(nameof(RadiologyReport.PatientId),
                "Kept as issued: a tube, an image or a report carries the UHID it was issued under, which the analyser's identity check, the PACS link and the statutory registers rely on; the record kept shows it through MergedRecords.")
            .Keeps<UnmatchedLabResult>(nameof(UnmatchedLabResult.PatientId),
                "An analyser's result that matched no tube: the patient it was thought to be is the lab's clue, kept as recorded.");
}

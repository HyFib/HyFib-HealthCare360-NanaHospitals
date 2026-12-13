using System.Globalization;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Domain.Emergency;
using HyFib.HealthCare360.Modules.Clinical.Features.DischargeSummaries;
using HyFib.HealthCare360.Platform.Documents;

namespace HyFib.HealthCare360.Modules.Clinical.Documents;

/// <summary>
/// The blocks of the discharge summary that come from the records of the stay, not from the doctor's text
/// (docs/design/insurance-claim-documents.md, section 3): B the stay; C insurance and medico-legal; D's provisional
/// diagnosis and the medical records coding; I critical care; J operations and implants; N the outcome; M the urgent-care
/// line; P the acknowledgement. A value its record lacks prints as "not recorded", never as a guess; a block with nothing
/// to say is left out. No amount is ever printed: money belongs on the bill.
/// </summary>
internal static class DischargeSummaryStayBlocks
{
    public const string Styles = """
        .facts { display: grid; grid-template-columns: repeat(3, auto); gap: 2px 14px; }
        table.record { width: 100%; border-collapse: collapse; margin-top: 4px; font-size: 8.5pt; }
        table.record th, table.record td { border-bottom: 1px solid #DDD; padding: 2px 4px; text-align: left; vertical-align: top; }
        table.record th { color: #555; font-weight: 600; }
        .op { margin-top: 6px; break-inside: avoid; }
        .op .head { font-weight: 700; }
        .not-recorded { color: #8A5A00; font-style: italic; }
        .ack-text { margin-top: 18px; }
        .ack { display: grid; grid-template-columns: 2fr 2fr 1fr; gap: 12px; margin-top: 22px; break-inside: avoid; }
        .ack .line { border-top: 1px solid #333; padding-top: 2px; font-size: 8pt; color: #555; }

        """;

    /// <summary>The title as the stay ended (section 3): a death, a stay left against advice, a transfer out, an absconding, else a discharge.</summary>
    public static string TitleKey(DischargeSummaryPrint print) => print.Death is not null
        ? "doc.discharge.title_death"
        : print.Stay?.Ending switch
        {
            StayEnding.Expired => "doc.discharge.title_death",
            StayEnding.Lama or StayEnding.Dama => "doc.discharge.title_against_advice",
            StayEnding.Referred => "doc.discharge.title_transferred",
            StayEnding.Absconded => "doc.discharge.title_absconded",
            _ => "doc.discharge.title",
        };

    /// <summary>
    /// B: the IP number, how the patient was admitted, when they were admitted and discharged and how, the days the bill
    /// charges with its critical-care days, the referring doctor, and every bed they were in.
    /// </summary>
    public static Html Stay(DischargeSummaryPrint print, ClinicalLabels labels)
    {
        if (print.Stay is not { } stay)
        {
            return Section(labels["doc.discharge.stay_section"], NotRecorded(labels));
        }

        var days = labels.Plain(
            stay.Days.LengthOfStay == 1 ? "doc.discharge.day_one" : "doc.discharge.days",
            ("days", stay.Days.LengthOfStay.ToString(CultureInfo.InvariantCulture)));
        var counted = labels.Plain(stay.Days.CalendarDays ? "doc.discharge.counted_by_calendar_day" : "doc.discharge.counted_at_midnight");
        var discharged = stay.DischargedAt is { } at
            ? $"{DocumentFormat.DateTime(at)} · {labels.Plain(EndingKey(stay.Ending ?? StayEnding.Normal))}"
            : labels.Plain("doc.discharge.not_discharged");
        var facts = new List<Html>
        {
            Fact(labels, "doc.discharge.ip_number", stay.AdmissionNumber),
            Fact(labels, "doc.discharge.admission", $"{labels.Plain(KindKey(stay.AdmissionKind))}, {labels.Plain(SourceKey(stay.Source))}"),
            Fact(labels, "doc.discharge.admitted_at", DocumentFormat.DateTime(stay.AdmittedAt)),
            Fact(labels, "doc.discharge.discharged_at", discharged),
            Fact(labels, "doc.discharge.length_of_stay", $"{days} ({counted})"),
            Fact(labels, "doc.discharge.icu_days", stay.Days.CriticalCareDays.ToString(CultureInfo.InvariantCulture)),
        };
        if (stay.Source == StayAdmissionSource.Referral || !string.IsNullOrWhiteSpace(stay.ReferredBy))
        {
            facts.Add(Fact(labels, "doc.discharge.referred_by", stay.ReferredBy));
        }

        var beds = stay.Beds.Count == 0
            ? Html.Empty
            : Html.Of($"""
                <table class="record">
                  <tr><th>{labels["doc.discharge.ward"]}</th><th>{labels["doc.discharge.bed"]}</th><th>{labels["doc.discharge.room_class"]}</th><th>{labels["doc.discharge.from"]}</th><th>{labels["doc.discharge.to"]}</th><th>{labels["doc.discharge.reason"]}</th></tr>
                  {Html.Join(stay.Beds.Select((b, i) => Html.Of($"<tr><td>{Value(labels, b.Ward)}</td><td>{Value(labels, b.Bed)}</td><td>{BedClass(b, labels)}</td><td>{DocumentFormat.DateTime(b.From)}</td><td>{DocumentFormat.DateTime(b.To)}</td><td>{(i == 0 ? Html.Text(DocumentFormat.Missing) : Value(labels, b.TransferReason))}</td></tr>")))}
                </table>
                """);
        return Section(labels["doc.discharge.stay_section"], Html.Of($"<div class=\"facts\">{Html.Join(facts)}</div>{beds}"));
    }

    /// <summary>
    /// C, for a stay a payer pays for or a medico-legal one: the payer, TPA, policy, member and pre-authorisation; whether it
    /// is a medico-legal case, its number, the police station and the FIR (not recorded in HC360); the injury and the smell of
    /// alcohol on arrival. The cause of an injury from a sexual offence or an acid attack is never printed, nor anything
    /// about it beyond the case's number and police station: its treatment is free by law (BNSS 2023, s.397), so no claim
    /// asks for it.
    /// </summary>
    public static Html Cover(DischargeSummaryPrint print, ClinicalLabels labels)
    {
        var cover = print.Cover;
        var medicoLegal = print.Stay is { IsMlc: true };
        if (cover is null && !medicoLegal)
        {
            return Html.Empty;
        }

        var facts = new List<Html>();
        if (cover is not null)
        {
            facts.Add(Fact(labels, "doc.discharge.payer", cover.Payer));
            if (!string.IsNullOrWhiteSpace(cover.Tpa))
            {
                facts.Add(Fact(labels, "doc.discharge.tpa", cover.Tpa));
            }

            facts.Add(Fact(labels, "doc.discharge.policy", cover.PolicyNumberMasked));
            facts.Add(Fact(labels, "doc.discharge.member_id", cover.MemberId));
            facts.Add(Fact(labels, "doc.discharge.pre_auth", cover.PreAuthorizationNumber is { Length: > 0 } number
                ? cover.ApprovalReference is { Length: > 0 } reference
                    ? $"{number} · {labels.Plain("doc.discharge.approval_ref", ("reference", reference))}"
                    : number
                : null));
        }

        facts.Add(Fact(labels, "doc.discharge.mlc", labels.Plain(medicoLegal ? "doc.discharge.yes" : "doc.discharge.no")));
        if (medicoLegal)
        {
            var mlc = print.Mlc;
            facts.Add(Fact(labels, "doc.discharge.mlc_number", print.Stay!.MlcNumber));
            facts.Add(Fact(labels, "doc.discharge.police_station", mlc?.PoliceStation));
            facts.Add(Fact(labels, "doc.discharge.fir", null));
            if (mlc is null || CauseKey(mlc.Cause) is { } _)
            {
                facts.Add(Fact(labels, "doc.discharge.injury", mlc is null
                    ? null
                    : mlc.IncidentAt is { } incident
                        ? $"{labels.Plain(CauseKey(mlc.Cause)!)}, {DocumentFormat.DateTime(incident)}"
                        : labels.Plain(CauseKey(mlc.Cause)!)));
                facts.Add(Fact(labels, "doc.discharge.alcohol", mlc?.SmellOfAlcohol is { } smelt
                    ? labels.Plain(smelt ? "doc.discharge.yes" : "doc.discharge.no")
                    : null));
            }
        }

        return Section(labels["doc.discharge.cover_section"], Html.Of($"<div class=\"facts\">{Html.Join(facts)}</div>"));
    }

    /// <summary>
    /// D's records: the provisional diagnosis the stay was admitted with, and the medical records coding, the primary
    /// diagnosis first, with whether it is verified (as the claim carries it), coded and waiting, or pending.
    /// </summary>
    public static Html Coding(DischargeSummaryPrint print, ClinicalLabels labels)
    {
        var coding = print.Coding;
        var status = coding switch
        {
            { Status: CodingStatus.Verified } => labels.Plain("doc.discharge.coding_verified", ("date", DocumentFormat.Date(coding.VerifiedAt))),
            { Status: CodingStatus.Coded } => labels.Plain("doc.discharge.coding_coded"),
            _ => labels.Plain("doc.discharge.coding_pending"),
        };
        var provisional = print.Stay is { } stay ? Fact(labels, "doc.discharge.provisional_diagnosis", stay.ProvisionalDiagnosis) : Html.Empty;
        var lines = coding is { Diagnoses.Count: > 0 }
            ? Html.Of($"""
                <table class="record">
                  {Html.Join(coding.Diagnoses.Select(d => Html.Of($"<tr><td>{labels[d.IsPrimary ? "doc.discharge.primary" : "doc.discharge.additional"]}</td><td>{d.Code}</td><td>{d.Title}</td></tr>")))}
                </table>
                """)
            : Html.Empty;
        return Html.Of($"""
            <div class="section">
              <div class="facts">{provisional}{Fact(labels, "doc.discharge.coding", status)}</div>
              {lines}
            </div>
            """);
    }

    /// <summary>
    /// I: each critical-care period, with the reason the patient was moved there (the transfer's reason), or that they were
    /// admitted to it. Nothing when there was none.
    /// </summary>
    public static Html CriticalCare(DischargeSummaryPrint print, ClinicalLabels labels)
    {
        if (print.Stay is not { } stay || !stay.Beds.Any(b => b.IsCriticalCare))
        {
            return Html.Empty;
        }

        var periods = stay.Beds.Select((b, i) => (Bed: b, First: i == 0)).Where(p => p.Bed.IsCriticalCare).Select(p => Html.Of($"""
            <tr><td>{Value(labels, p.Bed.Ward)}</td><td>{DocumentFormat.DateTime(p.Bed.From)}</td><td>{DocumentFormat.DateTime(p.Bed.To)}</td><td>{(p.First ? labels["doc.discharge.icu_from_admission"] : Value(labels, p.Bed.TransferReason))}</td></tr>
            """));
        return Section(labels["doc.discharge.critical_care"], Html.Of($"""
            <table class="record">
              <tr><th>{labels["doc.discharge.ward"]}</th><th>{labels["doc.discharge.from"]}</th><th>{labels["doc.discharge.to"]}</th><th>{labels["doc.discharge.reason"]}</th></tr>
              {Html.Join(periods)}
            </table>
            """));
    }

    /// <summary>
    /// J: each operation as the theatre recorded it, with what the signed operation note says and every implant with its
    /// lot and serial; then the procedure codes of the medical records coding. Nothing when there was neither.
    /// </summary>
    public static Html Operations(DischargeSummaryPrint print, ClinicalLabels labels)
    {
        var codes = print.Coding?.Procedures ?? [];
        if (print.Operations.Count == 0 && codes.Count == 0)
        {
            return Html.Empty;
        }

        var operations = Html.Join(print.Operations.Select(op => Operation(op, labels)));
        var coded = codes.Count == 0
            ? Html.Empty
            : Html.Of($"""
                <div class="op"><div class="head">{labels["doc.discharge.procedure_codes"]}</div>
                <table class="record">{Html.Join(codes.Select(c => Html.Of($"<tr><td>{c.Code}</td><td>{c.Title}</td></tr>")))}</table></div>
                """);
        return Section(labels["doc.discharge.operations"], operations + coded);
    }

    /// <summary>
    /// N, for a stay that ended other than by a routine discharge: a death with its time, causes and certificate; a stay left
    /// against advice with the reason given, who explained the risks, who signed and the witness; a transfer out with where
    /// and why; an absconding with the ward's report.
    /// </summary>
    public static Html Outcome(DischargeSummaryPrint print, ClinicalLabels labels)
    {
        var stay = print.Stay;
        var facts = new List<Html>();
        if (print.Death is not null || stay?.Ending == StayEnding.Expired)
        {
            var record = print.Death;
            facts.Add(Fact(labels, "doc.discharge.died_at", record is null ? null : DocumentFormat.DateTime(record.DiedAt)));
            facts.Add(Fact(labels["doc.discharge.cause_of_death"], record is { Causes.Count: > 0 }
                ? Html.Join(record.Causes.Select((c, i) => Html.Of($"<div>({(char)('a' + i)}) {c.Condition}{(string.IsNullOrWhiteSpace(c.Interval) ? string.Empty : $" — {c.Interval}")}</div>")))
                : NotRecorded(labels)));
            facts.Add(Fact(labels, "doc.discharge.mccd", (record?.CertificateNumber ?? stay?.DeathCertificateNumber) is { Length: > 0 } number
                ? labels.Plain("doc.discharge.mccd_issued", ("number", number))
                : stay is { CertificatePendingPostMortem: true } ? labels.Plain("doc.discharge.mccd_pending_post_mortem") : null));
        }
        else if (stay?.Ending is StayEnding.Lama or StayEnding.Dama)
        {
            var form = stay.AgainstAdvice;
            facts.Add(Fact(labels, "doc.discharge.reason_given", stay.DischargeNotes));
            facts.Add(Fact(labels, "doc.discharge.risks_explained_by", form?.RisksExplainedBy));
            facts.Add(Fact(labels, "doc.discharge.form_signed_by", form is null ? null : Signer(form, labels)));
            facts.Add(Fact(labels, "doc.discharge.witness", form?.Witness));
            facts.Add(Fact(labels, "doc.discharge.form_on_file", form is null ? null : labels.Plain(form.FormOnFile ? "doc.discharge.yes" : "doc.discharge.no")));
        }
        else if (stay?.Ending == StayEnding.Referred)
        {
            facts.Add(Fact(labels, "doc.discharge.transfer", stay.DischargeNotes));
        }
        else if (stay?.Ending == StayEnding.Absconded)
        {
            var report = stay.Absconding;
            facts.Add(Fact(labels, "doc.discharge.last_seen", report?.LastSeenAt is { } seen ? DocumentFormat.DateTime(seen) : null));
            facts.Add(Fact(labels, "doc.discharge.searched_by", report?.SearchedBy));
            facts.Add(Fact(labels, "doc.discharge.police_informed", report is null
                ? null
                : report.PoliceInformed
                    ? string.Join(", ", new[] { labels.Plain("doc.discharge.yes"), report.PoliceStation, report.PoliceReference }.Where(p => !string.IsNullOrWhiteSpace(p)))
                    : labels.Plain("doc.discharge.no")));
            facts.Add(Fact(labels, "doc.discharge.relatives_informed", report is null
                ? null
                : report.RelativesInformed
                    ? string.Join(", ", new[] { labels.Plain("doc.discharge.yes"), report.RelativeInformed }.Where(p => !string.IsNullOrWhiteSpace(p)))
                    : labels.Plain("doc.discharge.no")));
        }

        return facts.Count == 0 ? Html.Empty : Section(labels["doc.discharge.outcome"], Html.Of($"<div class=\"facts\">{Html.Join(facts)}</div>"));
    }

    /// <summary>M: when and how to get urgent care, with the hospital's number when it has one.</summary>
    public static Html Emergency(DischargeSummaryPrint print, ClinicalLabels labels) => print.Letterhead?.Phone is { Length: > 0 } phone
        ? labels.Format("doc.discharge.emergency_phone", ("phone", phone))
        : labels["doc.discharge.emergency"];

    /// <summary>P: the patient's or attendant's acknowledgement that the summary was received and explained; none for a patient who absconded.</summary>
    public static Html Acknowledgement(DischargeSummaryPrint print, ClinicalLabels labels) => print.Stay?.Ending == StayEnding.Absconded
        ? Html.Empty
        : Html.Of($"""
            <div class="ack-text small">{labels["doc.discharge.acknowledgement"]}</div>
            <div class="ack">
              <div class="line">{labels["doc.discharge.ack_signature"]}</div>
              <div class="line">{labels["doc.discharge.ack_name"]}</div>
              <div class="line">{labels["doc.discharge.ack_date"]}</div>
            </div>
            """);

    /// <summary>The key of an injury's cause; null for a sexual offence or an acid attack, whose cause is never printed.</summary>
    internal static string? CauseKey(MlcCause cause) => cause switch
    {
        MlcCause.SexualAssault or MlcCause.AcidAttack => null,
        MlcCause.RoadTrafficAccident => "doc.discharge.cause.road_traffic_accident",
        MlcCause.Assault => "doc.discharge.cause.assault",
        MlcCause.Burns => "doc.discharge.cause.burns",
        MlcCause.Poisoning => "doc.discharge.cause.poisoning",
        MlcCause.Fall => "doc.discharge.cause.fall",
        MlcCause.Hanging => "doc.discharge.cause.hanging",
        MlcCause.Drowning => "doc.discharge.cause.drowning",
        MlcCause.AnimalBite => "doc.discharge.cause.animal_bite",
        MlcCause.Firearm => "doc.discharge.cause.firearm",
        MlcCause.IndustrialAccident => "doc.discharge.cause.industrial_accident",
        MlcCause.Unknown => "doc.discharge.cause.unknown",
        _ => "doc.discharge.cause.other",
    };

    internal static string KindKey(StayAdmissionKind kind) => kind switch
    {
        StayAdmissionKind.Elective => "doc.discharge.kind.elective",
        StayAdmissionKind.Emergency => "doc.discharge.kind.emergency",
        StayAdmissionKind.DayCare => "doc.discharge.kind.day_care",
        StayAdmissionKind.Maternity => "doc.discharge.kind.maternity",
        _ => "doc.discharge.kind.transfer_in",
    };

    internal static string SourceKey(StayAdmissionSource source) => source switch
    {
        StayAdmissionSource.OutPatient => "doc.discharge.source.out_patient",
        StayAdmissionSource.Emergency => "doc.discharge.source.emergency",
        StayAdmissionSource.Referral => "doc.discharge.source.referral",
        _ => "doc.discharge.source.direct",
    };

    internal static string EndingKey(StayEnding ending) => ending switch
    {
        StayEnding.Normal => "doc.discharge.ending.normal",
        StayEnding.Referred => "doc.discharge.ending.referred",
        StayEnding.Lama => "doc.discharge.ending.lama",
        StayEnding.Dama => "doc.discharge.ending.dama",
        StayEnding.Absconded => "doc.discharge.ending.absconded",
        _ => "doc.discharge.ending.expired",
    };

    private static Html Operation(StayOperation op, ClinicalLabels labels)
    {
        var when = $"{DocumentFormat.Date(op.StartedAt ?? op.CompletedAt)} {DocumentFormat.Time(op.StartedAt)}–{DocumentFormat.Time(op.CompletedAt)}";
        var facts = new List<Html>();
        if (op.Side is { } side)
        {
            facts.Add(Fact(labels, "doc.discharge.side", op.SiteLevel is { Length: > 0 } level ? $"{side}, {level}" : side));
        }

        facts.Add(Fact(labels, "doc.discharge.surgeon", op.Surgeon));
        if (op.Assistants.Count > 0)
        {
            facts.Add(Fact(labels, "doc.discharge.assistants", string.Join(", ", op.Assistants)));
        }

        if (op.Anaesthetist is { Length: > 0 })
        {
            facts.Add(Fact(labels, "doc.discharge.anaesthetist", op.Anaesthetist));
        }

        facts.Add(Fact(labels, "doc.discharge.anaesthesia", op.Anaesthesia));
        if (op.NoteSignedAt is null)
        {
            facts.Add(Fact(labels["doc.discharge.findings"], Html.Of($"<span class=\"not-recorded\">{labels["doc.discharge.note_not_signed"]}</span>")));
        }
        else
        {
            facts.Add(Fact(labels, "doc.discharge.findings", op.Findings));
            facts.Add(Fact(labels, "doc.discharge.blood_loss", op.BloodLossMl is { } ml ? $"{ml.ToString(CultureInfo.InvariantCulture)} ml" : null));
            facts.Add(Fact(labels, "doc.discharge.drains", op.Drains));
            facts.Add(Fact(labels, "doc.discharge.specimens", op.Specimens.Count > 0 ? string.Join("; ", op.Specimens) : null));
            facts.Add(Fact(labels, "doc.discharge.complications", op.Complications));
        }

        var implants = op.Implants.Count == 0
            ? Html.Empty
            : Html.Of($"""
                <table class="record">
                  <tr><th>{labels["doc.discharge.implant"]}</th><th>{labels["doc.discharge.brand"]}</th><th>{labels["doc.discharge.manufacturer"]}</th><th>{labels["doc.discharge.specification"]}</th><th>{labels["doc.discharge.lot"]}</th><th>{labels["doc.discharge.serial"]}</th><th>{labels["doc.discharge.quantity"]}</th></tr>
                  {Html.Join(op.Implants.Select(m => Html.Of($"<tr><td>{m.Name}</td><td>{Value(labels, m.Brand)}</td><td>{Value(labels, m.Manufacturer)}</td><td>{Value(labels, m.Specification)}</td><td>{Value(labels, m.LotNumber)}</td><td>{Value(labels, m.SerialNumber)}</td><td>{m.Quantity.ToString("0.##", CultureInfo.InvariantCulture)}</td></tr>")))}
                </table>
                """);
        // The hospital's own code for the procedure, said to be so: the coded procedures (ICD-10-PCS) print apart.
        var code = op.ServiceCode is { Length: > 0 } service ? $" ({labels.Plain("doc.discharge.hospital_code", ("code", service))})" : string.Empty;
        return Html.Of($"""
            <div class="op">
              <div class="head">{when} · {op.Procedure}{code}</div>
              <div class="facts">{Html.Join(facts)}</div>
              {implants}
            </div>
            """);
    }

    /// <summary>Who signed the form: the patient, a relative by name and relationship (null when neither was written down), or that they refused.</summary>
    private static string? Signer(StayAgainstAdvice form, ClinicalLabels labels) => form.SignedBy switch
    {
        StayFormSigner.Patient => labels.Plain("doc.discharge.signer_patient"),
        StayFormSigner.RefusedToSign => labels.Plain("doc.discharge.signer_refused"),
        _ => string.Join(", ", new[] { form.SignatoryName, form.SignatoryRelationship }.Where(p => !string.IsNullOrWhiteSpace(p))) is { Length: > 0 } relative
            ? relative
            : null,
    };

    private static Html BedClass(StayBedPeriod bed, ClinicalLabels labels)
    {
        var name = Value(labels, bed.RoomClass);
        return bed.IsCriticalCare ? Html.Of($"{name} ({labels["doc.discharge.critical_care_mark"]})") : name;
    }

    private static Html Section(Html title, Html content) => Html.Of($"<div class=\"section\"><h3>{title}</h3>{content}</div>");

    private static Html Fact(ClinicalLabels labels, string key, string? value) => Fact(labels[key], Value(labels, value));

    private static Html Fact(Html label, Html value) => Html.Of($"<div><div class=\"label\">{label}</div><div>{value}</div></div>");

    private static Html Value(ClinicalLabels labels, string? value) => string.IsNullOrWhiteSpace(value) ? NotRecorded(labels) : Html.Text(value);

    private static Html NotRecorded(ClinicalLabels labels) => Html.Of($"<span class=\"not-recorded\">{labels["doc.discharge.not_recorded"]}</span>");
}

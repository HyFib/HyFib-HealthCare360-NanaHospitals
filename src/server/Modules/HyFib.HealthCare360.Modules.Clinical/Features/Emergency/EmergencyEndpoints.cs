using HyFib.HealthCare360.Modules.Clinical.Domain.Emergency;
using HyFib.HealthCare360.Modules.Clinical.Services;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Platform.Documents;

namespace HyFib.HealthCare360.Modules.Clinical.Features.Emergency;

/// <summary>
/// /api/v1/emergency — the emergency department: the ER board, ESI triage, the doctor's first look and the disposition,
/// and the medico-legal case register with its police intimation. A case's patient is opened through the access guard,
/// and the reads are audited as PHI access.
/// </summary>
internal static class EmergencyEndpoints
{
    private static readonly string[] CaseReaders =
    [
        ClinicalPermissions.ErBoard, ClinicalPermissions.ErTriage, ClinicalPermissions.ErDisposition, ClinicalPermissions.ErMlc,
    ];

    private static readonly string[] MlcReaders = [ClinicalPermissions.ErMlc, ClinicalPermissions.MlcRegister];

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/emergency").WithTags("Emergency");

        group.MapGet("/board", async (EmergencyService er, CancellationToken ct) => TypedResults.Ok(await er.BoardAsync(ct)))
            .RequireAnyPermission(CaseReaders);
        group.MapGet("/cases/{id:guid}", Get).RequireAnyPermission(CaseReaders);
        group.MapPost("/cases/{id:guid}/triage/preview", Preview).RequirePermission(ClinicalPermissions.ErTriage).WithValidation<TriagePreviewRequest>();
        group.MapPost("/cases/{id:guid}/triage", Triage).RequirePermission(ClinicalPermissions.ErTriage).WithValidation<TriageRequest>();
        group.MapPost("/cases/{id:guid}/seen", Seen).RequirePermission(ClinicalPermissions.ErDisposition).WithValidation<CaseVersionRequest>();
        group.MapPost("/cases/{id:guid}/disposition", Dispose).RequirePermission(ClinicalPermissions.ErDisposition).WithValidation<DispositionRequest>();
        group.MapPut("/cases/{id:guid}/mlc", SaveMlc).RequirePermission(ClinicalPermissions.ErMlc).WithValidation<SaveMlcRequest>().FirstSaveCreates();
        group.MapPost("/cases/{id:guid}/mlc/intimation", Intimate).RequirePermission(ClinicalPermissions.ErMlc).WithValidation<MlcIntimationRequest>();
        group.MapPost("/cases/{id:guid}/mlc/examination", Examine).RequirePermission(ClinicalPermissions.ErMlc).WithValidation<MlcExaminationRequest>();
        group.MapPost("/cases/{id:guid}/mlc/report", ForwardReport).RequirePermission(ClinicalPermissions.ErMlc).WithValidation<MlcReportRequest>();
        group.MapGet("/cases/{id:guid}/mlc/document", Document).RequireAnyPermission(MlcReaders);
        group.MapGet("/mlc", Register).RequireAnyPermission(MlcReaders);

        // Bays: the department's beds, who is in each, moved and freed by the nurse or the doctor (the disposition frees one too).
        group.MapGet("/bays", async (EmergencyService er, CancellationToken ct) => TypedResults.Ok(await er.BaysAsync(ct))).RequireAnyPermission(CaseReaders);
        group.MapPost("/bays", async (SaveErBayRequest request, EmergencyService er, CancellationToken ct) => (await er.SaveBayAsync(null, request, ct)).ToOk())
            .RequirePermission(PlatformPermissions.MastersManage).WithValidation<SaveErBayRequest>();
        group.MapPut("/bays/{bayId:guid}", async (Guid bayId, SaveErBayRequest request, EmergencyService er, CancellationToken ct) => (await er.SaveBayAsync(bayId, request, ct)).ToOk())
            .RequirePermission(PlatformPermissions.MastersManage).WithValidation<SaveErBayRequest>().RequireVersion();
        group.MapPut("/cases/{id:guid}/bay", AssignBay).RequirePermission(ClinicalPermissions.ErTriage).WithValidation<AssignBayRequest>();
        group.MapPost("/cases/{id:guid}/bay/release", ReleaseBay).RequirePermission(ClinicalPermissions.ErTriage).WithValidation<CaseVersionRequest>();

        // The wound certificate and the medico-legal report for a court, from the MLC record.
        group.MapPut("/cases/{id:guid}/mlc/wound-certificate", SaveWoundCertificate).RequirePermission(ClinicalPermissions.ErMlc)
            .WithValidation<SaveWoundCertificateRequest>().FirstSaveCreates();
        group.MapPost("/cases/{id:guid}/mlc/wound-certificate/sign", SignWoundCertificate).RequirePermission(ClinicalPermissions.ErMlc)
            .WithValidation<CaseVersionRequest>();
        group.MapGet("/cases/{id:guid}/mlc/wound-certificate/document", WoundCertificateDocument).RequireAnyPermission(MlcReaders);
        group.MapPost("/cases/{id:guid}/mlc/court-report", CourtReport).RequireAnyPermission(MlcReaders).WithValidation<CourtReportRequest>();
    }

    private static async Task<IResult> AssignBay(Guid id, AssignBayRequest request, EmergencyService er, PatientAccessGuard guard, CancellationToken ct)
    {
        var opened = await OpenAsync(id, er, guard, ct);
        return opened.IsFailure ? opened.Error!.ToProblem() : (await er.AssignBayAsync(id, request, ct)).ToOk();
    }

    private static async Task<IResult> ReleaseBay(Guid id, CaseVersionRequest request, EmergencyService er, PatientAccessGuard guard, CancellationToken ct)
    {
        var opened = await OpenAsync(id, er, guard, ct);
        return opened.IsFailure ? opened.Error!.ToProblem() : (await er.ReleaseBayAsync(id, request.Version, ct)).ToOk();
    }

    private static async Task<IResult> SaveWoundCertificate(Guid id, SaveWoundCertificateRequest request, EmergencyService er, PatientAccessGuard guard, CancellationToken ct)
    {
        var opened = await OpenAsync(id, er, guard, ct);
        return opened.IsFailure ? opened.Error!.ToProblem() : (await er.SaveWoundCertificateAsync(id, request, ct)).ToOk();
    }

    private static async Task<IResult> SignWoundCertificate(Guid id, CaseVersionRequest request, EmergencyService er, PatientAccessGuard guard, CancellationToken ct)
    {
        var opened = await OpenAsync(id, er, guard, ct);
        return opened.IsFailure ? opened.Error!.ToProblem() : (await er.SignWoundCertificateAsync(id, request.Version, ct)).ToOk();
    }

    private static async Task<IResult> WoundCertificateDocument(
        Guid id, [AsParameters] DocumentChoice choice, EmergencyService er, PatientAccessGuard guard, IAuditLogger audit, DocumentAssets assets,
        DocumentPrinter printer, CancellationToken ct)
    {
        var opened = await OpenAsync(id, er, guard, ct);
        if (opened.IsFailure)
        {
            return opened.Error!.ToProblem();
        }

        if (await er.MedicoLegalAsync(opened.Value, ct) is not { Wound: { } wound } record)
        {
            return Error.NotFound("Wound certificate", id).ToProblem();
        }

        await audit.PatientRecordAccessedAsync(opened.Value.PatientId, $"Printed the wound certificate of MLC {record.Entry.Number}", ct);
        var signature = await assets.ImageAsync(record.Doctor?.SignatureFileId, ct);
        return (await printer.PrintOrProblemAsync(PrintTemplateCatalog.WoundCertificate, record.Entry.FacilityId, choice,
            async token => MedicoLegalDocuments.WoundCertificate(
                record, wound, await assets.LetterheadAsync(record.Entry.FacilityId, PrintTemplateCatalog.WoundCertificate, token), signature), ct))
            .ToDocumentResult();
    }

    private static async Task<IResult> CourtReport(
        Guid id, [AsParameters] DocumentChoice choice, CourtReportRequest request, EmergencyService er, PatientAccessGuard guard, IAuditLogger audit,
        DocumentAssets assets, DocumentPrinter printer, TimeProvider time, CancellationToken ct)
    {
        var opened = await OpenAsync(id, er, guard, ct);
        if (opened.IsFailure)
        {
            return opened.Error!.ToProblem();
        }

        if (await er.MedicoLegalAsync(opened.Value, ct) is not { } record)
        {
            return Error.NotFound("MLC entry", id).ToProblem();
        }

        // The report goes out of the hospital to a court: its issue is on the patient's record, with the court it went to.
        await audit.PatientRecordAccessedAsync(opened.Value.PatientId,
            $"Issued the medico-legal report of MLC {record.Entry.Number} to {request.Court.Trim()}{(request.CaseReference is { Length: > 0 } c ? $" ({c.Trim()})" : string.Empty)}", ct);
        var signature = await assets.ImageAsync(record.Doctor?.SignatureFileId, ct);
        return (await printer.PrintOrProblemAsync(PrintTemplateCatalog.CourtReport, record.Entry.FacilityId, choice,
            async token => MedicoLegalDocuments.CourtReport(
                record, request, await assets.LetterheadAsync(record.Entry.FacilityId, PrintTemplateCatalog.CourtReport, token), signature, time.GetUtcNow()), ct))
            .ToDocumentResult();
    }

    private static async Task<IResult> Get(Guid id, EmergencyService er, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct)
    {
        var opened = await OpenAsync(id, er, guard, ct);
        if (opened.IsFailure)
        {
            return opened.Error!.ToProblem();
        }

        await audit.PatientRecordAccessedAsync(opened.Value.PatientId, "Viewed the emergency case", ct);
        return TypedResults.Ok(await er.DetailAsync(opened.Value, ct));
    }

    private static async Task<IResult> Preview(Guid id, TriagePreviewRequest request, EmergencyService er, PatientAccessGuard guard, CancellationToken ct)
    {
        var opened = await OpenAsync(id, er, guard, ct);
        return opened.IsFailure ? opened.Error!.ToProblem() : TypedResults.Ok(await er.PreviewAsync(opened.Value, request, ct));
    }

    private static async Task<IResult> Triage(Guid id, TriageRequest request, EmergencyService er, PatientAccessGuard guard, CancellationToken ct)
    {
        var opened = await OpenAsync(id, er, guard, ct);
        return opened.IsFailure ? opened.Error!.ToProblem() : (await er.TriageAsync(id, request, ct)).ToOk();
    }

    private static async Task<IResult> Seen(Guid id, CaseVersionRequest request, EmergencyService er, PatientAccessGuard guard, CancellationToken ct)
    {
        var opened = await OpenAsync(id, er, guard, ct);
        return opened.IsFailure ? opened.Error!.ToProblem() : (await er.SeenAsync(id, request.Version, ct)).ToOk();
    }

    // Closed at once (200 with the case), or, for a death without its confirmed certificate or an abscondence, asked for
    // (202 with the request a second person decides).
    private static async Task<IResult> Dispose(Guid id, DispositionRequest request, EmergencyService er, PatientAccessGuard guard, CancellationToken ct)
    {
        var opened = await OpenAsync(id, er, guard, ct);
        return opened.IsFailure
            ? opened.Error!.ToProblem()
            : (await er.DisposeAsync(id, request, ct)).ToHttpResult(outcome =>
                outcome.Asked is { } asked ? TypedResults.Accepted($"/api/v1/approvals/{asked.Id}", asked) : TypedResults.Ok(outcome.Closed));
    }

    private static async Task<IResult> SaveMlc(Guid id, SaveMlcRequest request, EmergencyService er, PatientAccessGuard guard, CancellationToken ct)
    {
        var opened = await OpenAsync(id, er, guard, ct);
        return opened.IsFailure ? opened.Error!.ToProblem() : (await er.SaveMlcAsync(id, request, ct)).ToOk();
    }

    private static async Task<IResult> Intimate(Guid id, MlcIntimationRequest request, EmergencyService er, PatientAccessGuard guard, CancellationToken ct)
    {
        var opened = await OpenAsync(id, er, guard, ct);
        return opened.IsFailure ? opened.Error!.ToProblem() : (await er.IntimateAsync(id, request, ct)).ToOk();
    }

    private static async Task<IResult> Examine(Guid id, MlcExaminationRequest request, EmergencyService er, PatientAccessGuard guard, CancellationToken ct)
    {
        var opened = await OpenAsync(id, er, guard, ct);
        return opened.IsFailure ? opened.Error!.ToProblem() : (await er.RecordExaminationAsync(id, request, ct)).ToOk();
    }

    private static async Task<IResult> ForwardReport(Guid id, MlcReportRequest request, EmergencyService er, PatientAccessGuard guard, CancellationToken ct)
    {
        var opened = await OpenAsync(id, er, guard, ct);
        return opened.IsFailure ? opened.Error!.ToProblem() : (await er.ForwardReportAsync(id, request, ct)).ToOk();
    }

    private static async Task<IResult> Document(
        Guid id, [AsParameters] DocumentChoice choice, EmergencyService er, PatientAccessGuard guard, IAuditLogger audit, DocumentAssets assets,
        DocumentPrinter printer, CancellationToken ct)
    {
        var opened = await OpenAsync(id, er, guard, ct);
        if (opened.IsFailure)
        {
            return opened.Error!.ToProblem();
        }

        if (await er.MlcAsync(opened.Value, ct) is not { } mlc)
        {
            return Error.NotFound("MLC entry", id).ToProblem();
        }

        await audit.PatientRecordAccessedAsync(opened.Value.PatientId, $"Printed MLC intimation {mlc.Entry.Number}", ct);
        return (await printer.PrintOrProblemAsync(PrintTemplateCatalog.MlcCertificate, mlc.Entry.FacilityId, choice,
            async token => MlcDocument.Build(
                mlc.Entry, mlc.Patient, await assets.LetterheadAsync(mlc.Entry.FacilityId, PrintTemplateCatalog.MlcCertificate, token)), ct))
            .ToDocumentResult();
    }

    private static async Task<IResult> Register(DateOnly? from, DateOnly? to, EmergencyService er, TimeProvider time, CancellationToken ct)
    {
        var end = to ?? time.Today();
        var start = from ?? end.AddDays(-30);
        if (end < start || end.DayNumber - start.DayNumber > 366)
        {
            return Error.Field("to", "Choose up to a year, ending on or after the start.").ToProblem();
        }

        return TypedResults.Ok(await er.RegisterAsync(start, end, ct));
    }

    // A case is the patient's clinical record (triage, disposition, the MLC and a victim's examination): it opens as the
    // chart does, closed for a restricted record and for one in a sensitive category the user does not hold (R-4), until
    // break-the-glass. The board lists the patients the ER is treating; a case is read and changed only through here.
    private static async Task<Result<EmergencyCase>> OpenAsync(Guid id, EmergencyService er, PatientAccessGuard guard, CancellationToken ct)
    {
        if (await er.FindAsync(id, ct) is not { } c)
        {
            return Error.NotFound("Emergency case", id);
        }

        var allowed = await guard.EnsureCanOpenChartAsync(c.PatientId, ct);
        return allowed.IsFailure ? allowed.Error! : c;
    }
}

/// <summary>
/// The hospital's intimation of a medico-legal case to the police station, with the register's facts; for a sexual
/// assault, its medical examination as recorded (BNSS 2023, s.184), and for a child, the POCSO Act 2012's particulars.
/// </summary>
internal static class MlcDocument
{
    public static PrintableDocument Build(MlcRecord m, Patient p, DocumentLetterhead letterhead)
    {
        var addressee = m.ReportedTo == PocsoReportedTo.SpecialJuvenilePoliceUnit
            ? $"To the Special Juvenile Police Unit, through the Station House Officer, {m.PoliceStation}."
            : $"To the Station House Officer, {m.PoliceStation}.";
        var pocso = m.IsPocso
            ? Html.Of($"<p><strong>A sexual offence against a child: the Protection of Children from Sexual Offences Act 2012 applies.</strong></p>")
            : Html.Empty;
        var body = Html.Of($"""
            {DocumentParts.Letterhead(letterhead)}
            {DocumentParts.Title("Medico-legal case: intimation to the police")}
            <p>{addressee}</p>
            <p>This is to inform you that the patient below was brought to this hospital and is a medico-legal case.</p>
            {pocso}
            {DocumentParts.Fields([
                ("MLC no.", m.Number),
                ("Identified", DocumentFormat.DateTime(m.IdentifiedAt)),
                ("Patient", p.FullName),
                ("UHID", p.Uhid),
                ("Sex", p.Gender.ToString()),
                ("Brought by", m.BroughtByName is { } name ? $"{m.BroughtBy}: {name}" : m.BroughtBy.ToString()),
                ("Alleged cause", m.Cause.ToString()),
                ("Incident", string.Join(", ", new[] { m.IncidentAt is { } at ? DocumentFormat.DateTime(at) : null, m.IncidentPlace }.Where(s => s is not null))),
                ("Conscious on arrival", m.ConsciousOnArrival is { } c ? (c ? "Yes" : "No") : null),
                ("Smell of alcohol", m.SmellOfAlcohol is { } a ? (a ? "Yes" : "No") : null),
                ("Injuries", m.Injuries),
                ("Examining doctor", m.DoctorRegistrationNumber is { } reg ? $"{m.DoctorName} (Reg. {reg})" : m.DoctorName),
                ("Intimated", m.IntimatedAt is { } i ? $"{DocumentFormat.DateTime(i)}, {m.IntimationMode}, received by {m.ReceivedBy}" : "Not yet"),
                ("Police entry no.", m.PoliceEntryNumber),
                ("Reported to (POCSO s.19)", m.IsPocso && m.ReportedTo is { } to
                    ? (to == PocsoReportedTo.SpecialJuvenilePoliceUnit ? "Special Juvenile Police Unit" : "Local police")
                    : null),
            ])}
            {Examination(m, p.Gender)}
            """);
        return new PrintableDocument
        {
            Title = $"MLC intimation {m.Number}",
            FileName = $"mlc-{m.Number}",
            Body = body,
            Styles = DocumentParts.Styles,
            Footer = $"{m.Number} · Medico-legal: confidential",
            Template = letterhead.Template,
        };
    }

    // The medical examination of a victim of sexual assault (BNSS s.184): by whom, its exact start and end, with whose
    // consent, who was present for a child (POCSO s.27), what of s.27 a child's examination lacks when the case was found
    // to be a child's only after it, and its report to the investigating officer.
    private static Html Examination(MlcRecord m, Gender patientGender)
    {
        if (m is not { ExaminationStartedAt: { } started, ExaminationEndedAt: { } ended })
        {
            return Html.Empty;
        }

        var attendant = m.AttendantKind switch
        {
            ExaminationAttendant.Parent => "parent",
            ExaminationAttendant.TrustedPerson => "a person the child trusts",
            ExaminationAttendant.WomanNominatedByHead => "a woman nominated by the head of the hospital",
            _ => null,
        };
        var missing = m.MissingSafeguards(patientGender).Select(s => s switch
        {
            PocsoSafeguard.WomanDoctor => "a girl child examined by a woman doctor (s.27(2))",
            _ => "a parent, a trusted person or a woman the head of the hospital nominated present (s.27(3)-(4))",
        }).ToList();
        return Html.Of($"""
            {DocumentParts.Title("Medical examination (BNSS 2023, s.184)")}
            {DocumentParts.Fields([
                ("Examined by", m.ExaminerRegistration is { } reg ? $"{m.ExaminerName} (Reg. {reg})" : m.ExaminerName),
                ("Began", DocumentFormat.DateTime(started)),
                ("Ended", DocumentFormat.DateTime(ended)),
                ("Consent given by", m.ConsentGivenBy),
                ("Present (POCSO s.27)", m.AttendantName is { } name ? $"{name}, {attendant}" : null),
                ("Not met (POCSO s.27)", missing.Count > 0 ? $"Examined before the case was known to be a child's, without {string.Join("; ", missing)}" : null),
                ("Report to the investigating officer", m.ReportForwardedAt is { } at
                    ? $"{DocumentFormat.DateTime(at)}, to {m.InvestigatingOfficer}"
                    : $"Due by {DocumentFormat.DateTime(m.ReportDueAt!.Value)}"),
            ])}
            """);
    }
}

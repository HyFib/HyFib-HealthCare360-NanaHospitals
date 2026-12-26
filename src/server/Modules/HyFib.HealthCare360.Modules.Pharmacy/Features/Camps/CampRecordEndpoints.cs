using System.Globalization;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Services;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.Platform.Settings;
using Microsoft.AspNetCore.Mvc;

namespace HyFib.HealthCare360.Modules.Pharmacy.Features.Camps;

/// <summary>
/// /api/v1/camp-records: the people seen at medical camps, with their vital signs, apart from the camps' medicines
/// (<see cref="CampEndpoints"/>). Health details of people who are not registered patients. Recording them
/// (<c>camps.records.enter</c>) is answered with a number, never with what is on record; seeing, searching and correcting them
/// is <c>camps.records.manage</c>, and reading them is recorded as PHI access. Both are the administration's by default.
/// </summary>
internal static class CampRecordEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/camp-records").WithTags("Camp records").RequireFeature(FeatureKeys.Pharmacy);
        string[] either = [PharmacyPermissions.CampRecordsEnter, PharmacyPermissions.CampRecordsManage];

        group.MapGet("/camps", Camps).RequireAnyPermission(either);
        group.MapGet("/camps/{campId:guid}", Camp).RequireAnyPermission(either);
        group.MapPost("/camps/{campId:guid}/visitors", async (Guid campId, SaveCampVisitorRequest r, CampVisitorService visitors, CancellationToken ct) =>
                (await visitors.RecordAsync(campId, r, ct)).ToCreated(v => $"/api/v1/camp-records/visitors/{v.Id}"))
            .RequirePermission(PharmacyPermissions.CampRecordsEnter).WithValidation<SaveCampVisitorRequest>();

        // Many people at once, from the hospital's Excel format.
        group.MapGet("/camps/{campId:guid}/format", Format).RequirePermission(PharmacyPermissions.CampRecordsManage);
        group.MapPost("/camps/{campId:guid}/uploads", Upload).RequirePermission(PharmacyPermissions.CampRecordsManage)
            // Bearer-token API called by the staff app and HC360 Desktop (no cookie authentication), so antiforgery does not apply.
            .DisableAntiforgery()
            .WithMetadata(new RequestSizeLimitAttribute(CampVisitorFile.MaxBytes + (1024 * 1024)));

        group.MapGet("/visitors", List).RequirePermission(PharmacyPermissions.CampRecordsManage);
        group.MapGet("/visitors/{id:guid}", Get).RequirePermission(PharmacyPermissions.CampRecordsManage);

        // Those who see the camps' people and may open an Aadhaar number in full; both, as either alone shows its last four digits.
        group.MapPost("/visitors/{id:guid}/aadhaar/open", OpenAadhaar)
            .RequirePermission(PharmacyPermissions.CampRecordsManage).RequirePermission(PlatformPermissions.AadhaarOpen)
            .WithValidation<OpenAadhaarRequest>().WithoutStoredResponse();

        // Whoever recorded a person corrects that one, from what they typed: the service refuses them anyone else's.
        group.MapPut("/visitors/{id:guid}", async (Guid id, SaveCampVisitorRequest r, CampVisitorService visitors, CancellationToken ct) =>
                (await visitors.CorrectAsync(id, r, ct)).ToOk())
            .RequireAnyPermission(either).WithValidation<SaveCampVisitorRequest>().RequireVersion();
        group.MapPost("/visitors/{id:guid}/entered-in-error", async (Guid id, CampVisitorErrorRequest r, CampVisitorService visitors, CancellationToken ct) =>
                (await visitors.MarkEnteredInErrorAsync(id, r, ct)).ToNoContent())
            .RequirePermission(PharmacyPermissions.CampRecordsManage).WithValidation<CampVisitorErrorRequest>();
    }

    /// <summary>
    /// The camps to choose from, newest camp day first: for the administration every camp but a cancelled one, which saw nobody;
    /// for whoever only records people, the open ones.
    /// </summary>
    private static async Task<IResult> Camps(
        [AsParameters] PageQuery query, HospitalDbContext db, ICurrentUser currentUser, IPermissionService permissions, CancellationToken ct)
    {
        var seesVisitors = await SeesVisitorsAsync(currentUser, permissions, ct);
        var camps = db.Set<MedicalCamp>().AsNoTracking()
            .Where(c => seesVisitors ? c.Status != MedicalCampStatus.Cancelled : c.Status == MedicalCampStatus.Open);
        return TypedResults.Ok(await ForVisitors(db, camps.OrderByDescending(c => c.CampDate).ThenByDescending(c => c.Number), seesVisitors)
            .ToPagedResultAsync(query.ToRequest(), ct));
    }

    /// <summary>One camp, whatever its state: whoever is recording people when it is closed is told so.</summary>
    private static async Task<IResult> Camp(
        Guid campId, HospitalDbContext db, ICurrentUser currentUser, IPermissionService permissions, CancellationToken ct) =>
        await ForVisitors(db, db.Set<MedicalCamp>().AsNoTracking().Where(c => c.Id == campId), await SeesVisitorsAsync(currentUser, permissions, ct))
            .FirstOrDefaultAsync(ct) is { } camp
            ? TypedResults.Ok(camp)
            : Error.NotFound(nameof(MedicalCamp), campId).ToProblem();

    private static async Task<bool> SeesVisitorsAsync(ICurrentUser currentUser, IPermissionService permissions, CancellationToken ct) =>
        currentUser.UserId is { } me && await permissions.HasPermissionAsync(me, PharmacyPermissions.CampRecordsManage, ct);

    /// <summary>What tells one camp from another; its doctor and how many came only for those who see the visitors.</summary>
    private static IQueryable<CampForVisitors> ForVisitors(HospitalDbContext db, IQueryable<MedicalCamp> camps, bool seesVisitors)
    {
        if (!seesVisitors)
        {
            return camps.Select(c => new CampForVisitors(c.Id, c.Number, c.Name, c.CampDate, c.Place, null, c.Status, null, null));
        }

        var visitors = db.Set<CampVisitor>().Where(v => !v.IsEnteredInError);
        return camps.Select(c => new CampForVisitors(
            c.Id, c.Number, c.Name, c.CampDate, c.Place, c.DoctorName, c.Status,
            visitors.Count(v => v.CampId == c.Id),
            visitors.Count(v => v.CampId == c.Id && v.Temperature == null && v.Pulse == null && v.RespiratoryRate == null && v.SystolicBp == null
                                && v.DiastolicBp == null && v.SpO2 == null && v.HeightCm == null && v.WeightKg == null && v.BloodGlucose == null)));
    }

    /// <summary>The Excel file to fill in for the camp: a sheet with the columns, and one that says what goes in each.</summary>
    private static async Task<IResult> Format(Guid campId, HospitalDbContext db, CancellationToken ct) =>
        await db.Set<MedicalCamp>().AsNoTracking().FirstOrDefaultAsync(c => c.Id == campId, ct) is { } camp
            ? TypedResults.File(CampVisitorFile.Format(camp), CampVisitorFile.ContentType, $"camp-visitors-{camp.Number}.xlsx")
            : Error.NotFound(nameof(MedicalCamp), campId).ToProblem();

    /// <summary>
    /// Multipart <c>file</c> (the filled format, at most 5 MB and 2,000 people) and optional <c>dryRun</c>: true reads the file
    /// and says what would be saved. 200 with the rows to correct, which save nobody; 400 <c>file</c> when it cannot be read or is
    /// another file or camp's; 422 <c>camp.closed</c>. The file itself is not kept.
    /// </summary>
    private static async Task<IResult> Upload(Guid campId, IFormFile? file, [FromForm] bool? dryRun, CampVisitorService visitors, CancellationToken ct)
    {
        if (file is null || file.Length == 0)
        {
            return Error.Field("file", "Choose the filled Excel file.").ToProblem();
        }

        if (file.Length > CampVisitorFile.MaxBytes)
        {
            return Error.Field("file", "The file is larger than 5 MB, more than a camp's list is. Use the format downloaded here, without pictures.").ToProblem();
        }

        using var content = new MemoryStream((int)file.Length);
        await file.CopyToAsync(content, ct);
        return (await visitors.UploadAsync(campId, content.ToArray(), dryRun == true, ct)).ToOk();
    }

    /// <summary>
    /// The people recorded at every camp, the latest camp and person first; those entered in error are left out. The search is a
    /// name, a phone number (either of the person's), the full Aadhaar number, or within one camp the person's number there.
    /// </summary>
    /// <param name="camp">Only the people of this camp.</param>
    /// <param name="withoutVitals">Only those with no vital sign yet.</param>
    /// <param name="pastPeriod">Only those of camps held longer ago than the hospital keeps camp records.</param>
    private static async Task<IResult> List(
        [AsParameters] PageQuery query,
        Guid? camp,
        bool? withoutVitals,
        bool? pastPeriod,
        HospitalDbContext db,
        IFieldProtector protector,
        ISettingsService settings,
        IAuditLogger audit,
        TimeProvider time,
        CancellationToken ct)
    {
        var page = query.ToRequest();
        var years = await RecordRetention.CampYearsAsync(settings, ct);
        var visitors = db.Set<CampVisitor>().AsNoTracking().Where(v => !v.IsEnteredInError && (camp == null || v.CampId == camp));
        if (withoutVitals == true)
        {
            visitors = visitors.Where(v => v.Temperature == null && v.Pulse == null && v.RespiratoryRate == null && v.SystolicBp == null && v.DiastolicBp == null
                                           && v.SpO2 == null && v.HeightCm == null && v.WeightKg == null && v.BloodGlucose == null);
        }

        if (page.SearchTerm is { } term)
        {
            visitors = Search(visitors, term, inOneCamp: camp is not null, protector);
        }

        var rows = visitors.Join(db.Set<MedicalCamp>().AsNoTracking(), v => v.CampId, c => c.Id, (v, c) => new { Visitor = v, Camp = c });
        if (pastPeriod == true)
        {
            var before = time.Today().AddYears(-years);
            rows = rows.Where(r => r.Camp.CampDate < before);
        }

        var result = await rows.OrderByDescending(r => r.Camp.CampDate).ThenByDescending(r => r.Camp.Number).ThenByDescending(r => r.Visitor.SerialNumber)
            .ToPagedResultAsync(page, ct);
        var userIds = result.Items.Select(r => r.Visitor.CreatedBy).OfType<Guid>().Distinct().ToList();
        var users = await db.Set<User>().AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
        if (result.Items.Count > 0)
        {
            await audit.WriteAsync(Viewed(
                camp, string.Create(CultureInfo.InvariantCulture, $"Viewed people recorded at medical camps ({result.Items.Count} shown)"),
                [.. result.Items.Select(r => r.Visitor.Id)]), ct);
        }

        return TypedResults.Ok(result.Map(r =>
        {
            var (v, c) = (r.Visitor, r.Camp);
            return new CampVisitorListItem(
                v.Id, c.Id, c.Number, c.Name, c.CampDate, v.SerialNumber, v.Name, v.AgeYears, v.AgeMonths, Masked(v.Phone), Masked(v.AlternatePhone), v.AadhaarLast4,
                v.HasVitals, v.TemperatureCelsius, v.Pulse, v.RespiratoryRate, v.SystolicBp, v.DiastolicBp, v.SpO2, v.HeightCm, v.WeightKg, v.Bmi, v.BloodGlucose,
                v.GlucoseTiming, v.Flags(c.CampDate), v.MayContact, v.CreatedAt, v.CreatedBy is { } by ? users.GetValueOrDefault(by) : null, CampVisitor.KeepUntil(c.CampDate, years),
                AadhaarInFull: v.AadhaarCipher is not null);
        }));
    }

    private static IQueryable<CampVisitor> Search(IQueryable<CampVisitor> visitors, string term, bool inOneCamp, IFieldProtector protector)
    {
        var like = term.ToLikePattern();
        var phone = Phone.Normalize(term);
        var serial = inOneCamp && int.TryParse(term, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : -1;

        // +91 and a mobile number is twelve digits too, so a number is looked for as both.
        var aadhaar = protector.AadhaarIndexOf(term);
        return visitors.Where(v => v.SerialNumber == serial
                                   || EF.Functions.ILike(v.Name, like, QueryExtensions.LikeEscape)
                                   || (phone != null && (v.Phone == phone || v.AlternatePhone == phone))
                                   || (aadhaar != null && v.AadhaarIndex == aadhaar));
    }

    private static async Task<IResult> Get(Guid id, HospitalDbContext db, ISettingsService settings, IAuditLogger audit, CancellationToken ct)
    {
        var v = await db.Set<CampVisitor>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        var camp = v is null ? null : await db.Set<MedicalCamp>().AsNoTracking().FirstOrDefaultAsync(c => c.Id == v.CampId, ct);
        if (camp is null || v is null)
        {
            return Error.NotFound(nameof(CampVisitor), id).ToProblem();
        }

        await audit.WriteAsync(Viewed(camp.Id, string.Create(CultureInfo.InvariantCulture, $"Viewed No. {v.SerialNumber} of camp {camp.Number}"), [v.Id]), ct);
        return TypedResults.Ok(new CampVisitorDetail(
            v.Id, camp.Id, camp.Number, camp.Name, camp.CampDate, camp.Status, v.SerialNumber, v.Name, v.AgeYears, v.AgeMonths, v.Phone, v.AlternatePhone, v.AadhaarLast4,
            v.Temperature, v.TemperatureUnit, v.Pulse, v.RespiratoryRate, v.SystolicBp, v.DiastolicBp, v.SpO2, v.HeightCm, v.WeightKg, v.Bmi, v.BloodGlucose,
            v.GlucoseTiming, v.Flags(camp.CampDate), v.MayContact, v.IsEnteredInError, v.EnteredInErrorReason,
            CampVisitor.KeepUntil(camp.CampDate, await RecordRetention.CampYearsAsync(settings, ct)), v.Version));
    }

    private static async Task<IResult> OpenAadhaar(Guid id, OpenAadhaarRequest request, HospitalDbContext db, AadhaarOpening opening, CancellationToken ct)
    {
        var visitor = await db.Set<CampVisitor>().AsNoTracking()
            .Join(db.Set<MedicalCamp>(), v => v.CampId, c => c.Id, (v, c) => new { v.Id, v.SerialNumber, v.AadhaarCipher, Camp = c.Number })
            .FirstOrDefaultAsync(v => v.Id == id, ct);
        return visitor is null
            ? Error.NotFound(nameof(CampVisitor), id).ToProblem()
            : (await opening.OpenAsync(visitor.AadhaarCipher,
                new AadhaarHolder(string.Create(CultureInfo.InvariantCulture, $"No. {visitor.SerialNumber} of camp {visitor.Camp}"), nameof(CampVisitor), id, null),
                request.Reason, ct)).ToOk();
    }

    private static string? Masked(string? phone) => phone is null ? null : Phone.Mask(phone);

    /// <summary>Who was shown, by id: the text names no person, and never what was searched for.</summary>
    private static AuditEntry Viewed(Guid? campId, string what, IReadOnlyList<Guid> shown) => new(AuditCategories.PhiAccess, "camps.records.viewed", what)
    {
        EntityType = nameof(MedicalCamp),
        EntityId = campId?.ToString(),
        Details = new { shown },
    };
}

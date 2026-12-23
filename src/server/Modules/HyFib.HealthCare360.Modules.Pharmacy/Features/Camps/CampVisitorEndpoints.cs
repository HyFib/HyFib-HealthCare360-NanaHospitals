using System.Globalization;
using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Services;
using HyFib.HealthCare360.Platform.Identity;

namespace HyFib.HealthCare360.Modules.Pharmacy.Features.Camps;

/// <summary>
/// /api/v1/pharmacy/camps/{campId}/visitors: the people seen at a medical camp, with their vital signs. Health details of
/// people who are not registered patients: every endpoint needs <c>pharmacy.camps.visitors</c>, which whoever runs the camp's
/// medicines does not hold by default, and reading them is recorded as PHI access.
/// </summary>
internal static class CampVisitorEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/pharmacy/camps").WithTags("Pharmacy").RequireFeature(FeatureKeys.Pharmacy);

        group.MapGet("/for-visitors", Camps).RequirePermission(PharmacyPermissions.CampVisitors);
        group.MapGet("/{campId:guid}/for-visitors", Camp).RequirePermission(PharmacyPermissions.CampVisitors);
        group.MapGet("/{campId:guid}/visitors", List).RequirePermission(PharmacyPermissions.CampVisitors);
        group.MapGet("/{campId:guid}/visitors/{id:guid}", Get).RequirePermission(PharmacyPermissions.CampVisitors);
        group.MapPost("/{campId:guid}/visitors", async (Guid campId, SaveCampVisitorRequest r, CampVisitorService visitors, CancellationToken ct) =>
                (await visitors.RecordAsync(campId, r, ct)).ToCreated(v => $"/api/v1/pharmacy/camps/{campId}/visitors/{v.Id}"))
            .RequirePermission(PharmacyPermissions.CampVisitors).WithValidation<SaveCampVisitorRequest>();
        group.MapPut("/{campId:guid}/visitors/{id:guid}", async (Guid campId, Guid id, SaveCampVisitorRequest r, CampVisitorService visitors, CancellationToken ct) =>
                (await visitors.CorrectAsync(campId, id, r, ct)).ToOk())
            .RequirePermission(PharmacyPermissions.CampVisitors).WithValidation<SaveCampVisitorRequest>().RequireVersion();
        group.MapPost("/{campId:guid}/visitors/{id:guid}/entered-in-error",
                async (Guid campId, Guid id, CampVisitorErrorRequest r, CampVisitorService visitors, CancellationToken ct) =>
                    (await visitors.MarkEnteredInErrorAsync(campId, id, r, ct)).ToNoContent())
            .RequirePermission(PharmacyPermissions.CampVisitors).WithValidation<CampVisitorErrorRequest>();
    }

    /// <summary>The camps to choose from, newest camp day first; a cancelled one saw nobody.</summary>
    private static async Task<IResult> Camps([AsParameters] PageQuery query, HospitalDbContext db, CancellationToken ct) =>
        TypedResults.Ok(await ForVisitors(db, db.Set<MedicalCamp>().AsNoTracking().Where(c => c.Status != MedicalCampStatus.Cancelled)
                .OrderByDescending(c => c.CampDate).ThenByDescending(c => c.Number))
            .ToPagedResultAsync(query.ToRequest(), ct));

    private static async Task<IResult> Camp(Guid campId, HospitalDbContext db, CancellationToken ct) =>
        await ForVisitors(db, db.Set<MedicalCamp>().AsNoTracking().Where(c => c.Id == campId)).FirstOrDefaultAsync(ct) is { } camp
            ? TypedResults.Ok(camp)
            : Error.NotFound(nameof(MedicalCamp), campId).ToProblem();

    private static IQueryable<CampForVisitors> ForVisitors(HospitalDbContext db, IQueryable<MedicalCamp> camps)
    {
        var visitors = db.Set<CampVisitor>().Where(v => !v.IsEnteredInError);
        return camps.Select(c => new CampForVisitors(
            c.Id, c.Number, c.Name, c.CampDate, c.Place, c.DoctorName, c.Status,
            visitors.Count(v => v.CampId == c.Id),
            visitors.Count(v => v.CampId == c.Id && v.Temperature == null && v.Pulse == null && v.RespiratoryRate == null && v.SystolicBp == null
                                && v.DiastolicBp == null && v.SpO2 == null && v.HeightCm == null && v.WeightKg == null && v.BloodGlucose == null)));
    }

    /// <summary>The people recorded at the camp, the latest first; those entered in error are left out.</summary>
    /// <param name="withoutVitals">Only those with no vital sign yet.</param>
    private static async Task<IResult> List(
        Guid campId, [AsParameters] PageQuery query, bool? withoutVitals, HospitalDbContext db, IAuditLogger audit, CancellationToken ct)
    {
        var camp = await db.Set<MedicalCamp>().AsNoTracking().FirstOrDefaultAsync(c => c.Id == campId, ct);
        if (camp is null)
        {
            return Error.NotFound(nameof(MedicalCamp), campId).ToProblem();
        }

        var page = query.ToRequest();
        var visitors = db.Set<CampVisitor>().AsNoTracking().Where(v => v.CampId == campId && !v.IsEnteredInError);
        if (withoutVitals == true)
        {
            visitors = visitors.Where(v => v.Temperature == null && v.Pulse == null && v.RespiratoryRate == null && v.SystolicBp == null && v.DiastolicBp == null
                                           && v.SpO2 == null && v.HeightCm == null && v.WeightKg == null && v.BloodGlucose == null);
        }

        if (page.SearchTerm is { } term)
        {
            var like = term.ToLikePattern();
            var phone = Phone.Normalize(term);
            var serial = int.TryParse(term, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : -1;
            visitors = visitors.Where(v => v.SerialNumber == serial || EF.Functions.ILike(v.Name, like, QueryExtensions.LikeEscape) || (phone != null && v.Phone == phone));
        }

        var result = await visitors.OrderByDescending(v => v.SerialNumber).ToPagedResultAsync(page, ct);
        var userIds = result.Items.Select(v => v.CreatedBy).OfType<Guid>().Distinct().ToList();
        var users = await db.Set<User>().AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
        if (result.Items.Count > 0)
        {
            await audit.WriteAsync(Viewed(camp, string.Create(CultureInfo.InvariantCulture, $"Viewed people seen at camp {camp.Number} ({result.Items.Count} shown)"),
                [.. result.Items.Select(v => v.Id)]), ct);
        }

        return TypedResults.Ok(result.Map(v => new CampVisitorListItem(
            v.Id, v.SerialNumber, v.Name, v.AgeYears, v.AgeMonths, v.Phone is { } full ? Phone.Mask(full) : null, v.HasVitals, v.TemperatureCelsius, v.Pulse, v.RespiratoryRate,
            v.SystolicBp, v.DiastolicBp, v.SpO2, v.HeightCm, v.WeightKg, v.Bmi, v.BloodGlucose, v.GlucoseTiming, v.Flags(camp.CampDate), v.CreatedAt,
            v.CreatedBy is { } by ? users.GetValueOrDefault(by) : null)));
    }

    private static async Task<IResult> Get(Guid campId, Guid id, HospitalDbContext db, IAuditLogger audit, CancellationToken ct)
    {
        var camp = await db.Set<MedicalCamp>().AsNoTracking().FirstOrDefaultAsync(c => c.Id == campId, ct);
        var v = await db.Set<CampVisitor>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.CampId == campId, ct);
        if (camp is null || v is null)
        {
            return Error.NotFound(nameof(CampVisitor), id).ToProblem();
        }

        await audit.WriteAsync(Viewed(camp, string.Create(CultureInfo.InvariantCulture, $"Viewed No. {v.SerialNumber} of camp {camp.Number}"), [v.Id]), ct);
        return TypedResults.Ok(new CampVisitorDetail(
            v.Id, v.SerialNumber, v.Name, v.AgeYears, v.AgeMonths, v.Phone, v.Temperature, v.TemperatureUnit, v.Pulse, v.RespiratoryRate, v.SystolicBp, v.DiastolicBp,
            v.SpO2, v.HeightCm, v.WeightKg, v.Bmi, v.BloodGlucose, v.GlucoseTiming, v.Flags(camp.CampDate), v.IsEnteredInError, v.EnteredInErrorReason, v.Version));
    }

    private static AuditEntry Viewed(MedicalCamp camp, string what, IReadOnlyList<Guid> shown) => new(AuditCategories.PhiAccess, "pharmacy.camp_visitors.viewed", what)
    {
        EntityType = nameof(MedicalCamp),
        EntityId = camp.Id.ToString(),
        Details = new { shown },
    };
}

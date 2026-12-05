using FluentValidation;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Http;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace HyFib.HealthCare360.Platform.Documents;

/// <summary>One kind of document in Hospital setup › Print templates, as it was set before templates had variants.</summary>
/// <param name="Papers">The papers to choose from, the usual one first; empty when the paper is fixed.</param>
/// <param name="HospitalWide">The template every facility prints with unless it has its own: its default variant for every facility, the defaults when it has none.</param>
/// <param name="Facility">The signed-in user's facility's own default variant; null when it prints with the hospital-wide one.</param>
/// <param name="HospitalWideVersion">The row version of the hospital-wide default variant; null when it has none.</param>
/// <param name="FacilityVersion">The row version of the facility's own default variant; null when it has none.</param>
public sealed record PrintTemplateItem(
    string Key,
    string Name,
    string Area,
    string Covers,
    IReadOnlyList<DocumentPageSize> Papers,
    bool AllowsPreprinted,
    PrintTemplate HospitalWide,
    PrintTemplate? Facility,
    uint? HospitalWideVersion = null,
    uint? FacilityVersion = null);

/// <param name="FacilityName">The signed-in user's facility, whose own templates <see cref="PrintTemplateItem.Facility"/> shows.</param>
/// <param name="FacilityCount">How many facilities the hospital has: with one, there is no choice between hospital-wide and its own.</param>
public sealed record PrintTemplateList(Guid? FacilityId, string? FacilityName, int FacilityCount, IReadOnlyList<PrintTemplateItem> Templates);

/// <param name="ForThisFacility">True: the signed-in user's facility's own template. False: the hospital-wide one.</param>
/// <param name="Version">
/// The version of the template the change was made to (<see cref="PrintTemplateItem.HospitalWideVersion"/> or
/// <see cref="PrintTemplateItem.FacilityVersion"/>): 409 when someone saved it since (REL-04). Omit it when none was saved.
/// </param>
public sealed record SavePrintTemplateRequest(PrintTemplate? Template, bool ForThisFacility, uint? Version = null);

/// <summary>A template is sent; its rules depend on the kind of document (<see cref="PrintTemplateRules.Problems"/>), named by the route.</summary>
public sealed class SavePrintTemplateRequestValidator : AbstractValidator<SavePrintTemplateRequest>
{
    public SavePrintTemplateRequestValidator() => RuleFor(r => r.Template).NotNull().WithMessage("Send the template.");
}

/// <summary>
/// What the staff app prints its own documents with (80 mm bills and receipts, pharmacy, canteen and store slips): the
/// signed-in user's facility's letterhead, as the server's documents print it, and how each kind of document is printed
/// there.
/// </summary>
/// <param name="Logo">The logo as a data: URI ready to embed; null when the facility has none.</param>
/// <param name="Templates">The default template of every kind in <see cref="PrintTemplateCatalog.All"/>, by key, within the rules.</param>
/// <param name="Types">
/// The default template of every type of document the staff app prints itself (<see cref="PrintTemplateDefinition.PrintedByStaffApp"/>),
/// by key: its own, or its kind's when it has none (TPL-07).
/// </param>
public sealed record PrintLetterheadDto(
    string Name,
    string? LegalName,
    string? Address,
    string? Phone,
    string? Email,
    string? Website,
    string? RegistrationNumber,
    string? NabhNumber,
    string? Gstin,
    string? Pan,
    string? Note,
    string? Logo,
    IReadOnlyDictionary<string, PrintTemplate> Templates,
    IReadOnlyDictionary<string, PrintTemplate>? Types = null);

/// <summary>
/// /api/v1/admin/print-templates (SRS HMS-04): how each kind of document prints, hospital-wide or for one facility, as
/// it was set before templates had variants and versions. It now reads and saves each kind's default variant
/// (<see cref="DocumentTemplateEndpoints"/>): a save is a new version of it, and removing a facility's own takes its
/// default out of use. /api/v1/print/letterhead (UX-09), which every staff member may read, gives the staff app the
/// letterhead and templates for its own prints: the letterhead is on every document the hospital hands out.
/// </summary>
internal static class PrintTemplateEndpoints
{
    public const string AuditAction = "print.template.changed";

    private static readonly Error FacilityRequired = Error.Rule("facility.required", "Select a facility first.");
    private static readonly Error StaffOnly = Error.Forbidden("print.staff_only", "Only hospital staff print with the letterhead.");

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/admin/print-templates").WithTags("Administration").RequirePermission(PlatformPermissions.PrintManage);

        group.MapGet("/", List);
        group.MapPut("/{key}", Save).WithValidation<SavePrintTemplateRequest>().FirstSaveCreates();
        group.MapDelete("/{key}/facility", UseHospitalWide);

        app.MapGet("/api/v1/print/letterhead", Letterhead).WithTags("Documents").RequireAuthorization();
    }

    private static async Task<IResult> Letterhead(DocumentAssets assets, IPrintTemplates templates, ICurrentUser user, CancellationToken ct)
    {
        if (user.IsPatient)
        {
            return StaffOnly.ToProblem();
        }

        var letterhead = await assets.LetterheadAsync(user.FacilityId, ct);
        var kinds = new Dictionary<string, PrintTemplate>(StringComparer.Ordinal);
        foreach (var definition in PrintTemplateCatalog.All)
        {
            kinds[definition.Key] = await templates.GetAsync(definition.Key, user.FacilityId, ct);
        }

        var types = new Dictionary<string, PrintTemplate>(StringComparer.Ordinal);
        foreach (var definition in PrintTemplateCatalog.Types.Where(t => t.PrintedByStaffApp))
        {
            types[definition.Key] = await templates.GetAsync(definition.Key, user.FacilityId, ct);
        }

        return TypedResults.Ok(new PrintLetterheadDto(
            letterhead.Name,
            letterhead.LegalName,
            letterhead.Address,
            letterhead.Phone,
            letterhead.Email,
            letterhead.Website,
            letterhead.RegistrationNumber,
            letterhead.NabhNumber,
            letterhead.Gstin,
            letterhead.Pan,
            letterhead.Note,
            letterhead.Logo?.DataUri,
            kinds,
            types));
    }

    private static async Task<IResult> List(HospitalDbContext db, ICurrentUser user, CancellationToken ct)
    {
        var keys = PrintTemplateCatalog.All.Select(d => d.Key).ToList();
        var defaults = await db.Set<DocumentTemplate>().AsNoTracking()
            .Where(t => keys.Contains(t.DocumentType) && t.IsDefault && t.IsActive && (t.FacilityId == null || t.FacilityId == user.FacilityId))
            .ToListAsync(ct);
        var versionIds = defaults.Select(t => t.CurrentVersionId).OfType<Guid>().ToList();
        var options = await db.Set<DocumentTemplateVersion>().AsNoTracking()
            .Where(v => versionIds.Contains(v.Id))
            .ToDictionaryAsync(v => v.Id, v => v.Options, ct);
        var facilityName = user.FacilityId is { } facilityId
            ? await db.Set<Facility>().AsNoTracking().Where(f => f.Id == facilityId).Select(f => f.Name).FirstOrDefaultAsync(ct)
            : null;
        var facilityCount = await db.Set<Facility>().CountAsync(ct);

        var templates = PrintTemplateCatalog.All.Select(definition =>
        {
            var hospitalWide = defaults.FirstOrDefault(t => t.DocumentType == definition.Key && t.FacilityId == null);
            var own = user.FacilityId is null ? null : defaults.FirstOrDefault(t => t.DocumentType == definition.Key && t.FacilityId == user.FacilityId);
            return new PrintTemplateItem(
                definition.Key, definition.Name, definition.Area, definition.Covers, definition.Papers, definition.AllowsPreprinted,
                Read(definition, hospitalWide, options) ?? PrintTemplateRules.Normalize(definition, PrintTemplate.Default),
                Read(definition, own, options),
                hospitalWide?.Version,
                own?.Version);
        }).ToList();
        return TypedResults.Ok(new PrintTemplateList(user.FacilityId, facilityName, facilityCount, templates));
    }

    /// <summary>
    /// Saves a new version of the kind's default variant, for every facility or the signed-in user's own. When it has none
    /// there yet, its "Standard" variant becomes the default again if it was taken out of use, or one is added.
    /// </summary>
    private static async Task<IResult> Save(
        string key, SavePrintTemplateRequest request, HospitalDbContext db, ICurrentUser user, IAuditLogger audit, TimeProvider time, CancellationToken ct)
    {
        if (PrintTemplateCatalog.Find(key) is not { IsKind: true } definition)
        {
            return Error.NotFound("Print template", key).ToProblem();
        }

        if (DocumentTemplateEndpoints.Problems(definition, request.Template!) is { } invalid)
        {
            return invalid.ToProblem();
        }

        Guid? facilityId = null;
        if (request.ForThisFacility)
        {
            if (user.FacilityId is not { } id)
            {
                return FacilityRequired.ToProblem();
            }

            facilityId = id;
        }

        var variant = await db.Set<DocumentTemplate>()
            .FirstOrDefaultAsync(t => t.DocumentType == key && t.FacilityId == facilityId && t.IsDefault && t.IsActive, ct);
        if (variant is not null)
        {
            db.SetExpectedVersion(variant, request.Version);
        }
        else if (request.Version is not null)
        {
            // The template the change was made to has been taken away since.
            return Error.ConcurrencyConflict.ToProblem();
        }
        else
        {
            variant = await db.Set<DocumentTemplate>()
                .FirstOrDefaultAsync(t => t.DocumentType == key && t.FacilityId == facilityId && t.Name == DocumentTemplateSeeder.StandardName, ct);
            if (variant is null)
            {
                variant = new DocumentTemplate { DocumentType = key, FacilityId = facilityId, Name = DocumentTemplateSeeder.StandardName };
                db.Add(variant);
            }

            variant.IsActive = true;
            variant.IsDefault = true;
        }

        var saved = PrintTemplateRules.Normalize(definition, request.Template!);
        DocumentTemplateEndpoints.AddVersion(db, variant, saved, note: null, user, time);
        audit.Add(new AuditEntry(AuditCategories.Admin, AuditAction,
            $"Changed how {definition.Name.ToLowerInvariant()} print{(facilityId is null ? " hospital-wide" : " at this facility")}")
        {
            EntityType = "PrintTemplate",
            EntityId = key,
            Details = new { facilityId, variant = variant.Id, version = variant.CurrentVersion, template = saved },
        });
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    /// <summary>Takes the facility's own default out of use, so it prints with the hospital-wide one again.</summary>
    private static async Task<IResult> UseHospitalWide(string key, HospitalDbContext db, ICurrentUser user, IAuditLogger audit, CancellationToken ct)
    {
        if (PrintTemplateCatalog.Find(key) is not { IsKind: true } definition)
        {
            return Error.NotFound("Print template", key).ToProblem();
        }

        if (user.FacilityId is not { } facilityId)
        {
            return FacilityRequired.ToProblem();
        }

        var own = await db.Set<DocumentTemplate>()
            .FirstOrDefaultAsync(t => t.DocumentType == key && t.FacilityId == facilityId && t.IsDefault && t.IsActive, ct);
        if (own is not null)
        {
            own.IsDefault = false;
            own.IsActive = false;
            audit.Add(new AuditEntry(AuditCategories.Admin, AuditAction,
                $"{definition.Name} print with the hospital-wide template again at this facility")
            {
                EntityType = "PrintTemplate",
                EntityId = key,
                Details = new { facilityId, hospitalWide = true, variant = own.Id },
            });
            await db.SaveChangesAsync(ct);
        }

        return TypedResults.NoContent();
    }

    /// <summary>The template a default variant prints, within the rules; null when there is no variant.</summary>
    private static PrintTemplate? Read(PrintTemplateDefinition definition, DocumentTemplate? variant, IReadOnlyDictionary<Guid, string> options) =>
        variant is null ? null : PrintTemplateRules.Read(definition, variant.CurrentVersionId is { } id ? options.GetValueOrDefault(id) : null);
}

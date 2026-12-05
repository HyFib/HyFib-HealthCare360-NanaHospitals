using FluentValidation;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Http;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace HyFib.HealthCare360.Platform.Documents;

/// <summary>A variant in a list: its name and where it applies, whether it is the default and in use, and its newest version.</summary>
/// <param name="ForThisFacility">The signed-in user's facility's own; false for every facility's.</param>
/// <param name="Version">The variant's row version (REL-04), sent back with a change to it.</param>
public sealed record DocumentTemplateSummary(
    Guid Id,
    string DocumentType,
    string Name,
    bool ForThisFacility,
    bool IsDefault,
    bool IsActive,
    int CurrentVersion,
    DateTimeOffset UpdatedAt,
    string? UpdatedBy,
    uint Version);

/// <summary>The variant a type of document prints with at the signed-in user's facility when none is chosen.</summary>
/// <param name="DocumentType">The type it is of: the document's own, or its kind's when the type has none of its own.</param>
public sealed record DocumentTemplateSource(Guid Id, string Name, string DocumentType, bool ForThisFacility);

/// <summary>One kind or type of document in Hospital setup › Print templates, with its variants.</summary>
/// <param name="Kind">The kind it falls back to; null for a kind.</param>
/// <param name="PrintsWith">The variant it prints with here when none is chosen; null for the built-in defaults.</param>
public sealed record DocumentTypeDto(
    string Key,
    string Name,
    string Area,
    string Covers,
    string? Kind,
    IReadOnlyList<DocumentPageSize> Papers,
    bool AllowsPreprinted,
    IReadOnlyList<DocumentSection> Sections,
    StatutoryCopies StatutoryCopies,
    bool Registered,
    bool PrintedByStaffApp,
    IReadOnlyList<DocumentTemplateSummary> Variants,
    DocumentTemplateSource? PrintsWith);

/// <param name="FacilityName">The signed-in user's facility, whose own variants the lists show with every facility's.</param>
/// <param name="FacilityCount">How many facilities the hospital has: with one, there is no choice between every facility and its own.</param>
public sealed record DocumentTemplateCatalogDto(Guid? FacilityId, string? FacilityName, int FacilityCount, IReadOnlyList<DocumentTypeDto> Types);

/// <summary>A saved version in a variant's history: who saved it, when, and why.</summary>
public sealed record DocumentTemplateVersionDto(Guid Id, int Number, DateTimeOffset CreatedAt, string? CreatedBy, string? Note);

/// <summary>A variant with what its newest version prints and its history, newest first.</summary>
public sealed record DocumentTemplateDetail(DocumentTemplateSummary Variant, PrintTemplate Template, IReadOnlyList<DocumentTemplateVersionDto> Versions);

/// <summary>One saved version of a variant, with what it printed.</summary>
public sealed record DocumentTemplateVersionDetail(DocumentTemplateVersionDto Version, PrintTemplate Template);

/// <param name="ForThisFacility">True: the signed-in user's facility's own. False: for every facility.</param>
/// <param name="MakeDefault">Documents of the type print with it from now on unless another is chosen.</param>
/// <param name="Note">What it is for, kept with its first version.</param>
public sealed record CreateDocumentTemplateRequest(string Name, bool ForThisFacility, PrintTemplate? Template, bool MakeDefault = false, string? Note = null);

/// <summary>Saves a new version of a variant; the versions before it stay as they were.</summary>
/// <param name="Name">A new name, or null to keep it.</param>
/// <param name="Note">What changed.</param>
/// <param name="Version">The variant's row version as it was loaded (REL-04).</param>
public sealed record SaveDocumentTemplateRequest(string? Name, PrintTemplate? Template, string? Note, uint Version);

/// <summary>Makes a variant the default, deactivates it or puts it back in use.</summary>
/// <param name="Version">The variant's row version as it was loaded (REL-04).</param>
public sealed record ChangeDocumentTemplateRequest(uint Version);

/// <summary>What a template would print, on sample data, before it is saved (TPL-08).</summary>
/// <param name="Reprint">Show it as a reprint of a financial document.</param>
/// <param name="Copy">The copy to show (<see cref="DocumentCopies"/>), or null for the template's copies.</param>
public sealed record PreviewDocumentTemplateRequest(string DocumentType, PrintTemplate? Template, bool Reprint = false, string? Copy = null);

/// <summary>What staff choose from when they print a document (TPL-04).</summary>
/// <param name="Variants">The variants it may print with, its default first; staff are offered a choice when there are two or more.</param>
/// <param name="Copies">The copies it may print; staff are offered a choice when there are two or more.</param>
/// <param name="Registered">A financial document: its first print is the original and later prints are marked as reprints.</param>
public sealed record DocumentTemplateChoices(string DocumentType, string Name, IReadOnlyList<TemplateChoice> Variants, IReadOnlyList<CopyChoice> Copies, bool Registered);

public sealed class CreateDocumentTemplateRequestValidator : AbstractValidator<CreateDocumentTemplateRequest>
{
    public CreateDocumentTemplateRequestValidator()
    {
        RuleFor(r => r.Name).NotEmpty().WithMessage("Name the template.").SafeText(DocumentTemplate.MaxNameLength);
        RuleFor(r => r.Template).NotNull().WithMessage("Send the template.");
        RuleFor(r => r.Note).SafeText(DocumentTemplateVersion.MaxNoteLength);
    }
}

public sealed class SaveDocumentTemplateRequestValidator : AbstractValidator<SaveDocumentTemplateRequest>
{
    public SaveDocumentTemplateRequestValidator()
    {
        RuleFor(r => r.Name).Must(name => name is null || !string.IsNullOrWhiteSpace(name)).WithMessage("Name the template.")
            .SafeText(DocumentTemplate.MaxNameLength);
        RuleFor(r => r.Template).NotNull().WithMessage("Send the template.");
        RuleFor(r => r.Note).SafeText(DocumentTemplateVersion.MaxNoteLength);
        RuleFor(r => r.Version).SeenVersion();
    }
}

public sealed class ChangeDocumentTemplateRequestValidator : AbstractValidator<ChangeDocumentTemplateRequest>
{
    public ChangeDocumentTemplateRequestValidator() => RuleFor(r => r.Version).SeenVersion();
}

public sealed class PreviewDocumentTemplateRequestValidator : AbstractValidator<PreviewDocumentTemplateRequest>
{
    public PreviewDocumentTemplateRequestValidator()
    {
        RuleFor(r => r.DocumentType).NotEmpty().MaximumLength(64);
        RuleFor(r => r.Template).NotNull().WithMessage("Send the template.");
        RuleFor(r => r.Copy).MaximumLength(DocumentCopies.MaxKeyLength);
    }
}

/// <summary>
/// /api/v1/admin/document-templates (TPL-01, TPL-08): the named, versioned variants of how each kind and type of document
/// prints, for every facility or for the signed-in user's own. Each save is a new version; a variant is deactivated,
/// never deleted; one variant of a type is the default of each facility. Changes apply to the next document printed,
/// except reprints of financial documents, which keep to the version their original was printed with.
/// /api/v1/print/templates/{type} tells every member of staff what they may choose from when they print (TPL-04).
/// </summary>
internal static class DocumentTemplateEndpoints
{
    public const string CreatedAction = "print.template.created";
    public const string SavedAction = "print.template.saved";
    public const string DefaultAction = "print.template.default_set";
    public const string DeactivatedAction = "print.template.deactivated";
    public const string ActivatedAction = "print.template.activated";

    private static readonly Error FacilityRequired = Error.Rule("facility.required", "Select a facility first.");
    private static readonly Error StaffOnly = Error.Forbidden("print.staff_only", "Only hospital staff print the hospital's documents.");

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/admin/document-templates").WithTags("Administration").RequirePermission(PlatformPermissions.PrintManage);

        group.MapGet("/", Catalogue);
        group.MapGet("/variants/{id:guid}", Detail);
        group.MapGet("/variants/{id:guid}/versions/{number:int}", VersionDetail);
        group.MapPost("/{type}/variants", Create).WithValidation<CreateDocumentTemplateRequest>();
        group.MapPut("/variants/{id:guid}", Save).WithValidation<SaveDocumentTemplateRequest>();
        group.MapPost("/variants/{id:guid}/default", MakeDefault).WithValidation<ChangeDocumentTemplateRequest>();
        group.MapPost("/variants/{id:guid}/deactivate", Deactivate).WithValidation<ChangeDocumentTemplateRequest>();
        group.MapPost("/variants/{id:guid}/activate", Activate).WithValidation<ChangeDocumentTemplateRequest>();
        group.MapPost("/preview", Preview).WithValidation<PreviewDocumentTemplateRequest>();

        app.MapGet("/api/v1/print/templates/{type}", Choices).WithTags("Documents").RequireAuthorization();
    }

    private static async Task<IResult> Catalogue(HospitalDbContext db, ICurrentUser user, CancellationToken ct)
    {
        var variants = await db.Set<DocumentTemplate>().AsNoTracking()
            .Where(t => t.FacilityId == null || t.FacilityId == user.FacilityId)
            .ToListAsync(ct);
        var names = await UserNamesAsync(db, variants.Select(v => v.UpdatedBy ?? v.CreatedBy), ct);
        var facilityName = user.FacilityId is { } facilityId
            ? await db.Set<Facility>().AsNoTracking().Where(f => f.Id == facilityId).Select(f => f.Name).FirstOrDefaultAsync(ct)
            : null;
        var facilityCount = await db.Set<Facility>().CountAsync(ct);
        var candidates = variants.Select(ToVariant).ToList();

        var types = PrintTemplateCatalog.Everything.Select(definition =>
        {
            var printsWith = TemplateResolution.Default(definition, user.FacilityId, candidates);
            return new DocumentTypeDto(
                definition.Key, definition.Name, definition.Area, definition.Covers, definition.Kind, definition.Papers, definition.AllowsPreprinted,
                definition.Sections, definition.StatutoryCopies, definition.Registered, definition.PrintedByStaffApp,
                [.. variants.Where(v => v.DocumentType == definition.Key)
                    .OrderBy(v => v.IsActive ? 0 : 1).ThenBy(v => v.IsDefault ? 0 : 1).ThenBy(v => v.FacilityId is null ? 1 : 0).ThenBy(v => v.Name, StringComparer.CurrentCultureIgnoreCase)
                    .Select(v => Summary(v, names))],
                printsWith is null ? null : new DocumentTemplateSource(printsWith.Id, printsWith.Name, printsWith.DocumentType, printsWith.FacilityId is not null));
        }).ToList();
        return TypedResults.Ok(new DocumentTemplateCatalogDto(user.FacilityId, facilityName, facilityCount, types));
    }

    private static async Task<IResult> Detail(Guid id, HospitalDbContext db, ICurrentUser user, CancellationToken ct)
    {
        var variant = await db.Set<DocumentTemplate>().AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, ct);
        return variant is null || !Visible(variant, user)
            ? Error.NotFound("Document template", id).ToProblem()
            : TypedResults.Ok(await DetailAsync(db, variant, ct));
    }

    private static async Task<IResult> VersionDetail(Guid id, int number, HospitalDbContext db, ICurrentUser user, CancellationToken ct)
    {
        var variant = await db.Set<DocumentTemplate>().AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, ct);
        var version = variant is null || !Visible(variant, user)
            ? null
            : await db.Set<DocumentTemplateVersion>().AsNoTracking().FirstOrDefaultAsync(v => v.TemplateId == id && v.Number == number, ct);
        if (variant is null || version is null || PrintTemplateCatalog.Find(variant.DocumentType) is not { } definition)
        {
            return Error.NotFound("Template version", number).ToProblem();
        }

        var names = await UserNamesAsync(db, [version.CreatedBy], ct);
        return TypedResults.Ok(new DocumentTemplateVersionDetail(VersionDto(version, names), PrintTemplateRules.Read(definition, version.Options)));
    }

    private static async Task<IResult> Create(
        string type, CreateDocumentTemplateRequest request, HospitalDbContext db, ICurrentUser user, IAuditLogger audit, TimeProvider time, CancellationToken ct)
    {
        if (PrintTemplateCatalog.Find(type) is not { } definition)
        {
            return Error.NotFound("Document type", type).ToProblem();
        }

        if (Problems(definition, request.Template!) is { } invalid)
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

        var name = request.Name.Trim();
        if (await db.Set<DocumentTemplate>().AnyAsync(t => t.DocumentType == type && t.FacilityId == facilityId && t.Name == name, ct))
        {
            return NameTaken(name).ToProblem();
        }

        var template = PrintTemplateRules.Normalize(definition, request.Template!);
        var variant = new DocumentTemplate { DocumentType = type, FacilityId = facilityId, Name = name };
        await using var transaction = request.MakeDefault ? await db.Database.BeginTransactionAsync(ct) : null;
        if (request.MakeDefault)
        {
            await TakeDefaultAsync(db, variant, ct);
        }

        var version = AddVersion(db, variant, template, request.Note, user, time);
        db.Add(variant);
        audit.Add(Entry(CreatedAction, $"Added the print template \"{name}\" for {definition.Name.ToLowerInvariant()}{Where(facilityId)}", variant, new
        {
            variant.DocumentType,
            facilityId,
            isDefault = variant.IsDefault,
            version = version.Number,
            template,
            note = version.Note,
        }));
        await db.SaveChangesAsync(ct);
        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
        }

        return TypedResults.Created($"/api/v1/admin/document-templates/variants/{variant.Id}", await DetailAsync(db, variant, ct));
    }

    private static async Task<IResult> Save(
        Guid id, SaveDocumentTemplateRequest request, HospitalDbContext db, ICurrentUser user, IAuditLogger audit, TimeProvider time, CancellationToken ct)
    {
        var variant = await db.Set<DocumentTemplate>().FirstOrDefaultAsync(t => t.Id == id, ct);
        if (variant is null || !Visible(variant, user) || PrintTemplateCatalog.Find(variant.DocumentType) is not { } definition)
        {
            return Error.NotFound("Document template", id).ToProblem();
        }

        if (Problems(definition, request.Template!) is { } invalid)
        {
            return invalid.ToProblem();
        }

        db.GuardVersion(variant, request.Version);
        var name = request.Name?.Trim();
        if (name is not null && name != variant.Name)
        {
            if (await db.Set<DocumentTemplate>().AnyAsync(t => t.Id != id && t.DocumentType == variant.DocumentType && t.FacilityId == variant.FacilityId && t.Name == name, ct))
            {
                return NameTaken(name).ToProblem();
            }

            variant.Name = name;
        }

        var template = PrintTemplateRules.Normalize(definition, request.Template!);
        var version = AddVersion(db, variant, template, request.Note, user, time);
        audit.Add(Entry(SavedAction, $"Saved version {version.Number} of the print template \"{variant.Name}\" for {definition.Name.ToLowerInvariant()}{Where(variant.FacilityId)}", variant, new
        {
            variant.DocumentType,
            variant.FacilityId,
            version = version.Number,
            template,
            note = version.Note,
        }));
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(await DetailAsync(db, variant, ct));
    }

    private static async Task<IResult> MakeDefault(
        Guid id, ChangeDocumentTemplateRequest request, HospitalDbContext db, ICurrentUser user, IAuditLogger audit, CancellationToken ct)
    {
        var variant = await db.Set<DocumentTemplate>().FirstOrDefaultAsync(t => t.Id == id, ct);
        if (variant is null || !Visible(variant, user) || PrintTemplateCatalog.Find(variant.DocumentType) is not { } definition)
        {
            return Error.NotFound("Document template", id).ToProblem();
        }

        if (!variant.IsActive)
        {
            return Error.Rule("document_template.inactive", "Put the template back in use before making it the default.").ToProblem();
        }

        db.GuardVersion(variant, request.Version);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!variant.IsDefault)
        {
            await TakeDefaultAsync(db, variant, ct);
            audit.Add(Entry(DefaultAction, $"{definition.Name} print with \"{variant.Name}\"{Where(variant.FacilityId)} unless another template is chosen", variant, new
            {
                variant.DocumentType,
                variant.FacilityId,
            }));
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return TypedResults.Ok(await DetailAsync(db, variant, ct));
    }

    /// <summary>
    /// Takes a variant out of use: it is no longer offered, and when it was the default, documents fall back to the next
    /// template that applies (every facility's, then their kind's). Its versions stay, and reprints of documents issued
    /// with one still print with it.
    /// </summary>
    private static async Task<IResult> Deactivate(
        Guid id, ChangeDocumentTemplateRequest request, HospitalDbContext db, ICurrentUser user, IAuditLogger audit, CancellationToken ct)
    {
        var variant = await db.Set<DocumentTemplate>().FirstOrDefaultAsync(t => t.Id == id, ct);
        if (variant is null || !Visible(variant, user) || PrintTemplateCatalog.Find(variant.DocumentType) is not { } definition)
        {
            return Error.NotFound("Document template", id).ToProblem();
        }

        db.GuardVersion(variant, request.Version);
        if (variant.IsActive)
        {
            var wasDefault = variant.IsDefault;
            variant.IsActive = false;
            variant.IsDefault = false;
            audit.Add(Entry(DeactivatedAction, $"Took the print template \"{variant.Name}\" for {definition.Name.ToLowerInvariant()}{Where(variant.FacilityId)} out of use", variant, new
            {
                variant.DocumentType,
                variant.FacilityId,
                wasDefault,
            }));
        }

        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(await DetailAsync(db, variant, ct));
    }

    private static async Task<IResult> Activate(
        Guid id, ChangeDocumentTemplateRequest request, HospitalDbContext db, ICurrentUser user, IAuditLogger audit, CancellationToken ct)
    {
        var variant = await db.Set<DocumentTemplate>().FirstOrDefaultAsync(t => t.Id == id, ct);
        if (variant is null || !Visible(variant, user) || PrintTemplateCatalog.Find(variant.DocumentType) is not { } definition)
        {
            return Error.NotFound("Document template", id).ToProblem();
        }

        db.GuardVersion(variant, request.Version);
        if (!variant.IsActive)
        {
            variant.IsActive = true;
            audit.Add(Entry(ActivatedAction, $"Put the print template \"{variant.Name}\" for {definition.Name.ToLowerInvariant()}{Where(variant.FacilityId)} back in use", variant, new
            {
                variant.DocumentType,
                variant.FacilityId,
            }));
        }

        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(await DetailAsync(db, variant, ct));
    }

    /// <summary>The template on sample data, as the server prints it: letterhead, paper, margins, sections, copies and reprint marks.</summary>
    private static async Task<IResult> Preview(PreviewDocumentTemplateRequest request, DocumentAssets assets, ICurrentUser user, TimeProvider time, CancellationToken ct)
    {
        if (PrintTemplateCatalog.Find(request.DocumentType) is not { } definition)
        {
            return Error.NotFound("Document type", request.DocumentType).ToProblem();
        }

        if (Problems(definition, request.Template!) is { } invalid)
        {
            return invalid.ToProblem();
        }

        var template = PrintTemplateRules.Normalize(definition, request.Template!);
        var copies = DocumentCopies.Choose(definition, template, request.Copy);
        if (copies.IsFailure)
        {
            return copies.Error!.ToProblem();
        }

        var status = !definition.Registered ? CopyStatus.Unregistered : request.Reprint ? CopyStatus.Reprint : CopyStatus.Original;
        var letterhead = await assets.LetterheadAsync(user.FacilityId, ct);
        letterhead = letterhead with { Logo = template.ShowLogo ? letterhead.Logo : null, Template = template };
        var now = time.GetUtcNow();
        var document = TemplatePreview.Build(definition, letterhead, template) with
        {
            Copies = DocumentCopies.Labels(copies.Value, status, template),
            Reprint = status == CopyStatus.Reprint ? new DocumentReprint(2, now.AddDays(-3), now, template.Watermark, "Sample User") : null,
        };
        return TypedResults.Ok(document.ToDto());
    }

    /// <summary>What staff may choose from when they print a document of <paramref name="type"/> at their facility.</summary>
    private static async Task<IResult> Choices(string type, IDocumentTemplates templates, ICurrentUser user, CancellationToken ct)
    {
        if (user.IsPatient)
        {
            return StaffOnly.ToProblem();
        }

        if (PrintTemplateCatalog.Find(type) is not { } definition)
        {
            return Error.NotFound("Document type", type).ToProblem();
        }

        var variants = await templates.ChoicesAsync(type, user.FacilityId, ct);
        var template = (await templates.ResolveAsync(type, user.FacilityId, variantId: null, ct)).Value.Template;
        return TypedResults.Ok(new DocumentTemplateChoices(
            definition.Key, definition.Name, variants, DocumentCopies.Available(definition, template), definition.Registered));
    }

    private static async Task<DocumentTemplateDetail> DetailAsync(HospitalDbContext db, DocumentTemplate variant, CancellationToken ct)
    {
        var versions = await db.Set<DocumentTemplateVersion>().AsNoTracking()
            .Where(v => v.TemplateId == variant.Id)
            .OrderByDescending(v => v.Number)
            .ToListAsync(ct);
        var names = await UserNamesAsync(db, versions.Select(v => v.CreatedBy).Append(variant.UpdatedBy ?? variant.CreatedBy), ct);
        var definition = PrintTemplateCatalog.Find(variant.DocumentType)!;
        var current = versions.FirstOrDefault(v => v.Id == variant.CurrentVersionId) ?? versions.FirstOrDefault();
        return new DocumentTemplateDetail(
            Summary(variant, names),
            PrintTemplateRules.Read(definition, current?.Options),
            [.. versions.Select(v => VersionDto(v, names))]);
    }

    /// <summary>
    /// Adds the next version of <paramref name="variant"/> with <paramref name="template"/> (already within the rules), and
    /// makes it the one the variant prints.
    /// </summary>
    internal static DocumentTemplateVersion AddVersion(
        HospitalDbContext db, DocumentTemplate variant, PrintTemplate template, string? note, ICurrentUser user, TimeProvider time)
    {
        var version = new DocumentTemplateVersion
        {
            TemplateId = variant.Id,
            Number = variant.CurrentVersion + 1,
            Options = PrintTemplateRules.Write(template),
            Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim(),
            CreatedAt = time.GetUtcNow(),
            CreatedBy = user.UserId,
        };
        variant.CurrentVersion = version.Number;
        variant.CurrentVersionId = version.Id;
        db.Add(version);
        return version;
    }

    /// <summary>Makes <paramref name="variant"/> the default of its type where it applies, in place of the one that was.</summary>
    internal static async Task TakeDefaultAsync(HospitalDbContext db, DocumentTemplate variant, CancellationToken ct)
    {
        var previous = await db.Set<DocumentTemplate>()
            .Where(t => t.Id != variant.Id && t.DocumentType == variant.DocumentType && t.FacilityId == variant.FacilityId && t.IsDefault)
            .ToListAsync(ct);
        foreach (var other in previous)
        {
            other.IsDefault = false;
        }

        // The partial unique index allows one default at a time, and the database checks it row by row: the old default
        // gives way in a statement of its own before the new one takes over.
        if (previous.Count > 0)
        {
            await db.SaveChangesAsync(ct);
        }

        variant.IsDefault = true;
    }

    /// <summary>What is wrong with a template sent for <paramref name="definition"/>, as a 400 that names the fields; null when it may be saved.</summary>
    internal static Error? Problems(PrintTemplateDefinition definition, PrintTemplate template)
    {
        var problems = PrintTemplateRules.Problems(definition, template);
        if (problems.Count == 0)
        {
            return null;
        }

        var fields = problems.GroupBy(p => p.Field).ToDictionary(g => g.Key, g => g.Select(p => p.Message).ToArray());
        return Error.Validation("validation", problems[0].Message, fields);
    }

    private static Error NameTaken(string name) =>
        Error.Conflict("document_template.name_taken", $"These documents already have a template called \"{name}\" here. Choose another name.");

    private static bool Visible(DocumentTemplate variant, ICurrentUser user) => variant.FacilityId is null || variant.FacilityId == user.FacilityId;

    private static string Where(Guid? facilityId) => facilityId is null ? " for every facility" : " at this facility";

    private static AuditEntry Entry(string action, string summary, DocumentTemplate variant, object details) =>
        new(AuditCategories.Admin, action, summary)
        {
            EntityType = nameof(DocumentTemplate),
            EntityId = variant.Id.ToString(),
            Details = details,
        };

    private static TemplateVariant ToVariant(DocumentTemplate t) => new(t.Id, t.DocumentType, t.FacilityId, t.Name, t.IsDefault, t.IsActive, t.CurrentVersionId);

    private static DocumentTemplateSummary Summary(DocumentTemplate t, IReadOnlyDictionary<Guid, string> names) => new(
        t.Id, t.DocumentType, t.Name, t.FacilityId is not null, t.IsDefault, t.IsActive, t.CurrentVersion, t.UpdatedAt ?? t.CreatedAt,
        (t.UpdatedBy ?? t.CreatedBy) is { } by ? names.GetValueOrDefault(by) : null, t.Version);

    private static DocumentTemplateVersionDto VersionDto(DocumentTemplateVersion v, IReadOnlyDictionary<Guid, string> names) =>
        new(v.Id, v.Number, v.CreatedAt, v.CreatedBy is { } by ? names.GetValueOrDefault(by) : null, v.Note);

    private static async Task<IReadOnlyDictionary<Guid, string>> UserNamesAsync(HospitalDbContext db, IEnumerable<Guid?> ids, CancellationToken ct)
    {
        var wanted = ids.OfType<Guid>().Distinct().ToList();
        return wanted.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.Set<User>().AsNoTracking().Where(u => wanted.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
    }
}

using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Settings;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HyFib.HealthCare360.Platform.Documents;

/// <summary>
/// A named variant of how one kind or type of document prints (TPL-01): "Standard", "Pre-printed stationery", "Office
/// copy"; for every facility, or for one. What it prints is its newest version (<see cref="DocumentTemplateVersion"/>):
/// each save adds a version and never changes one. A variant is deactivated, never deleted, so the versions documents
/// were issued with stay. Of the active variants of a type, at most one is the default of each facility, and one is the
/// default of every facility.
/// </summary>
public sealed class DocumentTemplate : AuditableEntity
{
    public const int MaxNameLength = 100;

    /// <summary>The kind or type of document (<see cref="PrintTemplateCatalog"/>).</summary>
    public string DocumentType { get; set; } = string.Empty;

    /// <summary>The facility it is for; null for every facility.</summary>
    public Guid? FacilityId { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>Documents of its type print with it unless another variant is chosen. Only an active variant is a default.</summary>
    public bool IsDefault { get; set; }

    public bool IsActive { get; set; } = true;

    /// <summary>The number of its newest version, the one it prints.</summary>
    public int CurrentVersion { get; set; }

    public Guid? CurrentVersionId { get; set; }
}

/// <summary>
/// One saved version of a template variant: the options as they were saved, by whom and when, and why if they said. The
/// database refuses to change or delete a version, so a document issued with one prints the same when it is printed again
/// (TPL-03), and the history of a template is complete.
/// </summary>
[Audited]
public sealed class DocumentTemplateVersion : Entity
{
    public const int MaxNoteLength = 200;

    public Guid TemplateId { get; set; }

    /// <summary>1 for the first version of its variant, then 2, 3 and on.</summary>
    public int Number { get; set; }

    /// <summary>The options as JSON in words (<see cref="PrintTemplateRules.Write"/>), within the rules when saved.</summary>
    public string Options { get; set; } = "{}";

    /// <summary>What changed, as the administrator put it.</summary>
    public string? Note { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public Guid? CreatedBy { get; set; }
}

internal sealed class DocumentTemplateConfiguration : IEntityTypeConfiguration<DocumentTemplate>
{
    public void Configure(EntityTypeBuilder<DocumentTemplate> b)
    {
        b.ToTable("document_templates", "platform");
        b.Property(x => x.DocumentType).HasMaxLength(64);
        b.Property(x => x.Name).HasMaxLength(DocumentTemplate.MaxNameLength);
        b.HasIndex(x => new { x.DocumentType, x.FacilityId, x.Name }).IsUnique().AreNullsDistinct(false);

        // One default of a type for each facility, and one for every facility.
        b.HasIndex(x => new { x.DocumentType, x.FacilityId }).IsUnique().AreNullsDistinct(false).HasFilter("is_default");
    }
}

internal sealed class DocumentTemplateVersionConfiguration : IEntityTypeConfiguration<DocumentTemplateVersion>
{
    public void Configure(EntityTypeBuilder<DocumentTemplateVersion> b)
    {
        b.ToTable("document_template_versions", "platform");
        b.Property(x => x.Options).HasColumnType("jsonb");
        b.Property(x => x.Note).HasMaxLength(DocumentTemplateVersion.MaxNoteLength);
        b.HasIndex(x => new { x.TemplateId, x.Number }).IsUnique();
        b.HasOne<DocumentTemplate>().WithMany().HasForeignKey(x => x.TemplateId).OnDelete(DeleteBehavior.Restrict);
    }
}

/// <summary>The template a document prints with, and where it came from.</summary>
/// <param name="Definition">The type of document it was found for; <see cref="Template"/> keeps to that type's rules.</param>
/// <param name="VariantId">The variant; null for the built-in defaults.</param>
/// <param name="VersionId">The version printed; null for the built-in defaults.</param>
public sealed record ResolvedTemplate(
    PrintTemplateDefinition Definition,
    PrintTemplate Template,
    Guid? VariantId = null,
    string? VariantName = null,
    Guid? VersionId = null,
    int? VersionNumber = null)
{
    /// <summary>The built-in defaults, for a type no variant applies to.</summary>
    public static ResolvedTemplate BuiltIn(PrintTemplateDefinition definition) =>
        new(definition, PrintTemplateRules.Normalize(definition, PrintTemplate.Default));
}

/// <summary>A variant as finding a document's template sees it.</summary>
public sealed record TemplateVariant(Guid Id, string DocumentType, Guid? FacilityId, string Name, bool IsDefault, bool IsActive, Guid? CurrentVersionId);

/// <summary>
/// Which variant a document prints with (TPL-01, TPL-07). A type falls back to its kind: a document prints with the
/// default variant of its type at its facility, else its type's default for every facility, else its kind's default at
/// the facility, else its kind's for every facility, else the built-in defaults. A variant staff choose must be active,
/// of the type or its kind, and for the facility or for every facility.
/// </summary>
public static class TemplateResolution
{
    /// <summary>The variants a document of <paramref name="definition"/> may print with at the facility, its default first, then in the order they are looked for.</summary>
    public static IReadOnlyList<TemplateVariant> Applicable(PrintTemplateDefinition definition, Guid? facilityId, IEnumerable<TemplateVariant> variants)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(variants);
        var applicable = variants.Where(v => Applies(definition, facilityId, v)).ToList();
        var chosen = Default(definition, facilityId, applicable);
        return [.. applicable.OrderBy(v => v.Id == chosen?.Id ? 0 : 1).ThenBy(v => Rank(definition, facilityId, v)).ThenBy(v => v.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>The variant a document of <paramref name="definition"/> prints with at the facility when none is chosen; null for the built-in defaults.</summary>
    public static TemplateVariant? Default(PrintTemplateDefinition definition, Guid? facilityId, IEnumerable<TemplateVariant> variants)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(variants);
        return variants.Where(v => v.IsDefault && Applies(definition, facilityId, v)).OrderBy(v => Rank(definition, facilityId, v)).FirstOrDefault();
    }

    /// <summary>Whether a document of <paramref name="definition"/> at the facility may print with <paramref name="variant"/>.</summary>
    public static bool Applies(PrintTemplateDefinition definition, Guid? facilityId, TemplateVariant variant)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(variant);
        return variant.IsActive
            && (variant.DocumentType == definition.Key || (definition.Kind is { } kind && variant.DocumentType == kind))
            && (variant.FacilityId is null || variant.FacilityId == facilityId);
    }

    // The type's own before its kind's, and the facility's own before every facility's.
    private static int Rank(PrintTemplateDefinition definition, Guid? facilityId, TemplateVariant variant) =>
        (variant.DocumentType == definition.Key ? 0 : 2) + (variant.FacilityId is { } id && id == facilityId ? 0 : 1);
}

/// <summary>A variant staff may choose when they print (TPL-04).</summary>
/// <param name="IsDefault">The one documents print with when none is chosen.</param>
/// <param name="ForThisFacility">The facility's own, rather than every facility's.</param>
public sealed record TemplateChoice(Guid Id, string Name, string DocumentType, bool IsDefault, bool ForThisFacility);

/// <summary>Finds the template each document prints with (TPL-01, TPL-04, TPL-07).</summary>
public interface IDocumentTemplates
{
    /// <summary>
    /// The template a document of <paramref name="type"/> prints with at the facility: the variant chosen, or else its
    /// default (<see cref="TemplateResolution"/>), within the type's rules. A chosen variant that does not exist is 404; one
    /// the document may not print with (inactive, of another type, or another facility's) is 422.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="type"/> is not in <see cref="PrintTemplateCatalog"/>.</exception>
    Task<Result<ResolvedTemplate>> ResolveAsync(string type, Guid? facilityId, Guid? variantId, CancellationToken cancellationToken);

    /// <summary>
    /// The version a document was issued with, within the rules of <paramref name="type"/> (a reprint prints with it,
    /// whatever has changed since: TPL-03); the built-in defaults when <paramref name="versionId"/> is null.
    /// </summary>
    Task<ResolvedTemplate> VersionAsync(string type, Guid? versionId, CancellationToken cancellationToken);

    /// <summary>The variants staff may choose for a document of <paramref name="type"/> at the facility, its default first.</summary>
    Task<IReadOnlyList<TemplateChoice>> ChoicesAsync(string type, Guid? facilityId, CancellationToken cancellationToken);
}

internal sealed class DocumentTemplates(HospitalDbContext db) : IDocumentTemplates, IPrintTemplates
{
    public static readonly Error NotApplicable = Error.Rule(
        "document.template_not_applicable",
        "These documents cannot print with that template here: it is not in use, or it is for other documents or another facility. Choose another, or print with the usual one.");

    public async Task<PrintTemplate> GetAsync(string key, Guid? facilityId, CancellationToken cancellationToken) =>
        (await ResolveAsync(key, facilityId, variantId: null, cancellationToken)).Value.Template;

    public async Task<Result<ResolvedTemplate>> ResolveAsync(string type, Guid? facilityId, Guid? variantId, CancellationToken cancellationToken)
    {
        var definition = Definition(type);
        TemplateVariant? variant;
        if (variantId is { } id)
        {
            variant = await Variants().Where(t => t.Id == id).Select(Projection).FirstOrDefaultAsync(cancellationToken);
            if (variant is null)
            {
                return Error.NotFound("Document template", id);
            }

            if (!TemplateResolution.Applies(definition, facilityId, variant))
            {
                return NotApplicable;
            }
        }
        else
        {
            variant = TemplateResolution.Default(definition, facilityId, await CandidatesAsync(definition, facilityId, cancellationToken));
        }

        return variant?.CurrentVersionId is { } versionId
            ? await ReadAsync(definition, versionId, cancellationToken) ?? ResolvedTemplate.BuiltIn(definition)
            : ResolvedTemplate.BuiltIn(definition);
    }

    public async Task<ResolvedTemplate> VersionAsync(string type, Guid? versionId, CancellationToken cancellationToken)
    {
        var definition = Definition(type);
        return versionId is { } id
            ? await ReadAsync(definition, id, cancellationToken) ?? ResolvedTemplate.BuiltIn(definition)
            : ResolvedTemplate.BuiltIn(definition);
    }

    public async Task<IReadOnlyList<TemplateChoice>> ChoicesAsync(string type, Guid? facilityId, CancellationToken cancellationToken)
    {
        var definition = Definition(type);
        var applicable = TemplateResolution.Applicable(definition, facilityId, await CandidatesAsync(definition, facilityId, cancellationToken));
        var chosen = TemplateResolution.Default(definition, facilityId, applicable);
        return [.. applicable.Select(v => new TemplateChoice(v.Id, v.Name, v.DocumentType, v.Id == chosen?.Id, v.FacilityId is not null))];
    }

    private static PrintTemplateDefinition Definition(string type) =>
        PrintTemplateCatalog.Find(type) ?? throw new ArgumentException($"There is no print template '{type}'.", nameof(type));

    private IQueryable<DocumentTemplate> Variants() => db.Set<DocumentTemplate>().AsNoTracking();

    private static readonly System.Linq.Expressions.Expression<Func<DocumentTemplate, TemplateVariant>> Projection =
        t => new TemplateVariant(t.Id, t.DocumentType, t.FacilityId, t.Name, t.IsDefault, t.IsActive, t.CurrentVersionId);

    private async Task<List<TemplateVariant>> CandidatesAsync(PrintTemplateDefinition definition, Guid? facilityId, CancellationToken cancellationToken)
    {
        var kind = definition.Kind ?? definition.Key;
        return await Variants()
            .Where(t => t.IsActive && (t.DocumentType == definition.Key || t.DocumentType == kind) && (t.FacilityId == null || t.FacilityId == facilityId))
            .Select(Projection)
            .ToListAsync(cancellationToken);
    }

    private async Task<ResolvedTemplate?> ReadAsync(PrintTemplateDefinition definition, Guid versionId, CancellationToken cancellationToken)
    {
        var version = await db.Set<DocumentTemplateVersion>().AsNoTracking()
            .Where(v => v.Id == versionId)
            .Join(db.Set<DocumentTemplate>(), v => v.TemplateId, t => t.Id, (v, t) => new { v.Id, v.Number, v.Options, t.Name, TemplateId = t.Id })
            .FirstOrDefaultAsync(cancellationToken);
        return version is null
            ? null
            : new ResolvedTemplate(definition, PrintTemplateRules.Read(definition, version.Options), version.TemplateId, version.Name, version.Id, version.Number);
    }
}

/// <summary>
/// Gives every kind of document the default variant it prints with (TPL-01), named "Standard". On the upgrade to template
/// variants, the template each kind was kept in as a setting (<c>print.{key}</c>, hospital-wide and each facility's own) is
/// its first version, so every document prints as it did before. A kind that has had a variant there is left alone, even
/// when an administrator has deactivated them all since.
/// </summary>
internal sealed class DocumentTemplateSeeder(PrintTemplates settings, TimeProvider time) : ISeeder
{
    public const string StandardName = "Standard";

    public int Order => 25;

    public async Task SeedAsync(HospitalDbContext db, CancellationToken cancellationToken)
    {
        var seeded = await db.Set<DocumentTemplate>().IgnoreQueryFilters()
            .Select(t => new { t.DocumentType, t.FacilityId })
            .Distinct()
            .ToListAsync(cancellationToken);
        var kinds = PrintTemplateCatalog.All.Select(d => PrintTemplateCatalog.SettingKey(d.Key)).ToList();
        var facilitySettings = await db.Set<SystemSetting>().AsNoTracking()
            .Where(s => kinds.Contains(s.Key) && s.FacilityId != null)
            .Select(s => new { s.Key, s.FacilityId })
            .ToListAsync(cancellationToken);

        foreach (var kind in PrintTemplateCatalog.All)
        {
            var facilities = facilitySettings.Where(s => s.Key == PrintTemplateCatalog.SettingKey(kind.Key)).Select(s => s.FacilityId);
            foreach (var facilityId in facilities.Prepend(null))
            {
                if (!seeded.Any(s => s.DocumentType == kind.Key && s.FacilityId == facilityId))
                {
                    Add(db, kind, facilityId, await settings.GetAsync(kind.Key, facilityId, cancellationToken));
                }
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private void Add(HospitalDbContext db, PrintTemplateDefinition kind, Guid? facilityId, PrintTemplate template)
    {
        var variant = new DocumentTemplate { DocumentType = kind.Key, FacilityId = facilityId, Name = StandardName, IsDefault = true, CurrentVersion = 1 };
        var version = new DocumentTemplateVersion
        {
            TemplateId = variant.Id,
            Number = 1,
            Options = PrintTemplateRules.Write(PrintTemplateRules.Normalize(kind, template)),
            Note = "As the documents printed before templates had versions.",
            CreatedAt = time.GetUtcNow(),
        };
        variant.CurrentVersionId = version.Id;
        db.Add(variant);
        db.Add(version);
    }
}

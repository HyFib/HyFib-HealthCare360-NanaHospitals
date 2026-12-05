using System.Security.Cryptography;
using System.Text;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Http;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace HyFib.HealthCare360.Platform.Documents;

/// <summary>
/// What staff chose when they print a document (TPL-04), read from the query string of every document and PDF endpoint
/// (<c>[AsParameters]</c>): <c>?template=</c> a template variant (<see cref="TemplateChoice"/>) and <c>?copy=</c> the copy
/// to print (<see cref="CopyChoice"/>: <c>recipient</c>, <c>transporter</c>, <c>supplier</c>, a copy's number, or
/// <c>all</c>). Both may be left out: the document's default template, and the copies that template makes.
/// </summary>
public sealed record DocumentChoice(Guid? Template = null, string? Copy = null)
{
    public static DocumentChoice None { get; } = new();
}

/// <summary>A financial document as the issued-document register knows it (TPL-03).</summary>
/// <param name="DocumentType">Its type (<see cref="PrintTemplateCatalog"/>): one that is <see cref="PrintTemplateDefinition.Registered"/>.</param>
/// <param name="RecordId">The record it is printed from: the bill, payment, sale or credit note.</param>
/// <param name="Number">Its number as printed.</param>
/// <param name="CanIssue">
/// False for a record that may no longer be issued, such as a cancelled bill: once issued it prints as a reprint of its
/// original, and never issued it prints unmarked, as no original of anything.
/// </param>
/// <param name="PatientId">The patient it is of, so that each print is in the patient's access log.</param>
public sealed record DocumentIssue(string DocumentType, Guid RecordId, string Number, Guid? FacilityId, bool CanIssue = true, Guid? PatientId = null);

/// <summary>
/// The register's answer for a financial document the staff app prints itself (TPL-03, TPL-04): whether this print is the
/// original or a reprint, the template to print it with (a reprint's is the version its original was printed with), the
/// label at the top of each copy, and the reprint's line and watermark.
/// </summary>
/// <param name="Copies">The copies to print, each with its label (null for none).</param>
/// <param name="VariantName">The template variant printed with; null for the built-in defaults.</param>
public sealed record IssuedPrint(
    string DocumentType,
    CopyStatus Status,
    PrintTemplate Template,
    IReadOnlyList<string?> Copies,
    DocumentReprint? Reprint,
    string? VariantName,
    int? TemplateVersion);

/// <summary>
/// Prints a document with the template it is to print with (TPL-01 to TPL-04): the variant staff chose or else the
/// default, the copies chosen with their labels, and for a financial document the issued-document register. The first
/// print of a financial document is its original: it is entered in the register with the template version it printed
/// with and the SHA-256 of what it printed, and two first prints at the same moment leave exactly one original (the
/// register's unique key decides). Every later print uses that version, whatever has changed since, and is marked as a
/// reprint, with its number and time, on every page and copy. Each original and each reprint is audited.
/// </summary>
public sealed class DocumentPrinter(
    HospitalDbContext db, IDocumentTemplates templates, DocumentAssets assets, ICurrentUser user, IAuditLogger audit, TimeProvider time)
{
    public const string IssuedAction = "document.issued";
    public const string ReprintedAction = "document.reprinted";

    /// <summary>
    /// A document that is not entered in the register (a report, a certificate, a draft bill's estimate), built by
    /// <paramref name="build"/> with the template chosen or else its default, in the copies chosen. A chosen variant that
    /// does not exist is 404; one this document may not print with, or a copy it does not have, is 422.
    /// </summary>
    public async Task<Result<PrintableDocument>> PrintAsync(
        string documentType, Guid? facilityId, DocumentChoice? choice, Func<CancellationToken, Task<PrintableDocument>> build, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(build);
        var definition = Definition(documentType);
        var resolved = await templates.ResolveAsync(documentType, facilityId, choice?.Template, cancellationToken);
        if (resolved.IsFailure)
        {
            return resolved.Error!;
        }

        var copies = DocumentCopies.Choose(definition, resolved.Value.Template, choice?.Copy);
        if (copies.IsFailure)
        {
            return copies.Error!;
        }

        var document = await BuildAsync(resolved.Value, build, cancellationToken);
        return document with { Copies = DocumentCopies.Labels(copies.Value, CopyStatus.Unregistered, resolved.Value.Template) };
    }

    /// <summary>
    /// <see cref="PrintAsync"/> as a document endpoint answers (TPL-04, TPL-06): the document built with the template and
    /// copies chosen, or the problem to answer with instead.
    /// </summary>
    public async Task<(PrintableDocument? Document, IResult? Problem)> PrintOrProblemAsync(
        string documentType, Guid? facilityId, DocumentChoice? choice, Func<CancellationToken, Task<PrintableDocument>> build, CancellationToken cancellationToken)
    {
        var printed = await PrintAsync(documentType, facilityId, choice, build, cancellationToken);
        return printed.IsFailure ? (null, printed.Error!.ToProblem()) : (printed.Value, null);
    }

    /// <summary>
    /// A financial document built by <paramref name="build"/>, through the register: its original when it was never
    /// printed, else a reprint with the template version of its original (a template chosen for a reprint is not used).
    /// </summary>
    public async Task<Result<PrintableDocument>> IssueAsync(
        DocumentIssue issue, DocumentChoice? choice, Func<CancellationToken, Task<PrintableDocument>> build, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(issue);
        ArgumentNullException.ThrowIfNull(build);
        var definition = RegisteredDefinition(issue.DocumentType);
        var issued = await FindAsync(issue, cancellationToken);
        if (issued is null && !issue.CanIssue)
        {
            return await PrintAsync(issue.DocumentType, issue.FacilityId, choice, build, cancellationToken);
        }

        PrintableDocument? built = null;
        ResolvedTemplate? builtWith = null;
        if (issued is null)
        {
            var resolved = await templates.ResolveAsync(issue.DocumentType, issue.FacilityId, choice?.Template, cancellationToken);
            if (resolved.IsFailure)
            {
                return resolved.Error!;
            }

            var copies = DocumentCopies.Choose(definition, resolved.Value.Template, choice?.Copy);
            if (copies.IsFailure)
            {
                return copies.Error!;
            }

            builtWith = resolved.Value;
            built = await BuildAsync(builtWith, build, cancellationToken);
            var labels = DocumentCopies.Labels(copies.Value, CopyStatus.Original, builtWith.Template);
            var original = built with { Copies = labels };
            var sha256 = Sha256(original.ToHtml());
            if (await RegisterAsync(issue, builtWith.VersionId, sha256, cancellationToken))
            {
                await AuditIssuedAsync(definition, issue, builtWith, sha256, labels, cancellationToken);
                return original;
            }

            // Printed at the same moment elsewhere: that print is the original, and this one a reprint of it.
            issued = await FindAsync(issue, cancellationToken)
                ?? throw new InvalidOperationException($"The register has no line for {issue.DocumentType} {issue.RecordId}, nor would it take one.");
        }

        var pinned = builtWith is not null && builtWith.VersionId == issued.TemplateVersionId
            ? builtWith
            : await templates.VersionAsync(definition.Key, issued.TemplateVersionId, cancellationToken);
        var reprintCopies = DocumentCopies.Choose(definition, pinned.Template, choice?.Copy);
        if (reprintCopies.IsFailure)
        {
            return reprintCopies.Error!;
        }

        var document = built is not null && ReferenceEquals(pinned, builtWith) ? built : await BuildAsync(pinned, build, cancellationToken);
        var reprint = await CountReprintAsync(definition, issue, issued, pinned, cancellationToken);
        return document with { Copies = DocumentCopies.Labels(reprintCopies.Value, CopyStatus.Reprint, pinned.Template), Reprint = reprint };
    }

    /// <summary>
    /// A financial document the staff app prints itself, through the register (<see cref="IssueAsync"/>): the template, the
    /// copies' labels and the reprint marks it is to print with. <paramref name="content"/> is what the staff app prints
    /// from (the record as the server sent it); its SHA-256, with the template's, is kept with the original.
    /// </summary>
    public async Task<Result<IssuedPrint>> IssueForStaffAppAsync(DocumentIssue issue, DocumentChoice? choice, string content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(issue);
        ArgumentNullException.ThrowIfNull(content);
        var definition = RegisteredDefinition(issue.DocumentType);
        var issued = await FindAsync(issue, cancellationToken);
        if (issued is null)
        {
            var resolved = await templates.ResolveAsync(issue.DocumentType, issue.FacilityId, choice?.Template, cancellationToken);
            if (resolved.IsFailure)
            {
                return resolved.Error!;
            }

            var copies = DocumentCopies.Choose(definition, resolved.Value.Template, choice?.Copy);
            if (copies.IsFailure)
            {
                return copies.Error!;
            }

            var template = resolved.Value;
            if (!issue.CanIssue)
            {
                return new IssuedPrint(definition.Key, CopyStatus.Unregistered, template.Template,
                    DocumentCopies.Labels(copies.Value, CopyStatus.Unregistered, template.Template), null, template.VariantName, template.VersionNumber);
            }

            var labels = DocumentCopies.Labels(copies.Value, CopyStatus.Original, template.Template);
            var sha256 = Sha256(string.Join('\n', content, PrintTemplateRules.Write(template.Template), string.Join('|', labels)));
            if (await RegisterAsync(issue, template.VersionId, sha256, cancellationToken))
            {
                await AuditIssuedAsync(definition, issue, template, sha256, labels, cancellationToken);
                return new IssuedPrint(definition.Key, CopyStatus.Original, template.Template, labels, null, template.VariantName, template.VersionNumber);
            }

            issued = await FindAsync(issue, cancellationToken)
                ?? throw new InvalidOperationException($"The register has no line for {issue.DocumentType} {issue.RecordId}, nor would it take one.");
        }

        var pinned = await templates.VersionAsync(definition.Key, issued.TemplateVersionId, cancellationToken);
        var reprintCopies = DocumentCopies.Choose(definition, pinned.Template, choice?.Copy);
        if (reprintCopies.IsFailure)
        {
            return reprintCopies.Error!;
        }

        var reprint = await CountReprintAsync(definition, issue, issued, pinned, cancellationToken);
        return new IssuedPrint(definition.Key, CopyStatus.Reprint, pinned.Template,
            DocumentCopies.Labels(reprintCopies.Value, CopyStatus.Reprint, pinned.Template), reprint, pinned.VariantName, pinned.VersionNumber);
    }

    /// <summary>The register's line for a document; null when it was never issued.</summary>
    public Task<IssuedDocument?> FindAsync(string documentType, Guid recordId, CancellationToken cancellationToken) =>
        db.Set<IssuedDocument>().AsNoTracking().FirstOrDefaultAsync(d => d.DocumentType == documentType && d.RecordId == recordId, cancellationToken);

    /// <summary>The SHA-256 of <paramref name="text"/> in UTF-8, in lower-case hex, as the register keeps it.</summary>
    public static string Sha256(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private Task<IssuedDocument?> FindAsync(DocumentIssue issue, CancellationToken cancellationToken) =>
        FindAsync(issue.DocumentType, issue.RecordId, cancellationToken);

    private async Task<PrintableDocument> BuildAsync(ResolvedTemplate template, Func<CancellationToken, Task<PrintableDocument>> build, CancellationToken cancellationToken)
    {
        assets.Use(template);
        try
        {
            var document = await build(cancellationToken);
            return document with { Template = template.Template };
        }
        finally
        {
            assets.Use(null);
        }
    }

    /// <summary>Enters the original in the register; false when another print of the document got there first.</summary>
    private async Task<bool> RegisterAsync(DocumentIssue issue, Guid? versionId, string sha256, CancellationToken cancellationToken)
    {
        var id = Guid.CreateVersion7();
        var number = issue.Number.Length > IssuedDocument.MaxNumberLength ? issue.Number[..IssuedDocument.MaxNumberLength] : issue.Number;
        var now = time.GetUtcNow();
        var inserted = await db.Database.SqlQuery<Guid>($"""
            INSERT INTO platform.issued_documents
                (id, document_type, record_id, document_number, facility_id, template_version_id, first_issued_at, first_issued_by, content_sha256, reprint_count)
            VALUES ({id}, {issue.DocumentType}, {issue.RecordId}, {number}, {issue.FacilityId}::uuid, {versionId}::uuid, {now}, {user.UserId}::uuid, {sha256}, 0)
            ON CONFLICT (document_type, record_id) DO NOTHING
            RETURNING id AS "Value"
            """).ToListAsync(cancellationToken);
        return inserted.Count == 1;
    }

    /// <summary>Counts a reprint in the register, in one statement so two at once are both counted, and audits it.</summary>
    private async Task<DocumentReprint> CountReprintAsync(
        PrintTemplateDefinition definition, DocumentIssue issue, IssuedDocument issued, ResolvedTemplate pinned, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var number = (await db.Database.SqlQuery<int>($"""
            UPDATE platform.issued_documents
            SET reprint_count = reprint_count + 1, last_reprinted_at = {now}, last_reprinted_by = {user.UserId}::uuid
            WHERE id = {issued.Id}
            RETURNING reprint_count AS "Value"
            """).ToListAsync(cancellationToken)).Single();
        await audit.WriteAsync(new AuditEntry(AuditCategories.Data, ReprintedAction,
            $"Printed {issued.DocumentNumber} ({definition.Name.ToLowerInvariant()}) again: reprint {number}, marked as not the original")
        {
            EntityType = nameof(IssuedDocument),
            EntityId = issued.Id.ToString(),
            PatientId = issue.PatientId,
            FacilityId = issued.FacilityId,
            Details = new
            {
                issued.DocumentType,
                issued.RecordId,
                number = issued.DocumentNumber,
                reprint = number,
                issued.FirstIssuedAt,
                templateVersionId = issued.TemplateVersionId,
                template = pinned.VariantName,
                version = pinned.VersionNumber,
            },
        }, cancellationToken);
        return new DocumentReprint(number, issued.FirstIssuedAt, now, pinned.Template.Watermark, user.DisplayName);
    }

    private Task AuditIssuedAsync(
        PrintTemplateDefinition definition, DocumentIssue issue, ResolvedTemplate template, string sha256, IReadOnlyList<string?> copies, CancellationToken cancellationToken) =>
        audit.WriteAsync(new AuditEntry(AuditCategories.Data, IssuedAction,
            $"Printed the original of {issue.Number} ({definition.Name.ToLowerInvariant()})")
        {
            EntityType = nameof(IssuedDocument),
            EntityId = $"{issue.DocumentType}:{issue.RecordId}",
            PatientId = issue.PatientId,
            FacilityId = issue.FacilityId,
            Details = new
            {
                issue.DocumentType,
                issue.RecordId,
                issue.Number,
                templateVersionId = template.VersionId,
                template = template.VariantName,
                version = template.VersionNumber,
                sha256,
                copies,
            },
        }, cancellationToken);

    private static PrintTemplateDefinition Definition(string documentType) =>
        PrintTemplateCatalog.Find(documentType) ?? throw new ArgumentException($"There is no print template '{documentType}'.", nameof(documentType));

    private static PrintTemplateDefinition RegisteredDefinition(string documentType)
    {
        var definition = Definition(documentType);
        return definition.Registered
            ? definition
            : throw new ArgumentException($"'{documentType}' is not a financial document: print it with {nameof(PrintAsync)}.", nameof(documentType));
    }
}

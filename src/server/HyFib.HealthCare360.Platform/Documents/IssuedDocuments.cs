using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HyFib.HealthCare360.Platform.Documents;

/// <summary>
/// The issued-document register (TPL-03): a line for each financial document printed (bill, receipt, invoice, credit
/// note, refund voucher), written when it is first printed, its original. It keeps the template version the original was
/// printed with, so every later print looks the same, and the SHA-256 of what the original printed, so a copy shown later
/// can be checked against it; then how many times it was printed again, and when and by whom last. The database refuses to
/// change what the original was or to delete a line; only the reprints are counted.
/// </summary>
public sealed class IssuedDocument : Entity
{
    public const int MaxNumberLength = 60;

    /// <summary>The type of document (<see cref="PrintTemplateCatalog"/>).</summary>
    public string DocumentType { get; set; } = string.Empty;

    /// <summary>The record it was printed from: the bill, payment, sale or credit note.</summary>
    public Guid RecordId { get; set; }

    /// <summary>Its number as printed on it.</summary>
    public string DocumentNumber { get; set; } = string.Empty;

    public Guid? FacilityId { get; set; }

    /// <summary>The template version the original was printed with; null when it printed with the built-in defaults.</summary>
    public Guid? TemplateVersionId { get; set; }

    public DateTimeOffset FirstIssuedAt { get; set; }

    public Guid? FirstIssuedBy { get; set; }

    /// <summary>
    /// The SHA-256 of the original, in lower-case hex: of its HTML for a document the server makes, or of the data and
    /// template the staff app printed it from for one the staff app makes.
    /// </summary>
    public string ContentSha256 { get; set; } = string.Empty;

    /// <summary>How many times it was printed after the original.</summary>
    public int ReprintCount { get; set; }

    public DateTimeOffset? LastReprintedAt { get; set; }

    public Guid? LastReprintedBy { get; set; }
}

internal sealed class IssuedDocumentConfiguration : IEntityTypeConfiguration<IssuedDocument>
{
    public void Configure(EntityTypeBuilder<IssuedDocument> b)
    {
        b.ToTable("issued_documents", "platform");
        b.Property(x => x.DocumentType).HasMaxLength(64);
        b.Property(x => x.DocumentNumber).HasMaxLength(IssuedDocument.MaxNumberLength);
        b.Property(x => x.ContentSha256).HasMaxLength(64).IsFixedLength();

        // One original of each document: two first prints at once leave one of them the original (TPL-03).
        b.HasIndex(x => new { x.DocumentType, x.RecordId }).IsUnique();
        b.HasIndex(x => x.DocumentNumber);
        b.HasIndex(x => new { x.FacilityId, x.FirstIssuedAt });
    }
}

using HyFib.HealthCare360.Integrations.Domain;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HyFib.HealthCare360.Integrations.Persistence;

internal sealed class WhatsAppWebSendConfiguration : IEntityTypeConfiguration<WhatsAppWebSend>
{
    /// <summary>The unique index a second ledger row for the same reference runs into.</summary>
    public const string ReferenceIndex = "ix_whatsapp_web_sends_reference";

    public void Configure(EntityTypeBuilder<WhatsAppWebSend> b)
    {
        b.ToTable("whatsapp_web_sends", IntegrationsSchema.Name);
        b.HasKey(x => x.Id);
        b.Property(x => x.Reference).HasMaxLength(128);
        b.Property(x => x.State).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.Recipient).HasMaxLength(512);
        b.Property(x => x.RecipientIndex).HasMaxLength(80);
        b.Property(x => x.Fingerprint).HasMaxLength(80);
        b.Property(x => x.PrefixFingerprint).HasMaxLength(80);
        b.Property(x => x.Error).HasMaxLength(500);
        b.HasIndex(x => x.Reference).IsUnique().HasDatabaseName(ReferenceIndex);
        b.HasIndex(x => x.SentAt);
        b.HasIndex(x => new { x.RecipientIndex, x.SentAt });
        b.HasIndex(x => x.CreatedAt);
    }
}

internal sealed class WhatsAppWebStatusConfiguration : IEntityTypeConfiguration<WhatsAppWebStatus>
{
    public void Configure(EntityTypeBuilder<WhatsAppWebStatus> b)
    {
        b.ToTable("whatsapp_web_status", IntegrationsSchema.Name);
        b.HasKey(x => x.Key);
        b.Property(x => x.Key).HasMaxLength(16);
        b.Property(x => x.Node).HasMaxLength(64);
        b.Property(x => x.State).HasMaxLength(24);
        b.Property(x => x.Detail).HasMaxLength(500);
        b.Property(x => x.SelectorVersion).HasMaxLength(32);
    }
}

internal sealed class WhatsAppWebCommandConfiguration : IEntityTypeConfiguration<WhatsAppWebCommand>
{
    public void Configure(EntityTypeBuilder<WhatsAppWebCommand> b)
    {
        b.ToTable("whatsapp_web_commands", IntegrationsSchema.Name);
        b.HasKey(x => x.Id);
        b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.TestRecipient).HasMaxLength(512);
        b.Property(x => x.Result).HasMaxLength(500);
        b.HasIndex(x => new { x.CompletedAt, x.CreatedAt });
    }
}

internal sealed class WhatsAppWebAcknowledgementConfiguration : IEntityTypeConfiguration<WhatsAppWebAcknowledgement>
{
    public void Configure(EntityTypeBuilder<WhatsAppWebAcknowledgement> b)
    {
        b.ToTable("whatsapp_web_acknowledgements", IntegrationsSchema.Name);
        b.HasKey(x => x.Id);
        b.Property(x => x.StatementVersion).HasMaxLength(16);
        b.Property(x => x.AcknowledgedByName).HasMaxLength(200);
        b.HasIndex(x => x.AcknowledgedAt);
    }
}

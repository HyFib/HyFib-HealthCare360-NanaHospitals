using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;

namespace HyFib.HealthCare360.Modules.Pharmacy.Persistence;

internal sealed class MedicalCampConfiguration : IEntityTypeConfiguration<MedicalCamp>
{
    public void Configure(EntityTypeBuilder<MedicalCamp> b)
    {
        b.ToTable("medical_camps", PharmacySchema.Name);
        b.Property(x => x.Number).HasMaxLength(24);
        b.Property(x => x.Name).HasMaxLength(200);
        b.Property(x => x.Place).HasMaxLength(200);
        b.Property(x => x.Organiser).HasMaxLength(200);
        b.Property(x => x.DoctorName).HasMaxLength(120);
        b.Property(x => x.Notes).HasMaxLength(1000);
        b.Property(x => x.CancelReason).HasMaxLength(300);
        b.Ignore(x => x.IsOpen);
        b.HasOne<Store>().WithMany().HasForeignKey(x => x.StoreId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.Number).IsUnique();
        b.HasIndex(x => x.CampDate);
    }
}

internal sealed class CampIssueConfiguration : IEntityTypeConfiguration<CampIssue>
{
    public void Configure(EntityTypeBuilder<CampIssue> b)
    {
        b.ToTable("camp_issues", PharmacySchema.Name);
        b.Property(x => x.Number).HasMaxLength(24);
        b.Property(x => x.Remarks).HasMaxLength(300);
        b.Property(x => x.SellerGstin).HasMaxLength(15);
        b.Ignore(x => x.CostValue);
        b.Ignore(x => x.MrpValue);
        b.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.CampIssueId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<MedicalCamp>().WithMany().HasForeignKey(x => x.CampId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Store>().WithMany().HasForeignKey(x => x.StoreId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.Number).IsUnique();
        b.HasIndex(x => new { x.CampId, x.IssuedAt });
    }
}

internal sealed class CampIssueLineConfiguration : IEntityTypeConfiguration<CampIssueLine>
{
    public void Configure(EntityTypeBuilder<CampIssueLine> b)
    {
        b.ToTable("camp_issue_lines", PharmacySchema.Name);
        b.HasKey(x => x.Id);
        b.Property(x => x.ItemName).HasMaxLength(200);
        b.Property(x => x.HsnCode).HasMaxLength(8);
        b.Property(x => x.BatchNumber).HasMaxLength(40);
        b.Property(x => x.Quantity).IsQuantity();
        b.Property(x => x.ReturnedQuantity).IsQuantity();
        b.Property(x => x.UnitCost).IsUnitRate();
        b.Property(x => x.UnitMrp).IsUnitRate();
        b.Property(x => x.GstRate).IsPercent();
        b.Ignore(x => x.OutstandingQuantity);
        b.Ignore(x => x.CostValue);
        b.Ignore(x => x.MrpValue);
        b.Ignore(x => x.InputGst);
        b.HasOne<Item>().WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<StockBatch>().WithMany().HasForeignKey(x => x.BatchId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.ItemId);
    }
}

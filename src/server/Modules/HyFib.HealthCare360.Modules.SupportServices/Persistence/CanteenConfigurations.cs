using HyFib.HealthCare360.Modules.SupportServices.Domain.Canteen;

namespace HyFib.HealthCare360.Modules.SupportServices.Persistence;

internal sealed class MenuItemConfiguration : IEntityTypeConfiguration<MenuItem>
{
    public void Configure(EntityTypeBuilder<MenuItem> b)
    {
        b.ToTable("menu_items", SupportServicesSchema.Name);
        b.Property(x => x.Code).HasMaxLength(24);
        b.Property(x => x.Name).HasMaxLength(100);
        b.Property(x => x.GstRate).HasPrecision(5, 2);
        b.Property(x => x.HsnSac).HasMaxLength(8);
        b.Property(x => x.Description).HasMaxLength(300);

        // Added with room orders (CAN-05): items already on the menu are offered to the rooms until the canteen says not.
        b.Property(x => x.OfferedToRooms).HasDefaultValue(true).HasSentinel(true);
        b.HasIndex(x => new { x.FacilityId, x.Code }).IsUnique();
        b.HasIndex(x => new { x.Category, x.IsAvailable });
    }
}

internal sealed class RoomOrderPointConfiguration : IEntityTypeConfiguration<RoomOrderPoint>
{
    public void Configure(EntityTypeBuilder<RoomOrderPoint> b)
    {
        b.ToTable("room_order_points", SupportServicesSchema.Name);
        b.Property(x => x.Token).HasMaxLength(RoomOrderPoint.TokenMaxLength);
        b.HasIndex(x => x.Token).IsUnique();

        // One code per bed, in use or not: a new card is the same code with a new token.
        b.HasIndex(x => x.BedId).IsUnique();
    }
}

internal sealed class RoomOrderConfiguration : IEntityTypeConfiguration<RoomOrder>
{
    public void Configure(EntityTypeBuilder<RoomOrder> b)
    {
        b.ToTable("room_orders", SupportServicesSchema.Name);
        b.Property(x => x.OrderNumber).HasMaxLength(24);
        b.Property(x => x.Notes).HasMaxLength(RoomOrderRules.NotesMaxLength);
        b.Property(x => x.DeliveredByName).HasMaxLength(200);
        b.Property(x => x.CancelReason).HasMaxLength(RoomOrderRules.ReasonMaxLength);
        b.Property(x => x.CancelledByName).HasMaxLength(200);
        b.HasOne<RoomOrderPoint>().WithMany().HasForeignKey(x => x.PointId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.RoomOrderId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => x.OrderNumber).IsUnique();
        b.HasIndex(x => new { x.Status, x.PlacedAt });
        b.HasIndex(x => x.DeliveredAt);
        b.HasIndex(x => x.CancelledAt);
        b.HasIndex(x => new { x.AdmissionId, x.BusinessDate });
        b.HasIndex(x => new { x.PointId, x.Status });
        b.HasIndex(x => x.PatientId);
    }
}

internal sealed class RoomOrderLineConfiguration : IEntityTypeConfiguration<RoomOrderLine>
{
    public void Configure(EntityTypeBuilder<RoomOrderLine> b)
    {
        b.ToTable("room_order_lines", SupportServicesSchema.Name);
        b.HasKey(x => x.Id);
        b.Property(x => x.ItemName).HasMaxLength(100);
        b.Property(x => x.HsnSac).HasMaxLength(8);
        b.Property(x => x.GstRate).HasPrecision(5, 2);
        b.HasIndex(x => x.MenuItemId);
    }
}

internal sealed class CanteenStockMovementConfiguration : IEntityTypeConfiguration<CanteenStockMovement>
{
    public void Configure(EntityTypeBuilder<CanteenStockMovement> b)
    {
        b.ToTable("canteen_stock_movements", SupportServicesSchema.Name);
        b.Property(x => x.Reason).HasMaxLength(300);
        b.HasOne<MenuItem>().WithMany().HasForeignKey(x => x.MenuItemId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.MenuItemId, x.MovedAt });
    }
}

internal sealed class CanteenSaleConfiguration : IEntityTypeConfiguration<CanteenSale>
{
    public void Configure(EntityTypeBuilder<CanteenSale> b)
    {
        b.ToTable("canteen_sales", SupportServicesSchema.Name);
        b.Property(x => x.BillNumber).HasMaxLength(24);
        b.Property(x => x.CustomerName).HasMaxLength(200);
        b.Property(x => x.EmployeeCode).HasMaxLength(20);
        b.Property(x => x.EmployeeName).HasMaxLength(200);
        b.Property(x => x.PaymentReference).HasMaxLength(64);
        b.Property(x => x.ApprovalCode).HasMaxLength(32);
        b.Property(x => x.CardLast4).HasMaxLength(4);
        b.Property(x => x.CashierName).HasMaxLength(200);
        b.Property(x => x.CancelReason).HasMaxLength(300);
        b.Property(x => x.CancelledByName).HasMaxLength(200);
        b.Property(x => x.CancelRequestedByName).HasMaxLength(200);
        b.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.CanteenSaleId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => x.BillNumber).IsUnique();
        b.HasIndex(x => new { x.BusinessDate, x.Status });
        b.HasIndex(x => new { x.EmployeeCode, x.BusinessDate });
        b.HasIndex(x => x.TerminalSaleId).IsUnique().HasFilter("terminal_sale_id IS NOT NULL");
    }
}

internal sealed class CanteenSaleLineConfiguration : IEntityTypeConfiguration<CanteenSaleLine>
{
    public void Configure(EntityTypeBuilder<CanteenSaleLine> b)
    {
        b.ToTable("canteen_sale_lines", SupportServicesSchema.Name);
        b.HasKey(x => x.Id);
        b.Property(x => x.ItemName).HasMaxLength(100);
        b.Property(x => x.HsnSac).HasMaxLength(8);
        b.Property(x => x.GstRate).HasPrecision(5, 2);
        b.HasIndex(x => x.MenuItemId);
    }
}

internal sealed class StaffCreditEntryConfiguration : IEntityTypeConfiguration<StaffCreditEntry>
{
    public void Configure(EntityTypeBuilder<StaffCreditEntry> b)
    {
        b.ToTable("staff_credit_entries", SupportServicesSchema.Name);
        b.Property(x => x.EmployeeCode).HasMaxLength(20);
        b.Property(x => x.EmployeeName).HasMaxLength(200);
        b.Property(x => x.Reference).HasMaxLength(64);
        b.Property(x => x.SettlesPeriod).HasMaxLength(7);
        b.Property(x => x.Notes).HasMaxLength(300);
        b.HasIndex(x => new { x.EmployeeCode, x.EntryDate });
        b.HasIndex(x => x.SaleId);
        b.HasIndex(x => new { x.EmployeeCode, x.SettlesPeriod }).IsUnique().HasFilter("settles_period IS NOT NULL AND NOT is_deleted");
    }
}

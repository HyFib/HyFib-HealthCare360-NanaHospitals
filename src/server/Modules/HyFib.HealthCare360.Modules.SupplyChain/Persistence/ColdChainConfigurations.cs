using HyFib.HealthCare360.Modules.SupplyChain.Domain;

namespace HyFib.HealthCare360.Modules.SupplyChain.Persistence;

internal sealed class ColdStorageUnitConfiguration : IEntityTypeConfiguration<ColdStorageUnit>
{
    public void Configure(EntityTypeBuilder<ColdStorageUnit> b)
    {
        b.ToTable("cold_storage_units", SupplyChainSchema.Name);
        b.Property(x => x.Code).HasMaxLength(24);
        b.Property(x => x.Name).HasMaxLength(100);
        b.Property(x => x.MinCelsius).HasPrecision(5, 1);
        b.Property(x => x.MaxCelsius).HasPrecision(5, 1);
        b.Property(x => x.LastCelsius).HasPrecision(5, 1);
        b.Property(x => x.LoggerKeyHash).HasMaxLength(64);
        b.Ignore(x => x.HasLogger);
        b.HasOne<Store>().WithMany().HasForeignKey(x => x.StoreId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.FacilityId, x.Code }).IsUnique().HasFilter("is_deleted = false");
        b.HasIndex(x => x.StoreId);
    }
}

internal sealed class ColdStoragePlaceConfiguration : IEntityTypeConfiguration<ColdStoragePlace>
{
    public void Configure(EntityTypeBuilder<ColdStoragePlace> b)
    {
        b.ToTable("cold_storage_places", SupplyChainSchema.Name);
        b.Property(x => x.Rack).HasMaxLength(ColdStoragePlace.MaxRackLength);
        b.HasOne<Item>().WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_cold_storage_places_items_item_id");
        b.HasOne<Store>().WithMany().HasForeignKey(x => x.StoreId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_cold_storage_places_stores_store_id");
        b.HasOne<ColdStorageUnit>().WithMany().HasForeignKey(x => x.UnitId).OnDelete(DeleteBehavior.Cascade)
            .HasConstraintName("fk_cold_storage_places_cold_storage_units_unit_id");

        // One place per item per store.
        b.HasIndex(x => new { x.StoreId, x.ItemId }).IsUnique();
    }
}

internal sealed class TemperatureReadingConfiguration : IEntityTypeConfiguration<TemperatureReading>
{
    public void Configure(EntityTypeBuilder<TemperatureReading> b)
    {
        b.ToTable("temperature_readings", SupplyChainSchema.Name);
        b.HasKey(x => x.Id);
        b.Property(x => x.Celsius).HasPrecision(5, 1);
        b.Property(x => x.MinCelsius).HasPrecision(5, 1);
        b.Property(x => x.MaxCelsius).HasPrecision(5, 1);
        b.Property(x => x.RecordedByName).HasMaxLength(200);
        b.Property(x => x.Note).HasMaxLength(300);
        b.HasOne<ColdStorageUnit>().WithMany().HasForeignKey(x => x.UnitId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => new { x.UnitId, x.TakenAt });

        // A logger that resends a batch after a lost reply does not record a reading twice.
        b.HasIndex(x => new { x.UnitId, x.TakenAt, x.Source }).IsUnique().HasFilter("source = 'Logger'");
    }
}

internal sealed class ColdChainExcursionConfiguration : IEntityTypeConfiguration<ColdChainExcursion>
{
    public void Configure(EntityTypeBuilder<ColdChainExcursion> b)
    {
        b.ToTable("cold_chain_excursions", SupplyChainSchema.Name);
        b.HasKey(x => x.Id);
        b.Property(x => x.LowestCelsius).HasPrecision(5, 1);
        b.Property(x => x.HighestCelsius).HasPrecision(5, 1);
        b.Property(x => x.MinCelsius).HasPrecision(5, 1);
        b.Property(x => x.MaxCelsius).HasPrecision(5, 1);
        b.Property(x => x.ItemsAtRisk).HasMaxLength(2000);
        b.Property(x => x.StockMovedOut).HasMaxLength(2000);
        b.Property(x => x.ActionTaken).HasMaxLength(1000);
        b.Property(x => x.ActionByName).HasMaxLength(200);
        b.Property(x => x.OutOfUseReason).HasMaxLength(ColdChainExcursion.MaxOutOfUseReasonLength);
        b.Property(x => x.OutOfUseByName).HasMaxLength(200);
        b.Ignore(x => x.IsOpen);
        b.HasOne<ColdStorageUnit>().WithMany().HasForeignKey(x => x.UnitId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => new { x.UnitId, x.StartedAt });
    }
}

internal sealed class ColdChainBatchHoldConfiguration : IEntityTypeConfiguration<ColdChainBatchHold>
{
    public void Configure(EntityTypeBuilder<ColdChainBatchHold> b)
    {
        b.ToTable("cold_chain_batch_holds", SupplyChainSchema.Name);
        b.Property(x => x.ItemName).HasMaxLength(200);
        b.Property(x => x.BatchNumber).HasMaxLength(40);
        b.Property(x => x.QuantityAtHold).IsQuantity();
        b.Property(x => x.Reason).HasMaxLength(300);
        b.Property(x => x.Evidence).HasMaxLength(1000);
        b.Property(x => x.DecidedByName).HasMaxLength(200);
        b.HasOne<ColdChainExcursion>().WithMany().HasForeignKey(x => x.ExcursionId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<StockBatch>().WithMany().HasForeignKey(x => x.BatchId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.ExcursionId, x.BatchId }).IsUnique();
        b.HasIndex(x => new { x.BatchId, x.Status });
    }
}

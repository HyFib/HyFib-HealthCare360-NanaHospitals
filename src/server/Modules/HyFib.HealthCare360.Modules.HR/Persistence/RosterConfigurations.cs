using HyFib.HealthCare360.Modules.HR.Domain;

namespace HyFib.HealthCare360.Modules.HR.Persistence;

internal sealed class RosterPeriodConfiguration : IEntityTypeConfiguration<RosterPeriod>
{
    public void Configure(EntityTypeBuilder<RosterPeriod> b)
    {
        b.ToTable("roster_periods", HrSchema.Name);
        b.Property(x => x.Name).HasMaxLength(120);
        b.HasIndex(x => new { x.FacilityId, x.FromDate });
    }
}

internal sealed class RosterRevisionConfiguration : IEntityTypeConfiguration<RosterRevision>
{
    public void Configure(EntityTypeBuilder<RosterRevision> b)
    {
        b.ToTable("roster_revisions", HrSchema.Name);
        b.Property(x => x.Reason).HasMaxLength(1000);
        b.Property(x => x.ChangedByName).HasMaxLength(200);
        b.Property(x => x.Acknowledged).HasMaxLength(4000);
        b.HasOne<RosterPeriod>().WithMany().HasForeignKey(x => x.PeriodId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.PeriodId, x.Number }).IsUnique().HasFilter(HrSchema.NotDeleted);
        b.HasMany(x => x.Changes).WithOne().HasForeignKey(x => x.RevisionId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class RosterRevisionChangeConfiguration : IEntityTypeConfiguration<RosterRevisionChange>
{
    public void Configure(EntityTypeBuilder<RosterRevisionChange> b)
    {
        b.ToTable("roster_revision_changes", HrSchema.Name);
        b.Property(x => x.EmployeeName).HasMaxLength(200);
        b.Property(x => x.Before).HasMaxLength(200);
        b.Property(x => x.After).HasMaxLength(200);
    }
}

internal sealed class RosterRuleSetConfiguration : IEntityTypeConfiguration<RosterRuleSet>
{
    public void Configure(EntityTypeBuilder<RosterRuleSet> b)
    {
        b.ToTable("roster_rule_sets", HrSchema.Name);

        // One set per facility and staff category, and one for the facility's everyone-else.
        b.HasIndex(x => new { x.FacilityId, x.Category }).IsUnique().HasFilter("category IS NOT NULL AND " + HrSchema.NotDeleted);
        b.HasIndex(x => x.FacilityId).IsUnique().HasFilter("category IS NULL AND " + HrSchema.NotDeleted);
    }
}

internal sealed class CoverageMinimumConfiguration : IEntityTypeConfiguration<CoverageMinimum>
{
    public void Configure(EntityTypeBuilder<CoverageMinimum> b)
    {
        b.ToTable("roster_coverage_minimums", HrSchema.Name);
        b.HasOne<Shift>().WithMany().HasForeignKey(x => x.ShiftId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.FacilityId, x.DepartmentId, x.ShiftId, x.Category }).IsUnique().HasFilter(HrSchema.NotDeleted);
    }
}

internal sealed class RotationPatternConfiguration : IEntityTypeConfiguration<RotationPattern>
{
    public void Configure(EntityTypeBuilder<RotationPattern> b)
    {
        b.ToTable("roster_rotation_patterns", HrSchema.Name);
        b.Property(x => x.Name).HasMaxLength(120);
    }
}

internal sealed class RosterSwapRequestConfiguration : IEntityTypeConfiguration<RosterSwapRequest>
{
    public void Configure(EntityTypeBuilder<RosterSwapRequest> b)
    {
        b.ToTable("roster_swap_requests", HrSchema.Name);
        b.Property(x => x.RequesterDuty).HasMaxLength(200);
        b.Property(x => x.ColleagueDuty).HasMaxLength(200);
        b.Property(x => x.RequestedDuty).HasMaxLength(200);
        b.Property(x => x.Reason).HasMaxLength(RosterSwapRequest.MaxReason);
        b.Property(x => x.ResponseNote).HasMaxLength(RosterSwapRequest.MaxReason);
        b.Ignore(x => x.Dates);
        b.HasIndex(x => x.RequesterEntryId);
        b.HasIndex(x => x.ColleagueEntryId);
        b.HasIndex(x => new { x.RequesterId, x.CreatedAt });
        b.HasIndex(x => new { x.ColleagueId, x.CreatedAt });
    }
}

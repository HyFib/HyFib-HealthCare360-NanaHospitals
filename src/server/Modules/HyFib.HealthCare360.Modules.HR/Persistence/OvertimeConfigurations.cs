using HyFib.HealthCare360.Modules.HR.Domain;

namespace HyFib.HealthCare360.Modules.HR.Persistence;

internal sealed class OvertimeRequestConfiguration : IEntityTypeConfiguration<OvertimeRequest>
{
    public void Configure(EntityTypeBuilder<OvertimeRequest> b)
    {
        b.ToTable("overtime_requests", HrSchema.Name);
        b.Property(x => x.Place).HasMaxLength(OvertimeRequest.MaxPlaceLength);
        b.Property(x => x.Reason).HasMaxLength(OvertimeRequest.MaxReasonLength);
        b.Property(x => x.RequestedByName).HasMaxLength(200);
        b.Property(x => x.OperationsApproverName).HasMaxLength(200);
        b.Property(x => x.OperationsNote).HasMaxLength(500);
        b.Property(x => x.HrApproverName).HasMaxLength(200);
        b.Property(x => x.HrNote).HasMaxLength(500);
        b.Property(x => x.RejectionReason).HasMaxLength(500);
        b.HasOne<Employee>().WithMany().HasForeignKey(x => x.EmployeeId).OnDelete(DeleteBehavior.Restrict);

        // The approvers' queues (by status, oldest day first) and an employee's requests of a day (the overlap check, the evidence).
        b.HasIndex(x => new { x.FacilityId, x.Status, x.WorkDate });
        b.HasIndex(x => new { x.EmployeeId, x.WorkDate });
    }
}

internal sealed class OvertimePolicyConfiguration : IEntityTypeConfiguration<OvertimePolicy>
{
    public void Configure(EntityTypeBuilder<OvertimePolicy> b)
    {
        b.ToTable("overtime_policies", HrSchema.Name);
        b.Property(x => x.StandardMonthlyHours).HasPrecision(6, 2);
        b.Property(x => x.RateMultiplier).HasPrecision(4, 2);
        b.Property(x => x.Notes).HasMaxLength(500);

        // One version of a facility's terms from a date: a version is added, never edited, so two cannot start on one day.
        b.HasIndex(x => new { x.FacilityId, x.EffectiveFrom }).IsUnique().HasFilter(HrSchema.NotDeleted);
    }
}

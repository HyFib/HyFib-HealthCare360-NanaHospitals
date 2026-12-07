using HyFib.HealthCare360.Modules.HR.Domain;
using Npgsql;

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

internal sealed class OvertimeSettlementConfiguration : IEntityTypeConfiguration<OvertimeSettlement>
{
    /// <summary>Name of the one-settlement-per-request index: a second payroll that pays a request already paid fails on it.</summary>
    public const string OnePerRequestIndex = "ux_overtime_settlements_request";

    /// <summary>Whether saving failed because another payroll settled one of the requests first.</summary>
    public static bool AlreadySettled(DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: OnePerRequestIndex };

    public void Configure(EntityTypeBuilder<OvertimeSettlement> b)
    {
        b.ToTable("overtime_settlements", HrSchema.Name);
        b.HasOne<OvertimeRequest>().WithMany().HasForeignKey(x => x.OvertimeRequestId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<PayrollRun>().WithMany().HasForeignKey(x => x.PayrollRunId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Payslip>().WithMany().HasForeignKey(x => x.PayslipId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Employee>().WithMany().HasForeignKey(x => x.EmployeeId).OnDelete(DeleteBehavior.Restrict);

        // One settlement in force per request. The settlements of a reopened payroll are soft-deleted, as the module removes every
        // row (unique indexes filtered on the rows not deleted, like one payroll per month and one payslip per employee), and stay
        // as the history of what was paid and taken back; the index leaves them out, so the request is free again for whichever
        // payroll pays it next.
        b.HasIndex(x => x.OvertimeRequestId).IsUnique().HasFilter(HrSchema.NotDeleted).HasDatabaseName(OnePerRequestIndex);
    }
}

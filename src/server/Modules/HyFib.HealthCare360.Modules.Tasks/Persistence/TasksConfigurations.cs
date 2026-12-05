using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Tasks.Domain;

namespace HyFib.HealthCare360.Modules.Tasks.Persistence;

internal static class TasksSchema
{
    public const string Name = "tasks";

    /// <summary>Unique indexes skip soft-deleted rows.</summary>
    public const string NotDeleted = "is_deleted = false";
}

internal sealed class WorkItemConfiguration : IEntityTypeConfiguration<WorkItem>
{
    public void Configure(EntityTypeBuilder<WorkItem> b)
    {
        b.ToTable("work_items", TasksSchema.Name);
        b.Property(x => x.TypeCode).HasMaxLength(48);
        b.Property(x => x.Title).HasMaxLength(WorkItem.TitleMaxLength);
        b.Property(x => x.Description).HasMaxLength(WorkItem.DescriptionMaxLength);
        b.Property(x => x.AssigneeRole).HasMaxLength(64);
        b.Property(x => x.SourceModule).HasMaxLength(48);
        b.Property(x => x.SourceReference).HasMaxLength(100);
        b.Property(x => x.BlockedReason).HasMaxLength(WorkItem.ReasonMaxLength);
        b.Property(x => x.CancelReason).HasMaxLength(WorkItem.ReasonMaxLength);
        b.Ignore(x => x.IsOpen);
        b.Ignore(x => x.WaitMinutes);
        b.Ignore(x => x.TurnaroundMinutes);
        b.HasOne<Patient>().WithMany().HasForeignKey(x => x.PatientId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(x => x.History).WithOne().HasForeignKey(h => h.WorkItemId).OnDelete(DeleteBehavior.Cascade);

        b.HasIndex(x => new { x.FacilityId, x.Status, x.DueAt });
        b.HasIndex(x => new { x.AssigneeUserId, x.Status });
        b.HasIndex(x => new { x.AssigneeRole, x.Status });
        b.HasIndex(x => new { x.PatientId, x.Status });
        b.HasIndex(x => new { x.TypeCode, x.CompletedAt });

        // One automatic task per kind and source record: a replayed event finds it and opens nothing.
        b.HasIndex(x => new { x.TypeCode, x.SourceReference }).IsUnique()
            .HasFilter("source_reference IS NOT NULL AND " + TasksSchema.NotDeleted);
        b.HasIndex(x => new { x.SourceModule, x.SourceReference });
    }
}

internal sealed class WorkItemHistoryConfiguration : IEntityTypeConfiguration<WorkItemHistory>
{
    public void Configure(EntityTypeBuilder<WorkItemHistory> b)
    {
        b.ToTable("work_item_history", TasksSchema.Name);
        b.Property(x => x.Detail).HasMaxLength(WorkItem.ReasonMaxLength);
        b.HasIndex(x => new { x.WorkItemId, x.At });
    }
}

internal sealed class WorkItemCommentConfiguration : IEntityTypeConfiguration<WorkItemComment>
{
    public void Configure(EntityTypeBuilder<WorkItemComment> b)
    {
        b.ToTable("work_item_comments", TasksSchema.Name);
        b.Property(x => x.Text).HasMaxLength(WorkItem.DescriptionMaxLength);
        b.HasOne<WorkItem>().WithMany().HasForeignKey(x => x.WorkItemId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => new { x.WorkItemId, x.At });
    }
}

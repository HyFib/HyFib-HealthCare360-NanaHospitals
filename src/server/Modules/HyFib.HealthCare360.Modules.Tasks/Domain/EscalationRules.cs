namespace HyFib.HealthCare360.Modules.Tasks.Domain;

/// <summary>When a late task is escalated (TSK-05): level 1 once it is past its due time, level 2 after a further grace.</summary>
public static class EscalationRules
{
    public const int DefaultLevel2GraceMinutes = 30;

    /// <summary>The level an open task should be at now: 0 on time, 1 late, 2 late by more than the grace.</summary>
    public static int LevelFor(WorkItem item, DateTimeOffset now, int level2GraceMinutes)
    {
        if (!item.IsOpen || item.DueAt is not { } due || due >= now)
        {
            return 0;
        }

        return now - due >= TimeSpan.FromMinutes(Math.Max(0, level2GraceMinutes)) ? 2 : 1;
    }

    /// <summary>
    /// The level the task is to be raised to now, or null when it is already there (so a repeated run does nothing). A task
    /// rises one level a run, so each level is announced even after the job was down.
    /// </summary>
    public static int? NextLevel(WorkItem item, DateTimeOffset now, int level2GraceMinutes)
    {
        var target = LevelFor(item, now, level2GraceMinutes);
        return target > item.EscalationLevel ? item.EscalationLevel + 1 : null;
    }
}

using HyFib.HealthCare360.Modules.HR.Domain;

namespace HyFib.HealthCare360.Modules.HR.Tests;

/// <summary>
/// Everyone who processed a month made it (maker-checker, review theme T3): a month processed by one person, sent back and
/// processed again by another is approved by neither, only by a third.
/// </summary>
public sealed class PayrollRunProcessorsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Nobody_who_processed_the_month_approves_it_whoever_processed_it_last()
    {
        var (first, second, third) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var run = new PayrollRun { Year = 2026, Month = 11, Status = PayrollRunStatus.Draft };

        run.MarkProcessed(first, Now, 1, 30_000, 0, 30_000).IsSuccess.ShouldBeTrue();
        run.NeedsReprocessing().ShouldBeTrue();
        run.MarkProcessed(second, Now, 1, 30_000, 400, 29_600).IsSuccess.ShouldBeTrue();
        run.MarkProcessed(second, Now, 1, 30_000, 400, 29_600).IsSuccess.ShouldBeTrue();

        run.ProcessedByUserIds.ShouldBe([first, second]);
        run.Approve(first, Now).Error!.Code.ShouldBe("payroll.maker_checker");
        run.Approve(second, Now).Error!.Code.ShouldBe("payroll.maker_checker");
        run.Approve(third, Now).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void A_month_last_processed_before_the_processors_were_kept_still_refuses_who_processed_it()
    {
        var processor = Guid.NewGuid();
        var run = new PayrollRun { Year = 2026, Month = 10, Status = PayrollRunStatus.Processed, ProcessedByUserId = processor };

        run.Approve(processor, Now).Error!.Code.ShouldBe("payroll.maker_checker");
    }
}

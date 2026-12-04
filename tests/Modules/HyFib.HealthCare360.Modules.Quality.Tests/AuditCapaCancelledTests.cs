using HyFib.HealthCare360.Modules.Quality.Domain;
using HyFib.HealthCare360.Modules.Quality.Domain.Audits;

namespace HyFib.HealthCare360.Modules.Quality.Tests;

/// <summary>
/// An audit finding whose CAPA is cancelled has none again: while the audit is open it can be answered again, and a
/// non-compliance needs another CAPA before the audit completes, or, once completed, before it closes. The audit never
/// closes on a non-compliance nobody acts on.
/// </summary>
public sealed class AuditCapaCancelledTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 5, 6, 0, 0, TimeSpan.Zero);

    private static QualityAudit Audit(int items = 2)
    {
        var audit = new QualityAudit { AuditNumber = "NHAUD260002", Status = AuditStatus.Scheduled, ScheduledOn = new DateOnly(2026, 10, 5) };
        audit.Findings = Enumerable.Range(1, items).Select(i => new AuditFinding { AuditId = audit.Id, Order = i, ItemKey = $"I{i:00}", ItemText = $"Item {i}" }).ToList();
        return audit;
    }

    [Fact]
    public void A_finding_whose_capa_was_cancelled_can_be_answered_again_while_the_audit_is_open()
    {
        var audit = Audit();
        audit.Record("I01", FindingResult.NonCompliant, "Crash cart seal broken").IsSuccess.ShouldBeTrue();
        var capa = Guid.NewGuid();
        audit.Findings[0].CapaId = capa;
        audit.Record("I01", FindingResult.Compliant, null).Error!.Code.ShouldBe("audit.finding_has_capa");

        audit.CapaCancelled(capa).ShouldBeTrue();

        audit.Findings[0].CapaId.ShouldBeNull();
        audit.Record("I01", FindingResult.Compliant, null).IsSuccess.ShouldBeTrue();
        audit.CapaCancelled(capa).ShouldBeFalse();
    }

    [Fact]
    public void A_non_compliance_whose_capa_was_cancelled_needs_another_before_the_audit_completes()
    {
        var audit = Audit(1);
        audit.Record("I01", FindingResult.NonCompliant, "Expired drugs on the shelf");
        var capa = Guid.NewGuid();
        audit.Findings[0].CapaId = capa;
        audit.CapaCancelled(capa);

        audit.CompletionGaps().ShouldBe(["1 non-compliance has no CAPA"]);
        audit.Complete(null, Now).Error!.Code.ShouldBe("audit.incomplete");
    }

    [Fact]
    public void A_completed_audit_does_not_close_on_a_non_compliance_whose_capa_was_cancelled_and_takes_another()
    {
        var audit = Audit(1);
        audit.Record("I01", FindingResult.NonCompliant, "Hand rub dispensers empty");
        var first = Guid.NewGuid();
        audit.Findings[0].CapaId = first;
        audit.Complete(null, Now).IsSuccess.ShouldBeTrue();

        audit.CapaCancelled(first);
        var user = Guid.NewGuid();
        audit.Close([], user, Now).Error!.Code.ShouldBe("audit.finding_without_capa");
        audit.Status.ShouldBe(AuditStatus.Completed);
        audit.TakesCapas.ShouldBeTrue();

        audit.Findings[0].CapaId = Guid.NewGuid();
        audit.Close([CapaStatus.Verified], user, Now).IsSuccess.ShouldBeTrue();
        audit.TakesCapas.ShouldBeFalse();
    }
}

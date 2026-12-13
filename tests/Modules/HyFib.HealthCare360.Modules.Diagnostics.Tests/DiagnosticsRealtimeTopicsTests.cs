using HyFib.HealthCare360.Modules.Diagnostics.Services;
using HyFib.HealthCare360.Platform.Realtime;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.Modules.Diagnostics.Tests;

public sealed class DiagnosticsRealtimeTopicsTests
{
    private static RealtimeTopicPolicy LabPolicy()
    {
        var services = new ServiceCollection();
        DiagnosticsRealtimeTopics.Register(services);
        using var provider = services.BuildServiceProvider();
        return provider.GetServices<RealtimeTopicPolicy>().Single(policy => policy.Prefix == "lab");
    }

    // Residual of N4: the staff app's menu offers the lab overview, and the QC screen follows the lab's updates, to a
    // user holding only lab.qc.manage; the overview shows that user lots and EQAS rounds, not patients.
    [Fact]
    public void A_user_holding_only_lab_qc_manage_may_follow_the_lab_topic() =>
        LabPolicy().Permissions.ShouldContain(DiagnosticsPermissions.LabQcManage);

    [Fact]
    public void The_lab_topic_is_still_refused_to_a_permission_the_lab_does_not_use() =>
        LabPolicy().Permissions.ShouldNotContain(DiagnosticsPermissions.LabMastersManage);
}

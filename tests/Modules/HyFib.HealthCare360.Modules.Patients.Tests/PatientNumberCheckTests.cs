using HyFib.HealthCare360.Modules.Patients.Services;

namespace HyFib.HealthCare360.Modules.Patients.Tests;

/// <summary>
/// The care messages decided again as they go (review of 2 December 2026, DX-2) include every message whose sender holds it
/// to the shared-number rule as it queues it. That each is a template HC360 seeds, IntegrationTests checks
/// (CareMessageTemplateTests): the modules seed their own.
/// </summary>
public sealed class PatientNumberCheckTests
{
    [Fact]
    public void A_video_consultations_link_is_decided_again_as_its_sender_decides_it_when_queued() =>
        PatientNumberCheck.CareMessages.ShouldContain("telehealth.link");
}
